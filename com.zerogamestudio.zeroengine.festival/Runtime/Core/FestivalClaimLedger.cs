using System;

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
                    return $"{_keyPrefix}.{normalizedFestival}.{date:yyyyMMdd}.{normalizedClaim}";
                }

                case FestivalClaimScope.PerFestivalYear:
                default:
                {
                    int year = snapshot != null && snapshot.TryGetActive(festivalId, out var entry)
                        ? entry.OccurrenceYear
                        : (snapshot?.EvaluatedDate.Year ?? DateTime.Now.Year);
                    return $"{_keyPrefix}.{normalizedFestival}.{year}.{normalizedClaim}";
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
            return !string.IsNullOrEmpty(key) && _store.HasClaim(key);
        }

        /// <summary>
        /// Attempts to record a claim. Returns false if the festival is not active, arguments are invalid,
        /// or the claim was already recorded for the given scope.
        /// </summary>
        public bool TryClaim(
            FestivalSnapshot snapshot,
            string festivalId,
            string claimId,
            FestivalClaimScope scope = FestivalClaimScope.PerFestivalYear,
            bool requireActiveFestival = true)
        {
            if (requireActiveFestival && (snapshot == null || !snapshot.IsActive(festivalId)))
                return false;

            string key = BuildKey(snapshot, festivalId, claimId, scope);
            if (string.IsNullOrEmpty(key) || _store.HasClaim(key))
                return false;

            _store.SetClaim(key);
            return true;
        }

        public void ResetClaim(
            FestivalSnapshot snapshot,
            string festivalId,
            string claimId,
            FestivalClaimScope scope = FestivalClaimScope.PerFestivalYear)
        {
            string key = BuildKey(snapshot, festivalId, claimId, scope);
            if (!string.IsNullOrEmpty(key))
                _store.ClearClaim(key);
        }

        private static string NormalizeSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            return value.Trim().ToLowerInvariant().Replace(' ', '_');
        }
    }
}
