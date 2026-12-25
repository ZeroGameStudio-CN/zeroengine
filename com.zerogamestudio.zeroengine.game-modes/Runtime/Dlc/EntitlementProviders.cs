using System;
using System.Collections.Generic;

#nullable enable

namespace ZeroEngine.Dlc
{
    public sealed class CompositeDlcEntitlementService : IDlcEntitlementService
    {
        private readonly List<IDlcEntitlementService> _providers = new();
        private readonly Func<long> _utcNowUnixSeconds;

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
                _providers.Add(provider);
        }

        public bool RemoveProvider(IDlcEntitlementService? provider) =>
            provider != null && _providers.Remove(provider);

        public DlcEntitlement GetEntitlement(string? dlcId)
        {
            if (string.IsNullOrWhiteSpace(dlcId)) return DlcEntitlement.Unavailable;
            var now = _utcNowUnixSeconds();
            var bestOwnedNotInstalled = DlcEntitlement.Unavailable;
            for (var i = 0; i < _providers.Count; i++)
            {
                var candidate = _providers[i].GetEntitlement(dlcId);
                if (candidate.CanUseAt(now)) return candidate;
                if (!bestOwnedNotInstalled.Owned && candidate.IsOwnedAt(now))
                    bestOwnedNotInstalled = candidate;
            }
            return bestOwnedNotInstalled;
        }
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

        public bool IsReady => _isReady == null || SafeCall(_isReady);

        public void BindDirectDlc(string entitlementId, TExternalId externalId, string source = "store.dlc", bool requireInstalled = true)
        {
            if (!string.IsNullOrWhiteSpace(entitlementId))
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
            if (string.IsNullOrWhiteSpace(dlcId) || !IsReady) return DlcEntitlement.Unavailable;
            if (!_bindings.TryGetValue(dlcId.Trim(), out var b)) return DlcEntitlement.Unavailable;
            if (!SafeCall(() => _isOwned(b.ExternalId))) return DlcEntitlement.Unavailable;
            var installed = !b.RequireInstalled || _isInstalled == null || SafeCall(() => _isInstalled(b.ExternalId));
            return DlcEntitlement.Grant(b.Source, 0L, installed);
        }

        private static bool SafeCall(Func<bool> fn)
        {
            try { return fn(); }
            catch { return false; }
        }
    }
}
