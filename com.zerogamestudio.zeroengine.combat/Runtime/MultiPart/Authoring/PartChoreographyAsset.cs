using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat
{
    [Serializable]
    public sealed class ChoreographyStepConfig
    {
        public ChoreographyStepKind StepKind = ChoreographyStepKind.Wait;
        public bool ParallelWithPrevious;
        public bool WaitForCompletion = true;

        [Header("Part Selection")]
        public PartTargetMode TargetMode = PartTargetMode.ExplicitSlots;
        public List<string> TargetSlots = new();
        public string TargetGroupId;
        public PartSelectionMode SelectionMode = PartSelectionMode.AliveRandom;
        public bool OnlyIfPartAlive;
        public float MinPartHealthExclusive;

        [Header("Anchor Resolution")]
        public PartAnchorMode AnchorMode = PartAnchorMode.ExplicitAnchor;
        public string AnchorId;
        public List<string> AnchorIds = new();
        public string AnchorRoleKey;

        [Header("Timing")]
        public float Duration;
        public float DurationMax;
        public bool UseDefaultMoveDuration;
        public bool UseDefaultThrustDuration;
        public bool RandomizeDurationHalfToOneAndHalf;

        [Header("Motion / Aim")]
        public bool ResetRotation;
        public float AngleDegrees;
        public PartRotateDirectionMode RotateDirectionMode = PartRotateDirectionMode.ExplicitSign;
        public int ExplicitDirectionSign = 1;
        public float AimAngleOffsetDegrees = -90f;
        public bool EnableFlag = true;

        [Header("Beam / Barrage")]
        public string BeamProfileKey;
        public float AnticipationDuration;
        public float BeamDuration;
        public bool FollowPartRotation = true;
        public string BeamAttackGroupTag;
        public bool PlayAnticipationAudio = true;
        public int BarrageShotCount = 1;
        public float BarrageShotInterval = 0.5f;
        public float BarrageTotalDuration = 1f;
        public bool BarrageAimUpcoming;

        [Header("Action / Cue / Branch")]
        public string ActionKey;
        public string ActionStringParam;
        public List<string> ActionStringList = new();
        public float ActionFloatParam;
        public bool ActionBoolParam;
        public string CueId;
        public CombatCuePhase CuePhase = CombatCuePhase.Pulse;
        public string PresentationKey;
        public PartConditionConfig GuardCondition = new();
        public bool CompleteIfSelectionFails;
        public float FallbackWaitDuration;

        public ChoreographyStepSpec ToSpec()
        {
            return new ChoreographyStepSpec
            {
                StepKind = StepKind,
                ParallelWithPrevious = ParallelWithPrevious,
                WaitForCompletion = WaitForCompletion,
                TargetMode = TargetMode,
                TargetSlots = TargetSlots != null && TargetSlots.Count > 0 ? TargetSlots.ToArray() : Array.Empty<string>(),
                TargetGroupId = TargetGroupId ?? string.Empty,
                SelectionMode = SelectionMode,
                OnlyIfPartAlive = OnlyIfPartAlive,
                MinPartHealthExclusive = MinPartHealthExclusive,
                AnchorMode = AnchorMode,
                AnchorId = AnchorId ?? string.Empty,
                AnchorIds = AnchorIds != null && AnchorIds.Count > 0 ? AnchorIds.ToArray() : Array.Empty<string>(),
                AnchorRoleKey = AnchorRoleKey ?? string.Empty,
                Duration = Duration,
                DurationMax = DurationMax,
                UseDefaultMoveDuration = UseDefaultMoveDuration,
                UseDefaultThrustDuration = UseDefaultThrustDuration,
                RandomizeDurationHalfToOneAndHalf = RandomizeDurationHalfToOneAndHalf,
                ResetRotation = ResetRotation,
                AngleDegrees = AngleDegrees,
                RotateDirectionMode = RotateDirectionMode,
                ExplicitDirectionSign = ExplicitDirectionSign,
                AimAngleOffsetDegrees = AimAngleOffsetDegrees,
                EnableFlag = EnableFlag,
                BeamProfileKey = BeamProfileKey ?? string.Empty,
                AnticipationDuration = AnticipationDuration,
                BeamDuration = BeamDuration,
                FollowPartRotation = FollowPartRotation,
                BeamAttackGroupTag = BeamAttackGroupTag ?? string.Empty,
                PlayAnticipationAudio = PlayAnticipationAudio,
                BarrageShotCount = BarrageShotCount,
                BarrageShotInterval = BarrageShotInterval,
                BarrageTotalDuration = BarrageTotalDuration,
                BarrageAimUpcoming = BarrageAimUpcoming,
                ActionKey = ActionKey ?? string.Empty,
                ActionStringParam = ActionStringParam ?? string.Empty,
                ActionStringList = ActionStringList != null && ActionStringList.Count > 0 ? ActionStringList.ToArray() : Array.Empty<string>(),
                ActionFloatParam = ActionFloatParam,
                ActionBoolParam = ActionBoolParam,
                CueId = CueId ?? string.Empty,
                CuePhase = CuePhase,
                PresentationKey = PresentationKey ?? string.Empty,
                GuardCondition = GuardCondition?.ToSpec() ?? PartConditionSpec.AlwaysFalse,
                CompleteIfSelectionFails = CompleteIfSelectionFails,
                FallbackWaitDuration = FallbackWaitDuration
            };
        }
    }

    [Serializable]
    public sealed class ChoreographyVariantConfig
    {
        public string VariantId = "default";
        public float Weight = 1f;
        public List<ChoreographyStepConfig> Steps = new();

        public ChoreographyVariantSpec ToSpec()
        {
            var specs = new ChoreographyStepSpec[Steps != null ? Steps.Count : 0];
            for (int i = 0; i < specs.Length; i++)
                specs[i] = Steps[i]?.ToSpec() ?? new ChoreographyStepSpec();
            return new ChoreographyVariantSpec(VariantId, Weight, specs);
        }
    }

    /// <summary>
    /// Unity-native ScriptableObject authoring asset defining a multi-part combat choreography
    /// (weighted variants + flat sequential/parallel step tracks). Zero Odin or game-project dependencies.
    /// </summary>
    [CreateAssetMenu(menuName = "ZeroEngine/Combat/MultiPart/Choreography Asset", fileName = "PartChoreographyAsset")]
    public sealed class PartChoreographyAsset : ScriptableObject
    {
        [SerializeField] private string definitionId;
        [SerializeField] private bool interruptibleByPhase = true;
        [SerializeField] private bool interruptibleByDeath = true;
        [SerializeField] private bool completeWhenFinished = true;
        [SerializeField] private List<string> preloadWaveKeys = new();
        [SerializeField] private List<ChoreographyVariantConfig> variants = new();

        public string DefinitionId => string.IsNullOrEmpty(definitionId) ? name : definitionId;
        public bool InterruptibleByPhase => interruptibleByPhase;
        public bool InterruptibleByDeath => interruptibleByDeath;
        public bool CompleteWhenFinished => completeWhenFinished;
        public IReadOnlyList<string> PreloadWaveKeys => preloadWaveKeys;
        public IReadOnlyList<ChoreographyVariantConfig> Variants => variants;

        public ChoreographyDefinition BuildDefinition()
        {
            var variantSpecs = new ChoreographyVariantSpec[variants != null ? variants.Count : 0];
            for (int i = 0; i < variantSpecs.Length; i++)
                variantSpecs[i] = variants[i]?.ToSpec() ?? new ChoreographyVariantSpec("empty", 1f, Array.Empty<ChoreographyStepSpec>());

            string[] preload = preloadWaveKeys != null && preloadWaveKeys.Count > 0
                ? preloadWaveKeys.ToArray()
                : Array.Empty<string>();

            return new ChoreographyDefinition(
                DefinitionId,
                variantSpecs,
                interruptibleByPhase,
                interruptibleByDeath,
                completeWhenFinished,
                preload);
        }

        public void Configure(
            string id,
            bool phaseInterruptible,
            bool deathInterruptible,
            bool completeOnEnd,
            IEnumerable<string> preloadWaves,
            IEnumerable<ChoreographyVariantConfig> variantConfigs)
        {
            definitionId = id ?? string.Empty;
            interruptibleByPhase = phaseInterruptible;
            interruptibleByDeath = deathInterruptible;
            completeWhenFinished = completeOnEnd;
            preloadWaveKeys = preloadWaves != null ? new List<string>(preloadWaves) : new List<string>();
            variants = variantConfigs != null ? new List<ChoreographyVariantConfig>(variantConfigs) : new List<ChoreographyVariantConfig>();
        }
    }
}
