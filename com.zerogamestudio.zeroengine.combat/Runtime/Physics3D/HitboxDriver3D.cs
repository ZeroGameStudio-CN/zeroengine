using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Physics3D
{
    /// <summary>
    /// 3D pooled-buffer hitbox driver executing Unity Physics NonAlloc overlap queries (Box, Sphere, Capsule)
    /// on top of <see cref="HitboxActivationState"/>. Uses zero-allocation query loops and auto-grows buffers up to
    /// <see cref="MaxBufferCapacity"/> on saturation so dense scenes do not silently truncate hits.
    /// </summary>
    public class HitboxDriver3D : MonoBehaviour
    {
        [SerializeField] private LayerMask targetLayers = ~0;
        [SerializeField] private QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Collide;
        private const int DefaultCapacity = 32;
        private const int DefaultLimit = 512;
        [SerializeField, Min(1)] private int bufferCapacity = DefaultCapacity;
        [SerializeField, Min(1)] private int maxBufferCapacity = DefaultLimit;

        private readonly List<Collider[]> bufferPool = new(2);
        private HitboxActivationState activationState;
        private int queryDepth;

        public HitboxActivationState State => activationState ??= new HitboxActivationState();
        public LayerMask TargetLayers { get => targetLayers; set => targetLayers = value; }
        public int InitialBufferCapacity { get => bufferCapacity; set => bufferCapacity = Math.Max(1, value); }
        public int MaxBufferCapacity { get => maxBufferCapacity; set => maxBufferCapacity = Math.Max(1, value); }
        public bool LastQueryTruncated { get; private set; }

        public void BindState(HitboxActivationState externalState)
        {
            activationState = externalState ?? throw new ArgumentNullException(nameof(externalState));
        }

        public int QueryBox(Vector3 worldCenter, Vector3 halfExtents, Quaternion orientation, Action<Collider> onCandidate) =>
            Query(HitboxShapeKind.Box, worldCenter, halfExtents, 0f, orientation, onCandidate);

        public int QuerySphere(Vector3 worldCenter, float radius, Action<Collider> onCandidate) =>
            Query(HitboxShapeKind.SphereOrCircle, worldCenter, default, radius, default, onCandidate);

        public int QueryCapsule(Vector3 point0, Vector3 point1, float radius, Action<Collider> onCandidate) =>
            Query(HitboxShapeKind.Capsule, point0, point1, radius, default, onCandidate);

        private int Query(HitboxShapeKind shape, Vector3 center, Vector3 extentsOrEnd, float radius,
            Quaternion orientation, Action<Collider> onCandidate)
        {
            var state = State;
            bool empty = shape == HitboxShapeKind.Box
                ? extentsOrEnd.x <= 0f || extentsOrEnd.y <= 0f || extentsOrEnd.z <= 0f
                : radius <= 0f;
            if (!state.IsEffectivelyActive || empty)
            {
                LastQueryTruncated = false;
                return 0;
            }

            int expectedVersion = state.WindowVersion;
            int hardCap = maxBufferCapacity > 0 ? maxBufferCapacity : DefaultLimit;
            int depth = queryDepth;
            var buffer = EnsureBufferAtDepth(depth, hardCap);
            queryDepth++;
            int count = 0;
            bool truncated = false;
            try
            {
                while (true)
                {
                    count = shape switch
                    {
                        HitboxShapeKind.Box => Physics.OverlapBoxNonAlloc(center, extentsOrEnd, buffer, orientation, targetLayers, triggerInteraction),
                        HitboxShapeKind.Capsule => Physics.OverlapCapsuleNonAlloc(center, extentsOrEnd, radius, buffer, targetLayers, triggerInteraction),
                        _ => Physics.OverlapSphereNonAlloc(center, radius, buffer, targetLayers, triggerInteraction)
                    };
                    if (count < buffer.Length || buffer.Length >= hardCap) break;
                    buffer = bufferPool[depth] = new Collider[Math.Min(hardCap, buffer.Length * 2)];
                }

                LastQueryTruncated = truncated = count >= buffer.Length;
                DispatchCandidates(buffer, count, state, expectedVersion, onCandidate);
                return count;
            }
            finally
            {
                // A callback can start another query or throw. Restore the outer query's result.
                LastQueryTruncated = truncated;
                Array.Clear(buffer, 0, Math.Min(count, buffer.Length));
                queryDepth--;
            }
        }

        public AttackAnticipationVolume BuildBoxAnticipation(
            Vector3 worldCenter,
            Vector3 fullSize,
            Quaternion rotation,
            float windupSeconds,
            Vector3 travel = default,
            float travelSeconds = 0f) => new()
        {
            SpaceMode = CombatSpaceMode.Spatial3D,
            Shape = HitboxShapeKind.Box,
            Center = worldCenter.ToSpatialCombatVector3(),
            Size = fullSize.ToSpatialCombatVector3(),
            Travel = travel.ToSpatialCombatVector3(),
            Rotation = rotation.ToSpatialCombatQuaternion(),
            WindupSeconds = windupSeconds,
            TravelSeconds = travelSeconds
        };

        private Collider[] EnsureBufferAtDepth(int depth, int hardCap)
        {
            int initial = Math.Min(hardCap, bufferCapacity > 0 ? bufferCapacity : DefaultCapacity);
            if (depth == bufferPool.Count) bufferPool.Add(new Collider[initial]);
            int length = bufferPool[depth].Length;
            if (length < initial || length > hardCap)
                bufferPool[depth] = new Collider[length > hardCap ? hardCap : initial];
            return bufferPool[depth];
        }

        private void DispatchCandidates(
            Collider[] buf,
            int count,
            HitboxActivationState state,
            int expectedVersion,
            Action<Collider> onCandidate)
        {
            if (onCandidate == null) return;
            int limit = Math.Min(count, buf.Length);
            for (int i = 0; i < limit; i++)
            {
                if (!ReferenceEquals(activationState, state) ||
                    state.WindowVersion != expectedVersion ||
                    !state.IsEffectivelyActive)
                {
                    break;
                }
                var col = buf[i];
                if (col) onCandidate(col);
            }
        }
    }
}
