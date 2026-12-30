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

        struct CrowdGpuInstanceData
        {
            float4 PosAndScale;
            float4 UvRect;
            float4 ColorAndFade;
            float4 FlipAndMeta; // x=flipX, y=yawRad, z=aspect, w=paletteRow(<0 off)
        };

        struct AnimGpuTrackDesc
        {
            uint FrameStart;
            uint FrameCount;
            float TotalDurationSeconds;
            uint Flags; // bit 0: Loop, bit 1: MirrorX
        };

        struct AnimGpuFrameEntry
        {
            float EndTimeSeconds;
            uint CellCol;
            uint CellRow;
            uint AtlasIndex;
        };

        StructuredBuffer<CrowdGpuInstanceData> _ZeroCrowdInstances;
        StructuredBuffer<AnimGpuTrackDesc> _ZeroAnimTracks;
        StructuredBuffer<AnimGpuFrameEntry> _ZeroAnimFrames;
        float _ZeroUseGpuFrameLut;

        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        TEXTURE2D_ARRAY(_BaseMapArray); SAMPLER(sampler_BaseMapArray);
        TEXTURE2D(_PaletteLutTex); SAMPLER(sampler_PaletteLutTex);

        CBUFFER_START(UnityPerMaterial)
            float _UseTextureArray;
            float _PaletteSwapMode;
            float _PaletteRows;
            float _Cutoff;
            half4 _AmbientTint;
            half _DirectLightScale;
            half _SunWeight;
            half _SunUseHalfLambert;
            half _PreserveSkinTint;
            half _VerticalAoMin;
            half4 _TopBounceTint;
        CBUFFER_END

        void ResolveInstanceUv(CrowdGpuInstanceData inst, float2 localUv, out float2 uv, out uint atlasIdx, out float flipX)
        {
            flipX = inst.FlipAndMeta.x;
            atlasIdx = 0u;
            float4 rect = inst.UvRect;
            if (_ZeroUseGpuFrameLut > 0.5)
            {
                uint trackIdx = (uint)max(0.0, rect.x);
                AnimGpuTrackDesc tr = _ZeroAnimTracks[trackIdx];
                float dur = max(0.0001, tr.TotalDurationSeconds);
                float t;
                if ((tr.Flags & 1u) != 0u)
                {
                    float wrapped = fmod(rect.y, dur);
                    if (wrapped < 0.0) wrapped += dur;
                    t = wrapped + 1e-4;
                }
                else
                {
                    t = clamp(rect.y, 0.0, dur) + 1e-4;
                }
                uint lo = 0u, hi = max(1u, tr.FrameCount) - 1u;
                // 顶点阶段 8 步展开 GPU 二分查表（每角色仅 4 次顶点求值，零片元 Buffer 带宽）
                [unroll]
                for (int step = 0; step < 8; step++)
                {
                    uint mid = (lo + hi) >> 1;
                    float endT = _ZeroAnimFrames[tr.FrameStart + mid].EndTimeSeconds;
                    if (t < endT) hi = mid; else lo = min(hi, mid + 1u);
                }
                AnimGpuFrameEntry fr = _ZeroAnimFrames[tr.FrameStart + lo];
                atlasIdx = fr.AtlasIndex;
                float cols = max(1.0, rect.z);
                float rows = max(1.0, rect.w);
                float invC = 1.0 / cols, invR = 1.0 / rows;
                rect = float4(fr.CellCol * invC, (rows - 1.0 - fr.CellRow) * invR, invC, invR);
                if ((tr.Flags & 2u) != 0u) flipX = 1.0 - flipX;
            }
            float u = lerp(localUv.x, 1.0 - localUv.x, flipX);
            uv = rect.xy + float2(u, localUv.y) * rect.zw;
        }

        float3 ComputeCrowdWorldPos(CrowdGpuInstanceData inst, float3 posOS, out float3 normalWS)
        {
            float h = max(0.01, inst.PosAndScale.w);
            float w = h * max(0.05, inst.FlipAndMeta.z);
            float s, c;
            sincos(inst.FlipAndMeta.y, s, c);
            float3 right = float3(c, 0.0, -s);
            // 面向摄像机侧的广告牌法线（与 P5 统一：yaw=camera.y 时 (-s, 0.15, -c) 朝向镜头）
            normalWS = normalize(float3(-s, 0.15, -c));
            return inst.PosAndScale.xyz + right * (posOS.x * w) + float3(0.0, posOS.y * h, 0.0);
        }

        half BayerDither4x4(float2 posSS)
        {
            static const half m[16] = {
                0.0/16.0,  8.0/16.0,  2.0/16.0, 10.0/16.0,
                12.0/16.0, 4.0/16.0, 14.0/16.0,  6.0/16.0,
                3.0/16.0, 11.0/16.0,  1.0/16.0,  9.0/16.0,
                15.0/16.0, 7.0/16.0, 13.0/16.0,  5.0/16.0
            };
            uint2 p = (uint2)posSS & 3u;
            return m[p.y * 4u + p.x];
        }

        half4 SampleRawAtlas(float2 uv, uint atlasIdx)
        {
            if (_UseTextureArray > 0.5)
                return SAMPLE_TEXTURE2D_ARRAY(_BaseMapArray, sampler_BaseMapArray, uv, atlasIdx);
            return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
        }

        half4 SampleCrowdAlbedo(float2 uv, uint atlasIdx, float paletteRow)
        {
            half4 tex = SampleRawAtlas(uv, atlasIdx);
            if (_PaletteSwapMode > 0.5 && paletteRow >= 0.0)
            {
                float rows = max(1.0, _PaletteRows);
                float vRow = rows > 1.5 ? ((floor(paletteRow) + 0.5) / rows) : saturate(paletteRow);
                if (_PaletteSwapMode < 1.5)
                {
                    // Mode 1: IndexedR8（R 通道为调色板索引，0 为透明背景）
                    float idx = round(tex.r * 255.0);
                    clip(idx - 0.5);
                    tex.rgb = SAMPLE_TEXTURE2D(_PaletteLutTex, sampler_PaletteLutTex, float2((idx + 0.5) / 256.0, vRow)).rgb;
                    tex.a = 1.0h;
                }
                else
                {
                    // Mode 2: GradientLuminance（按 sRGB 感知亮度映射 1D 渐变行）
                    half lum = dot(LinearToSRGB(tex.rgb), half3(0.299h, 0.587h, 0.114h));
                    tex.rgb = SAMPLE_TEXTURE2D(_PaletteLutTex, sampler_PaletteLutTex, float2(saturate(lum), vRow)).rgb;
                }
            }
            return tex;
        }

        void ClipCrowdAlphaOnly(float2 uv, uint atlasIdx, half fade, float2 posSS)
        {
            half4 tex = SampleRawAtlas(uv, atlasIdx);
            if (_PaletteSwapMode > 0.5 && _PaletteSwapMode < 1.5)
                clip(round(tex.r * 255.0) - 0.5);
            else
                clip(tex.a - _Cutoff);
            if (fade < 0.999h) clip(fade - BayerDither4x4(posSS) - 0.001h);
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
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fog

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 localUv : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                float3 normalWS : TEXCOORD3;
                half4 colorFade : TEXCOORD4;
                nointerpolation float paletteRow : TEXCOORD5;
                nointerpolation uint atlasIdx : TEXCOORD6;
                float fogFactor : TEXCOORD7;
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    float4 shadowCoord : TEXCOORD8;
                #endif
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS;
                float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                float flipX;
                ResolveInstanceUv(inst, input.uv, o.uv, o.atlasIdx, flipX);
                o.localUv = input.uv;
                o.positionWS = pWS;
                o.normalWS = nWS;
                o.positionCS = TransformWorldToHClip(pWS);
                o.colorFade = inst.ColorAndFade;
                o.paletteRow = inst.FlipAndMeta.w;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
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
                half diff = lerp(saturate(ndl), ndl * 0.5h + 0.5h, _SunUseHalfLambert);
                half3 lit = albedo * (_AmbientTint.rgb + mainLight.color * (diff * mainLight.shadowAttenuation * _SunWeight * _DirectLightScale));

                #if defined(_ADDITIONAL_LIGHTS)
                    InputData inputData = (InputData)0;
                    inputData.positionWS = i.positionWS;
                    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                    uint lightCount = GetAdditionalLightsCount();
                    LIGHT_LOOP_BEGIN(lightCount)
                        Light addLight = GetAdditionalLight(lightIndex, i.positionWS);
                        lit += albedo * addLight.color * (addLight.distanceAttenuation * addLight.shadowAttenuation * 0.5h);
                    LIGHT_LOOP_END
                #endif

                half ao = lerp(_VerticalAoMin, 1.0h, saturate(i.localUv.y * 2.5h));
                lit = lit * ao + _TopBounceTint.rgb * saturate(i.localUv.y) * 0.25h;
                lit = MixFog(lit, i.fogFactor);
                return half4(lit, 1.0h);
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

            float3 _LightDirection;

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half fade : TEXCOORD1; nointerpolation uint atlasIdx : TEXCOORD2; };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS; float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                float flipX; ResolveInstanceUv(inst, input.uv, o.uv, o.atlasIdx, flipX);
                float3 biasedWS = ApplyShadowBias(pWS, nWS, _LightDirection);
                o.positionCS = TransformWorldToHClip(biasedWS);
                #if UNITY_REVERSED_Z
                    o.positionCS.z = min(o.positionCS.z, UNITY_NEAR_CLIP_VALUE * o.positionCS.w);
                #else
                    o.positionCS.z = max(o.positionCS.z, UNITY_NEAR_CLIP_VALUE * o.positionCS.w);
                #endif
                o.fade = inst.ColorAndFade.a;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                ClipCrowdAlphaOnly(i.uv, i.atlasIdx, i.fade, i.positionCS.xy);
                return 0;
            }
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

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half fade : TEXCOORD1; nointerpolation uint atlasIdx : TEXCOORD2; };
            Varyings Vert(Attributes input)
            {
                Varyings o; CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS; float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                float flipX; ResolveInstanceUv(inst, input.uv, o.uv, o.atlasIdx, flipX);
                o.positionCS = TransformWorldToHClip(pWS); o.fade = inst.ColorAndFade.a;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                ClipCrowdAlphaOnly(i.uv, i.atlasIdx, i.fade, i.positionCS.xy);
                return 0;
            }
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

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 normalWS : TEXCOORD1; half fade : TEXCOORD2; nointerpolation uint atlasIdx : TEXCOORD3; };
            Varyings Vert(Attributes input)
            {
                Varyings o; CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS; float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                float flipX; ResolveInstanceUv(inst, input.uv, o.uv, o.atlasIdx, flipX);
                o.positionCS = TransformWorldToHClip(pWS); o.normalWS = nWS; o.fade = inst.ColorAndFade.a;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                ClipCrowdAlphaOnly(i.uv, i.atlasIdx, i.fade, i.positionCS.xy);
                half3 normal = normalize(i.normalWS);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(normal);
                    return half4(PackFloat2To888(saturate(oct * 0.5 + 0.5)), 0.0h);
                #else
                    return half4(normal, 0.0h);
                #endif
            }
            ENDHLSL
        }
    }
}
