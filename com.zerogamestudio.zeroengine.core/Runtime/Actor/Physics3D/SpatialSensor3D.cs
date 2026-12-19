using UnityEngine;

namespace ZeroEngine.Actor.Physics3D
{
    /// <summary>
    /// Generic Unity 3D spatial sensor (SphereCast / Raycast) outputting the same <see cref="SpatialSenseState"/>
    /// contract as <see cref="Physics2D.SpatialSensor2D"/>.
    /// </summary>
    public class SpatialSensor3D : MonoBehaviour
    {
        [SerializeField] private Collider bodyCollider;
        [SerializeField] private LayerMask groundMask = ~0;
        [SerializeField] private LayerMask wallMask = ~0;
        [SerializeField] private float probeRadius = 0.25f;
        [SerializeField] private float groundCheckDistance = 0.25f;
        [SerializeField] private float wallCheckDistance = 0.35f;
        [SerializeField] private float ledgeCheckDistance = 0.8f;

        public Collider BodyCollider => bodyCollider;

        protected virtual void Awake()
        {
            if (!bodyCollider) bodyCollider = GetComponent<Collider>();
        }

        public SpatialSenseState Sample(Vector3 forward)
        {
            Vector3 fwd = forward.sqrMagnitude > 1e-6f ? forward.normalized : transform.forward;
            Bounds bounds = bodyCollider
                ? bodyCollider.bounds
                : new Bounds(transform.position + Vector3.up * 0.9f, new Vector3(0.6f, 1.8f, 0.6f));

            Vector3 center = bounds.center;
            Vector3 ext = bounds.extents;
            float radius = Mathf.Clamp(probeRadius, 0.05f, Mathf.Max(0.05f, Mathf.Min(ext.x, ext.z)));
            var physicsScene = gameObject.scene.GetPhysicsScene();

            Vector3 footOrigin = new(center.x, bounds.min.y + radius + 0.02f, center.z);
            bool grounded = physicsScene.SphereCast(footOrigin, radius, Vector3.down, out RaycastHit groundHit,
                groundCheckDistance + 0.02f, groundMask, QueryTriggerInteraction.Ignore);

            Vector3 headOrigin = new(center.x, bounds.max.y - radius - 0.02f, center.z);
            bool ceiling = physicsScene.SphereCast(headOrigin, radius, Vector3.up, out _,
                groundCheckDistance + 0.02f, wallMask, QueryTriggerInteraction.Ignore);

            bool frontWall = physicsScene.SphereCast(center, radius, fwd, out _,
                Mathf.Max(ext.x, ext.z) + wallCheckDistance, wallMask, QueryTriggerInteraction.Ignore);

            bool backWall = physicsScene.SphereCast(center, radius, -fwd, out _,
                Mathf.Max(ext.x, ext.z) + wallCheckDistance, wallMask, QueryTriggerInteraction.Ignore);

            Vector3 aheadOrigin = new Vector3(center.x, bounds.min.y + 0.1f, center.z) + fwd * (Mathf.Max(ext.x, ext.z) + radius);
            bool hasGroundAhead = physicsScene.Raycast(aheadOrigin, Vector3.down, out _, ledgeCheckDistance, groundMask, QueryTriggerInteraction.Ignore);

            Vector3 normal = grounded ? groundHit.normal : Vector3.up;
            float slope = grounded ? Vector3.Angle(Vector3.up, normal) : 0f;

            return new SpatialSenseState
            {
                SpaceMode = PhysicsSpaceMode.Spatial3D,
                Origin = new ActorVector3(center.x, center.y, center.z),
                IsGrounded = grounded,
                GroundNormal = new ActorVector3(normal.x, normal.y, normal.z),
                GroundSlopeDegrees = slope,
                IsTouchingCeiling = ceiling,
                IsTouchingFrontWall = frontWall,
                IsTouchingBackWall = backWall,
                HasLedgeAhead = grounded && !hasGroundAhead,
                CanGrabLedge = false,
                BoundsCenter = new ActorVector3(bounds.center.x, bounds.center.y, bounds.center.z),
                BoundsExtents = new ActorVector3(ext.x, ext.y, ext.z)
            };
        }
    }
}
