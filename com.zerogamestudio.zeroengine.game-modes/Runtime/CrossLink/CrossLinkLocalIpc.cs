using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

#nullable enable

namespace ZeroEngine.CrossLink
{
    internal sealed class NdjsonLineBuffer
    {
        private readonly MemoryStream _buf = new(1024);

        public bool FeedAndDrain(NetworkStream stream, List<string> lines, out bool overflowed)
        {
            overflowed = false;
            var tmp = new byte[4096];
            while (stream.DataAvailable)
            {
                var n = stream.Read(tmp, 0, tmp.Length);
                if (n <= 0) return false;
                for (var i = 0; i < n; i++)
                {
                    var b = tmp[i];
                    if (b == (byte)'\n')
                    {
                        var len = (int)_buf.Length;
                        if (len > 0)
                        {
                            var raw = _buf.GetBuffer();
                            if (raw[len - 1] == (byte)'\r') len--;
                            if (len > 0) lines.Add(CrossLinkProtocol.Utf8NoBom.GetString(raw, 0, len));
                        }
                        _buf.SetLength(0);
                    }
                    else
                    {
                        if (_buf.Length >= CrossLinkProtocol.MaxLineBytes) { overflowed = true; return false; }
                        _buf.WriteByte(b);
                    }
                }
            }
            return true;
        }
    }

    public sealed class CrossLinkLocalTcpHost : IDisposable
    {
        private sealed class Peer
        {
            public readonly TcpClient Client;
            public readonly NetworkStream Stream;
            public readonly NdjsonLineBuffer Buffer = new();
            public bool Authenticated;
            public string[]? Subscriptions;
            public Peer(TcpClient c) { Client = c; Stream = c.GetStream(); }
            public bool AcceptsEvent(string eventType)
            {
                if (Subscriptions == null || Subscriptions.Length == 0) return true;
                for (var i = 0; i < Subscriptions.Length; i++)
                {
                    var p = Subscriptions[i];
                    if (p == "*") return true;
                    if (p.EndsWith("*", StringComparison.Ordinal) &&
                        eventType.StartsWith(p.Substring(0, p.Length - 1), StringComparison.Ordinal)) return true;
                    if (string.Equals(p, eventType, StringComparison.Ordinal)) return true;
                }
                return false;
            }
        }

        private readonly string _gameId;
        private readonly string _endpointPath;
        private readonly List<Peer> _peers = new();
        private readonly List<string> _scratchLines = new();
        private TcpListener? _listener;
        private string _sessionToken = string.Empty;
        private int _port;
        private long _eventSeq;

        public CrossLinkLocalTcpHost(string gameId, string? rootDirectory = null)
        {
            if (!CrossLinkProtocol.IsSafeId(gameId)) throw new ArgumentException("Unsafe CrossLink gameId.", nameof(gameId));
            _gameId = gameId;
            _endpointPath = Path.Combine(CrossLinkProtocol.ResolveRootDirectory(rootDirectory), "runtime", $"{gameId}.endpoint.json");
        }

        public bool IsRunning => _listener != null;
        public int Port => _port;
        public string SessionToken => _sessionToken;
        public int AuthenticatedClientCount { get { var c = 0; for (var i = 0; i < _peers.Count; i++) if (_peers[i].Authenticated) c++; return c; } }

        public bool TryStart(out string? error)
        {
            error = null;
            if (IsRunning) return true;
            try
            {
                _sessionToken = GenerateTokenHex();
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                _port = ((IPEndPoint)_listener.LocalEndpoint).Port;

                var doc = new JObject
                {
                    ["schema"] = CrossLinkProtocol.EndpointSchemaV1,
                    ["game_id"] = _gameId,
                    ["protocol"] = CrossLinkProtocol.TransportNdjsonTcpV1,
                    ["host"] = "127.0.0.1",
                    ["port"] = _port,
                    ["token"] = _sessionToken,
                    ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id,
                    ["started_at_unix"] = CrossLinkProtocol.UtcNowUnixSeconds()
                };
                if (!CrossLinkProtocol.TryWriteAtomicBytes(_endpointPath, CrossLinkProtocol.Utf8NoBom.GetBytes(CrossLinkProtocol.SerializeCompact(doc)), out error))
                {
                    Stop();
                    return false;
                }
                return true;
            }
            catch (Exception ex) { error = ex.Message; Stop(); return false; }
        }

        public void Poll()
        {
            if (_listener == null) return;
            while (_listener.Pending())
            {
                try { var c = _listener.AcceptTcpClient(); c.NoDelay = true; _peers.Add(new Peer(c)); }
                catch { break; }
            }

            for (var i = _peers.Count - 1; i >= 0; i--)
            {
                var p = _peers[i];
                if (!p.Client.Connected) { DropPeer(i); continue; }
                _scratchLines.Clear();
                try
                {
                    if (!p.Buffer.FeedAndDrain(p.Stream, _scratchLines, out var over) || over) { DropPeer(i); continue; }
                    for (var l = 0; l < _scratchLines.Count; l++)
                    {
                        if (!HandlePeerLine(p, _scratchLines[l])) { DropPeer(i); break; }
                    }
                }
                catch { DropPeer(i); }
            }
        }

        public int BroadcastEvent(string eventType, IReadOnlyList<string>? semanticTags = null, JObject? payload = null)
        {
            if (!IsRunning || !CrossLinkProtocol.IsSafeId(eventType)) return 0;
            Poll();
            var ev = new CrossLinkEvent(_gameId, ++_eventSeq, CrossLinkProtocol.UtcNowUnixMillis(), eventType, semanticTags, payload);
            var lineBytes = CrossLinkProtocol.Utf8NoBom.GetBytes(CrossLinkProtocol.SerializeCompact(ev.ToEnvelopeJson()) + "\n");
            if (lineBytes.Length > CrossLinkProtocol.MaxLineBytes) return 0;

            var sent = 0;
            for (var i = _peers.Count - 1; i >= 0; i--)
            {
                var p = _peers[i];
                if (!p.Authenticated || !p.AcceptsEvent(eventType)) continue;
                try { p.Stream.Write(lineBytes, 0, lineBytes.Length); sent++; }
                catch { DropPeer(i); }
            }
            return sent;
        }

        public int BroadcastEvent(string eventType, IReadOnlyList<string>? semanticTags, IReadOnlyDictionary<string, string>? stringPayload)
        {
            var o = new JObject();
            if (stringPayload != null) foreach (var kv in stringPayload) o[kv.Key] = kv.Value;
            return BroadcastEvent(eventType, semanticTags, o);
        }

        public void Stop()
        {
            for (var i = _peers.Count - 1; i >= 0; i--) DropPeer(i);
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _port = 0;
            _sessionToken = string.Empty;
            try { if (File.Exists(_endpointPath)) File.Delete(_endpointPath); } catch { }
        }

        public void Dispose() => Stop();

        private bool HandlePeerLine(Peer peer, string line)
        {
            if (!CrossLinkProtocol.TryParseObject(line, out var msg) || msg == null) return false;
            var schema = msg.Value<string>("schema");
            if (!peer.Authenticated)
            {
                if (!string.Equals(schema, CrossLinkProtocol.HelloSchemaV1, StringComparison.Ordinal)) return false;
                if (!string.Equals(msg.Value<string>("token"), _sessionToken, StringComparison.Ordinal)) return false;
                if (msg["subscribe_events"] is JArray arr && arr.Count > 0)
                {
                    var list = new List<string>();
                    foreach (var t in arr) if (t.Type == JTokenType.String && !string.IsNullOrEmpty(t.Value<string>())) list.Add(t.Value<string>()!);
                    peer.Subscriptions = list.ToArray();
                }
                peer.Authenticated = true;
                SendJson(peer, new JObject
                {
                    ["schema"] = CrossLinkProtocol.HelloAckSchemaV1,
                    ["accepted"] = true,
                    ["host_game"] = _gameId
                });
                return true;
            }
            if (string.Equals(schema, CrossLinkProtocol.PingSchemaV1, StringComparison.Ordinal))
            {
                SendJson(peer, new JObject
                {
                    ["schema"] = CrossLinkProtocol.PongSchemaV1,
                    ["ts_unix_ms"] = CrossLinkProtocol.UtcNowUnixMillis()
                });
                return true;
            }
            return true;
        }

        private static void SendJson(Peer peer, JObject obj)
        {
            var bytes = CrossLinkProtocol.Utf8NoBom.GetBytes(CrossLinkProtocol.SerializeCompact(obj) + "\n");
            peer.Stream.Write(bytes, 0, bytes.Length);
        }

        private void DropPeer(int idx)
        {
            try { _peers[idx].Client.Close(); } catch { }
            _peers.RemoveAt(idx);
        }

        private static string GenerateTokenHex()
        {
            var bytes = new byte[16];
            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    public sealed class CrossLinkLocalTcpClient : IDisposable
    {
        private readonly string _clientGameId;
        private readonly string _targetGameId;
        private readonly string _endpointPath;
        private readonly string[] _subscribeEvents;
        private readonly List<string> _scratchLines = new();
        private TcpClient? _client;
        private NetworkStream? _stream;
        private NdjsonLineBuffer _buffer = new();
        private bool _welcomed;
        private long _nextReconnectMs;
        private int _backoffMs = 250;

        public CrossLinkLocalTcpClient(
            string targetGameId,
            string? rootDirectory = null,
            IReadOnlyList<string>? subscribeEvents = null,
            string clientGameId = "client")
        {
            if (!CrossLinkProtocol.IsSafeId(targetGameId)) throw new ArgumentException("Unsafe CrossLink targetGameId.", nameof(targetGameId));
            _clientGameId = CrossLinkProtocol.IsSafeId(clientGameId) ? clientGameId : "client";
            _targetGameId = targetGameId;
            _endpointPath = Path.Combine(CrossLinkProtocol.ResolveRootDirectory(rootDirectory), "runtime", $"{targetGameId}.endpoint.json");
            if (subscribeEvents is { Count: > 0 })
            {
                _subscribeEvents = new string[subscribeEvents.Count];
                for (var i = 0; i < subscribeEvents.Count; i++) _subscribeEvents[i] = subscribeEvents[i];
            }
            else
            {
                _subscribeEvents = new[] { "*" };
            }
        }

        public bool IsConnected => _client != null && _client.Connected && _welcomed;
        public event Action<CrossLinkEvent>? EventReceived;

        public bool TryConnect()
        {
            if (_client != null && _client.Connected) return true;
            Disconnect();
            if (!File.Exists(_endpointPath) || !CrossLinkProtocol.TryReadBoundedUtf8(_endpointPath, 4096, out var raw)) return false;
            if (!CrossLinkProtocol.TryParseObject(raw, out var ep) || ep == null) return false;
            if (!string.Equals(ep.Value<string>("schema"), CrossLinkProtocol.EndpointSchemaV1, StringComparison.Ordinal)) return false;
            if (!string.Equals(ep.Value<string>("host"), "127.0.0.1", StringComparison.Ordinal)) return false;
            var port = ep.Value<int?>("port") ?? 0;
            var token = ep.Value<string>("token");
            if (port <= 0 || port > 65535 || string.IsNullOrWhiteSpace(token)) return false;

            try
            {
                var c = new TcpClient { NoDelay = true };
                c.Connect(IPAddress.Loopback, port);
                _client = c;
                _stream = c.GetStream();
                _buffer = new NdjsonLineBuffer();
                _welcomed = false;
                var hello = new JObject
                {
                    ["schema"] = CrossLinkProtocol.HelloSchemaV1,
                    ["client_game"] = _clientGameId,
                    ["token"] = token,
                    ["subscribe_events"] = new JArray(_subscribeEvents)
                };
                var bytes = CrossLinkProtocol.Utf8NoBom.GetBytes(CrossLinkProtocol.SerializeCompact(hello) + "\n");
                _stream.Write(bytes, 0, bytes.Length);
                _backoffMs = 250;
                return true;
            }
            catch
            {
                Disconnect();
                _nextReconnectMs = CrossLinkProtocol.UtcNowUnixMillis() + _backoffMs;
                _backoffMs = Math.Min(_backoffMs * 2, 5000);
                return false;
            }
        }

        public int Poll(bool autoReconnect = true)
        {
            if (_client == null || !_client.Connected || _stream == null)
            {
                if (autoReconnect && CrossLinkProtocol.UtcNowUnixMillis() >= _nextReconnectMs) TryConnect();
                return 0;
            }

            _scratchLines.Clear();
            try
            {
                if (!_buffer.FeedAndDrain(_stream, _scratchLines, out var over) || over) { Disconnect(); return 0; }
            }
            catch { Disconnect(); return 0; }

            var dispatched = 0;
            for (var i = 0; i < _scratchLines.Count && dispatched < CrossLinkProtocol.MaxEventsPerPoll; i++)
            {
                if (!CrossLinkProtocol.TryParseObject(_scratchLines[i], out var obj) || obj == null) continue;
                var schema = obj.Value<string>("schema");
                if (string.Equals(schema, CrossLinkProtocol.HelloAckSchemaV1, StringComparison.Ordinal))
                {
                    if (obj.Value<bool?>("accepted") == true) _welcomed = true;
                    else { Disconnect(); return dispatched; }
                    continue;
                }
                if (string.Equals(schema, CrossLinkProtocol.PongSchemaV1, StringComparison.Ordinal)) continue;
                if (CrossLinkEvent.TryFromEnvelopeJson(obj, out var ev) && ev != null)
                {
                    dispatched++;
                    EventReceived?.Invoke(ev);
                }
            }
            return dispatched;
        }

        public bool SendPing()
        {
            if (!IsConnected || _stream == null) return false;
            try
            {
                var ping = new JObject { ["schema"] = CrossLinkProtocol.PingSchemaV1, ["ts_unix_ms"] = CrossLinkProtocol.UtcNowUnixMillis() };
                var b = CrossLinkProtocol.Utf8NoBom.GetBytes(CrossLinkProtocol.SerializeCompact(ping) + "\n");
                _stream.Write(b, 0, b.Length);
                return true;
            }
            catch { Disconnect(); return false; }
        }

        public void Disconnect()
        {
            try { _client?.Close(); } catch { }
            _client = null;
            _stream = null;
            _welcomed = false;
        }

        public void Dispose() => Disconnect();
    }
}
