using System;
using System.Collections.Generic;
using System.Text;

namespace ZeroEngine.Multiplayer.Protocol
{
    public enum HandshakeRejectionCode : byte
    {
        None = 0,
        InvalidDescriptor = 1,
        ProtocolMajorMismatch = 2,
        MissingRequiredCapability = 3,
        RulesetMismatch = 4,
        RecoverySchemaMismatch = 5,
        ContentFingerprintMismatch = 6,
        MissingRequiredContentDomain = 7,
        BuildMismatch = 8,
        KickedByHost = 9,
        RoomDisbanded = 10
    }

    public readonly struct ContentFingerprintEntry : IEquatable<ContentFingerprintEntry>
    {
        public ContentFingerprintEntry(string domain, string fingerprint, bool required = true, string detail = null)
        {
            Domain = string.IsNullOrWhiteSpace(domain)
                ? throw new ArgumentException("Content fingerprint domain is required.", nameof(domain))
                : domain.Trim();
            Fingerprint = string.IsNullOrWhiteSpace(fingerprint)
                ? throw new ArgumentException("Content fingerprint value is required.", nameof(fingerprint))
                : fingerprint.Trim();
            Required = required;
            Detail = detail?.Trim() ?? string.Empty;
        }

        public string Domain { get; }
        public string Fingerprint { get; }
        public bool Required { get; }
        public string Detail { get; }
        public bool IsValid => !string.IsNullOrWhiteSpace(Domain) && !string.IsNullOrWhiteSpace(Fingerprint);

        public bool Equals(ContentFingerprintEntry other) =>
            string.Equals(Domain, other.Domain, StringComparison.Ordinal) &&
            string.Equals(Fingerprint, other.Fingerprint, StringComparison.Ordinal) &&
            Required == other.Required;

        public override bool Equals(object obj) => obj is ContentFingerprintEntry other && Equals(other);

        public override int GetHashCode() =>
            unchecked(((StringComparer.Ordinal.GetHashCode(Domain ?? string.Empty) * 397) ^
                       StringComparer.Ordinal.GetHashCode(Fingerprint ?? string.Empty)) * 397 ^ (Required ? 1 : 0));

        public static bool operator ==(ContentFingerprintEntry left, ContentFingerprintEntry right) => left.Equals(right);
        public static bool operator !=(ContentFingerprintEntry left, ContentFingerprintEntry right) => !left.Equals(right);
    }

    public interface IContentFingerprintProvider
    {
        string Domain { get; }
        bool IsRequired { get; }
        ContentFingerprintEntry CaptureFingerprint();
    }

    /// <summary>Collects domain fingerprints (mods, DLC, config, prefab catalogs) into one deterministic snapshot.</summary>
    public sealed class ContentFingerprintRegistry
    {
        private readonly Dictionary<string, IContentFingerprintProvider> _providers = new(StringComparer.Ordinal);

        public int Count => _providers.Count;

        public void Register(IContentFingerprintProvider provider)
        {
            if (provider == null)
                throw new ArgumentNullException(nameof(provider));
            if (string.IsNullOrWhiteSpace(provider.Domain))
                throw new ArgumentException("Provider domain is required.", nameof(provider));

            _providers[provider.Domain.Trim()] = provider;
        }

        public bool Unregister(string domain) =>
            !string.IsNullOrWhiteSpace(domain) && _providers.Remove(domain.Trim());

        public ContentFingerprintEntry[] CaptureAll()
        {
            if (_providers.Count == 0)
                return Array.Empty<ContentFingerprintEntry>();

            var list = new List<ContentFingerprintEntry>(_providers.Count);
            foreach (var provider in _providers.Values)
            {
                ContentFingerprintEntry entry = provider.CaptureFingerprint();
                if (!entry.IsValid)
                    throw new InvalidOperationException($"Fingerprint provider '{provider.Domain}' returned an invalid entry.");
                list.Add(entry);
            }

            list.Sort((a, b) => StringComparer.Ordinal.Compare(a.Domain, b.Domain));
            return list.ToArray();
        }

        public static string ComputeCompositeSha256(IReadOnlyList<ContentFingerprintEntry> entries)
        {
            if (entries == null || entries.Count == 0)
                return MultiplayerHash.ComputeSha256Hex("ze.content.empty");

            var sorted = new ContentFingerprintEntry[entries.Count];
            for (int i = 0; i < entries.Count; i++)
                sorted[i] = entries[i];
            Array.Sort(sorted, (a, b) => StringComparer.Ordinal.Compare(a.Domain, b.Domain));

            var sb = new StringBuilder(sorted.Length * 96);
            for (int i = 0; i < sorted.Length; i++)
            {
                ContentFingerprintEntry e = sorted[i];
                sb.Append(e.Domain)
                    .Append('=')
                    .Append(e.Fingerprint)
                    .Append('|')
                    .Append(e.Required ? '1' : '0')
                    .Append('\n');
            }

            return MultiplayerHash.ComputeSha256Hex(sb.ToString());
        }
    }

    /// <summary>Structured protocol descriptor replacing brittle single-integer protocol gates.</summary>
    public sealed class StructuredHandshakeDescriptor
    {
        public StructuredHandshakeDescriptor(
            int protocolMajor,
            int protocolMinor,
            string gameBuild,
            string rulesetId,
            int recoverySchemaVersion,
            ulong requiredCapabilities = 0ul,
            ulong optionalCapabilities = 0ul,
            IReadOnlyList<ContentFingerprintEntry> contentFingerprints = null)
        {
            ProtocolMajor = protocolMajor;
            ProtocolMinor = protocolMinor;
            GameBuild = gameBuild?.Trim() ?? string.Empty;
            RulesetId = rulesetId?.Trim() ?? string.Empty;
            RecoverySchemaVersion = recoverySchemaVersion;
            RequiredCapabilities = requiredCapabilities;
            OptionalCapabilities = optionalCapabilities;

            if (contentFingerprints == null || contentFingerprints.Count == 0)
            {
                ContentFingerprints = Array.Empty<ContentFingerprintEntry>();
            }
            else
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var copy = new ContentFingerprintEntry[contentFingerprints.Count];
                for (int i = 0; i < contentFingerprints.Count; i++)
                {
                    ContentFingerprintEntry entry = contentFingerprints[i];
                    if (!entry.IsValid || !seen.Add(entry.Domain))
                        throw new ArgumentException("Content fingerprints must be valid and have unique domains.", nameof(contentFingerprints));
                    copy[i] = entry;
                }

                Array.Sort(copy, (a, b) => StringComparer.Ordinal.Compare(a.Domain, b.Domain));
                ContentFingerprints = copy;
            }

            CompositeContentFingerprint = ContentFingerprintRegistry.ComputeCompositeSha256(ContentFingerprints);
        }

        public int ProtocolMajor { get; }
        public int ProtocolMinor { get; }
        public string GameBuild { get; }
        public string RulesetId { get; }
        public int RecoverySchemaVersion { get; }
        public ulong RequiredCapabilities { get; }
        public ulong OptionalCapabilities { get; }
        public IReadOnlyList<ContentFingerprintEntry> ContentFingerprints { get; }
        public string CompositeContentFingerprint { get; }

        public bool IsValid =>
            ProtocolMajor > 0 &&
            ProtocolMinor >= 0 &&
            !string.IsNullOrWhiteSpace(GameBuild) &&
            !string.IsNullOrWhiteSpace(RulesetId) &&
            RecoverySchemaVersion > 0;
    }

    public readonly struct HandshakePolicy
    {
        public HandshakePolicy(bool requireExactBuild = false, bool allowMinorSkew = true)
        {
            RequireExactBuild = requireExactBuild;
            AllowMinorSkew = allowMinorSkew;
        }

        public bool RequireExactBuild { get; }
        public bool AllowMinorSkew { get; }

        public static HandshakePolicy Default => new(requireExactBuild: false, allowMinorSkew: true);
        public static HandshakePolicy StrictBuild => new(requireExactBuild: true, allowMinorSkew: false);
    }

    public readonly struct HandshakeEvaluationResult
    {
        private HandshakeEvaluationResult(
            bool accepted,
            HandshakeRejectionCode rejectionCode,
            string mismatchDomain,
            ulong missingCapabilities,
            ulong negotiatedOptionalCapabilities,
            string diagnosticKey)
        {
            Accepted = accepted;
            RejectionCode = rejectionCode;
            MismatchDomain = mismatchDomain ?? string.Empty;
            MissingCapabilities = missingCapabilities;
            NegotiatedOptionalCapabilities = negotiatedOptionalCapabilities;
            DiagnosticKey = diagnosticKey ?? string.Empty;
        }

        public bool Accepted { get; }
        public HandshakeRejectionCode RejectionCode { get; }
        public string MismatchDomain { get; }
        public ulong MissingCapabilities { get; }
        public ulong NegotiatedOptionalCapabilities { get; }
        public string DiagnosticKey { get; }

        public static HandshakeEvaluationResult Accept(ulong negotiatedOptionalCapabilities) =>
            new(true, HandshakeRejectionCode.None, string.Empty, 0ul, negotiatedOptionalCapabilities, "mp.handshake.accepted");

        public static HandshakeEvaluationResult Reject(
            HandshakeRejectionCode code,
            string diagnosticKey,
            string mismatchDomain = "",
            ulong missingCapabilities = 0ul) =>
            new(false, code, mismatchDomain, missingCapabilities, 0ul, diagnosticKey);
    }

    /// <summary>Bidirectional structured handshake compatibility evaluator.</summary>
    public static class StructuredHandshakeEvaluator
    {
        public static HandshakeEvaluationResult Evaluate(
            StructuredHandshakeDescriptor client,
            StructuredHandshakeDescriptor server,
            HandshakePolicy policy)
        {
            if (client == null || server == null || !client.IsValid || !server.IsValid)
                return HandshakeEvaluationResult.Reject(HandshakeRejectionCode.InvalidDescriptor, "mp.handshake.invalid_descriptor");

            if (client.ProtocolMajor != server.ProtocolMajor)
                return HandshakeEvaluationResult.Reject(HandshakeRejectionCode.ProtocolMajorMismatch, "mp.handshake.protocol_mismatch");

            if (!policy.AllowMinorSkew && client.ProtocolMinor != server.ProtocolMinor)
                return HandshakeEvaluationResult.Reject(HandshakeRejectionCode.ProtocolMajorMismatch, "mp.handshake.protocol_minor_mismatch");

            if (policy.RequireExactBuild && !string.Equals(client.GameBuild, server.GameBuild, StringComparison.Ordinal))
                return HandshakeEvaluationResult.Reject(HandshakeRejectionCode.BuildMismatch, "mp.handshake.build_mismatch");

            if (!string.Equals(client.RulesetId, server.RulesetId, StringComparison.Ordinal))
                return HandshakeEvaluationResult.Reject(HandshakeRejectionCode.RulesetMismatch, "mp.handshake.ruleset_mismatch");

            if (client.RecoverySchemaVersion != server.RecoverySchemaVersion)
                return HandshakeEvaluationResult.Reject(HandshakeRejectionCode.RecoverySchemaMismatch, "mp.handshake.recovery_schema_mismatch");

            ulong clientAllCaps = client.RequiredCapabilities | client.OptionalCapabilities;
            ulong serverAllCaps = server.RequiredCapabilities | server.OptionalCapabilities;
            ulong missingOnClient = server.RequiredCapabilities & ~clientAllCaps;
            ulong missingOnServer = client.RequiredCapabilities & ~serverAllCaps;
            ulong missingCombined = missingOnClient | missingOnServer;
            if (missingCombined != 0ul)
            {
                return HandshakeEvaluationResult.Reject(
                    HandshakeRejectionCode.MissingRequiredCapability,
                    "mp.handshake.capability_mismatch",
                    missingCapabilities: missingCombined);
            }

            if (!TryValidateFingerprints(client.ContentFingerprints, server.ContentFingerprints, out HandshakeRejectionCode fpCode, out string mismatchDomain))
            {
                string key = fpCode == HandshakeRejectionCode.MissingRequiredContentDomain
                    ? "mp.handshake.content_domain_missing"
                    : "mp.handshake.content_mismatch";
                return HandshakeEvaluationResult.Reject(fpCode, key, mismatchDomain: mismatchDomain);
            }

            ulong negotiatedOptional = (client.OptionalCapabilities & server.OptionalCapabilities) |
                                       (client.RequiredCapabilities & server.OptionalCapabilities) |
                                       (server.RequiredCapabilities & client.OptionalCapabilities);
            return HandshakeEvaluationResult.Accept(negotiatedOptional);
        }

        private static bool TryValidateFingerprints(
            IReadOnlyList<ContentFingerprintEntry> clientEntries,
            IReadOnlyList<ContentFingerprintEntry> serverEntries,
            out HandshakeRejectionCode code,
            out string mismatchDomain)
        {
            code = HandshakeRejectionCode.None;
            mismatchDomain = string.Empty;

            var clientMap = new Dictionary<string, ContentFingerprintEntry>(clientEntries.Count, StringComparer.Ordinal);
            for (int i = 0; i < clientEntries.Count; i++)
                clientMap[clientEntries[i].Domain] = clientEntries[i];

            var serverMap = new Dictionary<string, ContentFingerprintEntry>(serverEntries.Count, StringComparer.Ordinal);
            for (int i = 0; i < serverEntries.Count; i++)
                serverMap[serverEntries[i].Domain] = serverEntries[i];

            // Verify every server-required domain exists and matches on client.
            for (int i = 0; i < serverEntries.Count; i++)
            {
                ContentFingerprintEntry serverEntry = serverEntries[i];
                if (!clientMap.TryGetValue(serverEntry.Domain, out ContentFingerprintEntry clientEntry))
                {
                    if (serverEntry.Required)
                    {
                        code = HandshakeRejectionCode.MissingRequiredContentDomain;
                        mismatchDomain = serverEntry.Domain;
                        return false;
                    }

                    continue;
                }

                if ((serverEntry.Required || clientEntry.Required) &&
                    !string.Equals(serverEntry.Fingerprint, clientEntry.Fingerprint, StringComparison.Ordinal))
                {
                    code = HandshakeRejectionCode.ContentFingerprintMismatch;
                    mismatchDomain = serverEntry.Domain;
                    return false;
                }
            }

            // Verify every client-required domain exists on server.
            for (int i = 0; i < clientEntries.Count; i++)
            {
                ContentFingerprintEntry clientEntry = clientEntries[i];
                if (clientEntry.Required && !serverMap.ContainsKey(clientEntry.Domain))
                {
                    code = HandshakeRejectionCode.MissingRequiredContentDomain;
                    mismatchDomain = clientEntry.Domain;
                    return false;
                }
            }

            return true;
        }
    }
}
