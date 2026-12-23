using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Editor
{
    [Flags]
    public enum PartPhysicsCapability
    {
        None = 0,
        Damageable = 1 << 0,
        AttackTrigger = 1 << 1,
        SolidPlatform = 1 << 2,
        IndependentMotion = 1 << 3
    }

    public readonly struct MultiPartColliderDescriptor
    {
        public Transform ColliderTransform { get; }
        public Collider2D Collider { get; }
        public bool CreatedAtRuntime { get; }
        public bool DisabledByDefault { get; }
        public bool RequireNonTrigger { get; }
        public bool RequireTrigger { get; }
        public bool HasValidAuthoredSize { get; }
        public string Purpose { get; }

        public MultiPartColliderDescriptor(
            Transform colliderTransform,
            Collider2D collider = null,
            bool createdAtRuntime = false,
            bool disabledByDefault = false,
            bool requireNonTrigger = false,
            bool hasValidAuthoredSize = true,
            string purpose = null,
            bool requireTrigger = false)
        {
            ColliderTransform = colliderTransform;
            Collider = collider;
            CreatedAtRuntime = createdAtRuntime;
            DisabledByDefault = disabledByDefault;
            RequireNonTrigger = requireNonTrigger;
            RequireTrigger = requireTrigger;
            HasValidAuthoredSize = hasValidAuthoredSize;
            Purpose = purpose ?? string.Empty;
        }
    }

    public sealed class MultiPartRigSlotBinding
    {
        public string SlotId { get; }
        public Transform PartTransform { get; }
        public PartPhysicsCapability Capabilities { get; }
        public IReadOnlyList<MultiPartColliderDescriptor> Colliders { get; }

        public MultiPartRigSlotBinding(
            string slotId,
            Transform partTransform,
            PartPhysicsCapability capabilities = PartPhysicsCapability.None,
            IReadOnlyList<MultiPartColliderDescriptor> colliders = null)
        {
            SlotId = slotId ?? string.Empty;
            PartTransform = partTransform;
            Capabilities = capabilities;
            Colliders = colliders;
        }
    }

    public readonly struct MultiPartAnchorDescriptor
    {
        public string AnchorId { get; }
        public Transform AnchorTransform { get; }
        public string FollowPartSlotId { get; }

        public MultiPartAnchorDescriptor(string anchorId, Transform anchorTransform, string followPartSlotId = null)
        {
            AnchorId = anchorId ?? string.Empty;
            AnchorTransform = anchorTransform;
            FollowPartSlotId = followPartSlotId ?? string.Empty;
        }
    }

    public sealed class MultiPartRigValidationRequest
    {
        public GameObject Root { get; set; }
        public MultiPartRosterConfig Roster { get; set; }
        public IReadOnlyList<MultiPartRigSlotBinding> PartBindings { get; set; }

        /// <summary>
        /// Optional anchor binding list. Leave <c>null</c> to skip anchor completeness validation;
        /// provide a non-null collection (including empty) to enforce that every roster-referenced anchor is bound.
        /// </summary>
        public IReadOnlyList<MultiPartAnchorDescriptor> AnchorBindings { get; set; }

        /// <summary>
        /// Optional bound interrupt state keys. Leave <c>null</c> to skip interrupt key coverage checks;
        /// provide a non-null collection (including empty) to enforce that every roster interrupt TargetStateKey is bound.
        /// </summary>
        public IReadOnlyList<string> BoundInterruptStateKeys { get; set; }

        /// <summary>
        /// When true, any slot configured with <see cref="PartRole.Core"/> must bind directly to <see cref="Root"/>
        /// so the primary entity body moves as a unified entity root rather than splitting internal core children away.
        /// </summary>
        public bool RequireCoreSlotOnRoot { get; set; }

        /// <summary>
        /// Optional internal entity transforms (such as a child Core node) that must never be bound as part slots
        /// separate from <see cref="Root"/>, nor contained inside a separately moving non-root slot or <see cref="StageRoot"/>.
        /// </summary>
        public IReadOnlyList<Transform> DisallowedSplitSlotTransforms { get; set; }

        /// <summary>
        /// Optional detached stage container transform (such as a MultiPartRig StageRoot that detaches at runtime).
        /// Must not equal <see cref="Root"/>, must not equal/contain/descend from any transform in
        /// <see cref="DisallowedSplitSlotTransforms"/>, and must not contain any <see cref="PartRole.Core"/> slot.
        /// </summary>
        public Transform StageRoot { get; set; }

        public bool IsRuntimeInstance { get; set; }
    }

    public readonly struct MultiPartRigValidationIssue
    {
        public MultiPartValidationSeverity Severity { get; }
        public string Code { get; }
        public string SlotId { get; }
        public string NodePath { get; }
        public string OwningBodyPath { get; }
        public string Message { get; }

        public MultiPartRigValidationIssue(
            MultiPartValidationSeverity severity,
            string code,
            string message,
            string slotId = null,
            string nodePath = null,
            string owningBodyPath = null)
        {
            Severity = severity;
            Code = code ?? string.Empty;
            SlotId = slotId ?? string.Empty;
            NodePath = nodePath ?? string.Empty;
            OwningBodyPath = owningBodyPath ?? string.Empty;
            Message = message ?? string.Empty;
        }

        public override string ToString()
        {
            string slot = string.IsNullOrEmpty(SlotId) ? "-" : SlotId;
            string node = string.IsNullOrEmpty(NodePath) ? "-" : NodePath;
            string body = string.IsNullOrEmpty(OwningBodyPath) ? "none(static)" : OwningBodyPath;
            return $"[{Severity}][{Code}] slot={slot} node={node} body={body}: {Message}";
        }
    }

    /// <summary>
    /// Validates Unity scene/prefab hierarchy bindings and 2D physics reachability for multi-part rigs.
    /// Evaluates each collider's nearest owning Rigidbody2D (matching Unity Physics2D attachment rules)
    /// so unsimulated ancestor bodies cannot silently disable hurtboxes, triggers, or platforms.
    /// </summary>
    public static class MultiPartRigValidator
    {
        public static Rigidbody2D ResolveOwningRigidbody2D(Transform node)
        {
            for (Transform cur = node; cur != null; cur = cur.parent)
            {
                if (cur.TryGetComponent<Rigidbody2D>(out var rb))
                    return rb;
            }
            return null;
        }

        public static string BuildHierarchyPath(Transform node, Transform relativeRoot = null)
        {
            if (!node) return "<null>";
            var segments = new Stack<string>(8);
            for (Transform cur = node; cur != null; cur = cur.parent)
            {
                segments.Push(cur.name);
                if (relativeRoot && cur == relativeRoot)
                    break;
            }
            return string.Join("/", segments);
        }

        public static bool ValidateColliderReachability2D(
            Transform colliderTransform,
            out Rigidbody2D owningBody,
            out MultiPartRigValidationIssue issue,
            Transform relativeRoot = null,
            string slotId = null,
            string purpose = null)
        {
            owningBody = null;
            if (!colliderTransform)
            {
                issue = new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_TRANSFORM_NULL",
                    "Collider transform is null.",
                    slotId);
                return false;
            }

            owningBody = ResolveOwningRigidbody2D(colliderTransform);
            if (!owningBody || owningBody.simulated)
            {
                issue = default;
                return true;
            }

            string nodePath = BuildHierarchyPath(colliderTransform, relativeRoot);
            string bodyPath = BuildHierarchyPath(owningBody.transform, relativeRoot);
            string label = string.IsNullOrEmpty(purpose) ? "Collider2D" : purpose;
            issue = new MultiPartRigValidationIssue(
                MultiPartValidationSeverity.Error,
                "PHYSICS2D_BODY_UNSIMULATED",
                $"{label} attaches to nearest Rigidbody2D '{bodyPath}' which has simulated=false; Physics2D queries and collisions will never reach it.",
                slotId,
                nodePath,
                bodyPath);
            return false;
        }

        public static List<MultiPartRigValidationIssue> ValidateRig2D(MultiPartRigValidationRequest request)
        {
            var issues = new List<MultiPartRigValidationIssue>();
            if (request == null)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "REQUEST_NULL",
                    "MultiPartRigValidationRequest is null."));
                return issues;
            }

            Transform rootTf = request.Root ? request.Root.transform : null;
            if (!rootTf)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "RIG_ROOT_NULL",
                    "Rig root GameObject is null."));
            }

            var rosterSlots = new Dictionary<string, PartSlotConfig>(StringComparer.Ordinal);
            var referencedRosterAnchors = new HashSet<string>(StringComparer.Ordinal);
            var requiredInterruptKeys = new HashSet<string>(StringComparer.Ordinal);

            if (!request.Roster)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "ROSTER_NULL",
                    "MultiPartRosterConfig is null."));
            }
            else
            {
                var rosterIssues = MultiPartConfigValidator.ValidateRoster(request.Roster);
                for (int i = 0; i < rosterIssues.Count; i++)
                {
                    var ri = rosterIssues[i];
                    issues.Add(new MultiPartRigValidationIssue(ri.Severity, ri.Code, ri.Message));
                }

                if (request.Roster.Parts != null)
                {
                    for (int i = 0; i < request.Roster.Parts.Count; i++)
                    {
                        var part = request.Roster.Parts[i];
                        if (part == null || string.IsNullOrWhiteSpace(part.SlotId)) continue;
                        rosterSlots[part.SlotId] = part;
                        if (!string.IsNullOrWhiteSpace(part.InitialAnchorId))
                            referencedRosterAnchors.Add(part.InitialAnchorId);
                        if (!string.IsNullOrWhiteSpace(part.HomeAnchorId))
                            referencedRosterAnchors.Add(part.HomeAnchorId);
                        if (part.RoleAnchors != null)
                        {
                            for (int r = 0; r < part.RoleAnchors.Count; r++)
                            {
                                if (!string.IsNullOrWhiteSpace(part.RoleAnchors[r].AnchorId))
                                    referencedRosterAnchors.Add(part.RoleAnchors[r].AnchorId);
                            }
                        }
                    }
                }

                if (request.Roster.InterruptRules != null)
                {
                    for (int i = 0; i < request.Roster.InterruptRules.Count; i++)
                    {
                        var rule = request.Roster.InterruptRules[i];
                        if (rule != null && !string.IsNullOrWhiteSpace(rule.TargetStateKey))
                            requiredInterruptKeys.Add(rule.TargetStateKey);
                    }
                }
            }

            HashSet<Transform> disallowedSplitSlots = null;
            if (request.DisallowedSplitSlotTransforms != null && request.DisallowedSplitSlotTransforms.Count > 0)
            {
                disallowedSplitSlots = new HashSet<Transform>();
                for (int i = 0; i < request.DisallowedSplitSlotTransforms.Count; i++)
                {
                    if (request.DisallowedSplitSlotTransforms[i])
                        disallowedSplitSlots.Add(request.DisallowedSplitSlotTransforms[i]);
                }
            }

            var boundSlots = new Dictionary<string, MultiPartRigSlotBinding>(StringComparer.Ordinal);
            if (request.PartBindings != null)
            {
                for (int i = 0; i < request.PartBindings.Count; i++)
                {
                    var binding = request.PartBindings[i];
                    if (binding == null || string.IsNullOrWhiteSpace(binding.SlotId))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "SLOT_EMPTY_BINDING",
                            $"PartBindings[{i}] has an empty SlotId."));
                        continue;
                    }

                    if (!boundSlots.TryAdd(binding.SlotId, binding))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "SLOT_DUPLICATE_BINDING",
                            $"Duplicate binding for SlotId '{binding.SlotId}'.",
                            binding.SlotId,
                            BuildHierarchyPath(binding.PartTransform, rootTf)));
                        continue;
                    }

                    if (!binding.PartTransform)
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "SLOT_MISSING_TRANSFORM",
                            $"Slot '{binding.SlotId}' has no Transform bound.",
                            binding.SlotId));
                        continue;
                    }

                    string partPath = BuildHierarchyPath(binding.PartTransform, rootTf);
                    if (rootTf && !binding.PartTransform.IsChildOf(rootTf))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Warning,
                            "SLOT_OUTSIDE_ROOT",
                            $"Slot '{binding.SlotId}' Transform '{partPath}' is outside rig root '{rootTf.name}'.",
                            binding.SlotId,
                            partPath));
                    }

                    if (rosterSlots.Count > 0 && !rosterSlots.ContainsKey(binding.SlotId))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Warning,
                            "SLOT_NOT_IN_ROSTER",
                            $"Slot '{binding.SlotId}' is bound on the rig but not declared in Roster '{request.Roster.RosterId}'.",
                            binding.SlotId,
                            partPath));
                    }

                    if (request.RequireCoreSlotOnRoot
                        && rootTf
                        && rosterSlots.TryGetValue(binding.SlotId, out var slotCfg)
                        && slotCfg.Role == PartRole.Core
                        && binding.PartTransform != rootTf)
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "CORE_SLOT_NOT_RIG_ROOT",
                            $"Core-role slot '{binding.SlotId}' binds child '{partPath}' instead of rig root '{rootTf.name}'; core entity motion must drive the unified entity root.",
                            binding.SlotId,
                            partPath));
                    }

                    if (disallowedSplitSlots != null
                        && rootTf
                        && binding.PartTransform != rootTf
                        && TargetsOrContainsDisallowedNode(binding.PartTransform, disallowedSplitSlots))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "SLOT_SPLITS_ENTITY_CORE",
                            $"Slot '{binding.SlotId}' binds or encloses disallowed internal entity node under '{partPath}' separately from rig root '{rootTf.name}'.",
                            binding.SlotId,
                            partPath));
                    }

                    ValidateSlotPhysics(binding, rootTf, request.IsRuntimeInstance, issues);
                }
            }

            if (request.StageRoot && rootTf)
            {
                string stagePath = BuildHierarchyPath(request.StageRoot, rootTf);
                bool splitsDisallowed = request.StageRoot == rootTf
                    || OverlapsDisallowedNode(request.StageRoot, disallowedSplitSlots);
                if (!splitsDisallowed)
                {
                    foreach (var kv in boundSlots)
                    {
                        if (rosterSlots.TryGetValue(kv.Key, out var cfg)
                            && cfg.Role == PartRole.Core
                            && kv.Value.PartTransform
                            && (kv.Value.PartTransform == request.StageRoot || kv.Value.PartTransform.IsChildOf(request.StageRoot)))
                        {
                            splitsDisallowed = true;
                            break;
                        }
                    }
                }

                if (splitsDisallowed)
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "STAGE_ROOT_SPLITS_ENTITY_CORE",
                        $"StageRoot '{stagePath}' equals, encloses, or descends from the rig root / primary entity core and would detach core components at runtime.",
                        nodePath: stagePath));
                }
            }

            foreach (var kv in rosterSlots)
            {
                if (!boundSlots.ContainsKey(kv.Key))
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "SLOT_MISSING_BINDING",
                        $"Roster slot '{kv.Key}' ({kv.Value.Role}) has no scene Transform binding.",
                        kv.Key));
                }
            }

            if (request.AnchorBindings != null)
            {
                var boundAnchors = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < request.AnchorBindings.Count; i++)
                {
                    var anchor = request.AnchorBindings[i];
                    if (string.IsNullOrWhiteSpace(anchor.AnchorId))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "ANCHOR_EMPTY_ID",
                            $"AnchorBindings[{i}] has an empty AnchorId."));
                        continue;
                    }

                    if (!boundAnchors.Add(anchor.AnchorId))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "ANCHOR_DUPLICATE_ID",
                            $"Duplicate AnchorId '{anchor.AnchorId}'.",
                            nodePath: BuildHierarchyPath(anchor.AnchorTransform, rootTf)));
                    }

                    bool hasFollow = !string.IsNullOrWhiteSpace(anchor.FollowPartSlotId);
                    if (!anchor.AnchorTransform && !hasFollow)
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "ANCHOR_MISSING_SOURCE",
                            $"Anchor '{anchor.AnchorId}' has neither a Transform nor a FollowPartSlotId."));
                    }

                    if (hasFollow && !boundSlots.ContainsKey(anchor.FollowPartSlotId))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "ANCHOR_UNKNOWN_FOLLOW_SLOT",
                            $"Anchor '{anchor.AnchorId}' follows unknown SlotId '{anchor.FollowPartSlotId}'.",
                            anchor.FollowPartSlotId));
                    }
                }

                foreach (string anchorId in referencedRosterAnchors)
                {
                    if (!boundAnchors.Contains(anchorId))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "ROSTER_ANCHOR_UNBOUND",
                            $"Anchor '{anchorId}' referenced by Roster is missing from AnchorBindings."));
                    }
                }
            }

            if (request.BoundInterruptStateKeys != null)
            {
                var boundKeys = new HashSet<string>(request.BoundInterruptStateKeys, StringComparer.Ordinal);
                foreach (string key in requiredInterruptKeys)
                {
                    if (!boundKeys.Contains(key))
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "INTERRUPT_STATE_UNBOUND",
                            $"Roster interrupt TargetStateKey '{key}' is not bound on the rig."));
                    }
                }
            }

            return issues;
        }

        private static void ValidateSlotPhysics(
            MultiPartRigSlotBinding binding,
            Transform rootTf,
            bool isRuntimeInstance,
            List<MultiPartRigValidationIssue> issues)
        {
            Transform partTf = binding.PartTransform;
            string partPath = BuildHierarchyPath(partTf, rootTf);

            if ((binding.Capabilities & PartPhysicsCapability.IndependentMotion) != 0)
            {
                if (!partTf.TryGetComponent<Rigidbody2D>(out var partRb))
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "PART_MISSING_INDEPENDENT_RB2D",
                        $"Independently moving slot '{binding.SlotId}' must have its own Rigidbody2D.",
                        binding.SlotId,
                        partPath));
                }
                else
                {
                    if (!partRb.simulated)
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "PART_INDEPENDENT_RB2D_UNSIMULATED",
                            $"Independently moving slot '{binding.SlotId}' Rigidbody2D has simulated=false.",
                            binding.SlotId,
                            partPath,
                            partPath));
                    }
                    if (partRb.bodyType == RigidbodyType2D.Static)
                    {
                        issues.Add(new MultiPartRigValidationIssue(
                            MultiPartValidationSeverity.Error,
                            "PART_INDEPENDENT_RB2D_STATIC",
                            $"Independently moving slot '{binding.SlotId}' Rigidbody2D cannot be BodyType.Static.",
                            binding.SlotId,
                            partPath,
                            partPath));
                    }
                }
            }

            bool requiresCollider = (binding.Capabilities & (
                PartPhysicsCapability.Damageable |
                PartPhysicsCapability.AttackTrigger |
                PartPhysicsCapability.SolidPlatform)) != 0;

            bool requireSolid = (binding.Capabilities & PartPhysicsCapability.SolidPlatform) != 0;
            bool requireTrigger = (binding.Capabilities & PartPhysicsCapability.AttackTrigger) != 0;

            IReadOnlyList<MultiPartColliderDescriptor> descriptors = binding.Colliders;
            if (descriptors == null || descriptors.Count == 0)
            {
                if (!requiresCollider)
                    return;

                var discovered = partTf.GetComponentsInChildren<Collider2D>(includeInactive: true);
                if (discovered == null || discovered.Length == 0)
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "PART_MISSING_COLLIDERS",
                        $"Slot '{binding.SlotId}' declares physics capability ({binding.Capabilities}) but has no Collider2D descriptors or child Collider2Ds.",
                        binding.SlotId,
                        partPath));
                    return;
                }

                var autoDescriptors = new List<MultiPartColliderDescriptor>(discovered.Length);
                bool allowDisabledTrigger = requireTrigger
                    && (binding.Capabilities & PartPhysicsCapability.Damageable) == 0;
                for (int i = 0; i < discovered.Length; i++)
                {
                    var col = discovered[i];
                    if (!col) continue;
                    autoDescriptors.Add(new MultiPartColliderDescriptor(
                        col.transform,
                        col,
                        createdAtRuntime: false,
                        disabledByDefault: allowDisabledTrigger && col.isTrigger && !col.enabled,
                        requireNonTrigger: false,
                        hasValidAuthoredSize: true,
                        purpose: col.GetType().Name,
                        requireTrigger: false));
                }

                if (autoDescriptors.Count == 0)
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "PART_MISSING_COLLIDERS",
                        $"Slot '{binding.SlotId}' declares physics capability ({binding.Capabilities}) but has no valid child Collider2Ds.",
                        binding.SlotId,
                        partPath));
                    return;
                }

                descriptors = autoDescriptors;
            }

            bool foundSolid = false;
            bool foundTrigger = false;
            for (int i = 0; i < descriptors.Count; i++)
            {
                var desc = descriptors[i];
                ValidateColliderDescriptor(binding.SlotId, desc, rootTf, isRuntimeInstance, issues);

                if (desc.RequireNonTrigger && desc.RequireTrigger)
                    continue;

                if (desc.Collider)
                {
                    if (desc.Collider.isTrigger) foundTrigger = true;
                    else foundSolid = true;
                }
                else if (desc.CreatedAtRuntime && !isRuntimeInstance)
                {
                    if (desc.RequireNonTrigger) foundSolid = true;
                    if (desc.RequireTrigger) foundTrigger = true;
                }
            }

            if (requireSolid && !foundSolid)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "PART_MISSING_SOLID_COLLIDER",
                    $"Slot '{binding.SlotId}' requires SolidPlatform capability but has no non-trigger Collider2D.",
                    binding.SlotId,
                    partPath));
            }

            if (requireTrigger && !foundTrigger)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "PART_MISSING_TRIGGER_COLLIDER",
                    $"Slot '{binding.SlotId}' requires AttackTrigger capability but has no trigger Collider2D (isTrigger=true).",
                    binding.SlotId,
                    partPath));
            }
        }

        internal static void ValidateColliderDescriptor(
            string slotId,
            MultiPartColliderDescriptor desc,
            Transform rootTf,
            bool isRuntimeInstance,
            List<MultiPartRigValidationIssue> issues)
        {
            Collider2D col = desc.Collider;
            string purpose = string.IsNullOrEmpty(desc.Purpose) ? "Collider2D" : desc.Purpose;

            if (col && desc.ColliderTransform && desc.ColliderTransform != col.transform)
            {
                string declaredPath = BuildHierarchyPath(desc.ColliderTransform, rootTf);
                string actualPath = BuildHierarchyPath(col.transform, rootTf);
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_TRANSFORM_MISMATCH",
                    $"{purpose} descriptor ColliderTransform '{declaredPath}' does not match Collider.transform '{actualPath}'.",
                    slotId,
                    actualPath));
            }

            // Always evaluate ownership and reachability from the actual Collider's Transform when present.
            Transform colTf = col ? col.transform : desc.ColliderTransform;
            string nodePath = BuildHierarchyPath(colTf, rootTf);

            if (!colTf)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_TRANSFORM_NULL",
                    $"{purpose} has no Transform.",
                    slotId));
                return;
            }

            if (!ValidateColliderReachability2D(colTf, out var owningRb, out var reachIssue, rootTf, slotId, purpose))
            {
                issues.Add(reachIssue);
            }

            string bodyPath = owningRb ? BuildHierarchyPath(owningRb.transform, rootTf) : string.Empty;

            if (desc.RequireNonTrigger && desc.RequireTrigger)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_CONFLICTING_TRIGGER_REQUIREMENTS",
                    $"{purpose} cannot simultaneously require both RequireNonTrigger and RequireTrigger.",
                    slotId,
                    nodePath,
                    bodyPath));
            }

            if (isRuntimeInstance && !desc.DisabledByDefault && !colTf.gameObject.activeInHierarchy)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_INACTIVE_IN_HIERARCHY",
                    $"{purpose} GameObject is inactive in hierarchy at runtime; Physics2D will not detect it.",
                    slotId,
                    nodePath,
                    bodyPath));
            }

            if (!col)
            {
                if (!desc.HasValidAuthoredSize)
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "COLLIDER_ZERO_SIZE",
                        $"{purpose} has non-positive or non-finite authored collider size.",
                        slotId,
                        nodePath,
                        bodyPath));
                }

                if (!desc.CreatedAtRuntime || isRuntimeInstance)
                {
                    issues.Add(new MultiPartRigValidationIssue(
                        MultiPartValidationSeverity.Error,
                        "COLLIDER_MISSING",
                        $"{purpose} is missing an actual Collider2D component{(isRuntimeInstance ? " at runtime" : string.Empty)}.",
                        slotId,
                        nodePath,
                        bodyPath));
                }
                return;
            }

            if (!desc.HasValidAuthoredSize || !HasPositiveColliderSize(col))
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_ZERO_SIZE",
                    $"{purpose} Collider2D '{col.GetType().Name}' has non-positive or non-finite dimensions.",
                    slotId,
                    nodePath,
                    bodyPath));
            }

            if (!col.enabled && !desc.DisabledByDefault)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_DISABLED",
                    $"{purpose} Collider2D is disabled.",
                    slotId,
                    nodePath,
                    bodyPath));
            }

            if (desc.RequireNonTrigger && col.isTrigger)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_UNEXPECTED_TRIGGER",
                    $"{purpose} requires a solid non-trigger Collider2D, but isTrigger=true.",
                    slotId,
                    nodePath,
                    bodyPath));
            }

            if (desc.RequireTrigger && !col.isTrigger)
            {
                issues.Add(new MultiPartRigValidationIssue(
                    MultiPartValidationSeverity.Error,
                    "COLLIDER_EXPECTED_TRIGGER",
                    $"{purpose} requires a trigger Collider2D, but isTrigger=false.",
                    slotId,
                    nodePath,
                    bodyPath));
            }
        }

        private static bool TargetsOrContainsDisallowedNode(Transform candidate, HashSet<Transform> disallowed)
        {
            if (!candidate || disallowed == null || disallowed.Count == 0)
                return false;
            foreach (Transform forbidden in disallowed)
            {
                if (forbidden && (candidate == forbidden || forbidden.IsChildOf(candidate)))
                    return true;
            }
            return false;
        }

        private static bool OverlapsDisallowedNode(Transform candidate, HashSet<Transform> disallowed)
        {
            if (!candidate || disallowed == null || disallowed.Count == 0)
                return false;
            foreach (Transform forbidden in disallowed)
            {
                if (forbidden && (candidate == forbidden || forbidden.IsChildOf(candidate) || candidate.IsChildOf(forbidden)))
                    return true;
            }
            return false;
        }

        public static bool HasValidSize2D(Vector2 size) => IsPositiveFinite(size.x) && IsPositiveFinite(size.y);

        private static bool IsPositiveFinite(float value) => float.IsFinite(value) && value > 0f;

        internal static bool HasPositiveColliderSize(Collider2D col)
        {
            if (col is BoxCollider2D box)
                return HasValidSize2D(box.size);
            if (col is CircleCollider2D circle)
                return IsPositiveFinite(circle.radius);
            if (col is CapsuleCollider2D capsule)
                return HasValidSize2D(capsule.size);
            if (col is PolygonCollider2D poly)
                return HasPositivePolygonArea(poly);
            if (col is EdgeCollider2D edge)
                return HasPositiveEdgeLength(edge);
            return true;
        }

        private static bool HasPositivePolygonArea(PolygonCollider2D poly)
        {
            const double minArea = 1e-6;
            int pathCount = poly.pathCount;
            if (pathCount <= 0) return false;
            for (int p = 0; p < pathCount; p++)
            {
                Vector2[] pts = poly.GetPath(p);
                if (pts == null || pts.Length < 3) continue;
                bool allFinite = true;
                double twiceArea = 0d;
                for (int i = 0; i < pts.Length; i++)
                {
                    Vector2 a = pts[i];
                    Vector2 b = pts[(i + 1) % pts.Length];
                    if (!float.IsFinite(a.x) || !float.IsFinite(a.y))
                    {
                        allFinite = false;
                        break;
                    }
                    twiceArea += (double)a.x * b.y - (double)b.x * a.y;
                }
                if (allFinite && Math.Abs(twiceArea) * 0.5d > minArea)
                    return true;
            }
            return false;
        }

        private static bool HasPositiveEdgeLength(EdgeCollider2D edge)
        {
            const double minSegLenSq = 1e-8;
            Vector2[] pts = edge.points;
            if (pts == null || pts.Length < 2) return false;
            for (int i = 0; i < pts.Length; i++)
            {
                if (!float.IsFinite(pts[i].x) || !float.IsFinite(pts[i].y))
                    return false;
            }
            for (int i = 0; i < pts.Length - 1; i++)
            {
                double dx = (double)pts[i + 1].x - pts[i].x;
                double dy = (double)pts[i + 1].y - pts[i].y;
                if (dx * dx + dy * dy > minSegLenSq)
                    return true;
            }
            return false;
        }
    }
}
