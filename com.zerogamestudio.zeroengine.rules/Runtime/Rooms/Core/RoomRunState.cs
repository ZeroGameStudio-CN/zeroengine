using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace ZeroEngine.Rooms
{
    public sealed class RoomOfferRecord
    {
        public int Step { get; }
        public long Sequence { get; }
        public long SourceRoomEpoch { get; }
        public IReadOnlyList<string> AcceptedConditionalIds { get; }
        public IReadOnlyList<RoomOfferBinding> OrdinaryBindings {get;}
        public RoomOfferRecord(int step, long sequence, long sourceRoomEpoch, IEnumerable<string> acceptedConditionalIds,IEnumerable<RoomOfferBinding> ordinaryBindings=null)
        {
            if (step < 1 || sequence < 1 || sourceRoomEpoch < 0) throw new ArgumentOutOfRangeException(nameof(step));
            var ids = (acceptedConditionalIds ?? throw new ArgumentNullException(nameof(acceptedConditionalIds))).ToArray();
            if (ids.Any(string.IsNullOrWhiteSpace) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
                throw new ArgumentException("Conditional decisions require unique opportunity identities.");
            Step = step; Sequence = sequence; SourceRoomEpoch = sourceRoomEpoch;
            AcceptedConditionalIds = Array.AsReadOnly(ids.OrderBy(id => id, StringComparer.Ordinal).ToArray());
            var bindings=(ordinaryBindings??Array.Empty<RoomOfferBinding>()).ToArray();
            if(bindings.Any(b=>b==null)||bindings.Select(b=>b.OpportunityId).Distinct(StringComparer.Ordinal).Count()!=bindings.Length)
                throw new ArgumentException("Ordinary offers need unique bindings.");
            OrdinaryBindings=Array.AsReadOnly(bindings.OrderBy(b=>b.OpportunityId,StringComparer.Ordinal).ToArray());
        }
    }

    public sealed class RoomSelectionRecord
    {
        public int Step { get; }
        public string OpportunityId { get; }
        public long RoomEpoch { get; }
        public RoomSelectionRecord(int step, string opportunityId, long roomEpoch)
        {
            if (step < 1 || string.IsNullOrWhiteSpace(opportunityId) || roomEpoch < 1) throw new ArgumentException("Invalid room selection.");
            Step = step; OpportunityId = opportunityId; RoomEpoch = roomEpoch;
        }
    }

    // One run owner commits offered options and successful entries. Observers only receive immutable snapshots.
    public sealed class RoomRunState
    {
        private readonly SortedDictionary<int, RoomPlanCycle> cycles = new SortedDictionary<int, RoomPlanCycle>();
        private readonly SortedDictionary<int, RoomOfferRecord> offers = new SortedDictionary<int, RoomOfferRecord>();
        private readonly SortedDictionary<int, RoomSelectionRecord> selections = new SortedDictionary<int, RoomSelectionRecord>();
        private readonly Dictionary<int, RoomId> enteredRooms = new Dictionary<int, RoomId>();
        private readonly SpecialRoomBudget budget;
        private readonly BudgetGroupLimit[] groups;
        private RoomOpportunityLedger ledger;
        private long activeRoomEpoch;
        private bool replaying;
        public string RunId { get; }
        public RunGenerationIdentity Identity { get; }
        public uint Seed { get; }
        public bool Cyclic { get; }
        public string ContinuationWitnessId { get; }
        public SpecialRoomBudget Budget => budget;
        public IReadOnlyList<BudgetGroupLimit> GroupLimits => Array.AsReadOnly(groups);
        public int CommittedStep => selections.Count;
        public long LastRoomEpoch => activeRoomEpoch;
        public IReadOnlyList<RoomPlanCycle> Cycles => Array.AsReadOnly(cycles.Values.ToArray());
        public IReadOnlyList<RoomOfferRecord> Offers => Array.AsReadOnly(offers.Values.ToArray());
        public IReadOnlyList<RoomSelectionRecord> Selections => Array.AsReadOnly(selections.Values.ToArray());
        public IReadOnlyList<RoomOpportunity> Opportunities => ledger.Snapshot();
        public bool HasOffer(int step) => offers.ContainsKey(step);
        public bool TryGetEnteredRoom(int step, out RoomId room) => enteredRooms.TryGetValue(step, out room);

        internal int CycleCount => cycles.Count;
        internal RoomPlanCycle GetCycle(int index) => cycles[index];
        internal bool TryGetOffer(int step, out RoomOfferRecord offer) => offers.TryGetValue(step, out offer);
        internal bool TryGetSelection(int step, out RoomSelectionRecord selection) => selections.TryGetValue(step, out selection);
        internal RoomOpportunity GetOpportunity(string id) =>
            ledger.TryGet(id, out var opportunity) ? opportunity : throw new InvalidOperationException("A cycle opportunity is missing.");

        // Copy validated state without rereading a persisted record or sharing its mutable collections.
        public RoomRunState Fork()
        {
            var copy = new RoomRunState(RunId, Identity, Seed, Cyclic, budget, groups, ContinuationWitnessId)
            {
                ledger = ledger.Fork(),
                activeRoomEpoch = activeRoomEpoch,
            };
            foreach (var row in cycles) copy.cycles.Add(row.Key, row.Value);
            foreach (var row in offers) copy.offers.Add(row.Key, row.Value);
            foreach (var row in selections) copy.selections.Add(row.Key, row.Value);
            foreach (var row in enteredRooms) copy.enteredRooms.Add(row.Key, row.Value);
            return copy;
        }

        // The caller publishes a fresh replay only after population succeeds. Live mutations keep their rollback.
        public RoomRunState ReplayFromStart(Action<RoomRunState> populate)
        {
            if (populate == null) throw new ArgumentNullException(nameof(populate));
            var replay = new RoomRunState(RunId, Identity, Seed, Cyclic, budget, groups, ContinuationWitnessId)
            {
                replaying = true
            };
            try { populate(replay); }
            finally { replay.replaying = false; }
            return replay;
        }

        // A restored/reinstantiated room gets a fresh runtime epoch without advancing the
        // route or revealing new offers. Already-recorded decisions retain their original epoch.
        public void RebindRoomEpoch(string expectedRunId, long expectedEpoch, long newEpoch)
        {
            RequireRun(expectedRunId);
            if (CommittedStep == 0 || expectedEpoch != activeRoomEpoch || newEpoch <= expectedEpoch)
                throw new InvalidOperationException("Only the current committed room can acquire a newer runtime epoch.");
            activeRoomEpoch = newEpoch;
        }

        public RoomRunState(string runId, RunGenerationIdentity identity, uint seed, bool cyclic,
            SpecialRoomBudget budget, IEnumerable<BudgetGroupLimit> groupLimits, string continuationWitnessId = "")
        {
            if (string.IsNullOrWhiteSpace(runId)) throw new ArgumentException("A run identity is required.");
            RunId = runId; Identity = identity ?? throw new ArgumentNullException(nameof(identity)); Seed = seed; Cyclic = cyclic;
            if (!identity.HasCurrentFormat) throw new ArgumentException("An unsupported format cannot become an active run.");
            ContinuationWitnessId = continuationWitnessId ?? string.Empty;
            if (cyclic != (ContinuationWitnessId.Length != 0) || cyclic && (ContinuationWitnessId.Length != 64 ||
                ContinuationWitnessId.Any(value => !(value >= '0' && value <= '9' || value >= 'a' && value <= 'f'))))
                throw new ArgumentException("Only a cyclic run carries its verified continuation witness identity.");
            this.budget = budget ?? throw new ArgumentNullException(nameof(budget));
            if (cyclic != (budget.Scope == BudgetScope.Cycle)) throw new ArgumentException("Run duration and budget scope disagree.");
            groups = (groupLimits ?? throw new ArgumentNullException(nameof(groupLimits))).ToArray();
            ledger = new RoomOpportunityLedger(runId, budget, groups);
        }

        public void AppendCycle(RoomPlanCycle cycle) => AppendCycle(cycle, preserveLedgerOnFailure: !replaying);

        private void AppendCycle(RoomPlanCycle cycle, bool preserveLedgerOnFailure)
        {
            if (cycle == null || cycle.Index != cycles.Count || !Cyclic && cycles.Count > 0 ||
                cycles.Count > 0 && (cycle.Length != cycles[0].Length || CommittedStep != cycles.Last().Value.LastStep))
                throw new InvalidOperationException("Append only the next cycle after committing the current boundary.");
            var replacement = preserveLedgerOnFailure ? ledger.Fork() : ledger;
            int guaranteed = 0, conditional = 0;
            foreach (var door in cycle.Doors.Where(door => door.Placement.IsSpecial))
            {
                var p = door.Placement;
                if (!replacement.TryReserve(new RoomOpportunity(p.OpportunityId, p.RuleId, p.GroupId.Value,
                        p.RoomId, cycle.Index, p.GlobalStep, p.Optional), out string error))
                    throw new InvalidOperationException("Cycle reservation rejected: " + error);
                if (!p.Optional) guaranteed++; else conditional++;
            }
            if (!budget.Contains(guaranteed, conditional)) throw new InvalidOperationException("Cycle opportunity counts are outside their frozen Min/Max budget.");
            foreach (var group in groups.Where(group => group.Scope == BudgetScope.Cycle || !Cyclic))
                if (!group.Count.Contains(cycle.Doors.Count(door => door.Placement.GroupId == group.Id)))
                    throw new InvalidOperationException("Cycle group count is outside its range: " + group.Id);
            cycles.Add(cycle.Index, cycle); ledger = replacement;
        }

        public IReadOnlyList<RoomDoorPlan> OfferNext(string expectedRunId, long sourceRoomEpoch, IEnumerable<string> acceptedConditionalIds, IEnumerable<RoomOfferBinding> ordinaryBindings = null) =>
            OfferNext(expectedRunId, sourceRoomEpoch, acceptedConditionalIds, ordinaryBindings, preserveLedgerOnFailure: !replaying);

        private IReadOnlyList<RoomDoorPlan> OfferNext(string expectedRunId, long sourceRoomEpoch, IEnumerable<string> acceptedConditionalIds,
            IEnumerable<RoomOfferBinding> ordinaryBindings, bool preserveLedgerOnFailure)
        {
            RequireRun(expectedRunId);
            int step = checked(CommittedStep + 1);
            if (sourceRoomEpoch != LastRoomEpoch) throw new InvalidOperationException("An old room cannot publish new offers.");
            if (offers.TryGetValue(step, out var existing)) return Effective(existing);
            var rows = CycleFor(step).GetDoors(step);
            var decision = new RoomOfferRecord(step, offers.Count + 1L, sourceRoomEpoch, acceptedConditionalIds,ordinaryBindings);
            var accepted = new HashSet<string>(decision.AcceptedConditionalIds, StringComparer.Ordinal);
            if (accepted.Any(id => !rows.Any(row => row.Placement.Optional && row.Placement.OpportunityId == id)))
                throw new ArgumentException("The decision names an unreserved conditional entrance.");
            var effective = Effective(decision);
            var visible = new HashSet<string>(effective.Select(door => door.Placement.OpportunityId), StringComparer.Ordinal);
            var replacement = ledger;
            foreach (var row in rows.Where(row => row.Placement.IsSpecial))
            {
                if (preserveLedgerOnFailure && ReferenceEquals(replacement, ledger)) replacement = ledger.Fork();
                var p = row.Placement;
                var transition = visible.Contains(p.OpportunityId) ? replacement.Publish(p.OpportunityId) : replacement.Expire(p.OpportunityId);
                if (transition == OpportunityTransitionResult.Rejected) throw new InvalidOperationException("Offer ledger disagrees with the frozen plan.");
                if (!p.Optional && !visible.Contains(p.OpportunityId))
                    throw new InvalidOperationException("A conditional replacement cannot erase a guaranteed special opportunity.");
            }
            offers.Add(step, decision); ledger = replacement;
            return effective;
        }

        public IReadOnlyList<RoomDoorPlan> GetOfferedDoors(int step) => offers.TryGetValue(step, out var offer) ? Effective(offer) :
            throw new InvalidOperationException("These doors have not been offered.");
        public IReadOnlyList<RoomDoorPlan> GetBaseOfferedDoors(int step)
        {
            if(!offers.TryGetValue(step,out var offer))throw new InvalidOperationException("These doors have not been offered.");
            return Effective(offer,false);
        }

        public RoomDoorPlan ValidateSelection(string expectedRunId, int step, string opportunityId, long sourceRoomEpoch)
        {
            RequireRun(expectedRunId);
            if (step != CommittedStep + 1 || sourceRoomEpoch != LastRoomEpoch || !offers.TryGetValue(step, out var offer))
                throw new InvalidOperationException("Selection does not belong to the current authoritative offer.");
            return Effective(offer).SingleOrDefault(door => door.Placement.OpportunityId == opportunityId) ??
                throw new InvalidOperationException("Selected entrance was not offered.");
        }

        // Called only after the matching room has initialized successfully. Failed/cancelled loading commits nothing.
        public bool CommitSelection(string expectedRunId, int step, string opportunityId, long sourceRoomEpoch, long enteredRoomEpoch) =>
            CommitSelection(expectedRunId, step, opportunityId, sourceRoomEpoch, enteredRoomEpoch, preserveLedgerOnFailure: !replaying);

        private bool CommitSelection(string expectedRunId, int step, string opportunityId, long sourceRoomEpoch, long enteredRoomEpoch,
            bool preserveLedgerOnFailure)
        {
            RequireRun(expectedRunId);
            if (selections.TryGetValue(step, out var existing))
            {
                if (existing.OpportunityId == opportunityId && existing.RoomEpoch == enteredRoomEpoch) return false;
                throw new InvalidOperationException("A committed selection cannot be replaced.");
            }
            var selected = ValidateSelection(expectedRunId, step, opportunityId, sourceRoomEpoch);
            if (enteredRoomEpoch <= sourceRoomEpoch) throw new InvalidOperationException("Entry requires a newer room epoch.");
            var replacement = ledger;
            foreach (var door in GetOfferedDoors(step).Where(door => door.Placement.IsSpecial))
            {
                if (preserveLedgerOnFailure && ReferenceEquals(replacement, ledger)) replacement = ledger.Fork();
                string id = door.Placement.OpportunityId;
                var transition = id == opportunityId ? replacement.Enter(id) : replacement.Decline(id);
                if (transition == OpportunityTransitionResult.Rejected) throw new InvalidOperationException("Entry ledger disagrees with the committed offer.");
            }
            selections.Add(step, new RoomSelectionRecord(step, opportunityId, enteredRoomEpoch)); ledger = replacement;
            enteredRooms.Add(step, selected.Placement.RoomId);
            activeRoomEpoch = enteredRoomEpoch;
            return true;
        }

        public static RoomRunState Restore(string runId, RunGenerationIdentity identity, uint seed, bool cyclic,
            SpecialRoomBudget budget, IEnumerable<BudgetGroupLimit> groupLimits, IEnumerable<RoomPlanCycle> cycles,
            IEnumerable<RoomOfferRecord> offers, IEnumerable<RoomSelectionRecord> selections, IEnumerable<RoomOpportunity> opportunities,
            long? persistedActiveRoomEpoch = null, string continuationWitnessId = "")
        {
            var result = new RoomRunState(runId, identity, seed, cyclic, budget, groupLimits, continuationWitnessId);
            var cycleRows = (cycles ?? throw new ArgumentNullException(nameof(cycles))).ToArray();
            var offerRows = (offers ?? throw new ArgumentNullException(nameof(offers))).ToArray();
            var selectionRows = (selections ?? throw new ArgumentNullException(nameof(selections))).ToArray();
            if (cycleRows.Any(row => row == null) || offerRows.Any(row => row == null) || selectionRows.Any(row => row == null) ||
                cycleRows.Select(row => row.Index).Distinct().Count() != cycleRows.Length ||
                offerRows.Select(row => row.Step).Distinct().Count() != offerRows.Length ||
                selectionRows.Select(row => row.Step).Distinct().Count() != selectionRows.Length)
                throw new ArgumentException("Missing or duplicated persisted run records.");
            var orderedOffers = offerRows.OrderBy(row => row.Step).ToArray();
            var selected = selectionRows.ToDictionary(row => row.Step);
            int observed = 0;
            foreach (var cycle in cycleRows.OrderBy(row => row.Index))
            {
                // An invalid replay discards this entire new owner. Only live updates need ledger rollback.
                result.AppendCycle(cycle, preserveLedgerOnFailure: false);
                while (observed < orderedOffers.Length && orderedOffers[observed].Step <= cycle.LastStep)
                {
                    var offer = orderedOffers[observed];
                    if (offer.Step < cycle.FirstStep || offer.Step != result.CommittedStep + 1 || offer.Sequence != observed + 1L)
                        throw new ArgumentException("Persisted offers have a gap or an invalid decision sequence.");
                    if (offer.SourceRoomEpoch > result.LastRoomEpoch)
                        result.RebindRoomEpoch(runId, result.LastRoomEpoch, offer.SourceRoomEpoch);
                    result.OfferNext(runId, offer.SourceRoomEpoch, offer.AcceptedConditionalIds, offer.OrdinaryBindings, preserveLedgerOnFailure: false);
                    observed++;
                    if (selected.TryGetValue(offer.Step, out var selection))
                        result.CommitSelection(runId, selection.Step, selection.OpportunityId, offer.SourceRoomEpoch, selection.RoomEpoch,
                            preserveLedgerOnFailure: false);
                }
            }
            if (observed != offerRows.Length || result.CommittedStep != selectionRows.Length)
                throw new ArgumentException("Persisted state extends outside the committed plan.");
            if (persistedActiveRoomEpoch.HasValue)
            {
                if (persistedActiveRoomEpoch.Value < result.LastRoomEpoch) throw new ArgumentException("Persisted room epoch moved backwards.");
                if (persistedActiveRoomEpoch.Value > result.LastRoomEpoch)
                    result.RebindRoomEpoch(runId, result.LastRoomEpoch, persistedActiveRoomEpoch.Value);
            }
            var persistedLedger = (opportunities ?? throw new ArgumentNullException(nameof(opportunities))).ToArray();
            if (persistedLedger.Length != result.ledger.Count || persistedLedger.Any(row => row == null) ||
                persistedLedger.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != persistedLedger.Length ||
                persistedLedger.Any(row => !result.ledger.TryGet(row.Id, out var expected) ||
                    !expected.SameBinding(row) || expected.State != row.State))
                throw new ArgumentException("Persisted opportunity ledger differs from the recorded decisions.");
            return result;
        }

        private IReadOnlyList<RoomDoorPlan> Effective(RoomOfferRecord decision,bool includeConditional=true)
        {
            var rows = CycleFor(decision.Step).GetDoors(decision.Step);
            var result = rows.Where(row => !row.Placement.Optional).OrderBy(row => row.Placement.DoorIndex).ToList();
            foreach(var binding in decision.OrdinaryBindings)
            {
                int index=result.FindIndex(door=>door.Placement.OpportunityId==binding.OpportunityId);
                if(index<0||!result[index].IsRandomChoice||result[index].Placement.IsSpecial||result[index].Placement.SingleDoor)
                    throw new ArgumentException("A frozen ordinary binding cannot replace a fixed or special opportunity.");
                var door=result[index];var p=door.Placement;
                var option=new RoomPlacementOption(p.GlobalStep,p.DoorIndex,p.StageId,binding.RoomId);
                var demand=new RoomPlacementDemand(p.OpportunityId,p.RuleId,new[]{option},p.GroupId,p.Optional);
                result[index]=new RoomDoorPlan(new RoomPlacement(demand,option),door.RewardKey,binding.PresentationKey,
                    door.ConditionPolicyKey,door.EntryFeeKey,door.ConditionalChange,door.IsRandomChoice);
            }
            foreach (var conditional in rows.Where(row => includeConditional && row.Placement.Optional && decision.AcceptedConditionalIds.Contains(row.Placement.OpportunityId))
                         .OrderBy(row => row.Placement.OpportunityId, StringComparer.Ordinal))
                if (conditional.ConditionalChange == ConditionalDoorChange.Replace) result[conditional.Placement.DoorIndex] = conditional;
                else result.Add(conditional);
            return result.AsReadOnly();
        }
        public RoomPlanCycle CycleFor(int step)
        {
            // Cycles start at index zero, have the same length, and are appended consecutively.
            if (step > 0 && cycles.TryGetValue(0, out var first) &&
                cycles.TryGetValue((step - 1) / first.Length, out var cycle))
                return cycle;
            throw new InvalidOperationException("The requested cycle has not been committed.");
        }
        private void RequireRun(string runId)
        {
            if (!StringComparer.Ordinal.Equals(RunId, runId)) throw new InvalidOperationException("A stale run cannot change the current session.");
        }
    }
}
