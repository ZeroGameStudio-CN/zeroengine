using System;
using System.Globalization;

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Tracks one-time / per-year / daily claims for festival gifts and easter eggs.
    /// </summary>
    public sealed class FestivalClaimLedger
    {
        private readonly IFestivalClaimStore _store;
        private readonly string _keyPrefix;

        public FestivalClaimLedger(IFestivalClaimStore store = null, string keyPrefix = "festival.claim")
        {
            _store = store ?? new InMemoryFestivalClaimStore();
            _keyPrefix = string.IsNullOrWhiteSpace(keyPrefix) ? "festival.claim" : keyPrefix.Trim();
        }

        public string BuildKey(
            FestivalSnapshot snapshot,
            string festivalId,
            string claimId,
            FestivalClaimScope scope = FestivalClaimScope.PerFestivalYear)
        {
            string normalizedFestival = NormalizeSegment(festivalId);
            string normalizedClaim = NormalizeSegment(claimId);
            if (string.IsNullOrEmpty(normalizedFestival) || string.IsNullOrEmpty(normalizedClaim))
                return string.Empty;

            switch (scope)
            {
                case FestivalClaimScope.OnceEver:
                    return $"{_keyPrefix}.{normalizedFestival}.once.{normalizedClaim}";

                case FestivalClaimScope.Daily:
                {
                    DateTime date = snapshot?.EvaluatedDate ?? DateTime.Now.Date;
                    string formattedDate = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    return $"{_keyPrefix}.{normalizedFestival}.{formattedDate}.{normalizedClaim}";
                }

                case FestivalClaimScope.PerFestivalYear:
                default:
                {
                    int year = snapshot != null && snapshot.TryGetActive(festivalId, out var entry)
                        ? entry.OccurrenceYear
                        : (snapshot?.EvaluatedDate.Year ?? DateTime.Now.Year);
                    return $"{_keyPrefix}.{normalizedFestival}.{year.ToString(CultureInfo.InvariantCulture)}.{normalizedClaim}";
                }
            }
        }

        public bool IsClaimed(
            FestivalSnapshot snapshot,
            string festivalId,
            string claimId,
            FestivalClaimScope scope = FestivalClaimScope.PerFestivalYear)
        {
            string key = BuildKey(snapshot, festivalId, claimId, scope);
            if (string.IsNullOrEmpty(key))
                return false;
            if (_store.HasClaim(key))
                return true;

            string legacyKey = BuildLegacyDailyKeyIfDifferent(snapshot, festivalId, claimId, scope, key);
            return !string.IsNullOrEmpty(legacyKey) && _store.HasClaim(legacyKey);
        }

        /// <summary>
        /// Attempts to record a claim. Returns false if the snapshot is a debug/forced preview,
        /// the festival is inactive (when required), arguments are invalid, the claim was already
        /// recorded, or the underlying store rejected/did not make the write visible.
        /// </summary>
        public bool TryClaim(
            FestivalSnapshot snapshot,
            string festivalId,
            string claimId,
            FestivalClaimScope scope = FestivalClaimScope.PerFestivalYear,
            bool requireActiveFestival = true)
        {
            if (IsPreviewOrForced(snapshot, festivalId))
                return false;

            if (requireActiveFestival && (snapshot == null || !snapshot.IsActive(festivalId)))
                return false;

            string key = BuildKey(snapshot, festivalId, claimId, scope);
            if (string.IsNullOrEmpty(key) || IsClaimed(snapshot, festivalId, claimId, scope))
                return false;

            if (_store is IFestivalCheckedClaimStore checkedStore)
                return checkedStore.TrySetClaim(key) && _store.HasClaim(key);

            _store.SetClaim(key);
            return _store.HasClaim(key);
        }

        public void ResetClaim(
            FestivalSnapshot snapshot,
            string festivalId,
            string claimId,
            FestivalClaimScope scope = FestivalClaimScope.PerFestivalYear)
        {
            if (IsPreviewOrForced(snapshot, festivalId))
                return;

            string key = BuildKey(snapshot, festivalId, claimId, scope);
            if (string.IsNullOrEmpty(key))
                return;

            _store.ClearClaim(key);
            string legacyKey = BuildLegacyDailyKeyIfDifferent(snapshot, festivalId, claimId, scope, key);
            if (!string.IsNullOrEmpty(legacyKey))
                _store.ClearClaim(legacyKey);
        }

        internal static bool IsPreviewOrForced(FestivalSnapshot snapshot, string festivalId)
        {
            if (snapshot == null)
                return false;

            if (snapshot.IsDebugOverride || snapshot.PreferenceMode == FestivalPreferenceMode.Force || snapshot.IsForcedSnapshot)
                return true;

            if (snapshot.PrimaryFestival != null && snapshot.PrimaryFestival.IsForced)
                return true;

            if (snapshot.TryGetActive(festivalId, out var entry) && entry.IsForced)
                return true;

            for (int i = 0; i < snapshot.ActiveFestivals.Count; i++)
            {
                if (snapshot.ActiveFestivals[i].IsForced)
                    return true;
            }

            return false;
        }

        private string BuildLegacyDailyKeyIfDifferent(
            FestivalSnapshot snapshot,
            string festivalId,
            string claimId,
            FestivalClaimScope scope,
            string invariantKey)
        {
            if (scope != FestivalClaimScope.Daily)
                return string.Empty;

            string normalizedFestival = NormalizeSegment(festivalId);
            string normalizedClaim = NormalizeSegment(claimId);
            if (string.IsNullOrEmpty(normalizedFestival) || string.IsNullOrEmpty(normalizedClaim))
                return string.Empty;

            DateTime date = snapshot?.EvaluatedDate ?? DateTime.Now.Date;
            string legacyKey = $"{_keyPrefix}.{normalizedFestival}.{date.ToString("yyyyMMdd", CultureInfo.CurrentCulture)}.{normalizedClaim}";
            return string.Equals(legacyKey, invariantKey, StringComparison.OrdinalIgnoreCase) ? string.Empty : legacyKey;
        }

        private static string NormalizeSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            return value.Trim().ToLowerInvariant().Replace(' ', '_');
        }
    }
}
