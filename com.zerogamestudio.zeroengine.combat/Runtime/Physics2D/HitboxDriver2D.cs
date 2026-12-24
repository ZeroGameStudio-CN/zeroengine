using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Physics2D
{
    /// <summary>
    /// 2D pooled-buffer hitbox driver executing Unity Physics2D overlap queries (Box, Circle, Capsule)
    /// on top of <see cref="HitboxActivationState"/>. Uses a depth-indexed buffer pool so non-reentrant queries
    /// allocate 0 B after warmup and reentrant queries triggered inside candidate callbacks never corrupt outer iteration.
    /// </summary>
    public class HitboxDriver2D : MonoBehaviour
    {
        [SerializeField] private LayerMask targetLayers = ~0;
        [SerializeField] private bool includeTriggers = true;
        [SerializeField, Min(1)] private int initialBufferCapacity = 32;

        private readonly List<List<Collider2D>> bufferPool = new(2);
        private HitboxActivationState activationState;
        private int queryDepth;

        public HitboxActivationState State => activationState ??= new HitboxActivationState();
        public LayerMask TargetLayers { get => targetLayers; set => targetLayers = value; }

        public void BindState(HitboxActivationState externalState)
        {
            activationState = externalState ?? throw new ArgumentNullException(nameof(externalState));
        }

        public int QueryBox(Vector2 worldCenter, Vector2 size, float angleDegrees, Action<Collider2D> onCandidate)
        {
            var state = State;
            if (!state.IsEffectivelyActive || size.x <= 0f || size.y <= 0f) return 0;
            int expectedVersion = state.WindowVersion;
            var buffer = AcquireBuffer();
            try
            {
                var filter = BuildFilter();
                int count = UnityEngine.Physics2D.OverlapBox(worldCenter, size, angleDegrees, filter, buffer);
                DispatchCandidates(buffer, count, state, expectedVersion, onCandidate);
                return count;
            }
            finally
            {
                ReleaseBuffer(buffer);
            }
        }

        public int QueryCircle(Vector2 worldCenter, float radius, Action<Collider2D> onCandidate)
        {
            var state = State;
            if (!state.IsEffectivelyActive || radius <= 0f) return 0;
            int expectedVersion = state.WindowVersion;
            var buffer = AcquireBuffer();
            try
            {
                var filter = BuildFilter();
                int count = UnityEngine.Physics2D.OverlapCircle(worldCenter, radius, filter, buffer);
                DispatchCandidates(buffer, count, state, expectedVersion, onCandidate);
                return count;
            }
            finally
            {
                ReleaseBuffer(buffer);
            }
        }

        public int QueryCapsule(
            Vector2 worldCenter,
            Vector2 size,
            CapsuleDirection2D direction,
            float angleDegrees,
            Action<Collider2D> onCandidate)
        {
            var state = State;
            if (!state.IsEffectivelyActive || size.x <= 0f || size.y <= 0f) return 0;
            int expectedVersion = state.WindowVersion;
            var buffer = AcquireBuffer();
            try
            {
                var filter = BuildFilter();
                int count = UnityEngine.Physics2D.OverlapCapsule(worldCenter, size, direction, angleDegrees, filter, buffer);
                DispatchCandidates(buffer, count, state, expectedVersion, onCandidate);
                return count;
            }
            finally
            {
                ReleaseBuffer(buffer);
            }
        }

        public AttackAnticipationVolume BuildBoxAnticipation(
            Vector2 worldCenter,
            Vector2 size,
            Quaternion rotation,
            float windupSeconds,
            Vector2 travel = default,
            float travelSeconds = 0f) => new()
        {
            SpaceMode = CombatSpaceMode.Planar2D,
            Shape = HitboxShapeKind.Box,
            Center = worldCenter.ToPlanarCombatVector3(),
            Size = new CombatVector3(size.x, size.y, 0f),
            Travel = travel.ToPlanarCombatVector3(),
            Rotation = rotation.ToPlanarCombatQuaternion(),
            WindupSeconds = windupSeconds,
            TravelSeconds = travelSeconds
        };

        private ContactFilter2D BuildFilter()
        {
            var filter = new ContactFilter2D();
            filter.SetLayerMask(targetLayers);
            filter.useTriggers = includeTriggers;
            return filter;
        }

        private List<Collider2D> AcquireBuffer()
        {
            int depth = queryDepth++;
            int cap = initialBufferCapacity > 0 ? initialBufferCapacity : 32;
            while (bufferPool.Count <= depth)
                bufferPool.Add(new List<Collider2D>(cap));

            var buf = bufferPool[depth];
            buf.Clear();
            return buf;
        }

        private void ReleaseBuffer(List<Collider2D> buffer)
        {
            buffer.Clear();
            queryDepth--;
        }

        private void DispatchCandidates(
            List<Collider2D> buffer,
            int count,
            HitboxActivationState state,
            int expectedVersion,
            Action<Collider2D> onCandidate)
        {
            if (onCandidate == null) return;
            int limit = Math.Min(count, buffer.Count);
            for (int i = 0; i < limit; i++)
            {
                if (!ReferenceEquals(activationState, state) ||
                    state.WindowVersion != expectedVersion ||
                    !state.IsEffectivelyActive)
                {
                    break;
                }
                var col = buffer[i];
                if (col) onCandidate(col);
            }
        }
    }
}
