using UnityEngine;

namespace ZeroEngine.Render
{
    // Each caller owns its hit buffer. RaycastNonAlloc does not guarantee distance order.
    internal readonly struct BodyFragmentProbe3D
    {
        internal const float FloorDistance = 12f;
        private readonly RaycastHit[] hits;
        private readonly int mask;
        private readonly QueryTriggerInteraction triggers;
        private readonly float floorDistance;

        public BodyFragmentProbe3D(int mask, QueryTriggerInteraction triggers, float distance = FloorDistance)
        {
            hits = new RaycastHit[4];
            this.mask = mask;
            this.triggers = triggers;
            floorDistance = float.IsFinite(distance) && distance > 0f ? distance : FloorDistance;
        }

        public bool Floor(Vector3 origin, out RaycastHit hit) =>
            Nearest(origin, Vector3.down, floorDistance, false, out hit);

        public bool Wall(Vector3 origin, Vector3 direction, float distance, float minDistance, out Vector3 point)
        {
            point = default;
            if (direction.sqrMagnitude <= 1e-6f || !float.IsFinite(distance) || distance <= minDistance ||
                !Nearest(origin, direction.normalized, distance, true, out var hit)) return false;
            point = hit.point;
            return true;
        }

        private bool Nearest(Vector3 origin, Vector3 direction, float distance, bool wall, out RaycastHit nearest)
        {
            nearest = default;
            if (!float.IsFinite(origin.x) || !float.IsFinite(origin.y) || !float.IsFinite(origin.z)) return false;
            int count = Physics.RaycastNonAlloc(origin, direction, hits, distance, mask, triggers);
            float best = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                ref readonly var hit = ref hits[i];
                if (!(hit.distance < best) || !hit.collider) continue;
                if (wall ? hit.distance <= 0f || Mathf.Abs(hit.normal.y) > .55f : hit.normal.y <= .25f) continue;
                nearest = hit;
                best = hit.distance;
            }
            return best < float.MaxValue;
        }
    }
}
