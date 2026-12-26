using System;
using System.Collections.Generic;

#nullable enable

namespace ZeroEngine.Dlc.Steam
{
    public interface ISteamDlcApi : IDisposable
    {
        bool IsReady { get; }
        event Action<uint>? DlcInstalled;
        bool IsSubscribedApp(uint appId);
        bool IsDlcInstalled(uint appId);
        bool TryOpenStoreOverlay(uint appId);
    }

    public readonly struct SteamDlcBinding
    {
        public SteamDlcBinding(string entitlementId, uint appId, bool requireInstalled = true, string source = "steam.dlc")
        {
            EntitlementId = (entitlementId ?? string.Empty).Trim();
            AppId = appId;
            RequireInstalled = requireInstalled;
            Source = string.IsNullOrWhiteSpace(source) ? "steam.dlc" : source.Trim();
        }

        public string EntitlementId { get; }
        public uint AppId { get; }
        public bool RequireInstalled { get; }
        public string Source { get; }
    }

    /// <summary>
    /// Reactive Steam DLC entitlement provider backed by <see cref="ISteamDlcApi"/>.
    /// Caches entitlements per bound ID, immediately updates on <see cref="ISteamDlcApi.DlcInstalled"/>
    /// or explicit <see cref="Refresh"/> (e.g. app focus regain), and returns
    /// <see cref="DlcEntitlementStatus.ProviderUnavailable"/> whenever Steam is uninitialized or throws.
    /// </summary>
    public sealed class SteamDlcEntitlementService : IReactiveDlcEntitlementService, IDisposable
    {
        private readonly ISteamDlcApi _api;
        private readonly bool _ownsApi;
        private readonly Dictionary<string, SteamDlcBinding> _bindings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DlcEntitlement> _cache = new(StringComparer.Ordinal);
        private bool _disposed;

        public event Action? EntitlementsChanged;

        public SteamDlcEntitlementService(
            ISteamDlcApi api,
            IEnumerable<SteamDlcBinding>? bindings = null,
            bool ownsApi = false)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _ownsApi = ownsApi;
            if (bindings != null)
            {
                foreach (var binding in bindings)
                    Bind(binding);
            }

            _api.DlcInstalled += HandleDlcInstalled;
            RebuildCache(raiseOnChange: false);
        }

        public bool IsSteamReady => !_disposed && TryCheckReady();

        public void Bind(SteamDlcBinding binding)
        {
            if (string.IsNullOrWhiteSpace(binding.EntitlementId) || binding.AppId == 0u)
                return;

            _bindings[binding.EntitlementId] = binding;
            _cache[binding.EntitlementId] = EvaluateLive(binding);
        }

        public void BindDirectDlc(string entitlementId, uint dlcAppId, bool requireInstalled = true, string source = "steam.dlc")
        {
            Bind(new SteamDlcBinding(entitlementId, dlcAppId, requireInstalled, source));
        }

        public void BindCrossApp(string entitlementId, uint externalAppId, string source = "steam.cross_app")
        {
            Bind(new SteamDlcBinding(entitlementId, externalAppId, requireInstalled: false, source));
        }

        public bool TryOpenStoreOverlayForEntitlement(string? entitlementId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(entitlementId))
                return false;
            if (!_bindings.TryGetValue(entitlementId.Trim(), out var binding))
                return false;
            return TryOpenStoreOverlay(binding.AppId);
        }

        public bool TryOpenStoreOverlay(uint appId)
        {
            if (_disposed || appId == 0u || !TryCheckReady())
                return false;
            try
            {
                return _api.TryOpenStoreOverlay(appId);
            }
            catch
            {
                return false;
            }
        }

        public DlcEntitlement GetEntitlement(string? dlcId)
        {
            if (_disposed || string.IsNullOrWhiteSpace(dlcId))
                return DlcEntitlement.Unavailable;

            string trimmed = dlcId.Trim();
            if (!_bindings.ContainsKey(trimmed))
                return DlcEntitlement.Unavailable;

            if (!TryCheckReady())
                return DlcEntitlement.ProviderUnavailable("steam.not_ready");

            return _cache.TryGetValue(trimmed, out var cached)
                ? cached
                : DlcEntitlement.Unavailable;
        }

        public void Refresh()
        {
            if (_disposed)
                return;
            RebuildCache(raiseOnChange: true);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _api.DlcInstalled -= HandleDlcInstalled;
            if (_ownsApi)
                _api.Dispose();
        }

        private void HandleDlcInstalled(uint appId)
        {
            if (_disposed)
                return;
            RebuildCache(raiseOnChange: true);
        }

        private void RebuildCache(bool raiseOnChange)
        {
            bool changed = false;
            foreach (var kvp in _bindings)
            {
                var next = EvaluateLive(kvp.Value);
                if (!_cache.TryGetValue(kvp.Key, out var previous) || !EntitlementsEqual(previous, next))
                {
                    _cache[kvp.Key] = next;
                    changed = true;
                }
            }

            if (changed && raiseOnChange)
                EntitlementsChanged?.Invoke();
        }

        private DlcEntitlement EvaluateLive(SteamDlcBinding binding)
        {
            if (!TryCheckReady())
                return DlcEntitlement.ProviderUnavailable("steam.not_ready");

            try
            {
                bool owned = _api.IsSubscribedApp(binding.AppId);
                if (!owned)
                    return DlcEntitlement.Unavailable;

                bool installed = !binding.RequireInstalled || _api.IsDlcInstalled(binding.AppId);
                return DlcEntitlement.Grant(binding.Source, 0L, installed);
            }
            catch
            {
                return DlcEntitlement.ProviderUnavailable(binding.Source);
            }
        }

        private bool TryCheckReady()
        {
            try
            {
                return _api.IsReady;
            }
            catch
            {
                return false;
            }
        }

        private static bool EntitlementsEqual(DlcEntitlement a, DlcEntitlement b)
        {
            return a.Owned == b.Owned &&
                   a.Installed == b.Installed &&
                   a.IsProviderUnavailable == b.IsProviderUnavailable &&
                   a.IsUnknown == b.IsUnknown &&
                   a.ExpiresAtUnix == b.ExpiresAtUnix &&
                   string.Equals(a.Source, b.Source, StringComparison.Ordinal);
        }
    }
}
