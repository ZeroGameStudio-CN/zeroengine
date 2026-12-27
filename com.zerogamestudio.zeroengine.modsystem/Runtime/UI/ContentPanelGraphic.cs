using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.ModSystem.UI
{
    // Vertex fades allow artwork to end in the reading surface without a second texture.
    [RequireComponent(typeof(CanvasRenderer))]
    [AddComponentMenu("")]
    public sealed class ContentPanelGraphic : MaskableGraphic
    {
        internal enum Shape { Left, Bottom, Top }
        private Shape shape;

        internal void Paint(Shape value, Color tint)
        {
            shape = value;
            color = tint;
            raycastTarget = false;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            Color tint = color;
            Color clear = tint;
            clear.a = 0;
            vh.AddVert(r.min, shape == Shape.Top ? clear : tint, Vector2.zero);
            vh.AddVert(new Vector2(r.xMin, r.yMax), shape == Shape.Bottom ? clear : tint, Vector2.zero);
            vh.AddVert(r.max, shape == Shape.Top ? tint : clear, Vector2.zero);
            vh.AddVert(new Vector2(r.xMax, r.yMin), shape == Shape.Bottom ? tint : clear, Vector2.zero);
            vh.AddTriangle(0, 1, 2);
            vh.AddTriangle(0, 2, 3);
        }
    }
}
