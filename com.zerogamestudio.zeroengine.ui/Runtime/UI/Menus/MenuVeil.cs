using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Menus
{
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class MenuVeil : MaskableGraphic
    {
        private string _kind;
        private float _extent;

        internal void Set(string kind, MenuStyle style)
        {
            _kind = kind;
            _extent = kind == "list" ? style.commandShade : style.panelShade;
            color = style.Parse(style.shadow);
            raycastTarget = true;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var area = rectTransform.rect;
            const int steps = 32;
            const int cols = steps + 1;
            for (var j = 0; j <= steps; ++j)
            for (var i = 0; i <= steps; ++i)
            {
                var x = i / (float)steps;
                var y = j / (float)steps;
                var c = color;
                var opacity = _kind switch
                {
                    "panel" => .57f + .19f * Mathf.Clamp01(Mathf.Abs(x - .5f) + Mathf.Abs(y - .5f)),
                    "summary" => .50f + .39f * Mathf.Clamp01(1f - 1.4f * Mathf.Abs(x - .5f)),
                    "title" or "splash" => Mathf.Lerp(.77f, 0f, Mathf.SmoothStep(0, 1, y / .39f))
                        + .33f * Mathf.Clamp01(1 - new Vector2((x - .5f) * 4, (y - .2f) * 5).magnitude),
                    "dialog" => Mathf.Lerp(.93f, .43f, Mathf.SmoothStep(0, 1,
                        (new Vector2(x - .5f, y - .5f).magnitude - .11f) * 2.1f)),
                    "loading" => Mathf.Lerp(.9f, .09f, Mathf.SmoothStep(0, 1, y * 2)),
                    "list" => Mathf.Lerp(.90f, 0, Mathf.SmoothStep(0, 1, (x / _extent - .34f) / .66f)),
                    _ => Mathf.Lerp(.88f, 0, Mathf.SmoothStep(0, 1, (x / _extent - .66f) / .34f))
                };
                if (_kind != "loading")
                    opacity = Mathf.Max(opacity, Mathf.Clamp01((.16f - y) * 6) * Mathf.Clamp01((x - .6f) * 5));
                c.a *= Mathf.Clamp01(opacity);
                mesh.AddVert(new Vector3(area.xMin + x * area.width, area.yMin + y * area.height), c, Vector2.zero);
                if (i == 0 || j == 0) continue;
                var p = j * cols + i;
                mesh.AddTriangle(p - cols - 1, p - 1, p);
                mesh.AddTriangle(p - cols - 1, p, p - cols);
            }
        }
    }
}
