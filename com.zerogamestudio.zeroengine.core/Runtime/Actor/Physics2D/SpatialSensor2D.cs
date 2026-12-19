using UnityEngine;

namespace ZeroEngine.Actor.Physics2D
{
    /// <summary>
    /// Generic Unity 2D spatial sensor producing dimension-agnostic <see cref="SpatialSenseState"/> readouts.
    /// </summary>
    public class SpatialSensor2D : MonoBehaviour
    {
        [SerializeField] private BoxCollider2D bodyCollider;
        [SerializeField] private LayerMask groundMask = ~0;
        [SerializeField] private LayerMask wallMask = ~0;
        [SerializeField] private float groundCheckDistance = 0.2f;
        [SerializeField] private float wallCheckDistance = 0.25f;
        [SerializeField] private float ledgeCheckDistance = 0.6f;
        [SerializeField] private float rayInset = 0.012f;

        private SensingBoundsCache boundsCache;

        public BoxCollider2D BodyCollider => bodyCollider;

        protected virtual void Awake()
        {
            if (!bodyCollider) bodyCollider = GetComponent<BoxCollider2D>();
        }

        public SpatialSenseState Sample(int facingDirection = 1)
        {
            int facing = facingDirection >= 0 ? 1 : -1;
            Bounds bounds = bodyCollider
                ? bodyCollider.bounds
                : new Bounds(transform.position, new Vector3(0.5f, 1f, 0f));

            Vector2 center = bounds.center;
            Vector2 ext = bounds.extents;
            float inset = Mathf.Min(rayInset, Mathf.Min(ext.x, ext.y) * 0.5f);

            Vector2 footLeft = new(center.x - ext.x + inset, center.y - ext.y);
            Vector2 footRight = new(center.x + ext.x - inset, center.y - ext.y);
            Vector2 headMid = new(center.x, center.y + ext.y);
            Vector2 frontMid = new(center.x + facing * ext.x, center.y);
            Vector2 backMid = new(center.x - facing * ext.x, center.y);
            Vector2 aheadFoot = new(center.x + facing * (ext.x + inset), center.y - ext.y + inset);

            var physicsScene = gameObject.scene.GetPhysicsScene2D();
            RaycastHit2D groundHit = CastGround(physicsScene, footLeft, footRight, groundCheckDistance, groundMask);
            RaycastHit2D ceilingHit = physicsScene.Raycast(headMid, Vector2.up, groundCheckDistance, wallMask);
            RaycastHit2D frontHit = physicsScene.Raycast(frontMid, Vector2.right * facing, wallCheckDistance, wallMask);
            RaycastHit2D backHit = physicsScene.Raycast(backMid, Vector2.left * facing, wallCheckDistance, wallMask);
            RaycastHit2D ledgeAheadHit = physicsScene.Raycast(aheadFoot, Vector2.down, ledgeCheckDistance, groundMask);

            boundsCache.ReadOrCompute(
                new ActorVector3(center.x, center.y, 0f),
                new ActorVector3(footLeft.x, footLeft.y, 0f),
                new ActorVector3(footRight.x, footRight.y, 0f),
                new ActorVector3(frontMid.x, frontMid.y, 0f),
                new ActorVector3(backMid.x, backMid.y, 0f),
                reuse: true,
                out var bCenter,
                out var bSize,
                out _);

            Vector2 normal = groundHit.collider ? groundHit.normal : Vector2.up;
            float slope = groundHit.collider ? Vector2.Angle(Vector2.up, normal) : 0f;

            return new SpatialSenseState
            {
                SpaceMode = PhysicsSpaceMode.Planar2D,
                Origin = new ActorVector3(center.x, center.y, 0f),
                IsGrounded = groundHit.collider != null,
                GroundNormal = new ActorVector3(normal.x, normal.y, 0f),
                GroundSlopeDegrees = slope,
                IsTouchingCeiling = ceilingHit.collider != null,
                IsTouchingFrontWall = frontHit.collider != null,
                IsTouchingBackWall = backHit.collider != null,
                HasLedgeAhead = groundHit.collider != null && ledgeAheadHit.collider == null,
                CanGrabLedge = false,
                BoundsCenter = bCenter,
                BoundsExtents = bSize * 0.5f
            };
        }

        private static RaycastHit2D CastGround(PhysicsScene2D scene, Vector2 left, Vector2 right, float dist, LayerMask mask)
        {
            var hit = scene.Raycast(left, Vector2.down, dist, mask);
            if (hit.collider) return hit;
            return scene.Raycast(right, Vector2.down, dist, mask);
        }
    }
}
