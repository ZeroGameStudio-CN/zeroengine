using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ZeroEngine.Director
{
    public enum DirectorExecutionMode
    {
        Disabled = 0,
        ShadowOnly = 1,
        ExecuteBounded = 2
    }

    public enum DirectorDecisionKind
    {
        Unchanged = 0,
        ApprovedAction = 1,
        BlockedByConstraint = 2,
        BlockedByConflict = 3
    }

    public enum DirectorActionKind
    {
        None = 0,
        WithinTierAffinity = 1,
        OptionalSupplyHint = 2,
        OptionalRouteHint = 3
    }

    public enum DirectorReceiptStage
    {
        Reserved = 0,
        Frozen = 1,
        Displayed = 2,
        Committed = 3,
        CancelledNoSideEffect = 4,
        Expired = 5,
        Conflict = 6
    }

    public static class DirectorRejectionCode
    {
        public const string None = "";
        public const string Disabled = "Disabled";
        public const string ModeForbidden = "ModeForbidden";
        public const string RestrictedRunContext = "RestrictedRunContext";
        public const string OpportunityNotEligible = "OpportunityNotEligible";
        public const string AlreadyFrozen = "AlreadyFrozen";
        public const string UnresolvedPendingOrConflict = "UnresolvedPendingOrConflict";
        public const string MissingRequiredEvidence = "MissingRequiredEvidence";
        public const string AlreadySupported = "AlreadySupported";
        public const string QuotaExhausted = "QuotaExhausted";
        public const string CooldownActive = "CooldownActive";
        public const string BelowMissThreshold = "BelowMissThreshold";
        public const string BelowUtilityThreshold = "BelowUtilityThreshold";
        public const string InvalidUtilityBounds = "InvalidUtilityBounds";
        public const string WeightCapExceeded = "WeightCapExceeded";
        public const string UnknownOrDisallowedAction = "UnknownOrDisallowedAction";
        public const string ChannelDisallowed = "ChannelDisallowed";
        public const string DuplicateProposalId = "DuplicateProposalId";
        public const string NoProposals = "NoProposals";
        public const string OutrankedByHigherPriority = "OutrankedByHigherPriority";
        public const string StateRevisionMismatch = "StateRevisionMismatch";
        public const string ShadowModeNoReservation = "ShadowModeNoReservation";
    }

    public static class DirectorDigest
    {
        private const ulong OffsetBasis = 14695981039346656037UL;
        private const ulong Prime = 1099511628211UL;

        public static string ComputeHex(params string[] parts)
        {
            ulong hash = OffsetBasis;
            if (parts != null)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    FeedString(ref hash, parts[i] ?? string.Empty);
                    FeedByte(ref hash, 0x1F);
                }
            }
            return hash.ToString("x16");
        }

        private static void FeedString(ref ulong hash, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            for (int i = 0; i < bytes.Length; i++)
                FeedByte(ref hash, bytes[i]);
        }

        private static void FeedByte(ref ulong hash, byte b)
        {
            hash ^= b;
            hash *= Prime;
        }
    }

    public sealed class DirectorProfile
    {
        public string ProfileId { get; set; } = "director.study.v1";
        public string RuleVersion { get; set; } = "0.1.0";
        public DirectorExecutionMode Mode { get; set; } = DirectorExecutionMode.Disabled;
        public bool AllowShadowObservationInRestrictedRuns { get; set; } = true;
        public List<string> AllowedExecuteRunModes { get; set; } = new();
        public List<string> AllowedChannels { get; set; } = new() { "growth" };
        public List<DirectorActionKind> AllowedActions { get; set; } = new() { DirectorActionKind.WithinTierAffinity };
        public int RollingWindowCombatRooms { get; set; } = 3;
        public int MaxOptionalUsesPerChannelWindow { get; set; } = 1;
        public int MaxGlobalOptionalUsesPerWindow { get; set; } = 1;
        public int CooldownCombatRooms { get; set; } = 2;
        public int MinimumEligibleMisses { get; set; } = 2;
        public int MinUtilityScore { get; set; } = 50;
        public int MaxRelativeWeightBasisPoints { get; set; } = 12500;
        public bool SuppressOnGuaranteedSupportInRoom { get; set; } = true;
        public bool SpendOnFirstVisibleOffer { get; set; } = true;
        public int MaxTraceEntries { get; set; } = 256;

        public static DirectorProfile CreateDefaultDisabled(string profileId = "director.disabled.v1") =>
            new() { ProfileId = profileId, Mode = DirectorExecutionMode.Disabled };

        public static DirectorProfile CreateDefaultShadow(string profileId = "director.shadow.v1") =>
            new() { ProfileId = profileId, Mode = DirectorExecutionMode.ShadowOnly };

        public static DirectorProfile CreateBoundedGrowthExperiment(
            string profileId = "director.growth.study.v1",
            int maxWeightBps = 12500,
            int minimumEligibleMisses = 2,
            int rollingWindowCombatRooms = 3,
            params string[] allowedExecuteRunModes)
        {
            var profile = new DirectorProfile
            {
                ProfileId = profileId,
                Mode = DirectorExecutionMode.ExecuteBounded,
                MaxRelativeWeightBasisPoints = maxWeightBps,
                MinimumEligibleMisses = minimumEligibleMisses,
                RollingWindowCombatRooms = rollingWindowCombatRooms,
                CooldownCombatRooms = Math.Max(0, rollingWindowCombatRooms - 1),
            };
            if (allowedExecuteRunModes != null)
            {
                for (int i = 0; i < allowedExecuteRunModes.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(allowedExecuteRunModes[i]))
                        profile.AllowedExecuteRunModes.Add(allowedExecuteRunModes[i]);
                }
            }
            return profile;
        }

        public DirectorProfile Clone() => new()
        {
            ProfileId = ProfileId,
            RuleVersion = RuleVersion,
            Mode = Mode,
            AllowShadowObservationInRestrictedRuns = AllowShadowObservationInRestrictedRuns,
            AllowedExecuteRunModes = new List<string>(AllowedExecuteRunModes ?? new List<string>()),
            AllowedChannels = new List<string>(AllowedChannels ?? new List<string>()),
            AllowedActions = new List<DirectorActionKind>(AllowedActions ?? new List<DirectorActionKind>()),
            RollingWindowCombatRooms = RollingWindowCombatRooms,
            MaxOptionalUsesPerChannelWindow = MaxOptionalUsesPerChannelWindow,
            MaxGlobalOptionalUsesPerWindow = MaxGlobalOptionalUsesPerWindow,
            CooldownCombatRooms = CooldownCombatRooms,
            MinimumEligibleMisses = MinimumEligibleMisses,
            MinUtilityScore = MinUtilityScore,
            MaxRelativeWeightBasisPoints = MaxRelativeWeightBasisPoints,
            SuppressOnGuaranteedSupportInRoom = SuppressOnGuaranteedSupportInRoom,
            SpendOnFirstVisibleOffer = SpendOnFirstVisibleOffer,
            MaxTraceEntries = MaxTraceEntries
        };

        public string ComputeRuleDigest()
        {
            string modes = AllowedExecuteRunModes != null
                ? string.Join(",", AllowedExecuteRunModes.OrderBy(x => x, StringComparer.Ordinal))
                : string.Empty;
            string channels = AllowedChannels != null
                ? string.Join(",", AllowedChannels.OrderBy(x => x, StringComparer.Ordinal))
                : string.Empty;
            string actions = AllowedActions != null
                ? string.Join(",", AllowedActions.Select(a => ((int)a).ToString()).OrderBy(x => x, StringComparer.Ordinal))
                : string.Empty;

            return DirectorDigest.ComputeHex(
                ProfileId,
                RuleVersion,
                ((int)Mode).ToString(),
                AllowShadowObservationInRestrictedRuns ? "1" : "0",
                modes,
                channels,
                actions,
                RollingWindowCombatRooms.ToString(),
                MaxOptionalUsesPerChannelWindow.ToString(),
                MaxGlobalOptionalUsesPerWindow.ToString(),
                CooldownCombatRooms.ToString(),
                MinimumEligibleMisses.ToString(),
                MinUtilityScore.ToString(),
                MaxRelativeWeightBasisPoints.ToString(),
                SuppressOnGuaranteedSupportInRoom ? "1" : "0",
                SpendOnFirstVisibleOffer ? "1" : "0");
        }
    }

    public sealed class DirectorRunSnapshot
    {
        public string RunId { get; set; } = string.Empty;
        public string ModeId { get; set; } = string.Empty;
        public bool IsLeaderboardEligible { get; set; }
        public bool IsMultiplayer { get; set; }
        public bool IsLoadedLegacySave { get; set; }
        public string ContentVersion { get; set; } = string.Empty;
        public string RuleVersion { get; set; } = string.Empty;
        public int CommittedCombatRooms { get; set; }
        public string CurrentRoomId { get; set; } = string.Empty;
        public long CurrentRoomEpoch { get; set; }
        public bool GuaranteedSupportShownInRoom { get; set; }
        public string TargetKey { get; set; } = string.Empty;
        public int TargetProgressCurrent { get; set; }
        public int TargetProgressNextThreshold { get; set; }
        public int TargetEligibleMissesOverride { get; set; } = -1;
        public bool HasReachableTargetCandidate { get; set; }
        public bool HasRequiredEvidence { get; set; } = true;
        public IReadOnlyDictionary<string, int> Facts { get; set; }

        public string ComputeDigest()
        {
            string factsPart = string.Empty;
            if (Facts != null && Facts.Count > 0)
            {
                factsPart = string.Join(";",
                    Facts.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .Select(kv => kv.Key + "=" + kv.Value));
            }
            return DirectorDigest.ComputeHex(
                RunId,
                ModeId,
                IsLeaderboardEligible ? "1" : "0",
                IsMultiplayer ? "1" : "0",
                IsLoadedLegacySave ? "1" : "0",
                ContentVersion,
                RuleVersion,
                CommittedCombatRooms.ToString(),
                CurrentRoomId,
                CurrentRoomEpoch.ToString(),
                GuaranteedSupportShownInRoom ? "1" : "0",
                TargetKey,
                TargetProgressCurrent.ToString(),
                TargetProgressNextThreshold.ToString(),
                TargetEligibleMissesOverride.ToString(),
                HasReachableTargetCandidate ? "1" : "0",
                HasRequiredEvidence ? "1" : "0",
                factsPart);
        }
    }

    public sealed class DirectorOpportunity
    {
        public string OpportunityKey { get; set; } = string.Empty;
        public string Domain { get; set; } = string.Empty;
        public string Channel { get; set; } = "growth";
        public string OwnerId { get; set; } = string.Empty;
        public string PersistentNodeId { get; set; } = string.Empty;
        public string SourceInstanceId { get; set; } = string.Empty;
        public int BatchId { get; set; }
        public string OperationKind { get; set; } = string.Empty;
        public bool IsInitialFreeOffer { get; set; } = true;
        public bool IsPaidOrReroll { get; set; }
        public bool IsFixedReward { get; set; }
        public bool HasAlreadyFrozenResult { get; set; }
        public int ExpectedOfferRevision { get; set; }
        public IReadOnlyList<string> CandidateIds { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> TargetMatchingCandidateIds { get; set; } = Array.Empty<string>();
        public IReadOnlyList<DirectorActionKind> AllowedActions { get; set; } = new[] { DirectorActionKind.WithinTierAffinity };

        public string BuildStableKey()
        {
            if (!string.IsNullOrWhiteSpace(OpportunityKey))
                return OpportunityKey;
            return $"{Domain}:{OwnerId}:{PersistentNodeId}:{SourceInstanceId}:{BatchId}:{OperationKind}";
        }

        public string ComputeDigest()
        {
            string cands = CandidateIds != null ? string.Join(",", CandidateIds) : string.Empty;
            string targets = TargetMatchingCandidateIds != null ? string.Join(",", TargetMatchingCandidateIds) : string.Empty;
            string actions = AllowedActions != null
                ? string.Join(",", AllowedActions.Select(a => ((int)a).ToString()))
                : string.Empty;

            return DirectorDigest.ComputeHex(
                BuildStableKey(),
                Domain,
                Channel,
                OwnerId,
                PersistentNodeId,
                SourceInstanceId,
                BatchId.ToString(),
                OperationKind,
                IsInitialFreeOffer ? "1" : "0",
                IsPaidOrReroll ? "1" : "0",
                IsFixedReward ? "1" : "0",
                HasAlreadyFrozenResult ? "1" : "0",
                ExpectedOfferRevision.ToString(),
                cands,
                targets,
                actions);
        }
    }

    public sealed class DirectorProposal
    {
        public string ProposalId { get; set; } = string.Empty;
        public string ProposerId { get; set; } = string.Empty;
        public string Domain { get; set; } = string.Empty;
        public string Channel { get; set; } = "growth";
        public string ReasonGroup { get; set; } = "growth_gap";
        public DirectorActionKind ActionKind { get; set; } = DirectorActionKind.WithinTierAffinity;
        public int Priority { get; set; }
        public int NeedScore { get; set; }
        public int EvidenceScore { get; set; }
        public int DuplicateRiskScore { get; set; }
        public int CostScore { get; set; }
        public int RequestedWeightBasisPoints { get; set; } = 12500;
        public string TargetKey { get; set; } = string.Empty;
        public IReadOnlyList<string> TargetCandidateIds { get; set; } = Array.Empty<string>();
        public long ExpiresAtRoomEpoch { get; set; }
        public string Summary { get; set; } = string.Empty;
    }

    public sealed class DirectorProposalEvaluation
    {
        public DirectorProposal Proposal { get; }
        public int UtilityScore { get; }
        public bool Accepted { get; }
        public string RejectionCode { get; }
        public string Detail { get; }

        public DirectorProposalEvaluation(
            DirectorProposal proposal,
            int utilityScore,
            bool accepted,
            string rejectionCode,
            string detail)
        {
            Proposal = proposal;
            UtilityScore = utilityScore;
            Accepted = accepted;
            RejectionCode = rejectionCode ?? string.Empty;
            Detail = detail ?? string.Empty;
        }
    }

    public sealed class DirectorDecisionPlan
    {
        public string OpportunityKey { get; }
        public int LogicalSequence { get; }
        public string InputDigest { get; }
        public string RuleDigest { get; }
        public DirectorDecisionKind DecisionKind { get; }
        public string ReasonCode { get; }
        public DirectorProposal ApprovedProposal { get; }
        public int EffectiveWeightBasisPoints { get; }
        public IReadOnlyList<DirectorProposalEvaluation> Evaluations { get; }
        public string Explanation { get; }
        public bool IsShadowOnly { get; }

        public bool ShouldModifyDomain =>
            DecisionKind == DirectorDecisionKind.ApprovedAction
            && !IsShadowOnly
            && ApprovedProposal != null;

        public DirectorDecisionPlan(
            string opportunityKey,
            int logicalSequence,
            string inputDigest,
            string ruleDigest,
            DirectorDecisionKind decisionKind,
            string reasonCode,
            DirectorProposal approvedProposal,
            int effectiveWeightBasisPoints,
            IReadOnlyList<DirectorProposalEvaluation> evaluations,
            string explanation,
            bool isShadowOnly)
        {
            OpportunityKey = opportunityKey ?? string.Empty;
            LogicalSequence = logicalSequence;
            InputDigest = inputDigest ?? string.Empty;
            RuleDigest = ruleDigest ?? string.Empty;
            DecisionKind = decisionKind;
            ReasonCode = reasonCode ?? string.Empty;
            ApprovedProposal = approvedProposal;
            EffectiveWeightBasisPoints = effectiveWeightBasisPoints;
            Evaluations = evaluations ?? Array.Empty<DirectorProposalEvaluation>();
            Explanation = explanation ?? string.Empty;
            IsShadowOnly = isShadowOnly;
        }
    }

    public sealed class DirectorReservation
    {
        public string ReservationId { get; }
        public string OpportunityKey { get; }
        public string Channel { get; }
        public string ReasonGroup { get; }
        public int CommittedCombatRoomIndex { get; }
        public int StateRevision { get; }
        public int ExpectedOfferRevision { get; }
        public DirectorDecisionPlan Plan { get; }
        public string RunId { get; }
        public DirectorExecutionMode Mode { get; }
        public string RuleDigest { get; }
        public string InputDigest { get; }
        public long ExpiresAtRoomEpoch { get; }
        public bool IsActive { get; internal set; }
        public bool IsConsumed { get; internal set; }
        public bool WasCancelledNoSideEffect { get; internal set; }

        public DirectorReservation(
            string reservationId,
            string opportunityKey,
            string channel,
            string reasonGroup,
            int committedCombatRoomIndex,
            int stateRevision,
            int expectedOfferRevision,
            DirectorDecisionPlan plan)
            : this(
                reservationId,
                opportunityKey,
                channel,
                reasonGroup,
                committedCombatRoomIndex,
                stateRevision,
                expectedOfferRevision,
                plan,
                string.Empty,
                DirectorExecutionMode.ExecuteBounded,
                string.Empty,
                string.Empty,
                0L)
        {
        }

        public DirectorReservation(
            string reservationId,
            string opportunityKey,
            string channel,
            string reasonGroup,
            int committedCombatRoomIndex,
            int stateRevision,
            int expectedOfferRevision,
            DirectorDecisionPlan plan,
            string runId,
            DirectorExecutionMode mode,
            string ruleDigest,
            string inputDigest,
            long expiresAtRoomEpoch)
        {
            ReservationId = reservationId;
            OpportunityKey = opportunityKey;
            Channel = channel;
            ReasonGroup = reasonGroup;
            CommittedCombatRoomIndex = committedCombatRoomIndex;
            StateRevision = stateRevision;
            ExpectedOfferRevision = expectedOfferRevision;
            Plan = plan;
            RunId = runId ?? string.Empty;
            Mode = mode;
            RuleDigest = ruleDigest ?? string.Empty;
            InputDigest = inputDigest ?? string.Empty;
            ExpiresAtRoomEpoch = expiresAtRoomEpoch;
            IsActive = true;
            IsConsumed = false;
            WasCancelledNoSideEffect = false;
        }

        internal DirectorReservation Clone() => new(
            ReservationId,
            OpportunityKey,
            Channel,
            ReasonGroup,
            CommittedCombatRoomIndex,
            StateRevision,
            ExpectedOfferRevision,
            Plan,
            RunId,
            Mode,
            RuleDigest,
            InputDigest,
            ExpiresAtRoomEpoch)
        {
            IsActive = IsActive,
            IsConsumed = IsConsumed,
            WasCancelledNoSideEffect = WasCancelledNoSideEffect
        };
    }

    public sealed class DirectorReceipt
    {
        public string TransactionId { get; set; } = string.Empty;
        public string RunId { get; set; } = string.Empty;
        public string OpportunityKey { get; set; } = string.Empty;
        public string ReservationId { get; set; } = string.Empty;
        public string Domain { get; set; } = string.Empty;
        public string Channel { get; set; } = "growth";
        public string ReasonGroup { get; set; } = "growth_gap";
        public string TargetKey { get; set; } = string.Empty;
        public int DomainVersion { get; set; }
        public DirectorReceiptStage Stage { get; set; }
        public int CommittedCombatRoomIndex { get; set; }
        public long RoomEpoch { get; set; }
        public bool WasEligibleInitialFreeOffer { get; set; }
        public bool HadReachableTargetCandidate { get; set; }
        public bool TargetWasShown { get; set; }
        public bool TargetWasPicked { get; set; }
        public bool GuaranteedSupportShown { get; set; }
        public int OccurredOrder { get; set; }
        public string ParentTransactionId { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;

        public string ComputePayloadDigest() => DirectorDigest.ComputeHex(
            TransactionId,
            RunId,
            OpportunityKey,
            ReservationId,
            Domain,
            Channel,
            ReasonGroup,
            TargetKey,
            DomainVersion.ToString(),
            ((int)Stage).ToString(),
            CommittedCombatRoomIndex.ToString(),
            RoomEpoch.ToString(),
            WasEligibleInitialFreeOffer ? "1" : "0",
            HadReachableTargetCandidate ? "1" : "0",
            TargetWasShown ? "1" : "0",
            TargetWasPicked ? "1" : "0",
            GuaranteedSupportShown ? "1" : "0");
    }

    public sealed class DirectorState
    {
        public string RunId { get; set; } = string.Empty;
        public string RuleVersion { get; set; } = "0.1.0";
        public int StateRevision { get; internal set; }
        public int NextLogicalSequence { get; internal set; } = 1;
        public int LastCommittedCombatRoom { get; internal set; }

        internal readonly Dictionary<string, int> OpportunitySequences = new(StringComparer.Ordinal);
        internal readonly Queue<string> OpportunitySequenceOrder = new();
        internal readonly List<int> GlobalSpendCombatRooms = new();
        internal readonly Dictionary<string, List<int>> ChannelSpendCombatRooms = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> ConsecutiveMissesByTarget = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, DirectorReservation> ReservationsByOpportunity = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> ProcessedReceiptDigests = new(StringComparer.Ordinal);
        internal readonly Queue<string> ProcessedReceiptOrder = new();
        internal readonly HashSet<string> ConflictedChannels = new(StringComparer.Ordinal);
        internal readonly HashSet<long> GuaranteedSupportRoomEpochs = new();
        internal readonly Queue<long> GuaranteedSupportEpochOrder = new();
        private int _totalGlobalSpendsLifetime;

        public const int MaxRetainedReceiptDigests = 1024;
        public const int MaxRetainedOpportunitySequences = 1024;
        public const int MaxRetainedGuaranteedEpochs = 512;

        internal void RecordProcessedReceipt(string txId, string digest)
        {
            if (string.IsNullOrEmpty(txId)) return;
            if (!ProcessedReceiptDigests.ContainsKey(txId))
                ProcessedReceiptOrder.Enqueue(txId);
            ProcessedReceiptDigests[txId] = digest;
            while (ProcessedReceiptDigests.Count > MaxRetainedReceiptDigests && ProcessedReceiptOrder.Count > 0)
            {
                string oldest = ProcessedReceiptOrder.Dequeue();
                ProcessedReceiptDigests.Remove(oldest);
            }
        }

        internal void RecordOpportunitySequence(string opKey, int seq)
        {
            if (string.IsNullOrEmpty(opKey)) return;
            if (!OpportunitySequences.ContainsKey(opKey))
                OpportunitySequenceOrder.Enqueue(opKey);
            OpportunitySequences[opKey] = seq;
            if (OpportunitySequenceOrder.Count > MaxRetainedOpportunitySequences)
                CompactOpportunitySequenceOrder();
            while (OpportunitySequences.Count > MaxRetainedOpportunitySequences && OpportunitySequenceOrder.Count > 0)
            {
                string oldest = OpportunitySequenceOrder.Dequeue();
                if (!ReservationsByOpportunity.TryGetValue(oldest, out var res) || !res.IsActive)
                    OpportunitySequences.Remove(oldest);
            }
        }

        internal void CompactOpportunitySequenceOrder()
        {
            if (OpportunitySequenceOrder.Count <= OpportunitySequences.Count)
                return;

            int count = OpportunitySequenceOrder.Count;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                string key = OpportunitySequenceOrder.Dequeue();
                if (OpportunitySequences.ContainsKey(key) && seen.Add(key))
                    OpportunitySequenceOrder.Enqueue(key);
            }
        }

        internal void RecordGuaranteedSupportEpoch(long roomEpoch)
        {
            if (roomEpoch == 0) return;
            if (GuaranteedSupportRoomEpochs.Add(roomEpoch))
                GuaranteedSupportEpochOrder.Enqueue(roomEpoch);
            while (GuaranteedSupportRoomEpochs.Count > MaxRetainedGuaranteedEpochs && GuaranteedSupportEpochOrder.Count > 0)
                GuaranteedSupportRoomEpochs.Remove(GuaranteedSupportEpochOrder.Dequeue());
        }

        internal void RecordGlobalSpendRoom(int room, string channel)
        {
            _totalGlobalSpendsLifetime++;
            GlobalSpendCombatRooms.Add(room);
            string ch = channel ?? string.Empty;
            if (!ChannelSpendCombatRooms.TryGetValue(ch, out var list))
                ChannelSpendCombatRooms[ch] = list = new List<int>();
            list.Add(room);
        }

        internal void PruneBoundedHistory(DirectorProfile profile, long currentRoomEpoch = 0, int currentCombatRoom = 0)
        {
            if (profile == null) return;
            int keepSpan = Math.Max(profile.RollingWindowCombatRooms, profile.CooldownCombatRooms) + 4;
            int effectiveRoom = Math.Max(LastCommittedCombatRoom, currentCombatRoom);
            int cutoff = effectiveRoom - keepSpan;

            // Expire active unreceipted reservations whose room epoch, combat room, or rolling window has passed (F22 + R3-M04).
            foreach (var kv in ReservationsByOpportunity)
            {
                var res = kv.Value;
                if (res == null || !res.IsActive || res.IsConsumed) continue;
                bool expiredByEpoch = currentRoomEpoch > 0 && res.ExpiresAtRoomEpoch > 0 && currentRoomEpoch > res.ExpiresAtRoomEpoch;
                bool expiredByNextRoom = currentCombatRoom > 0 && currentCombatRoom > res.CommittedCombatRoomIndex;
                bool expiredByRoom = cutoff > 0 && res.CommittedCombatRoomIndex < cutoff;
                if (expiredByEpoch || expiredByNextRoom || expiredByRoom)
                    res.IsActive = false;
            }

            if (cutoff > 0)
            {
                GlobalSpendCombatRooms.RemoveAll(r => r < cutoff);
                foreach (var list in ChannelSpendCombatRooms.Values)
                    list.RemoveAll(r => r < cutoff);

                var staleKeys = new List<string>();
                foreach (var kv in ReservationsByOpportunity)
                {
                    if (!kv.Value.IsActive && kv.Value.CommittedCombatRoomIndex < cutoff)
                        staleKeys.Add(kv.Key);
                }
                for (int i = 0; i < staleKeys.Count; i++)
                {
                    ReservationsByOpportunity.Remove(staleKeys[i]);
                    OpportunitySequences.Remove(staleKeys[i]);
                }
                if (staleKeys.Count > 0)
                    CompactOpportunitySequenceOrder();
            }
        }

        public int GetConsecutiveMisses(string targetKey)
        {
            if (string.IsNullOrWhiteSpace(targetKey)) return 0;
            return ConsecutiveMissesByTarget.TryGetValue(targetKey, out int misses) ? misses : 0;
        }

        public void SetConsecutiveMisses(string targetKey, int misses)
        {
            if (string.IsNullOrWhiteSpace(targetKey)) return;
            ConsecutiveMissesByTarget[targetKey] = Math.Max(0, misses);
        }

        public bool HasGuaranteedSupportInRoom(long roomEpoch) =>
            roomEpoch != 0 && GuaranteedSupportRoomEpochs.Contains(roomEpoch);

        public bool IsChannelConflicted(string channel) =>
            !string.IsNullOrWhiteSpace(channel) && ConflictedChannels.Contains(channel);

        public int TotalGlobalSpends => Math.Max(_totalGlobalSpendsLifetime, GlobalSpendCombatRooms.Count);

        public int ActiveReservationCount
        {
            get
            {
                int count = 0;
                foreach (var r in ReservationsByOpportunity.Values)
                    if (r.IsActive && !r.IsConsumed) count++;
                return count;
            }
        }

        public bool TryGetReservation(string opportunityKey, out DirectorReservation reservation)
        {
            if (!string.IsNullOrWhiteSpace(opportunityKey)
                && ReservationsByOpportunity.TryGetValue(opportunityKey, out reservation))
                return true;
            reservation = null;
            return false;
        }

        public DirectorState Clone()
        {
            var copy = new DirectorState
            {
                RunId = RunId,
                RuleVersion = RuleVersion,
                StateRevision = StateRevision,
                NextLogicalSequence = NextLogicalSequence,
                LastCommittedCombatRoom = LastCommittedCombatRoom,
                _totalGlobalSpendsLifetime = _totalGlobalSpendsLifetime
            };
            foreach (var kv in OpportunitySequences)
                copy.OpportunitySequences[kv.Key] = kv.Value;
            foreach (var k in OpportunitySequenceOrder)
                copy.OpportunitySequenceOrder.Enqueue(k);
            copy.GlobalSpendCombatRooms.AddRange(GlobalSpendCombatRooms);
            foreach (var kv in ChannelSpendCombatRooms)
                copy.ChannelSpendCombatRooms[kv.Key] = new List<int>(kv.Value);
            foreach (var kv in ConsecutiveMissesByTarget)
                copy.ConsecutiveMissesByTarget[kv.Key] = kv.Value;
            foreach (var kv in ReservationsByOpportunity)
                copy.ReservationsByOpportunity[kv.Key] = kv.Value.Clone();
            foreach (var kv in ProcessedReceiptDigests)
                copy.ProcessedReceiptDigests[kv.Key] = kv.Value;
            foreach (var k in ProcessedReceiptOrder)
                copy.ProcessedReceiptOrder.Enqueue(k);
            foreach (var ch in ConflictedChannels)
                copy.ConflictedChannels.Add(ch);
            foreach (var ep in GuaranteedSupportRoomEpochs)
                copy.GuaranteedSupportRoomEpochs.Add(ep);
            foreach (var ep in GuaranteedSupportEpochOrder)
                copy.GuaranteedSupportEpochOrder.Enqueue(ep);
            return copy;
        }
    }

    public sealed class DirectorStateReadOnlyView
    {
        private readonly DirectorState _state;

        public DirectorStateReadOnlyView(DirectorState state)
        {
            _state = state ?? throw new ArgumentNullException(nameof(state));
        }

        public string RunId => _state.RunId;
        public int StateRevision => _state.StateRevision;
        public int LastCommittedCombatRoom => _state.LastCommittedCombatRoom;
        public int TotalGlobalSpends => _state.TotalGlobalSpends;
        public int ActiveReservationCount => _state.ActiveReservationCount;
        public int GetConsecutiveMisses(string targetKey) => _state.GetConsecutiveMisses(targetKey);
        public bool HasGuaranteedSupportInRoom(long roomEpoch) => _state.HasGuaranteedSupportInRoom(roomEpoch);
        public bool IsChannelConflicted(string channel) => _state.IsChannelConflicted(channel);
    }

    public sealed class DirectorTraceRecord
    {
        public int LogicalSequence { get; }
        public int CommittedCombatRoom { get; }
        public string RoomId { get; }
        public string OpportunityKey { get; }
        public DirectorExecutionMode Mode { get; }
        public DirectorDecisionPlan Plan { get; }
        public string ReservationId { get; internal set; }
        public List<DirectorReceipt> Receipts { get; } = new();
        public string ObservedOutcomeSummary { get; internal set; }

        public DirectorTraceRecord(
            int logicalSequence,
            int committedCombatRoom,
            string roomId,
            string opportunityKey,
            DirectorExecutionMode mode,
            DirectorDecisionPlan plan)
        {
            LogicalSequence = logicalSequence;
            CommittedCombatRoom = committedCombatRoom;
            RoomId = roomId ?? string.Empty;
            OpportunityKey = opportunityKey ?? string.Empty;
            Mode = mode;
            Plan = plan;
            ReservationId = string.Empty;
            ObservedOutcomeSummary = string.Empty;
        }
    }

    public sealed class DirectorReplayStep
    {
        public DirectorRunSnapshot Snapshot { get; set; }
        public DirectorOpportunity Opportunity { get; set; }
        public IReadOnlyList<DirectorReceipt> Receipts { get; set; } = Array.Empty<DirectorReceipt>();
    }

    public sealed class DirectorReplayDifference
    {
        public int StepIndex { get; }
        public int LogicalSequence { get; }
        public string OpportunityKey { get; }
        public DirectorDecisionPlan BaselinePlan { get; }
        public DirectorDecisionPlan CandidatePlan { get; }
        public string Summary { get; }

        public DirectorReplayDifference(
            int stepIndex,
            int logicalSequence,
            string opportunityKey,
            DirectorDecisionPlan baselinePlan,
            DirectorDecisionPlan candidatePlan,
            string summary)
        {
            StepIndex = stepIndex;
            LogicalSequence = logicalSequence;
            OpportunityKey = opportunityKey ?? string.Empty;
            BaselinePlan = baselinePlan;
            CandidatePlan = candidatePlan;
            Summary = summary ?? string.Empty;
        }
    }

    public sealed class DirectorReplayStepOutcome
    {
        public int StepIndex { get; }
        public string OpportunityKey { get; }
        public bool ReserveAttempted { get; }
        public bool ReserveSucceeded { get; }
        public string ReserveRejectionCode { get; }
        public int ReceiptsAppliedCount { get; }
        public int ReceiptsFailedCount { get; }
        internal int PlanIndex { get; set; } = -1;

        public DirectorReplayStepOutcome(
            int stepIndex,
            string opportunityKey,
            bool reserveAttempted,
            bool reserveSucceeded,
            string reserveRejectionCode,
            int receiptsAppliedCount,
            int receiptsFailedCount)
        {
            StepIndex = stepIndex;
            OpportunityKey = opportunityKey ?? string.Empty;
            ReserveAttempted = reserveAttempted;
            ReserveSucceeded = reserveSucceeded;
            ReserveRejectionCode = reserveRejectionCode ?? string.Empty;
            ReceiptsAppliedCount = receiptsAppliedCount;
            ReceiptsFailedCount = receiptsFailedCount;
        }
    }

    public sealed class DirectorReplayReport
    {
        public string ProfileId { get; }
        public string RuleDigest { get; }
        public IReadOnlyList<DirectorDecisionPlan> Plans { get; }
        public IReadOnlyList<DirectorReplayStepOutcome> StepOutcomes { get; }
        public DirectorState FinalState { get; }

        public DirectorReplayReport(
            string profileId,
            string ruleDigest,
            IReadOnlyList<DirectorDecisionPlan> plans,
            DirectorState finalState)
            : this(profileId, ruleDigest, plans, finalState, Array.Empty<DirectorReplayStepOutcome>())
        {
        }

        public DirectorReplayReport(
            string profileId,
            string ruleDigest,
            IReadOnlyList<DirectorDecisionPlan> plans,
            DirectorState finalState,
            IReadOnlyList<DirectorReplayStepOutcome> stepOutcomes)
        {
            ProfileId = profileId ?? string.Empty;
            RuleDigest = ruleDigest ?? string.Empty;
            Plans = plans ?? Array.Empty<DirectorDecisionPlan>();
            StepOutcomes = stepOutcomes ?? Array.Empty<DirectorReplayStepOutcome>();
            FinalState = finalState;
        }
    }

    public sealed class DirectorReplayComparison
    {
        public int TotalSteps { get; }
        public int DivergedCount { get; }
        public DirectorReplayDifference FirstDifference { get; }
        public IReadOnlyList<DirectorReplayDifference> AllDifferences { get; }

        public DirectorReplayComparison(
            int totalSteps,
            IReadOnlyList<DirectorReplayDifference> allDifferences)
        {
            TotalSteps = totalSteps;
            AllDifferences = allDifferences ?? Array.Empty<DirectorReplayDifference>();
            DivergedCount = AllDifferences.Count;
            FirstDifference = AllDifferences.Count > 0 ? AllDifferences[0] : null;
        }
    }

    public interface IDirectorProposer
    {
        string ProposerId { get; }

        void CollectProposals(
            DirectorRunSnapshot snapshot,
            DirectorOpportunity opportunity,
            DirectorStateReadOnlyView state,
            DirectorProfile profile,
            IList<DirectorProposal> output);
    }
}
