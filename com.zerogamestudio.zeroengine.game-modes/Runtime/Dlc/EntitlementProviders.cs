using System;
using System.Collections.Generic;

#nullable enable

namespace ZeroEngine.Dlc
{
    public sealed class CompositeDlcEntitlementService : IReactiveDlcEntitlementService
    {
        private readonly List<IDlcEntitlementService> _providers = new();
        private readonly Func<long> _utcNowUnixSeconds;

        public event Action? EntitlementsChanged;

        public CompositeDlcEntitlementService(
            IEnumerable<IDlcEntitlementService>? providers = null,
            Func<long>? utcNowUnixSeconds = null)
        {
            _utcNowUnixSeconds = utcNowUnixSeconds ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (providers != null)
            {
                foreach (var provider in providers) AddProvider(provider);
            }
        }

        public void AddProvider(IDlcEntitlementService? provider)
        {
            if (provider != null && !ReferenceEquals(provider, this) && !_providers.Contains(provider))
            {
                _providers.Add(provider);
                if (provider is IReactiveDlcEntitlementService reactive)
                    reactive.EntitlementsChanged += HandleChildChanged;
            }
        }

        public bool RemoveProvider(IDlcEntitlementService? provider)
        {
            if (provider == null || !_providers.Remove(provider))
                return false;
            if (provider is IReactiveDlcEntitlementService reactive)
                reactive.EntitlementsChanged -= HandleChildChanged;
            return true;
        }

        public void Refresh()
        {
            for (var i = 0; i < _providers.Count; i++)
            {
                if (_providers[i] is IReactiveDlcEntitlementService reactive)
                    reactive.Refresh();
            }
        }

        public DlcEntitlement GetEntitlement(string? dlcId)
        {
            if (string.IsNullOrWhiteSpace(dlcId)) return DlcEntitlement.Unavailable;
            if (_providers.Count == 0) return DlcEntitlement.ProviderUnavailable();

            var now = _utcNowUnixSeconds();
            DlcEntitlement? bestOwnedNotInstalled = null;
            DlcEntitlement? bestProviderUnavailable = null;
            DlcEntitlement? bestUnknown = null;
            DlcEntitlement? bestExpired = null;

            for (var i = 0; i < _providers.Count; i++)
            {
                var candidate = _providers[i].GetEntitlement(dlcId);
                switch (candidate.GetStatusAt(now))
                {
                    case DlcEntitlementStatus.Usable:
                        return candidate;
                    case DlcEntitlementStatus.OwnedNotInstalled:
                        bestOwnedNotInstalled ??= candidate;
                        break;
                    case DlcEntitlementStatus.ProviderUnavailable:
                        bestProviderUnavailable ??= candidate;
                        break;
                    case DlcEntitlementStatus.Unknown:
                        bestUnknown ??= candidate;
                        break;
                    case DlcEntitlementStatus.Expired:
                        bestExpired ??= candidate;
                        break;
                }
            }

            if (bestOwnedNotInstalled.HasValue) return bestOwnedNotInstalled.Value;
            if (bestProviderUnavailable.HasValue) return bestProviderUnavailable.Value;
            if (bestUnknown.HasValue) return bestUnknown.Value;
            if (bestExpired.HasValue) return bestExpired.Value;
            return DlcEntitlement.Unavailable;
        }

        private void HandleChildChanged() => EntitlementsChanged?.Invoke();
    }

    public sealed class MappedDlcEntitlementService<TExternalId> : IDlcEntitlementService
    {
        private readonly struct Binding
        {
            public readonly TExternalId ExternalId;
            public readonly string Source;
            public readonly bool RequireInstalled;
            public Binding(TExternalId externalId, string source, bool requireInstalled)
            {
                ExternalId = externalId;
                Source = source;
                RequireInstalled = requireInstalled;
            }
        }

        private readonly Dictionary<string, Binding> _bindings = new(StringComparer.Ordinal);
        private readonly Func<TExternalId, bool> _isOwned;
        private readonly Func<TExternalId, bool>? _isInstalled;
        private readonly Func<bool>? _isReady;

        public MappedDlcEntitlementService(
            Func<TExternalId, bool> isOwned,
            Func<TExternalId, bool>? isInstalled = null,
            Func<bool>? isReady = null)
        {
            _isOwned = isOwned ?? throw new ArgumentNullException(nameof(isOwned));
            _isInstalled = isInstalled;
            _isReady = isReady;
        }

        public bool IsReady => _isReady == null || TrySafeCall(_isReady, out var ready) && ready;

        public void BindDirectDlc(string entitlementId, TExternalId externalId, string source = "store.dlc", bool requireInstalled = true)
        {
            if (string.IsNullOrWhiteSpace(entitlementId))
                return;
            if (requireInstalled && _isInstalled == null)
                throw new InvalidOperationException(
                    $"Direct DLC binding '{entitlementId}' requires an isInstalled delegate when requireInstalled is true.");
            _bindings[entitlementId.Trim()] = new Binding(externalId, source, requireInstalled);
        }

        public void BindCrossApp(string entitlementId, TExternalId externalAppId, string source = "store.cross_app")
        {
            if (!string.IsNullOrWhiteSpace(entitlementId))
                _bindings[entitlementId.Trim()] = new Binding(externalAppId, source, false);
        }

        public bool RemoveBinding(string? entitlementId) =>
            !string.IsNullOrWhiteSpace(entitlementId) && _bindings.Remove(entitlementId.Trim());

        public DlcEntitlement GetEntitlement(string? dlcId)
        {
            if (string.IsNullOrWhiteSpace(dlcId))
                return DlcEntitlement.Unavailable;
            if (!IsReady)
                return DlcEntitlement.ProviderUnavailable("mapped.not_ready");
            if (!_bindings.TryGetValue(dlcId.Trim(), out var b))
                return DlcEntitlement.Unavailable;
            if (!TrySafeCall(() => _isOwned(b.ExternalId), out var owned))
                return DlcEntitlement.ProviderUnavailable(b.Source);
            if (!owned)
                return DlcEntitlement.Unavailable;

            bool installed = true;
            if (b.RequireInstalled)
            {
                if (_isInstalled == null)
                    return DlcEntitlement.ProviderUnavailable(b.Source);
                if (!TrySafeCall(() => _isInstalled(b.ExternalId), out installed))
                    return DlcEntitlement.ProviderUnavailable(b.Source);
            }

            return DlcEntitlement.Grant(b.Source, 0L, installed);
        }

        private static bool TrySafeCall(Func<bool> fn, out bool result)
        {
            try
            {
                result = fn();
                return true;
            }
            catch
            {
                result = false;
                return false;
            }
        }
    }
}
