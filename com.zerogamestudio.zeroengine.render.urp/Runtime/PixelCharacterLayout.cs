using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    public enum PixelCharacterScaleMode
    {
        NativeInteger = 0,
        Continuous = 1,
        /// <summary>Preserve perspective below one source pixel per screen pixel.</summary>
        Projected = 2
    }

    public readonly struct PixelCharacterLayout
    {
        public PixelCharacterLayout(Vector2 foot, Vector2 nativeSize, float projectedHeight, int maximumScale)
            : this(foot, nativeSize, projectedHeight, maximumScale, new Vector2(0.5f, 0f))
        {
        }

        public PixelCharacterLayout(Vector2 foot, Vector2 nativeSize, float projectedHeight, int maximumScale, Vector2 anchor)
            : this(foot, nativeSize, projectedHeight, maximumScale, anchor, PixelCharacterScaleMode.NativeInteger)
        {
        }

        public PixelCharacterLayout(Vector2 foot, Vector2 nativeSize, float projectedHeight, int maximumScale,
            Vector2 anchor, PixelCharacterScaleMode scaleMode)
        {
            float projectedScale = projectedHeight / Mathf.Max(1f, nativeSize.y);
            PixelScale = Mathf.Clamp(Mathf.RoundToInt(projectedScale), 1, maximumScale);
            DisplayScale = scaleMode switch
            {
                PixelCharacterScaleMode.Continuous => Mathf.Clamp(projectedScale, 1f, maximumScale),
                PixelCharacterScaleMode.Projected => Mathf.Clamp(projectedScale, 0f, maximumScale),
                _ => PixelScale
            };
            Size = nativeSize * DisplayScale;
            Rect = new Vector4(Mathf.Round(foot.x - Size.x * anchor.x), Mathf.Round(foot.y - Size.y * anchor.y), Size.x, Size.y);
            Foot = new Vector2(Rect.x + Size.x * anchor.x, Rect.y + Size.y * anchor.y);
        }

        // Retain the nearest integer reference for native-grid consumers.
        // DisplayScale owns actual geometry when continuous projection is selected.
        public int PixelScale { get; }
        public float DisplayScale { get; }
        public Vector2 Foot { get; }
        public Vector2 Size { get; }
        public Vector4 Rect { get; }

        public static Vector3 Project(Camera camera, Vector3 world)
        {
            var view = camera.worldToCameraMatrix.MultiplyPoint(world);
            var clip = camera.nonJitteredProjectionMatrix * new Vector4(view.x, view.y, view.z, 1);
            var viewport = camera.pixelRect;
            return new Vector3(viewport.x + (clip.x / clip.w * 0.5f + 0.5f) * viewport.width,
                viewport.y + (clip.y / clip.w * 0.5f + 0.5f) * viewport.height, -view.z);
        }

        public static Vector3 AlignFootToGround(Camera camera, Vector2 screen, Vector3 foot)
        {
            var viewport = camera.pixelRect;
            var ndc = new Vector3((screen.x - viewport.x) / viewport.width * 2 - 1,
                (screen.y - viewport.y) / viewport.height * 2 - 1, 0);
            var point = (camera.nonJitteredProjectionMatrix * camera.worldToCameraMatrix).inverse.MultiplyPoint(ndc);
            var forward = camera.transform.forward;
            var origin = camera.orthographic
                ? point - forward * (Vector3.Dot(point - camera.transform.position, forward) - camera.nearClipPlane)
                : camera.transform.position;
            var ray = new Ray(origin, camera.orthographic ? forward : point - origin);
            return new Plane(Vector3.up, foot).Raycast(ray, out float distance) ? ray.GetPoint(distance) : foot;
        }
    }
}
