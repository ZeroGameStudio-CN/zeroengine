using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Controls how scene-level festival presentation components (<see cref="FestivalMountPoint"/>,
    /// <see cref="FestivalActiveToggle"/>, <see cref="FestivalVisualSwap"/>) resolve which festival
    /// to display, without mutating <see cref="FestivalService"/> calendar state, preferences, or claim ledgers.
    /// </summary>
    public enum FestivalPresentationOverrideMode : byte
    {
        /// <summary>Follow the local <see cref="FestivalRuntime.Current"/> calendar snapshot.</summary>
        FollowLocalCalendar = 0,
        /// <summary>Display a specific festival presentation (e.g. mirroring a multiplayer host's base).</summary>
        ForceFestival = 1,
        /// <summary>Suppress festival presentation components within the lease scope.</summary>
        SuppressAll = 2
    }

    /// <summary>
    /// Immutable presentation-only policy applied by an active <see cref="FestivalPresentationLease"/>.
    /// Completely game- and housing-agnostic so <c>ZeroEngine.Festival</c> keeps zero dependency on higher-level packages.
    /// </summary>
    public readonly struct FestivalPresentationPolicy
    {
        private readonly bool _hasScope;

        public FestivalPresentationOverrideMode Mode { get; }
        public string ForcedFestivalId { get; }
        public bool ForcedIsPeakDay { get; }
        public Transform ScopeRoot { get; }
        public IReadOnlyList<string> SuppressedMountSlotIds { get; }

        /// <summary>
        /// True when this policy was scoped to a Unity Transform that has since been destroyed,
        /// so it must never degrade into a global lease.
        /// </summary>
        internal bool IsScopeDestroyed => _hasScope && ScopeRoot == null;

        public FestivalPresentationPolicy(
            FestivalPresentationOverrideMode mode,
            string forcedFestivalId = null,
            bool forcedIsPeakDay = false,
            Transform scopeRoot = null,
            IReadOnlyCollection<string> suppressedMountSlotIds = null)
        {
            Mode = mode;
            ForcedFestivalId = (forcedFestivalId ?? string.Empty).Trim();
            ForcedIsPeakDay = forcedIsPeakDay;
            _hasScope = !ReferenceEquals(scopeRoot, null);
            ScopeRoot = scopeRoot;

            if (suppressedMountSlotIds != null && suppressedMountSlotIds.Count > 0)
            {
                var copy = new List<string>(suppressedMountSlotIds.Count);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string id in suppressedMountSlotIds)
                {
                    string trimmed = (id ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                        copy.Add(trimmed);
                }
                SuppressedMountSlotIds = copy.AsReadOnly();
            }
            else
            {
                SuppressedMountSlotIds = Array.Empty<string>();
            }
        }

        public static FestivalPresentationPolicy FollowLocal(
            Transform scopeRoot = null,
            IReadOnlyCollection<string> suppressedMountSlotIds = null) =>
            new FestivalPresentationPolicy(FestivalPresentationOverrideMode.FollowLocalCalendar, null, false, scopeRoot, suppressedMountSlotIds);

        public static FestivalPresentationPolicy Force(
            string festivalId,
            bool isPeakDay = false,
            Transform scopeRoot = null,
            IReadOnlyCollection<string> suppressedMountSlotIds = null) =>
            string.IsNullOrWhiteSpace(festivalId)
                ? Suppress(scopeRoot, suppressedMountSlotIds)
                : new FestivalPresentationPolicy(FestivalPresentationOverrideMode.ForceFestival, festivalId, isPeakDay, scopeRoot, suppressedMountSlotIds);

        public static FestivalPresentationPolicy Suppress(
            Transform scopeRoot = null,
            IReadOnlyCollection<string> suppressedMountSlotIds = null) =>
            new FestivalPresentationPolicy(FestivalPresentationOverrideMode.SuppressAll, null, false, scopeRoot, suppressedMountSlotIds);

        internal bool MatchesTransform(Transform target)
        {
            if (_hasScope)
            {
                if (ScopeRoot == null || target == null)
                    return false;
                return target == ScopeRoot || target.IsChildOf(ScopeRoot);
            }
            return true;
        }

        internal bool SuppressesSlot(string slotId)
        {
            if (string.IsNullOrWhiteSpace(slotId) || SuppressedMountSlotIds == null || SuppressedMountSlotIds.Count == 0)
                return false;
            string trimmed = slotId.Trim();
            for (int i = 0; i < SuppressedMountSlotIds.Count; i++)
            {
                if (string.Equals(SuppressedMountSlotIds[i], trimmed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Reversible, disposable lease registered on <see cref="FestivalPresentationControl"/>.
    /// </summary>
    public sealed class FestivalPresentationLease : IDisposable
    {
        private FestivalPresentationPolicy _policy;
        private bool _disposed;

        internal FestivalPresentationLease(FestivalPresentationPolicy policy)
        {
            _policy = policy;
        }

        public FestivalPresentationPolicy Policy => _policy;
        public bool IsDisposed => _disposed;

        public void Update(FestivalPresentationPolicy nextPolicy)
        {
            if (_disposed)
                return;
            _policy = nextPolicy;
            FestivalPresentationControl.EnsureLeaseRegistered(this);
            FestivalPresentationControl.NotifyChanged();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            FestivalPresentationControl.RemoveLease(this);
        }
    }

    /// <summary>
    /// Optional runtime presentation arbiter for scene-level festival components.
    /// Zero-overhead when unused; never mutates calendar rules, player preferences, or reward claim ledgers.
    /// </summary>
    public static class FestivalPresentationControl
    {
        private static readonly List<FestivalPresentationLease> _leases = new List<FestivalPresentationLease>();

        public static event Action OnPresentationPolicyChanged;

        public static bool HasActiveLeases
        {
            get
            {
                PruneDestroyedScopedLeases();
                return _leases.Count > 0;
            }
        }

        public static FestivalPresentationLease PushLease(FestivalPresentationPolicy policy)
        {
            PruneDestroyedScopedLeases();
            var lease = new FestivalPresentationLease(policy);
            if (!policy.IsScopeDestroyed)
                _leases.Add(lease);
            NotifyChanged();
            return lease;
        }

        internal static void EnsureLeaseRegistered(FestivalPresentationLease lease)
        {
            if (lease == null || lease.IsDisposed)
                return;
            if (lease.Policy.IsScopeDestroyed)
            {
                _leases.Remove(lease);
                return;
            }
            if (!_leases.Contains(lease))
                _leases.Add(lease);
        }

        private static void PruneDestroyedScopedLeases()
        {
            for (int i = _leases.Count - 1; i >= 0; i--)
            {
                var lease = _leases[i];
                if (lease == null || lease.IsDisposed || lease.Policy.IsScopeDestroyed)
                    _leases.RemoveAt(i);
            }
        }

        internal static void RemoveLease(FestivalPresentationLease lease)
        {
            if (lease != null && _leases.Remove(lease))
                NotifyChanged();
        }

        internal static void NotifyChanged() => OnPresentationPolicyChanged?.Invoke();

        internal static void ResetStaticState()
        {
            _leases.Clear();
            OnPresentationPolicyChanged = null;
        }

        public static bool IsMountSlotSuppressed(string slotId, Transform componentTransform)
        {
            PruneDestroyedScopedLeases();
            if (_leases.Count == 0 || string.IsNullOrWhiteSpace(slotId))
                return false;

            for (int i = _leases.Count - 1; i >= 0; i--)
            {
                var policy = _leases[i].Policy;
                if (!policy.MatchesTransform(componentTransform))
                    continue;
                if (policy.Mode == FestivalPresentationOverrideMode.SuppressAll)
                    return true;
                if (policy.SuppressesSlot(slotId))
                    return true;
            }

            return false;
        }

        public static FestivalSnapshot ResolveEffectiveSnapshot(FestivalSnapshot localSnapshot, Transform componentTransform)
        {
            PruneDestroyedScopedLeases();
            if (_leases.Count == 0)
                return localSnapshot;

            for (int i = _leases.Count - 1; i >= 0; i--)
            {
                var policy = _leases[i].Policy;
                if (!policy.MatchesTransform(componentTransform))
                    continue;

                DateTime date = localSnapshot != null ? localSnapshot.EvaluatedDate : DateTime.UtcNow.Date;
                FestivalPreferenceMode pref = localSnapshot != null ? localSnapshot.PreferenceMode : FestivalPreferenceMode.Auto;
                bool isDebug = localSnapshot != null && localSnapshot.IsDebugOverride;
                FestivalClockSource clockSource = localSnapshot != null ? localSnapshot.ClockSource : FestivalClockSource.OfflineLocal;
                FestivalClockTrust clockTrust = localSnapshot != null ? localSnapshot.ClockTrust : FestivalClockTrust.UnverifiedOffline;

                switch (policy.Mode)
                {
                    case FestivalPresentationOverrideMode.SuppressAll:
                        return new FestivalSnapshot(date, pref, isDebug, null, Array.Empty<FestivalActiveEntry>(), clockSource, clockTrust);

                    case FestivalPresentationOverrideMode.ForceFestival:
                        if (string.IsNullOrEmpty(policy.ForcedFestivalId))
                            return new FestivalSnapshot(date, pref, isDebug, null, Array.Empty<FestivalActiveEntry>(), clockSource, clockTrust);

                        string displayName = policy.ForcedFestivalId;
                        int priority = 100;
                        if (FestivalRuntime.Catalog != null &&
                            FestivalRuntime.Catalog.TryGetDefinition(policy.ForcedFestivalId, out var def) &&
                            def != null)
                        {
                            displayName = def.DisplayName;
                            priority = def.Priority;
                        }

                        var forcedEntry = new FestivalActiveEntry(
                            policy.ForcedFestivalId,
                            displayName,
                            priority,
                            exclusivePrimary: true,
                            occurrenceYear: date.Year,
                            startDate: date,
                            endDate: date,
                            peakDate: date,
                            isPeakDay: policy.ForcedIsPeakDay,
                            isForced: true);
                        return new FestivalSnapshot(date, pref, isDebug, forcedEntry, new[] { forcedEntry }, clockSource, clockTrust);

                    case FestivalPresentationOverrideMode.FollowLocalCalendar:
                    default:
                        return localSnapshot;
                }
            }

            return localSnapshot;
        }
    }
}
