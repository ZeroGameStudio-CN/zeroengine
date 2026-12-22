using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Portable 2D XZ surface influence baker for hub/room floors (snow, petals, water reflections, dust).
    /// Merges room anchor rules, theme-local static spots, and dynamically placed decoration emitters
    /// into two compact linear RGBA32 runtime textures plus CPU sampling arrays.
    /// Zero per-frame allocation; zero hardcoded scene coordinates in HLSL.
    /// </summary>
    public sealed class SurfaceInfluenceMap : IDisposable
    {
        public static readonly int BounceAOTexId = Shader.PropertyToID("_HubSurfaceBounceAOTex");
        public static readonly int InfluenceTexId = Shader.PropertyToID("_HubSurfaceInfluenceTex");
        public static readonly int InfluenceBoundsId = Shader.PropertyToID("_HubSurfaceInfluenceBounds");

        private const float BounceHdrEncodingScale = 2.0f;

        private readonly Rect _worldRectXZ;
        private readonly int _width;
        private readonly int _height;
        private readonly float[] _removalField;
        private readonly float[] _additionField;
        private readonly float[] _aoField;
        private Texture2D _bounceAOTexture;
        private Texture2D _influenceTexture;
        private bool _disposed;

        public Rect WorldRectXZ => _worldRectXZ;
        public int Width => _width;
        public int Height => _height;
        public bool IsDisposed => _disposed;

        public Vector4 ShaderBoundsVector => new Vector4(
            _worldRectXZ.xMin,
            _worldRectXZ.yMin,
            1f / Mathf.Max(0.001f, _worldRectXZ.width),
            1f / Mathf.Max(0.001f, _worldRectXZ.height));

        public Texture2D BounceAOTexture => _bounceAOTexture;
        public Texture2D InfluenceTexture => _influenceTexture;

        private SurfaceInfluenceMap(
            Rect worldRectXZ,
            int width,
            int height,
            float[] removalField,
            float[] additionField,
            float[] aoField,
            Texture2D bounceAOTexture,
            Texture2D influenceTexture)
        {
            _worldRectXZ = worldRectXZ;
            _width = width;
            _height = height;
            _removalField = removalField;
            _additionField = additionField;
            _aoField = aoField;
            _bounceAOTexture = bounceAOTexture;
            _influenceTexture = influenceTexture;
        }

        public static float ResolveWorldZ(Transform origin, float localZ) =>
            origin != null ? origin.TransformPoint(new Vector3(0f, 0f, localZ)).z : localZ;

        public static SurfaceInfluenceMap Bake(
            Rect worldRectXZ,
            IReadOnlyList<SurfaceInfluenceAnchor> anchors,
            IReadOnlyList<SurfaceInfluenceRule> rules,
            IReadOnlyList<SurfaceInfluenceEmitter> localEmitters,
            IReadOnlyList<SurfaceInfluenceEmitter> worldEmitters,
            SurfaceInfluenceBakeSettings settings,
            Transform roomTransform = null)
        {
            int width = settings.ClampedWidth;
            int height = settings.ClampedHeight;
            float smoothK = settings.ClampedSmoothUnionK;

            bool backLipEnabled = settings.enableBackWalkwayLipAO;
            float backLipZ = ResolveWorldZ(roomTransform, settings.backWalkwayLipLocalZ);
            float backLipStrength = Mathf.Clamp(settings.backWalkwayLipAOStrength, 0f, 0.5f);

            bool laneEnabled = settings.enableWalkLaneCompaction;
            float laneZ = ResolveWorldZ(roomTransform, settings.walkLaneCenterLocalZ);
            float laneInvHalfW = 1f / settings.ClampedWalkLaneHalfWidth;

            int pixelCount = width * height;
            var bounceAO = new Color32[pixelCount];
            var influence = new Color32[pixelCount];
            var removalField = new float[pixelCount];
            var additionField = new float[pixelCount];
            var aoField = new float[pixelCount];

            // Pre-pair resolved anchors with matching rules so the pixel loop does zero string comparisons.
            var activePairs = new List<(Vector2 worldXZ, SurfaceInfluenceRule rule)>();
            if (anchors != null && rules != null && rules.Count > 0)
            {
                for (int a = 0; a < anchors.Count; a++)
                {
                    SurfaceInfluenceAnchor anchor = anchors[a];
                    if (string.IsNullOrWhiteSpace(anchor.AnchorTag))
                        continue;

                    var posXZ = new Vector2(anchor.WorldPosition.x, anchor.WorldPosition.z);
                    for (int r = 0; r < rules.Count; r++)
                    {
                        SurfaceInfluenceRule rule = rules[r];
                        if (!string.IsNullOrWhiteSpace(rule.anchorTag) &&
                            string.Equals(rule.anchorTag, anchor.AnchorTag, StringComparison.OrdinalIgnoreCase))
                        {
                            activePairs.Add((posXZ, rule));
                        }
                    }
                }
            }

            int expectedEmitters = (localEmitters != null ? localEmitters.Count : 0)
                                 + (worldEmitters != null ? worldEmitters.Count : 0);
            var activeEmitters = new List<(Vector2 worldXZ, SurfaceInfluenceEmitter emitter)>(expectedEmitters);

            if (localEmitters != null)
            {
                for (int s = 0; s < localEmitters.Count; s++)
                {
                    SurfaceInfluenceEmitter spot = localEmitters[s];
                    Vector3 worldPos = roomTransform != null
                        ? roomTransform.TransformPoint(new Vector3(spot.positionXZ.x, 0f, spot.positionXZ.y))
                        : new Vector3(spot.positionXZ.x, 0f, spot.positionXZ.y);
                    activeEmitters.Add((new Vector2(worldPos.x, worldPos.z), spot));
                }
            }

            if (worldEmitters != null)
            {
                for (int s = 0; s < worldEmitters.Count; s++)
                {
                    SurfaceInfluenceEmitter spot = worldEmitters[s];
                    activeEmitters.Add((spot.positionXZ, spot));
                }
            }

            float minX = worldRectXZ.xMin;
            float minZ = worldRectXZ.yMin;
            float spanX = Mathf.Max(0.001f, worldRectXZ.width);
            float spanZ = Mathf.Max(0.001f, worldRectXZ.height);
            int pairCount = activePairs.Count;
            int emitterCount = activeEmitters.Count;

            for (int py = 0; py < height; py++)
            {
                float v = (py + 0.5f) / height;
                float wz = minZ + v * spanZ;

                float backLipAO = 0f;
                if (backLipEnabled && backLipStrength > 0.0001f)
                {
                    float dz = (wz - backLipZ) * 1.15f;
                    backLipAO = Mathf.Exp(-(dz * dz)) * backLipStrength;
                }

                float laneCompact = 0f;
                if (laneEnabled)
                {
                    float dz = (wz - laneZ) * laneInvHalfW;
                    laneCompact = Mathf.Exp(-(dz * dz));
                }

                int rowOffset = py * width;
                for (int px = 0; px < width; px++)
                {
                    float u = (px + 0.5f) / width;
                    float wx = minX + u * spanX;

                    float br = 0f, bg = 0f, bb = 0f;
                    float ao = backLipAO;
                    float removal = 0f;
                    float addition = 0f;

                    for (int i = 0; i < pairCount; i++)
                    {
                        var (axz, rule) = activePairs[i];

                        if (rule.contactAO > 0.001f && rule.aoRadiusXZ.x > 0.01f && rule.aoRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - (axz.x + rule.aoOffsetXZ.x)) / rule.aoRadiusXZ.x;
                            float dz = (wz - (axz.y + rule.aoOffsetXZ.y)) / rule.aoRadiusXZ.y;
                            float g = Mathf.Exp(-(dx * dx + dz * dz)) * rule.contactAO;
                            ao = Mathf.Min(1f, Mathf.Max(ao, g) + Mathf.Min(ao, g) * 0.25f);
                        }

                        if (rule.coverageRemoval > 0.001f && rule.removalRadiusXZ.x > 0.01f && rule.removalRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - (axz.x + rule.removalOffsetXZ.x)) / rule.removalRadiusXZ.x;
                            float dz = (wz - (axz.y + rule.removalOffsetXZ.y)) / rule.removalRadiusXZ.y;
                            float g = Mathf.Exp(-(dx * dx + dz * dz)) * rule.coverageRemoval;
                            removal = SmoothMax(removal, g, smoothK);
                        }

                        if (rule.coverageAddition > 0.001f && rule.additionRadiusXZ.x > 0.01f && rule.additionRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - (axz.x + rule.additionOffsetXZ.x)) / rule.additionRadiusXZ.x;
                            float dz = (wz - (axz.y + rule.additionOffsetXZ.y)) / rule.additionRadiusXZ.y;
                            float g = Mathf.Exp(-(dx * dx + dz * dz)) * rule.coverageAddition;
                            addition = SmoothMax(addition, g, smoothK);
                        }

                        if (rule.innerBounceIntensity > 0.001f && rule.innerBounceRadiusXZ.x > 0.01f && rule.innerBounceRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - (axz.x + rule.innerBounceOffsetXZ.x)) / rule.innerBounceRadiusXZ.x;
                            float dz = (wz - (axz.y + rule.innerBounceOffsetXZ.y)) / rule.innerBounceRadiusXZ.y;
                            float w = Mathf.Exp(-(dx * dx + dz * dz)) * rule.innerBounceIntensity;
                            br += rule.innerBounceColor.r * w;
                            bg += rule.innerBounceColor.g * w;
                            bb += rule.innerBounceColor.b * w;
                        }

                        if (rule.outerBounceIntensity > 0.001f && rule.outerBounceRadiusXZ.x > 0.01f && rule.outerBounceRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - (axz.x + rule.outerBounceOffsetXZ.x)) / rule.outerBounceRadiusXZ.x;
                            float dz = (wz - (axz.y + rule.outerBounceOffsetXZ.y)) / rule.outerBounceRadiusXZ.y;
                            float w = Mathf.Exp(-(dx * dx + dz * dz)) * rule.outerBounceIntensity;
                            br += rule.outerBounceColor.r * w;
                            bg += rule.outerBounceColor.g * w;
                            bb += rule.outerBounceColor.b * w;
                        }
                    }

                    for (int s = 0; s < emitterCount; s++)
                    {
                        var (sxz, spot) = activeEmitters[s];

                        if (spot.contactAO > 0.001f && spot.aoRadiusXZ.x > 0.01f && spot.aoRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - sxz.x) / spot.aoRadiusXZ.x;
                            float dz = (wz - sxz.y) / spot.aoRadiusXZ.y;
                            float g = Mathf.Exp(-(dx * dx + dz * dz)) * spot.contactAO;
                            ao = Mathf.Min(1f, Mathf.Max(ao, g) + Mathf.Min(ao, g) * 0.25f);
                        }

                        if (spot.coverageRemoval > 0.001f && spot.removalRadiusXZ.x > 0.01f && spot.removalRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - sxz.x) / spot.removalRadiusXZ.x;
                            float dz = (wz - sxz.y) / spot.removalRadiusXZ.y;
                            float g = Mathf.Exp(-(dx * dx + dz * dz)) * spot.coverageRemoval;
                            removal = SmoothMax(removal, g, smoothK);
                        }

                        if (spot.coverageAddition > 0.001f && spot.additionRadiusXZ.x > 0.01f && spot.additionRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - sxz.x) / spot.additionRadiusXZ.x;
                            float dz = (wz - sxz.y) / spot.additionRadiusXZ.y;
                            float g = Mathf.Exp(-(dx * dx + dz * dz)) * spot.coverageAddition;
                            addition = SmoothMax(addition, g, smoothK);
                        }

                        if (spot.bounceIntensity > 0.001f && spot.bounceRadiusXZ.x > 0.01f && spot.bounceRadiusXZ.y > 0.01f)
                        {
                            float dx = (wx - sxz.x) / spot.bounceRadiusXZ.x;
                            float dz = (wz - sxz.y) / spot.bounceRadiusXZ.y;
                            float w = Mathf.Exp(-(dx * dx + dz * dz)) * spot.bounceIntensity;
                            br += spot.bounceColor.r * w;
                            bg += spot.bounceColor.g * w;
                            bb += spot.bounceColor.b * w;
                        }
                    }

                    int idx = rowOffset + px;
                    float clampedRemoval = Mathf.Clamp01(removal);
                    float clampedAddition = Mathf.Clamp01(addition);
                    float clampedAO = Mathf.Clamp01(ao);
                    removalField[idx] = clampedRemoval;
                    additionField[idx] = clampedAddition;
                    aoField[idx] = clampedAO;

                    bounceAO[idx] = new Color32(
                        ToByte(br / BounceHdrEncodingScale),
                        ToByte(bg / BounceHdrEncodingScale),
                        ToByte(bb / BounceHdrEncodingScale),
                        ToByte(clampedAO));

                    influence[idx] = new Color32(
                        ToByte(clampedRemoval),
                        ToByte(clampedAddition),
                        0,
                        ToByte(laneCompact * (1f - clampedRemoval)));
                }
            }

            Texture2D bounceTex = CreateLinearTexture("ZeroEngineSurfaceBounceAO (Runtime)", width, height, bounceAO);
            Texture2D inflTex = CreateLinearTexture("ZeroEngineSurfaceInfluence (Runtime)", width, height, influence);
            return new SurfaceInfluenceMap(worldRectXZ, width, height, removalField, additionField, aoField, bounceTex, inflTex);
        }

        public float SampleCoverageRemoval(float worldX, float worldZ) => SampleField(_removalField, worldX, worldZ);
        public float SampleCoverageAddition(float worldX, float worldZ) => SampleField(_additionField, worldX, worldZ);
        public float SampleContactAO(float worldX, float worldZ) => SampleField(_aoField, worldX, worldZ);

        private float SampleField(float[] field, float worldX, float worldZ)
        {
            if (field == null || _width <= 0 || _height <= 0)
                return 0f;

            float u = (worldX - _worldRectXZ.xMin) / Mathf.Max(0.001f, _worldRectXZ.width);
            float v = (worldZ - _worldRectXZ.yMin) / Mathf.Max(0.001f, _worldRectXZ.height);
            if (u < 0f || u > 1f || v < 0f || v > 1f)
                return 0f;

            int px = Mathf.Clamp(Mathf.RoundToInt(u * (_width - 1)), 0, _width - 1);
            int py = Mathf.Clamp(Mathf.RoundToInt(v * (_height - 1)), 0, _height - 1);
            return field[py * _width + px];
        }

        public void ApplyToMaterial(Material mat)
        {
            if (mat == null || _disposed)
                return;

            if (mat.HasProperty(BounceAOTexId))
                mat.SetTexture(BounceAOTexId, _bounceAOTexture);
            if (mat.HasProperty(InfluenceTexId))
                mat.SetTexture(InfluenceTexId, _influenceTexture);
            if (mat.HasProperty(InfluenceBoundsId))
                mat.SetVector(InfluenceBoundsId, ShaderBoundsVector);
        }

        public void PushGlobalShaderProperties()
        {
            if (_disposed)
                return;

            Shader.SetGlobalTexture(BounceAOTexId, _bounceAOTexture != null ? _bounceAOTexture : Texture2D.blackTexture);
            Shader.SetGlobalTexture(InfluenceTexId, _influenceTexture != null ? _influenceTexture : Texture2D.blackTexture);
            Shader.SetGlobalVector(InfluenceBoundsId, ShaderBoundsVector);
        }

        public static void ClearGlobalShaderProperties()
        {
            Shader.SetGlobalTexture(BounceAOTexId, Texture2D.blackTexture);
            Shader.SetGlobalTexture(InfluenceTexId, Texture2D.blackTexture);
            Shader.SetGlobalVector(InfluenceBoundsId, Vector4.zero);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_bounceAOTexture != null)
            {
                DestroyObject(_bounceAOTexture);
                _bounceAOTexture = null;
            }

            if (_influenceTexture != null)
            {
                DestroyObject(_influenceTexture);
                _influenceTexture = null;
            }
        }

        private static void DestroyObject(UnityEngine.Object obj)
        {
            if (obj == null)
                return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(obj);
            else
                UnityEngine.Object.DestroyImmediate(obj);
        }

        private static float SmoothMax(float a, float b, float k)
        {
            if (a <= 0.0001f) return b;
            if (b <= 0.0001f) return a;
            float h = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
            return Mathf.Lerp(a, b, h) + k * h * (1f - h);
        }

        private static byte ToByte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(v) * 255f), 0, 255);

        private static Texture2D CreateLinearTexture(string texName, int width, int height, Color32[] pixels)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: true)
            {
                name = texName,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave
            };
            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }
    }
}
