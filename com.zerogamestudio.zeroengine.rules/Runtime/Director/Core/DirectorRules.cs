using System;
using System.Collections.Generic;

namespace ZeroEngine.Director
{
    /// <summary>Bounded integer utility formula: 20*Need + 10*Evidence - 15*DuplicateRisk - 10*Cost.</summary>
    public static class DirectorUtilityScorer
    {
        public const int MaxNeed = 4;
        public const int MaxEvidence = 2;
        public const int MaxDuplicateRisk = 2;
        public const int MaxCost = 2;

        public static bool TryCompute(DirectorProposal proposal, out int score)
        {
            score = 0;
            if (proposal == null) return false;
            if (proposal.NeedScore < 0 || proposal.NeedScore > MaxNeed) return false;
            if (proposal.EvidenceScore < 0 || proposal.EvidenceScore > MaxEvidence) return false;
            if (proposal.DuplicateRiskScore < 0 || proposal.DuplicateRiskScore > MaxDuplicateRisk) return false;
            if (proposal.CostScore < 0 || proposal.CostScore > MaxCost) return false;

            score = 20 * proposal.NeedScore
                  + 10 * proposal.EvidenceScore
                  - 15 * proposal.DuplicateRiskScore
                  - 10 * proposal.CostScore;
            return true;
        }
    }

    /// <summary>Rolling combat-room quota and cooldown checks (counts both consumed spends and active reservations).</summary>
    public static class DirectorQuotaWindow
    {
        public static bool CanSpend(
            DirectorState state,
            DirectorProfile profile,
            string channel,
            int currentCombatRoom,
            out string rejectionCode)
        {
            rejectionCode = DirectorRejectionCode.None;
            if (state == null || profile == null)
            {
                rejectionCode = DirectorRejectionCode.MissingRequiredEvidence;
                return false;
            }

            int windowSize = Math.Max(1, profile.RollingWindowCombatRooms);
            int globalLimit = Math.Max(0, profile.MaxGlobalOptionalUsesPerWindow);
            int channelLimit = Math.Max(0, profile.MaxOptionalUsesPerChannelWindow);
            int cooldown = Math.Max(0, profile.CooldownCombatRooms);

            if (globalLimit == 0 || channelLimit == 0)
            {
                rejectionCode = DirectorRejectionCode.QuotaExhausted;
                return false;
            }

            int globalInWindow = CountInWindow(state.GlobalSpendCombatRooms, currentCombatRoom, windowSize);
            int channelInWindow = state.ChannelSpendCombatRooms.TryGetValue(channel ?? string.Empty, out var chList)
                ? CountInWindow(chList, currentCombatRoom, windowSize)
                : 0;

            int lastGlobalSpend = GetMaxRoom(state.GlobalSpendCombatRooms);
            int lastChannelSpend = chList != null ? GetMaxRoom(chList) : int.MinValue;

            // Active unconsumed reservations also occupy both global and channel budget & cooldown.
            foreach (var reservation in state.ReservationsByOpportunity.Values)
            {
                if (!reservation.IsActive || reservation.IsConsumed) continue;
                int room = reservation.CommittedCombatRoomIndex;
                if (IsWithinWindow(room, currentCombatRoom, windowSize))
                {
                    globalInWindow++;
                    if (string.Equals(reservation.Channel, channel, StringComparison.Ordinal))
                        channelInWindow++;
                }
                if (room > lastGlobalSpend) lastGlobalSpend = room;
                if (string.Equals(reservation.Channel, channel, StringComparison.Ordinal) && room > lastChannelSpend)
                    lastChannelSpend = room;
            }

            if (globalInWindow >= globalLimit || channelInWindow >= channelLimit)
            {
                rejectionCode = DirectorRejectionCode.QuotaExhausted;
                return false;
            }

            if (cooldown > 0)
            {
                if (lastGlobalSpend != int.MinValue && currentCombatRoom - lastGlobalSpend <= cooldown)
                {
                    rejectionCode = DirectorRejectionCode.CooldownActive;
                    return false;
                }
                if (lastChannelSpend != int.MinValue && currentCombatRoom - lastChannelSpend <= cooldown)
                {
                    rejectionCode = DirectorRejectionCode.CooldownActive;
                    return false;
                }
            }

            return true;
        }

        private static bool IsWithinWindow(int spendRoom, int currentRoom, int windowSize)
        {
            if (currentRoom < spendRoom) return true;
            return (currentRoom - spendRoom) < windowSize;
        }

        private static int CountInWindow(List<int> spendRooms, int currentRoom, int windowSize)
        {
            if (spendRooms == null || spendRooms.Count == 0) return 0;
            int count = 0;
            for (int i = 0; i < spendRooms.Count; i++)
            {
                if (IsWithinWindow(spendRooms[i], currentRoom, windowSize))
                    count++;
            }
            return count;
        }

        private static int GetMaxRoom(List<int> spendRooms)
        {
            if (spendRooms == null || spendRooms.Count == 0) return int.MinValue;
            int max = int.MinValue;
            for (int i = 0; i < spendRooms.Count; i++)
                if (spendRooms[i] > max) max = spendRooms[i];
            return max;
        }
    }

    /// <summary>
    /// Built-in Growth proposer for bounded within-tier candidate affinity when a player's chosen build line
    /// misses its reachable threshold across consecutive eligible initial free offers.
    /// </summary>
    public sealed class WithinTierAffinityProposer : IDirectorProposer
    {
        public const string DefaultProposerId = "growth.within-tier-affinity";

        public string ProposerId { get; }
        public int Priority { get; }

        public WithinTierAffinityProposer(string proposerId = DefaultProposerId, int priority = 100)
        {
            ProposerId = string.IsNullOrWhiteSpace(proposerId) ? DefaultProposerId : proposerId;
            Priority = priority;
        }

        public void CollectProposals(
            DirectorRunSnapshot snapshot,
            DirectorOpportunity opportunity,
            DirectorStateReadOnlyView state,
            DirectorProfile profile,
            IList<DirectorProposal> output)
        {
            if (snapshot == null || opportunity == null || state == null || profile == null || output == null)
                return;

            if (!string.Equals(opportunity.Channel, "growth", StringComparison.Ordinal))
                return;
            if (!opportunity.IsInitialFreeOffer || opportunity.IsPaidOrReroll || opportunity.IsFixedReward)
                return;
            if (string.IsNullOrWhiteSpace(snapshot.TargetKey) || !snapshot.HasReachableTargetCandidate)
                return;
            if (opportunity.TargetMatchingCandidateIds == null || opportunity.TargetMatchingCandidateIds.Count == 0)
                return;

            int misses = snapshot.TargetEligibleMissesOverride >= 0
                ? snapshot.TargetEligibleMissesOverride
                : state.GetConsecutiveMisses(snapshot.TargetKey);

            if (misses < Math.Max(1, profile.MinimumEligibleMisses))
                return;

            int need = misses >= profile.MinimumEligibleMisses + 2 ? 4 : (misses > profile.MinimumEligibleMisses ? 3 : 2);
            int evidence = snapshot.TargetProgressNextThreshold > snapshot.TargetProgressCurrent && snapshot.TargetProgressCurrent > 0
                ? 2
                : 1;
            int duplicateRisk = snapshot.GuaranteedSupportShownInRoom ? 2 : 0;
            int cost = 0;

            int requestedBps = Math.Max(10001, Math.Min(12500, profile.MaxRelativeWeightBasisPoints));
            if (profile.MaxRelativeWeightBasisPoints <= 10000)
                return;

            output.Add(new DirectorProposal
            {
                ProposalId = $"{ProposerId}:{opportunity.BuildStableKey()}:{snapshot.TargetKey}",
                ProposerId = ProposerId,
                Domain = opportunity.Domain,
                Channel = "growth",
                ReasonGroup = "growth_build_gap",
                ActionKind = DirectorActionKind.WithinTierAffinity,
                Priority = Priority,
                NeedScore = need,
                EvidenceScore = evidence,
                DuplicateRiskScore = duplicateRisk,
                CostScore = cost,
                RequestedWeightBasisPoints = requestedBps,
                TargetKey = snapshot.TargetKey,
                TargetCandidateIds = opportunity.TargetMatchingCandidateIds,
                ExpiresAtRoomEpoch = snapshot.CurrentRoomEpoch,
                Summary = $"Target '{snapshot.TargetKey}' missed {misses} eligible initial offers (progress {snapshot.TargetProgressCurrent}/{snapshot.TargetProgressNextThreshold}); propose within-tier weight {requestedBps / 10000.0:F2}x."
            });
        }
    }

    /// <summary>Safe bounded within-tier candidate weight helper; never modifies tier probability P(r).</summary>
    public static class DirectorWeightHelper
    {
        public static double GetCandidateMultiplier(
            DirectorDecisionPlan plan,
            string candidateId,
            int hardCapBasisPoints = 12500)
        {
            if (plan == null || !plan.ShouldModifyDomain || string.IsNullOrWhiteSpace(candidateId))
                return 1d;

            var proposal = plan.ApprovedProposal;
            if (proposal == null || proposal.ActionKind != DirectorActionKind.WithinTierAffinity)
                return 1d;

            var targets = proposal.TargetCandidateIds;
            if (targets == null || targets.Count == 0)
                return 1d;

            bool matched = false;
            for (int i = 0; i < targets.Count; i++)
            {
                if (string.Equals(targets[i], candidateId, StringComparison.Ordinal))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
                return 1d;

            int cap = Math.Max(10000, hardCapBasisPoints);
            int bps = Math.Max(10000, Math.Min(plan.EffectiveWeightBasisPoints, cap));
            return bps / 10000d;
        }
    }
}
