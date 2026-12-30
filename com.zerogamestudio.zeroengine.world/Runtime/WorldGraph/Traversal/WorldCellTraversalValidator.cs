using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.World.WorldGraph.Traversal
{
    public enum WorldCellTraversalValidationCode
    {
        NullDefinition = 0, MissingCellId = 1, InvalidLocalBounds = 2, InvalidRecoveryHeight = 3,
        NullBoundary = 4, MissingBoundaryId = 5, DuplicateBoundaryId = 6, InvalidBoundaryBounds = 7,
        MissingBoundaryTargetCell = 8, NullAnchor = 9, MissingAnchorId = 10, DuplicateAnchorId = 11,
        AnchorOutsideBounds = 12, MissingSpawnAnchor = 13, MissingRecoveryAnchor = 14, ExitOverlapsSolid = 15
    }

    public readonly struct WorldCellTraversalValidationIssue
    {
        public WorldCellTraversalValidationIssue(WorldCellTraversalValidationCode code, string message, bool isBlocking = true)
        {
            Code = code; Message = message ?? string.Empty; IsBlocking = isBlocking;
        }
        public WorldCellTraversalValidationCode Code { get; }
        public string Message { get; }
        public bool IsBlocking { get; }
    }

    public static class WorldCellTraversalValidator
    {
        public static IReadOnlyList<WorldCellTraversalValidationIssue> Validate(WorldCellTraversalDefinition def)
        {
            var issues = new List<WorldCellTraversalValidationIssue>();
            if (def == null) { issues.Add(new(WorldCellTraversalValidationCode.NullDefinition, "Traversal definition is null.")); return issues; }
            if (string.IsNullOrWhiteSpace(def.CellId)) issues.Add(new(WorldCellTraversalValidationCode.MissingCellId, "Traversal definition has no stable cell id."));
            if (!HasPositiveSize(def.LocalBounds)) issues.Add(new(WorldCellTraversalValidationCode.InvalidLocalBounds, $"Traversal bounds for '{def.CellId}' must have positive size."));
            if (!float.IsFinite(def.RecoveryHeight)) issues.Add(new(WorldCellTraversalValidationCode.InvalidRecoveryHeight, $"Recovery height for '{def.CellId}' must be finite."));
            ValidateBoundaries(def, issues);
            ValidateAnchors(def, issues);
            ValidateExitOverlaps(def, issues);
            return issues;
        }

        private static void ValidateBoundaries(WorldCellTraversalDefinition def, List<WorldCellTraversalValidationIssue> issues)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in def.Boundaries)
            {
                if (b == null) { issues.Add(new(WorldCellTraversalValidationCode.NullBoundary, $"Traversal '{def.CellId}' contains a null boundary.")); continue; }
                if (string.IsNullOrWhiteSpace(b.BoundaryId)) issues.Add(new(WorldCellTraversalValidationCode.MissingBoundaryId, $"Traversal '{def.CellId}' contains a boundary without an id."));
                else if (!ids.Add(b.BoundaryId)) issues.Add(new(WorldCellTraversalValidationCode.DuplicateBoundaryId, $"Traversal '{def.CellId}' contains duplicate boundary '{b.BoundaryId}'."));
                if (!HasPositiveSize(b.LocalBounds)) issues.Add(new(WorldCellTraversalValidationCode.InvalidBoundaryBounds, $"Boundary '{b.BoundaryId}' must have positive size."));
                if ((b.Kind == WorldTraversalBoundaryKind.Portal || b.Kind == WorldTraversalBoundaryKind.Streaming) && string.IsNullOrWhiteSpace(b.TargetCellId))
                    issues.Add(new(WorldCellTraversalValidationCode.MissingBoundaryTargetCell, $"Boundary '{b.BoundaryId}' requires a target cell id."));
            }
        }

        private static void ValidateAnchors(WorldCellTraversalDefinition def, List<WorldCellTraversalValidationIssue> issues)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            bool hasSpawn = false, hasRecovery = false;
            foreach (var a in def.Anchors)
            {
                if (a == null) { issues.Add(new(WorldCellTraversalValidationCode.NullAnchor, $"Traversal '{def.CellId}' contains a null anchor.")); continue; }
                if (string.IsNullOrWhiteSpace(a.AnchorId)) issues.Add(new(WorldCellTraversalValidationCode.MissingAnchorId, $"Traversal '{def.CellId}' contains an anchor without an id."));
                else if (!ids.Add(a.AnchorId)) issues.Add(new(WorldCellTraversalValidationCode.DuplicateAnchorId, $"Traversal '{def.CellId}' contains duplicate anchor '{a.AnchorId}'."));
                if (!ContainsXZ(def.LocalBounds, a.LocalPosition)) issues.Add(new(WorldCellTraversalValidationCode.AnchorOutsideBounds, $"Anchor '{a.AnchorId}' is outside traversal bounds."));
                hasSpawn |= a.Kind == WorldTraversalAnchorKind.Spawn;
                hasRecovery |= a.Kind == WorldTraversalAnchorKind.Recovery;
            }
            if (!hasSpawn) issues.Add(new(WorldCellTraversalValidationCode.MissingSpawnAnchor, $"Traversal '{def.CellId}' requires a spawn anchor."));
            if (!hasRecovery) issues.Add(new(WorldCellTraversalValidationCode.MissingRecoveryAnchor, $"Traversal '{def.CellId}' requires a recovery anchor."));
        }

        private static void ValidateExitOverlaps(WorldCellTraversalDefinition def, List<WorldCellTraversalValidationIssue> issues)
        {
            foreach (var exit in def.Boundaries)
            {
                if (exit == null || (exit.Kind != WorldTraversalBoundaryKind.Portal && exit.Kind != WorldTraversalBoundaryKind.Streaming)) continue;
                foreach (var solid in def.Boundaries)
                    if (solid != null && solid.Kind == WorldTraversalBoundaryKind.Solid && exit.LocalBounds.Intersects(solid.LocalBounds))
                        issues.Add(new(WorldCellTraversalValidationCode.ExitOverlapsSolid, $"Exit '{exit.BoundaryId}' overlaps solid boundary '{solid.BoundaryId}'."));
            }
        }

        private static bool ContainsXZ(Bounds b, Vector3 p) => p.x >= b.min.x && p.x <= b.max.x && p.z >= b.min.z && p.z <= b.max.z;
        private static bool HasPositiveSize(Bounds b) =>
            float.IsFinite(b.center.x) && float.IsFinite(b.center.y) && float.IsFinite(b.center.z)
            && float.IsFinite(b.size.x) && float.IsFinite(b.size.y) && float.IsFinite(b.size.z)
            && b.size.x > 0f && b.size.y > 0f && b.size.z > 0f;
    }
}
