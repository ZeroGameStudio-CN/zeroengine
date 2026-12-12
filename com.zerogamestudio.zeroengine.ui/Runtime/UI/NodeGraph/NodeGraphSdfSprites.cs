using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.UI.NodeGraph
{
    /// <summary>
    /// Generates and caches high-resolution SDF node frames, 9-sliced white capsules, and pre-baked frosted glass pills.
    /// Recessed lens interiors stay strictly below 0.35 luminance so icons stay legible and emission shaders bloom only rims.
    /// </summary>
    public sealed class NodeGraphSdfSprites : IDisposable
    {
        public const int DefaultFrameResolution = 192;

        private readonly Dictionary<NodeGraphShape, (Texture2D texture, Sprite sprite)> nodeFrames = new();
        private readonly Dictionary<(int size, int cornerTenths), (Texture2D texture, Sprite sprite)> whiteCapsules = new();
        private readonly List<(Texture2D texture, Sprite sprite)> customPills = new();
        private bool disposed;

        public int CachedAssetCount => nodeFrames.Count + whiteCapsules.Count + customPills.Count;

        /// <summary>Returns a shared optical recessed lens frame sprite for <paramref name="shape"/>.</summary>
        public Sprite GetOrCreateNodeFrame(NodeGraphShape shape)
        {
            ThrowIfDisposed();
            if (nodeFrames.TryGetValue(shape, out var existing) && existing.sprite) return existing.sprite;
            var created = BuildNodeFrame(shape, DefaultFrameResolution);
            nodeFrames[shape] = created;
            return created.sprite;
        }

        /// <summary>Returns a cached pure-white 9-sliced capsule sprite suitable for tintable bars and hover fills.</summary>
        public Sprite GetOrCreateWhiteCapsule(int size = 32, float cornerRadius = 14f)
        {
            ThrowIfDisposed();
            int clampedSize = Mathf.Clamp(size, 16, 256);
            int cornerTenths = Mathf.RoundToInt(Mathf.Clamp(cornerRadius, 1f, clampedSize * 0.5f) * 10f);
            var key = (clampedSize, cornerTenths);
            if (whiteCapsules.TryGetValue(key, out var existing) && existing.sprite) return existing.sprite;
            var created = BuildWhiteCapsule(clampedSize, cornerTenths * 0.1f);
            whiteCapsules[key] = created;
            return created.sprite;
        }

        /// <summary>
        /// Creates a 9-sliced frosted-glass pill with interior fill, rim bevel, and top specular glint pre-baked into the texture.
        /// Assign <see cref="Color.white"/> to the target Image so vertex color does not darken the bevel highlights.
        /// </summary>
        public Sprite CreateGlassPill(
            int size,
            float cornerRadius,
            float rimThickness,
            Color interior,
            Color rimColor,
            Color topGlint,
            string spriteName = "NodeGraphGlassPill")
        {
            ThrowIfDisposed();
            int clampedSize = Mathf.Clamp(size, 16, 256);
            var created = BuildGlassPill(clampedSize, cornerRadius, rimThickness, interior, rimColor, topGlint, spriteName);
            customPills.Add(created);
            return created.sprite;
        }

        private static (Texture2D texture, Sprite sprite) BuildNodeFrame(NodeGraphShape shape, int resolution)
        {
            var texture = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false)
            {
                name = "NodeGraphFrame_" + shape,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[resolution * resolution];
            const float feather = 0.012f;

            for (int y = 0; y < resolution; y++)
            for (int x = 0; x < resolution; x++)
            {
                var p = new Vector2((x + 0.5f) / resolution * 2f - 1f, (y + 0.5f) / resolution * 2f - 1f);
                float d = ShapeDistance(shape, p);
                float coverage = Mathf.Clamp01(0.5f - d / (2f * feather));
                if (coverage <= 0.0005f)
                {
                    pixels[y * resolution + x] = new Color32(0, 0, 0, 0);
                    continue;
                }

                float outerBorder = shape == NodeGraphShape.Hexagon ? 0.044f
                    : shape == NodeGraphShape.Diamond ? 0.042f : 0.040f;
                float rim = Mathf.Clamp01((d + outerBorder + feather) / (2f * feather));

                float innerOffset = shape == NodeGraphShape.Hexagon ? 0.125f
                    : shape == NodeGraphShape.Diamond ? 0.118f : 0.108f;
                float innerRing = 1f - NodeGraphGeometry.SmoothStep01(0.005f, 0.016f, Mathf.Abs(d + innerOffset));

                float dirLight = Mathf.Clamp01(0.52f + (-p.x * 0.42f + p.y * 0.58f) * 0.55f);

                // Dark recessed lens well remains strictly below 0.35 luminance so it stays clean under bloom shaders.
                float centerDepth = Mathf.Clamp01(1f - Vector2.Dot(p, p) * 0.72f);
                float rimCavity = NodeGraphGeometry.SmoothStep01(-0.34f, -outerBorder, d);
                float topGlassSheen = Mathf.Exp(-Mathf.Pow((p.y - 0.38f + p.x * 0.25f) * 3.8f, 2f))
                    * NodeGraphGeometry.SmoothStep01(0.15f, -0.05f, d + outerBorder) * 0.075f;
                float wellLum = Mathf.Clamp(0.095f + centerDepth * 0.075f + rimCavity * 0.065f + topGlassSheen, 0.08f, 0.30f);
                float wellAlpha = Mathf.Lerp(0.84f, 0.72f, centerDepth);

                float facet = 0f;
                if (shape == NodeGraphShape.Hexagon)
                {
                    float angle = Mathf.Atan2(p.y, p.x);
                    float sector = Mathf.Abs(Mathf.Repeat(angle + Mathf.PI / 6f, Mathf.PI / 3f) - Mathf.PI / 6f);
                    float nearVertex = 1f - NodeGraphGeometry.SmoothStep01(0.04f, 0.14f, sector);
                    facet = nearVertex * NodeGraphGeometry.SmoothStep01(-0.14f, -0.02f, d) * 0.45f;
                }
                else if (shape == NodeGraphShape.Diamond)
                {
                    float axis = Mathf.Min(Mathf.Abs(p.x), Mathf.Abs(p.y));
                    float tip = (1f - NodeGraphGeometry.SmoothStep01(0.02f, 0.09f, axis)) * NodeGraphGeometry.SmoothStep01(0.68f, 0.88f, p.magnitude);
                    facet = tip * 0.55f;
                }
                else
                {
                    float axis = Mathf.Min(Mathf.Abs(p.x), Mathf.Abs(p.y));
                    float cardinal = 1f - NodeGraphGeometry.SmoothStep01(0.012f, 0.032f, axis);
                    float tickBand = NodeGraphGeometry.SmoothStep01(-0.14f, -0.10f, d) * (1f - NodeGraphGeometry.SmoothStep01(-0.06f, -0.03f, d));
                    facet = cardinal * tickBand * 0.38f;
                }

                float innerMix = Mathf.Clamp01(innerRing * (shape == NodeGraphShape.Hexagon ? 0.52f : 0.36f) + facet);
                float rimLum = Mathf.Clamp01(0.86f + 0.14f * dirLight + facet * 0.14f);
                float innerLum = Mathf.Clamp01(0.66f + 0.24f * dirLight);

                float lum = Mathf.Lerp(wellLum, innerLum, innerMix);
                lum = Mathf.Lerp(lum, rimLum, rim);
                float alpha = Mathf.Lerp(wellAlpha, 0.92f, innerMix * 0.55f);
                alpha = Mathf.Lerp(alpha, 0.99f, rim) * coverage;

                pixels[y * resolution + x] = new Color(lum, lum, lum, alpha);
            }

            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, resolution, resolution), Vector2.one * 0.5f, resolution);
            sprite.name = texture.name;
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return (texture, sprite);
        }

        private static (Texture2D texture, Sprite sprite) BuildWhiteCapsule(int size, float cornerRadius)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = $"NodeGraphWhiteCapsule_{size}",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            float half = size * 0.5f;
            float r = Mathf.Min(cornerRadius, half - 1.2f);
            float inner = half - r - 1f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                Vector2 q = new(Mathf.Abs((x + 0.5f) - half) - inner, Mathf.Abs((y + 0.5f) - half) - inner);
                float d = Vector2.Max(q, Vector2.zero).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
                float cov = Mathf.Clamp01(0.5f - d);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(cov * 255f));
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            float b = Mathf.Ceil(r + 1f);
            var sprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), Vector2.one * 0.5f, 100f, 0,
                SpriteMeshType.FullRect, new Vector4(b, b, b, b));
            sprite.name = tex.name;
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return (tex, sprite);
        }

        private static (Texture2D texture, Sprite sprite) BuildGlassPill(
            int size,
            float cornerRadius,
            float rimThickness,
            Color interior,
            Color rimColor,
            Color topGlint,
            string name)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = string.IsNullOrEmpty(name) ? "NodeGraphGlassPill" : name,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            float half = size * 0.5f;
            float r = Mathf.Min(cornerRadius, half - 1.2f);
            float inner = half - r - 1f;

            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float px = (x + 0.5f) - half;
                float py = (y + 0.5f) - half;
                Vector2 q = new(Mathf.Abs(px) - inner, Mathf.Abs(py) - inner);
                float d = Vector2.Max(q, Vector2.zero).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
                float cov = Mathf.Clamp01(0.5f - d);
                if (cov <= 0.001f)
                {
                    pixels[y * size + x] = new Color32(0, 0, 0, 0);
                    continue;
                }
                float rim = Mathf.Clamp01((d + rimThickness + 0.45f) / 1.15f);
                float topFactor = NodeGraphGeometry.SmoothStep01(-0.15f, 0.95f, py / half);
                Color edgeCol = Color.Lerp(rimColor, topGlint, topFactor);
                Color bodyCol = Color.Lerp(interior,
                    new Color(interior.r * 1.35f, interior.g * 1.35f, interior.b * 1.35f, interior.a),
                    topFactor * 0.45f);
                Color outCol = Color.Lerp(bodyCol, edgeCol, rim);
                outCol.a *= cov;
                pixels[y * size + x] = outCol;
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            float b = Mathf.Ceil(r + 1f);
            var sprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), Vector2.one * 0.5f, 100f, 0,
                SpriteMeshType.FullRect, new Vector4(b, b, b, b));
            sprite.name = tex.name;
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return (tex, sprite);
        }

        private static float ShapeDistance(NodeGraphShape shape, Vector2 p) => shape switch
        {
            NodeGraphShape.Circle => p.magnitude - 0.94f,
            NodeGraphShape.Diamond => (Mathf.Abs(p.x) + Mathf.Abs(p.y) - 0.94f) * 0.7071068f,
            NodeGraphShape.Hexagon => Mathf.Max(
                Mathf.Abs(p.x),
                Mathf.Max(
                    Mathf.Abs(p.x * 0.5f + p.y * 0.8660254f),
                    Mathf.Abs(p.x * 0.5f - p.y * 0.8660254f))) - 0.81f,
            _ => Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y)) - 0.94f
        };

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(NodeGraphSdfSprites));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var entry in nodeFrames.Values) DestroyPair(entry);
            foreach (var entry in whiteCapsules.Values) DestroyPair(entry);
            for (int i = 0; i < customPills.Count; i++) DestroyPair(customPills[i]);
            nodeFrames.Clear();
            whiteCapsules.Clear();
            customPills.Clear();
        }

        private static void DestroyPair((Texture2D texture, Sprite sprite) pair)
        {
            if (pair.sprite) DestroyAsset(pair.sprite);
            if (pair.texture) DestroyAsset(pair.texture);
        }

        private static void DestroyAsset(UnityEngine.Object asset)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(asset);
            else UnityEngine.Object.DestroyImmediate(asset);
        }
    }
}
