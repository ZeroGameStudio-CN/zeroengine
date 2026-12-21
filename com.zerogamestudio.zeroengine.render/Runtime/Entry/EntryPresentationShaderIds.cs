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

        public const float DefaultDurationSeconds = 0.65f;
        public const float DefaultOverlayRevealAt = 0.365f;
        public const float DefaultOpaqueShellRevealAt = 0.60f;
        public const float DefaultOverlaySettleAt = 0.90f;
        public const float DefaultOpaqueShellSettleAt = 0.94f;
        public static readonly Vector4 DefaultLegacyFlowTiming = new Vector4(0.42f, 0.39f, 0.05f, 0.12f);
        public static readonly Vector4 DefaultFlowCraftTiming = new Vector4(0.22f, 0.56f, 0.06f, 0.36f);

        public static readonly int MainTex = Shader.PropertyToID("_MainTex");
        public static readonly int Fade = Shader.PropertyToID("_Fade");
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

        public static bool SupportsFragments(Material material) =>
            material && material.HasProperty(ChunkMode);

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
