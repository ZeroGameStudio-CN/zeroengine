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
        public LayerMask GroundMask => groundMask;

        public bool TryGetSupportingGroundContact(out Collider2D supportCollider, out Vector2 contactPoint, Collider2D preferredCollider = null) =>
            ActorPlatformSupport2D.TryGetSupportingGroundContact(bodyCollider, groundMask, out supportCollider, out contactPoint, preferredCollider);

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
            RaycastHit2D groundHit = CastGround(physicsScene, bodyCollider, footLeft, footRight, groundCheckDistance, groundMask);
            RaycastHit2D ceilingHit = RaycastRespectingIgnored(physicsScene, bodyCollider, headMid, Vector2.up, groundCheckDistance, wallMask);
            RaycastHit2D frontHit = RaycastRespectingIgnored(physicsScene, bodyCollider, frontMid, Vector2.right * facing, wallCheckDistance, wallMask);
            RaycastHit2D backHit = RaycastRespectingIgnored(physicsScene, bodyCollider, backMid, Vector2.left * facing, wallCheckDistance, wallMask);
            RaycastHit2D ledgeAheadHit = RaycastRespectingIgnored(
                physicsScene, bodyCollider, aheadFoot, Vector2.down, ledgeCheckDistance, groundMask,
                includeTriggers: false, skipDisabledContacts: true);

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

        private static readonly RaycastHit2D[] RayScratch = new RaycastHit2D[16];
        private static readonly RaycastHit2D[] RayOverflowScratch = new RaycastHit2D[64];

        /// <summary>
        /// Casts a 2D ray in <paramref name="bodyCollider"/>'s physics scene and returns the nearest hit that is
        /// neither <paramref name="bodyCollider"/> nor ignored via
        /// <see cref="UnityEngine.Physics2D.GetIgnoreCollision"/> or
        /// <see cref="UnityEngine.Physics2D.GetIgnoreLayerCollision"/>.
        /// </summary>
        public static RaycastHit2D RaycastRespectingIgnored(
            Collider2D bodyCollider,
            Vector2 origin,
            Vector2 direction,
            float maxDistance,
            LayerMask layerMask,
            bool includeTriggers = false,
            bool skipDisabledContacts = false)
        {
            if (!bodyCollider) return default;
            return RaycastRespectingIgnored(
                bodyCollider.gameObject.scene.GetPhysicsScene2D(),
                bodyCollider,
                origin,
                direction,
                maxDistance,
                layerMask,
                includeTriggers,
                skipDisabledContacts);
        }

        /// <summary>
        /// Casts a 2D ray and returns the nearest hit that is neither <paramref name="bodyCollider"/> nor ignored via
        /// <see cref="UnityEngine.Physics2D.GetIgnoreCollision"/> or
        /// <see cref="UnityEngine.Physics2D.GetIgnoreLayerCollision"/> (and optionally skips disabled one-way contacts).
        /// </summary>
        public static RaycastHit2D RaycastRespectingIgnored(
            PhysicsScene2D physicsScene,
            Collider2D bodyCollider,
            Vector2 origin,
            Vector2 direction,
            float maxDistance,
            LayerMask layerMask,
            bool includeTriggers = false,
            bool skipDisabledContacts = false)
        {
            if (!float.IsFinite(maxDistance) || maxDistance < 0f ||
                !float.IsFinite(origin.x) || !float.IsFinite(origin.y) ||
                !float.IsFinite(direction.x) || !float.IsFinite(direction.y) ||
                direction.sqrMagnitude <= 1e-12f)
            {
                return default;
            }

            var filter = new ContactFilter2D { useTriggers = includeTriggers };
            filter.SetLayerMask(layerMask);
            int bodyLayer = bodyCollider ? bodyCollider.gameObject.layer : 0;

            if (TryScanRayRespectingIgnored(
                    physicsScene, bodyCollider, bodyLayer, origin, direction, maxDistance,
                    filter, layerMask, skipDisabledContacts, RayScratch, out RaycastHit2D hit, out bool saturated))
            {
                return hit;
            }

            if (!saturated)
                return default;

            TryScanRayRespectingIgnored(
                physicsScene, bodyCollider, bodyLayer, origin, direction, maxDistance,
                filter, layerMask, skipDisabledContacts, RayOverflowScratch, out hit, out _);
            return hit;
        }

        private static bool TryScanRayRespectingIgnored(
            PhysicsScene2D physicsScene,
            Collider2D bodyCollider,
            int bodyLayer,
            Vector2 origin,
            Vector2 direction,
            float maxDistance,
            ContactFilter2D filter,
            LayerMask layerMask,
            bool skipDisabledContacts,
            RaycastHit2D[] buffer,
            out RaycastHit2D bestHit,
            out bool saturated)
        {
            bestHit = default;
            int hitCount = physicsScene.Raycast(origin, direction, maxDistance, filter, buffer);
            saturated = hitCount >= buffer.Length;
            float bestDist = float.PositiveInfinity;
            bool found = false;

            for (int h = 0; h < hitCount; h++)
            {
                RaycastHit2D hit = buffer[h];
                Collider2D hitCol = hit.collider;
                if (!hitCol || hitCol == bodyCollider) continue;
                if (found && hit.distance >= bestDist) break;
                if (bodyCollider &&
                    (UnityEngine.Physics2D.GetIgnoreCollision(bodyCollider, hitCol) ||
                     UnityEngine.Physics2D.GetIgnoreLayerCollision(bodyLayer, hitCol.gameObject.layer) ||
                     (skipDisabledContacts && ActorPlatformSupport2D.HasDisabledContact(bodyCollider, hitCol, layerMask))))
                {
                    continue;
                }

                bestHit = hit;
                bestDist = hit.distance;
                found = true;
            }

            return found;
        }

        private static RaycastHit2D CastGround(PhysicsScene2D scene, Collider2D bodyCollider, Vector2 left, Vector2 right, float dist, LayerMask mask)
        {
            RaycastHit2D best = default;
            float bestDist = float.PositiveInfinity;
            for (int i = 0; i < 3; i++)
            {
                Vector2 origin = Vector2.Lerp(left, right, i * 0.5f);
                RaycastHit2D hit = RaycastRespectingIgnored(
                    scene, bodyCollider, origin, Vector2.down, dist, mask,
                    includeTriggers: false, skipDisabledContacts: true);
                if (hit.collider && hit.distance < bestDist)
                {
                    best = hit;
                    bestDist = hit.distance;
                }
            }
            return best;
        }
    }
}
