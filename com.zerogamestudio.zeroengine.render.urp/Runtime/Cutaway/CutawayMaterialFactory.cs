using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.Render.Urp.Cutaway
{
    /// <summary>
    /// Creates runtime cutaway fade <see cref="Material"/>s conforming to <see cref="CutawayShaderContract"/>
    /// by copying URP Lit and optional stylized pixel-lit surface channels from an authored opaque source material.
    /// </summary>
    public static class CutawayMaterialFactory
    {
        private const string LegacyMainTexturePropertyName = "_MainTex";
        private const string LegacyColorPropertyName = "_Color";
        private const string AlphaTestKeyword = "_ALPHATEST_ON";
        private const string NormalMapKeyword = "_NORMALMAP";
        private const string MetallicGlossMapKeyword = "_METALLICSPECGLOSSMAP";
        private const string OcclusionMapKeyword = "_OCCLUSIONMAP";
        private const string EmissionKeyword = "_EMISSION";
        private const string SpecularHighlightsOffKeyword = "_SPECULARHIGHLIGHTS_OFF";
        private const string EnvironmentReflectionsOffKeyword = "_ENVIRONMENTREFLECTIONS_OFF";
        private const string ReceiveShadowsOffKeyword = "_RECEIVE_SHADOWS_OFF";

        private static readonly (string Name, int Id)[] OptionalTextureProps =
        {
            (CutawayShaderContract.BumpMapPropertyName, CutawayShaderContract.BumpMapPropertyId),
            (CutawayShaderContract.MetallicGlossMapPropertyName, CutawayShaderContract.MetallicGlossMapPropertyId),
            (CutawayShaderContract.OcclusionMapPropertyName, CutawayShaderContract.OcclusionMapPropertyId),
            (CutawayShaderContract.EmissionMapPropertyName, CutawayShaderContract.EmissionMapPropertyId),
        };

        private static readonly (string Name, int Id)[] OptionalFloatProps =
        {
            (CutawayShaderContract.BumpScalePropertyName, CutawayShaderContract.BumpScalePropertyId),
            (CutawayShaderContract.MetallicPropertyName, CutawayShaderContract.MetallicPropertyId),
            (CutawayShaderContract.SmoothnessPropertyName, CutawayShaderContract.SmoothnessPropertyId),
            (CutawayShaderContract.WorldUvScalePropertyName, CutawayShaderContract.WorldUvScalePropertyId),
            (CutawayShaderContract.TriplanarPropertyName, CutawayShaderContract.TriplanarPropertyId),
            (CutawayShaderContract.TriplanarSharpnessPropertyName, CutawayShaderContract.TriplanarSharpnessPropertyId),
            (CutawayShaderContract.ToonStepsPropertyName, CutawayShaderContract.ToonStepsPropertyId),
            (CutawayShaderContract.ToonStrengthPropertyName, CutawayShaderContract.ToonStrengthPropertyId),
            (CutawayShaderContract.IndirectLightingBoostPropertyName, CutawayShaderContract.IndirectLightingBoostPropertyId),
            (CutawayShaderContract.UnlitPropertyName, CutawayShaderContract.UnlitPropertyId),
            (CutawayShaderContract.SourceOpacityPropertyName, CutawayShaderContract.SourceOpacityPropertyId),
            (CutawayShaderContract.OcclusionStrengthPropertyName, CutawayShaderContract.OcclusionStrengthPropertyId),
            (CutawayShaderContract.SpecularHighlightsPropertyName, CutawayShaderContract.SpecularHighlightsPropertyId),
            (CutawayShaderContract.EnvironmentReflectionsPropertyName, CutawayShaderContract.EnvironmentReflectionsPropertyId),
            (CutawayShaderContract.ReceiveShadowsPropertyName, CutawayShaderContract.ReceiveShadowsPropertyId),
            (CutawayShaderContract.CullPropertyName, CutawayShaderContract.CullPropertyId),
        };

        private static readonly (int FlagId, string Keyword, string TexProp)[] MappedFeatures =
        {
            (CutawayShaderContract.UseNormalMapPropertyId, NormalMapKeyword, CutawayShaderContract.BumpMapPropertyName),
            (CutawayShaderContract.UseMetallicGlossMapPropertyId, MetallicGlossMapKeyword, CutawayShaderContract.MetallicGlossMapPropertyName),
            (CutawayShaderContract.UseOcclusionMapPropertyId, OcclusionMapKeyword, CutawayShaderContract.OcclusionMapPropertyName),
        };

        private static readonly (string PropName, string DisabledKeyword)[] DisabledFeatureKeywords =
        {
            (CutawayShaderContract.SpecularHighlightsPropertyName, SpecularHighlightsOffKeyword),
            (CutawayShaderContract.EnvironmentReflectionsPropertyName, EnvironmentReflectionsOffKeyword),
            (CutawayShaderContract.ReceiveShadowsPropertyName, ReceiveShadowsOffKeyword),
        };

        /// <summary>
        /// Clones surface channels and keywords from <paramref name="opaqueMaterial"/> onto a new
        /// <see cref="HideFlags.DontSave"/> material using <paramref name="shellShader"/>.
        /// Caller owns the lifetime of the returned material.
        /// </summary>
        public static Material CreateShellMaterial(
            Material opaqueMaterial,
            Shader shellShader,
            bool preserveDepthDuringFade,
            string nameSuffix = " [Cutaway Runtime]")
        {
            if (opaqueMaterial == null) throw new ArgumentNullException(nameof(opaqueMaterial));
            if (shellShader == null) throw new ArgumentNullException(nameof(shellShader));

            var material = new Material(shellShader)
            {
                name = string.IsNullOrEmpty(nameSuffix) ? opaqueMaterial.name : opaqueMaterial.name + nameSuffix,
                hideFlags = HideFlags.DontSave,
                enableInstancing = opaqueMaterial.enableInstancing,
                renderQueue = preserveDepthDuringFade
                    ? (int)RenderQueue.Transparent - 100
                    : (int)RenderQueue.Transparent
            };

            Color baseColor = ReadBaseColor(opaqueMaterial);
            baseColor.a = 1f;
            material.SetColor(CutawayShaderContract.BaseColorPropertyId, baseColor);
            CopyBaseTexture(opaqueMaterial, material);

            bool usesAlphaClip = opaqueMaterial.HasProperty(CutawayShaderContract.OriginalAlphaClipPropertyName)
                && opaqueMaterial.GetFloat(CutawayShaderContract.OriginalAlphaClipPropertyName) > 0.5f;
            material.SetFloat(CutawayShaderContract.UseAlphaClipPropertyId, usesAlphaClip ? 1f : 0f);
            if (usesAlphaClip) material.EnableKeyword(AlphaTestKeyword);
            else material.DisableKeyword(AlphaTestKeyword);

            float cutoff = usesAlphaClip && opaqueMaterial.HasProperty(CutawayShaderContract.OriginalAlphaCutoffPropertyName)
                ? opaqueMaterial.GetFloat(CutawayShaderContract.OriginalAlphaCutoffPropertyName)
                : 0f;
            material.SetFloat(CutawayShaderContract.AlphaClipThresholdPropertyId, cutoff);

            for (int i = 0; i < OptionalTextureProps.Length; i++)
            {
                var (propName, propId) = OptionalTextureProps[i];
                if (opaqueMaterial.HasProperty(propName))
                    material.SetTexture(propId, opaqueMaterial.GetTexture(propName));
            }

            for (int i = 0; i < OptionalFloatProps.Length; i++)
            {
                var (propName, propId) = OptionalFloatProps[i];
                if (opaqueMaterial.HasProperty(propName))
                    material.SetFloat(propId, opaqueMaterial.GetFloat(propName));
            }

            if (opaqueMaterial.HasProperty(CutawayShaderContract.EmissionColorPropertyName))
            {
                material.SetColor(
                    CutawayShaderContract.EmissionColorPropertyId,
                    opaqueMaterial.GetColor(CutawayShaderContract.EmissionColorPropertyName));
            }

            for (int i = 0; i < MappedFeatures.Length; i++)
            {
                var (flagId, keyword, texProp) = MappedFeatures[i];
                material.SetFloat(flagId, IsMappedFeatureEnabled(opaqueMaterial, keyword, texProp));
            }

            material.SetFloat(
                CutawayShaderContract.UseEmissionPropertyId,
                opaqueMaterial.IsKeywordEnabled(EmissionKeyword) ? 1f : 0f);

            for (int i = 0; i < DisabledFeatureKeywords.Length; i++)
            {
                var (propName, disabledKeyword) = DisabledFeatureKeywords[i];
                SetDisabledFeatureKeyword(opaqueMaterial, material, propName, disabledKeyword);
            }

            material.SetFloat(CutawayShaderContract.VisibilityPropertyId, 1f);
            material.SetFloat(CutawayShaderContract.ZWritePropertyId, preserveDepthDuringFade ? 1f : 0f);
            if (material.HasProperty(CutawayShaderContract.StencilReadMaskPropertyId))
                material.SetFloat(CutawayShaderContract.StencilReadMaskPropertyId, 0f);

            return material;
        }

        private static Color ReadBaseColor(Material source) =>
            source.HasProperty(CutawayShaderContract.BaseColorPropertyName)
                ? source.GetColor(CutawayShaderContract.BaseColorPropertyName)
                : source.HasProperty(LegacyColorPropertyName)
                    ? source.GetColor(LegacyColorPropertyName)
                    : Color.white;

        private static void CopyBaseTexture(Material source, Material destination)
        {
            string prop = source.HasProperty(CutawayShaderContract.BaseMapPropertyName)
                ? CutawayShaderContract.BaseMapPropertyName
                : source.HasProperty(LegacyMainTexturePropertyName)
                    ? LegacyMainTexturePropertyName
                    : string.Empty;
            if (string.IsNullOrEmpty(prop)) return;

            destination.SetTexture(CutawayShaderContract.BaseMapPropertyId, source.GetTexture(prop));
            destination.SetTextureScale(CutawayShaderContract.BaseMapPropertyName, source.GetTextureScale(prop));
            destination.SetTextureOffset(CutawayShaderContract.BaseMapPropertyName, source.GetTextureOffset(prop));
        }

        private static float IsMappedFeatureEnabled(Material source, string keyword, string texturePropertyName) =>
            source.IsKeywordEnabled(keyword)
            && source.HasProperty(texturePropertyName)
            && source.GetTexture(texturePropertyName) != null
                ? 1f
                : 0f;

        private static void SetDisabledFeatureKeyword(
            Material source,
            Material destination,
            string propertyName,
            string disabledKeyword)
        {
            if (source.HasProperty(propertyName) && source.GetFloat(propertyName) < 0.5f)
                destination.EnableKeyword(disabledKeyword);
            else
                destination.DisableKeyword(disabledKeyword);
        }
    }
}
