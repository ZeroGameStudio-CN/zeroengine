using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;

#nullable enable

namespace ZeroEngine.CrossLink
{
    public interface ICrossLinkGrantVerifier
    {
        bool Verify(string keyId, byte[] canonicalPayloadUtf8, string signature);
    }

    public sealed class CrossLinkGrant
    {
        public CrossLinkGrant(
            string grantId,
            string sourceGame,
            string targetGame,
            string rewardId,
            long issuedAtUnix,
            IReadOnlyDictionary<string, string>? metadata = null,
            string? keyId = null,
            string? signature = null)
        {
            GrantId = grantId ?? string.Empty;
            SourceGame = sourceGame ?? string.Empty;
            TargetGame = targetGame ?? string.Empty;
            RewardId = rewardId ?? string.Empty;
            IssuedAtUnix = issuedAtUnix;
            KeyId = keyId ?? string.Empty;
            Signature = signature ?? string.Empty;
            Metadata = metadata != null
                ? new Dictionary<string, string>(metadata, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public string GrantId { get; }
        public string SourceGame { get; }
        public string TargetGame { get; }
        public string RewardId { get; }
        public long IssuedAtUnix { get; }
        public string KeyId { get; }
        public string Signature { get; }
        public bool IsSigned => !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(Signature);
        public IReadOnlyDictionary<string, string> Metadata { get; }
        public string ReceiptKey => $"{SourceGame}:{GrantId}";

        public string BuildCanonicalSigningPayload()
        {
            var metaObj = new JObject();
            foreach (var kv in Metadata) metaObj[kv.Key] = kv.Value;
            return string.Join("\n",
                CrossLinkProtocol.GrantSchemaV1,
                GrantId,
                SourceGame,
                TargetGame,
                RewardId,
                IssuedAtUnix.ToString(CultureInfo.InvariantCulture),
                KeyId,
                CrossLinkProtocol.SerializeCanonicalSorted(metaObj));
        }
    }

    public sealed class CrossLinkGrantMailbox
    {
        private readonly string _grantsRoot;
        private readonly string _claimsRoot;
        private readonly ICrossLinkGrantVerifier? _signatureVerifier;
        private readonly bool _requireSignature;
        private readonly Func<string, bool>? _sourceOwnershipGuard;

        public CrossLinkGrantMailbox(
            string? rootDirectory = null,
            ICrossLinkGrantVerifier? signatureVerifier = null,
            bool requireSignature = false,
            Func<string, bool>? sourceOwnershipGuard = null)
        {
            var root = CrossLinkProtocol.ResolveRootDirectory(rootDirectory);
            _grantsRoot = Path.Combine(root, "grants");
            _claimsRoot = Path.Combine(root, "claimed");
            _signatureVerifier = signatureVerifier;
            _requireSignature = requireSignature;
            _sourceOwnershipGuard = sourceOwnershipGuard;
        }

        public bool TryWriteGrant(CrossLinkGrant grant, out string? error)
        {
            error = null;
            if (grant == null || !CrossLinkProtocol.IsSafeId(grant.GrantId) ||
                !CrossLinkProtocol.IsSafeId(grant.SourceGame) || !CrossLinkProtocol.IsSafeId(grant.TargetGame) ||
                !CrossLinkProtocol.IsSafeId(grant.RewardId) || grant.IssuedAtUnix <= 0)
            {
                error = "invalid_grant";
                return false;
            }

            var metaObj = new JObject();
            foreach (var kv in grant.Metadata) metaObj[kv.Key] = kv.Value;
            var doc = new JObject
            {
                ["schema"] = CrossLinkProtocol.GrantSchemaV1,
                ["grant_id"] = grant.GrantId,
                ["source_game"] = grant.SourceGame,
                ["target_game"] = grant.TargetGame,
                ["reward_id"] = grant.RewardId,
                ["issued_at_unix"] = grant.IssuedAtUnix,
                ["metadata"] = metaObj
            };
            if (grant.IsSigned)
            {
                doc["key_id"] = grant.KeyId;
                doc["signature"] = grant.Signature;
            }

            var bytes = CrossLinkProtocol.Utf8NoBom.GetBytes(CrossLinkProtocol.SerializeCompact(doc));
            if (bytes.Length > CrossLinkProtocol.MaxGrantBytes) { error = "grant_too_large"; return false; }
            var filePath = Path.Combine(_grantsRoot, grant.TargetGame, $"{grant.SourceGame}__{grant.GrantId}.v1.json");
            return CrossLinkProtocol.TryWriteAtomicBytes(filePath, bytes, out error);
        }

        public HashSet<string> ReadClaimedReceiptKeys(string targetGame)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (!CrossLinkProtocol.IsSafeId(targetGame)) return set;
            var path = Path.Combine(_claimsRoot, $"{targetGame}.v1.json");
            if (!File.Exists(path) || !CrossLinkProtocol.TryReadBoundedUtf8(path, CrossLinkProtocol.MaxSnapshotBytes, out var raw))
                return set;
            if (!CrossLinkProtocol.TryParseObject(raw, out var doc) || doc == null) return set;
            if (doc["claimed"] is JArray arr)
                foreach (var t in arr) if (t.Type == JTokenType.String) set.Add(t.Value<string>()!);
            return set;
        }

        public bool TryMarkClaimed(string targetGame, string receiptKey, out string? error)
        {
            error = null;
            if (!CrossLinkProtocol.IsSafeId(targetGame) || string.IsNullOrWhiteSpace(receiptKey))
            {
                error = "invalid_claim";
                return false;
            }
            var set = ReadClaimedReceiptKeys(targetGame);
            if (!set.Add(receiptKey)) return true;
            var sorted = new List<string>(set);
            sorted.Sort(StringComparer.Ordinal);
            var doc = new JObject
            {
                ["schema"] = CrossLinkProtocol.ClaimLedgerSchemaV1,
                ["target_game"] = targetGame,
                ["updated_at_unix"] = CrossLinkProtocol.UtcNowUnixSeconds(),
                ["claimed"] = new JArray(sorted)
            };
            var path = Path.Combine(_claimsRoot, $"{targetGame}.v1.json");
            return CrossLinkProtocol.TryWriteAtomicBytes(path, CrossLinkProtocol.Utf8NoBom.GetBytes(CrossLinkProtocol.SerializeCompact(doc)), out error);
        }

        public IReadOnlyList<CrossLinkGrant> ReadPendingGrants(
            string targetGame,
            ISet<string>? claimedReceiptKeys = null)
        {
            var result = new List<CrossLinkGrant>();
            if (!CrossLinkProtocol.IsSafeId(targetGame)) return result;
            var targetDir = Path.Combine(_grantsRoot, targetGame);
            if (!Directory.Exists(targetDir)) return result;

            var ledger = claimedReceiptKeys ?? ReadClaimedReceiptKeys(targetGame);
            var files = Directory.GetFiles(targetDir, "*.v1.json", SearchOption.TopDirectoryOnly);
            Array.Sort(files, StringComparer.Ordinal);
            for (var i = 0; i < files.Length; i++)
            {
                if (!TryReadAndVerifyGrant(files[i], targetGame, out var grant) || grant == null) continue;
                if (ledger.Contains(grant.ReceiptKey)) continue;
                result.Add(grant);
            }
            return result;
        }

        private bool TryReadAndVerifyGrant(string path, string expectedTargetGame, out CrossLinkGrant? grant)
        {
            grant = null;
            if (!CrossLinkProtocol.TryReadBoundedUtf8(path, CrossLinkProtocol.MaxGrantBytes, out var raw)) return false;
            if (!CrossLinkProtocol.TryParseObject(raw, out var doc) || doc == null) return false;
            if (!string.Equals(doc.Value<string>("schema"), CrossLinkProtocol.GrantSchemaV1, StringComparison.Ordinal)) return false;

            var grantId = doc.Value<string>("grant_id");
            var sourceGame = doc.Value<string>("source_game");
            var targetGame = doc.Value<string>("target_game");
            var rewardId = doc.Value<string>("reward_id");
            var issuedAt = doc.Value<long?>("issued_at_unix") ?? 0L;
            if (!CrossLinkProtocol.IsSafeId(grantId) || !CrossLinkProtocol.IsSafeId(sourceGame) ||
                !string.Equals(targetGame, expectedTargetGame, StringComparison.Ordinal) ||
                !CrossLinkProtocol.IsSafeId(rewardId) || issuedAt <= 0)
                return false;

            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            if (doc["metadata"] is JObject md)
                foreach (var p in md.Properties())
                    if (p.Value.Type == JTokenType.String) metadata[p.Name] = p.Value.Value<string>() ?? string.Empty;

            var parsed = new CrossLinkGrant(
                grantId!, sourceGame!, targetGame!, rewardId!, issuedAt, metadata,
                doc.Value<string>("key_id"), doc.Value<string>("signature"));

            if (_sourceOwnershipGuard != null)
            {
                bool allowed;
                try { allowed = _sourceOwnershipGuard(parsed.SourceGame); }
                catch { allowed = false; }
                if (!allowed) return false;
            }

            if (_requireSignature || parsed.IsSigned)
            {
                if (!parsed.IsSigned || _signatureVerifier == null) return false;
                bool ok;
                try { ok = _signatureVerifier.Verify(parsed.KeyId, CrossLinkProtocol.Utf8NoBom.GetBytes(parsed.BuildCanonicalSigningPayload()), parsed.Signature); }
                catch { ok = false; }
                if (!ok) return false;
            }

            grant = parsed;
            return true;
        }
    }
}
