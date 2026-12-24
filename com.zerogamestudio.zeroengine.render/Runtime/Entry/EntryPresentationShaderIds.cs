using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render.Entry
{
    /// <summary>
    /// Canonical material property IDs and contract readers for sprite/mesh entry presentations.
    /// Keeps C# lifecycle timing, fast zero-CPU-upload reveal, and shader uniforms synchronized without hardcoded values.
    /// </summary>
    public static class EntryPresentationShaderIds
    {
        public const int ModeLegacy = 0;
        public const int ModeOverlaySlashRift = 1;
        public const int ModeOpaqueShellSlashRift = 2;

        public const int GridStylePureBlood = 0;
        public const int GridStyleRitualPillar = 1;
        public const int GridStyleRiftSlash = 2;
        public const int GridStyleBloodFlame = 3;
        public const int GridStyleMatrixScan = 4;

        public const int GridCondenseOff = 0;
        public const int GridCondenseBalanced = 1;
        public const int GridCondenseBloodSurge = 2;
        public const int GridCondenseBloodVortexBurst = 3;

        public const int GridSettleFlashOff = 0;
        public const int GridSettleFlashSoftSheen = 1;
        public const int GridSettleFlashRazorSweep = 2;
        public const int GridSettleFlashCombatSnapGlint = 3;

        public const int GridSparkleOff = 0;
        public const int GridSparkleOpeningStar = 1;
        public const int GridSparkleBloodBurst = 2;
        public const int GridSparkleDualGlint = 3;

        public const float EntryBlueCap = 0.01171875f; // Exact 3/256 in both float and fp16
        public const float DefaultDurationSeconds = 0.65f;
        public const float DefaultOverlayRevealAt = 0.365f;
        public const float DefaultOpaqueShellRevealAt = 0.60f;
        public const float DefaultOverlaySettleAt = 0.90f;
        public const float DefaultOpaqueShellSettleAt = 0.94f;
        public const float DefaultGpuGridSettleAt = 0.94f;
        public static readonly Vector4 DefaultLegacyFlowTiming = new Vector4(0.42f, 0.39f, 0.05f, 0.12f);
        public static readonly Vector4 DefaultFlowCraftTiming = new Vector4(0.22f, 0.56f, 0.06f, 0.36f);
        public static readonly Vector4 DefaultGpuGridTiming = new Vector4(0.16f, 0.68f, 0.14f, 0.12f);
        public static readonly Vector4 DefaultGpuGridPrimaryLinear = new Vector4(1.35f, 0.018f, 0.004f, 1f);
        public static readonly Vector4 DefaultGpuGridHotLinear = new Vector4(3.10f, 0.72f, 0.008f, 1f);

        public static readonly int MainTex = Shader.PropertyToID("_MainTex");
        public static readonly int Fade = Shader.PropertyToID("_Fade");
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
        public static readonly int GridStyle = Shader.PropertyToID("_GridStyle");
        public static readonly int GridCondense = Shader.PropertyToID("_GridCondense");
        public static readonly int GridSettleFlash = Shader.PropertyToID("_GridSettleFlash");
        public static readonly int GridSparkle = Shader.PropertyToID("_GridSparkle");
        public static readonly int ChunkMode = Shader.PropertyToID("_GatherChunks");
        public static readonly int Progress = Shader.PropertyToID("_GatherProgress");
        public static readonly int TechStyle = Shader.PropertyToID("_ReconstructStyle");
        public static readonly int FlowGather = Shader.PropertyToID("_FlowGather");
        public static readonly int FlowCraft = Shader.PropertyToID("_FlowCraft");
        public static readonly int FlowTiming = Shader.PropertyToID("_FlowTiming");
        public static readonly int EntryMode = Shader.PropertyToID("_EntryMode");
        public static readonly int LegacyBloodEntryMode = Shader.PropertyToID("_BloodEntryMode");
        public static readonly int BodyRevealAt = Shader.PropertyToID("_BodyRevealAt");
        public static readonly int EntrySettleAt = Shader.PropertyToID("_EntrySettleAt");
        public static readonly int GatherDuration = Shader.PropertyToID("_GatherSeconds");
        public static readonly int Tint = Shader.PropertyToID("_GatherTint");
        public static readonly int WorldScale = Shader.PropertyToID("_GatherWorldScale");
        public static readonly int BodyRect = Shader.PropertyToID("_GatherBodyRect");
        public static readonly int SpriteRect = Shader.PropertyToID("_GatherSpriteRect");
        public static readonly int PixelUnit = Shader.PropertyToID("_GatherPixelUnit");
        public static readonly int UvBasis = Shader.PropertyToID("_GatherUvBasis");
        public static readonly int BodyMesh = Shader.PropertyToID("_GatherBodyMesh");
        public static readonly int GpuProjection = Shader.PropertyToID("_GatherGpuProjection");
        public static readonly int RendererColor = Shader.PropertyToID("_RendererColor");
        public static readonly int Flip = Shader.PropertyToID("_Flip");

        private static readonly List<Material> SharedMaterialsProbe = new(4);

        public static bool SupportsFragments(Material material) =>
            material && material.HasProperty(ChunkMode);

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
            UsesFlowCraft(styleMaterial) && SupportsGpuEntryGrid(renderer);

        public static int ReadGridCondenseTier(Material styleMaterial)
        {
            if (!styleMaterial || !styleMaterial.HasProperty(GridCondense)) return GridCondenseOff;
            float raw = styleMaterial.GetFloat(GridCondense);
            if (!float.IsFinite(raw) || raw <= 0.5f) return GridCondenseOff;
            return Mathf.Clamp(Mathf.RoundToInt(raw), GridCondenseBalanced, GridCondenseBloodVortexBurst);
        }

        public static bool UsesGridCondense(Material styleMaterial) =>
            ReadGridCondenseTier(styleMaterial) > GridCondenseOff;

        public static int ReadGridStyle(Material styleMaterial)
        {
            if (!styleMaterial || !styleMaterial.HasProperty(GridStyle)) return GridStyleRitualPillar;
            float raw = styleMaterial.GetFloat(GridStyle);
            if (!float.IsFinite(raw)) return GridStyleRitualPillar;
            return Mathf.Clamp(Mathf.RoundToInt(raw), GridStylePureBlood, GridStyleMatrixScan);
        }

        public static int ReadGridSettleFlash(Material styleMaterial)
        {
            if (!styleMaterial || !styleMaterial.HasProperty(GridSettleFlash)) return GridSettleFlashOff;
            float raw = styleMaterial.GetFloat(GridSettleFlash);
            if (!float.IsFinite(raw) || raw <= 0.5f) return GridSettleFlashOff;
            return Mathf.Clamp(Mathf.RoundToInt(raw), GridSettleFlashSoftSheen, GridSettleFlashCombatSnapGlint);
        }

        public static int ReadGridSparkle(Material styleMaterial)
        {
            if (!styleMaterial || !styleMaterial.HasProperty(GridSparkle)) return GridSparkleOff;
            float raw = styleMaterial.GetFloat(GridSparkle);
            if (!float.IsFinite(raw) || raw <= 0.5f) return GridSparkleOff;
            return Mathf.Clamp(Mathf.RoundToInt(raw), GridSparkleOpeningStar, GridSparkleDualGlint);
        }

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

        public static int ReadTechStyle(Material material) =>
            material && material.HasProperty(TechStyle) ? Mathf.RoundToInt(material.GetFloat(TechStyle)) : 0;

        public static int ReadEntryMode(Material material)
        {
            if (!material) return ModeLegacy;
            if (material.HasProperty(EntryMode))
            {
                int mode = Mathf.RoundToInt(material.GetFloat(EntryMode));
                return Mathf.Clamp(mode, ModeLegacy, ModeOpaqueShellSlashRift);
            }
            // Compatibility bridge for legacy authored materials that only declare _BloodEntryMode.
            if (material.HasProperty(LegacyBloodEntryMode) && material.GetFloat(LegacyBloodEntryMode) > 0.5f)
                return ModeOpaqueShellSlashRift;
            return ModeLegacy;
        }

        public static bool UsesFastBodyReveal(Material material) =>
            ReadTechStyle(material) == 1 && ReadEntryMode(material) > ModeLegacy;

        public static bool UsesForegroundOverlay(Material material) =>
            UsesFastBodyReveal(material);

        public static bool UsesFlowCraft(Material material) =>
            material && ReadEntryMode(material) == ModeLegacy && ReadTechStyle(material) == 1 &&
            material.HasProperty(FlowGather) && material.GetFloat(FlowGather) > 0.5f &&
            material.HasProperty(FlowCraft) && material.GetFloat(FlowCraft) > 0.5f;

        public static Vector4 ReadFlowTiming(Material material)
        {
            bool flowCraft = UsesFlowCraft(material);
            Vector4 fallback = flowCraft ? DefaultFlowCraftTiming : DefaultLegacyFlowTiming;
            if (!material || !material.HasProperty(FlowTiming)) return fallback;
            Vector4 raw = material.GetVector(FlowTiming);
            if (!float.IsFinite(raw.x) || !float.IsFinite(raw.y) || !float.IsFinite(raw.z) || !float.IsFinite(raw.w))
                return fallback;
            if (raw.x <= 0.0001f && raw.y <= 0.0001f && raw.z <= 0.0001f && raw.w <= 0.0001f)
                return fallback;
            return new Vector4(
                Mathf.Clamp(raw.x, 0.05f, 0.85f),
                Mathf.Clamp(raw.y, 0.05f, 0.90f),
                Mathf.Clamp(raw.z, 0f, 0.30f),
                Mathf.Clamp(raw.w, 0f, 0.95f));
        }

        public static float ComputeFlowArrival(float row, float seed, Vector4 flowTiming) =>
            flowTiming.x + Mathf.Clamp01(row) * flowTiming.y + seed * flowTiming.z;

        public static float ComputeFlowLaunch(float arrival, float row, float seed, float secondary, bool flowCraft, Vector4 flowTiming)
        {
            if (!flowCraft)
                return 0.01f + Mathf.Clamp01(row) * 0.08f + secondary * 0.03f;
            float outerThreshold = 1f - Mathf.Clamp01(flowTiming.w);
            float outer = Mathf.Repeat(seed * 11.71f + secondary, 1f) >= outerThreshold ? 1f : 0f;
            float j = Mathf.Repeat(seed * 7.13f + secondary * 5.31f, 1f);
            return Mathf.Max(0.055f * j, arrival - Mathf.Lerp(0.28f, 0.44f, outer) - 0.06f * j);
        }

        public static float ReadBodyRevealAt(Material material)
        {
            int mode = ReadEntryMode(material);
            float fallback = mode == ModeOverlaySlashRift ? DefaultOverlayRevealAt : DefaultOpaqueShellRevealAt;
            if (!material || !material.HasProperty(BodyRevealAt)) return fallback;
            float configured = material.GetFloat(BodyRevealAt);
            return float.IsFinite(configured) ? Mathf.Clamp(configured, 0.05f, 0.95f) : fallback;
        }

        public static float ReadSettleAt(Material material)
        {
            int mode = ReadEntryMode(material);
            float revealAt = ReadBodyRevealAt(material);
            float fallback = mode == ModeOverlaySlashRift ? DefaultOverlaySettleAt : DefaultOpaqueShellSettleAt;
            if (!material || !material.HasProperty(EntrySettleAt)) return Mathf.Max(revealAt, fallback);
            float configured = material.GetFloat(EntrySettleAt);
            return float.IsFinite(configured) ? Mathf.Clamp(configured, revealAt, 1f) : Mathf.Max(revealAt, fallback);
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
