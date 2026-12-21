using System;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore;

namespace ZeroEngine.UI
{
    /// <summary>Descriptor for one procedural glyph baked into a runtime <see cref="TMP_SpriteAsset"/>.</summary>
    public readonly struct InlineIconGlyphSpec
    {
        public string Name { get; }
        public float BearingYRatio { get; }
        public float AdvanceRatio { get; }
        public float Scale { get; }
        public Action<Texture2D, int, int> DrawCell { get; }

        public InlineIconGlyphSpec(
            string name,
            Action<Texture2D, int, int> drawCell,
            float bearingYRatio = 54f / 64f,
            float advanceRatio = 1f,
            float scale = 1.04f)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Glyph name cannot be null or whitespace.", nameof(name));
            Name = name;
            DrawCell = drawCell ?? throw new ArgumentNullException(nameof(drawCell));
            BearingYRatio = bearingYRatio;
            AdvanceRatio = Mathf.Max(0.1f, advanceRatio);
            Scale = Mathf.Max(0.1f, scale);
        }
    }

    /// <summary>Owns a procedurally built <see cref="TMP_SpriteAsset"/> and its runtime atlas/material.</summary>
    public sealed class ProceduralSpriteAssetHandle : IDisposable
    {
        TMP_SpriteAsset asset;
        Texture2D atlas;
        Material material;
        bool disposed;

        public TMP_SpriteAsset Asset => disposed ? null : asset;
        public Texture2D Atlas => disposed ? null : atlas;
        public Material Material => disposed ? null : material;
        public bool IsDisposed => disposed;

        internal ProceduralSpriteAssetHandle(TMP_SpriteAsset asset, Texture2D atlas, Material material)
        {
            this.asset = asset;
            this.atlas = atlas;
            this.material = material;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            InlineChrome.DestroyRuntimeObject(asset);
            InlineChrome.DestroyRuntimeObject(material);
            InlineChrome.DestroyRuntimeObject(atlas);
            asset = null;
            material = null;
            atlas = null;
        }
    }

    /// <summary>Opt-in builder for crisp procedural SDF <see cref="TMP_SpriteAsset"/> icon sheets.</summary>
    public static class InlineProceduralSpriteAssets
    {
        public const string DefaultStacksIconName = "ze_stacks";
        public const string DefaultTimerIconName = "ze_timer";
        public const string DefaultPulseIconName = "ze_pulse";

        static readonly FieldInfo TmpAssetVersionField =
            typeof(TMP_Asset).GetField("m_Version", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>Builds a disposable <see cref="TMP_SpriteAsset"/> from host-supplied procedural glyph drawers.</summary>
        public static ProceduralSpriteAssetHandle Create(string assetName, IReadOnlyList<InlineIconGlyphSpec> glyphs, int cellSize = 64)
        {
            if (glyphs == null || glyphs.Count == 0)
                throw new ArgumentException("At least one glyph spec is required.", nameof(glyphs));

            int cell = Mathf.Clamp(cellSize, 16, 256);
            Shader shader = ResolveSpriteShader();
            if (!shader)
                return null;

            string safeName = string.IsNullOrWhiteSpace(assetName) ? "ZeroEngine_InlineIcons" : assetName;
            int width = cell * glyphs.Count;
            var atlas = new Texture2D(width, cell, TextureFormat.RGBA32, false)
            {
                name = safeName + "_Atlas",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
            atlas.SetPixels32(new Color32[width * cell]);

            for (int i = 0; i < glyphs.Count; i++)
                glyphs[i].DrawCell?.Invoke(atlas, i * cell, cell);
            atlas.Apply();

            var material = new Material(shader)
            {
                name = safeName + "_Mat",
                hideFlags = HideFlags.HideAndDontSave
            };
            material.SetTexture(ShaderUtilities.ID_MainTex, atlas);

            var asset = ScriptableObject.CreateInstance<TMP_SpriteAsset>();
            asset.name = safeName;
            asset.hideFlags = HideFlags.HideAndDontSave;
            InitializeVersion(asset);
            asset.spriteSheet = atlas;
            asset.material = material;
            asset.hashCode = TMP_TextUtilities.GetSimpleHashCode(asset.name);
            asset.materialHashCode = TMP_TextUtilities.GetSimpleHashCode(material.name);

            for (int i = 0; i < glyphs.Count; i++)
            {
                var spec = glyphs[i];
                var glyph = new TMP_SpriteGlyph(
                    (uint)i,
                    new GlyphMetrics(cell, cell, 0f, cell * spec.BearingYRatio, cell * spec.AdvanceRatio),
                    new GlyphRect(i * cell, 0, cell, cell),
                    spec.Scale,
                    0);
                asset.spriteGlyphTable.Add(glyph);
                var character = new TMP_SpriteCharacter(0xFFFEu, asset, glyph)
                {
                    name = spec.Name,
                    scale = 1f
                };
                asset.spriteCharacterTable.Add(character);
            }

            asset.UpdateLookupTables();
            return new ProceduralSpriteAssetHandle(asset, atlas, material);
        }

        /// <summary>Creates the opt-in built-in 3-icon SDF set (stacks, timer, pulse) using host-chosen names.</summary>
        public static ProceduralSpriteAssetHandle CreateBuiltInTelemetryIcons(
            string stacksName = DefaultStacksIconName,
            string timerName = DefaultTimerIconName,
            string pulseName = DefaultPulseIconName,
            int cellSize = 64,
            string assetName = "ZeroEngine_TelemetryIcons")
        {
            var specs = new[]
            {
                new InlineIconGlyphSpec(stacksName, DrawStacksGlyph, bearingYRatio: 54f / 64f, advanceRatio: 1f, scale: 1.04f),
                new InlineIconGlyphSpec(timerName, DrawTimerGlyph, bearingYRatio: 54f / 64f, advanceRatio: 1f, scale: 1.02f),
                new InlineIconGlyphSpec(pulseName, DrawPulseGlyph, bearingYRatio: 54f / 64f, advanceRatio: 66f / 64f, scale: 1.04f)
            };
            return Create(assetName, specs, cellSize);
        }

        internal static void InitializeVersion(TMP_SpriteAsset asset)
        {
            if (asset)
                TmpAssetVersionField?.SetValue(asset, "1.1.0");
        }

        static Shader ResolveSpriteShader()
        {
            var defaultSprite = InlineChrome.TryGetDefaultSpriteAsset();
            if (defaultSprite && defaultSprite.material)
                return defaultSprite.material.shader;
            return Shader.Find("TextMeshPro/Sprite") ?? Shader.Find("UI/Default");
        }

        public static void DrawStacksGlyph(Texture2D atlas, int offsetX, int cell)
        {
            float half = (cell - 1) * 0.5f;
            float invRadius = 1f / (cell * 0.42f);
            float aa = 1.4f * invRadius;

            for (int y = 0; y < cell; y++)
            {
                float ny = (y - half) * invRadius;
                for (int x = 0; x < cell; x++)
                {
                    float nx = (x - half) * invRadius;
                    float diamondSdf = (Mathf.Abs(nx) / 0.80f + Mathf.Abs(ny - 0.36f) / 0.40f - 1.0f) * 0.42f;
                    float aDiamond = Mathf.Clamp01(0.5f - diamondSdf / aa);

                    float dMid = Mathf.Min(
                        DistSegment(nx, ny, -0.76f, -0.02f, 0f, -0.36f),
                        DistSegment(nx, ny, 0f, -0.36f, 0.76f, -0.02f)) - 0.095f;
                    float aMid = Mathf.Clamp01(0.5f - dMid / aa);

                    float dBot = Mathf.Min(
                        DistSegment(nx, ny, -0.76f, -0.44f, 0f, -0.78f),
                        DistSegment(nx, ny, 0f, -0.78f, 0.76f, -0.44f)) - 0.095f;
                    float aBot = Mathf.Clamp01(0.5f - dBot / aa);

                    float a = Mathf.Max(aDiamond, Mathf.Max(aMid, aBot));
                    if (a > 0.001f)
                        atlas.SetPixel(offsetX + x, y, new Color(1f, 1f, 1f, a));
                }
            }
        }

        public static void DrawTimerGlyph(Texture2D atlas, int offsetX, int cell)
        {
            float half = (cell - 1) * 0.5f;
            float invRadius = 1f / (cell * 0.42f);
            float aa = 1.4f * invRadius;

            for (int y = 0; y < cell; y++)
            {
                float ny = (y - half) * invRadius;
                for (int x = 0; x < cell; x++)
                {
                    float nx = (x - half) * invRadius;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float dRing = Mathf.Abs(r - 0.78f) - 0.105f;
                    float dHand1 = DistSegment(nx, ny, 0f, 0f, 0f, 0.46f) - 0.095f;
                    float dHand2 = DistSegment(nx, ny, 0f, 0f, 0.36f, -0.18f) - 0.095f;
                    float dHub = r - 0.135f;
                    float d = Mathf.Min(Mathf.Min(dRing, dHub), Mathf.Min(dHand1, dHand2));
                    float a = Mathf.Clamp01(0.5f - d / aa);
                    if (a > 0.001f)
                        atlas.SetPixel(offsetX + x, y, new Color(1f, 1f, 1f, a));
                }
            }
        }

        public static void DrawPulseGlyph(Texture2D atlas, int offsetX, int cell)
        {
            float half = (cell - 1) * 0.5f;
            float invRadius = 1f / (cell * 0.42f);
            float aa = 1.4f * invRadius;

            for (int y = 0; y < cell; y++)
            {
                float ny = (y - half) * invRadius;
                for (int x = 0; x < cell; x++)
                {
                    float nx = (x - half) * invRadius;
                    float d1 = DistSegment(nx, ny, -0.84f, 0f, -0.40f, 0f);
                    float d2 = DistSegment(nx, ny, -0.40f, 0f, -0.14f, 0.66f);
                    float d3 = DistSegment(nx, ny, -0.14f, 0.66f, 0.18f, -0.66f);
                    float d4 = DistSegment(nx, ny, 0.18f, -0.66f, 0.42f, 0f);
                    float d5 = DistSegment(nx, ny, 0.42f, 0f, 0.84f, 0f);
                    float d = Mathf.Min(Mathf.Min(Mathf.Min(d1, d2), Mathf.Min(d3, d4)), d5) - 0.115f;
                    float a = Mathf.Clamp01(0.5f - d / aa);
                    if (a > 0.001f)
                        atlas.SetPixel(offsetX + x, y, new Color(1f, 1f, 1f, a));
                }
            }
        }

        static float DistSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float vx = bx - ax;
            float vy = by - ay;
            float wx = px - ax;
            float wy = py - ay;
            float lenSq = vx * vx + vy * vy;
            float t = lenSq > 1e-6f ? Mathf.Clamp01((wx * vx + wy * vy) / lenSq) : 0f;
            float dx = wx - vx * t;
            float dy = wy - vy * t;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
    }
}
