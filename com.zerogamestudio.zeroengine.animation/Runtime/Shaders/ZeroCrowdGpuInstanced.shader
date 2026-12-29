Shader "ZeroEngine/HD2D/CrowdGpuInstanced"
{
    Properties
    {
        [NoScaleOffset]_MainTex("角色图集 / 索引图", 2D) = "white" {}
        [NoScaleOffset]_PaletteTex("可选色板贴图", 2D) = "white" {}
        _GridParams("网格参数 (Cols, Rows, CellW, CellH)", Vector) = (20, 20, 192, 192)
        _FootRow("足底基准行偏移（像素）", Float) = 4
        _UseIndexedPalette("启用索引色板 (0=RGBA, 1=R8+色板)", Float) = 0
        _PaletteRows("色板总行数", Float) = 50
        _AlphaCutoff("透明裁切阈值", Range(0.01, 0.99)) = 0.5
        _AmbientTint("环境光染色", Color) = (0.72, 0.74, 0.80, 1)
        _SunWeight("主光权重", Float) = 0.65
        _SunUseHalfLambert("启用半兰伯特主光 (0=平坦广告牌, 1=半兰伯特)", Float) = 1
        _PreserveSkinTint("启用肤色抗染与衣色微调 (0=直接染色, 1=肤色保护)", Float) = 0
        _VerticalAoMin("足底垂直遮蔽下限", Range(0.0, 1.0)) = 1.0
        _TopBounceTint("顶部天光补光", Color) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "AlphaTest"
            "RenderType" = "TransparentCutout"
        }

        Cull Off
        ZWrite On

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

        struct CrowdGpuAnimInstance
        {
            float4 positionScale;       // xyz = worldPos, w = uniformScale
            float4 cellOpacityBend;     // x = col, y = row, z = opacity, w = bend
            float4 tintFlash;           // rgb = linear tint, a = flash
            float4 facingPaletteMirror; // x = sin(yaw), y = cos(yaw), z = paletteRow, w = mirror (+1 / -1)
        };

        StructuredBuffer<CrowdGpuAnimInstance> _ZeroCrowdInstances;

        TEXTURE2D(_MainTex);
        TEXTURE2D(_PaletteTex);

        CBUFFER_START(UnityPerMaterial)
        float4 _GridParams;
        float _FootRow;
        float _UseIndexedPalette;
        float _PaletteRows;
        float _AlphaCutoff;
        half4 _AmbientTint;
        half _SunWeight;
        half _SunUseHalfLambert;
        half _PreserveSkinTint;
        half _VerticalAoMin;
        half4 _TopBounceTint;
        CBUFFER_END

        struct CrowdAttributes
        {
            float3 positionOS : POSITION;
            float2 uv : TEXCOORD0;
            uint instanceID : SV_InstanceID;
        };

        struct CrowdVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float3 positionWS : TEXCOORD1;
            float3 normalWS : TEXCOORD2;
            nointerpolation uint instanceID : TEXCOORD3;
            float fogFactor : TEXCOORD4;
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                float4 shadowCoord : TEXCOORD5;
            #endif
        };

        // 4x4 屏幕空间 Bayer 抖动阈值，使遮挡半透留在 AlphaTest 队列且顺序无关。
        float BayerThreshold4x4(float2 pixelPos)
        {
            uint2 p = uint2(pixelPos) & 3u;
            const float bayer[16] =
            {
                 0.0 / 16.0,  8.0 / 16.0,  2.0 / 16.0, 10.0 / 16.0,
                12.0 / 16.0,  4.0 / 16.0, 14.0 / 16.0,  6.0 / 16.0,
                 3.0 / 16.0, 11.0 / 16.0,  1.0 / 16.0,  9.0 / 16.0,
                15.0 / 16.0,  7.0 / 16.0, 13.0 / 16.0,  5.0 / 16.0
            };
            return bayer[p.y * 4u + p.x];
        }

        void TransformInstanceVertex(CrowdAttributes input, out float3 positionWS, out float3 normalWS)
        {
            CrowdGpuAnimInstance inst = _ZeroCrowdInstances[input.instanceID];
            float3 localPos = input.positionOS * inst.positionScale.w;
            float s = inst.facingPaletteMirror.x;
            float c = inst.facingPaletteMirror.y;

            // 绕 Y 轴按实例朝向旋转广告牌平面，零 per-instance 矩阵上传开销。
            float3 rotated = float3(
                localPos.x * c + localPos.z * s,
                localPos.y,
                -localPos.x * s + localPos.z * c);

            positionWS = inst.positionScale.xyz + rotated;
            normalWS = normalize(float3(-s, 0.0, -c));
        }

        half4 SampleCrowdPixel(CrowdVaryings input, out CrowdGpuAnimInstance inst)
        {
            inst = _ZeroCrowdInstances[input.instanceID];

            // 先执行 Bayer 抖动遮挡半透裁切，四条 URP Pass 保持严格一致。
            float opacity = saturate(inst.cellOpacityBend.z);
            if (opacity < 0.999)
            {
                clip(opacity - BayerThreshold4x4(input.positionCS.xy) - 0.001);
            }

            float2 uv = input.uv;
            if (inst.facingPaletteMirror.w < 0.0)
            {
                uv.x = 1.0 - uv.x;
            }

            float cellW = max(1.0, _GridParams.z);
            float cellH = max(1.0, _GridParams.w);
            int2 cellSize = int2((int)cellW, (int)cellH);
            int2 p = clamp((int2)floor(uv * float2(cellW, cellH)), int2(0, 0), cellSize - int2(1, 1));
            int2 pixel = int2(p.x, p.y - (int)_FootRow);

            // 拱手/微躬身程序化整格形变：保持足底锚点不变。
            float bend = inst.cellOpacityBend.w;
            if (bend > 0.001)
            {
                float bendMask = bend * smoothstep(cellH * 0.30, cellH * 0.69, (float)pixel.y);
                int look = ((int)inst.cellOpacityBend.y) & 3;
                float dirShift = (look == 1) ? -0.77 : ((look == 3) ? 0.77 : 0.0);
                pixel.x += (int)round(bendMask * dirShift);
                pixel.y += (int)round(bendMask);
                pixel = clamp(pixel, int2(0, -(int)_FootRow), cellSize - int2(1, 1));
            }

            clip((float)pixel.y);
            pixel.y = max(0, pixel.y);

            int cols = max(1, (int)_GridParams.x);
            int rows = max(1, (int)_GridParams.y);
            int col = clamp((int)inst.cellOpacityBend.x, 0, cols - 1);
            int rowTopDown = clamp((int)inst.cellOpacityBend.y, 0, rows - 1);
            int2 tile = int2(col, (rows - 1) - rowTopDown);
            int2 texel = tile * cellSize + pixel;

            if (_UseIndexedPalette > 0.5)
            {
                float idxNorm = LOAD_TEXTURE2D(_MainTex, texel).r;
                int colorId = (int)round(idxNorm * 255.0);
                clip((float)colorId - 0.5);
                int palRows = max(1, (int)_PaletteRows);
                int palRow = clamp((palRows - 1) - (int)inst.facingPaletteMirror.z, 0, palRows - 1);
                half3 palRgb = LOAD_TEXTURE2D(_PaletteTex, int2(colorId, palRow)).rgb;
                return half4(palRgb, 1.0);
            }

            half4 rgba = LOAD_TEXTURE2D(_MainTex, texel);
            clip(rgba.a - _AlphaCutoff);
            return rgba;
        }
        ENDHLSL

        Pass
        {
            Name "CrowdForward"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex CrowdVert
            #pragma fragment CrowdFrag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT

            CrowdVaryings CrowdVert(CrowdAttributes input)
            {
                CrowdVaryings o;
                TransformInstanceVertex(input, o.positionWS, o.normalWS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = input.uv;
                o.instanceID = input.instanceID;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    o.shadowCoord = ComputeScreenPos(o.positionCS);
                #endif
                return o;
            }

            half4 CrowdFrag(CrowdVaryings input) : SV_Target
            {
                CrowdGpuAnimInstance inst;
                half4 baseCol = SampleCrowdPixel(input, inst);
                half3 albedo;
                if (_PreserveSkinTint > 0.5)
                {
                    half skin = saturate((baseCol.r - 0.48) * 2.0) * saturate((baseCol.g - 0.27) * 4.0);
                    albedo = baseCol.rgb * lerp(lerp(half3(1.0, 1.0, 1.0), inst.tintFlash.rgb, 0.095), half3(1.0, 1.0, 1.0), skin);
                }
                else
                {
                    albedo = baseCol.rgb * inst.tintFlash.rgb;
                }

                #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                    float4 shadowCoord = input.shadowCoord;
                #else
                    float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                #endif
                Light mainLight = GetMainLight(shadowCoord);
                half ndl = _SunUseHalfLambert > 0.5
                    ? saturate(dot(normalize(input.normalWS), mainLight.direction) * 0.5 + 0.5)
                    : 1.0;
                half3 lit = albedo * _AmbientTint.rgb + albedo * mainLight.color * (mainLight.shadowAttenuation * ndl * _SunWeight);
                lit += _TopBounceTint.rgb * albedo * smoothstep(0.42, 0.94, input.uv.y);

                #if defined(_ADDITIONAL_LIGHTS)
                    InputData inputData = (InputData)0;
                    inputData.positionWS = input.positionWS;
                    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                    uint lightCount = GetAdditionalLightsCount();
                    LIGHT_LOOP_BEGIN(lightCount)
                        Light addLight = GetAdditionalLight(lightIndex, input.positionWS);
                        lit += albedo * addLight.color * min(0.45, addLight.distanceAttenuation) * 0.43;
                    LIGHT_LOOP_END
                #endif

                lit *= lerp(_VerticalAoMin, 1.0, smoothstep(0.07, 0.26, input.uv.y));
                lit = lerp(lit, half3(1.0, 1.0, 1.0), saturate(inst.tintFlash.a));
                lit = MixFog(lit, input.fogFactor);
                return half4(lit, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag

            float3 _LightDirection;

            CrowdVaryings ShadowVert(CrowdAttributes input)
            {
                CrowdVaryings o = (CrowdVaryings)0;
                TransformInstanceVertex(input, o.positionWS, o.normalWS);
                o.positionCS = ApplyShadowClamping(TransformWorldToHClip(o.positionWS + _LightDirection * 0.025));
                o.uv = input.uv;
                o.instanceID = input.instanceID;
                return o;
            }

            half4 ShadowFrag(CrowdVaryings input) : SV_Target
            {
                CrowdGpuAnimInstance inst;
                SampleCrowdPixel(input, inst);
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }

            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            CrowdVaryings DepthVert(CrowdAttributes input)
            {
                CrowdVaryings o = (CrowdVaryings)0;
                TransformInstanceVertex(input, o.positionWS, o.normalWS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = input.uv;
                o.instanceID = input.instanceID;
                return o;
            }

            half DepthFrag(CrowdVaryings input) : SV_Target
            {
                CrowdGpuAnimInstance inst;
                SampleCrowdPixel(input, inst);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormalsOnly" }

            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT

            CrowdVaryings DepthNormalsVert(CrowdAttributes input)
            {
                CrowdVaryings o = (CrowdVaryings)0;
                TransformInstanceVertex(input, o.positionWS, o.normalWS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = input.uv;
                o.instanceID = input.instanceID;
                return o;
            }

            half4 DepthNormalsFrag(CrowdVaryings input) : SV_Target
            {
                CrowdGpuAnimInstance inst;
                SampleCrowdPixel(input, inst);
                half3 normal = normalize(input.normalWS);
                #if defined(_GBUFFER_NORMALS_OCT)
                    float2 oct = PackNormalOctQuadEncode(normal);
                    return half4(PackFloat2To888(saturate(oct * 0.5 + 0.5)), 0.0);
                #else
                    return half4(normal, 0.0);
                #endif
            }
            ENDHLSL
        }
    }
}
