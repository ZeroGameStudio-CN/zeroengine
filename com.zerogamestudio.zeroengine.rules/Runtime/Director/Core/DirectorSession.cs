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

            // R3-M04: Expire unreceipted reservations from earlier rooms BEFORE quota/cooldown evaluation
            // so a missing receipt in room N can never block a fresh opportunity in room N+1.
            State.PruneBoundedHistory(Profile, snapshot.CurrentRoomEpoch, snapshot.CommittedCombatRooms);

            string opKey = opportunity.BuildStableKey();
            if (!State.OpportunitySequences.TryGetValue(opKey, out int seq))
            {
                seq = State.NextLogicalSequence++;
                State.RecordOpportunitySequence(opKey, seq);
            }

            // Always run Decide so current hard constraints (restricted runs, mode, frozen, conflicts,
            // reroll, guaranteed support, and reservation context match) are strictly enforced.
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
            string currentRuleDigest = Profile.ComputeRuleDigest();
            if (!string.IsNullOrEmpty(plan.RuleDigest)
                && !string.Equals(plan.RuleDigest, currentRuleDigest, StringComparison.Ordinal))
            {
                rejectionCode = DirectorRejectionCode.StateRevisionMismatch;
                return false;
            }
            if (State.IsChannelConflicted(plan.ApprovedProposal.Channel))
            {
                rejectionCode = DirectorRejectionCode.UnresolvedPendingOrConflict;
                return false;
            }
            if (State.StateRevision != expectedStateRevision)
            {
                rejectionCode = DirectorRejectionCode.StateRevisionMismatch;
                return false;
            }

            string opKey = plan.OpportunityKey;
            long expiresEpoch = plan.ApprovedProposal.ExpiresAtRoomEpoch;
            State.PruneBoundedHistory(Profile, expiresEpoch);
            if (State.TryGetReservation(opKey, out var existing))
            {
                if (existing.IsActive && !existing.IsConsumed)
                {
                    if (IsReservationContextCompatible(existing, State.RunId, Profile.Mode, currentRuleDigest,
                        expectedOfferRevision, committedCombatRoom, expiresEpoch, plan.InputDigest))
                    {
                        reservation = existing;
                        return true;
                    }
                    rejectionCode = DirectorRejectionCode.UnresolvedPendingOrConflict;
                    return false;
                }
                if (existing.IsConsumed)
                {
                    rejectionCode = DirectorRejectionCode.UnresolvedPendingOrConflict;
                    return false;
                }
                // Safe no-side-effect cancellation allows retry on a strictly newer offer revision.
                if (!existing.WasCancelledNoSideEffect || expectedOfferRevision <= existing.ExpectedOfferRevision)
                {
                    rejectionCode = DirectorRejectionCode.UnresolvedPendingOrConflict;
                    return false;
                }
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
                plan,
                runId: State.RunId,
                mode: Profile.Mode,
                ruleDigest: currentRuleDigest,
                inputDigest: plan.InputDigest,
                expiresAtRoomEpoch: expiresEpoch);
            State.ReservationsByOpportunity[opKey] = reservation;
            State.PruneBoundedHistory(Profile, expiresEpoch);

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
                opportunity != null ? opportunity.ComputeDigest() : string.Empty);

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

            // Hard mode & run context boundaries ALWAYS run before reusing any cached reservation.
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

            // Context fingerprint independent of state.StateRevision so valid active reservations
            // can only be reused when snapshot + opportunity (including AllowedActions & candidates) are identical (F05).
            string contextFingerprint = DirectorDigest.ComputeHex(
                snapshot.ComputeDigest(),
                opportunity.ComputeDigest());

            // Reuse active reservation ONLY if every context/revision/mode/rule/epoch/action/candidate binding still matches.
            if (state.TryGetReservation(opKey, out var existingRes)
                && existingRes.IsActive
                && !existingRes.IsConsumed
                && IsReservationContextCompatible(
                    existingRes,
                    snapshot.RunId,
                    profile.Mode,
                    ruleDigest,
                    opportunity.ExpectedOfferRevision,
                    snapshot.CommittedCombatRooms,
                    snapshot.CurrentRoomEpoch,
                    inputDigest: contextFingerprint,
                    opportunity: opportunity))
            {
                return existingRes.Plan;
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

            if (!string.IsNullOrWhiteSpace(receipt.RunId)
                && !string.IsNullOrWhiteSpace(state.RunId)
                && !string.Equals(receipt.RunId, state.RunId, StringComparison.Ordinal))
            {
                return false;
            }

            string txId = receipt.TransactionId ?? string.Empty;
            string digest = receipt.ComputePayloadDigest();
            if (!string.IsNullOrEmpty(txId)
                && state.ProcessedReceiptDigests.TryGetValue(txId, out string existingDigest))
            {
                if (string.Equals(existingDigest, digest, StringComparison.Ordinal))
                    return true; // Idempotent replay of identical receipt.

                if (!string.IsNullOrWhiteSpace(receipt.Channel))
                    state.ConflictedChannels.Add(receipt.Channel);
                state.StateRevision++;
                return false;
            }

            if (receipt.Stage == DirectorReceiptStage.Conflict)
            {
                if (!string.IsNullOrEmpty(txId))
                    state.RecordProcessedReceipt(txId, digest);
                if (!string.IsNullOrWhiteSpace(receipt.Channel))
                    state.ConflictedChannels.Add(receipt.Channel);
                state.StateRevision++;
                state.PruneBoundedHistory(profile, receipt.RoomEpoch);
                return true;
            }

            DirectorReservation reservation = null;
            if (!string.IsNullOrWhiteSpace(receipt.OpportunityKey))
                state.ReservationsByOpportunity.TryGetValue(receipt.OpportunityKey, out reservation);

            bool declaresReservation = !string.IsNullOrWhiteSpace(receipt.ReservationId);
            bool reservationMatches = reservation != null;
            if (reservationMatches && declaresReservation
                && !string.Equals(reservation.ReservationId, receipt.ReservationId, StringComparison.Ordinal))
            {
                reservationMatches = false;
            }
            if (reservationMatches && receipt.DomainVersion > 0 && reservation.ExpectedOfferRevision > 0
                && receipt.DomainVersion != reservation.ExpectedOfferRevision)
            {
                reservationMatches = false;
            }

            // F07: A receipt claiming a specific ReservationId MUST match an existing reservation before
            // being accepted into idempotency history or mutating miss counters / room state.
            if (declaresReservation && !reservationMatches)
                return false;

            bool isLateExpired = reservationMatches
                && ((reservation.ExpiresAtRoomEpoch > 0 && receipt.RoomEpoch > 0 && receipt.RoomEpoch != reservation.ExpiresAtRoomEpoch)
                    || receipt.CommittedCombatRoomIndex > reservation.CommittedCombatRoomIndex);

            // R3-I04: Cancelled or expired terminal reservations (!IsActive && !IsConsumed) MUST NOT
            // accept late Displayed/Committed receipts even when carrying the original RoomEpoch;
            // already-consumed reservations still allow Committed (pick) receipts, but reject distinct-tx Displayed.
            bool isTerminalInactive = reservationMatches && !reservation.IsActive && !reservation.IsConsumed;
            bool isDuplicateConsumeDisplay = reservationMatches && reservation.IsConsumed && receipt.Stage == DirectorReceiptStage.Displayed;

            // Reject late/expired/terminal receipts carrying a declared reservation on Displayed/Committed
            // without polluting idempotency history or mutating current-room miss counters (F07 + R3-I04).
            if (declaresReservation
                && (isLateExpired || isTerminalInactive || isDuplicateConsumeDisplay)
                && (receipt.Stage == DirectorReceiptStage.Displayed || receipt.Stage == DirectorReceiptStage.Committed))
            {
                if (reservation.IsActive && !reservation.IsConsumed)
                    reservation.IsActive = false;
                state.StateRevision++;
                state.PruneBoundedHistory(profile, receipt.RoomEpoch, receipt.CommittedCombatRoomIndex);
                return false;
            }

            if (!string.IsNullOrEmpty(txId))
                state.RecordProcessedReceipt(txId, digest);

            if (receipt.CommittedCombatRoomIndex > state.LastCommittedCombatRoom)
                state.LastCommittedCombatRoom = receipt.CommittedCombatRoomIndex;

            if (receipt.GuaranteedSupportShown && receipt.RoomEpoch != 0)
                state.RecordGuaranteedSupportEpoch(receipt.RoomEpoch);

            switch (receipt.Stage)
            {
                case DirectorReceiptStage.CancelledNoSideEffect:
                    if (reservationMatches && reservation.IsActive && !reservation.IsConsumed)
                    {
                        reservation.IsActive = false;
                        reservation.WasCancelledNoSideEffect = true;
                    }
                    break;

                case DirectorReceiptStage.Expired:
                    if (reservationMatches && reservation.IsActive && !reservation.IsConsumed)
                        reservation.IsActive = false;
                    break;

                case DirectorReceiptStage.Displayed:
                    if (reservationMatches && reservation.IsActive && !reservation.IsConsumed && profile.SpendOnFirstVisibleOffer)
                    {
                        if (isLateExpired)
                            reservation.IsActive = false;
                        else
                            ConsumeReservation(state, reservation);
                    }
                    UpdateMissCounterOnDisplayed(state, receipt);
                    break;

                case DirectorReceiptStage.Committed:
                    if (reservationMatches && reservation.IsActive && !reservation.IsConsumed)
                    {
                        if (isLateExpired)
                            reservation.IsActive = false;
                        else
                            ConsumeReservation(state, reservation);
                    }
                    break;
            }

            state.StateRevision++;
            state.PruneBoundedHistory(profile, receipt.RoomEpoch);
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
            string inferredRunId = baselineState?.RunId;
            if (string.IsNullOrWhiteSpace(inferredRunId) && steps != null)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(steps[i]?.Snapshot?.RunId))
                    {
                        inferredRunId = steps[i].Snapshot.RunId;
                        break;
                    }
                }
            }
            var session = new DirectorSession(effectiveProfile, baselineState, inferredRunId);
            if (proposers != null)
            {
                for (int i = 0; i < proposers.Count; i++)
                    if (proposers[i] != null) session.RegisterProposer(proposers[i]);
            }

            var plans = new List<DirectorDecisionPlan>(steps?.Count ?? 0);
            var outcomes = new List<DirectorReplayStepOutcome>(steps?.Count ?? 0);
            // R3-I05: Persistent mapping from recorded (OpportunityKey, DomainVersion, OriginalReservationId)
            // to replayed ReservationId so duplicate displays AND post-consumption Committed receipts
            // remap consistently throughout the replay without digest drift!
            var originalToReplayedResId = new Dictionary<(string OpKey, int DomainVersion, string OrigResId), string>();
            var boundReplayedToOriginalResId = new Dictionary<string, string>(StringComparer.Ordinal);
            if (steps != null)
            {
                for (int i = 0; i < steps.Count; i++)
                {
                    var step = steps[i];
                    if (step == null) continue;
                    DirectorDecisionPlan plan = null;
                    int stepPlanIndex = -1;
                    bool reserveAttempted = false;
                    bool reserveOk = false;
                    string reserveReason = string.Empty;
                    string opKey = string.Empty;
                    DirectorReservation stepReservation = null;

                    if (step.Snapshot != null && step.Opportunity != null)
                    {
                        plan = session.EvaluateOpportunity(step.Snapshot, step.Opportunity);
                        opKey = plan.OpportunityKey;
                        stepPlanIndex = plans.Count;
                        plans.Add(plan);
                        if (plan.ShouldModifyDomain)
                        {
                            reserveAttempted = true;
                            reserveOk = session.TryReserve(
                                plan,
                                session.State.StateRevision,
                                step.Opportunity.ExpectedOfferRevision,
                                step.Snapshot.CommittedCombatRooms,
                                out stepReservation,
                                out reserveReason);
                        }
                    }

                    int applied = 0;
                    int failed = 0;
                    if (step.Receipts != null)
                    {
                        for (int r = 0; r < step.Receipts.Count; r++)
                        {
                            var orig = step.Receipts[r];
                            if (orig == null) continue;
                            var toApply = orig;
                            if (!string.IsNullOrWhiteSpace(orig.ReservationId)
                                && !string.IsNullOrWhiteSpace(orig.OpportunityKey))
                            {
                                var mapKey = (orig.OpportunityKey, orig.DomainVersion, orig.ReservationId);
                                if (originalToReplayedResId.TryGetValue(mapKey, out string mappedResId))
                                {
                                    toApply = CloneReceiptWithReservation(orig, mappedResId);
                                }
                                else if (session.State.TryGetReservation(orig.OpportunityKey, out var activeRes)
                                    && activeRes != null && activeRes.IsActive && !activeRes.IsConsumed
                                    && (orig.DomainVersion <= 0 || activeRes.ExpectedOfferRevision <= 0 || orig.DomainVersion == activeRes.ExpectedOfferRevision)
                                    && (!boundReplayedToOriginalResId.TryGetValue(activeRes.ReservationId, out string alreadyBoundOrig)
                                        || string.Equals(alreadyBoundOrig, orig.ReservationId, StringComparison.Ordinal)))
                                {
                                    originalToReplayedResId[mapKey] = activeRes.ReservationId;
                                    boundReplayedToOriginalResId[activeRes.ReservationId] = orig.ReservationId;
                                    toApply = CloneReceiptWithReservation(orig, activeRes.ReservationId);
                                }
                            }

                            if (session.ApplyReceipt(toApply)) applied++;
                            else failed++;
                        }
                    }

                    // Always record an outcome even for receipt-only steps so failures are never hidden (F09 + R3-I06).
                    string outcomeOpKey = !string.IsNullOrEmpty(opKey)
                        ? opKey
                        : (step.Receipts != null && step.Receipts.Count > 0 ? step.Receipts[0]?.OpportunityKey ?? string.Empty : string.Empty);
                    var outcome = new DirectorReplayStepOutcome(
                        outcomes.Count, outcomeOpKey, reserveAttempted, reserveOk, reserveReason, applied, failed)
                    {
                        PlanIndex = stepPlanIndex
                    };
                    outcomes.Add(outcome);
                }
            }

            return new DirectorReplayReport(effectiveProfile.ProfileId, effectiveProfile.ComputeRuleDigest(), plans, session.State.Clone(), outcomes);
        }

        private static DirectorReceipt CloneReceiptWithReservation(DirectorReceipt src, string reservationId) => new()
        {
            TransactionId = src.TransactionId,
            RunId = src.RunId ?? string.Empty,
            OpportunityKey = src.OpportunityKey,
            ReservationId = reservationId,
            Domain = src.Domain,
            Channel = src.Channel,
            ReasonGroup = src.ReasonGroup,
            TargetKey = src.TargetKey,
            Stage = src.Stage,
            DomainVersion = src.DomainVersion,
            OccurredOrder = src.OccurredOrder,
            ParentTransactionId = src.ParentTransactionId,
            CommittedCombatRoomIndex = src.CommittedCombatRoomIndex,
            RoomEpoch = src.RoomEpoch,
            WasEligibleInitialFreeOffer = src.WasEligibleInitialFreeOffer,
            HadReachableTargetCandidate = src.HadReachableTargetCandidate,
            TargetWasShown = src.TargetWasShown,
            TargetWasPicked = src.TargetWasPicked,
            GuaranteedSupportShown = src.GuaranteedSupportShown,
            Summary = src.Summary
        };

        public static DirectorReplayComparison CompareReplays(
            DirectorReplayReport baseline,
            DirectorReplayReport candidate)
        {
            // R3-I06: Only downgrade to plan-only comparison when an entire legacy report has zero StepOutcomes.
            // Modern reports strictly compare every step outcome (including missing steps & receipt-only steps)
            // and align each step's Plan via PlanIndex rather than mis-indexing Plans against StepOutcomes!
            bool baseLegacyNoOutcomes = baseline != null && baseline.StepOutcomes.Count == 0 && baseline.Plans.Count > 0;
            bool candLegacyNoOutcomes = candidate != null && candidate.StepOutcomes.Count == 0 && candidate.Plans.Count > 0;
            bool useOutcomeAxis = !baseLegacyNoOutcomes && !candLegacyNoOutcomes
                && ((baseline?.StepOutcomes?.Count ?? 0) > 0 || (candidate?.StepOutcomes?.Count ?? 0) > 0);

            int count = useOutcomeAxis
                ? Math.Max(baseline?.StepOutcomes?.Count ?? 0, candidate?.StepOutcomes?.Count ?? 0)
                : Math.Max(baseline?.Plans?.Count ?? 0, candidate?.Plans?.Count ?? 0);
            var diffs = new List<DirectorReplayDifference>();

            for (int i = 0; i < count; i++)
            {
                DirectorDecisionPlan bp;
                DirectorDecisionPlan cp;
                DirectorReplayStepOutcome bo = null;
                DirectorReplayStepOutcome co = null;
                bool outcomesMatch = true;

                if (useOutcomeAxis)
                {
                    bo = baseline != null && i < baseline.StepOutcomes.Count ? baseline.StepOutcomes[i] : null;
                    co = candidate != null && i < candidate.StepOutcomes.Count ? candidate.StepOutcomes[i] : null;
                    bp = ResolvePlanForOutcome(baseline, bo, i);
                    cp = ResolvePlanForOutcome(candidate, co, i);
                    outcomesMatch = OutcomesEquivalentStrict(bo, co);
                }
                else
                {
                    bp = baseline != null && i < baseline.Plans.Count ? baseline.Plans[i] : null;
                    cp = candidate != null && i < candidate.Plans.Count ? candidate.Plans[i] : null;
                }

                if (PlansEquivalent(bp, cp) && outcomesMatch) continue;

                string opKey = bp?.OpportunityKey ?? cp?.OpportunityKey ?? bo?.OpportunityKey ?? co?.OpportunityKey ?? string.Empty;
                int seq = bp?.LogicalSequence ?? cp?.LogicalSequence ?? (i + 1);
                string outcomeSuffix = outcomesMatch
                    ? string.Empty
                    : $" [outcome: {FormatOutcomeBrief(bo)} vs {FormatOutcomeBrief(co)}]";
                string summary =
                    $"Step #{i + 1} (seq {seq}, {opKey}): " +
                    $"{FormatPlanBrief(bp)} vs {FormatPlanBrief(cp)}{outcomeSuffix}";
                diffs.Add(new DirectorReplayDifference(i, seq, opKey, bp, cp, summary));
            }

            // Surface final spend / active-reservation divergence even if step summaries matched (F09).
            int baseSpends = baseline?.FinalState?.TotalGlobalSpends ?? 0;
            int candSpends = candidate?.FinalState?.TotalGlobalSpends ?? 0;
            int baseActive = baseline?.FinalState?.ActiveReservationCount ?? 0;
            int candActive = candidate?.FinalState?.ActiveReservationCount ?? 0;
            if (diffs.Count == 0 && (baseSpends != candSpends || baseActive != candActive))
            {
                diffs.Add(new DirectorReplayDifference(
                    count,
                    count + 1,
                    "final_state",
                    null,
                    null,
                    $"FinalState divergence: spends {baseSpends} vs {candSpends}, activeReservations {baseActive} vs {candActive}"));
            }

            return new DirectorReplayComparison(count, diffs);
        }

        private static DirectorDecisionPlan ResolvePlanForOutcome(
            DirectorReplayReport report,
            DirectorReplayStepOutcome outcome,
            int stepIndex)
        {
            if (report == null || outcome == null || report.Plans == null || report.Plans.Count == 0)
                return null;
            if (outcome.PlanIndex >= 0 && outcome.PlanIndex < report.Plans.Count)
                return report.Plans[outcome.PlanIndex];
            // Fallback for externally constructed StepOutcomes where internal PlanIndex was not set.
            if (report.Plans.Count == report.StepOutcomes.Count && stepIndex < report.Plans.Count
                && string.Equals(report.Plans[stepIndex]?.OpportunityKey, outcome.OpportunityKey, StringComparison.Ordinal))
            {
                return report.Plans[stepIndex];
            }
            return null;
        }

        private static string FormatOutcomeBrief(DirectorReplayStepOutcome outcome)
        {
            if (outcome == null) return "<missing>";
            return $"op={outcome.OpportunityKey},res={outcome.ReserveSucceeded},ok={outcome.ReceiptsAppliedCount},fail={outcome.ReceiptsFailedCount}";
        }

        private static bool PlansEquivalent(DirectorDecisionPlan a, DirectorDecisionPlan b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (!string.Equals(a.OpportunityKey, b.OpportunityKey, StringComparison.Ordinal)
                || a.DecisionKind != b.DecisionKind
                || a.IsShadowOnly != b.IsShadowOnly
                || !string.Equals(a.ReasonCode, b.ReasonCode, StringComparison.Ordinal)
                || a.EffectiveWeightBasisPoints != b.EffectiveWeightBasisPoints)
            {
                return false;
            }

            var pa = a.ApprovedProposal;
            var pb = b.ApprovedProposal;
            if (ReferenceEquals(pa, pb)) return true;
            if (pa == null || pb == null) return false;
            if (!string.Equals(pa.ProposalId, pb.ProposalId, StringComparison.Ordinal)
                || pa.ActionKind != pb.ActionKind
                || !string.Equals(pa.Channel, pb.Channel, StringComparison.Ordinal)
                || !string.Equals(pa.TargetKey, pb.TargetKey, StringComparison.Ordinal))
            {
                return false;
            }

            return CandidateSetsEqual(pa.TargetCandidateIds, pb.TargetCandidateIds);
        }

        private static bool OutcomesEquivalentStrict(DirectorReplayStepOutcome a, DirectorReplayStepOutcome b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return string.Equals(a.OpportunityKey, b.OpportunityKey, StringComparison.Ordinal)
                && a.ReserveAttempted == b.ReserveAttempted
                && a.ReserveSucceeded == b.ReserveSucceeded
                && string.Equals(a.ReserveRejectionCode, b.ReserveRejectionCode, StringComparison.Ordinal)
                && a.ReceiptsAppliedCount == b.ReceiptsAppliedCount
                && a.ReceiptsFailedCount == b.ReceiptsFailedCount;
        }

        private static bool CandidateSetsEqual(IReadOnlyList<string> left, IReadOnlyList<string> right)
        {
            var setA = new HashSet<string>(StringComparer.Ordinal);
            if (left != null)
            {
                for (int i = 0; i < left.Count; i++)
                    if (!string.IsNullOrWhiteSpace(left[i])) setA.Add(left[i]);
            }
            var setB = new HashSet<string>(StringComparer.Ordinal);
            if (right != null)
            {
                for (int i = 0; i < right.Count; i++)
                    if (!string.IsNullOrWhiteSpace(right[i])) setB.Add(right[i]);
            }
            return setA.SetEquals(setB);
        }

        private static bool IsReservationContextCompatible(
            DirectorReservation res,
            string runId,
            DirectorExecutionMode mode,
            string ruleDigest,
            int expectedOfferRevision,
            int committedCombatRoom,
            long roomEpoch,
            string inputDigest,
            DirectorOpportunity opportunity = null)
        {
            if (res == null || !res.IsActive || res.IsConsumed) return false;
            if (res.Mode != mode) return false;
            if (!string.IsNullOrEmpty(res.RunId) && !string.IsNullOrEmpty(runId)
                && !string.Equals(res.RunId, runId, StringComparison.Ordinal))
                return false;
            if (!string.IsNullOrEmpty(res.RuleDigest) && !string.IsNullOrEmpty(ruleDigest)
                && !string.Equals(res.RuleDigest, ruleDigest, StringComparison.Ordinal))
                return false;
            if (res.ExpectedOfferRevision != expectedOfferRevision) return false;
            if (res.CommittedCombatRoomIndex != committedCombatRoom) return false;
            if (res.ExpiresAtRoomEpoch > 0 && roomEpoch > 0 && res.ExpiresAtRoomEpoch != roomEpoch)
                return false;
            if (!string.IsNullOrEmpty(inputDigest) && !string.IsNullOrEmpty(res.InputDigest)
                && !string.Equals(res.InputDigest, inputDigest, StringComparison.Ordinal))
                return false;
            if (opportunity != null && res.Plan?.ApprovedProposal != null)
            {
                if (!CandidateSetsEqual(res.Plan.ApprovedProposal.TargetCandidateIds, opportunity.TargetMatchingCandidateIds))
                    return false;
                if (opportunity.AllowedActions == null || !opportunity.AllowedActions.Contains(res.Plan.ApprovedProposal.ActionKind))
                    return false;
            }
            return true;
        }

        private static string FormatPlanBrief(DirectorDecisionPlan plan)
        {
            if (plan == null) return "<none>";
            string prefix = plan.IsShadowOnly ? "[Shadow]" : string.Empty;
            if (plan.DecisionKind == DirectorDecisionKind.ApprovedAction && plan.ApprovedProposal != null)
                return $"{prefix}Approved({plan.ApprovedProposal.ActionKind} {plan.EffectiveWeightBasisPoints / 10000.0:F2}x)";
            return $"{prefix}{plan.DecisionKind}({plan.ReasonCode})";
        }

        private static void ConsumeReservation(DirectorState state, DirectorReservation reservation)
        {
            reservation.IsConsumed = true;
            reservation.IsActive = false;
            // Always book spend at the reservation's own combat room (never promote a late receipt into a newer room).
            state.RecordGlobalSpendRoom(reservation.CommittedCombatRoomIndex, reservation.Channel);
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
