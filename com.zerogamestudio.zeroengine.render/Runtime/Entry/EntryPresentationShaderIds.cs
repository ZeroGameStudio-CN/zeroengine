using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Canonical material property IDs and contract readers for pure-GPU entry grid presentations.
    /// Keeps C# lifecycle timing, blue-capped HDR colors, and shader uniforms synchronized.
    /// </summary>
    public static class EntryPresentationShaderIds
    {
        public const int GridCondenseOff = 0;
        public const int GridCondenseBalanced = 1;
        public const int GridCondenseBloodSurge = 2;

        public const float EntryBlueCap = 0.01171875f; // Exact 3/256 in both float and fp16
        public const float DefaultDurationSeconds = 0.65f;
        public const float DefaultGpuGridSettleAt = 0.94f;
        public static readonly Vector4 DefaultGpuGridTiming = new Vector4(0.16f, 0.68f, 0.14f, 0.12f);
        public static readonly Vector4 DefaultGpuGridPrimaryLinear = new Vector4(1.35f, 0.018f, 0.004f, 1f);
        public static readonly Vector4 DefaultGpuGridHotLinear = new Vector4(3.10f, 0.72f, 0.008f, 1f);

        public static readonly int AlphaClip = Shader.PropertyToID("_AlphaClip");
        public static readonly int EdgeColor = Shader.PropertyToID("_EdgeColor");
        public static readonly int FlashColor = Shader.PropertyToID("_FlashColor");
        public static readonly int EntryGridState = Shader.PropertyToID("_EntryGridState");
        public static readonly int EntryGridBounds = Shader.PropertyToID("_EntryGridBounds");
        public static readonly int EntryGridTiming = Shader.PropertyToID("_EntryGridTiming");
        public static readonly int EntryGridPrimaryColor = Shader.PropertyToID("_EntryGridPrimaryColor");
        public static readonly int EntryGridHotColor = Shader.PropertyToID("_EntryGridHotColor");
        public static readonly int GridFx = Shader.PropertyToID("_GridFx");
        public static readonly int GridBoss = Shader.PropertyToID("_GridBoss");
        public static readonly int GridCondense = Shader.PropertyToID("_GridCondense");
        public static readonly int GatherDuration = Shader.PropertyToID("_GatherSeconds");
        public static readonly int BodyRect = Shader.PropertyToID("_GatherBodyRect");
        public static readonly int SpriteRect = Shader.PropertyToID("_GatherSpriteRect");
        public static readonly int UvBasis = Shader.PropertyToID("_GatherUvBasis");

        private static readonly List<Material> SharedMaterialsProbe = new(4);

        public static bool SupportsGpuEntryStyle(Material styleMaterial) =>
            styleMaterial && styleMaterial.HasProperty(EntryGridTiming) && styleMaterial.HasProperty(GridCondense);

        public static bool SupportsGpuEntryGrid(Material bodyMaterial)
        {
            if (!bodyMaterial || !bodyMaterial.HasProperty(EntryGridState)) return false;
            if (bodyMaterial.HasProperty(AlphaClip) && bodyMaterial.GetFloat(AlphaClip) < 0.5f) return false;
            return true;
        }

        public static bool SupportsGpuEntryGrid(Renderer renderer)
        {
            if (!renderer) return false;
            SharedMaterialsProbe.Clear();
            renderer.GetSharedMaterials(SharedMaterialsProbe);
            bool hasAny = false;
            for (int i = 0; i < SharedMaterialsProbe.Count; i++)
            {
                var mat = SharedMaterialsProbe[i];
                if (!mat) continue;
                hasAny = true;
                if (!SupportsGpuEntryGrid(mat))
                {
                    SharedMaterialsProbe.Clear();
                    return false;
                }
            }
            SharedMaterialsProbe.Clear();
            return hasAny;
        }

        public static bool UsesGpuEntryGrid(Material styleMaterial, Renderer renderer) =>
            SupportsGpuEntryStyle(styleMaterial) && SupportsGpuEntryGrid(renderer);

        public static int ReadGridCondenseTier(Material styleMaterial)
        {
            if (!styleMaterial || !styleMaterial.HasProperty(GridCondense)) return GridCondenseOff;
            float raw = styleMaterial.GetFloat(GridCondense);
            if (!float.IsFinite(raw) || raw <= 0.5f) return GridCondenseOff;
            return Mathf.Clamp(Mathf.RoundToInt(raw), GridCondenseBalanced, GridCondenseBloodSurge);
        }

        public static bool UsesGridCondense(Material styleMaterial) =>
            ReadGridCondenseTier(styleMaterial) > GridCondenseOff;

        public static Vector4 ReadGpuGridTiming(Material styleMaterial)
        {
            if (!styleMaterial || !styleMaterial.HasProperty(EntryGridTiming)) return DefaultGpuGridTiming;
            Vector4 raw = styleMaterial.GetVector(EntryGridTiming);
            if (!float.IsFinite(raw.x) || !float.IsFinite(raw.y) || !float.IsFinite(raw.z) || !float.IsFinite(raw.w))
                return DefaultGpuGridTiming;
            if (raw.x <= 0.001f || raw.y <= raw.x + 0.05f || raw.z <= 0.001f || raw.w <= 0.001f)
                return DefaultGpuGridTiming;
            float t0 = Mathf.Clamp(raw.x, 0.05f, 0.65f);
            float t1 = Mathf.Clamp(raw.y, t0 + 0.08f, 0.88f);
            float t2 = Mathf.Clamp(raw.z, 0.03f, 0.25f);
            float t3 = Mathf.Clamp(raw.w, 0.02f, 0.25f);
            float sum = t1 + t2 + t3;
            if (sum > 0.99f)
            {
                float scale = (0.99f - t1) / Mathf.Max(0.001f, t2 + t3);
                t2 *= scale;
                t3 *= scale;
            }
            return new Vector4(t0, t1, t2, t3);
        }

        public static void ReadGpuGridColors(Material styleMaterial, VisualPalette palette, out Vector4 primaryLinear, out Vector4 hotLinear)
        {
            primaryLinear = styleMaterial && styleMaterial.HasProperty(EdgeColor)
                ? styleMaterial.GetVector(EdgeColor)
                : DefaultGpuGridPrimaryLinear;
            hotLinear = styleMaterial && styleMaterial.HasProperty(FlashColor)
                ? styleMaterial.GetVector(FlashColor)
                : DefaultGpuGridHotLinear;
            primaryLinear.w = 1f;
            hotLinear.w = 1f;

            if (!palette.Monochrome)
            {
                primaryLinear.z = Mathf.Min(primaryLinear.z, EntryBlueCap);
                hotLinear.z = Mathf.Min(hotLinear.z, EntryBlueCap);
                return;
            }
            Vector3 ink = ComputeBlueCappedEntryInk(palette.Ink);
            float pEnergy = Mathf.Max(0f, Mathf.Max(primaryLinear.x, Mathf.Max(primaryLinear.y, primaryLinear.z)));
            float kEnergy = Mathf.Max(0f, Mathf.Max(hotLinear.x, Mathf.Max(hotLinear.y, hotLinear.z)));
            primaryLinear = new Vector4(pEnergy * ink.x, pEnergy * ink.y, Mathf.Min(EntryBlueCap, pEnergy * ink.z), 1f);
            hotLinear = new Vector4(kEnergy * ink.x, kEnergy * ink.y, Mathf.Min(EntryBlueCap, kEnergy * ink.z), 1f);
        }

        public static void ApplyPaletteWithBlueCap(MaterialPropertyBlock properties, VisualPalette palette)
        {
            if (properties == null) return;
            if (!palette.Monochrome)
            {
                palette.Apply(properties);
                return;
            }
            Vector3 ink = ComputeBlueCappedEntryInk(palette.Ink);
            new VisualPalette(true, new Color(ink.x, ink.y, ink.z, 1f)).Apply(properties);
        }

        private static Vector3 ComputeBlueCappedEntryInk(Color rawInk)
        {
            float inkB = Mathf.Max(0.00001f, rawInk.b);
            float scale = Mathf.Min(1f, EntryBlueCap / (3.10f * inkB));
            return new Vector3(Mathf.Max(0f, rawInk.r) * scale, Mathf.Max(0f, rawInk.g) * scale, Mathf.Max(0f, rawInk.b) * scale);
        }

        public static float ReadDuration(Material material, float defaultSeconds = DefaultDurationSeconds)
        {
            float fallback = float.IsFinite(defaultSeconds) && defaultSeconds > 0f
                ? Mathf.Clamp(defaultSeconds, 0.2f, 3f)
                : DefaultDurationSeconds;
            if (!material || !material.HasProperty(GatherDuration)) return fallback;
            float configured = material.GetFloat(GatherDuration);
            return float.IsFinite(configured) && configured > 0f ? Mathf.Clamp(configured, 0.2f, 3f) : fallback;
        }
    }
}
