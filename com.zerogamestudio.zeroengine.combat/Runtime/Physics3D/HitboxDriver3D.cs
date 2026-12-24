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
        [SerializeField, Min(1)] private int bufferCapacity = 32;
        [SerializeField, Min(1)] private int maxBufferCapacity = 512;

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

        public int QueryBox(Vector3 worldCenter, Vector3 halfExtents, Quaternion orientation, Action<Collider> onCandidate)
        {
            var state = State;
            if (!state.IsEffectivelyActive || halfExtents.x <= 0f || halfExtents.y <= 0f || halfExtents.z <= 0f)
            {
                LastQueryTruncated = false;
                return 0;
            }
            int expectedVersion = state.WindowVersion;

            int depth = queryDepth++;
            int hardCap = maxBufferCapacity > 0 ? maxBufferCapacity : 512;
            Collider[] buf = EnsureBufferAtDepth(depth, hardCap);
            int count = 0;
            try
            {
                while (true)
                {
                    count = Physics.OverlapBoxNonAlloc(worldCenter, halfExtents, buf, orientation, targetLayers, triggerInteraction);
                    if (count < buf.Length || buf.Length >= hardCap) break;
                    ClearBuffer(buf, count);
                    buf = GrowBuffer(depth, hardCap);
                }

                bool truncated = count >= buf.Length && buf.Length >= hardCap;
                LastQueryTruncated = truncated;
                try
                {
                    DispatchCandidates(buf, count, state, expectedVersion, onCandidate);
                }
                finally
                {
                    LastQueryTruncated = truncated;
                }
                return count;
            }
            finally
            {
                ClearBuffer(buf, count);
                queryDepth--;
            }
        }

        public int QuerySphere(Vector3 worldCenter, float radius, Action<Collider> onCandidate)
        {
            var state = State;
            if (!state.IsEffectivelyActive || radius <= 0f)
            {
                LastQueryTruncated = false;
                return 0;
            }
            int expectedVersion = state.WindowVersion;

            int depth = queryDepth++;
            int hardCap = maxBufferCapacity > 0 ? maxBufferCapacity : 512;
            Collider[] buf = EnsureBufferAtDepth(depth, hardCap);
            int count = 0;
            try
            {
                while (true)
                {
                    count = Physics.OverlapSphereNonAlloc(worldCenter, radius, buf, targetLayers, triggerInteraction);
                    if (count < buf.Length || buf.Length >= hardCap) break;
                    ClearBuffer(buf, count);
                    buf = GrowBuffer(depth, hardCap);
                }

                bool truncated = count >= buf.Length && buf.Length >= hardCap;
                LastQueryTruncated = truncated;
                try
                {
                    DispatchCandidates(buf, count, state, expectedVersion, onCandidate);
                }
                finally
                {
                    LastQueryTruncated = truncated;
                }
                return count;
            }
            finally
            {
                ClearBuffer(buf, count);
                queryDepth--;
            }
        }

        public int QueryCapsule(Vector3 point0, Vector3 point1, float radius, Action<Collider> onCandidate)
        {
            var state = State;
            if (!state.IsEffectivelyActive || radius <= 0f)
            {
                LastQueryTruncated = false;
                return 0;
            }
            int expectedVersion = state.WindowVersion;

            int depth = queryDepth++;
            int hardCap = maxBufferCapacity > 0 ? maxBufferCapacity : 512;
            Collider[] buf = EnsureBufferAtDepth(depth, hardCap);
            int count = 0;
            try
            {
                while (true)
                {
                    count = Physics.OverlapCapsuleNonAlloc(point0, point1, radius, buf, targetLayers, triggerInteraction);
                    if (count < buf.Length || buf.Length >= hardCap) break;
                    ClearBuffer(buf, count);
                    buf = GrowBuffer(depth, hardCap);
                }

                bool truncated = count >= buf.Length && buf.Length >= hardCap;
                LastQueryTruncated = truncated;
                try
                {
                    DispatchCandidates(buf, count, state, expectedVersion, onCandidate);
                }
                finally
                {
                    LastQueryTruncated = truncated;
                }
                return count;
            }
            finally
            {
                ClearBuffer(buf, count);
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
            int initCap = Math.Min(hardCap, bufferCapacity > 0 ? bufferCapacity : 32);
            while (bufferPool.Count <= depth)
                bufferPool.Add(new Collider[initCap]);

            int curLen = bufferPool[depth].Length;
            if (curLen < initCap || curLen > hardCap)
                bufferPool[depth] = new Collider[Math.Min(hardCap, Math.Max(initCap, curLen > hardCap ? hardCap : initCap))];

            return bufferPool[depth];
        }

        private Collider[] GrowBuffer(int depth, int hardCap)
        {
            int nextCap = Math.Min(hardCap, bufferPool[depth].Length * 2);
            var grown = new Collider[nextCap];
            bufferPool[depth] = grown;
            return grown;
        }

        private static void ClearBuffer(Collider[] buf, int count)
        {
            int limit = Math.Min(count, buf.Length);
            for (int i = 0; i < limit; i++)
                buf[i] = null;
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
