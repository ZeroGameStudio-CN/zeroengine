#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using ZeroEngine.Multiplayer.Recovery;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.FishNet
{
    public struct RoomChoiceIntentBroadcast : IBroadcast
    {
        public ulong SourceCheckpointSequence;
        public int StepIndex;
        public uint IntentSequence;
        public int ChoiceIndex;
        public int ChoiceCount;
    }

    public struct RoomChoiceStateBroadcast : IBroadcast
    {
        public ulong SourceCheckpointSequence;
        public int StepIndex;
        public uint Revision;
        public bool HasConsensus;
        public int ConsensusChoiceIndex;
    }

    public struct RoomTransitionPrepareBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public string TransitionId;
        public ulong CheckpointSequence;
        public string TargetRoomId;
        public ulong DeterministicSeed;
        public int ChoiceIndex;
        public byte[] MetadataPayload;
    }

    public struct RoomTransitionPrepareAckBroadcast : IBroadcast
    {
        public uint StateEpoch;
        public string TransitionId;
    }

    public struct RoomTransitionCommitBroadcast : IBroadcast
    {
        public uint StateEpoch;
        public string TransitionId;
        public ulong CheckpointSequence;
    }

    public struct RoomTransitionAbortBroadcast : IBroadcast
    {
        public uint StateEpoch;
        public string TransitionId;
        public byte AbortReason;
    }

    public struct SessionPauseBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public ulong Sequence;
        public bool IsPaused;
    }

    public struct SnapshotManifestWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public string SnapshotId;
        public string PlayerId;
        public int SeatIndex;
        public ulong SnapshotSequence;
        public ulong BarrierSequence;
        public int PayloadLength;
        public int ChunkSize;
        public int ChunkCount;
        public string PayloadSha256;
    }

    public struct SnapshotChunkWireBroadcast : IBroadcast
    {
        public string SnapshotId;
        public int ChunkIndex;
        public byte[] Payload;
    }

    public struct SnapshotCompleteWireBroadcast : IBroadcast
    {
        public string SnapshotId;
        public ulong SnapshotSequence;
    }

    public struct SnapshotAckWireBroadcast : IBroadcast
    {
        public string SnapshotId;
        public bool Accepted;
        public byte AssemblyError;
    }

    public struct ReliableReceiptWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public string ReceiptId;
        public ulong Fingerprint;
        public byte[] Payload;
    }

    public struct ReliableReceiptAckWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public string ReceiptId;
        public ulong Fingerprint;
        public bool Persisted;
    }

    /// <summary>
    /// Authenticated FishNet broadcast driver for <see cref="RoomTransitionSessionController"/>
    /// and <see cref="CoopSessionPauseController"/>. Every client-originated message resolves its
    /// sender strictly through <see cref="AuthenticatedSeatRegistry"/>.
    /// </summary>
    public sealed class FishNetRoomTransitionChannel : IDisposable
    {
        private readonly NetworkManager _manager;
        private readonly AuthenticatedSeatRegistry _seats;
        private readonly RoomTransitionSessionController _transitions;
        private readonly CoopSessionPauseController _pause;
        private bool _disposed;

        public FishNetRoomTransitionChannel(
            NetworkManager manager,
            AuthenticatedSeatRegistry seats,
            RoomTransitionSessionController transitions,
            CoopSessionPauseController pause = null)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _seats = seats ?? throw new ArgumentNullException(nameof(seats));
            _transitions = transitions ?? throw new ArgumentNullException(nameof(transitions));
            _pause = pause;

            _manager.ServerManager.RegisterBroadcast<RoomChoiceIntentBroadcast>(HandleServerChoiceIntent, requireAuthentication: true);
            _manager.ServerManager.RegisterBroadcast<RoomTransitionPrepareAckBroadcast>(HandleServerPrepareAck, requireAuthentication: true);

            _manager.ClientManager.RegisterBroadcast<RoomChoiceStateBroadcast>(HandleClientChoiceState);
            _manager.ClientManager.RegisterBroadcast<RoomTransitionPrepareBroadcast>(HandleClientPrepare);
            _manager.ClientManager.RegisterBroadcast<RoomTransitionCommitBroadcast>(HandleClientCommit);
            _manager.ClientManager.RegisterBroadcast<RoomTransitionAbortBroadcast>(HandleClientAbort);
            _manager.ClientManager.RegisterBroadcast<SessionPauseBroadcast>(HandleClientPause);
        }

        public event Action<RoomChoiceStateBroadcast> ChoiceStateReceived;
        public event Action<RoomTransitionProposal> PrepareReceived;
        public event Action<RoomTransitionCommitBroadcast> CommitReceived;
        public event Action<RoomTransitionAbortBroadcast> AbortReceived;
        public event Action<SessionPauseState> PauseStateChanged;
        public event Action<int> ConsensusChoiceReached;
        public event Action AllActivePlayersReadyForCheckpoint;

        public void BroadcastChoiceState(ulong sourceCheckpointSequence, int stepIndex, bool hasConsensus, int consensusChoiceIndex)
        {
            if (!CanServerBroadcast()) return;
            var msg = new RoomChoiceStateBroadcast
            {
                SourceCheckpointSequence = sourceCheckpointSequence,
                StepIndex = stepIndex,
                Revision = _transitions.ChoiceRevision,
                HasConsensus = hasConsensus,
                ConsensusChoiceIndex = consensusChoiceIndex
            };
            _manager.ServerManager.Broadcast(msg, requireAuthenticated: true, channel: Channel.Reliable);
        }

        public void BroadcastPrepare(RoomTransitionProposal proposal)
        {
            if (proposal == null || !CanServerBroadcast()) return;
            var msg = new RoomTransitionPrepareBroadcast
            {
                SessionId = proposal.Identity.SessionId.Value,
                StateEpoch = proposal.Identity.StateEpoch,
                TransitionId = proposal.Identity.TransitionId,
                CheckpointSequence = proposal.Identity.CheckpointSequence,
                TargetRoomId = proposal.TargetRoomId,
                DeterministicSeed = proposal.DeterministicSeed,
                ChoiceIndex = proposal.ChoiceIndex,
                MetadataPayload = proposal.MetadataPayload
            };
            _manager.ServerManager.Broadcast(msg, requireAuthenticated: true, channel: Channel.Reliable);
        }

        public void BroadcastCommit(uint stateEpoch, string transitionId, ulong checkpointSequence)
        {
            if (!CanServerBroadcast()) return;
            var msg = new RoomTransitionCommitBroadcast
            {
                StateEpoch = stateEpoch,
                TransitionId = transitionId ?? string.Empty,
                CheckpointSequence = checkpointSequence
            };
            _manager.ServerManager.Broadcast(msg, requireAuthenticated: true, channel: Channel.Reliable);
        }

        public void BroadcastAbort(uint stateEpoch, string transitionId, RoomTransitionAbortReason reason)
        {
            if (!CanServerBroadcast()) return;
            var msg = new RoomTransitionAbortBroadcast
            {
                StateEpoch = stateEpoch,
                TransitionId = transitionId ?? string.Empty,
                AbortReason = (byte)reason
            };
            _manager.ServerManager.Broadcast(msg, requireAuthenticated: true, channel: Channel.Reliable);
        }

        public void BroadcastPause(SessionPauseState state)
        {
            if (!CanServerBroadcast()) return;
            var msg = new SessionPauseBroadcast
            {
                SessionId = state.SessionId.Value,
                StateEpoch = state.StateEpoch,
                Sequence = state.Sequence,
                IsPaused = state.IsPaused
            };
            _manager.ServerManager.Broadcast(msg, requireAuthenticated: true, channel: Channel.Reliable);
        }

        public void SendChoiceIntent(ulong sourceCheckpointSequence, int stepIndex, uint intentSequence, int choiceIndex, int choiceCount)
        {
            if (!CanClientBroadcast()) return;
            _manager.ClientManager.Broadcast(new RoomChoiceIntentBroadcast
            {
                SourceCheckpointSequence = sourceCheckpointSequence,
                StepIndex = stepIndex,
                IntentSequence = intentSequence,
                ChoiceIndex = choiceIndex,
                ChoiceCount = choiceCount
            }, Channel.Reliable);
        }

        public void SendPrepareAck(uint stateEpoch, string transitionId)
        {
            if (!CanClientBroadcast()) return;
            _manager.ClientManager.Broadcast(new RoomTransitionPrepareAckBroadcast
            {
                StateEpoch = stateEpoch,
                TransitionId = transitionId ?? string.Empty
            }, Channel.Reliable);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_manager == null) return;

            _manager.ServerManager.UnregisterBroadcast<RoomChoiceIntentBroadcast>(HandleServerChoiceIntent);
            _manager.ServerManager.UnregisterBroadcast<RoomTransitionPrepareAckBroadcast>(HandleServerPrepareAck);
            _manager.ClientManager.UnregisterBroadcast<RoomChoiceStateBroadcast>(HandleClientChoiceState);
            _manager.ClientManager.UnregisterBroadcast<RoomTransitionPrepareBroadcast>(HandleClientPrepare);
            _manager.ClientManager.UnregisterBroadcast<RoomTransitionCommitBroadcast>(HandleClientCommit);
            _manager.ClientManager.UnregisterBroadcast<RoomTransitionAbortBroadcast>(HandleClientAbort);
            _manager.ClientManager.UnregisterBroadcast<SessionPauseBroadcast>(HandleClientPause);
        }

        private void HandleServerChoiceIntent(NetworkConnection connection, RoomChoiceIntentBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || connection == null || !connection.IsAuthenticated) return;
            if (!_seats.TryResolveByConnection(connection.ClientId, out SeatRecord seat)) return;

            if (!_transitions.TrySubmitChoice(
                msg.SourceCheckpointSequence,
                msg.StepIndex,
                seat.PlayerKey,
                msg.IntentSequence,
                msg.ChoiceIndex,
                msg.ChoiceCount,
                out bool reachedConsensus,
                out int consensusIndex))
            {
                return;
            }

            BroadcastChoiceState(msg.SourceCheckpointSequence, msg.StepIndex, reachedConsensus, consensusIndex);
            if (reachedConsensus)
                ConsensusChoiceReached?.Invoke(consensusIndex);
        }

        private void HandleServerPrepareAck(NetworkConnection connection, RoomTransitionPrepareAckBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || connection == null || !connection.IsAuthenticated) return;
            if (!_seats.TryResolveByConnection(connection.ClientId, out SeatRecord seat)) return;

            if (_transitions.TryAcknowledgePrepare(msg.StateEpoch, msg.TransitionId, seat.PlayerKey, out _) &&
                _transitions.CanWriteCheckpoint)
            {
                AllActivePlayersReadyForCheckpoint?.Invoke();
            }
        }

        private void HandleClientChoiceState(RoomChoiceStateBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable) return;
            ChoiceStateReceived?.Invoke(msg);
        }

        private void HandleClientPrepare(RoomTransitionPrepareBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || string.IsNullOrWhiteSpace(msg.SessionId) ||
                string.IsNullOrWhiteSpace(msg.TransitionId) || string.IsNullOrWhiteSpace(msg.TargetRoomId))
            {
                return;
            }

            var identity = new RoomTransitionIdentity(new SessionId(msg.SessionId), msg.StateEpoch, msg.TransitionId, msg.CheckpointSequence);
            if (!identity.IsValid) return;

            var proposal = new RoomTransitionProposal(identity, msg.TargetRoomId, msg.DeterministicSeed, msg.ChoiceIndex, msg.MetadataPayload);
            PrepareReceived?.Invoke(proposal);
        }

        private void HandleClientCommit(RoomTransitionCommitBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable) return;
            CommitReceived?.Invoke(msg);
        }

        private void HandleClientAbort(RoomTransitionAbortBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable) return;
            AbortReceived?.Invoke(msg);
        }

        private void HandleClientPause(SessionPauseBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || string.IsNullOrWhiteSpace(msg.SessionId) || msg.StateEpoch == 0u || msg.Sequence == 0ul)
                return;

            var incoming = new SessionPauseState(new SessionId(msg.SessionId), msg.StateEpoch, msg.Sequence, msg.IsPaused);
            if (_pause != null)
            {
                if (!_pause.TryApplyRemote(incoming, senderIsHost: true, out _))
                    return;
            }

            PauseStateChanged?.Invoke(incoming);
        }

        private bool CanServerBroadcast() => _manager != null && _manager.ServerManager != null && _manager.ServerManager.Started;
        private bool CanClientBroadcast() => _manager != null && _manager.ClientManager != null && _manager.ClientManager.Started;
    }

    /// <summary>
    /// Byte-throttled FishNet snapshot transfer channel pairing <see cref="RateLimitedSnapshotPump"/>
    /// on the server with <see cref="RecoverySnapshotAssembler"/> on clients.
    /// </summary>
    public sealed class FishNetRateLimitedSnapshotChannel : IDisposable
    {
        private readonly NetworkManager _manager;
        private readonly RateLimitedSnapshotPump _pump;
        private RecoverySnapshotAssembler _clientAssembler;
        private bool _disposed;

        public FishNetRateLimitedSnapshotChannel(NetworkManager manager, SnapshotPumpPolicy policy = default)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _pump = new RateLimitedSnapshotPump(policy);

            _manager.ServerManager.RegisterBroadcast<SnapshotAckWireBroadcast>(HandleServerAck, requireAuthentication: true);
            _manager.ServerManager.OnRemoteConnectionState += HandleRemoteConnectionState;

            _manager.ClientManager.RegisterBroadcast<SnapshotManifestWireBroadcast>(HandleClientManifest);
            _manager.ClientManager.RegisterBroadcast<SnapshotChunkWireBroadcast>(HandleClientChunk);
            _manager.ClientManager.RegisterBroadcast<SnapshotCompleteWireBroadcast>(HandleClientComplete);
        }

        public int ActiveServerTransfers => _pump.ActiveTransferCount;

        public event Action<int, RecoverySnapshotId, bool, RecoverySnapshotAssemblyError> ServerAckReceived;
        public event Action<RecoverySnapshotManifest, byte[]> ClientSnapshotAssembled;
        public event Action<RecoverySnapshotId, RecoverySnapshotAssemblyError> ClientSnapshotFailed;

        public bool TryEnqueueServerSnapshot(int connectionId, RecoverySnapshotPackage package) =>
            _pump.TryEnqueue(connectionId, package);

        public bool CancelServerSnapshot(int connectionId) =>
            _pump.CancelConnection(connectionId);

        public SnapshotPumpProgress PumpServer(double deltaSeconds)
        {
            if (_manager == null || _manager.ServerManager == null || !_manager.ServerManager.Started)
                return default;

            return _pump.Pump(deltaSeconds, SendManifest, SendChunk, SendComplete);
        }

        public void ResetClientAssembler()
        {
            _clientAssembler?.Discard();
            _clientAssembler = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _pump.Clear();
            ResetClientAssembler();
            if (_manager == null) return;

            _manager.ServerManager.UnregisterBroadcast<SnapshotAckWireBroadcast>(HandleServerAck);
            _manager.ServerManager.OnRemoteConnectionState -= HandleRemoteConnectionState;
            _manager.ClientManager.UnregisterBroadcast<SnapshotManifestWireBroadcast>(HandleClientManifest);
            _manager.ClientManager.UnregisterBroadcast<SnapshotChunkWireBroadcast>(HandleClientChunk);
            _manager.ClientManager.UnregisterBroadcast<SnapshotCompleteWireBroadcast>(HandleClientComplete);
        }

        private void SendManifest(int connectionId, RecoverySnapshotManifest manifest)
        {
            if (!TryGetAuthenticatedClient(connectionId, out NetworkConnection conn))
            {
                _pump.CancelConnection(connectionId);
                return;
            }

            _manager.ServerManager.Broadcast(conn, new SnapshotManifestWireBroadcast
            {
                SessionId = manifest.SessionId.Value,
                StateEpoch = manifest.StateEpoch,
                SnapshotId = manifest.SnapshotId.Value,
                PlayerId = manifest.PlayerId,
                SeatIndex = manifest.SeatIndex,
                SnapshotSequence = manifest.SnapshotSequence,
                BarrierSequence = manifest.BarrierSequence,
                PayloadLength = manifest.PayloadLength,
                ChunkSize = manifest.ChunkSize,
                ChunkCount = manifest.ChunkCount,
                PayloadSha256 = manifest.PayloadSha256
            }, requireAuthenticated: true, channel: Channel.Reliable);
        }

        private void SendChunk(int connectionId, RecoverySnapshotChunk chunk)
        {
            if (!TryGetAuthenticatedClient(connectionId, out NetworkConnection conn))
            {
                _pump.CancelConnection(connectionId);
                return;
            }

            _manager.ServerManager.Broadcast(conn, new SnapshotChunkWireBroadcast
            {
                SnapshotId = chunk.SnapshotId.Value,
                ChunkIndex = chunk.Index,
                Payload = chunk.CopyPayload()
            }, requireAuthenticated: true, channel: Channel.Reliable);
        }

        private void SendComplete(int connectionId, RecoverySnapshotManifest manifest)
        {
            if (!TryGetAuthenticatedClient(connectionId, out NetworkConnection conn))
                return;

            _manager.ServerManager.Broadcast(conn, new SnapshotCompleteWireBroadcast
            {
                SnapshotId = manifest.SnapshotId.Value,
                SnapshotSequence = manifest.SnapshotSequence
            }, requireAuthenticated: true, channel: Channel.Reliable);
        }

        private bool TryGetAuthenticatedClient(int connectionId, out NetworkConnection connection)
        {
            connection = null;
            return _manager != null &&
                   _manager.ServerManager != null &&
                   _manager.ServerManager.Started &&
                   _manager.ServerManager.Clients.TryGetValue(connectionId, out connection) &&
                   connection != null &&
                   connection.IsValid &&
                   connection.IsAuthenticated;
        }

        private void HandleRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped && connection != null)
                _pump.CancelConnection(connection.ClientId);
        }

        private void HandleServerAck(NetworkConnection connection, SnapshotAckWireBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || connection == null || !connection.IsAuthenticated ||
                string.IsNullOrWhiteSpace(msg.SnapshotId))
            {
                return;
            }

            ServerAckReceived?.Invoke(
                connection.ClientId,
                new RecoverySnapshotId(msg.SnapshotId),
                msg.Accepted,
                (RecoverySnapshotAssemblyError)msg.AssemblyError);
        }

        private void HandleClientManifest(SnapshotManifestWireBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable) return;
            ResetClientAssembler();
            try
            {
                var manifest = new RecoverySnapshotManifest(
                    new SessionId(msg.SessionId),
                    msg.StateEpoch,
                    new RecoverySnapshotId(msg.SnapshotId),
                    msg.PlayerId,
                    msg.SeatIndex,
                    msg.SnapshotSequence,
                    msg.BarrierSequence,
                    msg.PayloadLength,
                    msg.ChunkSize,
                    msg.ChunkCount,
                    msg.PayloadSha256);
                _clientAssembler = new RecoverySnapshotAssembler(manifest);
            }
            catch (ArgumentException)
            {
                if (!string.IsNullOrWhiteSpace(msg.SnapshotId))
                    SendClientAck(new RecoverySnapshotId(msg.SnapshotId), false, RecoverySnapshotAssemblyError.InvalidChunk);
            }
        }

        private void HandleClientChunk(SnapshotChunkWireBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || _clientAssembler == null || string.IsNullOrWhiteSpace(msg.SnapshotId))
                return;

            var id = new RecoverySnapshotId(msg.SnapshotId);
            RecoverySnapshotChunk chunk;
            try
            {
                chunk = new RecoverySnapshotChunk(id, msg.ChunkIndex, msg.Payload);
            }
            catch (ArgumentException)
            {
                _clientAssembler.Discard();
                SendClientAck(id, false, RecoverySnapshotAssemblyError.InvalidChunk);
                ClientSnapshotFailed?.Invoke(id, RecoverySnapshotAssemblyError.InvalidChunk);
                return;
            }

            if (!_clientAssembler.TryAddChunk(chunk, out RecoverySnapshotAssemblyError error))
            {
                SendClientAck(id, false, error);
                ClientSnapshotFailed?.Invoke(id, error);
            }
        }

        private void HandleClientComplete(SnapshotCompleteWireBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || _clientAssembler == null || string.IsNullOrWhiteSpace(msg.SnapshotId))
                return;

            var id = new RecoverySnapshotId(msg.SnapshotId);
            if (_clientAssembler.Manifest.SnapshotId != id)
            {
                SendClientAck(id, false, RecoverySnapshotAssemblyError.WrongSnapshot);
                ClientSnapshotFailed?.Invoke(id, RecoverySnapshotAssemblyError.WrongSnapshot);
                return;
            }

            if (_clientAssembler.TryBuild(out byte[] payload, out RecoverySnapshotAssemblyError error))
            {
                RecoverySnapshotManifest manifest = _clientAssembler.Manifest;
                _clientAssembler = null;
                SendClientAck(id, true, RecoverySnapshotAssemblyError.None);
                ClientSnapshotAssembled?.Invoke(manifest, payload);
            }
            else
            {
                _clientAssembler = null;
                SendClientAck(id, false, error);
                ClientSnapshotFailed?.Invoke(id, error);
            }
        }

        private void SendClientAck(RecoverySnapshotId snapshotId, bool accepted, RecoverySnapshotAssemblyError error)
        {
            if (_manager == null || _manager.ClientManager == null || !_manager.ClientManager.Started)
                return;

            _manager.ClientManager.Broadcast(new SnapshotAckWireBroadcast
            {
                SnapshotId = snapshotId.Value,
                Accepted = accepted,
                AssemblyError = (byte)error
            }, Channel.Reliable);
        }
    }

    /// <summary>
    /// Reliable receipt delivery and durable-commit ACK channel. Clients must only ACK after durable
    /// persistence succeeds — a network receipt delivery never substitutes for atomic disk commit.
    /// </summary>
    public sealed class FishNetReceiptDeliveryChannel : IDisposable
    {
        private readonly NetworkManager _manager;
        private readonly AuthenticatedSeatRegistry _seats;
        private readonly Func<ReliableReceiptWireBroadcast, bool> _onClientCommitReceipt;
        private bool _disposed;

        public FishNetReceiptDeliveryChannel(
            NetworkManager manager,
            AuthenticatedSeatRegistry seats,
            Func<ReliableReceiptWireBroadcast, bool> onClientCommitReceipt = null)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _seats = seats ?? throw new ArgumentNullException(nameof(seats));
            _onClientCommitReceipt = onClientCommitReceipt;

            _manager.ServerManager.RegisterBroadcast<ReliableReceiptAckWireBroadcast>(HandleServerReceiptAck, requireAuthentication: true);
            _manager.ClientManager.RegisterBroadcast<ReliableReceiptWireBroadcast>(HandleClientReceipt);
        }

        public event Action<SeatRecord, ReliableReceiptAckWireBroadcast> ServerReceiptAcknowledged;

        public bool TrySendReceiptToSeat(int seatIndex, ReliableReceiptWireBroadcast receipt)
        {
            if (_manager == null || _manager.ServerManager == null || !_manager.ServerManager.Started)
                return false;
            if (!_seats.TryResolveBySeat(seatIndex, out SeatRecord seat) || !seat.IsConnected)
                return false;
            if (!_manager.ServerManager.Clients.TryGetValue(seat.ConnectionId, out NetworkConnection conn) ||
                conn == null || !conn.IsValid || !conn.IsAuthenticated)
            {
                return false;
            }

            _manager.ServerManager.Broadcast(conn, receipt, requireAuthenticated: true, channel: Channel.Reliable);
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_manager == null) return;

            _manager.ServerManager.UnregisterBroadcast<ReliableReceiptAckWireBroadcast>(HandleServerReceiptAck);
            _manager.ClientManager.UnregisterBroadcast<ReliableReceiptWireBroadcast>(HandleClientReceipt);
        }

        private void HandleClientReceipt(ReliableReceiptWireBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || string.IsNullOrWhiteSpace(msg.ReceiptId) || msg.Fingerprint == 0ul)
                return;

            bool persisted = _onClientCommitReceipt != null && _onClientCommitReceipt(msg);
            if (_manager != null && _manager.ClientManager != null && _manager.ClientManager.Started)
            {
                _manager.ClientManager.Broadcast(new ReliableReceiptAckWireBroadcast
                {
                    SessionId = msg.SessionId ?? string.Empty,
                    StateEpoch = msg.StateEpoch,
                    ReceiptId = msg.ReceiptId,
                    Fingerprint = msg.Fingerprint,
                    Persisted = persisted
                }, Channel.Reliable);
            }
        }

        private void HandleServerReceiptAck(NetworkConnection connection, ReliableReceiptAckWireBroadcast msg, Channel channel)
        {
            if (channel != Channel.Reliable || connection == null || !connection.IsAuthenticated)
                return;
            if (!_seats.TryResolveByConnection(connection.ClientId, out SeatRecord seat))
                return;

            ServerReceiptAcknowledged?.Invoke(seat, msg);
        }
    }
}
#endif
