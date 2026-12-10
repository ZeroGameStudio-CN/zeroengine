using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render.Urp
{
    internal readonly struct SpriteRimNativeSource
    {
        internal readonly Light Light;
        internal readonly float DarkEdgeFill;
        internal readonly Vector4 Shadow;
        internal readonly Matrix4x4 FallbackBox;

        internal SpriteRimNativeSource(Light light, SpriteRimLightSource source, int shadowIndex)
        {
            Light = light;
            DarkEdgeFill = source.DarkEdgeFill;
            Shadow = default;
            FallbackBox = default;
            var origin = light.transform.position;
            if (shadowIndex >= 0)
            {
                Shadow = new Vector4(origin.x, origin.y, origin.z, shadowIndex + 1);
            }
            else if (light.shadows != LightShadows.None && light.shadowStrength > 0 &&
                     source.TryGetFallbackBox(out var worldToBox))
            {
                FallbackBox = worldToBox;
                var localOrigin = worldToBox.MultiplyPoint3x4(origin);
                Shadow = new Vector4(localOrigin.x, localOrigin.y, localOrigin.z, -light.shadowStrength);
            }
        }
    }

    /// <summary>Owns only mask/override draws. Never replaces source materials or writes their property blocks.</summary>
    internal sealed class SpriteRimDraw : IDisposable
    {
        public readonly Renderer Renderer;
        public readonly SpriteRimSilhouette Silhouette;
        public readonly List<Material> Materials = new();
        public readonly List<int> SubmeshIndices = new();
        private readonly Shader shader;
        private readonly bool supportsPrimary;
        private readonly LocalKeyword nativeReferenceKeyword;
        private const int MaximumLights = 4;
        private readonly LightInput[] selected = new LightInput[MaximumLights];
        private readonly Vector4[] rows0 = new Vector4[MaximumLights], rows1 = new Vector4[MaximumLights], rows2 = new Vector4[MaximumLights];
        private readonly Vector4[] colors = new Vector4[MaximumLights], shapes = new Vector4[MaximumLights];
        private readonly Vector4[] powers = new Vector4[MaximumLights], bands = new Vector4[MaximumLights];
        private readonly Vector4[] shadows = new Vector4[MaximumLights];
        private readonly Vector4[] nativeGeometry = new Vector4[MaximumLights];
        private Matrix4x4[] fallbackBoxes;
        private int selectedCount, uploadedCount;
        private bool hasUpload, uploadedNativeReference;
        private Vector4 uploadedWrap;
        private UnityEngine.Object primaryLight, previousPrimaryLight;
        private double primaryTransitionStart;
        private Vector2 primaryAway = Vector2.right;
        private const float PrimarySwitchRatio = 1.2f;
        private const double PrimaryTransitionSeconds = .15;
        private static readonly int SourceId = Shader.PropertyToID("_RimRefActorTexture");
        private static readonly int SourceStId = Shader.PropertyToID("_RimRefActorST");
        private static readonly int CountId = Shader.PropertyToID("_RimEnhanceLightCount");
        private static readonly int WrapId = Shader.PropertyToID("_RimEnhanceInnerWrap");
        private static readonly int Rows0Id = Shader.PropertyToID("_RimEnhanceRows0"), Rows1Id = Shader.PropertyToID("_RimEnhanceRows1"), Rows2Id = Shader.PropertyToID("_RimEnhanceRows2");
        private static readonly int ColorsId = Shader.PropertyToID("_RimEnhanceColors"), ShapesId = Shader.PropertyToID("_RimEnhanceShapes");
        private static readonly int PowersId = Shader.PropertyToID("_RimEnhancePowers"), BandsId = Shader.PropertyToID("_RimEnhanceBands");
        private static readonly int ShadowsId = Shader.PropertyToID("_RimEnhanceShadows");
        private static readonly int FallbackBoxesId = Shader.PropertyToID("_RimEnhanceFallbackBoxes");
        private static readonly int NativeGeometryId = Shader.PropertyToID("_RimNativeGeometry");
        private static readonly int PrimaryWeightsId = Shader.PropertyToID("_RimPrimaryWeights");
        private static readonly int PrimaryDirectionId = Shader.PropertyToID("_RimPrimaryDirection");
        private static readonly int LightPrioritiesId = Shader.PropertyToID("_RimLightPriorities");
        private static readonly int ReferenceBandLimitsId = Shader.PropertyToID("_RimReferenceBandLimits");

        private struct LightInput
        {
            internal UnityEngine.Object Identity;
            internal float Score, Priority, MinimumExposure;
            internal Vector2 Away;
            internal Vector4 Row0, Row1, Row2, Color, Shape, Powers, Shadow, NativeGeometry;
            internal Matrix4x4 FallbackBox;
        }

        internal SpriteRimDraw(Renderer renderer)
        {
            Renderer = renderer; Silhouette = new SpriteRimSilhouette(renderer);
            shader = Resources.Load<Shader>("ZeroEngine/SpriteRimLighting");
            supportsPrimary = shader && shader.FindPropertyIndex("_RimPrimaryWeights") >= 0;
            if (shader) nativeReferenceKeyword = shader.keywordSpace.FindKeyword("ZE_RIM_NATIVE_REFERENCE");
        }

        private void Insert(LightInput value)
        {
            for (int i = 0; i < selectedCount; i++) if (selected[i].Identity == value.Identity) return;
            for (int i = 0; i < MaximumLights; i++)
            {
                if (i < selectedCount && value.Score <= selected[i].Score) continue;
                for (int k = MaximumLights - 1; k > i; k--) selected[k] = selected[k - 1];
                selected[i] = value; selectedCount = Mathf.Min(MaximumLights, selectedCount + 1); break;
            }
        }

        internal bool SelectLights(IReadOnlyList<SpriteRimLight> sources)
        {
            selectedCount = 0;
            if (!Renderer || sources == null) return false;
            var center = Renderer.bounds.center;
            foreach (var light in sources)
            {
                if (!light || !light.TryGetInfluence(center, out var away, out float score, out float priority)) continue;
                var matrix = light.WorldToLight;
                var row0 = matrix.GetRow(0); var row1 = matrix.GetRow(1);
                row0.w += row0.z * light.transform.position.z; row0.z = 0;
                row1.w += row1.z * light.transform.position.z; row1.z = 0;
                var color = light.LightColor;
                priority *= Mathf.Max(color.r, Mathf.Max(color.g, color.b)) * color.a;
                Insert(new LightInput
                {
                    Identity = light, Score = score, Priority = float.IsFinite(priority) ? priority : score,
                    Away = away, MinimumExposure = light.MinimumGlobalExposure,
                    Row0 = row0, Row1 = row1,
                    Color = new Vector4(color.r, color.g, color.b, color.a) * light.Intensity,
                    Shape = new Vector4(light.Shape == LightType.Point ? 0 : light.Shape == LightType.Directional ? 1 : 2,
                        Mathf.Clamp(light.SpotHalfAngle, .1f, 90) * Mathf.Deg2Rad, 0, 0),
                    Powers = new Vector4(Mathf.Max(0, light.LightPower), Mathf.Max(0, light.HorizontalPower),
                        Mathf.Max(0, light.VerticalPower), Mathf.Max(0, light.RangePower))
                });
            }
            return selectedCount > 0;
        }

        internal bool SelectLights(List<SpriteRimNativeSource> sources)
        {
            selectedCount = 0;
            if (!Renderer) return false;
            var position = Renderer.bounds.center;
            int layerMask = 1 << Renderer.gameObject.layer;
            foreach (var source in sources)
            {
                var light = source.Light;
                if ((light.cullingMask & layerMask) == 0) continue;
                var origin = light.transform.position;
                var toward = origin - position;
                var away = new Vector2(-toward.x, -toward.y).normalized;
                // A native light directly behind the actor has no XY direction.
                // Keep it selected: the shader resolves its back-facing contour per art cell.
                float range = Mathf.Max(.001f, light.range);
                float inverseRange = 1 / range;
                float attenuation = Mathf.Clamp01(1 - toward.sqrMagnitude * (inverseRange * inverseRange));
                attenuation *= attenuation;
                float outer = 0, inner = 1;
                if (light.type == LightType.Spot)
                {
                    outer = Mathf.Cos(light.spotAngle * .5f * Mathf.Deg2Rad);
                    inner = Mathf.Cos(light.innerSpotAngle * .5f * Mathf.Deg2Rad);
                    attenuation *= Mathf.InverseLerp(outer, inner, Vector3.Dot(light.transform.forward, -toward.normalized));
                }
                var color = light.color;
                float peak = Mathf.Max(color.r, Mathf.Max(color.g, color.b));
                float priority = attenuation * light.intensity * peak;
                float score = Mathf.Clamp01(priority);
                if (!float.IsFinite(score) || score <= 0) continue;
                var matrix = Matrix4x4.Scale(Vector3.one * inverseRange) *
                    Matrix4x4.TRS(origin, light.transform.rotation, Vector3.one).inverse;
                Insert(new LightInput
                {
                    Identity = light, Score = score, Priority = float.IsFinite(priority) ? priority : score, Away = away, MinimumExposure = 1,
                    Row0 = matrix.GetRow(0), Row1 = matrix.GetRow(1), Row2 = matrix.GetRow(2),
                    // Keep hue separate from HDR intensity; native coverage is bounded in the shader.
                    Color = new Vector4(color.r / Mathf.Max(1, peak), color.g / Mathf.Max(1, peak), color.b / Mathf.Max(1, peak), light.intensity),
                    Shape = new Vector4(light.type == LightType.Point ? 3 : 4, outer, inner, source.DarkEdgeFill),
                    Shadow = source.Shadow,
                    NativeGeometry = new Vector4(origin.x, origin.y, origin.z, inverseRange),
                    FallbackBox = source.FallbackBox,
                    // Preserve the center's projected magnitude as well as its direction.
                    // Normalizing XY alone makes a tiny center offset become a full inner-wrap direction.
                    Powers = new Vector4(1, new Vector2(toward.x, toward.y).magnitude / Mathf.Max(toward.magnitude, .00001f), 0, 0)
                });
            }
            return selectedCount > 0;
        }

        private Vector4 UpdatePrimary()
        {
            int best = 0, current = -1, previous = -1;
            for (int i = 0; i < selectedCount; i++)
            {
                if (selected[i].Priority > selected[best].Priority) best = i;
                if (selected[i].Identity == primaryLight) current = i;
                if (selected[i].Identity == previousPrimaryLight) previous = i;
            }
            double now = Application.isPlaying ? Time.unscaledTimeAsDouble : Time.realtimeSinceStartupAsDouble;
            // Retain the current light through small fluctuations, including ties
            // when both lights have already reached the profile's response limit.
            if (current < 0 || selectedCount == 1)
            {
                primaryLight = selected[best].Identity; current = best;
                previousPrimaryLight = null; previous = -1;
            }
            else if (previous < 0 && best != current && selected[best].Priority > selected[current].Priority * PrimarySwitchRatio)
            {
                previousPrimaryLight = primaryLight; previous = current;
                primaryLight = selected[best].Identity; current = best; primaryTransitionStart = now;
            }
            float t = previous < 0 ? 1 : Mathf.SmoothStep(0, 1, (float)((now - primaryTransitionStart) / PrimaryTransitionSeconds));
            var weights = Vector4.zero; weights[current] = t;
            if (previous >= 0)
            {
                weights[previous] = 1 - t;
                if (t >= 1) previousPrimaryLight = null;
            }
            var key = selected[current];
            if (key.Away.sqrMagnitude > .0001f && (key.Shape.x < 2.5f || key.Powers.y >= .2f)) primaryAway = key.Away;
            return weights;
        }

        internal bool Update(SpriteRimLightingProfile profile, MaterialPropertyBlock projected = null)
        {
            if (!Renderer || selectedCount == 0 || (projected == null && (!shader || !shader.isSupported))) return false;
            int padding = Mathf.CeilToInt(Mathf.Max(profile.WeakDistance, profile.StrongDistance) + Mathf.Abs(profile.StrongScale));
            if (!Silhouette.Update(Mathf.Max(1, padding), requireSourceDepth: projected == null) ||
                (projected == null && !Silhouette.SupportsDepthComposite)) return false;
            int count = Silhouette.EligibleSubmeshCount;
            int changes = !hasUpload || (projected == null && Materials.Count != count) ? -1 : 0;
            if (projected == null)
            {
                while (Materials.Count < count) Materials.Add(new Material(shader) { hideFlags = HideFlags.HideAndDontSave });
                while (Materials.Count > count)
                { int i = Materials.Count - 1; CoreUtils.Destroy(Materials[i]); Materials.RemoveAt(i); }
            }
            var axisX = ((Vector3)Silhouette.WorldToMask.GetRow(0)).normalized;
            var axisY = ((Vector3)Silhouette.WorldToMask.GetRow(1)).normalized;
            bool usePrimary = profile.ReferenceEdgeResponse && supportsPrimary;
            bool useNativeReference = usePrimary && nativeReferenceKeyword.isValid && selected[0].Shape.x > 2.5f;
            var primaryWeights = usePrimary ? UpdatePrimary() : Vector4.zero;
            var primaryDirection = new Vector4(Vector2.Dot(primaryAway, new Vector2(axisX.x, axisX.y)),
                primaryAway.x, axisX.x, axisY.x);
            var referenceBandLimits = new Vector4(profile.WeakDistance, profile.StrongDistance,
                profile.StrongScale, Mathf.Clamp(profile.MinimumExposure, .01f, 1));
            var lightPriorities = Vector4.zero;
            float total = 0, weightedExposure = 0;
            for (int i = 0; i < selectedCount; i++)
            {
                var input = selected[i];
                lightPriorities[i] = input.Priority;
                float response = Mathf.Pow(input.Score, Mathf.Max(.001f, profile.ResponsePower));
                float distance = Mathf.Lerp(profile.WeakDistance, profile.StrongDistance, response);
                var away = new Vector3(input.Away.x, input.Away.y, 0);
                UpdateData(rows0, i, input.Row0, 1, ref changes); UpdateData(rows1, i, input.Row1, 2, ref changes);
                UpdateData(rows2, i, input.Row2, 4, ref changes); UpdateData(colors, i, input.Color, 8, ref changes);
                UpdateData(shapes, i, input.Shape, 16, ref changes);
                // Native falloff is geometric. Carry the band's width, center projection and
                // world-XY direction so the shader can exclude shadowed light from its style mix.
                UpdateData(powers, i, input.Shape.x > 2.5f ? new Vector4(distance, input.Powers.y, input.Away.x, input.Away.y) : input.Powers, 32, ref changes);
                UpdateData(shadows, i, input.Shadow, 256, ref changes);
                UpdateData(nativeGeometry, i, input.NativeGeometry, 1024, ref changes);
                if (input.Shadow.w < 0)
                {
                    fallbackBoxes ??= new Matrix4x4[MaximumLights];
                    if (!fallbackBoxes[i].Equals(input.FallbackBox))
                    {
                        fallbackBoxes[i] = input.FallbackBox;
                        changes |= 512;
                    }
                }
                UpdateData(bands, i, new Vector4(Vector3.Dot(away, axisX) * distance, Vector3.Dot(away, axisY) * distance,
                    Mathf.Lerp(0, profile.StrongScale, response), response), 64, ref changes);
                total += input.Score; weightedExposure += input.MinimumExposure * input.Score;
            }
            var wrap = new Vector4(Mathf.Clamp(profile.InnerWrapWidth, 1, 4), Mathf.Clamp(profile.InnerWrapStrength, 0, .35f),
                float.IsFinite(profile.DarkEdgeBrightness) ? Mathf.Clamp(profile.DarkEdgeBrightness, .01f, 1f) : 1f,
                1f / Mathf.Max(.001f, profile.ResponsePower));
            if (!uploadedWrap.Equals(wrap)) { uploadedWrap = wrap; changes |= 128; }
            float exposure = Mathf.Lerp(1, Mathf.Clamp(profile.MinimumExposure * weightedExposure / Mathf.Max(total, .000001f), .01f, 1), selected[0].Score);
            var style = new Vector4(exposure, Mathf.Max(.01f, profile.MaximumLight), Mathf.Clamp01(profile.Strength),
                (profile.GammaBlend && QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0) + (profile.LimitAddedHdr ? 2 : 0));
            var edge = profile.EdgeTint; var inner = profile.InnerTint;
            var edgeVector = new Vector4(edge.r, edge.g, edge.b, edge.a);
            var innerVector = new Vector4(inner.r, inner.g, inner.b, inner.a);
            if (projected != null)
            {
                projected.SetTexture("_RimRefMask", Silhouette.Texture);
                projected.SetVector("_RimRefRow0", Silhouette.WorldToMask.GetRow(0));
                projected.SetVector("_RimRefRow1", Silhouette.WorldToMask.GetRow(1));
                projected.SetVector("_RimRefMaskInfo", Silhouette.Info);
                projected.SetVector("_RimRefFrame", Silhouette.ReferenceFrame);
                projected.SetVector("_RimRefStyle", style);
                projected.SetVector("_RimRefEdgeTint", edgeVector);
                projected.SetVector("_RimRefInnerTint", innerVector);
                projected.SetInt(CountId, selectedCount);
                projected.SetVector(WrapId, uploadedWrap);
                projected.SetVectorArray(Rows0Id, rows0);
                projected.SetVectorArray(Rows1Id, rows1);
                projected.SetVectorArray(Rows2Id, rows2);
                projected.SetVectorArray(ColorsId, colors);
                projected.SetVectorArray(ShapesId, shapes);
                projected.SetVectorArray(PowersId, powers);
                projected.SetVectorArray(BandsId, bands);
                projected.SetVectorArray(ShadowsId, shadows);
                if (fallbackBoxes != null) projected.SetMatrixArray(FallbackBoxesId, fallbackBoxes);
                return true;
            }
            var center = Renderer.bounds.center;
            foreach (var material in Materials)
            {
                if ((changes == -1 || uploadedNativeReference != useNativeReference) &&
                    nativeReferenceKeyword.isValid && material.shader == shader)
                    material.SetKeyword(in nativeReferenceKeyword, useNativeReference);
                if (usePrimary)
                {
                    material.SetVector(PrimaryWeightsId, primaryWeights);
                    material.SetVector(PrimaryDirectionId, primaryDirection);
                    material.SetVector(LightPrioritiesId, lightPriorities);
                    material.SetVector(ReferenceBandLimitsId, referenceBandLimits);
                }
                material.SetTexture("_RimRefMask", Silhouette.Texture);
                material.SetVector("_RimRefRow0", Silhouette.WorldToMask.GetRow(0));
                material.SetVector("_RimRefRow1", Silhouette.WorldToMask.GetRow(1));
                material.SetVector("_RimRefMaskInfo", Silhouette.Info); material.SetVector("_RimRefFrame", Silhouette.ReferenceFrame);
                material.SetVector("_RimRefCenterWS", new Vector4(center.x, center.y, center.z, 0));
                material.SetVector("_RimRefStyle", style);
                material.SetVector("_RimRefEdgeTint", edgeVector);
                material.SetVector("_RimRefInnerTint", innerVector);
                material.SetFloat("_RimReferenceEdgeResponse", profile.ReferenceEdgeResponse ? 1 : 0);
                material.SetFloat("_RimEnhanceContourStrength", !profile.ReferenceEdgeResponse && float.IsFinite(profile.ContourStrength) ? Mathf.Clamp01(profile.ContourStrength) : 0);
                if (changes == -1 || uploadedCount != selectedCount) material.SetInt(CountId, selectedCount);
                if ((changes & 1) != 0) material.SetVectorArray(Rows0Id, rows0);
                if ((changes & 2) != 0) material.SetVectorArray(Rows1Id, rows1);
                if ((changes & 4) != 0) material.SetVectorArray(Rows2Id, rows2);
                if ((changes & 8) != 0) material.SetVectorArray(ColorsId, colors);
                if ((changes & 16) != 0) material.SetVectorArray(ShapesId, shapes);
                if ((changes & 32) != 0) material.SetVectorArray(PowersId, powers);
                if ((changes & 64) != 0) material.SetVectorArray(BandsId, bands);
                if ((changes & 128) != 0) material.SetVector(WrapId, uploadedWrap);
                if ((changes & 256) != 0) material.SetVectorArray(ShadowsId, shadows);
                if ((changes & 512) != 0 && fallbackBoxes != null) material.SetMatrixArray(FallbackBoxesId, fallbackBoxes);
                if ((changes & 1024) != 0) material.SetVectorArray(NativeGeometryId, nativeGeometry);
            }
            hasUpload = count > 0; uploadedCount = selectedCount; uploadedNativeReference = useNativeReference;
            SubmeshIndices.Clear();
            for (int i = 0; i < count; i++)
            {
                SubmeshIndices.Add(Silhouette.GetEligibleSubmeshIndex(i));
                var texture = Silhouette.GetEligibleSourceTexture(i, out var st);
                Materials[i].SetTexture(SourceId, texture);
                Materials[i].SetVector(SourceStId, st);
            }
            return count > 0;
        }

        private static void UpdateData(Vector4[] data, int index, Vector4 value, int flag, ref int changes)
        {
            if (data[index].Equals(value)) return;
            data[index] = value; changes |= flag;
        }

        public void Dispose()
        {
            foreach (var material in Materials) if (material) CoreUtils.Destroy(material);
            Materials.Clear(); SubmeshIndices.Clear(); Silhouette.Dispose();
            primaryLight = previousPrimaryLight = null;
        }
    }
}
