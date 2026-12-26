using System;

namespace ZeroEngine.Rooms
{
    public sealed class RunGenerationIdentity : IEquatable<RunGenerationIdentity>
    {
        public const string CurrentAlgorithm = "pob.room-plan";
        public const int CurrentAlgorithmVersion = 1;
        public const int CurrentPlanSchema = 1;
        public const int CurrentStateSchema = 2;

        public string Algorithm { get; }
        public int AlgorithmVersion { get; }
        public int PlanSchema { get; }
        public int StateSchema { get; }
        public GameModeId ModeId { get; }
        public GenerationProfileId ProfileId { get; }
        public string ModePolicyRevision { get; }
        public string GameplayContentHash { get; }
        public string GenerationRulesHash { get; }
        public string ResourceBindingHash { get; }
        public string RulesetIdentity { get; }

        public RunGenerationIdentity(GameModeId modeId, GenerationProfileId profileId,
            string modePolicyRevision, string gameplayContentHash, string generationRulesHash,
            string resourceBindingHash, string rulesetIdentity = "",
            string algorithm = CurrentAlgorithm, int algorithmVersion = CurrentAlgorithmVersion,
            int planSchema = CurrentPlanSchema, int stateSchema = CurrentStateSchema)
        {
            if (!modeId.IsValid || !profileId.IsValid) throw new ArgumentException("Mode and profile identities are required.");
            if (algorithmVersion <= 0 || planSchema <= 0 || stateSchema <= 0)
                throw new ArgumentOutOfRangeException(nameof(algorithmVersion), "Schema versions must be positive.");
            ModeId = modeId;
            ProfileId = profileId;
            Algorithm = Required(algorithm, nameof(algorithm));
            AlgorithmVersion = algorithmVersion;
            PlanSchema = planSchema;
            StateSchema = stateSchema;
            ModePolicyRevision = Required(modePolicyRevision, nameof(modePolicyRevision));
            GameplayContentHash = Required(gameplayContentHash, nameof(gameplayContentHash));
            GenerationRulesHash = Required(generationRulesHash, nameof(generationRulesHash));
            ResourceBindingHash = Required(resourceBindingHash, nameof(resourceBindingHash));
            RulesetIdentity = rulesetIdentity ?? throw new ArgumentNullException(nameof(rulesetIdentity));
        }

        public bool HasCurrentFormat => Algorithm == CurrentAlgorithm &&
            AlgorithmVersion == CurrentAlgorithmVersion && PlanSchema == CurrentPlanSchema && StateSchema == CurrentStateSchema;

        public bool Equals(RunGenerationIdentity other) => other != null &&
            StringComparer.Ordinal.Equals(Algorithm, other.Algorithm) && AlgorithmVersion == other.AlgorithmVersion &&
            PlanSchema == other.PlanSchema && StateSchema == other.StateSchema && ModeId == other.ModeId &&
            ProfileId == other.ProfileId && StringComparer.Ordinal.Equals(ModePolicyRevision, other.ModePolicyRevision) &&
            StringComparer.Ordinal.Equals(GameplayContentHash, other.GameplayContentHash) &&
            StringComparer.Ordinal.Equals(GenerationRulesHash, other.GenerationRulesHash) &&
            StringComparer.Ordinal.Equals(ResourceBindingHash, other.ResourceBindingHash) &&
            StringComparer.Ordinal.Equals(RulesetIdentity, other.RulesetIdentity);

        public override bool Equals(object other) => other is RunGenerationIdentity identity && Equals(identity);
        // Hash codes are for in-process lookup only, never seeds or persisted fingerprints.
        public override int GetHashCode() => ModeId.GetHashCode() ^ ProfileId.GetHashCode() ^
            StringComparer.Ordinal.GetHashCode(GameplayContentHash) ^ StringComparer.Ordinal.GetHashCode(GenerationRulesHash);

        private static string Required(string value, string name) => !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException("An identity field cannot be empty.", name);
    }

    // The storage adapter classifies raw input before any old gameplay object is restored.
    public enum SavedRunFormat
    {
        NoActiveRun = 0,
        RecognizedRetiredFormat = 1,
        Current = 2,
        UnknownOrFuture = 3,
        Corrupt = 4
    }

    public enum RunResumeAction
    {
        NoActiveRun = 0,
        ContinueCommittedPlan = 1,
        PrepareReturnToHub = 2,
        PreserveAndReturnToMenu = 3
    }

    public enum RunResumeReason
    {
        None = 0,
        RetiredFormat = 1,
        ContentMismatch = 2,
        InvalidRunState = 3,
        UnknownOrFutureFormat = 4,
        PermanentProgressUnverified = 5
    }

    public readonly struct RunResumeDecision
    {
        public RunResumeAction Action { get; }
        public RunResumeReason Reason { get; }
        public RunResumeDecision(RunResumeAction action, RunResumeReason reason)
        {
            Action = action;
            Reason = reason;
        }
    }

    public static class RunResumePolicy
    {
        public static RunResumeDecision Evaluate(SavedRunFormat format, RunGenerationIdentity saved,
            RunGenerationIdentity available, bool committedStateValid, bool permanentProgressValid)
        {
            if (!Enum.IsDefined(typeof(SavedRunFormat), format)) throw new ArgumentOutOfRangeException(nameof(format));
            if (format == SavedRunFormat.NoActiveRun)
                return new RunResumeDecision(RunResumeAction.NoActiveRun, RunResumeReason.None);
            if (format == SavedRunFormat.Corrupt || format == SavedRunFormat.Current &&
                (!committedStateValid || saved == null || available == null))
                return Reject(RunResumeReason.InvalidRunState);
            if (format == SavedRunFormat.UnknownOrFuture || format == SavedRunFormat.Current &&
                (!saved.HasCurrentFormat || !available.HasCurrentFormat))
                return Reject(RunResumeReason.UnknownOrFutureFormat);
            if (!permanentProgressValid) return Reject(RunResumeReason.PermanentProgressUnverified);
            if (format == SavedRunFormat.RecognizedRetiredFormat)
                return new RunResumeDecision(RunResumeAction.PrepareReturnToHub, RunResumeReason.RetiredFormat);
            if (!saved.Equals(available))
                return new RunResumeDecision(RunResumeAction.PrepareReturnToHub, RunResumeReason.ContentMismatch);
            return new RunResumeDecision(RunResumeAction.ContinueCommittedPlan, RunResumeReason.None);
        }

        private static RunResumeDecision Reject(RunResumeReason reason) =>
            new RunResumeDecision(RunResumeAction.PreserveAndReturnToMenu, reason);
    }
}
