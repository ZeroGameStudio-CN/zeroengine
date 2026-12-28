using System;
using System.Collections.Generic;
using ZeroEngine.Combat.Core;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ZeroEngine.Combat.Physics2D")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ZeroEngine.Combat.Physics3D")]

namespace ZeroEngine.Combat.Projectiles
{
    public enum BeamPhase : byte
    {
        Inactive = 0,
        Telegraph = 1,
        Active = 2,
        Extinguishing = 3,
        Ended = 4
    }

    /// <summary>
    /// First-class parry behavior for continuous beams.
    /// Survive triggers parry receipts and excludes the parrying target without destroying the beam.
    /// </summary>
    public enum BeamParryBehavior : byte
    {
        Destroy = 0,
        Survive = 1,
        Unparryable = 2
    }

    public enum BeamPoseBindingMode : byte
    {
        /// <summary>Pose is captured at cast start and stays fixed in world space even if the anchor moves or rotates.</summary>
        LockedWorld = 0,
        /// <summary>Origin tracks anchor world position (preserving initial rotated offset) while direction stays locked.</summary>
        FollowAnchorPosition = 1,
        /// <summary>Both origin and direction track the live anchor transform using the preserved local rotation plane.</summary>
        FollowAnchorPose = 2
    }

    /// <summary>
    /// Unified pose binding shared by both telegraph and active beam phases so they never diverge.
    /// Preserves custom 3D rotation plane normals and constructs an orthonormal in-plane basis for any plane normal.
    /// </summary>
    [Serializable]
    public struct BeamPoseBinding
    {
        public BeamPoseBindingMode Mode;
        public CombatVector3 LocalOffset;
        public float LocalAxisAngleDegrees;
        public CombatVector3 LocalPlaneNormal;
        public CombatVector3 LockedOffsetFromAnchor;
        public CombatVector3 LockedOrigin;
        public CombatVector3 LockedDirection;
        public CombatVector3 LockedUp;

        public static BeamPoseBinding Create2D(
            BeamPoseBindingMode mode,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot,
            in CombatVector3 localOffset,
            float localAxisAngleDegrees)
        {
            return Create3D(mode, anchorPos, anchorRot, localOffset, localAxisAngleDegrees, CombatVector3.Forward);
        }

        public static BeamPoseBinding Create3D(
            BeamPoseBindingMode mode,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot,
            in CombatVector3 localOffset,
            float localAxisAngleDegrees,
            in CombatVector3 localPlaneNormal)
        {
            var planeNormal = localPlaneNormal.IsFinite && localPlaneNormal.SqrMagnitude > 1e-6f
                ? localPlaneNormal.Normalized
                : CombatVector3.Up;
            CombatQuaternion q = anchorRot.IsFinite ? anchorRot.Normalized : CombatQuaternion.Identity;
            CombatVector3 rotatedOffset = q.Rotate(localOffset);
            ResolveFromAnchor(anchorPos, q, localOffset, localAxisAngleDegrees, planeNormal,
                out var origin, out var dir, out var up);
            return new BeamPoseBinding
            {
                Mode = mode,
                LocalOffset = localOffset,
                LocalAxisAngleDegrees = localAxisAngleDegrees,
                LocalPlaneNormal = planeNormal,
                LockedOffsetFromAnchor = rotatedOffset,
                LockedOrigin = origin,
                LockedDirection = dir,
                LockedUp = up
            };
        }

        /// <summary>
        /// Resolves world origin, unit direction, and plane normal consistently for both telegraph and active beam evaluation.
        /// </summary>
        public void ResolveWorldPose(
            bool hasLiveAnchor,
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot,
            CombatSpaceMode spaceMode,
            out CombatVector3 origin,
            out CombatVector3 direction,
            out CombatVector3 up)
        {
            var fallbackNormal = spaceMode == CombatSpaceMode.Planar2D ? CombatVector3.Forward : CombatVector3.Up;
            var planeNormal = LocalPlaneNormal.IsFinite && LocalPlaneNormal.SqrMagnitude > 1e-6f
                ? LocalPlaneNormal.Normalized
                : fallbackNormal;
            var safeLockedDir = LockedDirection.IsFinite && LockedDirection.SqrMagnitude > 1e-6f
                ? LockedDirection.Normalized
                : BuildInPlaneReference(planeNormal);
            var safeLockedUp = LockedUp.IsFinite && LockedUp.SqrMagnitude > 1e-6f
                ? LockedUp.Normalized
                : planeNormal;

            if (!hasLiveAnchor || Mode == BeamPoseBindingMode.LockedWorld)
            {
                origin = LockedOrigin;
                direction = safeLockedDir;
                up = safeLockedUp;
                return;
            }

            if (Mode == BeamPoseBindingMode.FollowAnchorPosition)
            {
                origin = anchorPos + LockedOffsetFromAnchor;
                direction = safeLockedDir;
                up = safeLockedUp;
                return;
            }

            CombatQuaternion q = anchorRot.IsFinite ? anchorRot.Normalized : CombatQuaternion.Identity;
            ResolveFromAnchor(anchorPos, q, LocalOffset, LocalAxisAngleDegrees, planeNormal,
                out origin, out direction, out up);
        }

        private static void ResolveFromAnchor(
            in CombatVector3 anchorPos,
            in CombatQuaternion anchorRot,
            in CombatVector3 localOffset,
            float localAxisAngleDegrees,
            in CombatVector3 localPlaneNormal,
            out CombatVector3 origin,
            out CombatVector3 direction,
            out CombatVector3 up)
        {
            CombatVector3 localBaseDir = BuildInPlaneReference(localPlaneNormal);
            CombatQuaternion axisRot = CombatQuaternion.FromAngleAxis(localAxisAngleDegrees, localPlaneNormal);
            CombatVector3 localDir = axisRot.Rotate(localBaseDir).Normalized;

            origin = anchorPos + anchorRot.Rotate(localOffset);
            direction = anchorRot.Rotate(localDir).Normalized;
            if (direction.SqrMagnitude <= 1e-6f) direction = localBaseDir;
            up = anchorRot.Rotate(localPlaneNormal).Normalized;
            if (up.SqrMagnitude <= 1e-6f) up = localPlaneNormal;
        }

        /// <summary>
        /// Builds a unit vector strictly orthogonal to <paramref name="planeNormal"/> so cross-beam rotations
        /// around any arbitrary 3D normal (including +X / Right) never degenerate.
        /// </summary>
        private static CombatVector3 BuildInPlaneReference(in CombatVector3 planeNormal)
        {
            // Keep exact 2D compatibility: when planeNormal is +/-Z (Forward), Right is already strictly in-plane.
            float dotRight = Math.Abs(CombatVector3.Dot(CombatVector3.Right, planeNormal));
            if (dotRight < 0.9f)
            {
                // Project Right onto plane orthogonal to planeNormal.
                CombatVector3 projected = (CombatVector3.Right - planeNormal * CombatVector3.Dot(CombatVector3.Right, planeNormal)).Normalized;
                if (projected.SqrMagnitude > 1e-6f) return projected;
            }

            CombatVector3 fallback = Math.Abs(CombatVector3.Dot(CombatVector3.Forward, planeNormal)) < 0.9f
                ? CombatVector3.Forward
                : CombatVector3.Up;
            return CombatVector3.Cross(fallback, planeNormal).Normalized;
        }
    }

    /// <summary>
    /// Configuration-driven rule specifying how entity-attached colliders on matching surface layers
    /// interact with beam surface clipping.
    /// </summary>
    public enum BeamSurfaceClipPolicy : byte
    {
        /// <summary>Only static terrain colliders (not attached to a combat entity/actor) clip the beam.</summary>
        StaticTerrainOnly = 0,
        /// <summary>Static terrain plus entity-attached colliders explicitly marked with <see cref="IBeamSurfaceBlocker"/> clip the beam.</summary>
        StaticAndMarkedBlockers = 1,
        /// <summary>Any matching surface-layer collider (excluding non-solid corpses/filtered targets) clips the beam.</summary>
        AllMatchingSurfaces = 2
    }

    /// <summary>
    /// Marker interface implemented by components/colliders that explicitly opt into blocking continuous beams
    /// under <see cref="BeamSurfaceClipPolicy.StaticAndMarkedBlockers"/>.
    /// </summary>
    public interface IBeamSurfaceBlocker
    {
        bool BlocksBeams { get; }
        bool ApplyToChildren { get; }
    }

    /// <summary>
    /// Engine-neutral classification metadata for a candidate surface collider inspected by
    /// <c>BeamSolver2D</c> / <c>BeamSolver3D</c> when evaluating <see cref="BeamSurfaceClipPolicy"/>.
    /// </summary>
    public struct BeamSurfaceColliderInfo
    {
        /// <summary>True when the collider belongs to a combat entity/actor hierarchy rather than static terrain.</summary>
        public bool IsEntityAttached;
        /// <summary>Logical owner actor lifetime when <see cref="IsEntityAttached"/> is true (used by <c>IgnoreOwnerSurfaces</c>).</summary>
        public CombatActorLifetime OwnerLifetime;
        /// <summary>True when the collider belongs to a non-solid corpse that must never clip beams.</summary>
        public bool IsNonSolidCorpse;
        /// <summary>Optional explicit override; when null, solvers inspect <see cref="IBeamSurfaceBlocker"/> on the collider/parents.</summary>
        public bool? ExplicitBlockerOverride;
    }

    /// <summary>
    /// Engine-neutral decision table for <see cref="BeamSurfaceClipPolicy"/> so 2D/3D solvers and game adapters
    /// share identical, configuration-driven surface clipping semantics without hardcoded entity exceptions.
    /// </summary>
    public static class BeamSurfacePolicyEvaluator
    {
        internal static bool Blocks(in BeamCastRequest request, in BeamSurfaceColliderInfo info, bool? component)
        {
            bool owner = request.OwnerLifetime.IsValid && info.OwnerLifetime.IsValid &&
                         info.OwnerLifetime == request.OwnerLifetime;
            bool? marked = info.ExplicitBlockerOverride ?? component;
            return ShouldBlockSurface(request.SurfaceClipPolicy, request.IgnoreOwnerSurfaces, owner,
                info.IsEntityAttached || owner || marked.HasValue, marked == true, info.IsNonSolidCorpse);
        }

        public static bool ShouldBlockSurface(
            BeamSurfaceClipPolicy policy,
            bool ignoreOwnerSurfaces,
            bool isOwnerHierarchy,
            bool isEntityAttached,
            bool hasExplicitBlocker,
            bool isNonSolidCorpse = false)
        {
            if (isNonSolidCorpse)
                return false;
            if (ignoreOwnerSurfaces && isOwnerHierarchy)
                return false;

            return policy switch
            {
                BeamSurfaceClipPolicy.StaticTerrainOnly => !isEntityAttached,
                BeamSurfaceClipPolicy.StaticAndMarkedBlockers => !isEntityAttached || hasExplicitBlocker,
                BeamSurfaceClipPolicy.AllMatchingSurfaces => true,
                _ => !isEntityAttached
            };
        }
    }

    public struct BeamCastRequest
    {
        public CombatSpaceMode SpaceMode;
        public CombatVector3 Origin;
        public CombatVector3 Direction;
        public CombatVector3 Up;
        public float MaxLength;
        public float Width;
        public bool RadiateFromCenter;
        public bool ClipToSurface;
        public BeamSurfaceClipPolicy SurfaceClipPolicy;
        public bool IgnoreOwnerSurfaces;
        public CombatActorLifetime OwnerLifetime;
    }

    public struct BeamClipResult
    {
        public CombatVector3 SegmentStart;
        public CombatVector3 SegmentEnd;
        public float OriginRatio;
        public float ClippedLength;
        public bool StartHit;
        public CombatVector3 StartHitNormal;
        public bool EndHit;
        public CombatVector3 EndHitNormal;
        public bool WasTruncated;
    }

    /// <summary>
    /// Single authoritative beam geometry produced by the Host solver and shared identically by
    /// anticipation telegraphs, damage/parry hit queries, and network snapshots.
    /// </summary>
    [Serializable]
    public struct BeamGeometry
    {
        public CombatVector3 Origin;
        public CombatVector3 Direction;
        public CombatVector3 Up;
        public CombatVector3 SegmentStart;
        public CombatVector3 SegmentEnd;
        public float MaxLength;
        public float ClippedLength;
        public float Width;
        public float OriginRatio;
        public bool StartHit;
        public bool EndHit;
        public CombatVector3 StartHitNormal;
        public CombatVector3 EndHitNormal;
        public bool WasTruncated;

        public CombatVector3 Center => (SegmentStart + SegmentEnd) * 0.5f;
    }

    public struct BeamTargetCandidate
    {
        public CombatActorLifetime Target;
        public CombatActorLifetime TargetOwner;
        public int TargetTeamId;
        public CombatVector3 HitPoint;
        public CombatVector3 HitNormal;
        public float DistanceAlongBeam;
        public bool IsParryWindow;
        public CombatParryKind DefenderParryKind;
    }

    /// <summary>
    /// Optional status interface implemented by physics query adapters that enforce a hard scratch buffer cap.
    /// When <see cref="LastQueryTruncated"/> is true, kernels conservatively refuse unverified damage hits
    /// that could have missed an intervening terrain surface or defender parry window.
    /// </summary>
    public interface IQueryTruncationStatus
    {
        bool LastQueryTruncated { get; }
    }

    /// <summary>
    /// Physics-engine-neutral query port implemented by <c>BeamSolver2D</c>, <c>BeamSolver3D</c>, or test doubles.
    /// </summary>
    public interface IBeamQuery
    {
        BeamClipResult Clip(in BeamCastRequest request);
        void QueryTargets(in BeamGeometry geometry, CombatSpaceMode spaceMode, List<BeamTargetCandidate> results);
    }

    public readonly struct BeamHitEvent
    {
        public readonly uint CastId;
        public readonly byte AxisId;
        public readonly uint Generation;
        public readonly AttackAttribution Attribution;
        public readonly AttackGeometry Geometry;
        public readonly AttackIdentity Identity;
        public readonly CombatActorLifetime Target;
        public readonly CombatFeedbackId FeedbackId;

        public BeamHitEvent(
            uint castId,
            byte axisId,
            uint generation,
            AttackAttribution attribution,
            AttackGeometry geometry,
            AttackIdentity identity,
            CombatActorLifetime target,
            CombatFeedbackId feedbackId)
        {
            CastId = castId;
            AxisId = axisId;
            Generation = generation;
            Attribution = attribution;
            Geometry = geometry;
            Identity = identity;
            Target = target;
            FeedbackId = feedbackId;
        }
    }

    public readonly struct BeamParryEvent
    {
        public readonly uint CastId;
        public readonly byte AxisId;
        public readonly uint Generation;
        public readonly CombatActorLifetime Defender;
        public readonly CombatActorLifetime Attacker;
        public readonly CombatParryKind DefenderParryKind;
        public readonly CombatVector3 ContactPoint;
        public readonly bool DestroyedBeam;

        public BeamParryEvent(
            uint castId,
            byte axisId,
            uint generation,
            CombatActorLifetime defender,
            CombatActorLifetime attacker,
            CombatParryKind defenderParryKind,
            CombatVector3 contactPoint,
            bool destroyedBeam)
        {
            CastId = castId;
            AxisId = axisId;
            Generation = generation;
            Defender = defender;
            Attacker = attacker;
            DefenderParryKind = defenderParryKind;
            ContactPoint = contactPoint;
            DestroyedBeam = destroyedBeam;
        }
    }

    /// <summary>
    /// Wire-friendly authoritative continuous beam descriptor for multiplayer projection and late-join recovery.
    /// Host <see cref="ClippedLength"/> is final authority; clients may locally predict static terrain contact for smoothing.
    /// </summary>
    [Serializable]
    public struct BeamStateSnapshot
    {
        public uint Epoch;
        public uint Revision;
        /// <summary>
        /// Monotonic authoritative host sampling sequence used by <c>ReplicatedBeamMirror.ApplyBaseline</c>
        /// to distinguish beams created before vs after a baseline capture without relying on per-axis Revision.
        /// </summary>
        public uint AuthoritativeSequence;
        public uint CastId;
        public byte AxisId;
        public uint Generation;
        public CombatActorLifetime OwnerLifetime;
        public string AnchorSlotId;
        public BeamPoseBindingMode BindingMode;
        public CombatVector3 Origin;
        public CombatVector3 Direction;
        public CombatVector3 Up;
        public CombatVector3 SegmentStart;
        public CombatVector3 SegmentEnd;
        public BeamPhase Phase;
        public uint PhaseStartTick;
        public float PhaseDuration;
        public float PhaseElapsed;
        public float ClockRate;
        public float MaxLength;
        public float ClippedLength;
        public float Width;
        public float OriginRatio;
        public bool RadiateFromCenter;
        public bool StartHit;
        public bool EndHit;
        public string VisualRecipe;

        public bool IsValid =>
            Epoch != 0u &&
            CastId != 0u &&
            Generation != 0u &&
            OwnerLifetime.IsValid &&
            Origin.IsFinite &&
            Direction.IsFinite &&
            CombatVector3.IsFiniteScalar(MaxLength) && MaxLength > 0f &&
            CombatVector3.IsFiniteScalar(ClippedLength) && ClippedLength >= 0f &&
            CombatVector3.IsFiniteScalar(Width) && Width > 0f &&
            CombatVector3.IsFiniteScalar(ClockRate) && ClockRate >= 0f;
    }
}
