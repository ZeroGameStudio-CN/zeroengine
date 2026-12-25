using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Director
{
    /// <summary>
    /// Single per-run cross-module director coordinator.
    /// Exposes pure Decide(), state-checked Reserve(), authoritative Reduce(receipt), and deterministic Replay().
    /// </summary>
    public sealed class DirectorSession
    {
        private readonly List<IDirectorProposer> _proposers = new();
        private readonly List<DirectorTraceRecord> _trace = new();
        private readonly Dictionary<string, DirectorTraceRecord> _traceByOpportunity = new(StringComparer.Ordinal);

        public DirectorProfile Profile { get; }
        public DirectorState State { get; }
        public IReadOnlyList<DirectorTraceRecord> Trace => _trace;

        public DirectorSession(DirectorProfile profile, DirectorState initialState = null, string runId = null)
        {
            Profile = (profile ?? DirectorProfile.CreateDefaultDisabled()).Clone();
            State = initialState != null
                ? initialState.Clone()
                : new DirectorState
                {
                    RunId = runId ?? string.Empty,
                    RuleVersion = Profile.RuleVersion
                };
            if (!string.IsNullOrWhiteSpace(runId) && string.IsNullOrEmpty(State.RunId))
                State.RunId = runId;
        }

        public void RegisterProposer(IDirectorProposer proposer)
        {
            if (proposer == null || string.IsNullOrWhiteSpace(proposer.ProposerId))
                throw new ArgumentException("Director proposer with stable ProposerId is required.", nameof(proposer));
            for (int i = 0; i < _proposers.Count; i++)
            {
                if (string.Equals(_proposers[i].ProposerId, proposer.ProposerId, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Duplicate director proposer ID: {proposer.ProposerId}");
            }
            _proposers.Add(proposer);
        }

        public DirectorDecisionPlan EvaluateOpportunity(DirectorRunSnapshot snapshot, DirectorOpportunity opportunity)
        {
            if (snapshot == null || opportunity == null)
                return CreateUnchangedPlan(string.Empty, 0, string.Empty, Profile.ComputeRuleDigest(),
                    DirectorDecisionKind.BlockedByConstraint, DirectorRejectionCode.MissingRequiredEvidence,
                    "Missing snapshot or opportunity.", Profile.Mode == DirectorExecutionMode.ShadowOnly);

            string opKey = opportunity.BuildStableKey();
            if (!State.OpportunitySequences.TryGetValue(opKey, out int seq))
            {
                seq = State.NextLogicalSequence++;
                State.OpportunitySequences[opKey] = seq;
            }

            if (State.TryGetReservation(opKey, out var existingReservation) && existingReservation.IsActive)
                return existingReservation.Plan;

            DirectorDecisionPlan plan = Decide(snapshot, opportunity, State, Profile, _proposers, seq);
            AppendTrace(new DirectorTraceRecord(
                seq,
                snapshot.CommittedCombatRooms,
                snapshot.CurrentRoomId,
                opKey,
                Profile.Mode,
                plan));
            return plan;
        }

        public bool TryReserve(
            DirectorDecisionPlan plan,
            int expectedStateRevision,
            int expectedOfferRevision,
            int committedCombatRoom,
            out DirectorReservation reservation,
            out string rejectionCode)
        {
            reservation = null;
            rejectionCode = DirectorRejectionCode.None;

            if (plan == null || plan.ApprovedProposal == null)
            {
                rejectionCode = DirectorRejectionCode.NoProposals;
                return false;
            }
            if (Profile.Mode != DirectorExecutionMode.ExecuteBounded || plan.IsShadowOnly)
            {
                rejectionCode = DirectorRejectionCode.ShadowModeNoReservation;
                return false;
            }
            if (!plan.ShouldModifyDomain)
            {
                rejectionCode = plan.ReasonCode;
                return false;
            }
            if (State.StateRevision != expectedStateRevision)
            {
                rejectionCode = DirectorRejectionCode.StateRevisionMismatch;
                return false;
            }

            string opKey = plan.OpportunityKey;
            if (State.TryGetReservation(opKey, out var existing))
            {
                if (existing.IsActive)
                {
                    reservation = existing;
                    return true;
                }
                rejectionCode = DirectorRejectionCode.UnresolvedPendingOrConflict;
                return false;
            }

            if (!DirectorQuotaWindow.CanSpend(State, Profile, plan.ApprovedProposal.Channel, committedCombatRoom, out rejectionCode))
                return false;

            State.StateRevision++;
            string resId = $"res:{State.RunId}:{plan.LogicalSequence}:{State.StateRevision}";
            reservation = new DirectorReservation(
                resId,
                opKey,
                plan.ApprovedProposal.Channel,
                plan.ApprovedProposal.ReasonGroup,
                committedCombatRoom,
                State.StateRevision,
                expectedOfferRevision,
                plan);
            State.ReservationsByOpportunity[opKey] = reservation;

            if (_traceByOpportunity.TryGetValue(opKey, out var traceRecord))
                traceRecord.ReservationId = resId;

            return true;
        }

        public bool ApplyReceipt(DirectorReceipt receipt)
        {
            if (receipt == null) return false;
            bool ok = Reduce(State, Profile, receipt);
            if (!string.IsNullOrWhiteSpace(receipt.OpportunityKey)
                && _traceByOpportunity.TryGetValue(receipt.OpportunityKey, out var traceRecord))
            {
                traceRecord.Receipts.Add(receipt);
                if (!string.IsNullOrWhiteSpace(receipt.Summary))
                    traceRecord.ObservedOutcomeSummary = receipt.Summary;
            }
            return ok;
        }

        /// <summary>Pure deterministic decision function with zero RNG consumption and proposer registration-order invariance.</summary>
        public static DirectorDecisionPlan Decide(
            DirectorRunSnapshot snapshot,
            DirectorOpportunity opportunity,
            DirectorState state,
            DirectorProfile profile,
            IReadOnlyList<IDirectorProposer> proposers,
            int logicalSequence = 1)
        {
            string ruleDigest = profile != null ? profile.ComputeRuleDigest() : string.Empty;
            string opKey = opportunity != null ? opportunity.BuildStableKey() : string.Empty;
            string inputDigest = DirectorDigest.ComputeHex(
                snapshot != null ? snapshot.ComputeDigest() : string.Empty,
                opportunity != null ? opportunity.ComputeDigest() : string.Empty,
                state != null ? state.StateRevision.ToString() : "0");

            if (profile == null || profile.Mode == DirectorExecutionMode.Disabled)
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.Unchanged, DirectorRejectionCode.Disabled,
                    "Director profile is disabled.", isShadowOnly: false);
            }

            bool isShadow = profile.Mode == DirectorExecutionMode.ShadowOnly;

            if (snapshot == null || opportunity == null || state == null || !snapshot.HasRequiredEvidence)
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.BlockedByConstraint, DirectorRejectionCode.MissingRequiredEvidence,
                    "Missing required snapshot/opportunity evidence.", isShadow);
            }

            if (opportunity.HasAlreadyFrozenResult)
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.Unchanged, DirectorRejectionCode.AlreadyFrozen,
                    "Opportunity already has a frozen domain result.", isShadow);
            }

            string channel = opportunity.Channel ?? string.Empty;
            if (state.IsChannelConflicted(channel))
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.BlockedByConflict, DirectorRejectionCode.UnresolvedPendingOrConflict,
                    $"Channel '{channel}' is frozen due to an unresolved receipt conflict.", isShadow);
            }

            if (state.TryGetReservation(opKey, out var existingRes) && existingRes.IsActive && !existingRes.IsConsumed)
            {
                return existingRes.Plan;
            }

            // Hard mode & run context boundaries.
            bool restrictedRun = snapshot.IsLeaderboardEligible || snapshot.IsMultiplayer || snapshot.IsLoadedLegacySave;
            if (!isShadow)
            {
                if (restrictedRun)
                {
                    return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                        DirectorDecisionKind.BlockedByConstraint, DirectorRejectionCode.RestrictedRunContext,
                        "Execute mode is forbidden on leaderboard, multiplayer, or loaded legacy runs.", false);
                }

                if (profile.AllowedExecuteRunModes == null
                    || !profile.AllowedExecuteRunModes.Contains(snapshot.ModeId, StringComparer.Ordinal))
                {
                    return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                        DirectorDecisionKind.BlockedByConstraint, DirectorRejectionCode.ModeForbidden,
                        $"Run mode '{snapshot.ModeId}' is not in AllowedExecuteRunModes.", false);
                }
            }
            else if (restrictedRun && !profile.AllowShadowObservationInRestrictedRuns)
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.BlockedByConstraint, DirectorRejectionCode.RestrictedRunContext,
                    "Shadow observation disabled for restricted runs.", true);
            }

            if (!opportunity.IsInitialFreeOffer || opportunity.IsPaidOrReroll || opportunity.IsFixedReward)
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.Unchanged, DirectorRejectionCode.OpportunityNotEligible,
                    "Only eligible initial free offers can receive optional director support.", isShadow);
            }

            if (profile.SuppressOnGuaranteedSupportInRoom
                && (snapshot.GuaranteedSupportShownInRoom || state.HasGuaranteedSupportInRoom(snapshot.CurrentRoomEpoch)))
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.Unchanged, DirectorRejectionCode.AlreadySupported,
                    "Strong guaranteed support was already presented in this room; optional support yields.", isShadow);
            }

            if (!DirectorQuotaWindow.CanSpend(state, profile, channel, snapshot.CommittedCombatRooms, out string quotaRejection))
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.Unchanged, quotaRejection,
                    quotaRejection == DirectorRejectionCode.CooldownActive
                        ? "Rolling combat-room cooldown is active."
                        : "Rolling combat-room quota window is exhausted.",
                    isShadow);
            }

            // Collect proposals in deterministic sorted ProposerId order.
            var rawProposals = new List<DirectorProposal>();
            if (proposers != null && proposers.Count > 0)
            {
                var sortedProposers = new List<IDirectorProposer>(proposers.Count);
                for (int i = 0; i < proposers.Count; i++)
                    if (proposers[i] != null) sortedProposers.Add(proposers[i]);
                sortedProposers.Sort((a, b) => string.CompareOrdinal(a.ProposerId, b.ProposerId));

                var readOnlyView = new DirectorStateReadOnlyView(state);
                for (int i = 0; i < sortedProposers.Count; i++)
                    sortedProposers[i].CollectProposals(snapshot, opportunity, readOnlyView, profile, rawProposals);
            }

            if (rawProposals.Count == 0)
            {
                return CreateUnchangedPlan(opKey, logicalSequence, inputDigest, ruleDigest,
                    DirectorDecisionKind.Unchanged, DirectorRejectionCode.NoProposals,
                    "No proposer requested intervention.", isShadow);
            }

            // Validate and score every proposal; reject duplicates, unknown actions, out-of-bounds weights/scores.
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var evaluations = new List<DirectorProposalEvaluation>(rawProposals.Count);
            var acceptedCandidates = new List<(DirectorProposal Proposal, int Utility)>();

            for (int i = 0; i < rawProposals.Count; i++)
            {
                var p = rawProposals[i];
                if (p == null || string.IsNullOrWhiteSpace(p.ProposalId))
                {
                    evaluations.Add(new DirectorProposalEvaluation(p, 0, false,
                        DirectorRejectionCode.MissingRequiredEvidence, "Proposal missing ProposalId."));
                    continue;
                }
                if (!seenIds.Add(p.ProposalId))
                {
                    evaluations.Add(new DirectorProposalEvaluation(p, 0, false,
                        DirectorRejectionCode.DuplicateProposalId, $"Duplicate ProposalId '{p.ProposalId}'."));
                    continue;
                }
                if (profile.AllowedChannels == null || !profile.AllowedChannels.Contains(p.Channel, StringComparer.Ordinal))
                {
                    evaluations.Add(new DirectorProposalEvaluation(p, 0, false,
                        DirectorRejectionCode.ChannelDisallowed, $"Channel '{p.Channel}' not allowed."));
                    continue;
                }
                if (p.ActionKind == DirectorActionKind.None
                    || profile.AllowedActions == null
                    || !profile.AllowedActions.Contains(p.ActionKind)
                    || opportunity.AllowedActions == null
                    || !opportunity.AllowedActions.Contains(p.ActionKind))
                {
                    evaluations.Add(new DirectorProposalEvaluation(p, 0, false,
                        DirectorRejectionCode.UnknownOrDisallowedAction, $"Action '{p.ActionKind}' not permitted."));
                    continue;
                }
                if (p.ActionKind == DirectorActionKind.WithinTierAffinity
                    && (p.RequestedWeightBasisPoints <= 10000 || p.RequestedWeightBasisPoints > profile.MaxRelativeWeightBasisPoints))
                {
                    evaluations.Add(new DirectorProposalEvaluation(p, 0, false,
                        DirectorRejectionCode.WeightCapExceeded,
                        $"Requested weight {p.RequestedWeightBasisPoints} bps outside (10000, {profile.MaxRelativeWeightBasisPoints}]."));
                    continue;
                }
                if (!DirectorUtilityScorer.TryCompute(p, out int utility))
                {
                    evaluations.Add(new DirectorProposalEvaluation(p, 0, false,
                        DirectorRejectionCode.InvalidUtilityBounds, "Utility input outside allowed bounds."));
                    continue;
                }
                if (utility < profile.MinUtilityScore)
                {
                    evaluations.Add(new DirectorProposalEvaluation(p, utility, false,
                        DirectorRejectionCode.BelowUtilityThreshold,
                        $"Utility {utility} < threshold {profile.MinUtilityScore}."));
                    continue;
                }

                acceptedCandidates.Add((p, utility));
            }

            if (acceptedCandidates.Count == 0)
            {
                string firstReason = evaluations.Count > 0 ? evaluations[0].RejectionCode : DirectorRejectionCode.NoProposals;
                return new DirectorDecisionPlan(
                    opKey,
                    logicalSequence,
                    inputDigest,
                    ruleDigest,
                    DirectorDecisionKind.Unchanged,
                    firstReason,
                    null,
                    10000,
                    evaluations,
                    $"All {rawProposals.Count} proposal(s) rejected ({firstReason}).",
                    isShadow);
            }

            // Deterministic ordering: Priority DESC -> Utility DESC -> ProposalId ASC (Ordinal).
            acceptedCandidates.Sort((a, b) =>
            {
                int cmp = b.Proposal.Priority.CompareTo(a.Proposal.Priority);
                if (cmp != 0) return cmp;
                cmp = b.Utility.CompareTo(a.Utility);
                if (cmp != 0) return cmp;
                return string.CompareOrdinal(a.Proposal.ProposalId, b.Proposal.ProposalId);
            });

            var winner = acceptedCandidates[0];
            evaluations.Add(new DirectorProposalEvaluation(winner.Proposal, winner.Utility, true,
                DirectorRejectionCode.None, "Selected as top bounded proposal."));

            for (int i = 1; i < acceptedCandidates.Count; i++)
            {
                var loser = acceptedCandidates[i];
                evaluations.Add(new DirectorProposalEvaluation(loser.Proposal, loser.Utility, false,
                    DirectorRejectionCode.OutrankedByHigherPriority,
                    $"Outranked by '{winner.Proposal.ProposalId}' (priority {winner.Proposal.Priority}, utility {winner.Utility})."));
            }

            int effectiveWeight = winner.Proposal.ActionKind == DirectorActionKind.WithinTierAffinity
                ? Math.Min(winner.Proposal.RequestedWeightBasisPoints, profile.MaxRelativeWeightBasisPoints)
                : 10000;

            string explanation = isShadow
                ? $"[ShadowOnly] Would approve {winner.Proposal.ActionKind} ({effectiveWeight / 10000.0:F2}x, utility={winner.Utility}): {winner.Proposal.Summary}"
                : $"Approved {winner.Proposal.ActionKind} ({effectiveWeight / 10000.0:F2}x, utility={winner.Utility}): {winner.Proposal.Summary}";

            return new DirectorDecisionPlan(
                opKey,
                logicalSequence,
                inputDigest,
                ruleDigest,
                DirectorDecisionKind.ApprovedAction,
                DirectorRejectionCode.None,
                winner.Proposal,
                effectiveWeight,
                evaluations,
                explanation,
                isShadow);
        }

        /// <summary>Authoritative state reducer; idempotent on identical TransactionId and fail-closed on conflicting duplicates.</summary>
        public static bool Reduce(DirectorState state, DirectorProfile profile, DirectorReceipt receipt)
        {
            if (state == null || profile == null || receipt == null)
                return false;

            string txId = receipt.TransactionId ?? string.Empty;
            string digest = receipt.ComputePayloadDigest();
            if (!string.IsNullOrEmpty(txId))
            {
                if (state.ProcessedReceiptDigests.TryGetValue(txId, out string existingDigest))
                {
                    if (string.Equals(existingDigest, digest, StringComparison.Ordinal))
                        return true; // Idempotent replay of identical receipt.

                    if (!string.IsNullOrWhiteSpace(receipt.Channel))
                        state.ConflictedChannels.Add(receipt.Channel);
                    state.StateRevision++;
                    return false;
                }
                state.ProcessedReceiptDigests[txId] = digest;
            }

            if (receipt.CommittedCombatRoomIndex > state.LastCommittedCombatRoom)
                state.LastCommittedCombatRoom = receipt.CommittedCombatRoomIndex;

            if (receipt.GuaranteedSupportShown && receipt.RoomEpoch != 0)
                state.GuaranteedSupportRoomEpochs.Add(receipt.RoomEpoch);

            if (receipt.Stage == DirectorReceiptStage.Conflict)
            {
                if (!string.IsNullOrWhiteSpace(receipt.Channel))
                    state.ConflictedChannels.Add(receipt.Channel);
                state.StateRevision++;
                return true;
            }

            DirectorReservation reservation = null;
            if (!string.IsNullOrWhiteSpace(receipt.OpportunityKey))
                state.ReservationsByOpportunity.TryGetValue(receipt.OpportunityKey, out reservation);

            switch (receipt.Stage)
            {
                case DirectorReceiptStage.CancelledNoSideEffect:
                case DirectorReceiptStage.Expired:
                    if (reservation != null && reservation.IsActive && !reservation.IsConsumed)
                        reservation.IsActive = false;
                    break;

                case DirectorReceiptStage.Displayed:
                    if (reservation != null && reservation.IsActive && !reservation.IsConsumed && profile.SpendOnFirstVisibleOffer)
                        ConsumeReservation(state, reservation, receipt.CommittedCombatRoomIndex);
                    UpdateMissCounterOnDisplayed(state, receipt);
                    break;

                case DirectorReceiptStage.Committed:
                    if (reservation != null && reservation.IsActive && !reservation.IsConsumed)
                        ConsumeReservation(state, reservation, receipt.CommittedCombatRoomIndex);
                    break;
            }

            state.StateRevision++;
            return true;
        }

        /// <summary>Deterministically replays ordered causal facts under a given profile without touching production state.</summary>
        public static DirectorReplayReport Replay(
            DirectorState baselineState,
            IReadOnlyList<DirectorReplayStep> steps,
            DirectorProfile profile,
            IReadOnlyList<IDirectorProposer> proposers)
        {
            var effectiveProfile = (profile ?? DirectorProfile.CreateDefaultDisabled()).Clone();
            var session = new DirectorSession(effectiveProfile, baselineState);
            if (proposers != null)
            {
                for (int i = 0; i < proposers.Count; i++)
                    if (proposers[i] != null) session.RegisterProposer(proposers[i]);
            }

            var plans = new List<DirectorDecisionPlan>(steps?.Count ?? 0);
            if (steps != null)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    if (step == null) continue;
                    DirectorDecisionPlan plan = null;
                    if (step.Snapshot != null && step.Opportunity != null)
                    {
                        plan = session.EvaluateOpportunity(step.Snapshot, step.Opportunity);
                        plans.Add(plan);
                        if (plan.ShouldModifyDomain)
                        {
                            session.TryReserve(
                                plan,
                                session.State.StateRevision,
                                step.Opportunity.ExpectedOfferRevision,
                                step.Snapshot.CommittedCombatRooms,
                                out _,
                                out _);
                        }
                    }

                    if (step.Receipts != null)
                    {
                        for (int r = 0; r < step.Receipts.Count; r++)
                            session.ApplyReceipt(step.Receipts[r]);
                    }
                }
            }

            return new DirectorReplayReport(effectiveProfile.ProfileId, effectiveProfile.ComputeRuleDigest(), plans, session.State.Clone());
        }

        public static DirectorReplayComparison CompareReplays(
            DirectorReplayReport baseline,
            DirectorReplayReport candidate)
        {
            int count = Math.Max(baseline?.Plans?.Count ?? 0, candidate?.Plans?.Count ?? 0);
            var diffs = new List<DirectorReplayDifference>();

            for (int i = 0; i < count; i++)
            {
                var bp = baseline != null && i < baseline.Plans.Count ? baseline.Plans[i] : null;
                var cp = candidate != null && i < candidate.Plans.Count ? candidate.Plans[i] : null;
                if (PlansEquivalent(bp, cp)) continue;

                string opKey = bp?.OpportunityKey ?? cp?.OpportunityKey ?? string.Empty;
                int seq = bp?.LogicalSequence ?? cp?.LogicalSequence ?? (i + 1);
                string summary =
                    $"Step #{i + 1} (seq {seq}, {opKey}): " +
                    $"{FormatPlanBrief(bp)} vs {FormatPlanBrief(cp)}";
                diffs.Add(new DirectorReplayDifference(i, seq, opKey, bp, cp, summary));
            }

            return new DirectorReplayComparison(count, diffs);
        }

        private static bool PlansEquivalent(DirectorDecisionPlan a, DirectorDecisionPlan b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.DecisionKind == b.DecisionKind
                && a.IsShadowOnly == b.IsShadowOnly
                && string.Equals(a.ReasonCode, b.ReasonCode, StringComparison.Ordinal)
                && a.EffectiveWeightBasisPoints == b.EffectiveWeightBasisPoints
                && string.Equals(a.ApprovedProposal?.ProposalId, b.ApprovedProposal?.ProposalId, StringComparison.Ordinal);
        }

        private static string FormatPlanBrief(DirectorDecisionPlan plan)
        {
            if (plan == null) return "<none>";
            string prefix = plan.IsShadowOnly ? "[Shadow]" : string.Empty;
            if (plan.DecisionKind == DirectorDecisionKind.ApprovedAction && plan.ApprovedProposal != null)
                return $"{prefix}Approved({plan.ApprovedProposal.ActionKind} {plan.EffectiveWeightBasisPoints / 10000.0:F2}x)";
            return $"{prefix}{plan.DecisionKind}({plan.ReasonCode})";
        }

        private static void ConsumeReservation(DirectorState state, DirectorReservation reservation, int combatRoom)
        {
            reservation.IsConsumed = true;
            reservation.IsActive = false;
            int room = Math.Max(reservation.CommittedCombatRoomIndex, combatRoom);
            state.GlobalSpendCombatRooms.Add(room);
            string ch = reservation.Channel ?? string.Empty;
            if (!state.ChannelSpendCombatRooms.TryGetValue(ch, out var list))
                state.ChannelSpendCombatRooms[ch] = list = new List<int>();
            list.Add(room);
        }

        private static void UpdateMissCounterOnDisplayed(DirectorState state, DirectorReceipt receipt)
        {
            // Only eligible initial free offers affect a specific build line's consecutive miss counter.
            // Showing guaranteed support in another domain (e.g. StatForge) does NOT reset card build misses.
            if (!receipt.WasEligibleInitialFreeOffer || string.IsNullOrWhiteSpace(receipt.TargetKey))
                return;

            if (receipt.TargetWasShown)
            {
                state.ConsecutiveMissesByTarget[receipt.TargetKey] = 0;
            }
            else if (receipt.HadReachableTargetCandidate)
            {
                state.ConsecutiveMissesByTarget.TryGetValue(receipt.TargetKey, out int cur);
                state.ConsecutiveMissesByTarget[receipt.TargetKey] = cur + 1;
            }
        }

        private void AppendTrace(DirectorTraceRecord record)
        {
            int cap = Math.Max(16, Profile.MaxTraceEntries);
            if (_trace.Count >= cap)
            {
                var oldest = _trace[0];
                _trace.RemoveAt(0);
                if (!string.IsNullOrEmpty(oldest.OpportunityKey)
                    && _traceByOpportunity.TryGetValue(oldest.OpportunityKey, out var mapped)
                    && ReferenceEquals(mapped, oldest))
                    _traceByOpportunity.Remove(oldest.OpportunityKey);
            }
            _trace.Add(record);
            if (!string.IsNullOrEmpty(record.OpportunityKey))
                _traceByOpportunity[record.OpportunityKey] = record;
        }

        private static DirectorDecisionPlan CreateUnchangedPlan(
            string opKey,
            int seq,
            string inputDigest,
            string ruleDigest,
            DirectorDecisionKind kind,
            string reasonCode,
            string explanation,
            bool isShadowOnly) => new(
                opKey,
                seq,
                inputDigest,
                ruleDigest,
                kind,
                reasonCode,
                null,
                10000,
                Array.Empty<DirectorProposalEvaluation>(),
                explanation,
                isShadowOnly);
    }
}
