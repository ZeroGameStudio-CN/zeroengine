using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.UI.NodeGraph
{
    /// <summary>Geometric silhouette used for node boundary intersection, SDF frames, and optical VFX.</summary>
    public enum NodeGraphShape
    {
        Rectangle = 0,
        Circle = 1,
        Diamond = 2,
        Hexagon = 3
    }

    /// <summary>Immutable presentation snapshot of a single graph node.</summary>
    public readonly struct NodeGraphNodeSnapshot
    {
        public static readonly Vector2 DefaultSize = new(90f, 90f);

        public string Id { get; }
        public Vector2 Position { get; }
        public Vector2 Size { get; }
        public NodeGraphShape Shape { get; }
        public float Scale { get; }
        public int Rank { get; }
        public int MaxRank { get; }
        public bool IsUnlocked { get; }
        public bool IsAffordable { get; }
        public bool ShowCompactRank { get; }
        public Color? RankFillOverride { get; }

        public bool IsInvested => Rank > 0;
        public bool IsMastered => MaxRank > 0 && Rank >= MaxRank;

        public NodeGraphNodeSnapshot(
            string id,
            Vector2 position,
            NodeGraphShape shape = NodeGraphShape.Circle,
            Vector2? size = null,
            float scale = 1f,
            int rank = 0,
            int maxRank = 1,
            bool isUnlocked = false,
            bool isAffordable = false,
            bool? showCompactRank = null,
            Color? rankFillOverride = null)
        {
            Id = id ?? string.Empty;
            Position = position;
            Size = Vector2.Max(size ?? DefaultSize, Vector2.one * 24f);
            Shape = shape;
            Scale = Mathf.Clamp(float.IsFinite(scale) ? scale : 1f, 0.25f, 3f);
            MaxRank = Mathf.Max(0, maxRank);
            Rank = MaxRank > 0 ? Mathf.Clamp(rank, 0, MaxRank) : Mathf.Max(0, rank);
            IsUnlocked = isUnlocked;
            IsAffordable = isAffordable;
            ShowCompactRank = showCompactRank ?? NodeGraphGeometry.UsesCompactRank(MaxRank);
            RankFillOverride = rankFillOverride;
        }
    }

    /// <summary>Directed or reciprocal dependency edge between two graph nodes.</summary>
    public readonly struct NodeGraphEdgeSnapshot
    {
        public string SourceId { get; }
        public string TargetId { get; }
        public bool Bidirectional { get; }
        public bool OutwardArc { get; }

        public NodeGraphEdgeSnapshot(string sourceId, string targetId, bool bidirectional = false, bool outwardArc = false)
        {
            SourceId = sourceId ?? string.Empty;
            TargetId = targetId ?? string.Empty;
            Bidirectional = bidirectional;
            OutwardArc = outwardArc;
        }
    }

    /// <summary>Semantic color palette for node-graph connections, rank arcs, reticles, and optical feedback.</summary>
    [Serializable]
    public struct NodeGraphPalette
    {
        public Color Locked;
        public Color Unaffordable;
        public Color Available;
        public Color Invested;
        public Color Mastered;
        public Color ConnectionLocked;
        public Color ConnectionAvailable;
        public Color ConnectionInvested;
        public Color WarmSignal;
        public Color MasterySignal;
        public Color ReachableSignal;
        public Color MissingPrereqSignal;
        public Color DarkCasing;
        public Color RankTrackEmpty;

        public static NodeGraphPalette Default => new()
        {
            Locked = new Color(0.36f, 0.47f, 0.55f, 1f),
            Unaffordable = new Color(0.28f, 0.60f, 0.66f, 1f),
            Available = new Color(0.32f, 0.92f, 0.84f, 1f),
            Invested = new Color(0.97f, 0.66f, 0.30f, 1f),
            Mastered = new Color(1.00f, 0.88f, 0.54f, 1f),
            ConnectionLocked = new Color(0.16f, 0.22f, 0.26f, 0.50f),
            ConnectionAvailable = new Color(0.55f, 0.76f, 0.81f, 0.90f),
            ConnectionInvested = new Color(0.83f, 0.63f, 0.27f, 0.90f),
            WarmSignal = new Color(1.00f, 0.90f, 0.67f, 0.98f),
            MasterySignal = new Color(1.00f, 0.92f, 0.66f, 0.96f),
            ReachableSignal = new Color(0.42f, 0.98f, 0.90f, 0.94f),
            MissingPrereqSignal = new Color(0.96f, 0.56f, 0.40f, 0.92f),
            DarkCasing = new Color(0.012f, 0.022f, 0.032f, 0.68f),
            RankTrackEmpty = new Color(0.30f, 0.44f, 0.52f, 0.86f)
        };
    }

    /// <summary>Rendering and feedback configuration for <see cref="NodeGraphConnectionsGraphic"/>.</summary>
    [Serializable]
    public struct NodeGraphVisualOptions
    {
        public float ConnectionWidth;
        public float ConnectionCurve;
        public float ConnectionArrowSize;
        public bool DisplayMode;
        public bool ConstellationMotion;
        public bool SuppressPurchaseArrival;
        public bool CompactLowerRankClearance;
        public ConnectionFlowPreset FlowPreset;

        public static NodeGraphVisualOptions Default => new()
        {
            ConnectionWidth = 1.6f,
            ConnectionCurve = 0f,
            ConnectionArrowSize = 5f,
            DisplayMode = true,
            ConstellationMotion = true,
            SuppressPurchaseArrival = false,
            CompactLowerRankClearance = true,
            FlowPreset = ConnectionFlowPreset.Progression
        };
    }

    /// <summary>Pure deterministic geometry helpers shared across node-graph viewport, edges, and VFX.</summary>
    public static class NodeGraphGeometry
    {
        public const int MaxCompactRankTicks = 8;

        public static bool UsesCompactRank(int maxRank) => maxRank > 1 && maxRank <= MaxCompactRankTicks;

        /// <summary>HLSL-style smoothstep returning [0, 1] as <paramref name="x"/> moves from <paramref name="edge0"/> to <paramref name="edge1"/>.</summary>
        public static float SmoothStep01(float edge0, float edge1, float x)
        {
            float span = edge1 - edge0;
            if (Mathf.Abs(span) < 1e-6f) return x >= edge1 ? 1f : 0f;
            float t = Mathf.Clamp01((x - edge0) / span);
            return t * t * (3f - 2f * t);
        }

        /// <summary>
        /// Computes ray distance from a node center to its outer silhouette boundary along <paramref name="direction"/>.
        /// Matches the SDF proportions produced by <see cref="NodeGraphSdfSprites"/>.
        /// </summary>
        public static float BoundaryDistance(NodeGraphShape shape, Vector2 size, float scale, Vector2 direction)
        {
            if (direction.sqrMagnitude <= 1e-10f) return 0f;
            Vector2 clampedSize = Vector2.Max(size, Vector2.one * 24f);
            float clampedScale = Mathf.Clamp(float.IsFinite(scale) ? scale : 1f, 0.25f, 3f);
            Vector2 half = clampedSize * (clampedScale * 0.5f);
            Vector2 p = new(direction.x / half.x, direction.y / half.y);
            float divisor = shape switch
            {
                NodeGraphShape.Circle => p.magnitude / 0.94f,
                NodeGraphShape.Diamond => (Mathf.Abs(p.x) + Mathf.Abs(p.y)) / 0.94f,
                NodeGraphShape.Hexagon => Mathf.Max(
                    Mathf.Abs(p.x),
                    Mathf.Max(
                        Mathf.Abs(p.x * 0.5f + p.y * 0.8660254f),
                        Mathf.Abs(p.x * 0.5f - p.y * 0.8660254f))) / 0.81f,
                _ => Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y)) / 0.94f
            };
            return divisor > 0.00001f ? 1f / divisor : 0f;
        }

        /// <summary>Computes a quadratic Bezier connection segment trimmed cleanly outside both endpoint boundaries.</summary>
        public static bool TryCurve(
            Vector2 from,
            NodeGraphShape fromShape,
            Vector2 fromSize,
            float fromScale,
            Vector2 to,
            NodeGraphShape toShape,
            Vector2 toSize,
            float toScale,
            float curve,
            out Vector2 start,
            out Vector2 control,
            out Vector2 tip,
            float fromClearance = 0f,
            float toClearance = 0f,
            bool outwardArc = false)
        {
            start = control = tip = Vector2.zero;
            Vector2 delta = to - from;
            if (!float.IsFinite(delta.x) || !float.IsFinite(delta.y) || !float.IsFinite(delta.sqrMagnitude) || delta.sqrMagnitude < 0.001f)
                return false;

            Vector2 direction = delta.normalized;
            Vector2 normal = new(-direction.y, direction.x);
            float cross = from.x * to.y - from.y * to.x;
            float sign = Mathf.Abs(cross) < 0.01f ? 0f : Mathf.Sign(cross);
            float bend = sign * Mathf.Min(outwardArc ? 84f : 22f, delta.magnitude * Mathf.Clamp(curve, 0f, 0.15f));
            if (outwardArc) bend = -bend;

            control = (from + to) * 0.5f + normal * bend;
            Vector2 begin = (control - from).normalized;
            Vector2 end = (to - control).normalized;
            float first = BoundaryDistance(fromShape, fromSize, fromScale, begin) + 5f + Mathf.Max(0f, fromClearance);
            float last = BoundaryDistance(toShape, toSize, toScale, -end) + 5f + Mathf.Max(0f, toClearance);
            if (!float.IsFinite(first + last) || first + last + 2f >= delta.magnitude)
                return false;

            start = from + begin * first;
            tip = to - end * last;
            control = (start + tip) * 0.5f + normal * bend;
            return true;
        }

        /// <summary>Computes the axis-aligned bounding box covering every node snapshot and optional framing rectangle.</summary>
        public static Rect ComputeBounds(IReadOnlyList<NodeGraphNodeSnapshot> nodes, Rect? extraFrame = null)
        {
            bool hasBounds = false;
            Vector2 min = Vector2.zero;
            Vector2 max = Vector2.zero;
            if (nodes != null)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    var node = nodes[i];
                    Vector2 half = node.Size * (node.Scale * 0.5f);
                    Vector2 nodeMin = node.Position - half;
                    Vector2 nodeMax = node.Position + half;
                    if (!hasBounds)
                    {
                        min = nodeMin;
                        max = nodeMax;
                        hasBounds = true;
                    }
                    else
                    {
                        min = Vector2.Min(min, nodeMin);
                        max = Vector2.Max(max, nodeMax);
                    }
                }
            }

            if (extraFrame is Rect frame)
            {
                if (!hasBounds)
                {
                    min = frame.min;
                    max = frame.max;
                    hasBounds = true;
                }
                else
                {
                    min = Vector2.Min(min, frame.min);
                    max = Vector2.Max(max, frame.max);
                }
            }

            return hasBounds ? Rect.MinMaxRect(min.x, min.y, max.x, max.y) : new Rect(-50f, -50f, 100f, 100f);
        }

        internal static bool IsReciprocalSource(string sourceId, string targetId, int sourceRank, int targetRank)
        {
            if ((sourceRank > 0) != (targetRank > 0)) return sourceRank > 0;
            return string.CompareOrdinal(sourceId, targetId) < 0;
        }
    }
}
