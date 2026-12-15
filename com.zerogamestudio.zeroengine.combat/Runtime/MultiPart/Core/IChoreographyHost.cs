using System.Collections.Generic;

namespace ZeroEngine.Combat.MultiPart
{
    public readonly struct BeamFireRequest
    {
        public long InstanceId { get; }
        public int Generation { get; }
        public string PartSlotId { get; }
        public string BeamProfileKey { get; }
        public float AnticipationDuration { get; }
        public float TotalDuration { get; }
        public bool FollowPartRotation { get; }
        public string AttackGroupTag { get; }
        public bool PlayAnticipationAudio { get; }

        public BeamFireRequest(
            long instanceId,
            int generation,
            string partSlotId,
            string beamProfileKey,
            float anticipationDuration,
            float totalDuration,
            bool followPartRotation,
            string attackGroupTag,
            bool playAnticipationAudio)
        {
            InstanceId = instanceId;
            Generation = generation;
            PartSlotId = partSlotId ?? string.Empty;
            BeamProfileKey = beamProfileKey ?? string.Empty;
            AnticipationDuration = anticipationDuration < 0f ? 0f : anticipationDuration;
            TotalDuration = totalDuration < 0f ? 0f : totalDuration;
            FollowPartRotation = followPartRotation;
            AttackGroupTag = attackGroupTag ?? string.Empty;
            PlayAnticipationAudio = playAnticipationAudio;
        }
    }

    public readonly struct ChoreographyActionRequest
    {
        public string ActionKey { get; }
        public string StringParam { get; }
        public IReadOnlyList<string> StringList { get; }
        public float FloatParam { get; }
        public bool BoolParam { get; }
        public IReadOnlyList<string> TargetPartSlots { get; }
        public IReadOnlyList<string> ResolvedAnchorIds { get; }

        public ChoreographyActionRequest(
            string actionKey,
            string stringParam,
            IReadOnlyList<string> stringList,
            float floatParam,
            bool boolParam,
            IReadOnlyList<string> targetPartSlots,
            IReadOnlyList<string> resolvedAnchorIds)
        {
            ActionKey = actionKey ?? string.Empty;
            StringParam = stringParam ?? string.Empty;
            StringList = stringList;
            FloatParam = floatParam;
            BoolParam = boolParam;
            TargetPartSlots = targetPartSlots;
            ResolvedAnchorIds = resolvedAnchorIds;
        }
    }

    public interface IChoreographyHost
    {
        float OwnerHealth { get; }
        float OwnerMaxHealth { get; }
        float DefaultMoveDuration { get; }
        float DefaultThrustDuration { get; }

        void ResetEncounter(bool resetPhaseToZero);
        void ResetPartToAnchor(string partSlotId, string anchorId);
        float StartMovePart(string partSlotId, string anchorId, float duration, bool resetRotation);
        void StartRotatePart(string partSlotId, float angleDegrees, float duration);
        void UpdatePartAim(string partSlotId, float angleOffsetDegrees);
        int StartThrustPart(string partSlotId, string anchorIdOrEmptyForTarget, float duration);
        bool IsThrustCompleted(int thrustHandle);
        void FinishThrust(int thrustHandle);
        int StartBeam(in BeamFireRequest request);
        void StopBeam(int beamHandle);
        void ExecuteAction(in ChoreographyActionRequest request);
        void EmitCue(in CombatCue cue);
        void StopAllActivePresentation();
    }
}
