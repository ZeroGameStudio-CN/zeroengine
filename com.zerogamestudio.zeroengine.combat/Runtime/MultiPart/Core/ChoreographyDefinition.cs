using System;
using System.Collections.Generic;

namespace ZeroEngine.Combat.MultiPart
{
    public enum PartTargetMode
    {
        ExplicitSlots = 0,
        Group = 1,
        SelectedPart = 2,
        AllParts = 3
    }

    public enum PartAnchorMode
    {
        ExplicitAnchor = 0,
        PartRoleAnchor = 1,
        SelectedPartRoleAnchor = 2,
        RandomFromAnchors = 3,
        ShuffleAcrossAnchors = 4,
        PerPartHome = 5,
        PerPartInitial = 6,
        CombatTarget = 7
    }

    public enum PartRotateDirectionMode
    {
        ExplicitSign = 0,
        RandomSignAndScale = 1,
        UseLastRotationDir = 2,
        MultiplyBySelectedPartSign = 3
    }

    public enum ChoreographyStepKind
    {
        Wait = 0,
        ResetEncounter = 1,
        SelectPart = 2,
        MoveParts = 3,
        RotateParts = 4,
        SetAimTracking = 5,
        ThrustParts = 6,
        FireBeams = 7,
        StopBeams = 8,
        StaggeredBeamBarrage = 9,
        EmitAction = 10,
        EmitCue = 11,
        BranchCompleteIf = 12
    }

    public sealed class ChoreographyStepSpec
    {
        public ChoreographyStepKind StepKind { get; set; }
        public bool ParallelWithPrevious { get; set; }
        public bool WaitForCompletion { get; set; } = true;

        // Target selection
        public PartTargetMode TargetMode { get; set; } = PartTargetMode.ExplicitSlots;
        public IReadOnlyList<string> TargetSlots { get; set; } = Array.Empty<string>();
        public string TargetGroupId { get; set; } = string.Empty;
        public PartSelectionMode SelectionMode { get; set; } = PartSelectionMode.AliveRandom;
        public bool OnlyIfPartAlive { get; set; }
        public float MinPartHealthExclusive { get; set; }

        // Anchor resolution
        public PartAnchorMode AnchorMode { get; set; } = PartAnchorMode.ExplicitAnchor;
        public string AnchorId { get; set; } = string.Empty;
        public IReadOnlyList<string> AnchorIds { get; set; } = Array.Empty<string>();
        public string AnchorRoleKey { get; set; } = string.Empty;

        // Timing
        public float Duration { get; set; }
        public float DurationMax { get; set; }
        public bool UseDefaultMoveDuration { get; set; }
        public bool UseDefaultThrustDuration { get; set; }
        public bool RandomizeDurationHalfToOneAndHalf { get; set; }

        // Motion / Aim
        public bool ResetRotation { get; set; }
        public float AngleDegrees { get; set; }
        public PartRotateDirectionMode RotateDirectionMode { get; set; } = PartRotateDirectionMode.ExplicitSign;
        public int ExplicitDirectionSign { get; set; } = 1;
        public float AimAngleOffsetDegrees { get; set; } = -90f;
        public bool EnableFlag { get; set; } = true;

        // Beam / Barrage
        public string BeamProfileKey { get; set; } = string.Empty;
        public float AnticipationDuration { get; set; }
        public float BeamDuration { get; set; }
        public bool FollowPartRotation { get; set; } = true;
        public string BeamAttackGroupTag { get; set; } = string.Empty;
        public bool PlayAnticipationAudio { get; set; } = true;
        public int BarrageShotCount { get; set; } = 1;
        public float BarrageShotInterval { get; set; } = 0.5f;
        public float BarrageTotalDuration { get; set; } = 1f;
        public bool BarrageAimUpcoming { get; set; }

        // Action / Cue / Branch
        public string ActionKey { get; set; } = string.Empty;
        public string ActionStringParam { get; set; } = string.Empty;
        public IReadOnlyList<string> ActionStringList { get; set; } = Array.Empty<string>();
        public float ActionFloatParam { get; set; }
        public bool ActionBoolParam { get; set; }
        public string CueId { get; set; } = string.Empty;
        public CombatCuePhase CuePhase { get; set; } = CombatCuePhase.Pulse;
        public string PresentationKey { get; set; } = string.Empty;
        public PartConditionSpec GuardCondition { get; set; }
        public bool CompleteIfSelectionFails { get; set; }
        public float FallbackWaitDuration { get; set; }
    }

    public sealed class ChoreographyVariantSpec
    {
        public string VariantId { get; }
        public float Weight { get; }
        public IReadOnlyList<ChoreographyStepSpec> Steps { get; }

        public ChoreographyVariantSpec(string variantId, float weight, IReadOnlyList<ChoreographyStepSpec> steps)
        {
            VariantId = variantId ?? string.Empty;
            Weight = weight > 0f ? weight : 1f;
            Steps = steps ?? Array.Empty<ChoreographyStepSpec>();
        }
    }

    public sealed class ChoreographyDefinition
    {
        public string DefinitionId { get; }
        public bool InterruptibleByPhase { get; }
        public bool InterruptibleByDeath { get; }
        public bool CompleteWhenFinished { get; }
        public IReadOnlyList<string> PreloadWaveKeys { get; }
        public IReadOnlyList<ChoreographyVariantSpec> Variants { get; }

        public ChoreographyDefinition(
            string definitionId,
            IReadOnlyList<ChoreographyVariantSpec> variants,
            bool interruptibleByPhase = true,
            bool interruptibleByDeath = true,
            bool completeWhenFinished = true,
            IReadOnlyList<string> preloadWaveKeys = null)
        {
            DefinitionId = definitionId ?? string.Empty;
            Variants = variants ?? Array.Empty<ChoreographyVariantSpec>();
            InterruptibleByPhase = interruptibleByPhase;
            InterruptibleByDeath = interruptibleByDeath;
            CompleteWhenFinished = completeWhenFinished;
            PreloadWaveKeys = preloadWaveKeys ?? Array.Empty<string>();
        }
    }
}
