using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

#nullable enable

namespace ZeroEngine.Dlc
{
    /// <summary>
    /// Zero-glue runtime session host for DLC entitlements.
    /// Maintains a frozen availability snapshot during active gameplay runs, while applying
    /// reactive entitlement refreshes immediately in menus, base hubs, or unready lobbies.
    /// </summary>
    public sealed class DlcSessionHost : IDisposable
    {
        private readonly ContentPackCatalog _catalog;
        private readonly IDlcEntitlementService _entitlementService;
        private readonly IReactiveDlcEntitlementService? _reactiveService;
        private readonly ContentAvailabilityService _liveAvailability;
        private readonly Func<bool> _isInActiveGameplay;
        private readonly Dictionary<string, ContentAvailabilityResult> _activeSnapshot = new(StringComparer.Ordinal);
        private bool _disposed;

        public event Action<int>? ActiveSnapshotChanged;
        public event Action? PendingUpdateDeferred;

        public DlcSessionHost(
            ContentPackCatalog catalog,
            IDlcEntitlementService entitlementService,
            Func<bool>? isInActiveGameplay = null,
            Func<long>? utcNowUnixSeconds = null)
        {
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _entitlementService = entitlementService ?? throw new ArgumentNullException(nameof(entitlementService));
            _reactiveService = entitlementService as IReactiveDlcEntitlementService;
            _liveAvailability = new ContentAvailabilityService(_catalog, _entitlementService, utcNowUnixSeconds);
            _isInActiveGameplay = isInActiveGameplay ?? (() => false);

            RebuildActiveSnapshot(raiseEvent: false);
            if (_reactiveService != null)
                _reactiveService.EntitlementsChanged += HandleEntitlementsChanged;
        }

        public ContentPackCatalog Catalog => _catalog;
        public IDlcEntitlementService EntitlementService => _entitlementService;
        public ContentAvailabilityService LiveAvailability => _liveAvailability;
        public int AvailabilityGeneration { get; private set; } = 1;
        public bool HasPendingEntitlementUpdate { get; private set; }
        public bool IsFrozenForGameplay => _isInActiveGameplay();

        /// <summary>
        /// Evaluates content availability against the currently active (gameplay-frozen) snapshot.
        /// Unknown pack IDs are evaluated live against the catalog so missing packs still report accurately.
        /// </summary>
        public ContentAvailabilityResult CanUseContent(string? contentPackId)
        {
            if (string.IsNullOrWhiteSpace(contentPackId))
                return new ContentAvailabilityResult(contentPackId, null, ContentAvailabilityStatus.MissingContentPack);

            string trimmed = contentPackId.Trim();
            if (_activeSnapshot.TryGetValue(trimmed, out var cached))
                return cached;

            return _liveAvailability.CanUseContent(trimmed);
        }

        /// <summary>
        /// Evaluates whether a catalog-registered paid asset is usable under the active (gameplay-frozen) snapshot.
        /// Unrestricted assets return Available; assets owned by a paid pack inherit that pack's frozen status.
        /// </summary>
        public ContentAvailabilityResult CanUseAsset(string? assetId)
        {
            if (!_catalog.TryGetOwnerPackForAsset(assetId, out var ownerPack))
                return new ContentAvailabilityResult(null, null, ContentAvailabilityStatus.Available, null, "unrestricted");

            return CanUseContent(ownerPack.ContentPackId);
        }

        public bool ShouldShowPurchasePrompt(string? contentPackId)
        {
            var result = CanUseContent(contentPackId);
            return !result.Available && result.Status == ContentAvailabilityStatus.DlcNotOwned;
        }

        public IReadOnlyList<string> GetAvailableContentPackIds(bool includeBaseGame = false)
        {
            var ids = new List<string>();
            for (var i = 0; i < _catalog.ContentPacks.Count; i++)
            {
                var def = _catalog.ContentPacks[i];
                if (def == null || string.IsNullOrWhiteSpace(def.ContentPackId))
                    continue;
                if (!includeBaseGame && def.IncludedInBaseGame)
                    continue;

                if (CanUseContent(def.ContentPackId).Available)
                    ids.Add(def.ContentPackId.Trim());
            }

            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        /// <summary>
        /// Computes a canonical SHA-256 digest of a sorted set of content pack IDs (e.g. official packs required by a run).
        /// Returns empty string when no non-empty pack IDs are provided.
        /// </summary>
        public static string ComputeContentPacksDigest(IEnumerable<string>? contentPackIds)
        {
            if (contentPackIds == null)
                return string.Empty;

            var normalized = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var raw in contentPackIds)
            {
                if (!string.IsNullOrWhiteSpace(raw))
                    normalized.Add(raw.Trim());
            }

            if (normalized.Count == 0)
                return string.Empty;

            string canonical = string.Join("\n", normalized);
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(canonical));
            var sb = new StringBuilder(hash.Length * 2);
            for (var i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        /// <summary>
        /// Requests a provider refresh. If gameplay is active and <paramref name="allowDuringGameplay"/> is false,
        /// the live entitlement cache updates immediately while the active gameplay snapshot stays frozen until
        /// <see cref="ApplyPendingUpdateIfSafe"/> is called back in menu/base/lobby.
        /// </summary>
        public bool Refresh(bool allowDuringGameplay = false)
        {
            if (_disposed)
                return false;

            _reactiveService?.Refresh();
            return SynchronizeSnapshot(allowDuringGameplay);
        }

        /// <summary>
        /// Applies any deferred entitlement update once gameplay has ended (menu, base, or unready lobby).
        /// </summary>
        public bool ApplyPendingUpdateIfSafe()
        {
            if (_disposed || !HasPendingEntitlementUpdate || _isInActiveGameplay())
                return false;

            return SynchronizeSnapshot(allowDuringGameplay: false);
        }

        public DlcSaveReconcileReport ReconcilePermanentSave(
            IEnumerable<string>? referencedContentPackIds,
            IEnumerable<string>? referencedModIds = null,
            ISet<string>? activeModIds = null)
        {
            return DlcSaveReconciler.EvaluatePermanentSave(
                _liveAvailability,
                referencedContentPackIds,
                referencedModIds,
                activeModIds);
        }

        public DlcSaveReconcileReport ReconcileActiveRun(
            IEnumerable<string>? requiredContentPackIds,
            IEnumerable<string>? requiredModIds = null,
            ISet<string>? activeModIds = null)
        {
            return DlcSaveReconciler.EvaluateActiveRun(
                _liveAvailability,
                requiredContentPackIds,
                requiredModIds,
                activeModIds);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_reactiveService != null)
                _reactiveService.EntitlementsChanged -= HandleEntitlementsChanged;
        }

        private void HandleEntitlementsChanged()
        {
            if (_disposed)
                return;

            if (_isInActiveGameplay())
            {
                if (SnapshotDiffersFromLive())
                {
                    HasPendingEntitlementUpdate = true;
                    PendingUpdateDeferred?.Invoke();
                }
                return;
            }

            SynchronizeSnapshot(allowDuringGameplay: false);
        }

        private bool SynchronizeSnapshot(bool allowDuringGameplay)
        {
            if (!allowDuringGameplay && _isInActiveGameplay())
            {
                if (SnapshotDiffersFromLive())
                {
                    HasPendingEntitlementUpdate = true;
                    PendingUpdateDeferred?.Invoke();
                }
                return false;
            }

            bool changed = RebuildActiveSnapshot(raiseEvent: true);
            HasPendingEntitlementUpdate = false;
            return changed;
        }

        private bool SnapshotDiffersFromLive()
        {
            for (var i = 0; i < _catalog.ContentPacks.Count; i++)
            {
                var def = _catalog.ContentPacks[i];
                if (def == null || string.IsNullOrWhiteSpace(def.ContentPackId))
                    continue;

                string id = def.ContentPackId.Trim();
                var live = _liveAvailability.CanUseContent(id);
                if (!_activeSnapshot.TryGetValue(id, out var existing) || !ResultsEqual(existing, live))
                    return true;
            }

            return false;
        }

        private bool RebuildActiveSnapshot(bool raiseEvent)
        {
            bool changed = false;
            var next = new Dictionary<string, ContentAvailabilityResult>(StringComparer.Ordinal);
            for (var i = 0; i < _catalog.ContentPacks.Count; i++)
            {
                var def = _catalog.ContentPacks[i];
                if (def == null || string.IsNullOrWhiteSpace(def.ContentPackId))
                    continue;

                string id = def.ContentPackId.Trim();
                if (next.ContainsKey(id))
                    continue;

                var live = _liveAvailability.CanUseContent(id);
                next[id] = live;
                if (!_activeSnapshot.TryGetValue(id, out var existing) || !ResultsEqual(existing, live))
                    changed = true;
            }

            if (_activeSnapshot.Count != next.Count)
                changed = true;

            _activeSnapshot.Clear();
            foreach (var kvp in next)
                _activeSnapshot[kvp.Key] = kvp.Value;

            if (changed && raiseEvent)
            {
                AvailabilityGeneration++;
                ActiveSnapshotChanged?.Invoke(AvailabilityGeneration);
            }

            return changed;
        }

        private static bool ResultsEqual(ContentAvailabilityResult a, ContentAvailabilityResult b)
        {
            return a.Status == b.Status &&
                   string.Equals(a.ContentPackId, b.ContentPackId, StringComparison.Ordinal) &&
                   string.Equals(a.RequiredDlcId, b.RequiredDlcId, StringComparison.Ordinal) &&
                   string.Equals(a.GrantedByEntitlementId, b.GrantedByEntitlementId, StringComparison.Ordinal) &&
                   string.Equals(a.GrantedBySource, b.GrantedBySource, StringComparison.Ordinal);
        }
    }
}
