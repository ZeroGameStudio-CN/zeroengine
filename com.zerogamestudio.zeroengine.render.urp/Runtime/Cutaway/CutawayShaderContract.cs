using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render.Urp.Cutaway
{
    public sealed class CutawayShaderProfile
    {
        public const string DefaultUrpCopyDepthShaderName = "Hidden/Universal Render Pipeline/CopyDepth";
        public const string DefaultSupportedOpaqueShaderName = "Universal Render Pipeline/Lit";

        public CutawayShaderProfile(
            string shellShaderName,
            string depthFadeShellShaderName,
            string foregroundShaderName,
            string foregroundMaskPassName,
            string foregroundDepthPassName,
            string additionalOpaqueShaderName = null,
            string supportedOpaqueShaderName = DefaultSupportedOpaqueShaderName,
            string urpCopyDepthShaderName = DefaultUrpCopyDepthShaderName)
        {
            ShellShaderName = shellShaderName ?? throw new ArgumentNullException(nameof(shellShaderName));
            DepthFadeShellShaderName = depthFadeShellShaderName ?? throw new ArgumentNullException(nameof(depthFadeShellShaderName));
            ForegroundShaderName = foregroundShaderName ?? throw new ArgumentNullException(nameof(foregroundShaderName));
            ForegroundMaskPassName = foregroundMaskPassName ?? throw new ArgumentNullException(nameof(foregroundMaskPassName));
            ForegroundDepthPassName = foregroundDepthPassName ?? throw new ArgumentNullException(nameof(foregroundDepthPassName));
            AdditionalOpaqueShaderName = additionalOpaqueShaderName;
            SupportedOpaqueShaderName = supportedOpaqueShaderName ?? DefaultSupportedOpaqueShaderName;
            UrpCopyDepthShaderName = urpCopyDepthShaderName ?? DefaultUrpCopyDepthShaderName;
        }

        public string ShellShaderName { get; }
        public string DepthFadeShellShaderName { get; }
        public string ForegroundShaderName { get; }
        public string ForegroundMaskPassName { get; }
        public string ForegroundDepthPassName { get; }
        public string AdditionalOpaqueShaderName { get; }
        public string SupportedOpaqueShaderName { get; }
        public string UrpCopyDepthShaderName { get; }
    }

    public static class CutawayShaderContract
    {
        public const string UrpCopyDepthShaderName = CutawayShaderProfile.DefaultUrpCopyDepthShaderName;
        public const string SupportedOpaqueShaderName = CutawayShaderProfile.DefaultSupportedOpaqueShaderName;

        public const string BaseMapPropertyName = "_BaseMap";
        public const string BaseColorPropertyName = "_BaseColor";
        public const string BumpMapPropertyName = "_BumpMap";
        public const string BumpScalePropertyName = "_BumpScale";
        public const string MetallicGlossMapPropertyName = "_MetallicGlossMap";
        public const string MetallicPropertyName = "_Metallic";
        public const string SmoothnessPropertyName = "_Smoothness";
        public const string WorldUvScalePropertyName = "_WorldUvScale";
        public const string TriplanarPropertyName = "_Triplanar";
        public const string TriplanarSharpnessPropertyName = "_TriplanarSharpness";
        public const string ToonStepsPropertyName = "_ToonSteps";
        public const string ToonStrengthPropertyName = "_ToonStrength";
        public const string IndirectLightingBoostPropertyName = "_IndirectLightingBoost";
        public const string UnlitPropertyName = "_Unlit";
        public const string SourceOpacityPropertyName = "_SourceOpacity";
        public const string CastShadowsPropertyName = "_CastShadows";
        public const string OcclusionMapPropertyName = "_OcclusionMap";
        public const string OcclusionStrengthPropertyName = "_OcclusionStrength";
        public const string EmissionMapPropertyName = "_EmissionMap";
        public const string EmissionColorPropertyName = "_EmissionColor";
        public const string SpecularHighlightsPropertyName = "_SpecularHighlights";
        public const string EnvironmentReflectionsPropertyName = "_EnvironmentReflections";
        public const string ReceiveShadowsPropertyName = "_ReceiveShadows";
        public const string CullPropertyName = "_Cull";
        public const string ZWritePropertyName = "_ZWrite";
        public const string AlphaClipThresholdPropertyName = "_AlphaClipThreshold";
        public const string UseAlphaClipPropertyName = "_UseAlphaClip";
        public const string VisibilityPropertyName = "_CutawayVisibility";
        public const string StencilReadMaskPropertyName = "_CutawayStencilReadMask";
        public const string UseNormalMapPropertyName = "_UseNormalMap";
        public const string UseMetallicGlossMapPropertyName = "_UseMetallicGlossMap";
        public const string UseOcclusionMapPropertyName = "_UseOcclusionMap";
        public const string UseEmissionPropertyName = "_UseEmission";
        public const string ForegroundTexturePropertyName = "_MainTex";
        public const string ForegroundAlphaThresholdPropertyName = "_AlphaClipThreshold";
        public const string OriginalAlphaClipPropertyName = "_AlphaClip";
        public const string OriginalAlphaCutoffPropertyName = "_Cutoff";

        private const string WorkflowModePropertyName = "_WorkflowMode";
        private const string SmoothnessTextureChannelPropertyName = "_SmoothnessTextureChannel";
        private const string SurfacePropertyName = "_Surface";

        private static readonly string[] UnsupportedLitKeywords =
        {
            "_SPECULAR_SETUP",
            "_PARALLAXMAP",
            "_DETAIL_MULX2",
            "_DETAIL_SCALED",
            "_CLEARCOAT",
            "_CLEARCOATMAP",
            "_SURFACE_TYPE_TRANSPARENT"
        };

        public static readonly int BaseMapPropertyId = Shader.PropertyToID(BaseMapPropertyName);
        public static readonly int BaseColorPropertyId = Shader.PropertyToID(BaseColorPropertyName);
        public static readonly int BumpMapPropertyId = Shader.PropertyToID(BumpMapPropertyName);
        public static readonly int BumpScalePropertyId = Shader.PropertyToID(BumpScalePropertyName);
        public static readonly int MetallicGlossMapPropertyId = Shader.PropertyToID(MetallicGlossMapPropertyName);
        public static readonly int MetallicPropertyId = Shader.PropertyToID(MetallicPropertyName);
        public static readonly int SmoothnessPropertyId = Shader.PropertyToID(SmoothnessPropertyName);
        public static readonly int WorldUvScalePropertyId = Shader.PropertyToID(WorldUvScalePropertyName);
        public static readonly int TriplanarPropertyId = Shader.PropertyToID(TriplanarPropertyName);
        public static readonly int TriplanarSharpnessPropertyId = Shader.PropertyToID(TriplanarSharpnessPropertyName);
        public static readonly int ToonStepsPropertyId = Shader.PropertyToID(ToonStepsPropertyName);
        public static readonly int ToonStrengthPropertyId = Shader.PropertyToID(ToonStrengthPropertyName);
        public static readonly int IndirectLightingBoostPropertyId = Shader.PropertyToID(IndirectLightingBoostPropertyName);
        public static readonly int UnlitPropertyId = Shader.PropertyToID(UnlitPropertyName);
        public static readonly int SourceOpacityPropertyId = Shader.PropertyToID(SourceOpacityPropertyName);
        public static readonly int OcclusionMapPropertyId = Shader.PropertyToID(OcclusionMapPropertyName);
        public static readonly int OcclusionStrengthPropertyId = Shader.PropertyToID(OcclusionStrengthPropertyName);
        public static readonly int EmissionMapPropertyId = Shader.PropertyToID(EmissionMapPropertyName);
        public static readonly int EmissionColorPropertyId = Shader.PropertyToID(EmissionColorPropertyName);
        public static readonly int SpecularHighlightsPropertyId = Shader.PropertyToID(SpecularHighlightsPropertyName);
        public static readonly int EnvironmentReflectionsPropertyId = Shader.PropertyToID(EnvironmentReflectionsPropertyName);
        public static readonly int ReceiveShadowsPropertyId = Shader.PropertyToID(ReceiveShadowsPropertyName);
        public static readonly int CullPropertyId = Shader.PropertyToID(CullPropertyName);
        public static readonly int ZWritePropertyId = Shader.PropertyToID(ZWritePropertyName);
        public static readonly int AlphaClipThresholdPropertyId = Shader.PropertyToID(AlphaClipThresholdPropertyName);
        public static readonly int UseAlphaClipPropertyId = Shader.PropertyToID(UseAlphaClipPropertyName);
        public static readonly int VisibilityPropertyId = Shader.PropertyToID(VisibilityPropertyName);
        public static readonly int StencilReadMaskPropertyId = Shader.PropertyToID(StencilReadMaskPropertyName);
        public static readonly int UseNormalMapPropertyId = Shader.PropertyToID(UseNormalMapPropertyName);
        public static readonly int UseMetallicGlossMapPropertyId = Shader.PropertyToID(UseMetallicGlossMapPropertyName);
        public static readonly int UseOcclusionMapPropertyId = Shader.PropertyToID(UseOcclusionMapPropertyName);
        public static readonly int UseEmissionPropertyId = Shader.PropertyToID(UseEmissionPropertyName);

        public static bool ValidateShellShader(
            Shader shader,
            CutawayShaderProfile profile,
            bool preserveDepthDuringFade,
            out string error)
        {
            if (profile == null)
            {
                throw new ArgumentNullException(nameof(profile));
            }

            var expectedShaderName = preserveDepthDuringFade
                ? profile.DepthFadeShellShaderName
                : profile.ShellShaderName;
            if (!ValidateNamedShader(shader, expectedShaderName, out error))
            {
                return false;
            }

            if (!ValidateProperties(
                shader,
                out error,
                BaseMapPropertyName,
                BaseColorPropertyName,
                BumpMapPropertyName,
                MetallicGlossMapPropertyName,
                MetallicPropertyName,
                SmoothnessPropertyName,
                WorldUvScalePropertyName,
                TriplanarPropertyName,
                TriplanarSharpnessPropertyName,
                ToonStepsPropertyName,
                ToonStrengthPropertyName,
                IndirectLightingBoostPropertyName,
                UnlitPropertyName,
                SourceOpacityPropertyName,
                OcclusionMapPropertyName,
                OcclusionStrengthPropertyName,
                EmissionMapPropertyName,
                EmissionColorPropertyName,
                SpecularHighlightsPropertyName,
                EnvironmentReflectionsPropertyName,
                ReceiveShadowsPropertyName,
                VisibilityPropertyName,
                CullPropertyName,
                ZWritePropertyName,
                AlphaClipThresholdPropertyName,
                UseAlphaClipPropertyName,
                UseNormalMapPropertyName,
                UseMetallicGlossMapPropertyName,
                UseOcclusionMapPropertyName,
                UseEmissionPropertyName))
            {
                return false;
            }

            return !preserveDepthDuringFade
                   || ValidateProperties(
                       shader,
                       out error,
                       StencilReadMaskPropertyName);
        }

        public static bool ValidateForegroundMaterial(
            Material material,
            CutawayShaderProfile profile,
            out string error)
        {
            if (profile == null)
            {
                throw new ArgumentNullException(nameof(profile));
            }

            if (material == null)
            {
                error = "Cutaway character-depth compositing requires an explicit material.";
                return false;
            }

            if (!ValidateNamedShader(material.shader, profile.ForegroundShaderName, out error))
            {
                return false;
            }

            if (!material.HasProperty(ForegroundTexturePropertyName)
                || !material.HasProperty(ForegroundAlphaThresholdPropertyName))
            {
                error = "The foreground material does not implement the pixel foreground contract.";
                return false;
            }

            if (material.FindPass(profile.ForegroundMaskPassName) < 0
                || material.FindPass(profile.ForegroundDepthPassName) < 0)
            {
                error =
                    "The foreground material must provide explicit mask and depth-refresh passes.";
                return false;
            }

            if (material.renderQueue < (int)RenderQueue.Transparent)
            {
                error = "The foreground material must remain in a transparent render queue.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        public static bool ValidateCopyDepthShader(
            Shader shader,
            CutawayShaderProfile profile,
            out string error)
        {
            if (profile == null)
            {
                throw new ArgumentNullException(nameof(profile));
            }

            return ValidateNamedShader(shader, profile.UrpCopyDepthShaderName, out error);
        }

        public static bool ValidateOriginalOpaqueMaterial(
            Material material,
            CutawayShaderProfile profile,
            out string error)
        {
            if (profile == null)
            {
                throw new ArgumentNullException(nameof(profile));
            }

            if (material == null || material.shader == null)
            {
                error = "Every shell slot requires an explicit original opaque material.";
                return false;
            }

            if (!material.shader.isSupported)
            {
                error = $"Original shell material '{material.name}' uses an unsupported shader.";
                return false;
            }

            bool usesUrpLit = string.Equals(
                material.shader.name,
                profile.SupportedOpaqueShaderName,
                StringComparison.Ordinal);
            bool usesAdditionalOpaque = !string.IsNullOrEmpty(profile.AdditionalOpaqueShaderName)
                && string.Equals(
                    material.shader.name,
                    profile.AdditionalOpaqueShaderName,
                    StringComparison.Ordinal);
            if (!usesUrpLit && !usesAdditionalOpaque)
            {
                error = string.IsNullOrEmpty(profile.AdditionalOpaqueShaderName)
                    ? $"Original shell material '{material.name}' must use supported shader "
                      + $"'{profile.SupportedOpaqueShaderName}', but uses '{material.shader.name}'."
                    : $"Original shell material '{material.name}' must use supported shader "
                      + $"'{profile.SupportedOpaqueShaderName}' or '{profile.AdditionalOpaqueShaderName}', but uses "
                      + $"'{material.shader.name}'.";
                return false;
            }

            if (material.renderQueue > (int)RenderQueue.GeometryLast)
            {
                error = $"Original shell material '{material.name}' is not opaque.";
                return false;
            }

            if (usesAdditionalOpaque)
            {
                return ValidatePixelLitOpaqueMaterial(material, out error);
            }

            if (!ValidateExpectedFloat(material, SurfacePropertyName, 0f, out error)
                || !ValidateExpectedFloat(material, WorkflowModePropertyName, 1f, out error)
                || !ValidateExpectedFloat(
                    material,
                    SmoothnessTextureChannelPropertyName,
                    0f,
                    out error))
            {
                return false;
            }

            if (!material.HasProperty(OriginalAlphaClipPropertyName))
            {
                error =
                    $"Original shell material '{material.name}' is missing required URP/Lit "
                    + $"property '{OriginalAlphaClipPropertyName}'.";
                return false;
            }

            float alphaClip = material.GetFloat(OriginalAlphaClipPropertyName);
            bool usesAlphaClip = Mathf.Approximately(alphaClip, 1f);
            if (!usesAlphaClip && !Mathf.Approximately(alphaClip, 0f))
            {
                error =
                    $"Original shell material '{material.name}' uses unsupported value for "
                    + $"'{OriginalAlphaClipPropertyName}'.";
                return false;
            }

            var renderType = material.GetTag("RenderType", false, string.Empty);
            string expectedRenderType = usesAlphaClip ? "TransparentCutout" : "Opaque";
            if (!string.IsNullOrEmpty(renderType)
                && !string.Equals(renderType, expectedRenderType, StringComparison.Ordinal))
            {
                error =
                    $"Original shell material '{material.name}' does not match its "
                    + $"'{expectedRenderType}' depth-writing contract.";
                return false;
            }

            if (usesAlphaClip)
            {
                if (!material.IsKeywordEnabled("_ALPHATEST_ON")
                    || !material.HasProperty(OriginalAlphaCutoffPropertyName))
                {
                    error =
                        $"Original alpha-tested shell material '{material.name}' is missing its "
                        + "deterministic alpha-test keyword or cutoff.";
                    return false;
                }

                float cutoff = material.GetFloat(OriginalAlphaCutoffPropertyName);
                if (cutoff < 0f || cutoff > 1f)
                {
                    error =
                        $"Original alpha-tested shell material '{material.name}' has an invalid cutoff.";
                    return false;
                }
            }
            else if (material.IsKeywordEnabled("_ALPHATEST_ON"))
            {
                error =
                    $"Original opaque shell material '{material.name}' enables an inconsistent alpha-test keyword.";
                return false;
            }

            for (var i = 0; i < UnsupportedLitKeywords.Length; i++)
            {
                if (!material.IsKeywordEnabled(UnsupportedLitKeywords[i]))
                {
                    continue;
                }

                error =
                    $"Original shell material '{material.name}' enables unsupported URP/Lit "
                    + $"feature '{UnsupportedLitKeywords[i]}'.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        public static bool ValidateNamedShader(
            Shader shader,
            string expectedName,
            out string error)
        {
            if (shader == null)
            {
                error = $"Required shader '{expectedName}' is missing.";
                return false;
            }

            if (!string.Equals(shader.name, expectedName, StringComparison.Ordinal))
            {
                error = $"Expected shader '{expectedName}', but received '{shader.name}'.";
                return false;
            }

            if (!shader.isSupported)
            {
                error = $"Required shader '{expectedName}' is unsupported on this renderer.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        public static bool ValidateProperties(
            Shader shader,
            out string error,
            params string[] propertyNames)
        {
            for (var i = 0; i < propertyNames.Length; i++)
            {
                if (shader.FindPropertyIndex(propertyNames[i]) >= 0)
                {
                    continue;
                }

                error = $"Shader '{shader.name}' is missing required property '{propertyNames[i]}'.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        private static bool ValidatePixelLitOpaqueMaterial(Material material, out string error)
        {
            if (!ValidateProperties(
                    material.shader,
                    out error,
                    BaseMapPropertyName,
                    BaseColorPropertyName,
                    SmoothnessPropertyName,
                    WorldUvScalePropertyName,
                    TriplanarPropertyName,
                    TriplanarSharpnessPropertyName,
                    ToonStepsPropertyName,
                    ToonStrengthPropertyName,
                    IndirectLightingBoostPropertyName,
                    UnlitPropertyName,
                    SourceOpacityPropertyName,
                    CastShadowsPropertyName,
                    OriginalAlphaClipPropertyName,
                    OriginalAlphaCutoffPropertyName,
                    CullPropertyName))
            {
                return false;
            }

            float alphaClip = material.GetFloat(OriginalAlphaClipPropertyName);
            if (!Mathf.Approximately(alphaClip, 0f)
                && !Mathf.Approximately(alphaClip, 1f))
            {
                error =
                    $"Original pixel-lit shell material '{material.name}' uses unsupported value "
                    + $"for '{OriginalAlphaClipPropertyName}'.";
                return false;
            }

            float cutoff = material.GetFloat(OriginalAlphaCutoffPropertyName);
            if (cutoff < 0f || cutoff > 1f)
            {
                error =
                    $"Original pixel-lit shell material '{material.name}' has an invalid cutoff.";
                return false;
            }

            float triplanar = material.GetFloat(TriplanarPropertyName);
            if (triplanar < 0f || triplanar > 1f)
            {
                error =
                    $"Original pixel-lit shell material '{material.name}' has an invalid triplanar blend.";
                return false;
            }

            if (triplanar > 0f && material.GetFloat(WorldUvScalePropertyName) <= 0f)
            {
                error =
                    $"Original pixel-lit shell material '{material.name}' requires a positive world UV scale.";
                return false;
            }

            float indirectLightingBoost =
                material.GetFloat(IndirectLightingBoostPropertyName);
            if (indirectLightingBoost < 0f || indirectLightingBoost > 2f)
            {
                error =
                    $"Original pixel-lit shell material '{material.name}' has an invalid indirect lighting boost.";
                return false;
            }

            if (!ValidateUnitInterval(material, UnlitPropertyName, out error)
                || !ValidateUnitInterval(material, SourceOpacityPropertyName, out error)
                || !ValidateUnitInterval(material, CastShadowsPropertyName, out error))
            {
                return false;
            }

            error = string.Empty;
            return true;
        }

        private static bool ValidateUnitInterval(
            Material material,
            string propertyName,
            out string error)
        {
            float value = material.GetFloat(propertyName);
            if (value < 0f || value > 1f)
            {
                error =
                    $"Original pixel-lit shell material '{material.name}' has an invalid "
                    + $"'{propertyName}' value.";
                return false;
            }

            error = string.Empty;
            return true;
        }

        private static bool ValidateExpectedFloat(
            Material material,
            string propertyName,
            float expected,
            out string error)
        {
            if (!material.HasProperty(propertyName))
            {
                error =
                    $"Original shell material '{material.name}' is missing required URP/Lit "
                    + $"property '{propertyName}'.";
                return false;
            }

            if (!Mathf.Approximately(material.GetFloat(propertyName), expected))
            {
                error =
                    $"Original shell material '{material.name}' uses unsupported value for "
                    + $"'{propertyName}'.";
                return false;
            }

            error = string.Empty;
            return true;
        }
    }
}
