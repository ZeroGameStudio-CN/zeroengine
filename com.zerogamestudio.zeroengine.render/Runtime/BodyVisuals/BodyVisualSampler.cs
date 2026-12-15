using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Rendering;
using UnityEngine;

namespace ZeroEngine.Render
{
    public struct BodyVisualSample
    {
        public Vector3 point, size;
        public Color color;
        public float height, phase;
    }

    /// <summary>Copied opaque surface cells from the current sprite, including packed/rotated atlas geometry.</summary>
    public static class BodyVisualSampler
    {
        private const int CellLimit = 65536;
        private const int TileSize = 16;
        private const float LowerWeight = -.00001f;
        private const float UpperWeightSum = 1.00001f;

        // Take a value snapshot on Unity's thread. Only the copied arrays and numbers
        // are used by the worker, including for rotated, trimmed and tight sprites.
        private readonly struct Layout
        {
            public readonly Vector2[] vertices, uvs;
            public readonly ushort[] indices;
            public readonly int width, height, textureWidth, textureHeight, x, y, w, h;
            public readonly Vector2 pivot;
            public readonly float ppu;

            public Layout(Sprite sprite)
            {
                vertices = sprite.vertices;
                uvs = sprite.uv;
                indices = sprite.triangles;
                var rect = sprite.rect;
                width = Mathf.CeilToInt(rect.width);
                height = Mathf.CeilToInt(rect.height);
                ppu = sprite.pixelsPerUnit;
                pivot = -sprite.pivot / ppu;
                textureWidth = sprite.texture.width;
                textureHeight = sprite.texture.height;
                float minX = 1, minY = 1, maxX = 0, maxY = 0;
                foreach (var uv in uvs)
                {
                    minX = Mathf.Min(minX, uv.x); minY = Mathf.Min(minY, uv.y);
                    maxX = Mathf.Max(maxX, uv.x); maxY = Mathf.Max(maxY, uv.y);
                }
                x = Mathf.Clamp(Mathf.FloorToInt(minX * textureWidth), 0, textureWidth - 1);
                y = Mathf.Clamp(Mathf.FloorToInt(minY * textureHeight), 0, textureHeight - 1);
                w = Mathf.Clamp(Mathf.CeilToInt(maxX * textureWidth) - x, 1, textureWidth - x);
                h = Mathf.Clamp(Mathf.CeilToInt(maxY * textureHeight) - y, 1, textureHeight - y);
            }

            public void CopyCrop(Texture texture, RenderTexture target) =>
                Graphics.Blit(texture, target,
                    new Vector2(w / (float)textureWidth, h / (float)textureHeight),
                    new Vector2(x / (float)textureWidth, y / (float)textureHeight));
        }

        /// <summary>
        /// Start on the Unity thread. Returns no samples on unsupported GPU readback,
        /// an empty sprite or a crop over the budget. Never falls back to ReadPixels.
        /// Do not synchronously wait for this task on the Unity thread.
        /// </summary>
        public static Task<BodyVisualSample[]> ReadSpriteAsync(Sprite sprite, CancellationToken token = default,
            int maxPixels = 512 * 512)
        {
            if (maxPixels <= 0) throw new ArgumentOutOfRangeException(nameof(maxPixels));
            if (token.IsCancellationRequested) return Task.FromCanceled<BodyVisualSample[]>(token);
            if (!sprite || !sprite.texture) return Task.FromResult(Array.Empty<BodyVisualSample>());
            var layout = new Layout(sprite);
            if (layout.uvs.Length == 0 || (long)layout.w * layout.h > maxPixels)
                return Task.FromResult(Array.Empty<BodyVisualSample>());

            var texture = sprite.texture;
            if (texture.isReadable)
            {
                var pixels = texture.GetPixels(layout.x, layout.y, layout.w, layout.h);
                return Task.Run(() => Sample(layout, value => value, pixels, null), token);
            }

            if (!SystemInfo.supportsAsyncGPUReadback)
                return Task.FromResult(Array.Empty<BodyVisualSample>());
            var ready = new TaskCompletionSource<Color32[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(layout.w, layout.h, 0, RenderTextureFormat.ARGB32);
            bool dispatched = false;
            try
            {
                layout.CopyCrop(texture, target);
                AsyncGPUReadback.Request(target, 0, TextureFormat.RGBA32, request =>
                {
                    Color32[] copy = null;
                    try
                    {
                        if (token.IsCancellationRequested) { ready.TrySetCanceled(); return; }
                        if (!request.hasError)
                        {
                            var data = request.GetData<Color32>();
                            if (data.Length == layout.w * layout.h)
                            {
                                copy = ArrayPool<Color32>.Shared.Rent(data.Length);
                                Unity.Collections.NativeArray<Color32>.Copy(data, copy, data.Length);
                            }
                        }
                        ready.TrySetResult(copy);
                    }
                    catch (Exception error)
                    {
                        if (copy != null) ArrayPool<Color32>.Shared.Return(copy);
                        ready.TrySetException(error);
                    }
                    finally { RenderTexture.ReleaseTemporary(target); }
                });
                dispatched = true;
            }
            finally
            {
                RenderTexture.active = previous;
                if (!dispatched) RenderTexture.ReleaseTemporary(target);
            }

            return DecodeAsync(layout, ready.Task, token);
        }

        private static async Task<BodyVisualSample[]> DecodeAsync(Layout layout, Task<Color32[]> result, CancellationToken token)
        {
            Color32[] pixels = await result.ConfigureAwait(false);
            if (pixels == null) return Array.Empty<BodyVisualSample>();
            try
            {
                token.ThrowIfCancellationRequested();
                return Sample(layout, value => value, null, pixels);
            }
            finally { ArrayPool<Color32>.Shared.Return(pixels); }
        }



        public static BodyVisualSample[] ReadSprite(Sprite sprite) => ReadSprite(sprite, value => value);

        public static T[] ReadSprite<T>(Sprite sprite, Func<BodyVisualSample, T> convert)
        {
            if (!sprite || !sprite.texture) return Array.Empty<T>();
            var texture = sprite.texture;
            var layout = new Layout(sprite);
            if (layout.uvs.Length == 0) return Array.Empty<T>();
            int cropX = layout.x, cropY = layout.y, cropWidth = layout.w, cropHeight = layout.h;
            var previous = RenderTexture.active;
            RenderTexture temporary = null;
            Texture2D readable = null;
            try
            {
                Color[] pixels;
                if (texture.isReadable)
                {
                    pixels = texture.GetPixels(cropX, cropY, cropWidth, cropHeight);
                }
                else
                {
                    temporary = RenderTexture.GetTemporary(cropWidth, cropHeight, 0, RenderTextureFormat.ARGB32);
                    readable = new Texture2D(cropWidth, cropHeight, TextureFormat.RGBA32, false)
                    {
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    layout.CopyCrop(texture, temporary);
                    RenderTexture.active = temporary;
                    readable.ReadPixels(new Rect(0, 0, cropWidth, cropHeight), 0, 0);
                    readable.Apply(false, false);
                    pixels = readable.GetPixels();
                }
                return Sample(layout, convert, pixels, null);
            }
            finally
            {
                RenderTexture.active = previous;
                if (temporary) RenderTexture.ReleaseTemporary(temporary);
                if (readable)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(readable);
                    else UnityEngine.Object.DestroyImmediate(readable);
                }
            }
        }

        private static T[] Sample<T>(Layout layout, Func<BodyVisualSample, T> convert, Color[] pixels, Color32[] packed)
        {
            int width = layout.width, height = layout.height;
            int cropX = layout.x, cropY = layout.y, cropWidth = layout.w, cropHeight = layout.h;
            int textureWidth = layout.textureWidth, textureHeight = layout.textureHeight;
            int stride = 1;
            while (Mathf.CeilToInt(width / (float)stride) * Mathf.CeilToInt(height / (float)stride) > CellLimit)
                stride++;

            float ppu = layout.ppu;
            var pivot = layout.pivot;
            var xs = SampleCenters(width, stride, ppu, pivot.x);
            var ys = SampleCenters(height, stride, ppu, pivot.y);
            int cellCount = xs.Length * ys.Length;
            Vector2[] coordinates = ArrayPool<Vector2>.Shared.Rent(cellCount);
            bool[] covered = null;
            try
            {
                covered = ArrayPool<bool>.Shared.Rent(cellCount);
                Array.Clear(covered, 0, cellCount);
                RasterizeUvs(layout.vertices, layout.uvs, layout.indices, xs, ys, coordinates, covered);

                var samples = new List<T>();
                for (int row = 0; row < ys.Length; row++)
                {
                    int y = row * stride;
                    float sy = Mathf.Min(stride, height - y);
                    for (int col = 0; col < xs.Length; col++)
                    {
                        int cell = row * xs.Length + col;
                        if (!covered[cell]) continue;
                        Vector2 uv = coordinates[cell];
                        int tx = Mathf.Clamp(Mathf.FloorToInt(uv.x * textureWidth) - cropX, 0, cropWidth - 1);
                        int ty = Mathf.Clamp(Mathf.FloorToInt(uv.y * textureHeight) - cropY, 0, cropHeight - 1);
                        int pixel = ty * cropWidth + tx;
                        Color color = pixels != null ? pixels[pixel] : (Color)packed[pixel];
                        if (color.a < .15f) continue;

                        int x = col * stride;
                        float sx = Mathf.Min(stride, width - x);
                        samples.Add(convert(new BodyVisualSample
                        {
                            point = new Vector3(xs[col], ys[row], 0),
                            size = new Vector3(sx / ppu, sy / ppu, 1),
                            color = color,
                            height = y / (float)height,
                            phase = (x * 17 + y * 31) * .017f
                        }));
                    }
                }
                return samples.ToArray();
            }
            finally
            {
                if (covered != null) ArrayPool<bool>.Shared.Return(covered);
                ArrayPool<Vector2>.Shared.Return(coordinates);
            }
        }

        private static float[] SampleCenters(int size, int stride, float ppu, float origin)
        {
            var centers = new float[(size + stride - 1) / stride];
            for (int i = 0; i < centers.Length; i++)
            {
                int offset = i * stride;
                float cellSize = Mathf.Min(stride, size - offset);
                centers[i] = origin + (offset + cellSize * .5f) / ppu;
            }
            return centers;
        }

        private static void RasterizeUvs(Vector2[] vertices, Vector2[] uvs, ushort[] indices,
            float[] xs, float[] ys, Vector2[] coordinates, bool[] covered)
        {
            int columns = xs.Length, rows = ys.Length;
            // Triangle order matters at a shared edge. Keep the first triangle that covers each cell.
            for (int triangle = 0; triangle < indices.Length; triangle += 3)
            {
                int a = indices[triangle], b = indices[triangle + 1], c = indices[triangle + 2];
                Vector2 origin = vertices[a];
                Vector2 ab = vertices[b] - origin, ac = vertices[c] - origin;
                float denominator = Cross(ab, ac);
                if (Mathf.Abs(denominator) < .0000001f) continue;

                Vector2 uvOrigin = uvs[a], uvAB = uvs[b] - uvOrigin, uvAC = uvs[c] - uvOrigin;
                for (int y0 = 0; y0 < rows; y0 += TileSize)
                {
                    int y1 = Mathf.Min(y0 + TileSize, rows);
                    for (int x0 = 0; x0 < columns; x0 += TileSize)
                    {
                        int x1 = Mathf.Min(x0 + TileSize, columns);
                        var low = new Vector2(xs[x0], ys[y0]) - origin;
                        var high = new Vector2(xs[x1 - 1], ys[y1 - 1]) - origin;
                        if (!MayCoverTile(low, high, ab, ac, denominator)) continue;

                        for (int row = y0; row < y1; row++)
                        {
                            int cell = row * columns + x0;
                            for (int col = x0; col < x1; col++, cell++)
                            {
                                if (covered[cell]) continue;
                                Vector2 sample = new Vector2(xs[col], ys[row]) - origin;
                                Vector2 weights = Weights(sample, ab, ac, denominator);
                                if (weights.x < LowerWeight || weights.y < LowerWeight || weights.x + weights.y > UpperWeightSum)
                                    continue;
                                coordinates[cell] = uvOrigin + weights.x * uvAB + weights.y * uvAC;
                                covered[cell] = true;
                            }
                        }
                    }
                }
            }
        }

        private static bool MayCoverTile(Vector2 low, Vector2 high, Vector2 ab, Vector2 ac, float denominator)
        {
            // Each weight is monotone in each sample coordinate, even with float rounding.
            // Corners bound the individual weights, and the sum of the minima bounds their sum.
            Vector2 a = Weights(low, ab, ac, denominator);
            Vector2 b = Weights(new Vector2(high.x, low.y), ab, ac, denominator);
            Vector2 c = Weights(new Vector2(low.x, high.y), ab, ac, denominator);
            Vector2 d = Weights(high, ab, ac, denominator);
            if (!Finite(a) || !Finite(b) || !Finite(c) || !Finite(d)) return true;

            Vector2 maximum = Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
            Vector2 minimum = Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
            return maximum.x >= LowerWeight && maximum.y >= LowerWeight && minimum.x + minimum.y <= UpperWeightSum;
        }

        private static Vector2 Weights(Vector2 p, Vector2 ab, Vector2 ac, float denominator)
            => new(Cross(p, ac) / denominator, Cross(ab, p) / denominator);

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        private static bool Finite(Vector2 p) => float.IsFinite(p.x) && float.IsFinite(p.y);
    }
}
