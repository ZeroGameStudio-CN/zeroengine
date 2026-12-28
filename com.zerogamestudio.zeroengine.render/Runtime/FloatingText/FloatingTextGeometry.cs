using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.FloatingText
{
    /// <summary>Cached glyph geometry of one display (one entry per TMP material / sub-mesh).</summary>
    public sealed class FloatingTextGeometry
    {
        public sealed class SubMesh
        {
            public Material Material;
            public Vector3[] Vertices = Array.Empty<Vector3>();
            public Vector4[] Uv0 = Array.Empty<Vector4>();
            public Vector2[] Uv1 = Array.Empty<Vector2>();
            public Color32[] Colors = Array.Empty<Color32>();
            public int[] Triangles = Array.Empty<int>();
            public int VertexCount, IndexCount;

            internal void CopyFrom(in TMP_MeshInfo info, Material material)
            {
                int vertices = info.vertexCount;
                int indices = vertices / 4 * 6;
                Material = material;
                VertexCount = IndexCount = 0;
                if (!material || vertices <= 0 || info.vertices == null || info.vertices.Length < vertices ||
                    info.triangles == null || info.triangles.Length < indices) return;
                if (Vertices.Length < vertices)
                {
                    int size = Mathf.NextPowerOfTwo(vertices);
                    Vertices = new Vector3[size]; Uv0 = new Vector4[size]; Uv1 = new Vector2[size]; Colors = new Color32[size];
                }
                if (Triangles.Length < indices) Triangles = new int[Mathf.NextPowerOfTwo(indices)];
                Array.Copy(info.vertices, Vertices, vertices);
                if (info.uvs0 != null && info.uvs0.Length >= vertices) Array.Copy(info.uvs0, Uv0, vertices);
                else Array.Clear(Uv0, 0, vertices);
                if (info.uvs2 != null && info.uvs2.Length >= vertices) Array.Copy(info.uvs2, Uv1, vertices);
                else Array.Clear(Uv1, 0, vertices);
                if (info.colors32 != null && info.colors32.Length >= vertices) Array.Copy(info.colors32, Colors, vertices);
                else for (int i = 0; i < vertices; i++) Colors[i] = new Color32(255, 255, 255, 255);
                Array.Copy(info.triangles, Triangles, indices);
                VertexCount = vertices; IndexCount = indices;
            }
        }

        public SubMesh[] SubMeshes = new SubMesh[2];
        public int SubMeshCount;
        /// <summary>Local glyph bounds (world units at scale 1, relative to the pivot).</summary>
        public Rect Bounds;
        public uint Version;
        /// <summary>Hash of the last formatted characters + style colour, allowing skipped rebuilds when shortened text is unchanged.</summary>
        internal ulong ContentHash;

        internal SubMesh Next()
        {
            if (SubMeshCount == SubMeshes.Length) Array.Resize(ref SubMeshes, SubMeshes.Length * 2);
            return SubMeshes[SubMeshCount] ??= new SubMesh();
        }

        public void Clear() { SubMeshCount = 0; Bounds = default; ContentHash = 0; }
    }

    /// <summary>
    /// Shared, hidden TextMeshPro generator. It never renders; it lays out glyphs and the geometry is copied into
    /// per-display caches. Every build fully resets font, colour, gradient, sprite and style state. Allocation-free
    /// for numeric formatting (including K/M/B/T shortening).
    /// </summary>
    public sealed class FloatingTextGeometryBuilder : IDisposable
    {
        private GameObject host;
        private TextMeshPro text;
        private char[] buffer = new char[64];
        private readonly List<Renderer> renderers = new(4);

        /// <summary>Number of build calls skipped because the formatted text and resolved colour hash were unchanged.</summary>
        public long HashSkips { get; private set; }

        private TextMeshPro Text
        {
            get
            {
                if (text) return text;
                host = new GameObject("ZeroEngine_FloatingTextGenerator")
                { hideFlags = HideFlags.HideAndDontSave };
                host.SetActive(false);
                text = host.AddComponent<TextMeshPro>();
                text.textWrappingMode = TextWrappingModes.NoWrap;
                text.overflowMode = TextOverflowModes.Overflow;
                text.alignment = TextAlignmentOptions.Center;
                text.richText = true;
                text.isOrthographic = false;
                text.rectTransform.sizeDelta = new Vector2(20f, 5f);
                host.SetActive(true);
                var renderer = text.GetComponent<MeshRenderer>();
                if (renderer) renderer.enabled = false;
                return text;
            }
        }

        private static readonly string[] DefaultCompactSuffixes = { "K", "M", "B", "T" };

        public int FormatNumber(double value, FloatingTextStyle style, string prefix, string suffix,
            bool forceCompact = false, double compactThreshold = 100000d)
        {
            int length = 0;
            Append(ref length, prefix);
            if (double.IsNaN(value) || double.IsInfinity(value)) value = 0d;
            bool negative = value < 0d;
            double abs = Math.Abs(value);

            string shortSuffix = null;
            int decimals = style ? Mathf.Clamp(style.Decimals, 0, 6) : 0;
            bool trimTrailingZeros = false;
            string separator = style ? style.ThousandsSeparator : null;

            bool useStyleShorten = style && style.ShortenNumbers && style.ShortenSuffixes != null &&
                style.ShortenSuffixes.Length > 0 && abs >= Math.Max(1000d, style.ShortenThreshold);
            bool useForcedCompact = !useStyleShorten && forceCompact && abs >= Math.Max(1000d, compactThreshold);
            if (useStyleShorten || useForcedCompact)
            {
                var suffixes = (style && style.ShortenSuffixes != null && style.ShortenSuffixes.Length > 0)
                    ? style.ShortenSuffixes : DefaultCompactSuffixes;
                int tier = -1;
                double scaled = abs;
                while (scaled >= 1000d && tier + 1 < suffixes.Length)
                {
                    scaled /= 1000d;
                    tier++;
                }
                if (tier >= 0)
                {
                    abs = scaled;
                    shortSuffix = suffixes[tier];
                    // Forced crowd background compact uses 3 significant figures (e.g. 123K, 45.7K, 1.8M).
                    decimals = useStyleShorten ? Mathf.Clamp(style.ShortenDecimals, 0, 2) : (abs >= 100d ? 0 : 1);
                    trimTrailingZeros = decimals > 0;
                    separator = null;
                }
            }

            double pow = Math.Pow(10d, decimals);
            double rounded = Math.Round(abs * pow, MidpointRounding.AwayFromZero);
            ulong whole = (ulong)Math.Min(Math.Floor(rounded / pow), ulong.MaxValue);
            ulong fraction = decimals > 0 ? (ulong)Math.Max(0d, Math.Round(rounded - whole * pow)) : 0ul;
            if (decimals > 0 && fraction >= (ulong)pow) { whole++; fraction = 0; }

            if (negative && (whole > 0 || fraction > 0)) Append(ref length, '-');
            AppendInteger(ref length, whole, separator);
            if (decimals > 0 && (!trimTrailingZeros || fraction > 0))
            {
                int fracDigits = decimals;
                ulong f = fraction;
                if (trimTrailingZeros)
                    while (fracDigits > 0 && f % 10 == 0) { f /= 10; fracDigits--; }
                if (fracDigits > 0)
                {
                    Append(ref length, '.');
                    for (int d = fracDigits - 1; d >= 0; d--)
                    {
                        ulong div = 1; for (int k = 0; k < d; k++) div *= 10;
                        Append(ref length, (char)('0' + (int)(f / div % 10)));
                    }
                }
            }
            Append(ref length, shortSuffix);
            Append(ref length, suffix);
            return length;
        }

        public int FormatText(string value, string prefix, string suffix)
        {
            int length = 0;
            Append(ref length, prefix);
            Append(ref length, value);
            Append(ref length, suffix);
            return length;
        }

        internal ulong ComputeBufferHash(int length)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < length; i++)
            {
                h ^= buffer[i];
                h *= 1099511628211UL;
            }
            return h == 0 ? 1UL : h;
        }

        private void AppendInteger(ref int length, ulong value, string separator)
        {
            Span<char> digits = stackalloc char[24];
            int count = 0;
            do { digits[count++] = (char)('0' + (int)(value % 10)); value /= 10; } while (value > 0);
            bool group = !string.IsNullOrEmpty(separator);
            for (int i = count - 1; i >= 0; i--)
            {
                Append(ref length, digits[i]);
                if (group && i > 0 && i % 3 == 0) Append(ref length, separator);
            }
        }

        private void Append(ref int length, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            Ensure(length + value.Length);
            value.CopyTo(0, buffer, length, value.Length);
            length += value.Length;
        }

        private void Append(ref int length, char value)
        {
            Ensure(length + 1);
            buffer[length++] = value;
        }

        private void Ensure(int size)
        {
            if (buffer.Length < size) Array.Resize(ref buffer, Mathf.NextPowerOfTwo(size));
        }

        /// <summary>Builds geometry for the first <paramref name="length"/> formatted characters.</summary>
        public bool Build(FloatingTextStyle style, in FloatingTextRequest request, double value, int length,
            FloatingTextGeometry geometry, bool skipIfUnchanged = false)
        {
            if (!style) { geometry.Clear(); return false; }

            var colorByNumber = !request.HasColor && !request.HasGradient && !style.UseGradient
                ? style.GetModule<FloatingTextColorByNumber>() : null;
            Color resolvedColor = request.HasColor ? (Color)request.Color
                : colorByNumber != null ? colorByNumber.EvaluateColor(value) : style.Color;
            Color32 colorKey = resolvedColor;
            ulong hash = ComputeBufferHash(length) ^ ((ulong)(uint)colorKey.r << 32) ^
                         ((ulong)(uint)colorKey.g << 40) ^ ((ulong)(uint)colorKey.b << 48) ^ ((ulong)(uint)colorKey.a << 56);
            if (skipIfUnchanged && geometry.SubMeshCount > 0 && geometry.ContentHash == hash)
            {
                HashSkips++;
                return true;
            }

            geometry.Clear();
            var font = request.FontOverride ? request.FontOverride : style.Font;
            if (!font) font = TMP_Settings.defaultFontAsset;
            if (!font) return false;
            var tmp = Text;
            tmp.font = font;
            // Only apply the style's material override when using the style's own font (never across a language override).
            var material = ReferenceEquals(font, style.Font) && style.MaterialOverride ? style.MaterialOverride : font.material;
            tmp.fontSharedMaterial = material;
            tmp.spriteAsset = style.SpriteAsset;
            tmp.fontSize = style.FontSize;
            tmp.fontStyle = style.FontStyle;
            tmp.characterSpacing = style.CharacterSpacing;
            if (request.HasGradient)
            {
                tmp.color = Color.white;
                tmp.enableVertexGradient = true;
                tmp.colorGradient = request.Gradient;
            }
            else
            {
                tmp.color = resolvedColor;
                tmp.enableVertexGradient = style.UseGradient && !request.HasColor;
                if (tmp.enableVertexGradient) tmp.colorGradient = style.Gradient;
            }
            tmp.SetCharArray(buffer, 0, length);
            tmp.ForceMeshUpdate(true, true);
            HideRenderers();

            var info = tmp.textInfo;
            var meshInfo = info.meshInfo;
            int materials = meshInfo != null ? Math.Min(info.materialCount, meshInfo.Length) : 0;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < materials; i++)
            {
                if (meshInfo[i].vertexCount <= 0) continue;
                var target = geometry.Next();
                target.CopyFrom(meshInfo[i], i == 0 ? material : meshInfo[i].material);
                if (target.VertexCount <= 0) continue;
                geometry.SubMeshCount++;
                for (int v = 0; v < target.VertexCount; v++)
                {
                    var p = target.Vertices[v];
                    if (p.x < minX) minX = p.x; if (p.x > maxX) maxX = p.x;
                    if (p.y < minY) minY = p.y; if (p.y > maxY) maxY = p.y;
                }
            }
            geometry.Bounds = maxX > minX && maxY > minY
                ? new Rect(minX, minY, maxX - minX, maxY - minY)
                : default;
            geometry.ContentHash = hash;
            geometry.Version++;
            return geometry.SubMeshCount > 0;
        }

        // Sub-mesh children (sprites, fallback fonts) are created lazily by TMP; they must never draw.
        private void HideRenderers()
        {
            host.GetComponentsInChildren(true, renderers);
            for (int i = 0; i < renderers.Count; i++) if (renderers[i] && renderers[i].enabled) renderers[i].enabled = false;
            renderers.Clear();
        }

        public void Dispose()
        {
            if (host)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(host);
                else UnityEngine.Object.DestroyImmediate(host);
            }
            host = null; text = null;
        }
    }
}
