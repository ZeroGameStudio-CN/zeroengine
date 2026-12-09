using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Registry of renderers requesting a unified exterior silhouette outline (e.g. multi-part Spine actors).
    /// Zero per-frame scene searches; when empty, <see cref="SpriteRimRendererFeature"/> skips the outline pass.
    /// </summary>
    public static class SpriteSilhouetteOutlineRegistry
    {
        private const int MaxAdditionalLightsPerEntry = 16;

        private static readonly int MaskId = Shader.PropertyToID("_SilhouetteOutlineMask");
        private static readonly int MaskInfoId = Shader.PropertyToID("_SilhouetteOutlineMaskInfo");
        private static readonly int ColorId = Shader.PropertyToID("_SilhouetteOutlineColor");
        private static readonly int ColorScaleId = Shader.PropertyToID("_SilhouetteOutlineColorScale");
        private static readonly int WidthId = Shader.PropertyToID("_SilhouetteOutlineWidth");
        private static readonly int LitId = Shader.PropertyToID("_SilhouetteOutlineLit");
        private static readonly int AmbientId = Shader.PropertyToID("_SilhouetteOutlineAmbient");
        private static readonly int NormalWSId = Shader.PropertyToID("_SilhouetteOutlineNormalWS");
        private static readonly int MainLightAttenId = Shader.PropertyToID("_SilhouetteMainLightAtten");
        private static readonly int AdditionalLightCountId = Shader.PropertyToID("_SilhouetteAdditionalLightCount");
        private static readonly int LightIndices0Id = Shader.PropertyToID("_SilhouetteLightIndices0");
        private static readonly int LightIndices1Id = Shader.PropertyToID("_SilhouetteLightIndices1");
        private static readonly int LightIndices2Id = Shader.PropertyToID("_SilhouetteLightIndices2");
        private static readonly int LightIndices3Id = Shader.PropertyToID("_SilhouetteLightIndices3");

        private static readonly Vector3[] EvalDirs = new Vector3[1];
        private static readonly Color[] EvalColors = new Color[1];

        private static readonly Dictionary<Renderer, OutlineEntry> Entries = new();
        private static readonly List<Renderer> StaleKeys = new();

        public static int ActiveCount => Entries.Count;
        public static int LastDrawnCount { get; internal set; }

        public static void SetOutline(Renderer renderer, Color color, int pixelWidth = 1, bool lit = false, float colorScale = 1f)
        {
            if (!renderer) return;
            if (pixelWidth <= 0 || color.a <= 0.001f || !IsFinite(color) || !float.IsFinite(colorScale) || colorScale <= 0.0001f)
            {
                ClearOutline(renderer);
                return;
            }

            int clampedWidth = Mathf.Clamp(pixelWidth, 1, 4);
            if (Entries.TryGetValue(renderer, out var existing))
            {
                existing.Color = color;
                existing.PixelWidth = clampedWidth;
                existing.Lit = lit;
                existing.ColorScale = colorScale;
                return;
            }

            Entries[renderer] = new OutlineEntry(renderer, color, clampedWidth, lit, colorScale);
        }

        public static void ClearOutline(Renderer renderer)
        {
            if (ReferenceEquals(renderer, null)) return;
            if (!Entries.TryGetValue(renderer, out var entry)) return;
            Entries.Remove(renderer);
            entry.Dispose();
        }

        public static bool TryGetOutline(Renderer renderer, out Color color, out int pixelWidth)
        {
            return TryGetOutline(renderer, out color, out pixelWidth, out _, out _);
        }

        public static bool TryGetOutline(Renderer renderer, out Color color, out int pixelWidth, out bool lit, out float colorScale)
        {
            if (!ReferenceEquals(renderer, null) && Entries.TryGetValue(renderer, out var entry) && entry.Renderer)
            {
                color = entry.Color;
                pixelWidth = entry.PixelWidth;
                lit = entry.Lit;
                colorScale = entry.ColorScale;
                return true;
            }

            color = default;
            pixelWidth = 0;
            lit = false;
            colorScale = 0f;
            return false;
        }

        public static void ClearAll()
        {
            foreach (var pair in Entries)
                pair.Value.Dispose();
            Entries.Clear();
            StaleKeys.Clear();
            LastDrawnCount = 0;
        }

        internal static void Collect(Camera camera, Plane[] planes, LightData lightData, List<OutlineEntry> output)
        {
            output.Clear();
            if (!camera || Entries.Count == 0) return;

            StaleKeys.Clear();
            int cullingMask = camera.cullingMask;

            foreach (var pair in Entries)
            {
                var renderer = pair.Key;
                var entry = pair.Value;
                if (!renderer)
                {
                    StaleKeys.Add(renderer);
                    continue;
                }

                if (!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy)
                    continue;

                if ((cullingMask & (1 << renderer.gameObject.layer)) == 0)
                    continue;

                var bounds = renderer.bounds;
                bounds.Expand(0.25f);
                if (!GeometryUtility.TestPlanesAABB(planes, bounds))
                    continue;

                if (entry.Prepare(camera, lightData))
                    output.Add(entry);
            }

            for (int i = 0; i < StaleKeys.Count; i++)
                ClearOutline(StaleKeys[i]);
            StaleKeys.Clear();
        }

        private static bool IsFinite(Color color) =>
            float.IsFinite(color.r) && float.IsFinite(color.g) && float.IsFinite(color.b) && float.IsFinite(color.a);

        private static void SetPackSlot(ref Vector4 p0, ref Vector4 p1, ref Vector4 p2, ref Vector4 p3, int slot, int value)
        {
            int lane = slot & 3;
            if (slot < 4) p0[lane] = value;
            else if (slot < 8) p1[lane] = value;
            else if (slot < 12) p2[lane] = value;
            else p3[lane] = value;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetPlay() => ClearAll();

        internal sealed class OutlineEntry : IDisposable
        {
            public readonly Renderer Renderer;
            public Color Color;
            public int PixelWidth;
            public bool Lit;
            public float ColorScale;
            public SpriteRimSilhouette Silhouette { get; private set; }
            public Matrix4x4 QuadMatrix { get; private set; }
            public readonly MaterialPropertyBlock PropertyBlock = new();

            internal OutlineEntry(Renderer renderer, Color color, int pixelWidth, bool lit, float colorScale)
            {
                Renderer = renderer;
                Color = color;
                PixelWidth = pixelWidth;
                Lit = lit;
                ColorScale = colorScale;
            }

            internal bool Prepare(Camera camera, LightData lightData)
            {
                if (!Renderer || PixelWidth <= 0 || Color.a <= 0.001f || ColorScale <= 0.0001f) return false;
                Silhouette ??= new SpriteRimSilhouette(Renderer);
                if (!Silhouette.Update(PixelWidth) || Silhouette.ReferenceHandle == null) return false;

                Vector2 localMin = Silhouette.LocalMin;
                Vector2 localSize = Silhouette.LocalSize;
                if (localSize.x <= 0f || localSize.y <= 0f) return false;

                // Place the outline quad at the actor's frontmost local Z (with tiny epsilon) so Spine skeletons
                // with negative zSpacing never self-occlude their own front limbs while foreground scene props still occlude it.
                QuadMatrix = Renderer.localToWorldMatrix * Matrix4x4.TRS(
                    new Vector3(localMin.x, localMin.y, Silhouette.LocalFrontZ - 0.002f),
                    Quaternion.identity,
                    new Vector3(localSize.x, localSize.y, 1f));

                PropertyBlock.Clear();
                PropertyBlock.SetTexture(MaskId, Silhouette.Texture);
                PropertyBlock.SetVector(MaskInfoId, Silhouette.Info);
                PropertyBlock.SetColor(ColorId, Color);
                PropertyBlock.SetFloat(ColorScaleId, ColorScale);
                PropertyBlock.SetFloat(WidthId, PixelWidth);
                PropertyBlock.SetFloat(LitId, Lit ? 1f : 0f);

                if (Lit)
                    PopulateSceneLighting(camera, lightData);

                return true;
            }

            private void PopulateSceneLighting(Camera camera, LightData lightData)
            {
                var worldBounds = Renderer.bounds;
                Vector3 worldNormal = Renderer.worldToLocalMatrix.transpose.MultiplyVector(Vector3.back);
                if (worldNormal.sqrMagnitude < 1e-6f) worldNormal = -camera.transform.forward;
                else worldNormal.Normalize();
                if (Vector3.Dot(worldNormal, camera.transform.position - worldBounds.center) < 0f)
                    worldNormal = -worldNormal;
                PropertyBlock.SetVector(NormalWSId, new Vector4(worldNormal.x, worldNormal.y, worldNormal.z, 0f));

                LightProbes.GetInterpolatedProbe(worldBounds.center, Renderer, out var sh);
                EvalDirs[0] = worldNormal;
                sh.Evaluate(EvalDirs, EvalColors);
                Color ambient = EvalColors[0];
                ambient.r = Mathf.Max(0f, ambient.r);
                ambient.g = Mathf.Max(0f, ambient.g);
                ambient.b = Mathf.Max(0f, ambient.b);
                if (QualitySettings.activeColorSpace == ColorSpace.Gamma)
                    ambient = ambient.gamma;
                PropertyBlock.SetVector(AmbientId, new Vector4(ambient.r, ambient.g, ambient.b, 0f));

                int layerBit = 1 << Renderer.gameObject.layer;
                NativeArray<VisibleLight> visibleLights = lightData.visibleLights;
                int mainLightIndex = lightData.mainLightIndex;
                float mainAtten = 0f;
                if (visibleLights.IsCreated && mainLightIndex >= 0 && mainLightIndex < visibleLights.Length)
                {
                    var mainLight = visibleLights[mainLightIndex].light;
                    if (!mainLight || (mainLight.isActiveAndEnabled && mainLight.intensity > 0f && (mainLight.cullingMask & layerBit) != 0))
                        mainAtten = 1f;
                }
                PropertyBlock.SetFloat(MainLightAttenId, mainAtten);

                int maxAdditional = Mathf.Min(lightData.additionalLightsCount, UniversalRenderPipeline.maxVisibleAdditionalLights);
                Vector4 idx0 = Vector4.zero, idx1 = Vector4.zero, idx2 = Vector4.zero, idx3 = Vector4.zero;
                int found = 0;
                if (maxAdditional > 0 && visibleLights.IsCreated)
                {
                    for (int i = 0, lightIter = 0; i < visibleLights.Length && lightIter < maxAdditional && found < MaxAdditionalLightsPerEntry; i++)
                    {
                        if (i == mainLightIndex) continue;
                        int currentIndex = lightIter++;
                        var vl = visibleLights[i];
                        var lightType = vl.lightType;
                        if (lightType != LightType.Directional && lightType != LightType.Point && lightType != LightType.Spot)
                            continue;
                        var light = vl.light;
                        if (light && (!light.isActiveAndEnabled || light.intensity <= 0f || (light.cullingMask & layerBit) == 0))
                            continue;
                        if (lightType == LightType.Point || lightType == LightType.Spot)
                        {
                            Vector3 lightPos = vl.localToWorldMatrix.GetColumn(3);
                            float reach = vl.range + 0.25f;
                            if (worldBounds.SqrDistance(lightPos) > reach * reach)
                                continue;
                        }
                        SetPackSlot(ref idx0, ref idx1, ref idx2, ref idx3, found++, currentIndex);
                    }
                }
                PropertyBlock.SetFloat(AdditionalLightCountId, found);
                PropertyBlock.SetVector(LightIndices0Id, idx0);
                PropertyBlock.SetVector(LightIndices1Id, idx1);
                PropertyBlock.SetVector(LightIndices2Id, idx2);
                PropertyBlock.SetVector(LightIndices3Id, idx3);
            }

            public void Dispose()
            {
                Silhouette?.Dispose();
                Silhouette = null;
            }
        }
    }
}
