using System;
using UnityEngine;
using UnityEngine.Events;

namespace ZeroEngine.Festival.Unity
{
    public enum FestivalEasterEggResult
    {
        InactiveFestival = 0,
        Progressed = 1,
        Claimed = 2,
        AlreadyClaimed = 3,
        UnverifiedClock = 4,
        PreviewBlocked = 5,
        ClaimFailed = 6
    }

    /// <summary>
    /// Input-agnostic easter-egg state machine for standalone interactive holiday props
    /// (e.g. shake a Christmas tree N times, light a firework box, collect a red packet).
    /// Hosts invoke <see cref="Trigger"/> from their own interaction system.
    /// </summary>
    public sealed class FestivalEasterEggNode : MonoBehaviour
    {
        [Tooltip("Festival ID required for this easter egg. Leave empty to use the current PrimaryFestival.")]
        [SerializeField] private string festivalId;
        [Tooltip("Unique claim identifier within the festival, e.g. hub_tree_shake or firework_box.")]
        [SerializeField] private string claimId = "easter_egg";
        [SerializeField] private FestivalClaimScope claimScope = FestivalClaimScope.PerFestivalYear;
        [Tooltip("Number of Trigger() calls needed before recording the claim.")]
        [SerializeField, Min(1)] private int requiredTriggers = 1;
        [Tooltip("When false, Trigger() always fires OnClaimed after reaching requiredTriggers without recording a claim lock (useful for repeatable toys like firework boxes).")]
        [SerializeField] private bool claimOnce = true;
        [Tooltip("When true, blocks claiming unless the active festival clock is Verified (or in Debug override). Recommended for reward-bearing easter eggs.")]
        [SerializeField] private bool requireVerifiedClock;

        [SerializeField] private UnityEvent<int> onProgressed = new UnityEvent<int>();
        [SerializeField] private UnityEvent onClaimed = new UnityEvent();
        [SerializeField] private UnityEvent onAlreadyClaimed = new UnityEvent();

        private int _triggerCount;

        public string FestivalId => festivalId;
        public string ClaimId => claimId;
        public int TriggerCount => _triggerCount;
        public int RequiredTriggers => Mathf.Max(1, requiredTriggers);
        public bool RequireVerifiedClock => requireVerifiedClock;
        public UnityEvent<int> OnProgressed => onProgressed;
        public UnityEvent OnClaimed => onClaimed;
        public UnityEvent OnAlreadyClaimed => onAlreadyClaimed;

        public bool IsClaimed(FestivalService service = null)
        {
            FestivalService svc = service ?? FestivalRuntime.Service;
            string resolvedId = ResolveFestivalId(svc.Current);
            return !string.IsNullOrEmpty(resolvedId) &&
                   svc.Claims.IsClaimed(svc.Current, resolvedId, claimId, claimScope);
        }

        /// <summary>
        /// Advances the easter egg by one interaction and evaluates the claim ledger.
        /// </summary>
        public FestivalEasterEggResult Trigger(FestivalService service = null)
        {
            FestivalService svc = service ?? FestivalRuntime.Service;
            // Re-evaluate against the live clock and read the settled Current snapshot after any
            // synchronous OnChanged listeners finish, so invalidated anchors, reentrant downgrades,
            // or crossed midnights cannot authorize a reward from a stale snapshot.
            svc.Refresh();
            FestivalSnapshot snapshot = svc.Current;
            string resolvedId = ResolveFestivalId(snapshot);
            if (string.IsNullOrEmpty(resolvedId) || snapshot == null || !snapshot.TryGetActive(resolvedId, out var entry))
                return FestivalEasterEggResult.InactiveFestival;

            if (claimOnce && (entry.IsForced || snapshot.IsDebugOverride || snapshot.PreferenceMode == FestivalPreferenceMode.Force))
                return FestivalEasterEggResult.PreviewBlocked;

            if (requireVerifiedClock && !snapshot.IsDebugOverride && !snapshot.IsClockVerified)
                return FestivalEasterEggResult.UnverifiedClock;

            if (claimOnce && svc.Claims.IsClaimed(snapshot, resolvedId, claimId, claimScope))
            {
                onAlreadyClaimed?.Invoke();
                return FestivalEasterEggResult.AlreadyClaimed;
            }

            _triggerCount++;
            int needed = RequiredTriggers;
            if (_triggerCount < needed)
            {
                onProgressed?.Invoke(_triggerCount);
                return FestivalEasterEggResult.Progressed;
            }

            _triggerCount = 0;

            if (claimOnce)
            {
                if (!svc.Claims.TryClaim(snapshot, resolvedId, claimId, claimScope, requireActiveFestival: true))
                {
                    if (svc.Claims.IsClaimed(snapshot, resolvedId, claimId, claimScope))
                    {
                        onAlreadyClaimed?.Invoke();
                        return FestivalEasterEggResult.AlreadyClaimed;
                    }

                    return FestivalEasterEggResult.ClaimFailed;
                }
            }

            onClaimed?.Invoke();
            return FestivalEasterEggResult.Claimed;
        }

        public void ResetProgress() => _triggerCount = 0;

        public void ConfigureForScript(
            string targetFestivalId,
            string targetClaimId,
            int triggersRequired = 1,
            bool onceOnly = true,
            FestivalClaimScope scope = FestivalClaimScope.PerFestivalYear,
            bool verifiedClockRequired = false)
        {
            festivalId = targetFestivalId ?? string.Empty;
            claimId = targetClaimId ?? string.Empty;
            requiredTriggers = Mathf.Max(1, triggersRequired);
            claimOnce = onceOnly;
            claimScope = scope;
            requireVerifiedClock = verifiedClockRequired;
            _triggerCount = 0;
        }

        private string ResolveFestivalId(FestivalSnapshot snapshot)
        {
            if (!string.IsNullOrWhiteSpace(festivalId))
                return festivalId.Trim();
            return snapshot?.PrimaryFestivalId ?? string.Empty;
        }
    }
}
