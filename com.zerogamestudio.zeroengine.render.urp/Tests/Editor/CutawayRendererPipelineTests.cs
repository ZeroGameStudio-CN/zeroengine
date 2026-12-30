using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Render.Urp.Cutaway;
using ZeroEngine.Render.Weather;

namespace ZeroEngine.Render.Tests
{
    [TestFixture]
    public sealed class CutawayRendererPipelineTests
    {
        private const string TestShellShaderName = "Hidden/ZeroEngine/Tests/CutawayShell";
        private const string TestDepthFadeShaderName = "Hidden/ZeroEngine/Tests/CutawayDepthFadeShell";
        private static readonly int AuthoredPropertyId = Shader.PropertyToID("_ZeroEngineTestAuthoredValue");

        private static readonly CutawayShaderProfile TestProfile = new(
            TestShellShaderName,
            TestDepthFadeShaderName,
            "Hidden/ZeroEngine/Tests/Foreground",
            "TestMask",
            "TestDepth");

        private GameObject _root;
        private Mesh _mesh;
        private Shader _shellShader;
        private Shader _depthFadeShader;
        private Material _opaqueMaterial;
        private MeshRenderer _visibleRenderer;
        private MeshRenderer _proxyRenderer;
        private CutawayRenderRegistry _registry;
        private CutawayRendererPipeline _pipeline;
        private readonly List<UnityEngine.Object> _ownedObjects = new();

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("ZE_CutawayPipelineTestRoot");
            _mesh = new Mesh { name = "ZE_SyntheticCutawayMesh" };

            _shellShader = CreateSyntheticShellShader(TestShellShaderName, includeStencilReadMask: false);
            _depthFadeShader = CreateSyntheticShellShader(TestDepthFadeShaderName, includeStencilReadMask: true);

            Shader litShader = Shader.Find("Universal Render Pipeline/Lit");
            Assert.That(litShader, Is.Not.Null, "URP/Lit shader is required.");
            _opaqueMaterial = new Material(litShader) { name = "ZE_OpaqueShell" };
            _opaqueMaterial.SetColor(CutawayShaderContract.BaseColorPropertyName, new Color(0.4f, 0.6f, 0.8f, 0.37f));
            _opaqueMaterial.SetFloat("_Surface", 0f);
            _opaqueMaterial.SetFloat("_WorkflowMode", 1f);
            _opaqueMaterial.SetFloat("_SmoothnessTextureChannel", 0f);
            _opaqueMaterial.SetFloat(CutawayShaderContract.OriginalAlphaClipPropertyName, 0f);
            _opaqueMaterial.SetFloat(CutawayShaderContract.OriginalAlphaCutoffPropertyName, 0.5f);
            _opaqueMaterial.renderQueue = (int)RenderQueue.Geometry;
            _ownedObjects.Add(_opaqueMaterial);

            _visibleRenderer = CreateMeshRenderer(_root.transform, "VisibleShell", _opaqueMaterial, ShadowCastingMode.On);
            _proxyRenderer = CreateMeshRenderer(_root.transform, "ShadowProxy", _opaqueMaterial, ShadowCastingMode.ShadowsOnly);

            var authoredBlock = new MaterialPropertyBlock();
            authoredBlock.SetFloat(AuthoredPropertyId, 19f);
            _visibleRenderer.SetPropertyBlock(authoredBlock, 0);

            _registry = new CutawayRenderRegistry();
            _pipeline = new CutawayRendererPipeline();
        }

        [TearDown]
        public void TearDown()
        {
            _pipeline?.Dispose();
            _registry?.Clear();

            for (int i = _ownedObjects.Count - 1; i >= 0; i--)
            {
                if (_ownedObjects[i] != null) UnityEngine.Object.DestroyImmediate(_ownedObjects[i]);
            }
            _ownedObjects.Clear();

            if (_root != null) UnityEngine.Object.DestroyImmediate(_root);
            if (_mesh != null) UnityEngine.Object.DestroyImmediate(_mesh);
            if (_shellShader != null) UnityEngine.Object.DestroyImmediate(_shellShader);
            if (_depthFadeShader != null) UnityEngine.Object.DestroyImmediate(_depthFadeShader);
        }

        [Test]
        public void MaterialFactory_CopiesLitChannelsAlphaClipAndKeywordsWithoutMutatingSource()
        {
            _opaqueMaterial.SetTexture(CutawayShaderContract.BumpMapPropertyName, Texture2D.whiteTexture);
            _opaqueMaterial.EnableKeyword("_NORMALMAP");
            _opaqueMaterial.SetTexture(CutawayShaderContract.MetallicGlossMapPropertyName, Texture2D.whiteTexture);
            _opaqueMaterial.SetFloat(CutawayShaderContract.MetallicPropertyName, 0.42f);
            _opaqueMaterial.SetFloat(CutawayShaderContract.SmoothnessPropertyName, 0.61f);
            _opaqueMaterial.EnableKeyword("_METALLICSPECGLOSSMAP");
            _opaqueMaterial.SetTexture(CutawayShaderContract.OcclusionMapPropertyName, Texture2D.whiteTexture);
            _opaqueMaterial.SetFloat(CutawayShaderContract.OcclusionStrengthPropertyName, 0.77f);
            _opaqueMaterial.EnableKeyword("_OCCLUSIONMAP");
            _opaqueMaterial.SetTexture(CutawayShaderContract.EmissionMapPropertyName, Texture2D.whiteTexture);
            _opaqueMaterial.SetColor(CutawayShaderContract.EmissionColorPropertyName, new Color(1.5f, 0.5f, 0.2f, 1f));
            _opaqueMaterial.EnableKeyword("_EMISSION");
            _opaqueMaterial.SetFloat(CutawayShaderContract.OriginalAlphaClipPropertyName, 1f);
            _opaqueMaterial.SetFloat(CutawayShaderContract.OriginalAlphaCutoffPropertyName, 0.37f);
            _opaqueMaterial.EnableKeyword("_ALPHATEST_ON");
            _opaqueMaterial.SetFloat(CutawayShaderContract.ReceiveShadowsPropertyName, 0f);

            Material created = CutawayMaterialFactory.CreateShellMaterial(
                _opaqueMaterial, _depthFadeShader, preserveDepthDuringFade: true);
            _ownedObjects.Add(created);

            Assert.That(created.shader, Is.SameAs(_depthFadeShader));
            Assert.That(created.renderQueue, Is.EqualTo((int)RenderQueue.Transparent - 100));
            Assert.That(created.GetColor(CutawayShaderContract.BaseColorPropertyId).a, Is.EqualTo(1f));
            Assert.That(created.GetFloat(CutawayShaderContract.UseNormalMapPropertyId), Is.EqualTo(1f));
            Assert.That(created.GetFloat(CutawayShaderContract.UseMetallicGlossMapPropertyId), Is.EqualTo(1f));
            Assert.That(created.GetFloat(CutawayShaderContract.UseOcclusionMapPropertyId), Is.EqualTo(1f));
            Assert.That(created.GetFloat(CutawayShaderContract.UseEmissionPropertyId), Is.EqualTo(1f));
            Assert.That(created.GetFloat(CutawayShaderContract.UseAlphaClipPropertyId), Is.EqualTo(1f));
            Assert.That(created.GetFloat(CutawayShaderContract.AlphaClipThresholdPropertyId), Is.EqualTo(0.37f).Within(0.0001f));
            Assert.That(created.IsKeywordEnabled("_ALPHATEST_ON"), Is.True);
            Assert.That(created.IsKeywordEnabled("_RECEIVE_SHADOWS_OFF"), Is.True);
            Assert.That(created.GetFloat(CutawayShaderContract.ZWritePropertyId), Is.EqualTo(1f));
            Assert.That(created.GetFloat(CutawayShaderContract.StencilReadMaskPropertyId), Is.Zero);
            Assert.That(created.GetFloat(CutawayShaderContract.VisibilityPropertyId), Is.EqualTo(1f));
        }

        [Test]
        public void DepthPreservingPipeline_TracksRegistryStencilMaskDrawCommandsAndRestoresOnDispose()
        {
            const uint layerMask = 1u << 31;
            const int stencilBit = 2;
            uint initialVisibleMask = _visibleRenderer.renderingLayerMask;
            uint initialProxyMask = _proxyRenderer.renderingLayerMask;

            var pairs = new[] { new CutawayRendererPair(_visibleRenderer, _proxyRenderer, respondsToSecondaryChannel: true) };
            var options = new CutawayPipelineOptions(
                TestProfile, _depthFadeShader, preserveDepthDuringFade: true, layerMask, stencilBit, _registry);

            _pipeline.Initialize(pairs, options);
            Assert.That(_pipeline.IsInitialized, Is.True);
            Assert.That(_pipeline.ValidateInitializedState(pairs, TestProfile, out string err), Is.True, err);
            Assert.That(_pipeline.StableMaterialInstanceCount, Is.EqualTo(1));
            Assert.That(_visibleRenderer.shadowCastingMode, Is.EqualTo(ShadowCastingMode.Off));
            Assert.That(_visibleRenderer.renderingLayerMask & layerMask, Is.EqualTo(layerMask));
            Assert.That(_proxyRenderer.renderingLayerMask & layerMask, Is.EqualTo(layerMask));
            Assert.That(_registry.RegisteredDepthPreservingCount, Is.EqualTo(1));

            var commands = new List<CutawayDepthPreservingDrawCommand>();
            _registry.CollectDepthPreservingDrawCommands(commands);
            Assert.That(commands, Has.Count.EqualTo(1));
            Assert.That(commands[0].Renderer, Is.SameAs(_visibleRenderer));
            Assert.That(commands[0].Material, Is.SameAs(_visibleRenderer.sharedMaterial));
            Assert.That(commands[0].SubmeshIndex, Is.Zero);

            Material fadeMat = _visibleRenderer.sharedMaterial;
            Assert.That(fadeMat.GetFloat(CutawayShaderContract.StencilReadMaskPropertyId), Is.Zero);

            // Inward cutaway transition activates transition & cutaway registry flags and stencil read mask.
            bool finishedImmediate = _pipeline.RetargetVisibility(
                0.2f, 0.2f, CutawayTransitionStyle.CubicEaseOut,
                1f, 0.1f, CutawayTransitionStyle.Linear);
            Assert.That(finishedImmediate, Is.False);
            Assert.That(_registry.HasActiveTransition, Is.True);
            Assert.That(_registry.HasActiveDepthPreservingTransition, Is.True);
            Assert.That(_registry.HasActiveDepthPreservingCutawayTransition, Is.True);
            Assert.That(fadeMat.GetFloat(CutawayShaderContract.StencilReadMaskPropertyId), Is.EqualTo(stencilBit));

            bool finished = _pipeline.Advance(0.5f);
            Assert.That(finished, Is.True);
            Assert.That(_pipeline.CurrentPrimaryVisibility, Is.EqualTo(0.2f).Within(0.0001f));
            Assert.That(_registry.HasActiveTransition, Is.False);
            Assert.That(_registry.HasActiveDepthPreservingCutawayTransition, Is.False);
            Assert.That(fadeMat.GetFloat(CutawayShaderContract.StencilReadMaskPropertyId), Is.Zero);

            // Secondary channel (camera occlusion) holds depth-preserving protection without inward cutaway flag.
            _pipeline.RetargetVisibility(
                0.2f, 0.2f, CutawayTransitionStyle.Linear,
                0.5f, 0.1f, CutawayTransitionStyle.Linear);
            _pipeline.Advance(0.2f);
            Assert.That(_pipeline.CurrentVisibility, Is.EqualTo(0.1f).Within(0.0001f));
            Assert.That(_registry.HasActiveDepthPreservingTransition, Is.True);
            Assert.That(_registry.HasActiveDepthPreservingCutawayTransition, Is.False);
            Assert.That(fadeMat.GetFloat(CutawayShaderContract.StencilReadMaskPropertyId), Is.EqualTo(stencilBit));

            // Dispose restores authored materials, property blocks, masks, and unregisters cleanly.
            _pipeline.Dispose();
            Assert.That(_pipeline.IsInitialized, Is.False);
            Assert.That(_registry.RegisteredDepthPreservingCount, Is.Zero);
            Assert.That(_registry.HasActiveTransition, Is.False);
            Assert.That(_visibleRenderer.sharedMaterial, Is.SameAs(_opaqueMaterial));
            Assert.That(_visibleRenderer.shadowCastingMode, Is.EqualTo(ShadowCastingMode.On));
            Assert.That(_visibleRenderer.renderingLayerMask, Is.EqualTo(initialVisibleMask));
            Assert.That(_proxyRenderer.renderingLayerMask, Is.EqualTo(initialProxyMask));
            Assert.That(GetBlockFloat(_visibleRenderer, AuthoredPropertyId), Is.EqualTo(19f));
        }

        [Test]
        public void NonDepthPreservingPipeline_NearOneTerminalFrameRestoresOpaqueMaterialAndExactProperty()
        {
            var pairs = new[] { new CutawayRendererPair(_visibleRenderer, _proxyRenderer, respondsToSecondaryChannel: true) };
            var options = new CutawayPipelineOptions(
                TestProfile, _shellShader, preserveDepthDuringFade: false, registry: _registry);

            _pipeline.Initialize(pairs, options);
            Assert.That(_visibleRenderer.sharedMaterial, Is.SameAs(_opaqueMaterial));

            _pipeline.RetargetVisibility(0.5f, 0f, CutawayTransitionStyle.Linear, 1f, 0f, CutawayTransitionStyle.Linear);
            Assert.That(_visibleRenderer.sharedMaterial, Is.Not.SameAs(_opaqueMaterial));

            _pipeline.RetargetVisibility(1f, 1f, CutawayTransitionStyle.Linear, 1f, 0f, CutawayTransitionStyle.Linear);
            _pipeline.Advance(1f - 0.0000001f);
            Assert.That(_pipeline.IsTransitioning, Is.True);
            Assert.That(Mathf.Approximately(_pipeline.CurrentVisibility, 1f), Is.True);
            Assert.That(_visibleRenderer.sharedMaterial, Is.Not.SameAs(_opaqueMaterial));

            bool finished = _pipeline.Advance(0.000001f);
            Assert.That(finished, Is.True);
            Assert.That(_pipeline.CurrentVisibility, Is.EqualTo(1f));
            Assert.That(_visibleRenderer.sharedMaterial, Is.SameAs(_opaqueMaterial));
            Assert.That(GetBlockFloat(_visibleRenderer, CutawayShaderContract.VisibilityPropertyId), Is.EqualTo(1f));
        }

        [Test]
        public void Pipeline_ResolvesWeatherBorrowedMaterials_AndRejectsMismatchedProxyWithoutMutation()
        {
            var borrowedMat = new Material(_opaqueMaterial.shader) { name = "ZE_BorrowedWeatherMat" };
            _ownedObjects.Add(borrowedMat);
            SurfaceWeatherMaterialSources.Register(borrowedMat, _opaqueMaterial);
            try
            {
                _visibleRenderer.sharedMaterial = borrowedMat;
                var pairs = new[] { new CutawayRendererPair(_visibleRenderer, _proxyRenderer) };
                Assert.That(CutawayRendererPipeline.ValidateOriginalMaterialPairs(pairs, TestProfile, out string err), Is.True, err);
            }
            finally
            {
                SurfaceWeatherMaterialSources.Unregister(borrowedMat);
                _visibleRenderer.sharedMaterial = _opaqueMaterial;
            }

            var differentMat = new Material(_opaqueMaterial.shader) { name = "ZE_DifferentOpaque" };
            _ownedObjects.Add(differentMat);
            _proxyRenderer.sharedMaterial = differentMat;
            var badPairs = new[] { new CutawayRendererPair(_visibleRenderer, _proxyRenderer) };
            var options = new CutawayPipelineOptions(TestProfile, _depthFadeShader, preserveDepthDuringFade: true);

            Assert.Throws<InvalidOperationException>(() => _pipeline.Initialize(badPairs, options));
            Assert.That(_pipeline.IsInitialized, Is.False);
            Assert.That(_visibleRenderer.sharedMaterial, Is.SameAs(_opaqueMaterial));
            Assert.That(_visibleRenderer.shadowCastingMode, Is.EqualTo(ShadowCastingMode.On));
        }

        [Test]
        public void Pipeline_ZeroPrimaryVisibilityDisablesVisibleShell_AndDetectsDestroyedRenderer()
        {
            var secondaryImmune = CreateMeshRenderer(_root.transform, "BaseOnlyVisible", _opaqueMaterial, ShadowCastingMode.On);
            var secondaryImmuneProxy = CreateMeshRenderer(_root.transform, "BaseOnlyProxy", _opaqueMaterial, ShadowCastingMode.ShadowsOnly);
            var pairs = new[]
            {
                new CutawayRendererPair(_visibleRenderer, _proxyRenderer, respondsToSecondaryChannel: true),
                new CutawayRendererPair(secondaryImmune, secondaryImmuneProxy, respondsToSecondaryChannel: false)
            };
            _pipeline.Initialize(pairs, new CutawayPipelineOptions(TestProfile, _depthFadeShader, preserveDepthDuringFade: true));

            _pipeline.ResetVisibility(0.5f, 0.4f);
            Assert.That(GetBlockFloat(_visibleRenderer, CutawayShaderContract.VisibilityPropertyId), Is.EqualTo(0.2f).Within(0.0001f));
            Assert.That(GetBlockFloat(secondaryImmune, CutawayShaderContract.VisibilityPropertyId), Is.EqualTo(0.5f).Within(0.0001f));

            _pipeline.ResetVisibility(0f, 1f);
            Assert.That(_visibleRenderer.enabled, Is.False);
            Assert.That(_proxyRenderer.enabled, Is.True);

            _pipeline.RetargetVisibility(1f, 0.2f, CutawayTransitionStyle.Linear, 1f, 0f, CutawayTransitionStyle.Linear);
            Assert.That(_visibleRenderer.enabled, Is.True);

            Assert.That(_pipeline.AreRenderersAlive(), Is.True);
            UnityEngine.Object.DestroyImmediate(secondaryImmune.gameObject);
            Assert.That(_pipeline.AreRenderersAlive(), Is.False);
        }

        private MeshRenderer CreateMeshRenderer(Transform parent, string name, Material material, ShadowCastingMode shadowMode)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = new[] { material };
            renderer.shadowCastingMode = shadowMode;
            return renderer;
        }

        private static float GetBlockFloat(Renderer renderer, int propertyId)
        {
            var block = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(block, 0);
            return block.GetFloat(propertyId);
        }

        private static Shader CreateSyntheticShellShader(string shaderName, bool includeStencilReadMask)
        {
            string stencilProp = includeStencilReadMask ? "\n        _CutawayStencilReadMask (\"Stencil\", Float) = 0" : string.Empty;
            string source = $@"Shader ""{shaderName}""
{{
    Properties
    {{
        _BaseMap (""BaseMap"", 2D) = ""white"" {{}}
        _BaseColor (""BaseColor"", Color) = (1,1,1,1)
        _BumpMap (""BumpMap"", 2D) = ""bump"" {{}}
        _BumpScale (""BumpScale"", Float) = 1
        _MetallicGlossMap (""MetallicGlossMap"", 2D) = ""white"" {{}}
        _Metallic (""Metallic"", Float) = 0
        _Smoothness (""Smoothness"", Float) = 0.5
        _WorldUvScale (""WorldUvScale"", Float) = 1
        _Triplanar (""Triplanar"", Float) = 0
        _TriplanarSharpness (""TriplanarSharpness"", Float) = 1
        _ToonSteps (""ToonSteps"", Float) = 1
        _ToonStrength (""ToonStrength"", Float) = 0
        _IndirectLightingBoost (""IndirectLightingBoost"", Float) = 1
        _Unlit (""Unlit"", Float) = 0
        _SourceOpacity (""SourceOpacity"", Float) = 1
        _OcclusionMap (""OcclusionMap"", 2D) = ""white"" {{}}
        _OcclusionStrength (""OcclusionStrength"", Float) = 1
        _EmissionMap (""EmissionMap"", 2D) = ""white"" {{}}
        _EmissionColor (""EmissionColor"", Color) = (0,0,0,1)
        _SpecularHighlights (""SpecularHighlights"", Float) = 1
        _EnvironmentReflections (""EnvironmentReflections"", Float) = 1
        _ReceiveShadows (""ReceiveShadows"", Float) = 1
        _CutawayVisibility (""CutawayVisibility"", Float) = 1
        _Cull (""Cull"", Float) = 2
        _ZWrite (""ZWrite"", Float) = 0
        _AlphaClipThreshold (""AlphaClipThreshold"", Float) = 0.5
        _UseAlphaClip (""UseAlphaClip"", Float) = 0
        _UseNormalMap (""UseNormalMap"", Float) = 0
        _UseMetallicGlossMap (""UseMetallicGlossMap"", Float) = 0
        _UseOcclusionMap (""UseOcclusionMap"", Float) = 0
        _UseEmission (""UseEmission"", Float) = 0{stencilProp}
    }}
    SubShader
    {{
        Pass
        {{
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma shader_feature_local_fragment _ENVIRONMENTREFLECTIONS_OFF
            #pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF
            #include ""UnityCG.cginc""
            float4 vert(float4 v : POSITION) : SV_POSITION {{ return UnityObjectToClipPos(v); }}
            fixed4 frag() : SV_Target {{ return fixed4(1,1,1,1); }}
            ENDCG
        }}
    }}
}}";
            Shader shader = ShaderUtil.CreateShaderAsset(source);
            Assert.That(shader, Is.Not.Null, $"Failed to create synthetic shader '{shaderName}'.");
            return shader;
        }
    }
}
