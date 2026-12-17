#if ZE_MULTIPLAYER_HAS_MODSYSTEM
using System;
using System.Collections.Generic;
using System.Text;
using ZeroEngine.ModSystem;
using ZeroEngine.Multiplayer.Protocol;

namespace ZeroEngine.Multiplayer.ModSystem
{
    /// <summary>
    /// Produces a deterministic handshake fingerprint from active <see cref="ModManifest"/> entries
    /// so sessions reject mismatched mod sets before gameplay starts.
    /// </summary>
    public sealed class ModManifestFingerprintProvider : IContentFingerprintProvider
    {
        public const string DefaultDomain = "ze.mods";

        private readonly Func<IReadOnlyList<ModManifest>> _getManifests;
        private readonly bool _includeLoadOrder;

        public ModManifestFingerprintProvider(
            Func<IReadOnlyList<ModManifest>> getManifests,
            bool required = true,
            bool includeLoadOrder = false,
            string domain = DefaultDomain)
        {
            _getManifests = getManifests ?? throw new ArgumentNullException(nameof(getManifests));
            IsRequired = required;
            _includeLoadOrder = includeLoadOrder;
            Domain = string.IsNullOrWhiteSpace(domain) ? DefaultDomain : domain.Trim();
        }

        public string Domain { get; }
        public bool IsRequired { get; }

        public ContentFingerprintEntry CaptureFingerprint()
        {
            IReadOnlyList<ModManifest> manifests = _getManifests();
            var enabled = new List<ModManifest>();
            if (manifests != null)
            {
                for (int i = 0; i < manifests.Count; i++)
                {
                    ModManifest m = manifests[i];
                    if (m != null && m.Enabled && !string.IsNullOrWhiteSpace(m.Id))
                        enabled.Add(m);
                }
            }

            if (enabled.Count == 0)
            {
                return new ContentFingerprintEntry(
                    Domain,
                    MultiplayerHash.ComputeSha256Hex("ze.mods.none"),
                    IsRequired,
                    "0 mods");
            }

            if (_includeLoadOrder)
            {
                enabled.Sort((a, b) =>
                {
                    int cmp = a.LoadOrder.CompareTo(b.LoadOrder);
                    return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Id, b.Id);
                });
            }
            else
            {
                enabled.Sort((a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
            }

            var sb = new StringBuilder(enabled.Count * 64);
            for (int i = 0; i < enabled.Count; i++)
            {
                ModManifest m = enabled[i];
                sb.Append(m.Id.Trim())
                    .Append('@')
                    .Append(m.Version?.Trim() ?? string.Empty);
                if (_includeLoadOrder)
                    sb.Append('#').Append(m.LoadOrder);
                sb.Append('\n');
            }

            return new ContentFingerprintEntry(
                Domain,
                MultiplayerHash.ComputeSha256Hex(sb.ToString()),
                IsRequired,
                $"{enabled.Count} mods");
        }
    }
}
#endif
