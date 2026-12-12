using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.NodeGraph
{
    /// <summary>
    /// Zero-allocation foreground HD optical VFX overlay rendered above graph nodes in viewport space.
    /// Combines counter-rotating precision vernier arcs, inscribed geometric star seals,
    /// cardinal optical needle flares, spiraling orbital comet shards, twin-arc child awakening,
    /// and reverse-aperture undo contraction.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class NodeGraphOpticalClickVfx : MaskableGraphic
    {
        private enum EventKind
        {
            Upgrade,
            Undo,
            ChildAwaken
        }

        private struct VfxEvent
        {
            public EventKind Kind;
            public Vector2 Position;
            public NodeGraphShape Shape;
            public Vector2 Size;
            public float Scale;
            public bool Mastered;
            public float Age;
            public float Duration;
            public int Seed;
        }

        private const int MaxActiveEvents = 24;

        private static readonly Color JadeBright = new(0.44f, 1.00f, 0.90f, 1f);
        private static readonly Color GoldBright = new(1.00f, 0.88f, 0.56f, 1f);
        private static readonly Color CoreWhite = new(0.98f, 1.00f, 0.99f, 1f);
        private static readonly Color UndoCool = new(0.58f, 0.78f, 0.92f, 1f);
        private static readonly Color UndoAmber = new(0.90f, 0.64f, 0.44f, 1f);

        private readonly List<VfxEvent> activeEvents = new(MaxActiveEvents);
        private int seedCounter = 17;

        /// <summary>Optional clock provider returning unscaled delta time in seconds. Defaults to <see cref="Time.unscaledDeltaTime"/>.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        public int ActiveEventCount => activeEvents.Count;

        public static NodeGraphOpticalClickVfx Attach(RectTransform viewport, string objectName = "NodeGraphOpticalClickVfx")
        {
            var go = new GameObject(objectName, typeof(RectTransform), typeof(CanvasRenderer), typeof(NodeGraphOpticalClickVfx))
            {
                layer = viewport.gameObject.layer
            };
            var overlay = go.GetComponent<NodeGraphOpticalClickVfx>();
            var rt = overlay.rectTransform;
            rt.SetParent(viewport, false);
            rt.SetAsLastSibling();
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            // Non-zero bounds prevent RectMask2D from culling dynamic foreground vertices.
            rt.sizeDelta = new Vector2(4000f, 4000f);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = Vector3.one;

            overlay.raycastTarget = false;
            overlay.color = Color.white;
            overlay.material = null;
            return overlay;
        }

        public void SetView(Vector2 pan, float effectiveZoom)
        {
            rectTransform.localScale = Vector3.one * effectiveZoom;
            rectTransform.anchoredPosition = pan;
        }

        public void TriggerUpgrade(Vector2 position, NodeGraphShape shape, Vector2 size, float scale, bool mastered)
        {
            PushEvent(new VfxEvent
            {
                Kind = EventKind.Upgrade,
                Position = position,
                Shape = shape,
                Size = Vector2.Max(size, Vector2.one * 24f),
                Scale = Mathf.Clamp(scale, 0.35f, 2.5f),
                Mastered = mastered,
                Age = 0f,
                Duration = mastered ? 0.64f : 0.56f,
                Seed = ++seedCounter
            });
        }

        public void TriggerUndo(Vector2 position, NodeGraphShape shape, Vector2 size, float scale)
        {
            PushEvent(new VfxEvent
            {
                Kind = EventKind.Undo,
                Position = position,
                Shape = shape,
                Size = Vector2.Max(size, Vector2.one * 24f),
                Scale = Mathf.Clamp(scale, 0.35f, 2.5f),
                Mastered = false,
                Age = 0f,
                Duration = 0.36f,
                Seed = ++seedCounter
            });
        }

        public void TriggerChildAwaken(Vector2 position, NodeGraphShape shape, Vector2 size, float scale, float delay = 0.40f)
        {
            PushEvent(new VfxEvent
            {
                Kind = EventKind.ChildAwaken,
                Position = position,
                Shape = shape,
                Size = Vector2.Max(size, Vector2.one * 24f),
                Scale = Mathf.Clamp(scale, 0.35f, 2.5f),
                Mastered = false,
                Age = -Mathf.Max(0f, delay),
                Duration = 0.42f,
                Seed = ++seedCounter
            });
        }

        public void ClearAll()
        {
            if (activeEvents.Count == 0) return;
            activeEvents.Clear();
            SetVerticesDirty();
        }

        /// <summary>Populates <paramref name="vh"/> directly for deterministic inspection and unit tests.</summary>
        public void PopulateMesh(VertexHelper vh) => OnPopulateMesh(vh);

        public void Advance(float deltaTime)
        {
            if (activeEvents.Count == 0) return;
            float dt = Mathf.Min(deltaTime, 0.05f);
            if (!float.IsFinite(dt) || dt <= 0f) return;

            for (int i = activeEvents.Count - 1; i >= 0; i--)
            {
                var e = activeEvents[i];
                e.Age += dt;
                if (e.Age >= e.Duration) activeEvents.RemoveAt(i);
                else activeEvents[i] = e;
            }
            SetVerticesDirty();
        }

        private void PushEvent(VfxEvent evt)
        {
            if (activeEvents.Count >= MaxActiveEvents) activeEvents.RemoveAt(0);
            activeEvents.Add(evt);
            SetVerticesDirty();
        }

        private void Update()
        {
            if (activeEvents.Count == 0) return;
            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;
            Advance(dt);
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (activeEvents.Count == 0) return;

            for (int i = 0; i < activeEvents.Count; i++)
            {
                var e = activeEvents[i];
                if (e.Age < 0f || e.Age >= e.Duration) continue;
                float t = Mathf.Clamp01(e.Age / e.Duration);
                switch (e.Kind)
                {
                    case EventKind.Upgrade:
                        DrawUpgrade(vh, e, t);
                        break;
                    case EventKind.Undo:
                        DrawUndo(vh, e, t);
                        break;
                    case EventKind.ChildAwaken:
                        DrawChildAwaken(vh, e, t);
                        break;
                }
            }
        }

        private static void DrawUpgrade(VertexHelper vh, in VfxEvent e, float t)
        {
            bool isHex = e.Shape == NodeGraphShape.Hexagon;
            float ease = 1f - Mathf.Pow(1f - t, 2.65f);

            // 1. Instant specular conformal rim ignition (0..0.22)
            if (t < 0.22f)
            {
                float ft = t / 0.22f;
                Color rimCol = Color.Lerp(CoreWhite, e.Mastered ? GoldBright : JadeBright, ft * 0.55f);
                rimCol.a = (1f - ft) * (1f - ft) * 0.94f;
                AddConformalRing(vh, e.Position, e.Shape, e.Size, e.Scale, 2f * e.Scale, 2.8f * e.Scale, rimCol, 40);
            }

            // 2. Inscribed geometric star seal: hexagram on Hex nodes, octagram on Circle/Diamond/Rect (0..0.52)
            if (t < 0.52f)
            {
                float st = t / 0.52f;
                float sEase = 1f - Mathf.Pow(1f - st, 2.5f);
                float baseR = NodeGraphGeometry.BoundaryDistance(e.Shape, e.Size, e.Scale, Vector2.up);
                float sealR = baseR * Mathf.Lerp(1.03f, e.Mastered ? 1.44f : 1.35f, sEase);
                float rotRad = Mathf.Lerp(0f, 15f, sEase) * Mathf.Deg2Rad;
                Color sealCol = Color.Lerp(CoreWhite, e.Mastered ? GoldBright : JadeBright, st * 0.65f);
                sealCol.a = (1f - NodeGraphGeometry.SmoothStep01(0.28f, 1f, st)) * (e.Mastered ? 0.80f : 0.64f);
                float stroke = (e.Mastered ? 1.85f : 1.45f) * e.Scale * (1f - st * 0.35f);

                if (isHex)
                {
                    AddPolygonOutline(vh, e.Position, sealR, 3, rotRad + Mathf.PI * 0.5f, stroke, sealCol);
                    AddPolygonOutline(vh, e.Position, sealR, 3, rotRad - Mathf.PI * 0.5f, stroke, sealCol);
                }
                else
                {
                    AddPolygonOutline(vh, e.Position, sealR, 4, rotRad, stroke, sealCol);
                    AddPolygonOutline(vh, e.Position, sealR, 4, rotRad + Mathf.PI * 0.25f, stroke, sealCol);
                }
            }

            // 3. Dual counter-rotating precision vernier arcs: inner +24 deg, outer -20 deg
            float innerOutset = Mathf.Lerp(5f, e.Mastered ? 40f : 31f, ease) * e.Scale;
            float innerRot = Mathf.Lerp(0f, 24f, ease);
            Color innerCol = e.Mastered ? GoldBright : JadeBright;
            innerCol.a = (1f - NodeGraphGeometry.SmoothStep01(0.36f, 1f, t)) * 0.92f;
            for (int k = 0; k < 3; k++)
            {
                float startDeg = k * 120f + 16f + innerRot;
                float spanDeg = Mathf.Lerp(62f, 40f, t);
                AddConformalArc(vh, e.Position, e.Shape, e.Size, e.Scale, startDeg, startDeg + spanDeg, innerOutset,
                    (e.Mastered ? 2.4f : 2.0f) * e.Scale, innerCol, 14);
                AddRadialTick(vh, e.Position, e.Shape, e.Size, e.Scale, startDeg, innerOutset - 2.8f * e.Scale,
                    innerOutset + 4.2f * e.Scale, 1.4f * e.Scale, innerCol);
            }

            float outerOutset = Mathf.Lerp(10f, e.Mastered ? 64f : 48f, ease) * e.Scale;
            float outerRot = Mathf.Lerp(0f, -20f, ease);
            Color outerCol = e.Mastered ? CoreWhite : GoldBright;
            outerCol.a = (1f - NodeGraphGeometry.SmoothStep01(0.26f, 0.94f, t)) * 0.56f;
            for (int k = 0; k < 3; k++)
            {
                float startDeg = k * 120f + 78f + outerRot;
                AddConformalArc(vh, e.Position, e.Shape, e.Size, e.Scale, startDeg, startDeg + 36f, outerOutset,
                    1.15f * e.Scale, outerCol, 10);
            }

            // 4. Razor-sharp cardinal optical needle flares (4 normal / 6 mastery)
            if (t < 0.68f)
            {
                float nt = t / 0.68f;
                float flareEnv = Mathf.Sin(nt * Mathf.PI);
                int rays = e.Mastered ? 6 : 4;
                float baseAngle = e.Mastered ? 30f : 45f;
                for (int r = 0; r < rays; r++)
                {
                    float rad = (baseAngle + r * (360f / rays)) * Mathf.Deg2Rad;
                    var dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                    float rimR = NodeGraphGeometry.BoundaryDistance(e.Shape, e.Size, e.Scale, dir);
                    Vector2 pt = e.Position + dir * (rimR + Mathf.Lerp(8f, e.Mastered ? 44f : 32f, ease) * e.Scale);
                    Color flareCol = r % 2 == 0 ? CoreWhite : (e.Mastered ? GoldBright : JadeBright);
                    flareCol.a = flareEnv * 0.94f;
                    AddOpticalFlare(vh, pt, flareEnv * (e.Mastered ? 15f : 11.5f) * e.Scale, 0.14f, flareCol);
                }
            }

            // 5. Spiraling orbital comet shards with luminous tapered tails (5 normal / 8 mastery)
            int comets = e.Mastered ? 8 : 5;
            float swirlTotal = 40f * Mathf.Deg2Rad;
            float cometFade = 1f - NodeGraphGeometry.SmoothStep01(0.42f, 1f, t);
            for (int i = 0; i < comets; i++)
            {
                float h = Hash01(e.Seed * 83 + i * 23);
                float baseAng = (i / (float)comets) * Mathf.PI * 2f + h * 0.28f;
                var initDir = new Vector2(Mathf.Cos(baseAng), Mathf.Sin(baseAng));
                float startR = NodeGraphGeometry.BoundaryDistance(e.Shape, e.Size, e.Scale, initDir) + 3f;
                float reach = (e.Mastered ? 90f : 70f) * (0.86f + 0.28f * h) * e.Scale;

                Color headCol = i % 2 == 0 ? (e.Mastered ? GoldBright : JadeBright) : (e.Mastered ? CoreWhite : GoldBright);
                headCol.a = cometFade * 0.92f;

                const int tailSegments = 5;
                Vector2 prev = Vector2.zero;
                for (int s = 0; s <= tailSegments; s++)
                {
                    float back = s / (float)tailSegments;
                    float sampleT = Mathf.Max(0f, t - back * 0.15f);
                    float sampleEase = 1f - Mathf.Pow(1f - sampleT, 2.4f);
                    float ang = baseAng + sampleEase * swirlTotal;
                    float r = startR + reach * sampleEase;
                    Vector2 pt = e.Position + new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * r;
                    if (s > 0)
                    {
                        Color segCol = headCol;
                        segCol.a = cometFade * (1f - back) * 0.64f;
                        AddLine(vh, prev, pt, (2.0f * (1f - back * 0.75f)) * e.Scale, segCol);
                    }
                    else
                    {
                        Color core = CoreWhite;
                        core.a = headCol.a;
                        AddDiamond(vh, pt, (3.2f * (0.55f + 0.45f * cometFade)) * e.Scale, core);
                        AddOpticalFlare(vh, pt, (5.8f * cometFade) * e.Scale, 0.20f, headCol);
                    }
                    prev = pt;
                }
            }
        }

        private static void DrawUndo(VertexHelper vh, in VfxEvent e, float t)
        {
            bool isHex = e.Shape == NodeGraphShape.Hexagon;
            float easeIn = t * t;
            float env = Mathf.Sin(t * Mathf.PI);
            Color col = Color.Lerp(UndoCool, UndoAmber, t * 0.55f);

            float outset = Mathf.Lerp(38f, 3f, easeIn) * e.Scale;
            float rot = Mathf.Lerp(0f, -26f, t);
            col.a = env * 0.88f;
            for (int k = 0; k < 3; k++)
            {
                float startDeg = k * 120f + 22f + rot;
                AddConformalArc(vh, e.Position, e.Shape, e.Size, e.Scale, startDeg, startDeg + 54f, outset, 1.85f * e.Scale, col, 12);
            }

            float baseR = NodeGraphGeometry.BoundaryDistance(e.Shape, e.Size, e.Scale, Vector2.up);
            float sealR = baseR * Mathf.Lerp(1.30f, 0.94f, easeIn);
            float rotRad = Mathf.Lerp(0f, -20f, t) * Mathf.Deg2Rad;
            Color sealCol = col;
            sealCol.a = env * 0.52f;
            int sides = isHex ? 3 : 4;
            AddPolygonOutline(vh, e.Position, sealR, sides, rotRad, 1.35f * e.Scale, sealCol);
            AddPolygonOutline(vh, e.Position, sealR, sides, rotRad + (isHex ? Mathf.PI : Mathf.PI * 0.25f), 1.35f * e.Scale, sealCol);
        }

        private static void DrawChildAwaken(VertexHelper vh, in VfxEvent e, float t)
        {
            float ease = 1f - (1f - t) * (1f - t);
            float pop = Mathf.Sin(t * Mathf.PI);

            float outset = Mathf.Lerp(21f, 5f, ease) * e.Scale;
            float rot = Mathf.Lerp(-24f, 0f, ease);
            Color arcCol = JadeBright;
            arcCol.a = pop * 0.92f;
            for (int k = 0; k < 2; k++)
            {
                float startDeg = k * 180f + 45f + rot;
                AddConformalArc(vh, e.Position, e.Shape, e.Size, e.Scale, startDeg, startDeg + 76f, outset, 1.9f * e.Scale, arcCol, 12);
            }

            float baseR = NodeGraphGeometry.BoundaryDistance(e.Shape, e.Size, e.Scale, Vector2.up);
            float sealR = baseR * Mathf.Lerp(0.96f, 1.26f, ease);
            float sealRot = Mathf.Lerp(-10f, 10f, ease) * Mathf.Deg2Rad;
            Color sealCol = Color.Lerp(CoreWhite, JadeBright, t * 0.5f);
            sealCol.a = pop * 0.72f;
            AddPolygonOutline(vh, e.Position, sealR, 4, sealRot, 1.4f * e.Scale, sealCol);

            Color glint = CoreWhite;
            glint.a = pop * 0.96f;
            AddOpticalFlare(vh, e.Position + Vector2.up * (baseR + 6f * e.Scale), pop * 11f * e.Scale, 0.14f, glint);
        }

        private static float Hash01(int seed)
        {
            uint x = (uint)seed * 747796405u + 2891336453u;
            x = ((x >> ((int)(x >> 28) + 4)) ^ x) * 277803737u;
            x = (x >> 22) ^ x;
            return (x & 0x00FFFFFFu) / 16777216f;
        }

        private static void AddDiamond(VertexHelper vh, Vector2 center, float radius, Color col)
        {
            if (col.a <= 0.005f || radius <= 0.1f) return;
            Quad(vh,
                center + Vector2.up * radius,
                center + Vector2.right * radius,
                center + Vector2.down * radius,
                center + Vector2.left * radius, col);
        }

        private static void AddOpticalFlare(VertexHelper vh, Vector2 center, float radius, float waistRatio, Color col)
        {
            if (col.a <= 0.005f || radius <= 0.2f) return;
            Vector2 tip = Vector2.up * radius;
            for (int q = 0; q < 4; q++)
            {
                var next = new Vector2(tip.y, -tip.x);
                Quad(vh, center, center + tip, center + (tip + next) * waistRatio, center + next, col);
                tip = next;
            }
        }

        private static void AddConformalRing(VertexHelper vh, Vector2 center, NodeGraphShape shape, Vector2 size,
            float scale, float outset, float stroke, Color col, int steps)
        {
            if (col.a <= 0.005f) return;
            Vector2 prev = Vector2.zero;
            for (int i = 0; i <= steps; i++)
            {
                float rad = i * (Mathf.PI * 2f / steps);
                var dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                Vector2 pt = center + dir * (NodeGraphGeometry.BoundaryDistance(shape, size, scale, dir) + outset);
                if (i > 0) AddLine(vh, prev, pt, stroke, col);
                prev = pt;
            }
        }

        private static void AddConformalArc(VertexHelper vh, Vector2 center, NodeGraphShape shape, Vector2 size,
            float scale, float startDeg, float endDeg, float outset, float stroke, Color col, int steps)
        {
            if (col.a <= 0.005f || steps < 1) return;
            Vector2 prev = Vector2.zero;
            for (int i = 0; i <= steps; i++)
            {
                float deg = Mathf.Lerp(startDeg, endDeg, i / (float)steps);
                float rad = deg * Mathf.Deg2Rad;
                var dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                Vector2 pt = center + dir * (NodeGraphGeometry.BoundaryDistance(shape, size, scale, dir) + outset);
                if (i > 0) AddLine(vh, prev, pt, stroke, col);
                prev = pt;
            }
        }

        private static void AddRadialTick(VertexHelper vh, Vector2 center, NodeGraphShape shape, Vector2 size,
            float scale, float deg, float innerOutset, float outerOutset, float stroke, Color col)
        {
            float rad = deg * Mathf.Deg2Rad;
            var dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
            float rim = NodeGraphGeometry.BoundaryDistance(shape, size, scale, dir);
            AddLine(vh, center + dir * (rim + innerOutset), center + dir * (rim + outerOutset), stroke, col);
        }

        private static void AddPolygonOutline(VertexHelper vh, Vector2 center, float radius, int sides,
            float rotationRad, float stroke, Color col)
        {
            if (col.a <= 0.005f || sides < 3) return;
            Vector2 prev = Vector2.zero;
            for (int i = 0; i <= sides; i++)
            {
                float a = rotationRad + i * (Mathf.PI * 2f / sides);
                Vector2 pt = center + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius;
                if (i > 0) AddLine(vh, prev, pt, stroke, col);
                prev = pt;
            }
        }

        private static void AddLine(VertexHelper vh, Vector2 from, Vector2 to, float width, Color col)
        {
            Vector2 delta = to - from;
            float sqr = delta.sqrMagnitude;
            if (sqr < 0.0001f || col.a <= 0.005f) return;
            Vector2 dir = delta / Mathf.Sqrt(sqr);
            Vector2 normal = new(-dir.y, dir.x);
            Vector2 edge = normal * (width * 0.5f);
            Quad(vh, from + edge, from - edge, to - edge, to + edge, col);
        }

        private static void Quad(VertexHelper vh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color col)
        {
            int start = vh.currentVertCount;
            var uv = new Vector4(0.5f, 0.5f, 0f, 0f);
            vh.AddVert(a, col, uv);
            vh.AddVert(b, col, uv);
            vh.AddVert(c, col, uv);
            vh.AddVert(d, col, uv);
            vh.AddTriangle(start, start + 1, start + 2);
            vh.AddTriangle(start + 2, start + 3, start);
        }
    }
}
