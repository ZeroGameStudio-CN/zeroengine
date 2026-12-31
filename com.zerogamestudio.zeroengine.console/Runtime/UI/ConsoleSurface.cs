using UnityEngine;

namespace ZeroEngine.Console.UI
{
    // Rounded surfaces (with optional zero-overdraw hollow border ring and screen-space backdrop UV mapping).
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CanvasRenderer))]
    internal sealed class ConsoleSurface : UnityEngine.UI.MaskableGraphic
    {
        public float Radius { get; set; } = 6;
        public float BorderWidth { get; set; }
        public Color BorderColor { get; set; }
        public Rect BackdropUvRect { get; set; } = new Rect(0, 0, 1, 1);

        private Texture backdropTexture;
        public Texture BackdropTexture
        {
            get => backdropTexture;
            set
            {
                if (ReferenceEquals(backdropTexture, value)) return;
                backdropTexture = value;
                SetMaterialDirty();
                SetVerticesDirty();
            }
        }

        public override Texture mainTexture => backdropTexture ? backdropTexture : base.mainTexture;

        protected override void OnPopulateMesh(UnityEngine.UI.VertexHelper mesh)
        {
            mesh.Clear();
            var rect = GetPixelAdjustedRect();
            if (rect.width <= 0 || rect.height <= 0) return;
            float halfMin = Mathf.Min(rect.width, rect.height) * .5f;
            float radius = Mathf.Clamp(Radius, 0, halfMin);
            float border = BorderColor.a > 0f ? Mathf.Clamp(BorderWidth, 0f, halfMin) : 0f;

            const int steps = 5;
            int count = 4 * (steps + 1);
            var innerRect = border > 0f
                ? Rect.MinMaxRect(rect.xMin + border, rect.yMin + border, rect.xMax - border, rect.yMax - border)
                : rect;
            float innerRadius = border > 0f ? Mathf.Max(0f, radius - border) : radius;

            Color32 fill32 = color;
            mesh.AddVert(rect.center, fill32, MapUv(rect.center, rect));
            AddRing(mesh, innerRect, rect, innerRadius, fill32, steps);
            for (int i = 0; i < count; i++) mesh.AddTriangle(0, 1 + i, 1 + (i + 1) % count);

            if (border <= 0f) return;
            Color32 border32 = BorderColor;
            int innerStart = 1 + count;
            int outerStart = innerStart + count;
            AddRing(mesh, innerRect, rect, innerRadius, border32, steps);
            AddRing(mesh, rect, rect, radius, border32, steps);
            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                mesh.AddTriangle(innerStart + i, outerStart + i, outerStart + next);
                mesh.AddTriangle(innerStart + i, outerStart + next, innerStart + next);
            }
        }

        private void AddRing(UnityEngine.UI.VertexHelper mesh, Rect ringRect, Rect bounds, float radius, Color32 vertexColor, int steps)
        {
            var start = Vector2.down;
            for (int corner = 0; corner < 4; corner++)
            {
                var center = new Vector2(corner < 2 ? ringRect.xMax - radius : ringRect.xMin + radius,
                    corner == 0 || corner == 3 ? ringRect.yMin + radius : ringRect.yMax - radius);
                var direction = start;
                for (int step = 0; step <= steps; step++)
                {
                    var pos = center + direction * radius;
                    mesh.AddVert(pos, vertexColor, MapUv(pos, bounds));
                    direction = Rotate(direction, .9510565f, .309017f);
                }
                start = new Vector2(-start.y, start.x);
            }
        }

        private Vector2 MapUv(Vector2 pos, Rect bounds)
        {
            if (!backdropTexture) return Vector2.zero;
            float u = Mathf.Lerp(BackdropUvRect.xMin, BackdropUvRect.xMax, (pos.x - bounds.xMin) / bounds.width);
            float v = Mathf.Lerp(BackdropUvRect.yMin, BackdropUvRect.yMax, (pos.y - bounds.yMin) / bounds.height);
            return new Vector2(u, v);
        }

        internal static Vector2 Rotate(Vector2 direction, float cosine, float sine) =>
            new Vector2(direction.x * cosine - direction.y * sine, direction.x * sine + direction.y * cosine);
    }
}
