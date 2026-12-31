Shader "ZeroEngine/Animation/CrowdGpuInstanced"
{
    Properties
    {
        [MainTexture] _BaseMap("Atlas Diffuse", 2D) = "white" {}
        _BaseMapArray("Optional Atlas Texture2DArray", 2DArray) = "" {}
        _UseTextureArray("Use Texture2DArray (0=2D, 1=2DArray)", Float) = 0
        _PaletteLutTex("Palette LUT Texture", 2D) = "white" {}
        _PaletteSwapMode("Palette Mode (0=Off, 1=IndexedR8, 2=GradientLuma)", Float) = 0
        _PaletteRows("Palette Rows (for texel-centered addressing)", Float) = 1
        _Cutoff("Alpha Cutoff", Range(0.01, 0.99)) = 0.5
        _AmbientTint("Ambient Tint", Color) = (0.72, 0.74, 0.80, 1)
        _DirectLightScale("Direct Light Scale", Range(0, 2)) = 1.0
        _SunWeight("Sun Weight", Range(0, 2)) = 0.65
        _SunUseHalfLambert("Sun Half-Lambert", Range(0, 1)) = 1.0
        _PreserveSkinTint("Preserve Skin Tint", Range(0, 1)) = 0.0
        _VerticalAoMin("Vertical AO Min", Range(0, 1)) = 0.72
        _TopBounceTint("Top Bounce Tint", Color) = (0.12, 0.09, 0.07, 1)
    }

    SubShader
    {
        Tags { "RenderType"="TransparentCutout" "Queue"="AlphaTest" "RenderPipeline"="UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

        struct CrowdGpuInstanceData { float4 PosAndScale, UvRect, ColorAndFade, FlipAndMeta; };
        struct AnimGpuTrackDesc { uint FrameStart, FrameCount; float TotalDurationSeconds; uint Flags; };
        struct AnimGpuFrameEntry { float EndTimeSeconds; uint CellCol, CellRow, AtlasIndex; };
        struct CrowdAttr { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
        struct CrowdDepthVar { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 normalWS : TEXCOORD1; half fade : TEXCOORD2; nointerpolation uint atlasIdx : TEXCOORD3; nointerpolation float paletteRow : TEXCOORD4; };

        StructuredBuffer<CrowdGpuInstanceData> _ZeroCrowdInstances;
        StructuredBuffer<AnimGpuTrackDesc> _ZeroAnimTracks;
        StructuredBuffer<AnimGpuFrameEntry> _ZeroAnimFrames;
        float _ZeroUseGpuFrameLut;
        float3 _LightDirection;
        float3 _LightPosition;

        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        TEXTURE2D_ARRAY(_BaseMapArray); SAMPLER(sampler_BaseMapArray);
        TEXTURE2D(_PaletteLutTex); SAMPLER(sampler_PaletteLutTex);

        CBUFFER_START(UnityPerMaterial)
            float _UseTextureArray, _PaletteSwapMode, _PaletteRows, _Cutoff;
            half4 _AmbientTint, _TopBounceTint;
            half _DirectLightScale, _SunWeight, _SunUseHalfLambert, _PreserveSkinTint, _VerticalAoMin;
        CBUFFER_END

        void ResolveInstanceUv(CrowdGpuInstanceData inst, float2 localUv, out float2 uv, out uint atlasIdx)
        {
            float flipX = inst.FlipAndMeta.x; atlasIdx = 0u;
            float4 rect = inst.UvRect;
            if (_ZeroUseGpuFrameLut > 0.5)
            {
                AnimGpuTrackDesc tr = _ZeroAnimTracks[(uint)max(0.0, rect.x)];
                float dur = max(0.0001, tr.TotalDurationSeconds);
                float t = ((tr.Flags & 1u) != 0u ? (rect.y - floor(rect.y / dur) * dur) : clamp(rect.y, 0.0, dur)) + 1e-4;
                uint lo = 0u, hi = max(1u, tr.FrameCount) - 1u;
                [unroll] for (int step = 0; step < 10; step++) { uint mid = (lo + hi) >> 1; if (t < _ZeroAnimFrames[tr.FrameStart + mid].EndTimeSeconds) hi = mid; else lo = min(hi, mid + 1u); }
                AnimGpuFrameEntry fr = _ZeroAnimFrames[tr.FrameStart + lo];
                atlasIdx = fr.AtlasIndex;
                float cols = max(1.0, rect.z), rows = max(1.0, rect.w), invC = 1.0 / cols, invR = 1.0 / rows;
                rect = float4(fr.CellCol * invC, (rows - 1.0 - fr.CellRow) * invR, invC, invR);
                if ((tr.Flags & 2u) != 0u) flipX = 1.0 - flipX;
            }
            uv = rect.xy + float2(lerp(localUv.x, 1.0 - localUv.x, flipX), localUv.y) * rect.zw;
        }

        float3 ComputeCrowdWorldPos(CrowdGpuInstanceData inst, float3 posOS, out float3 normalWS)
        {
            float h = max(0.01, inst.PosAndScale.w), w = h * max(0.05, inst.FlipAndMeta.z), s, c;
            sincos(inst.FlipAndMeta.y, s, c);
            normalWS = normalize(float3(-s, 0.15, -c));
            return inst.PosAndScale.xyz + float3(c, 0.0, -s) * (posOS.x * w) + float3(0.0, posOS.y * h, 0.0);
        }

        half BayerDither4x4(float2 posSS)
        {
            static const half m[16] = { 0/16.0,8/16.0,2/16.0,10/16.0, 12/16.0,4/16.0,14/16.0,6/16.0, 3/16.0,11/16.0,1/16.0,9/16.0, 15/16.0,7/16.0,13/16.0,5/16.0 };
            uint2 p = (uint2)posSS & 3u;
            return m[p.y * 4u + p.x];
        }

        half4 SampleRawAtlas(float2 uv, uint atlasIdx)
        {
            return _UseTextureArray > 0.5 ? SAMPLE_TEXTURE2D_ARRAY(_BaseMapArray, sampler_BaseMapArray, uv, atlasIdx) : SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
        }

        half4 SampleCrowdAlbedo(float2 uv, uint atlasIdx, float paletteRow)
        {
            half4 tex = SampleRawAtlas(uv, atlasIdx);
            if (_PaletteSwapMode > 0.5 && paletteRow >= 0.0)
            {
                float rows = max(1.0, _PaletteRows);
                float vRow = rows > 1.5 ? ((floor(paletteRow) + 0.5) / rows) : saturate(paletteRow);
                if (_PaletteSwapMode < 1.5) { float idx = round(tex.r * 255.0); clip(idx - 0.5); tex.rgb = SAMPLE_TEXTURE2D(_PaletteLutTex, sampler_PaletteLutTex, float2((idx + 0.5) / 256.0, vRow)).rgb; tex.a = 1.0h; }
                else { half lum = dot(LinearToSRGB(tex.rgb), half3(0.299h, 0.587h, 0.114h)); tex.rgb = SAMPLE_TEXTURE2D(_PaletteLutTex, sampler_PaletteLutTex, float2(saturate(lum), vRow)).rgb; }
            }
            return tex;
        }

        void ClipCrowdAlphaOnly(float2 uv, uint atlasIdx, float paletteRow, half fade, float2 posSS)
        {
            half4 tex = SampleRawAtlas(uv, atlasIdx);
            if (_PaletteSwapMode > 0.5 && _PaletteSwapMode < 1.5 && paletteRow >= 0.0) clip(round(tex.r * 255.0) - 0.5);
            else clip(tex.a - _Cutoff);
            if (fade < 0.999h) clip(fade - BayerDither4x4(posSS) - 0.001h);
        }

        CrowdDepthVar VertDepthCommon(CrowdAttr input, bool applyShadowBias)
        {
            CrowdDepthVar o; CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
            float3 nWS; float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
            ResolveInstanceUv(inst, input.uv, o.uv, o.atlasIdx);
            o.normalWS = nWS; o.fade = inst.ColorAndFade.a; o.paletteRow = inst.FlipAndMeta.w;
            if (applyShadowBias)
            {
                #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                    float3 lightDirWS = normalize(_LightPosition - pWS);
                #else
                    float3 lightDirWS = _LightDirection;
                #endif
                o.positionCS = TransformWorldToHClip(ApplyShadowBias(pWS, nWS, lightDirWS));
                #if UNITY_REVERSED_Z
                    o.positionCS.z = min(o.positionCS.z, UNITY_NEAR_CLIP_VALUE * o.positionCS.w);
                #else
                    o.positionCS.z = max(o.positionCS.z, UNITY_NEAR_CLIP_VALUE * o.positionCS.w);
                #endif
            }
            else o.positionCS = TransformWorldToHClip(pWS);
            return o;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Off ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            struct Varyings
            {
                float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float2 localUv : TEXCOORD1;
                float3 positionWS : TEXCOORD2; float3 normalWS : TEXCOORD3; half4 colorFade : TEXCOORD4;
                nointerpolation float paletteRow : TEXCOORD5; nointerpolation uint atlasIdx : TEXCOORD6; float fogFactor : TEXCOORD7;
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    float4 shadowCoord : TEXCOORD8;
                #endif
            };

            Varyings Vert(CrowdAttr input)
            {
                Varyings o; CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS; float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                ResolveInstanceUv(inst, input.uv, o.uv, o.atlasIdx);
                o.localUv = input.uv; o.positionWS = pWS; o.normalWS = nWS; o.positionCS = TransformWorldToHClip(pWS);
                o.colorFade = inst.ColorAndFade; o.paletteRow = inst.FlipAndMeta.w; o.fogFactor = ComputeFogFactor(o.positionCS.z);
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    o.shadowCoord = ComputeScreenPos(o.positionCS);
                #endif
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half4 tex = SampleCrowdAlbedo(i.uv, i.atlasIdx, i.paletteRow);
                clip(tex.a - _Cutoff);
                if (i.colorFade.a < 0.999h) clip(i.colorFade.a - BayerDither4x4(i.positionCS.xy) - 0.001h);
                half skinMask = _PreserveSkinTint * saturate((tex.r - tex.b) * 3.0h) * step(0.35h, tex.r);
                half3 albedo = lerp(tex.rgb * i.colorFade.rgb, tex.rgb, skinMask);

                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    float4 shadowCoord = i.shadowCoord;
                #else
                    float4 shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                #endif
                Light mainLight = GetMainLight(shadowCoord);
                half ndl = dot(normalize(i.normalWS), mainLight.direction);
                half3 lit = albedo * (_AmbientTint.rgb + mainLight.color * (lerp(saturate(ndl), ndl * 0.5h + 0.5h, _SunUseHalfLambert) * mainLight.shadowAttenuation * _SunWeight * _DirectLightScale));
                #if defined(_ADDITIONAL_LIGHTS)
                    InputData inputData = (InputData)0; inputData.positionWS = i.positionWS; inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                    uint lightCount = GetAdditionalLightsCount();
                    LIGHT_LOOP_BEGIN(lightCount)
                        Light addLight = GetAdditionalLight(lightIndex, i.positionWS);
                        lit += albedo * addLight.color * (addLight.distanceAttenuation * addLight.shadowAttenuation * 0.5h);
                    LIGHT_LOOP_END
                #endif
                lit = lit * lerp(_VerticalAoMin, 1.0h, saturate(i.localUv.y * 2.5h)) + _TopBounceTint.rgb * saturate(i.localUv.y) * 0.25h;
                return half4(MixFog(lit, i.fogFactor), 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Off ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            CrowdDepthVar Vert(CrowdAttr i) { return VertDepthCommon(i, true); }
            half4 Frag(CrowdDepthVar i) : SV_Target { ClipCrowdAlphaOnly(i.uv, i.atlasIdx, i.paletteRow, i.fade, i.positionCS.xy); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Off ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            CrowdDepthVar Vert(CrowdAttr i) { return VertDepthCommon(i, false); }
            half4 Frag(CrowdDepthVar i) : SV_Target { ClipCrowdAlphaOnly(i.uv, i.atlasIdx, i.paletteRow, i.fade, i.positionCS.xy); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            Cull Off ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            CrowdDepthVar Vert(CrowdAttr i) { return VertDepthCommon(i, false); }
            half4 Frag(CrowdDepthVar i) : SV_Target
            {
                ClipCrowdAlphaOnly(i.uv, i.atlasIdx, i.paletteRow, i.fade, i.positionCS.xy);
                half3 normal = normalize(i.normalWS);
                #if defined(_GBUFFER_NORMALS_OCT)
                    return half4(PackFloat2To888(saturate(PackNormalOctQuadEncode(normal) * 0.5 + 0.5)), 0.0h);
                #else
                    return half4(normal, 0.0h);
                #endif
            }
            ENDHLSL
        }
    }
}
