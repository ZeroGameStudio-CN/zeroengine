using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Rooms
{
    // Wire/save DTOs contain only explicit primitives. Unity/ES3/transport stay with their existing adapters.
    [Serializable]
    public sealed class RoomRunRecord
    {
        public string Format = RunGenerationIdentity.CurrentAlgorithm;
        public int PlanSchema = RunGenerationIdentity.CurrentPlanSchema;
        public int StateSchema = RunGenerationIdentity.CurrentStateSchema;
        public string RunId;
        public uint Seed;
        public bool Cyclic;
        public string ContinuationWitnessId;
        public RoomGenerationIdentityRecord Identity;
        public int GuaranteedCount;
        public int OptionalLimit;
        public int CountSchema;
        public int SpecialCountMaximum;
        public int ConditionalCountMinimum;
        public int BudgetScope;
        public RoomBudgetGroupRecord[] Groups;
        public RoomPlanCycleRecord[] Cycles;
        public RoomOfferStateRecord[] Offers;
        public RoomSelectionStateRecord[] Selections;
        public RoomOpportunityStateRecord[] Opportunities;
        public string[] ArchivedCycleBlocks;
        public int ArchivedCycleCount;
        public string ArchivedHistoryRootSha256;
        public long ProgressEventOrdinal;
        public long ActiveRoomEpoch;
        public int EnteredRoomCount;
        public int StageRoomCount;

        public bool ShouldSerializeArchivedCycleBlocks() => ArchivedCycleBlocks != null;
        public bool ShouldSerializeArchivedCycleCount() => ArchivedCycleCount > 0;
        public bool ShouldSerializeArchivedHistoryRootSha256() => !string.IsNullOrEmpty(ArchivedHistoryRootSha256);
        public RoomRunRecord Copy() => (RoomRunRecord)MemberwiseClone();
    }

    [Serializable]
    public sealed class RoomGenerationIdentityRecord
    {
        public string Algorithm, ModeId, ProfileId, ModePolicyRevision, GameplayContentHash,
            GenerationRulesHash, ResourceBindingHash, RulesetIdentity;
        public int AlgorithmVersion;
    }
    [Serializable]
    public sealed class RoomBudgetGroupRecord { public string Id; public int Minimum, Maximum, Scope; }
    [Serializable]
    public sealed class RoomPlanCycleRecord
    {
        public int Index, Length;
        public string Fingerprint;
        public RoomDoorPlanRecord[] Doors;
        public RoomVariantDecisionRecord[] Variants;
    }
    [Serializable]
    public sealed class RoomVariantDecisionRecord { public string Group, Variant; }
    [Serializable]
    public sealed class RoomDoorPlanRecord
    {
        public string OpportunityId, RuleId, GroupId, StageId, RoomId, RewardKey, PresentationKey, ConditionPolicyKey, EntryFeeKey;
        public int Step, DoorIndex, ConditionalChange;
        public bool Optional, SingleDoor, IsRandomChoice;
    }
    [Serializable]
    public sealed class RoomOfferStateRecord
    {
        public int Step;
        public long Sequence, SourceRoomEpoch;
        public string[] AcceptedConditionalIds;
        public RoomOfferBindingRecord[] OrdinaryBindings;
    }
    [Serializable] public sealed class RoomOfferBindingRecord {public string OpportunityId,RoomId,PresentationKey;}
    [Serializable]
    public sealed class RoomSelectionStateRecord { public int Step; public string OpportunityId; public long RoomEpoch; }
    [Serializable]
    public sealed class RoomOpportunityStateRecord
    {
        public string Id, RuleId, GroupId, RoomId;
        public int CycleIndex, Step, State;
        public bool Optional;
    }

    public static class RoomRunRecordCodec
    {
        public const int ArchivedStateSchema = RoomRunCheckpointArchive.StateSchema;
        public const int ExternalArchivedStateSchema = RoomRunCheckpointArchive.ExternalStateSchema;

        public static RoomRunRecord Capture(RoomRunState state, long progressEventOrdinal, int enteredRoomCount, int stageRoomCount)
        {
            var result = CaptureHeader(state, progressEventOrdinal, enteredRoomCount, stageRoomCount);
            var cycles = state.Cycles;
            var cycleRecords = new RoomPlanCycleRecord[cycles.Count];
            for (int i = 0; i < cycles.Count; i++)
                cycleRecords[i] = CaptureCycleRecord(cycles[i]);
            result.Cycles = cycleRecords;

            var offers = state.Offers;
            var offerRecords = new RoomOfferStateRecord[offers.Count];
            for (int i = 0; i < offers.Count; i++)
                offerRecords[i] = CaptureOffer(offers[i]);
            result.Offers = offerRecords;

            var selections = state.Selections;
            var selectionRecords = new RoomSelectionStateRecord[selections.Count];
            for (int i = 0; i < selections.Count; i++)
                selectionRecords[i] = CaptureSelection(selections[i]);
            result.Selections = selectionRecords;

            var opportunities = state.Opportunities;
            var opportunityRecords = new RoomOpportunityStateRecord[opportunities.Count];
            for (int i = 0; i < opportunities.Count; i++)
                opportunityRecords[i] = CaptureOpportunity(opportunities[i]);
            result.Opportunities = opportunityRecords;

            if (Classify(result) != SavedRunFormat.Current)
                throw new ArgumentException("Run record is absent, corrupt or unsupported.");
            if (result.Cycles.Length == 0)
                throw new ArgumentException("A persisted run requires a room plan.");
            ValidateProgressCounters(result, result.Selections.Length);
            return result;
        }

        public static RoomRunRecord CaptureEndlessCheckpoint(RoomRunState state, long progressEventOrdinal, int enteredRoomCount,
            int stageRoomCount)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (!state.Cyclic || state.CycleCount < 2 || state.CommittedStep != enteredRoomCount)
                return Capture(state, progressEventOrdinal, enteredRoomCount, stageRoomCount);

            int activeCycleIndex = state.CycleCount - 1;
            var result = CaptureHeader(state, progressEventOrdinal, enteredRoomCount, stageRoomCount);
            ValidateProgressCounters(result, state.CommittedStep);
            string[] archived = RoomRunCheckpointArchive.CaptureCompletedCycles(state, activeCycleIndex);
            if (archived == null)
                return Capture(state, progressEventOrdinal, enteredRoomCount, stageRoomCount);

            var active = CaptureCycle(state, activeCycleIndex);
            result.StateSchema = ArchivedStateSchema;
            result.ArchivedCycleBlocks = archived;
            result.Cycles = new[] { active.Cycle };
            result.Offers = active.Offers;
            result.Selections = active.Selections;
            result.Opportunities = active.Opportunities;
            if (!RoomRunCheckpointArchive.HasValidShape(result))
                throw new InvalidOperationException("The captured Endless checkpoint cannot be archived.");
            return result;
        }

        public static RoomRunRecord CaptureEndlessExternalCheckpoint(RoomRunState state, long progressEventOrdinal,
            int enteredRoomCount, int stageRoomCount)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (!state.Cyclic || state.CycleCount < 2 || state.CommittedStep != enteredRoomCount)
                return Capture(state, progressEventOrdinal, enteredRoomCount, stageRoomCount);

            int activeCycleIndex = state.CycleCount - 1;
            var result = CaptureHeader(state, progressEventOrdinal, enteredRoomCount, stageRoomCount);
            ValidateProgressCounters(result, state.CommittedStep);
            if (activeCycleIndex > RoomRunCheckpointArchive.MaxArchivedCycleCount)
                throw new InvalidOperationException("Too many external archived room cycles.");
            if (!RoomRunCheckpointArchive.TryCaptureCompletedCyclesExternal(
                    state,
                    activeCycleIndex,
                    out RoomRunCheckpointArchive.ExternalArchiveData externalData))
                return Capture(state, progressEventOrdinal, enteredRoomCount, stageRoomCount);

            var active = CaptureCycle(state, activeCycleIndex);
            result.StateSchema = ExternalArchivedStateSchema;
            result.ArchivedCycleBlocks = null;
            result.ArchivedCycleCount = externalData.Count;
            result.ArchivedHistoryRootSha256 = externalData.HistoryRootSha256;
            result.Cycles = new[] { active.Cycle };
            result.Offers = active.Offers;
            result.Selections = active.Selections;
            result.Opportunities = active.Opportunities;
            if (!RoomRunCheckpointArchive.HasValidExternalShape(result))
                throw new InvalidOperationException("The captured Endless checkpoint cannot use external cold archive.");
            RoomRunCheckpointArchive.AttachExternalData(result, externalData);
            return result;
        }

        private static RoomRunRecord CaptureHeader(RoomRunState state, long progressEventOrdinal, int enteredRoomCount, int stageRoomCount)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var budget = state.Budget;
            var identity = state.Identity;
            return new RoomRunRecord
            {
                RunId = state.RunId,
                Seed = state.Seed,
                Cyclic = state.Cyclic,
                ContinuationWitnessId = state.ContinuationWitnessId,
                Identity = new RoomGenerationIdentityRecord
                {
                    Algorithm = identity.Algorithm, AlgorithmVersion = identity.AlgorithmVersion, ModeId = identity.ModeId.Value,
                    ProfileId = identity.ProfileId.Value, ModePolicyRevision = identity.ModePolicyRevision,
                    GameplayContentHash = identity.GameplayContentHash, GenerationRulesHash = identity.GenerationRulesHash,
                    ResourceBindingHash = identity.ResourceBindingHash, RulesetIdentity = identity.RulesetIdentity
                },
                GuaranteedCount = budget.Count.Min,
                OptionalLimit = budget.ConditionalCount.Max,
                CountSchema = 1,
                SpecialCountMaximum = budget.Count.Max,
                ConditionalCountMinimum = budget.ConditionalCount.Min,
                BudgetScope = (int)budget.Scope,
                Groups = state.GroupLimits.OrderBy(group => group.Id).Select(group => new RoomBudgetGroupRecord
                    { Id = group.Id.Value, Minimum = group.Count.Min, Maximum = group.Count.Max, Scope = (int)group.Scope }).ToArray(),
                ProgressEventOrdinal = progressEventOrdinal,
                ActiveRoomEpoch = state.LastRoomEpoch,
                EnteredRoomCount = enteredRoomCount,
                StageRoomCount = stageRoomCount
            };
        }

        internal static RoomRunCycleCheckpoint CaptureCycle(RoomRunState state, int cycleIndex)
        {
            var cycle = state.GetCycle(cycleIndex);
            var offers = new List<RoomOfferStateRecord>();
            var selections = new List<RoomSelectionStateRecord>();
            for (int offset = 0; offset < cycle.Length; offset++)
            {
                int step = cycle.FirstStep + offset;
                if (state.TryGetOffer(step, out var offer)) offers.Add(CaptureOffer(offer));
                if (state.TryGetSelection(step, out var selection)) selections.Add(CaptureSelection(selection));
            }

            return new RoomRunCycleCheckpoint
            {
                Cycle = CaptureCycleRecord(cycle),
                Offers = offers.ToArray(),
                Selections = selections.ToArray(),
                Opportunities = cycle.Doors.Where(door => door.Placement.IsSpecial)
                    .Select(door => state.GetOpportunity(door.Placement.OpportunityId))
                    .OrderBy(row => row.GlobalStep).ThenBy(row => row.Id, StringComparer.Ordinal)
                    .Select(CaptureOpportunity).ToArray()
            };
        }

        private static RoomPlanCycleRecord CaptureCycleRecord(RoomPlanCycle cycle)
        {
            var doors = cycle.Doors;
            var doorRecords = new RoomDoorPlanRecord[doors.Count];
            for (int i = 0; i < doors.Count; i++)
            {
                var door = doors[i];
                var placement = door.Placement;
                doorRecords[i] = new RoomDoorPlanRecord
                {
                    OpportunityId = placement.OpportunityId,
                    RuleId = placement.RuleId.Value,
                    GroupId = placement.GroupId?.Value ?? "",
                    StageId = placement.StageId.Value,
                    RoomId = placement.RoomId.Value,
                    Step = placement.GlobalStep,
                    DoorIndex = placement.DoorIndex,
                    Optional = placement.Optional,
                    SingleDoor = placement.SingleDoor,
                    IsRandomChoice = door.IsRandomChoice,
                    ConditionalChange = (int)door.ConditionalChange,
                    ConditionPolicyKey = door.ConditionPolicyKey,
                    RewardKey = door.RewardKey,
                    PresentationKey = door.PresentationKey,
                    EntryFeeKey = door.EntryFeeKey
                };
            }

            var variantMap = cycle.VariantDecisions;
            var variants = new RoomVariantDecisionRecord[variantMap.Count];
            int vi = 0;
            foreach (var pair in variantMap)
                variants[vi++] = new RoomVariantDecisionRecord { Group = pair.Key, Variant = pair.Value };
            if (variants.Length > 1)
                Array.Sort(variants, (a, b) => string.CompareOrdinal(a.Group, b.Group));

            return new RoomPlanCycleRecord
            {
                Index = cycle.Index,
                Length = cycle.Length,
                Fingerprint = cycle.Fingerprint,
                Variants = variants,
                Doors = doorRecords
            };
        }

        private static RoomOfferStateRecord CaptureOffer(RoomOfferRecord offer)
        {
            var accepted = offer.AcceptedConditionalIds;
            var acceptedCopy = new string[accepted.Count];
            for (int i = 0; i < accepted.Count; i++)
                acceptedCopy[i] = accepted[i];

            var bindings = offer.OrdinaryBindings;
            var bindingRecords = new RoomOfferBindingRecord[bindings.Count];
            for (int i = 0; i < bindings.Count; i++)
            {
                var binding = bindings[i];
                bindingRecords[i] = new RoomOfferBindingRecord
                {
                    OpportunityId = binding.OpportunityId,
                    RoomId = binding.RoomId.Value,
                    PresentationKey = binding.PresentationKey
                };
            }

            return new RoomOfferStateRecord
            {
                Step = offer.Step,
                Sequence = offer.Sequence,
                SourceRoomEpoch = offer.SourceRoomEpoch,
                AcceptedConditionalIds = acceptedCopy,
                OrdinaryBindings = bindingRecords
            };
        }

        private static RoomSelectionStateRecord CaptureSelection(RoomSelectionRecord selection) => new()
        {
            Step = selection.Step,
            OpportunityId = selection.OpportunityId,
            RoomEpoch = selection.RoomEpoch
        };

        private static RoomOpportunityStateRecord CaptureOpportunity(RoomOpportunity opportunity) => new()
        {
            Id = opportunity.Id, RuleId = opportunity.RuleId.Value, GroupId = opportunity.GroupId.Value,
            RoomId = opportunity.RoomId.Value, CycleIndex = opportunity.CycleIndex, Step = opportunity.GlobalStep,
            Optional = opportunity.Optional, State = (int)opportunity.State
        };

        public static SavedRunFormat Classify(RoomRunRecord record)
        {
            if (record == null) return SavedRunFormat.Corrupt;
            if (record.CountSchema > 1) return SavedRunFormat.UnknownOrFuture;
            bool archived = record.StateSchema == ArchivedStateSchema && record.ArchivedCycleBlocks != null;
            bool externalArchived = record.StateSchema == ExternalArchivedStateSchema;
            if (record.Format != RunGenerationIdentity.CurrentAlgorithm || record.PlanSchema > RunGenerationIdentity.CurrentPlanSchema ||
                (!archived && !externalArchived && record.StateSchema > RunGenerationIdentity.CurrentStateSchema) || record.Identity != null &&
                (record.Identity.Algorithm != RunGenerationIdentity.CurrentAlgorithm ||
                 record.Identity.AlgorithmVersion > RunGenerationIdentity.CurrentAlgorithmVersion))
                return SavedRunFormat.UnknownOrFuture;
            if (record.PlanSchema != RunGenerationIdentity.CurrentPlanSchema ||
                (!archived && !externalArchived && (record.StateSchema != RunGenerationIdentity.CurrentStateSchema ||
                    record.ArchivedCycleBlocks != null || record.ArchivedCycleCount != 0 ||
                    !string.IsNullOrEmpty(record.ArchivedHistoryRootSha256))) ||
                (archived && (!RoomRunCheckpointArchive.HasValidShape(record) ||
                    record.ArchivedCycleCount != 0 || !string.IsNullOrEmpty(record.ArchivedHistoryRootSha256))) ||
                (externalArchived && !RoomRunCheckpointArchive.HasValidExternalShape(record)) ||
                record.Identity == null || record.Identity.AlgorithmVersion != RunGenerationIdentity.CurrentAlgorithmVersion)
                return SavedRunFormat.Corrupt;
            return SavedRunFormat.Current;
        }

        public static RoomRunRecord ExpandArchivedHistory(RoomRunRecord record)
        {
            if (record?.StateSchema != ArchivedStateSchema && record?.StateSchema != ExternalArchivedStateSchema)
                return record;
            if (Classify(record) != SavedRunFormat.Current)
                throw new ArgumentException("The archived room record is corrupt or unsupported.");
            return RoomRunCheckpointArchive.Expand(record);
        }

        public static RoomRunState Restore(RoomRunRecord record)
        {
            if (Classify(record) != SavedRunFormat.Current) throw new ArgumentException("Run record is absent, corrupt or unsupported.");
            var archived = record.ArchivedCycleBlocks?.ToArray();
            RoomRunCheckpointArchive.ExternalArchiveData externalData = null;
            if (archived != null)
            {
                record = record.Copy();
                record.ArchivedCycleBlocks = archived;
                record = RoomRunCheckpointArchive.Expand(record);
            }
            else if (record.StateSchema == ExternalArchivedStateSchema)
            {
                if (!RoomRunCheckpointArchive.TryGetExternalData(record, out externalData))
                    throw new ArgumentException("External archived room record has not been hydrated from verified cold storage.");
                record = RoomRunCheckpointArchive.Expand(record);
            }
            RequireRows(record.Groups); RequireRows(record.Cycles); RequireRows(record.Offers);
            RequireRows(record.Selections); RequireRows(record.Opportunities);
            if (record.Cycles.Length == 0) throw new ArgumentException("A persisted run requires a room plan.");
            ValidateProgressCounters(record, record.Selections.Length);
            var header = record.Identity;
            var identity = new RunGenerationIdentity(new GameModeId(header.ModeId), new GenerationProfileId(header.ProfileId),
                header.ModePolicyRevision, header.GameplayContentHash, header.GenerationRulesHash, header.ResourceBindingHash,
                header.RulesetIdentity, header.Algorithm, header.AlgorithmVersion, record.PlanSchema, record.StateSchema);
            if (record.CountSchema < 0 || record.CountSchema > 1) throw new ArgumentException("Unsupported saved count schema.");
            // Normalize the previous fixed-budget DTO once; active planning uses only ranges.
            int maximum = record.CountSchema == 0 ? checked(record.GuaranteedCount + record.OptionalLimit) : record.SpecialCountMaximum;
            var budget = new SpecialRoomBudget(new RoomCountRange(record.GuaranteedCount, maximum),
                new RoomCountRange(record.CountSchema == 0 ? 0 : record.ConditionalCountMinimum, record.OptionalLimit), (BudgetScope)record.BudgetScope);
            var groups = record.Groups.Select(row => new BudgetGroupLimit(new BudgetGroupId(row.Id), new RoomCountRange(row.Minimum, row.Maximum), (BudgetScope)row.Scope)).ToArray();
            var cycles = record.Cycles.Select(ReadCycle).ToArray();
            var offers = record.Offers.Select(row => new RoomOfferRecord(row.Step, row.Sequence, row.SourceRoomEpoch, row.AcceptedConditionalIds,
                (row.OrdinaryBindings??throw new ArgumentException("Missing frozen ordinary bindings.")).Select(binding=>binding==null?
                    throw new ArgumentException("Null ordinary binding."):new RoomOfferBinding(binding.OpportunityId,new RoomId(binding.RoomId),binding.PresentationKey)))).ToArray();
            var selections = record.Selections.Select(row => new RoomSelectionRecord(row.Step, row.OpportunityId, row.RoomEpoch)).ToArray();
            var opportunities = record.Opportunities.Select(row => new RoomOpportunity(row.Id, new PlacementRuleId(row.RuleId),
                new BudgetGroupId(row.GroupId), new RoomId(row.RoomId), row.CycleIndex, row.Step, row.Optional, (OpportunityState)row.State)).ToArray();
            var state = RoomRunState.Restore(record.RunId, identity, record.Seed, record.Cyclic, budget, groups, cycles, offers, selections,
                opportunities, record.ActiveRoomEpoch, record.ContinuationWitnessId);
            if (archived != null) RoomRunCheckpointArchive.RememberValidatedCycles(state, archived);
            else if (externalData != null) RoomRunCheckpointArchive.RememberValidatedExternalCycles(state, externalData);
            return state;
        }

        private static void ValidateProgressCounters(RoomRunRecord record, int selections)
        {
            if (record.ProgressEventOrdinal < 0 || record.EnteredRoomCount < 0 || record.StageRoomCount < 0 ||
                record.StageRoomCount > record.EnteredRoomCount || record.ProgressEventOrdinal < record.EnteredRoomCount ||
                record.EnteredRoomCount < selections)
                throw new ArgumentException("Persisted room counters are inconsistent.");
        }

        private static RoomPlanCycle ReadCycle(RoomPlanCycleRecord row)
        {
            RequireRows(row.Doors); RequireRows(row.Variants);
            if (row.Variants.Select(value => value.Group).Distinct(StringComparer.Ordinal).Count() != row.Variants.Length)
                throw new ArgumentException("Duplicate persisted variant decisions.");
            var cycle = new RoomPlanCycle(row.Index, row.Length, row.Doors.Select(ReadDoor),
                row.Variants.ToDictionary(value => value.Group, value => value.Variant, StringComparer.Ordinal));
            if (!StringComparer.Ordinal.Equals(cycle.Fingerprint, row.Fingerprint))
                throw new ArgumentException("Persisted plan content differs from its fingerprint.");
            return cycle;
        }

        private static RoomDoorPlan ReadDoor(RoomDoorPlanRecord row)
        {
            var option = new RoomPlacementOption(row.Step, row.DoorIndex, new StageId(row.StageId), new RoomId(row.RoomId), singleDoor: row.SingleDoor);
            var demand = new RoomPlacementDemand(row.OpportunityId, new PlacementRuleId(row.RuleId), new[] { option },
                string.IsNullOrEmpty(row.GroupId) ? (BudgetGroupId?)null : new BudgetGroupId(row.GroupId), row.Optional);
            return new RoomDoorPlan(new RoomPlacement(demand, option), row.RewardKey, row.PresentationKey,
                row.ConditionPolicyKey, row.EntryFeeKey, (ConditionalDoorChange)row.ConditionalChange, row.IsRandomChoice);
        }

        private static void RequireRows<T>(T[] rows) where T : class
        {
            if (rows == null || rows.Any(row => row == null)) throw new ArgumentException("A required run-record array or row is missing.");
        }
    }
}
