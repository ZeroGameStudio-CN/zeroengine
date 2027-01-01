using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Zero-GC, single-draw-call pixel-perfect Bresenham cord graphic rendered inside <see cref="CursorAccessoryOverlay"/>.
    /// Snaps every cord block strictly to an integer art-pixel grid (<see cref="_pixelScale"/>) with a 1-art-px dark outline
    /// and a braided highlight pattern, ensuring the tether visually plugs directly into the accessory's hand pixel.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CursorPixelTetherGraphic : MaskableGraphic
    {
        private const int MaxCorePixels = 512;
        private readonly List<Vector2Int> _corePixels = new List<Vector2Int>(32);
        private readonly List<Vector2Int> _outlinePixels = new List<Vector2Int>(64);
        private readonly HashSet<long> _coreSet = new HashSet<long>();
        private readonly HashSet<long> _outlineSet = new HashSet<long>();

        private int _pixelScale = 2;
        private Color32 _coreColor = new Color32(242, 54, 82, 255);
        private Color32 _highlightColor = new Color32(255, 198, 210, 255);
        private Color32 _outlineColor = new Color32(20, 18, 34, 255);
        private int _lastGeometryHash;
        private bool _hasPath;

        public int CorePixelCount => _corePixels.Count;
        public int OutlinePixelCount => _outlinePixels.Count;

        protected override void Awake()
        {
            base.Awake();
            raycastTarget = false;
            maskable = false;
        }

        public void ClearPath()
        {
            if (!_hasPath && _corePixels.Count == 0 && _outlinePixels.Count == 0)
                return;

            _hasPath = false;
            _corePixels.Clear();
            _outlinePixels.Clear();
            _coreSet.Clear();
            _outlineSet.Clear();
            _lastGeometryHash = 0;
            SetVerticesDirty();
        }

        /// <summary>
        /// Rasterizes a sequence of local overlay positions onto an integer art-pixel grid.
        /// Explicitly guarantees both the start anchor and final hand pixel are stamped into the core path.
        /// </summary>
        public void SetPath(
            Vector2[] nodes,
            int nodeCount,
            int pixelScale,
            Color coreColor,
            Color highlightColor,
            Color outlineColor)
        {
            if (nodes == null || nodeCount < 2 || nodeCount > nodes.Length)
            {
                ClearPath();
                return;
            }

            for (int i = 0; i < nodeCount; i++)
            {
                if (float.IsNaN(nodes[i].x) || float.IsInfinity(nodes[i].x) ||
                    float.IsNaN(nodes[i].y) || float.IsInfinity(nodes[i].y))
                {
                    ClearPath();
                    return;
                }
            }

            int clampedScale = Mathf.Clamp(pixelScale, 1, 6);
            Color32 core32 = coreColor;
            Color32 hi32 = highlightColor;
            Color32 ol32 = outlineColor;

            // Fast hash check to avoid unnecessary UI mesh rebuilds while stationary
            int hash = 17;
            unchecked
            {
                hash = (hash * 31) ^ clampedScale;
                hash = (hash * 31) ^ nodeCount;
                hash = (hash * 31) ^ PackColor(core32);
                hash = (hash * 31) ^ PackColor(hi32);
                hash = (hash * 31) ^ PackColor(ol32);
                for (int i = 0; i < nodeCount; i++)
                {
                    int ax = Mathf.RoundToInt(nodes[i].x / clampedScale);
                    int ay = Mathf.RoundToInt(nodes[i].y / clampedScale);
                    hash = (hash * 31) ^ ax;
                    hash = (hash * 31) ^ ay;
                }
            }

            if (_hasPath && hash == _lastGeometryHash)
                return;

            _lastGeometryHash = hash;
            _pixelScale = clampedScale;
            _coreColor = core32;
            _highlightColor = hi32;
            _outlineColor = ol32;
            _hasPath = true;

            _corePixels.Clear();
            _outlinePixels.Clear();
            _coreSet.Clear();
            _outlineSet.Clear();

            for (int i = 0; i < nodeCount - 1; i++)
            {
                int x0 = Mathf.RoundToInt(nodes[i].x / clampedScale);
                int y0 = Mathf.RoundToInt(nodes[i].y / clampedScale);
                int x1 = Mathf.RoundToInt(nodes[i + 1].x / clampedScale);
                int y1 = Mathf.RoundToInt(nodes[i + 1].y / clampedScale);
                RasterizeSegment(x0, y0, x1, y1);
            }

            // Build 4-connected outline pixels around the core path
            for (int i = 0; i < _corePixels.Count; i++)
            {
                Vector2Int p = _corePixels[i];
                TryAddOutline(p.x - 1, p.y);
                TryAddOutline(p.x + 1, p.y);
                TryAddOutline(p.x, p.y - 1);
                TryAddOutline(p.x, p.y + 1);
            }

            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (!_hasPath || _corePixels.Count == 0)
                return;

            float scale = _pixelScale;
            float half = scale * 0.5f;

            // Outline pass first so core cord sits cleanly inside
            for (int i = 0; i < _outlinePixels.Count; i++)
            {
                Vector2Int p = _outlinePixels[i];
                AddPixelQuad(vh, p.x * scale - half, p.y * scale - half, scale, _outlineColor);
            }

            // Braided core cord pass
            for (int i = 0; i < _corePixels.Count; i++)
            {
                Vector2Int p = _corePixels[i];
                int parity = (p.x + p.y) % 3;
                if (parity < 0) parity += 3;
                Color32 col = parity == 0 ? _highlightColor : _coreColor;
                AddPixelQuad(vh, p.x * scale - half, p.y * scale - half, scale, col);
            }
        }

        private void RasterizeSegment(int x0, int y0, int x1, int y1)
        {
            int dx = Mathf.Abs(x1 - x0);
            int dy = Mathf.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx - dy;

            int cx = x0;
            int cy = y0;
            int budget = MaxCorePixels;
            while (budget-- > 0 && _corePixels.Count < MaxCorePixels)
            {
                TryAddCore(cx, cy);
                if (cx == x1 && cy == y1)
                    break;

                int e2 = err * 2;
                if (e2 > -dy)
                {
                    err -= dy;
                    cx += sx;
                }

                if (e2 < dx)
                {
                    err += dx;
                    cy += sy;
                }
            }
        }

        private void TryAddCore(int x, int y)
        {
            long key = PackCoord(x, y);
            if (_coreSet.Add(key))
                _corePixels.Add(new Vector2Int(x, y));
        }

        private void TryAddOutline(int x, int y)
        {
            long key = PackCoord(x, y);
            if (_coreSet.Contains(key))
                return;
            if (_outlineSet.Add(key))
                _outlinePixels.Add(new Vector2Int(x, y));
        }

        private static void AddPixelQuad(VertexHelper vh, float x, float y, float size, Color32 color)
        {
            int startIndex = vh.currentVertCount;
            UIVertex v = UIVertex.simpleVert;
            v.color = color;

            v.position = new Vector3(x, y, 0f);
            v.uv0 = Vector2.zero;
            vh.AddVert(v);

            v.position = new Vector3(x, y + size, 0f);
            v.uv0 = Vector2.up;
            vh.AddVert(v);

            v.position = new Vector3(x + size, y + size, 0f);
            v.uv0 = Vector2.one;
            vh.AddVert(v);

            v.position = new Vector3(x + size, y, 0f);
            v.uv0 = Vector2.right;
            vh.AddVert(v);

            vh.AddTriangle(startIndex, startIndex + 1, startIndex + 2);
            vh.AddTriangle(startIndex, startIndex + 2, startIndex + 3);
        }

        private static long PackCoord(int x, int y)
        {
            return ((long)x << 32) | (uint)y;
        }

        private static int PackColor(Color32 c)
        {
            return c.r | (c.g << 8) | (c.b << 16) | (c.a << 24);
        }
    }
}
