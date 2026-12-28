using System;
using System.Collections.Generic;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.MultiPart
{
    public enum PartMotionEasing : byte
    {
        Linear = 0,
        InSine = 1,
        OutSine = 2,
        InOutSine = 3,
        InQuad = 4,
        OutQuad = 5,
        InOutQuad = 6,
        InCubic = 7,
        OutCubic = 8,
        InOutCubic = 9
    }

    public enum PartCoordinateSpace : byte
    {
        World = 0,
        Local = 1
    }

    public enum PartPositionMode : byte
    {
        Hold = 0,
        MoveToPose = 1,
        FollowAnchor = 2
    }

    public enum PartRotationMode : byte
    {
        Hold = 0,
        ShortestAngle = 1,
        AdditiveDelta = 2,
        FollowAnchor = 3
    }

    /// <summary>
    /// 2D/3D-neutral part pose supporting planar Z rotation (2D) or full quaternion rotation (3D).
    /// </summary>
    [Serializable]
    public struct PartPose : IEquatable<PartPose>
    {
        public CombatVector3 Position;
        public float RotationZ;
        public CombatQuaternion Rotation3D;
        public bool Use3DRotation;

        public static PartPose Create2D(CombatVector3 position, float rotationZDegrees) => new()
        {
            Position = position,
            RotationZ = CombatVector3.IsFiniteScalar(rotationZDegrees) ? rotationZDegrees : 0f,
            Rotation3D = CombatQuaternion.FromEulerZ(rotationZDegrees),
            Use3DRotation = false
        };

        public static PartPose Create3D(CombatVector3 position, CombatQuaternion rotation) => new()
        {
            Position = position,
            RotationZ = 0f,
            Rotation3D = rotation.IsFinite ? rotation.Normalized : CombatQuaternion.Identity,
            Use3DRotation = true
        };

        public CombatQuaternion EffectiveRotation =>
            Use3DRotation ? Rotation3D.Normalized : CombatQuaternion.FromEulerZ(RotationZ);

        public bool Equals(PartPose other) =>
            Position == other.Position &&
            RotationZ.Equals(other.RotationZ) &&
            Rotation3D == other.Rotation3D &&
            Use3DRotation == other.Use3DRotation;

        public override bool Equals(object obj) => obj is PartPose other && Equals(other);

        public override int GetHashCode() => unchecked(
            (Position.GetHashCode() * 397) ^
            (RotationZ.GetHashCode() * 31) ^
            Rotation3D.GetHashCode() ^
            (Use3DRotation ? 1 : 0));
    }

    /// <summary>
    /// Deterministic, serializable description of one active position or rotation motion segment.
    /// </summary>
    [Serializable]
    public struct PartMotionSegment
    {
        public uint MotionId;
        public uint StartTick;
        public uint DurationTicks;
        public double StartTimeSeconds;
        public float DurationSeconds;
        public PartMotionEasing Easing;
        public PartPose StartPose;
        public PartPose TargetPose;
        public PartCoordinateSpace CoordinateSpace;
        public PartPositionMode PositionMode;
        public PartRotationMode RotationMode;
        public string AnchorBinding;
        public float AdditiveDeltaDegrees;
        public uint Generation;
        public uint Revision;

        public bool IsValid => MotionId != 0u;
    }

    /// <summary>
    /// Evaluated sample result for one part slot at a given clock time or tick.
    /// </summary>
    public readonly struct PartMotionSampleResult
    {
        public readonly bool HasMoveUpdate;
        public readonly bool MoveCompleted;
        public readonly PartCoordinateSpace MoveSpace;
        public readonly CombatVector3 Position;

        public readonly bool HasRotateUpdate;
        public readonly bool RotateCompleted;
        public readonly PartCoordinateSpace RotateSpace;
        public readonly float RotationZ;
        public readonly CombatQuaternion Rotation3D;
        public readonly bool Use3DRotation;

        public PartMotionSampleResult(
            bool hasMoveUpdate,
            bool moveCompleted,
            PartCoordinateSpace moveSpace,
            CombatVector3 position,
            bool hasRotateUpdate,
            bool rotateCompleted,
            PartCoordinateSpace rotateSpace,
            float rotationZ,
            CombatQuaternion rotation3D,
            bool use3DRotation)
        {
            HasMoveUpdate = hasMoveUpdate;
            MoveCompleted = moveCompleted;
            MoveSpace = moveSpace;
            Position = position;
            HasRotateUpdate = hasRotateUpdate;
            RotateCompleted = rotateCompleted;
            RotateSpace = rotateSpace;
            RotationZ = rotationZ;
            Rotation3D = rotation3D;
            Use3DRotation = use3DRotation;
        }
    }

    /// <summary>
    /// Wire-friendly snapshot of a single multi-part slot's authoritative state and active motion.
    /// </summary>
    [Serializable]
    public struct MultiPartSlotSnapshot
    {
        public string SlotId;
        public uint PartGeneration;
        public bool Active;
        public bool Alive;
        public PartPose WorldPose;
        public PartMotionSegment MoveSegment;
        public PartMotionSegment RotateSegment;
    }

    /// <summary>
    /// Wire-friendly authoritative snapshot of an entire multi-part rig for multiplayer projection and late-join recovery.
    /// </summary>
    [Serializable]
    public struct MultiPartRigSnapshot
    {
        public uint Epoch;
        public uint Revision;
        public CombatActorLifetime OwnerLifetime;
        public uint EncounterGeneration;
        public uint SampleTick;
        public MultiPartSlotSnapshot[] Parts;

        public bool IsValid =>
            Epoch != 0u &&
            OwnerLifetime.IsValid &&
            Parts != null;
    }

    /// <summary>
    /// Pure C# deterministic multi-part motion kernel replacing wall/tween-driven movement in authoritative simulation.
    /// Preserves independent position and rotation channels, local/world coordinate spaces, shortest-angle vs additive
    /// rotation, cancellation/replacement, look-ahead travel sampling, and multiplayer rig snapshot capture.
    /// Zero Unity or DOTween dependencies.
    /// </summary>
    public sealed class PartMotionKernel
    {
        private sealed class SlotTrack
        {
            // Motion IDs never use zero. Keep instantaneous segments until the endpoint
            // is consumed, even though Is*Active already returns false for them.
            public PartMotionSegment Move;
            public PartMotionSegment Rotate;
            public bool HasMove => Move.MotionId != 0;
            public bool HasRotate => Rotate.MotionId != 0;
        }

        private readonly Dictionary<string, SlotTrack> tracks = new(StringComparer.Ordinal);
        private readonly List<string> scratchKeys = new(16);
        private uint nextMotionId = 1u;
        private uint revisionCounter = 1u;

        public uint EncounterGeneration { get; private set; } = 1u;
        public int ActiveTrackCount => tracks.Count;

        public void BeginEncounter(uint generation)
        {
            EncounterGeneration = generation == 0u ? 1u : generation;
            tracks.Clear();
            revisionCounter++;
        }

        public void ResetAll()
        {
            tracks.Clear();
            revisionCounter++;
        }

        private PartMotionSegment CreateSegment(double startTimeSeconds, float durationSeconds,
            PartCoordinateSpace space, PartMotionEasing easing, uint startTick, uint durationTicks,
            string anchorBinding) => new()
        {
            MotionId = AllocateMotionId(),
            StartTick = startTick,
            DurationTicks = durationTicks,
            StartTimeSeconds = CombatVector3.IsFiniteScalar(startTimeSeconds) ? startTimeSeconds : 0d,
            DurationSeconds = CombatVector3.IsFiniteScalar(durationSeconds) && durationSeconds > 0f ? durationSeconds : 0f,
            Easing = easing,
            CoordinateSpace = space,
            AnchorBinding = anchorBinding ?? string.Empty,
            Generation = EncounterGeneration,
            Revision = ++revisionCounter
        };

        public uint StartMove(
            string slotId,
            in CombatVector3 startPosition,
            in CombatVector3 targetPosition,
            double startTimeSeconds,
            float durationSeconds,
            PartCoordinateSpace space,
            PartMotionEasing easing = PartMotionEasing.Linear,
            uint startTick = 0u,
            uint durationTicks = 0u,
            string anchorBinding = "")
        {
            if (string.IsNullOrEmpty(slotId)) return 0u;
            var track = GetOrCreateTrack(slotId);
            ref var segment = ref track.Move;
            segment = CreateSegment(startTimeSeconds, durationSeconds, space, easing, startTick, durationTicks, anchorBinding);
            segment.StartPose = PartPose.Create2D(startPosition.IsFinite ? startPosition : CombatVector3.Zero, 0f);
            segment.TargetPose = PartPose.Create2D(targetPosition.IsFinite ? targetPosition : CombatVector3.Zero, 0f);
            segment.PositionMode = string.IsNullOrEmpty(anchorBinding) ? PartPositionMode.MoveToPose : PartPositionMode.FollowAnchor;
            segment.RotationMode = PartRotationMode.Hold;
            return segment.MotionId;
        }

        public uint StartRotate2D(
            string slotId,
            float startAngleDegrees,
            float targetOrDeltaDegrees,
            double startTimeSeconds,
            float durationSeconds,
            PartCoordinateSpace space,
            bool additive,
            PartMotionEasing easing = PartMotionEasing.Linear,
            uint startTick = 0u,
            uint durationTicks = 0u,
            string anchorBinding = "")
        {
            if (string.IsNullOrEmpty(slotId)) return 0u;
            var track = GetOrCreateTrack(slotId);
            float safeStart = CombatVector3.IsFiniteScalar(startAngleDegrees) ? startAngleDegrees : 0f;
            float safeArg = CombatVector3.IsFiniteScalar(targetOrDeltaDegrees) ? targetOrDeltaDegrees : 0f;
            float resolvedEnd = additive
                ? safeStart + safeArg
                : safeStart + DeltaAngleDegrees(safeStart, safeArg);
            ref var segment = ref track.Rotate;
            segment = CreateSegment(startTimeSeconds, durationSeconds, space, easing, startTick, durationTicks, anchorBinding);
            segment.StartPose = PartPose.Create2D(CombatVector3.Zero, safeStart);
            segment.TargetPose = PartPose.Create2D(CombatVector3.Zero, resolvedEnd);
            segment.PositionMode = PartPositionMode.Hold;
            segment.RotationMode = additive ? PartRotationMode.AdditiveDelta : PartRotationMode.ShortestAngle;
            segment.AdditiveDeltaDegrees = additive ? safeArg : 0f;
            return segment.MotionId;
        }

        public uint StartRotate3D(
            string slotId,
            in CombatQuaternion startRotation,
            in CombatQuaternion targetRotation,
            double startTimeSeconds,
            float durationSeconds,
            PartCoordinateSpace space,
            PartMotionEasing easing = PartMotionEasing.Linear,
            uint startTick = 0u,
            uint durationTicks = 0u,
            string anchorBinding = "")
        {
            if (string.IsNullOrEmpty(slotId)) return 0u;
            var track = GetOrCreateTrack(slotId);
            ref var segment = ref track.Rotate;
            segment = CreateSegment(startTimeSeconds, durationSeconds, space, easing, startTick, durationTicks, anchorBinding);
            segment.StartPose = PartPose.Create3D(CombatVector3.Zero, startRotation);
            segment.TargetPose = PartPose.Create3D(CombatVector3.Zero, targetRotation);
            segment.PositionMode = PartPositionMode.Hold;
            segment.RotationMode = PartRotationMode.ShortestAngle;
            return segment.MotionId;
        }

        public void CancelMove(string slotId, uint onlyIfMotionId = 0u)
        {
            if (string.IsNullOrEmpty(slotId) || !tracks.TryGetValue(slotId, out var track)) return;
            if (onlyIfMotionId != 0u && (!track.HasMove || track.Move.MotionId != onlyIfMotionId)) return;
            track.Move = default;
            PruneTrackIfIdle(slotId, track);
        }

        public void CancelRotate(string slotId, uint onlyIfMotionId = 0u)
        {
            if (string.IsNullOrEmpty(slotId) || !tracks.TryGetValue(slotId, out var track)) return;
            if (onlyIfMotionId != 0u && (!track.HasRotate || track.Rotate.MotionId != onlyIfMotionId)) return;
            track.Rotate = default;
            PruneTrackIfIdle(slotId, track);
        }

        public void CancelSlot(string slotId)
        {
            if (string.IsNullOrEmpty(slotId)) return;
            tracks.Remove(slotId);
        }

        private SlotTrack FindTrack(string slotId) =>
            !string.IsNullOrEmpty(slotId) && tracks.TryGetValue(slotId, out var track) ? track : null;

        private static bool IsActive(in PartMotionSegment segment, uint id) =>
            segment.MotionId != 0 && (id == 0 || segment.MotionId == id) &&
            (segment.DurationTicks > 0 || segment.DurationSeconds > 0f);

        public bool IsMoveActive(string slotId, uint motionId = 0u) =>
            FindTrack(slotId) is SlotTrack track && IsActive(track.Move, motionId);

        public bool IsRotateActive(string slotId, uint motionId = 0u) =>
            FindTrack(slotId) is SlotTrack track && IsActive(track.Rotate, motionId);

        public bool TryGetActiveMove(string slotId, out PartMotionSegment segment)
        {
            var track = FindTrack(slotId);
            segment = track == null ? default : track.Move;
            return segment.MotionId != 0;
        }

        public bool TryGetActiveRotate(string slotId, out PartMotionSegment segment)
        {
            var track = FindTrack(slotId);
            segment = track == null ? default : track.Rotate;
            return segment.MotionId != 0;
        }

        /// <summary>
        /// Evaluates a single slot deterministically at <paramref name="nowSeconds"/> and optionally
        /// removes completed channels once their final endpoint sample has been emitted.
        /// Preview sampling (<paramref name="consumeCompleted"/> = false) never mutates completion state.
        /// </summary>
        public PartMotionSampleResult EvaluateSlotAtTime(string slotId, double nowSeconds, bool consumeCompleted = true)
        {
            if (string.IsNullOrEmpty(slotId) || !tracks.TryGetValue(slotId, out var track))
                return default;

            return EvaluateSlotInternal(slotId, track, useTicks: false, currentTick: 0u, nowSeconds: nowSeconds, consumeCompleted: consumeCompleted);
        }

        /// <summary>
        /// Evaluates a single slot deterministically using exact integer tick arithmetic (zero float rounding drift)
        /// without mutating seconds-based segment descriptions.
        /// </summary>
        public PartMotionSampleResult EvaluateSlotAtTick(string slotId, uint currentTick, float tickDeltaSeconds, bool consumeCompleted = true)
        {
            if (string.IsNullOrEmpty(slotId) || !tracks.TryGetValue(slotId, out var track))
                return default;

            double fallbackNow = currentTick * (double)(tickDeltaSeconds > 0f ? tickDeltaSeconds : 0.02f);
            return EvaluateSlotInternal(slotId, track, useTicks: true, currentTick: currentTick, nowSeconds: fallbackNow, consumeCompleted: consumeCompleted);
        }

        private static float SampleProgress(in PartMotionSegment segment, bool useTicks,
            uint tick, double now, out bool complete)
        {
            // Completion must use the original clock. A rounded float can reach one early.
            float progress;
            if (useTicks && segment.DurationTicks > 0)
            {
                complete = IsTickMotionCompleted(segment.StartTick, segment.DurationTicks, tick);
                progress = complete ? 1f : ComputeNormalizedTickProgress(segment.StartTick, segment.DurationTicks, tick);
            }
            else
            {
                complete = IsTimeMotionCompleted(segment.StartTimeSeconds, segment.DurationSeconds, now);
                progress = complete ? 1f : ComputeNormalizedProgress(segment.StartTimeSeconds, segment.DurationSeconds, now);
            }
            return EvaluateEasing(segment.Easing, progress);
        }

        private PartMotionSampleResult EvaluateSlotInternal(
            string slotId,
            SlotTrack track,
            bool useTicks,
            uint currentTick,
            double nowSeconds,
            bool consumeCompleted)
        {
            bool hasMove = false;
            bool moveCompleted = false;
            PartCoordinateSpace moveSpace = PartCoordinateSpace.World;
            CombatVector3 pos = CombatVector3.Zero;

            if (track.HasMove)
            {
                hasMove = true;
                moveSpace = track.Move.CoordinateSpace;
                float eased = SampleProgress(track.Move, useTicks, currentTick, nowSeconds, out moveCompleted);
                pos = CombatVector3.LerpUnclamped(track.Move.StartPose.Position, track.Move.TargetPose.Position, eased);
                if (consumeCompleted && moveCompleted) track.Move = default;
            }

            bool hasRotate = false;
            bool rotateCompleted = false;
            PartCoordinateSpace rotateSpace = PartCoordinateSpace.World;
            float rotZ = 0f;
            CombatQuaternion rot3D = CombatQuaternion.Identity;
            bool use3D = false;

            if (track.HasRotate)
            {
                hasRotate = true;
                rotateSpace = track.Rotate.CoordinateSpace;
                use3D = track.Rotate.StartPose.Use3DRotation || track.Rotate.TargetPose.Use3DRotation;
                float eased = SampleProgress(track.Rotate, useTicks, currentTick, nowSeconds, out rotateCompleted);
                if (use3D)
                {
                    rot3D = CombatQuaternion.Slerp(track.Rotate.StartPose.EffectiveRotation, track.Rotate.TargetPose.EffectiveRotation, eased);
                }
                else
                {
                    rotZ = track.Rotate.StartPose.RotationZ + (track.Rotate.TargetPose.RotationZ - track.Rotate.StartPose.RotationZ) * eased;
                    rot3D = CombatQuaternion.FromEulerZ(rotZ);
                }
                if (consumeCompleted && rotateCompleted) track.Rotate = default;
            }

            if (consumeCompleted)
                PruneTrackIfIdle(slotId, track);

            return new PartMotionSampleResult(
                hasMove, moveCompleted, moveSpace, pos,
                hasRotate, rotateCompleted, rotateSpace, rotZ, rot3D, use3D);
        }

        public static bool IsTickMotionCompleted(uint startTick, uint durationTicks, uint currentTick)
        {
            if (durationTicks == 0u) return true;
            int elapsed = unchecked((int)(currentTick - startTick));
            return elapsed >= 0 && (uint)elapsed >= durationTicks;
        }

        public static bool IsTimeMotionCompleted(double startTimeSeconds, float durationSeconds, double nowSeconds)
        {
            if (!CombatVector3.IsFiniteScalar(durationSeconds) || durationSeconds <= 0f)
                return true;
            if (!CombatVector3.IsFiniteScalar(nowSeconds) || !CombatVector3.IsFiniteScalar(startTimeSeconds))
                return false;
            return (nowSeconds - startTimeSeconds) >= durationSeconds;
        }

        public static float ComputeNormalizedTickProgress(uint startTick, uint durationTicks, uint currentTick)
        {
            if (durationTicks == 0u) return 1f;
            int elapsed = unchecked((int)(currentTick - startTick));
            if (elapsed <= 0) return 0f;
            if ((uint)elapsed >= durationTicks) return 1f;
            return (float)((double)elapsed / durationTicks);
        }

        /// <summary>
        /// Evaluates all currently active tracks at <paramref name="nowSeconds"/> and invokes <paramref name="applySlot"/>
        /// in deterministic slot-ID order.
        /// </summary>
        public void EvaluateAllAtTime(double nowSeconds, Action<string, PartMotionSampleResult> applySlot, bool consumeCompleted = true)
        {
            if (applySlot == null || tracks.Count == 0) return;
            scratchKeys.Clear();
            foreach (string key in tracks.Keys)
                scratchKeys.Add(key);
            scratchKeys.Sort(StringComparer.Ordinal);

            for (int i = 0; i < scratchKeys.Count; i++)
            {
                string slotId = scratchKeys[i];
                var sample = EvaluateSlotAtTime(slotId, nowSeconds, consumeCompleted);
                if (sample.HasMoveUpdate || sample.HasRotateUpdate)
                    applySlot(slotId, sample);
            }
            scratchKeys.Clear();
        }

        /// <summary>
        /// Computes remaining duration and future displacement along an active move segment (e.g. melee thrust anticipation).
        /// </summary>
        public bool TrySampleMoveLookAhead(
            string slotId,
            uint motionId,
            double nowSeconds,
            float lookAheadSeconds,
            out CombatVector3 positionAtNow,
            out CombatVector3 positionAtLookAhead,
            out float remainingSeconds)
        {
            positionAtNow = CombatVector3.Zero;
            positionAtLookAhead = CombatVector3.Zero;
            remainingSeconds = 0f;

            if (string.IsNullOrEmpty(slotId) || !tracks.TryGetValue(slotId, out var track) || !track.HasMove)
                return false;
            if (motionId != 0u && track.Move.MotionId != motionId)
                return false;
            if (!CombatVector3.IsFiniteScalar(nowSeconds) || !CombatVector3.IsFiniteScalar(lookAheadSeconds))
                return false;

            double start = track.Move.StartTimeSeconds;
            double dur = Math.Max(0d, track.Move.DurationSeconds);
            double end = start + dur;
            if (dur <= 0d || nowSeconds >= end)
                return false;

            remainingSeconds = (float)(end - nowSeconds);
            float rawNow = ComputeNormalizedProgress(start, track.Move.DurationSeconds, nowSeconds);
            float rawFuture = ComputeNormalizedProgress(start, track.Move.DurationSeconds, nowSeconds + Math.Max(0d, lookAheadSeconds));
            float tNow = EvaluateEasing(track.Move.Easing, rawNow);
            float tFuture = EvaluateEasing(track.Move.Easing, rawFuture);

            positionAtNow = CombatVector3.LerpUnclamped(track.Move.StartPose.Position, track.Move.TargetPose.Position, tNow);
            positionAtLookAhead = CombatVector3.LerpUnclamped(track.Move.StartPose.Position, track.Move.TargetPose.Position, tFuture);
            return true;
        }

        /// <summary>
        /// Captures a wire-friendly authoritative rig snapshot from caller-supplied slot states.
        /// </summary>
        public MultiPartRigSnapshot CaptureSnapshot(
            uint epoch,
            in CombatActorLifetime ownerLifetime,
            uint sampleTick,
            IReadOnlyList<PartSlotSpec> slots,
            Func<string, (uint Generation, bool Active, bool Alive, PartPose WorldPose)> sampleSlotState)
        {
            int count = slots?.Count ?? 0;
            var partSnapshots = count > 0 ? new MultiPartSlotSnapshot[count] : Array.Empty<MultiPartSlotSnapshot>();
            for (int i = 0; i < count; i++)
            {
                string slotId = slots[i]?.SlotId ?? string.Empty;
                var state = sampleSlotState != null ? sampleSlotState(slotId) : default;
                var track = FindTrack(slotId);
                partSnapshots[i] = new MultiPartSlotSnapshot
                {
                    SlotId = slotId,
                    PartGeneration = state.Generation,
                    Active = state.Active,
                    Alive = state.Alive,
                    WorldPose = state.WorldPose,
                    MoveSegment = track == null ? default : track.Move,
                    RotateSegment = track == null ? default : track.Rotate
                };
            }

            return new MultiPartRigSnapshot
            {
                Epoch = epoch == 0u ? 1u : epoch,
                Revision = ++revisionCounter,
                OwnerLifetime = ownerLifetime,
                EncounterGeneration = EncounterGeneration,
                SampleTick = sampleTick,
                Parts = partSnapshots
            };
        }

        public static float ComputeNormalizedProgress(double startTimeSeconds, float durationSeconds, double nowSeconds)
        {
            if (!CombatVector3.IsFiniteScalar(durationSeconds) || durationSeconds <= 0f)
                return 1f;
            if (!CombatVector3.IsFiniteScalar(nowSeconds) || !CombatVector3.IsFiniteScalar(startTimeSeconds))
                return 0f;
            double elapsed = nowSeconds - startTimeSeconds;
            if (elapsed <= 0d) return 0f;
            if (elapsed >= durationSeconds) return 1f;
            return (float)(elapsed / durationSeconds);
        }

        public static float DeltaAngleDegrees(float current, float target)
        {
            float delta = (target - current) % 360f;
            if (delta > 180f) delta -= 360f;
            else if (delta < -180f) delta += 360f;
            return delta;
        }

        public static float EvaluateEasing(PartMotionEasing easing, float t)
        {
            if (!CombatVector3.IsFiniteScalar(t) || t <= 0f) return 0f;
            if (t >= 1f) return 1f;

            return easing switch
            {
                PartMotionEasing.InSine => (float)(1d - Math.Cos(t * Math.PI * 0.5d)),
                PartMotionEasing.OutSine => (float)Math.Sin(t * Math.PI * 0.5d),
                PartMotionEasing.InOutSine => (float)(-(Math.Cos(Math.PI * t) - 1d) * 0.5d),
                PartMotionEasing.InQuad => t * t,
                PartMotionEasing.OutQuad => 1f - (1f - t) * (1f - t),
                PartMotionEasing.InOutQuad => t < 0.5f ? 2f * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 2d) * 0.5f,
                PartMotionEasing.InCubic => t * t * t,
                PartMotionEasing.OutCubic => 1f - (float)Math.Pow(1f - t, 3d),
                PartMotionEasing.InOutCubic => t < 0.5f ? 4f * t * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 3d) * 0.5f,
                _ => t
            };
        }

        private SlotTrack GetOrCreateTrack(string slotId)
        {
            if (!tracks.TryGetValue(slotId, out var track))
            {
                track = new SlotTrack();
                tracks[slotId] = track;
            }
            return track;
        }

        private void PruneTrackIfIdle(string slotId, SlotTrack track)
        {
            if (!track.HasMove && !track.HasRotate)
                tracks.Remove(slotId);
        }

        private uint AllocateMotionId()
        {
            uint id = unchecked(nextMotionId++);
            if (id == 0u) id = nextMotionId++;
            return id;
        }
    }
}
