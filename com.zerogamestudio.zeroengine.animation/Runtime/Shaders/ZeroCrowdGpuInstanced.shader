Shader "ZeroEngine/Animation/CrowdGpuInstanced"
{
    Properties
    {
        _BaseMap("Atlas Diffuse", 2D) = "white" {}
        _PaletteLutTex("Palette LUT (Optional)", 2D) = "white" {}
        _Cutoff("Alpha Cutoff", Range(0.01, 0.99)) = 0.5
        _AmbientTint("Ambient Tint", Color) = (0.85, 0.85, 0.9, 1)
        _DirectLightScale("Direct Light Scale", Range(0, 2)) = 1.0
        _SunWeight("Sun Light Weight", Range(0, 1)) = 1.0
        _SunUseHalfLambert("Sun Half-Lambert", Range(0, 1)) = 0.0
        _PreserveSkinTint("Preserve Skin Tint", Range(0, 1)) = 0.0
        _VerticalAoMin("Vertical AO Min", Range(0, 1)) = 1.0
        _TopBounceTint("Top Bounce Tint", Color) = (0, 0, 0, 0)
        _UsePaletteSwap("Enable Palette Swap", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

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
        TEXTURE2D(_PaletteLutTex); SAMPLER(sampler_PaletteLutTex);

        CBUFFER_START(UnityPerMaterial)
            float _Cutoff;
            half4 _AmbientTint;
            half _DirectLightScale;
            half _SunWeight;
            half _SunUseHalfLambert;
            half _PreserveSkinTint;
            half _VerticalAoMin;
            half4 _TopBounceTint;
            float _UsePaletteSwap;
        CBUFFER_END

        void ResolveInstanceUv(CrowdGpuInstanceData inst, float2 localUv, out float2 uv, out float flipX)
        {
            flipX = inst.FlipAndMeta.x;
            float4 rect = inst.UvRect;
            if (_ZeroUseGpuFrameLut > 0.5)
            {
                uint trackIdx = (uint)max(0.0, rect.x);
                AnimGpuTrackDesc tr = _ZeroAnimTracks[trackIdx];
                float dur = max(0.0001, tr.TotalDurationSeconds);
                float t = ((tr.Flags & 1u) != 0u ? frac(max(0.0, rect.y) / dur) * dur : min(max(0.0, rect.y), dur)) + 1e-4;
                uint lo = 0u, hi = max(1u, tr.FrameCount) - 1u;
                // GPU 二分查找当前帧（8 次迭代覆盖 <=256 帧轨，零分支发散）
                [unroll]
                for (int step = 0; step < 8; step++)
                {
                    uint mid = (lo + hi) >> 1;
                    float endT = _ZeroAnimFrames[tr.FrameStart + mid].EndTimeSeconds;
                    if (t < endT) hi = mid; else lo = min(hi, mid + 1u);
                }
                AnimGpuFrameEntry fr = _ZeroAnimFrames[tr.FrameStart + lo];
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
            normalWS = normalize(float3(s, 0.15, c));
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

        half4 SampleCrowdAlbedo(float2 uv, float paletteRow)
        {
            half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
            if (_UsePaletteSwap > 0.5 && paletteRow >= 0.0)
            {
                half4 swapped = SAMPLE_TEXTURE2D(_PaletteLutTex, sampler_PaletteLutTex, float2(tex.r, paletteRow));
                tex.rgb = swapped.rgb;
            }
            return tex;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull Off ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ _SHADOWS_SOFT

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                half4 colorFade : TEXCOORD3;
                float3 extra : TEXCOORD4; // x=localY, y=fogFactor, z=paletteRow
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS;
                float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                float flipX;
                ResolveInstanceUv(inst, input.uv, o.uv, flipX);
                o.positionWS = pWS;
                o.normalWS = nWS;
                o.positionCS = TransformWorldToHClip(pWS);
                o.colorFade = inst.ColorAndFade;
                o.extra = float3(input.uv.y, ComputeFogFactor(o.positionCS.z), inst.FlipAndMeta.w);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half4 tex = SampleCrowdAlbedo(i.uv, i.extra.z);
                clip(tex.a - _Cutoff);
                if (i.colorFade.a < 0.999h) clip(i.colorFade.a - BayerDither4x4(i.positionCS.xy));

                half3 baseRgb = tex.rgb;
                half skinMask = _PreserveSkinTint > 0.5h ? step(0.18h, baseRgb.r - baseRgb.b) * step(0.45h, baseRgb.r) : 0.0h;
                half3 albedo = baseRgb * lerp(i.colorFade.rgb, half3(1, 1, 1), skinMask);

                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    float4 shadowCoord = ComputeScreenPos(TransformWorldToHClip(i.positionWS));
                #else
                    float4 shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                #endif
                Light mainLight = GetMainLight(shadowCoord);
                half3 nWS = normalize(i.normalWS);
                half ndl = dot(nWS, mainLight.direction);
                half lambert = lerp(max(0.25h, abs(ndl)), ndl * 0.5h + 0.5h, _SunUseHalfLambert);
                half3 lighting = _AmbientTint.rgb + mainLight.color * (lambert * mainLight.shadowAttenuation * _DirectLightScale * _SunWeight);

                #if defined(_ADDITIONAL_LIGHTS)
                    InputData inputData = (InputData)0;
                    inputData.positionWS = i.positionWS;
                    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                    uint lightCount = GetAdditionalLightsCount();
                    LIGHT_LOOP_BEGIN(lightCount)
                        Light addLight = GetAdditionalLight(lightIndex, i.positionWS);
                        lighting += addLight.color * (addLight.distanceAttenuation * addLight.shadowAttenuation * 0.65h);
                    LIGHT_LOOP_END
                #endif

                half ao = lerp(_VerticalAoMin, 1.0h, saturate(i.extra.x));
                half3 col = albedo * lighting * ao + _TopBounceTint.rgb * saturate(i.extra.x) * _TopBounceTint.a;
                col = MixFog(col, i.extra.y);
                return half4(col, 1.0h);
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

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half fade : TEXCOORD1; };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS; float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                float flipX; ResolveInstanceUv(inst, input.uv, o.uv, flipX);
                o.positionCS = TransformWorldToHClip(pWS);
                #if UNITY_REVERSED_Z
                    o.positionCS.z = min(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    o.positionCS.z = max(o.positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                o.fade = inst.ColorAndFade.a;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - _Cutoff);
                if (i.fade < 0.999h) clip(i.fade - BayerDither4x4(i.positionCS.xy));
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull Off ZWrite On ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half fade : TEXCOORD1; };
            Varyings Vert(Attributes input)
            {
                Varyings o; CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS; float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                float flipX; ResolveInstanceUv(inst, input.uv, o.uv, flipX);
                o.positionCS = TransformWorldToHClip(pWS); o.fade = inst.ColorAndFade.a;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - _Cutoff);
                if (i.fade < 0.999h) clip(i.fade - BayerDither4x4(i.positionCS.xy));
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            Cull Off ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; uint instanceID : SV_InstanceID; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 normalWS : TEXCOORD1; half fade : TEXCOORD2; };
            Varyings Vert(Attributes input)
            {
                Varyings o; CrowdGpuInstanceData inst = _ZeroCrowdInstances[input.instanceID];
                float3 nWS; float3 pWS = ComputeCrowdWorldPos(inst, input.positionOS, nWS);
                float flipX; ResolveInstanceUv(inst, input.uv, o.uv, flipX);
                o.positionCS = TransformWorldToHClip(pWS); o.normalWS = nWS; o.fade = inst.ColorAndFade.a;
                return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - _Cutoff);
                if (i.fade < 0.999h) clip(i.fade - BayerDither4x4(i.positionCS.xy));
                return half4(NormalizeNormalPerPixel(i.normalWS), 0.0h);
            }
            ENDHLSL
        }
    }
}
