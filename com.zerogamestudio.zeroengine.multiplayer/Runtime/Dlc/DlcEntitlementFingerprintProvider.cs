#if ZE_MULTIPLAYER_HAS_DLC
using System;
using System.Collections.Generic;
using System.Text;
using ZeroEngine.Dlc;
using ZeroEngine.Multiplayer.Protocol;

namespace ZeroEngine.Multiplayer.Dlc
{
    /// <summary>
    /// Exports deterministic DLC entitlement/installation state into <see cref="ContentFingerprintRegistry"/>
    /// for session handshake compatibility validation.
    /// </summary>
    public sealed class DlcEntitlementFingerprintProvider : IContentFingerprintProvider
    {
        public const string DefaultDomain = "ze.dlc";

        private readonly IDlcEntitlementService _service;
        private readonly string[] _dlcIds;

        public DlcEntitlementFingerprintProvider(
            IDlcEntitlementService service,
            IReadOnlyList<string> dlcIds,
            bool required = true,
            string domain = DefaultDomain)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            IsRequired = required;
            Domain = string.IsNullOrWhiteSpace(domain) ? DefaultDomain : domain.Trim();

            var unique = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (dlcIds != null)
            {
                for (int i = 0; i < dlcIds.Count; i++)
                {
                    string id = dlcIds[i]?.Trim();
                    if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
                        unique.Add(id);
                }
            }

            unique.Sort(StringComparer.Ordinal);
            _dlcIds = unique.ToArray();
        }

        public string Domain { get; }
        public bool IsRequired { get; }

        public ContentFingerprintEntry CaptureFingerprint()
        {
            if (_dlcIds.Length == 0)
            {
                return new ContentFingerprintEntry(
                    Domain,
                    MultiplayerHash.ComputeSha256Hex("ze.dlc.none"),
                    IsRequired,
                    "0 dlcs");
            }

            var sb = new StringBuilder(_dlcIds.Length * 48);
            int activeCount = 0;
            for (int i = 0; i < _dlcIds.Length; i++)
            {
                string id = _dlcIds[i];
                DlcEntitlement ent = _service.GetEntitlement(id);
                if (ent.CanUse) activeCount++;
                sb.Append(id)
                    .Append('=')
                    .Append(ent.Owned ? '1' : '0')
                    .Append(':')
                    .Append(ent.Installed ? '1' : '0')
                    .Append('\n');
            }

            return new ContentFingerprintEntry(
                Domain,
                MultiplayerHash.ComputeSha256Hex(sb.ToString()),
                IsRequired,
                $"{activeCount}/{_dlcIds.Length} usable");
        }
    }
}
#endif
