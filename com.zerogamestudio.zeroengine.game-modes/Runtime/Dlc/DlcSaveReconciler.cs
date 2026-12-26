using System;
using System.Collections.Generic;

#nullable enable

namespace ZeroEngine.Dlc
{
    /// <summary>
    /// High-level save reconciliation action for missing or temporarily unavailable DLC/Mod content.
    /// Permanent saves preserve locked entries in <see cref="DormantLocked"/> instead of deleting data;
    /// active runs block resumption with <see cref="BlockedRunResume"/> so players can restore access or abandon safely.
    /// </summary>
    public enum DlcSaveReconcileAction
    {
        Usable = 0,
        DormantLocked = 1,
        BlockedRunResume = 2
    }

    public enum DlcSaveReconcileCause
    {
        None = 0,
        MissingMod = 1,
        NotOwned = 2,
        NotInstalled = 3,
        ProviderUnavailable = 4,
        Expired = 5,
        UnknownContent = 6,
        InvalidCatalog = 7
    }

    public sealed class DlcSaveReconcileItem
    {
        public DlcSaveReconcileItem(
            string contentId,
            bool isModContent,
            DlcSaveReconcileAction action,
            DlcSaveReconcileCause cause,
            string? requiredDlcId = null,
            string? detail = null)
        {
            ContentId = contentId ?? string.Empty;
            IsModContent = isModContent;
            Action = action;
            Cause = cause;
            RequiredDlcId = string.IsNullOrWhiteSpace(requiredDlcId) ? null : requiredDlcId;
            Detail = string.IsNullOrWhiteSpace(detail) ? null : detail;
        }

        public string ContentId { get; }
        public bool IsModContent { get; }
        public DlcSaveReconcileAction Action { get; }
        public DlcSaveReconcileCause Cause { get; }
        public string? RequiredDlcId { get; }
        public string? Detail { get; }
    }

    public sealed class DlcSaveReconcileReport
    {
        private readonly List<DlcSaveReconcileItem> _items;
        private readonly List<string> _missingModIds;
        private readonly List<string> _unavailablePackIds;

        public DlcSaveReconcileReport(
            DlcSaveReconcileAction action,
            List<DlcSaveReconcileItem> items,
            List<string> missingModIds,
            List<string> unavailablePackIds,
            bool hasProviderUnavailable)
        {
            Action = action;
            _items = items ?? new List<DlcSaveReconcileItem>();
            _missingModIds = missingModIds ?? new List<string>();
            _unavailablePackIds = unavailablePackIds ?? new List<string>();
            HasProviderUnavailable = hasProviderUnavailable;
        }

        public DlcSaveReconcileAction Action { get; }
        public IReadOnlyList<DlcSaveReconcileItem> Items => _items;
        public IReadOnlyList<string> MissingModIds => _missingModIds;
        public IReadOnlyList<string> UnavailablePackIds => _unavailablePackIds;
        public bool HasProviderUnavailable { get; }
        public bool HasBlockedRun => Action == DlcSaveReconcileAction.BlockedRunResume;
        public bool HasDormantContent => Action == DlcSaveReconcileAction.DormantLocked;
        public bool IsUsable => Action == DlcSaveReconcileAction.Usable;
    }

    /// <summary>
    /// Stateless save reconciler implementing the 3-action x 7-cause matrix for permanent saves and active runs.
    /// Never deletes player ownership/progression records when a platform provider is temporarily unavailable.
    /// </summary>
    public static class DlcSaveReconciler
    {
        public static DlcSaveReconcileReport EvaluatePermanentSave(
            ContentAvailabilityService availability,
            IEnumerable<string>? referencedContentPackIds,
            IEnumerable<string>? referencedModIds = null,
            ISet<string>? activeModIds = null)
        {
            return Evaluate(
                availability,
                referencedContentPackIds,
                referencedModIds,
                activeModIds,
                unavailableAction: DlcSaveReconcileAction.DormantLocked);
        }

        public static DlcSaveReconcileReport EvaluateActiveRun(
            ContentAvailabilityService availability,
            IEnumerable<string>? requiredContentPackIds,
            IEnumerable<string>? requiredModIds = null,
            ISet<string>? activeModIds = null)
        {
            return Evaluate(
                availability,
                requiredContentPackIds,
                requiredModIds,
                activeModIds,
                unavailableAction: DlcSaveReconcileAction.BlockedRunResume);
        }

        private static DlcSaveReconcileReport Evaluate(
            ContentAvailabilityService availability,
            IEnumerable<string>? contentPackIds,
            IEnumerable<string>? modIds,
            ISet<string>? activeModIds,
            DlcSaveReconcileAction unavailableAction)
        {
            if (availability == null) throw new ArgumentNullException(nameof(availability));

            var items = new List<DlcSaveReconcileItem>();
            var missingMods = new List<string>();
            var unavailablePacks = new List<string>();
            var seenPacks = new HashSet<string>(StringComparer.Ordinal);
            var seenMods = new HashSet<string>(StringComparer.Ordinal);
            var worstAction = DlcSaveReconcileAction.Usable;
            bool hasProviderUnavailable = false;

            if (contentPackIds != null)
            {
                foreach (var rawPackId in contentPackIds)
                {
                    if (string.IsNullOrWhiteSpace(rawPackId))
                        continue;

                    string packId = rawPackId.Trim();
                    if (!seenPacks.Add(packId))
                        continue;

                    var result = availability.CanUseContent(packId);
                    if (result.Available)
                    {
                        items.Add(new DlcSaveReconcileItem(
                            packId,
                            isModContent: false,
                            action: DlcSaveReconcileAction.Usable,
                            cause: DlcSaveReconcileCause.None,
                            requiredDlcId: result.RequiredDlcId));
                        continue;
                    }

                    var cause = MapStatusToCause(result.Status);
                    if (cause == DlcSaveReconcileCause.ProviderUnavailable)
                        hasProviderUnavailable = true;

                    unavailablePacks.Add(packId);
                    worstAction = MaxAction(worstAction, unavailableAction);
                    items.Add(new DlcSaveReconcileItem(
                        packId,
                        isModContent: false,
                        action: unavailableAction,
                        cause: cause,
                        requiredDlcId: result.RequiredDlcId,
                        detail: result.Status.ToString()));
                }
            }

            if (modIds != null)
            {
                foreach (var rawModId in modIds)
                {
                    if (string.IsNullOrWhiteSpace(rawModId))
                        continue;

                    string modId = rawModId.Trim();
                    if (!seenMods.Add(modId))
                        continue;

                    bool isActive = activeModIds != null && activeModIds.Contains(modId);
                    if (isActive)
                    {
                        items.Add(new DlcSaveReconcileItem(
                            modId,
                            isModContent: true,
                            action: DlcSaveReconcileAction.Usable,
                            cause: DlcSaveReconcileCause.None));
                        continue;
                    }

                    missingMods.Add(modId);
                    worstAction = MaxAction(worstAction, unavailableAction);
                    items.Add(new DlcSaveReconcileItem(
                        modId,
                        isModContent: true,
                        action: unavailableAction,
                        cause: DlcSaveReconcileCause.MissingMod,
                        detail: "mod_not_active"));
                }
            }

            return new DlcSaveReconcileReport(
                worstAction,
                items,
                missingMods,
                unavailablePacks,
                hasProviderUnavailable);
        }

        public static DlcSaveReconcileCause MapStatusToCause(ContentAvailabilityStatus status)
        {
            return status switch
            {
                ContentAvailabilityStatus.Available => DlcSaveReconcileCause.None,
                ContentAvailabilityStatus.DlcNotOwned => DlcSaveReconcileCause.NotOwned,
                ContentAvailabilityStatus.DlcNotInstalled => DlcSaveReconcileCause.NotInstalled,
                ContentAvailabilityStatus.ProviderUnavailable => DlcSaveReconcileCause.ProviderUnavailable,
                ContentAvailabilityStatus.EntitlementExpired => DlcSaveReconcileCause.Expired,
                ContentAvailabilityStatus.MissingContentPack => DlcSaveReconcileCause.UnknownContent,
                ContentAvailabilityStatus.Unknown => DlcSaveReconcileCause.UnknownContent,
                ContentAvailabilityStatus.InvalidContentPack => DlcSaveReconcileCause.InvalidCatalog,
                _ => DlcSaveReconcileCause.UnknownContent
            };
        }

        private static DlcSaveReconcileAction MaxAction(DlcSaveReconcileAction current, DlcSaveReconcileAction candidate)
        {
            return (int)candidate > (int)current ? candidate : current;
        }
    }
}
