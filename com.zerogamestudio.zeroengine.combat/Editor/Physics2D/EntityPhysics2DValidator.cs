using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Editor
{
    public sealed class EntityPhysics2DValidationRequest
    {
        public GameObject Root { get; set; }

        /// <summary>
        /// When true, fails if Root does not carry a Rigidbody2D component.
        /// </summary>
        public bool RequireRootRigidbody2D { get; set; }

        /// <summary>
        /// When true and Root carries a Rigidbody2D, fails if <c>simulated == false</c>.
        /// Prevents root bodies from silently excluding child Collider2Ds from Physics2D.
        /// </summary>
        public bool RequireSimulatedRootBody { get; set; } = true;

        /// <summary>
        /// When true and Root carries a Rigidbody2D, fails if <c>bodyType == RigidbodyType2D.Static</c>.
        /// </summary>
        public bool RequireNonStaticRootBody { get; set; }

        /// <summary>
        /// When true, fails if zero reachable, valid Collider2Ds (explicit or auto-discovered) exist under Root.
        /// </summary>
        public bool RequireAtLeastOneReachableCollider { get; set; }

        /// <summary>
        /// When true, scans active-under-root enabled Collider2Ds not already listed in <see cref="Colliders"/>
        /// for reachability and positive finite geometry.
        /// </summary>
        public bool IncludeAutoDiscoveredColliders { get; set; } = true;

        /// <summary>
        /// Optional explicit collider descriptors (e.g., runtime-created hurtboxes or authored triggers).
        /// </summary>
        public IReadOnlyList<MultiPartColliderDescriptor> Colliders { get; set; }

        /// <summary>
        /// Optional required presence/body collider descriptor (e.g. an entity's root physical presence or aura collider).
        /// Always enforced with <c>DisabledByDefault = false</c> so pre-disabled or missing presence colliders fail closed
        /// even when separate hurtboxes remain reachable.
        /// </summary>
        public MultiPartColliderDescriptor? PresenceCollider { get; set; }

        /// <summary>
        /// Optional child transforms (such as an entity's internal Core node) that must remain coaxial with
        /// <see cref="Root"/> on the 2D XY plane in root local space.
        /// </summary>
        public IReadOnlyList<Transform> RequiredCoaxialNodes { get; set; }

        /// <summary>
        /// Maximum allowed local XY offset for <see cref="RequiredCoaxialNodes"/> relative to <see cref="Root"/>.
        /// Defaults to <c>0.01f</c>.
        /// </summary>
        public float CoaxialToleranceXY { get; set; } = 0.01f;

        public bool IsRuntimeInstance { get; set; }

        /// <summary>
        /// When true (default) and <see cref="IsRuntimeInstance"/> is false, evaluates collider active state
        /// assuming <see cref="Root"/> itself will be activated when spawned (common for pooled or staged
        /// prefabs authored with root m_IsActive=0). Inactive descendants below Root are still flagged.
        /// </summary>
        public bool AllowInactivePrefabRoot { get; set; } = true;
    }

    /// <summary>
    /// Validates 2D physics reachability and collider invariants for any Unity 2D entity prefab or runtime instance.
    /// Reuses <see cref="MultiPartRigValidator"/> ownership and geometry rules without requiring a MultiPart rig.
    /// </summary>
    public static class EntityPhysics2DValidator
    {
        public static bool IsActiveRelativeToRoot(Transform node, Transform root)
        {
            return IsActiveRelativeToRoot(node, root, requireRootActive: true);
        }

        public static bool IsActiveRelativeToRoot(Transform node, Transform root, bool requireRootActive)
        {
            if (!node) return false;
            for (Transform cur = node; cur != null; cur = cur.parent)
            {
                if (root && cur == root)
                    return !requireRootActive || cur.gameObject.activeSelf;
                if (!cur.gameObject.activeSelf)
                    return false;
            }
            return root == null;
        }

        public static List<MultiPartRigValidationIssue> ValidateEntity2D(EntityPhysics2DValidationRequest request)
        {
            var issues = new List<MultiPartRigValidationIssue>();
            if (request == null)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "REQUEST_NULL",
                    "EntityPhysics2DValidationRequest is null."));
                return issues;
            }

            if (!request.Root)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "ENTITY_ROOT_NULL",
                    "Entity root GameObject is null."));
                return issues;
            }

            Transform rootTf = request.Root.transform;
            string rootPath = rootTf.name;
            bool hasRootRb = rootTf.TryGetComponent<Rigidbody2D>(out var rootRb);
            if (!hasRootRb)
            {
                if (request.RequireRootRigidbody2D)
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "ENTITY_ROOT_RB2D_MISSING",
                        $"Entity root '{rootPath}' is missing a required Rigidbody2D.",
                        nodePath: rootPath));
                }
            }
            else
            {
                if (request.RequireSimulatedRootBody && !rootRb.simulated)
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "ENTITY_ROOT_RB2D_UNSIMULATED",
                        $"Entity root '{rootPath}' Rigidbody2D has simulated=false; child Collider2Ds attaching to it will be excluded from Physics2D.",
                        nodePath: rootPath,
                        owningBodyPath: rootPath));
                }

                if (request.RequireNonStaticRootBody && rootRb.bodyType == RigidbodyType2D.Static)
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "ENTITY_ROOT_RB2D_STATIC",
                        $"Entity root '{rootPath}' Rigidbody2D cannot be BodyType.Static.",
                        nodePath: rootPath,
                        owningBodyPath: rootPath));
                }
            }

            var explicitlyCovered = new HashSet<Collider2D>();
            int reachableColliderCount = 0;
            bool requireRootActive = !request.AllowInactivePrefabRoot;

            if (request.PresenceCollider.HasValue)
            {
                var rawPresence = request.PresenceCollider.Value;
                string presencePurpose = string.IsNullOrEmpty(rawPresence.Purpose) ? "PresenceCollider" : rawPresence.Purpose;
                var enforcedPresence = new MultiPartColliderDescriptor(
                    rawPresence.ColliderTransform,
                    rawPresence.Collider,
                    rawPresence.CreatedAtRuntime,
                    disabledByDefault: false,
                    rawPresence.RequireNonTrigger,
                    rawPresence.HasValidAuthoredSize,
                    presencePurpose,
                    rawPresence.RequireTrigger);

                if (enforcedPresence.Collider)
                    explicitlyCovered.Add(enforcedPresence.Collider);

                Transform presenceTf = enforcedPresence.Collider
                    ? enforcedPresence.Collider.transform
                    : enforcedPresence.ColliderTransform;
                int issuesBefore = issues.Count;

                if (presenceTf && !presenceTf.IsChildOf(rootTf))
                {
                    string outsidePath = MultiPartRigValidator.BuildHierarchyPath(presenceTf, rootTf);
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "COLLIDER_OUTSIDE_ROOT",
                        $"{presencePurpose} Transform '{outsidePath}' is outside entity root '{rootPath}'.",
                        nodePath: outsidePath));
                }

                MultiPartRigValidator.ValidateColliderDescriptor(
                    slotId: null,
                    enforcedPresence,
                    rootTf,
                    request.IsRuntimeInstance,
                    issues);

                bool isPresenceActive = presenceTf && (request.IsRuntimeInstance
                    ? presenceTf.gameObject.activeInHierarchy
                    : IsActiveRelativeToRoot(presenceTf, rootTf, requireRootActive));
                if (!request.IsRuntimeInstance && presenceTf && presenceTf.IsChildOf(rootTf) && !isPresenceActive)
                {
                    string inactivePath = MultiPartRigValidator.BuildHierarchyPath(presenceTf, rootTf);
                    var owningRb = MultiPartRigValidator.ResolveOwningRigidbody2D(presenceTf);
                    string bodyPath = owningRb ? MultiPartRigValidator.BuildHierarchyPath(owningRb.transform, rootTf) : string.Empty;
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "COLLIDER_INACTIVE_IN_HIERARCHY",
                        $"{presencePurpose} GameObject is inactive in prefab hierarchy; Physics2D will not detect it.",
                        nodePath: inactivePath,
                        owningBodyPath: bodyPath));
                }

                if (hasRootRb && presenceTf && presenceTf.IsChildOf(rootTf))
                {
                    var presenceOwningRb = MultiPartRigValidator.ResolveOwningRigidbody2D(presenceTf);
                    if (presenceOwningRb != rootRb)
                    {
                        string presencePath = MultiPartRigValidator.BuildHierarchyPath(presenceTf, rootTf);
                        string bodyPath = presenceOwningRb ? MultiPartRigValidator.BuildHierarchyPath(presenceOwningRb.transform, rootTf) : string.Empty;
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "PRESENCE_COLLIDER_BODY_MISMATCH",
                            $"{presencePurpose} attaches to Rigidbody2D '{(string.IsNullOrEmpty(bodyPath) ? "none" : bodyPath)}' instead of entity root Rigidbody2D '{rootPath}'.",
                            nodePath: presencePath,
                            owningBodyPath: bodyPath));
                    }
                }

                if (isPresenceActive && !HasErrorSince(issues, issuesBefore))
                {
                    reachableColliderCount++;
                }
            }

            if (request.RequiredCoaxialNodes != null)
            {
                float tolerance = float.IsFinite(request.CoaxialToleranceXY) && request.CoaxialToleranceXY >= 0f
                    ? request.CoaxialToleranceXY
                    : 0.01f;
                for (int i = 0; i < request.RequiredCoaxialNodes.Count; i++)
                {
                    Transform node = request.RequiredCoaxialNodes[i];
                    if (!node) continue;

                    string nodePath = MultiPartRigValidator.BuildHierarchyPath(node, rootTf);
                    if (!node.IsChildOf(rootTf))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "COAXIAL_NODE_OUTSIDE_ROOT",
                            $"Required coaxial node '{nodePath}' is outside entity root '{rootPath}'.",
                            nodePath: nodePath,
                            owningBodyPath: hasRootRb ? rootPath : string.Empty));
                        continue;
                    }

                    Vector3 localPos = rootTf.InverseTransformPoint(node.position);
                    if (!float.IsFinite(localPos.x)
                        || !float.IsFinite(localPos.y)
                        || Mathf.Abs(localPos.x) > tolerance
                        || Mathf.Abs(localPos.y) > tolerance)
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "ENTITY_COAXIAL_OFFSET",
                            $"Required coaxial node '{nodePath}' has XY offset ({localPos.x:0.###}, {localPos.y:0.###}) relative to entity root '{rootPath}' (tolerance {tolerance:0.###}); entity core/body must remain coaxial with entity root.",
                            nodePath: nodePath,
                            owningBodyPath: hasRootRb ? rootPath : string.Empty));
                    }
                }
            }

            if (request.Colliders != null)
            {
                for (int i = 0; i < request.Colliders.Count; i++)
                {
                    var desc = request.Colliders[i];
                    if (desc.Collider)
                        explicitlyCovered.Add(desc.Collider);

                    Transform colTf = desc.Collider ? desc.Collider.transform : desc.ColliderTransform;
                    int issuesBefore = issues.Count;

                    if (colTf && !colTf.IsChildOf(rootTf))
                    {
                        string outsidePath = MultiPartRigValidator.BuildHierarchyPath(colTf, rootTf);
                        string label = string.IsNullOrEmpty(desc.Purpose) ? "Collider2D" : desc.Purpose;
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "COLLIDER_OUTSIDE_ROOT",
                            $"{label} Transform '{outsidePath}' is outside entity root '{rootPath}'.",
                            nodePath: outsidePath));
                    }

                    MultiPartRigValidator.ValidateColliderDescriptor(
                        slotId: null,
                        desc,
                        rootTf,
                        request.IsRuntimeInstance,
                        issues);

                    bool isExplicitActive = colTf && (request.IsRuntimeInstance
                        ? colTf.gameObject.activeInHierarchy
                        : IsActiveRelativeToRoot(colTf, rootTf, requireRootActive));
                    if (!request.IsRuntimeInstance && !desc.DisabledByDefault && colTf && colTf.IsChildOf(rootTf) && !isExplicitActive)
                    {
                        string inactivePath = MultiPartRigValidator.BuildHierarchyPath(colTf, rootTf);
                        var owningRb = MultiPartRigValidator.ResolveOwningRigidbody2D(colTf);
                        string bodyPath = owningRb ? MultiPartRigValidator.BuildHierarchyPath(owningRb.transform, rootTf) : string.Empty;
                        string label = string.IsNullOrEmpty(desc.Purpose) ? "Collider2D" : desc.Purpose;
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "COLLIDER_INACTIVE_IN_HIERARCHY",
                            $"{label} GameObject is inactive in prefab hierarchy; Physics2D will not detect it.",
                            nodePath: inactivePath,
                            owningBodyPath: bodyPath));
                    }

                    if (isExplicitActive && !desc.DisabledByDefault && !HasErrorSince(issues, issuesBefore))
                    {
                        reachableColliderCount++;
                    }
                }
            }

            if (request.IncludeAutoDiscoveredColliders)
            {
                var discovered = request.Root.GetComponentsInChildren<Collider2D>(includeInactive: true);
                for (int i = 0; i < discovered.Length; i++)
                {
                    var col = discovered[i];
                    if (!col || explicitlyCovered.Contains(col))
                        continue;

                    bool isActive = request.IsRuntimeInstance
                        ? col.gameObject.activeInHierarchy
                        : IsActiveRelativeToRoot(col.transform, rootTf, requireRootActive);
                    if (!isActive || !col.enabled)
                        continue;

                    int issuesBefore = issues.Count;
                    string nodePath = MultiPartRigValidator.BuildHierarchyPath(col.transform, rootTf);
                    if (!MultiPartRigValidator.ValidateColliderReachability2D(
                            col.transform,
                            out var owningRb,
                            out var reachIssue,
                            rootTf,
                            slotId: null,
                            purpose: col.GetType().Name))
                    {
                        issues.Add(reachIssue);
                    }

                    if (!MultiPartRigValidator.HasPositiveColliderSize(col))
                    {
                        string bodyPath = owningRb ? MultiPartRigValidator.BuildHierarchyPath(owningRb.transform, rootTf) : string.Empty;
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "COLLIDER_ZERO_SIZE",
                            $"Auto-discovered Collider2D '{col.GetType().Name}' has non-positive or non-finite dimensions.",
                            nodePath: nodePath,
                            owningBodyPath: bodyPath));
                    }

                    if (!HasErrorSince(issues, issuesBefore))
                        reachableColliderCount++;
                }
            }

            if (request.RequireAtLeastOneReachableCollider && reachableColliderCount == 0)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "ENTITY_NO_REACHABLE_COLLIDER",
                    $"Entity '{rootPath}' has zero reachable, valid Collider2Ds.",
                    nodePath: rootPath,
                    owningBodyPath: hasRootRb ? rootPath : string.Empty));
            }

            return issues;
        }

        private static bool HasErrorSince(List<MultiPartRigValidationIssue> issues, int startIndex)
        {
            for (int i = startIndex; i < issues.Count; i++)
            {
                if (issues[i].Severity == MultiPartValidationSeverity.Error)
                    return true;
            }
            return false;
        }
    }
}
