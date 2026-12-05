using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Ref-counted registry of actor renderers guarded against white-highlight Bloom blowout.
    /// Zero per-frame scene searches; consumers enroll active renderers directly or via
    /// <see cref="CharacterHighlightGuardBinding"/>. When no shader allowlist is configured,
    /// all opaque/alpha-tested materials (&lt;= <see cref="RenderQueue.GeometryLast"/>) on
    /// registered renderers are eligible.
    /// </summary>
    public static class CharacterHighlightGuardRegistry
    {
        private const int MaxCachedShaders = 256;

        private static readonly Dictionary<Renderer, int> RefCounts = new();
        private static readonly List<Renderer> StaleKeys = new();
        private static readonly List<Material> TempMaterials = new(4);
        private static readonly HashSet<string> SupportedShaderNames = new(StringComparer.Ordinal);
        private static readonly Dictionary<Shader, bool> ShaderSupportCache = new();

        public static bool? SessionEnabledOverride { get; set; }
        public static bool? SessionRestoreEnabledOverride { get; set; }
        public static int Generation { get; private set; } = 1;
        public static bool IsEffectivelyEnabled => SessionEnabledOverride ?? true;
        public static bool IsRestoreEffectivelyEnabled(bool featureDefault) => SessionRestoreEnabledOverride ?? featureDefault;
        public static int RegisteredCount => RefCounts.Count;
        public static bool HasShaderFilter => SupportedShaderNames.Count > 0;

        public static void AddSupportedShaderName(string shaderName)
        {
            if (string.IsNullOrWhiteSpace(shaderName)) return;
            if (SupportedShaderNames.Add(shaderName))
                ShaderSupportCache.Clear();
        }

        public static void SetSupportedShaderNames(IEnumerable<string> shaderNames)
        {
            SupportedShaderNames.Clear();
            ShaderSupportCache.Clear();
            if (shaderNames == null) return;
            foreach (var shaderName in shaderNames)
            {
                if (!string.IsNullOrWhiteSpace(shaderName))
                    SupportedShaderNames.Add(shaderName);
            }
        }

        public static void ClearSupportedShaderNames()
        {
            if (SupportedShaderNames.Count == 0) return;
            SupportedShaderNames.Clear();
            ShaderSupportCache.Clear();
        }

        public static void Register(Renderer renderer)
        {
            if (!renderer) return;
            RefCounts[renderer] = RefCounts.TryGetValue(renderer, out int count) ? count + 1 : 1;
        }

        public static void Unregister(Renderer renderer)
        {
            if (ReferenceEquals(renderer, null)) return;
            if (!RefCounts.TryGetValue(renderer, out int count)) return;
            if (count <= 1) RefCounts.Remove(renderer);
            else RefCounts[renderer] = count - 1;
        }

        public static bool IsSupportedShader(Shader shader)
        {
            if (!shader) return false;
            if (SupportedShaderNames.Count == 0) return true;
            if (ShaderSupportCache.TryGetValue(shader, out bool supported)) return supported;
            supported = SupportedShaderNames.Contains(shader.name);
            if (ShaderSupportCache.Count >= MaxCachedShaders) ShaderSupportCache.Clear();
            ShaderSupportCache[shader] = supported;
            return supported;
        }

        public static bool IsSupportedMaterial(Material material)
        {
            return material && material.renderQueue <= (int)RenderQueue.GeometryLast && IsSupportedShader(material.shader);
        }

        public static bool IsGuardEligibleRenderer(Renderer renderer)
        {
            if (!renderer || !renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy)
                return false;
            if (renderer is SpriteRenderer sprite && !sprite.sprite)
                return false;
            return HasAnySupportedMaterial(renderer);
        }

        internal static void CollectVisible(Camera camera, Plane[] frustumPlanes, List<Renderer> output)
        {
            output.Clear();
            if (!camera || RefCounts.Count == 0) return;

            StaleKeys.Clear();
            int cullingMask = camera.cullingMask;

            foreach (var pair in RefCounts)
            {
                var renderer = pair.Key;
                if (!renderer)
                {
                    StaleKeys.Add(renderer);
                    continue;
                }

                if (!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy)
                    continue;

                if ((cullingMask & (1 << renderer.gameObject.layer)) == 0)
                    continue;

                if (renderer is SpriteRenderer sprite && !sprite.sprite)
                    continue;

                if (frustumPlanes != null && !GeometryUtility.TestPlanesAABB(frustumPlanes, renderer.bounds))
                    continue;

                if (HasAnySupportedMaterial(renderer))
                    output.Add(renderer);
            }

            for (int i = 0; i < StaleKeys.Count; i++)
                RefCounts.Remove(StaleKeys[i]);
            StaleKeys.Clear();
        }

        internal static bool HasAnySupportedMaterial(Renderer renderer)
        {
            TempMaterials.Clear();
            try
            {
                renderer.GetSharedMaterials(TempMaterials);
                for (int i = 0; i < TempMaterials.Count; i++)
                {
                    if (IsSupportedMaterial(TempMaterials[i])) return true;
                }
                return false;
            }
            finally
            {
                TempMaterials.Clear();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetPlay()
        {
            RefCounts.Clear();
            StaleKeys.Clear();
            TempMaterials.Clear();
            ShaderSupportCache.Clear();
            SessionEnabledOverride = null;
            SessionRestoreEnabledOverride = null;
            Generation = Generation == int.MaxValue ? 1 : Generation + 1;
        }
    }
}
