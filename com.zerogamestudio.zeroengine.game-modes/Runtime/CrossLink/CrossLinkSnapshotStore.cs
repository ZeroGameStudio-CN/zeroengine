using System;
using System.IO;
using Newtonsoft.Json.Linq;

#nullable enable

namespace ZeroEngine.CrossLink
{
    public sealed class CrossLinkSnapshot
    {
        public CrossLinkSnapshot(string gameId, string gameBuild, long updatedAtUnix, long revision, JObject? data)
        {
            GameId = gameId ?? string.Empty;
            GameBuild = gameBuild ?? string.Empty;
            UpdatedAtUnix = updatedAtUnix;
            Revision = revision;
            Data = data != null ? (JObject)data.DeepClone() : new JObject();
        }

        public string GameId { get; }
        public string GameBuild { get; }
        public long UpdatedAtUnix { get; }
        public long Revision { get; }
        public JObject Data { get; }

        public bool IsStaleAt(long utcNowUnix, long maxAgeSeconds) =>
            maxAgeSeconds > 0 && utcNowUnix - UpdatedAtUnix > maxAgeSeconds;

        public bool TryGetNested(string jsonPath, out JToken? token)
        {
            token = Data.SelectToken(jsonPath);
            return token != null;
        }
    }

    public sealed class CrossLinkSnapshotStore
    {
        private readonly string _snapshotsRoot;

        public CrossLinkSnapshotStore(string? rootDirectory = null)
        {
            _snapshotsRoot = Path.Combine(CrossLinkProtocol.ResolveRootDirectory(rootDirectory), "snapshots");
        }

        public string GetSnapshotPath(string gameId) =>
            CrossLinkProtocol.IsSafeId(gameId)
                ? Path.Combine(_snapshotsRoot, $"{gameId}.v1.json")
                : throw new ArgumentException("Unsafe CrossLink gameId.", nameof(gameId));

        public bool TryWriteSnapshot(
            string gameId,
            string gameBuild,
            long updatedAtUnix,
            long revision,
            JObject? data,
            out string? error)
        {
            error = null;
            if (!CrossLinkProtocol.IsSafeId(gameId)) { error = "invalid_game_id"; return false; }

            var doc = new JObject
            {
                ["schema"] = CrossLinkProtocol.SnapshotSchemaV1,
                ["game_id"] = gameId,
                ["game_build"] = gameBuild ?? string.Empty,
                ["updated_at_unix"] = updatedAtUnix > 0 ? updatedAtUnix : CrossLinkProtocol.UtcNowUnixSeconds(),
                ["revision"] = revision < 0 ? 0 : revision,
                ["data"] = data != null ? data.DeepClone() : new JObject()
            };

            var bytes = CrossLinkProtocol.Utf8NoBom.GetBytes(CrossLinkProtocol.SerializeCompact(doc));
            if (bytes.Length > CrossLinkProtocol.MaxSnapshotBytes) { error = "snapshot_too_large"; return false; }
            return CrossLinkProtocol.TryWriteAtomicBytes(GetSnapshotPath(gameId), bytes, out error);
        }

        public bool TryReadSnapshot(string gameId, out CrossLinkSnapshot? snapshot)
        {
            snapshot = null;
            if (!CrossLinkProtocol.IsSafeId(gameId)) return false;
            var path = GetSnapshotPath(gameId);
            if (!File.Exists(path) || !CrossLinkProtocol.TryReadBoundedUtf8(path, CrossLinkProtocol.MaxSnapshotBytes, out var raw))
                return false;
            if (!CrossLinkProtocol.TryParseObject(raw, out var doc) || doc == null) return false;
            if (!string.Equals(doc.Value<string>("schema"), CrossLinkProtocol.SnapshotSchemaV1, StringComparison.Ordinal)) return false;
            if (!string.Equals(doc.Value<string>("game_id"), gameId, StringComparison.Ordinal)) return false;

            snapshot = new CrossLinkSnapshot(
                gameId,
                doc.Value<string>("game_build") ?? string.Empty,
                doc.Value<long?>("updated_at_unix") ?? 0L,
                doc.Value<long?>("revision") ?? 0L,
                doc["data"] as JObject);
            return true;
        }
    }
}
