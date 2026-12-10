Shader "Hidden/ZeroEngine/SpriteSilhouetteOutline"
{
    Properties
    {
        [HDR] _SilhouetteOutlineColor ("Outline Color", Color) = (1, 1, 1, 1)
        _SilhouetteOutlineColorScale ("Outline Color Scale", Float) = 1
        _SilhouetteOutlineWidth ("Outline Width", Float) = 1
        _SilhouetteOutlineLit ("Use Scene Lighting", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _LIGHT_COOKIES
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_SilhouetteOutlineMask);
            SAMPLER(sampler_SilhouetteOutlineMask);
            float4 _SilhouetteOutlineMaskInfo;
            float4 _SilhouetteOutlineColor;
            float _SilhouetteOutlineColorScale;
            float _SilhouetteOutlineWidth;
            float _SilhouetteOutlineLit;
            float4 _SilhouetteOutlineAmbient;
            float4 _SilhouetteOutlineNormalWS;
            float _SilhouetteMainLightAtten;
            float _SilhouetteAdditionalLightCount;
            float4 _SilhouetteLightIndices0;
            float4 _SilhouetteLightIndices1;
            float4 _SilhouetteLightIndices2;
            float4 _SilhouetteLightIndices3;

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float fogFactor : TEXCOORD2;
                float fragEyeDepth : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS);
                output.positionCS = posInputs.positionCS;
                output.fragEyeDepth = -posInputs.positionVS.z;
                output.positionWS = posInputs.positionWS;
                output.uv = input.uv;
                output.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                return output;
            }

            float DeviceDepthToClipZ(float rawDepth)
            {
            #if defined(UNITY_REVERSED_Z)
                return rawDepth;
            #else
                return lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
            #endif
            }

            float SceneEyeDepthFromFragment(float fragEyeDepth, float fragRawDepth, float sceneRawDepth)
            {
            #if defined(UNITY_REVERSED_Z)
                if (sceneRawDepth <= 1e-7)
                    return 1e9;
            #else
                if (sceneRawDepth >= 1.0 - 1e-7)
                    return 1e9;
            #endif
                float clipDelta = DeviceDepthToClipZ(sceneRawDepth) - DeviceDepthToClipZ(fragRawDepth);
                if (unity_OrthoParams.w > 0.5)
                {
                    float p22 = UNITY_MATRIX_P[2][2];
                    if (abs(p22) <= 1e-8)
                        return fragEyeDepth;
                    return fragEyeDepth - clipDelta / p22;
                }
                float p23 = UNITY_MATRIX_P[2][3];
                if (abs(p23) <= 1e-8)
                    return fragEyeDepth;
                float invSceneDepth = rcp(max(fragEyeDepth, 1e-4)) + clipDelta / p23;
                return invSceneDepth <= 1e-6 ? 1e9 : rcp(invSceneDepth);
            }

            float MaskAlpha(float2 uv)
            {
                if (any(uv < 0) || any(uv >= 1)) return 0;
                return SAMPLE_TEXTURE2D_LOD(_SilhouetteOutlineMask, sampler_SilhouetteOutlineMask, uv, 0).r;
            }

            int GetSilhouetteLightIndex(int slot)
            {
                float4 pack = slot < 4 ? _SilhouetteLightIndices0
                    : (slot < 8 ? _SilhouetteLightIndices1
                    : (slot < 12 ? _SilhouetteLightIndices2 : _SilhouetteLightIndices3));
                int lane = slot & 3;
                return (int)round(lane == 0 ? pack.x : (lane == 1 ? pack.y : (lane == 2 ? pack.z : pack.w)));
            }

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                if (_SilhouetteOutlineColor.a <= 0.001) discard;

                float2 texel = max(_SilhouetteOutlineMaskInfo.xy, 0.000001);
                float2 cell = (floor(input.uv / texel) + 0.5) * texel;
                float center = MaskAlpha(cell);
                // Strictly exterior to the unified actor silhouette so multi-part Spine seams never get outlined.
                clip(0.499 - center);

                int width = clamp((int)round(_SilhouetteOutlineWidth), 1, 4);
                float neighbor = 0;
                [unroll]
                for (int step = 1; step <= 4; step++)
                {
                    if (step > width) break;
                    float2 offset = texel * step;
                    neighbor = max(neighbor, MaskAlpha(cell + float2(offset.x, 0)));
                    neighbor = max(neighbor, MaskAlpha(cell - float2(offset.x, 0)));
                    neighbor = max(neighbor, MaskAlpha(cell + float2(0, offset.y)));
                    neighbor = max(neighbor, MaskAlpha(cell - float2(0, offset.y)));
                }
                if (width >= 2)
                {
                    neighbor = max(neighbor, MaskAlpha(cell + float2(texel.x, texel.y)));
                    neighbor = max(neighbor, MaskAlpha(cell + float2(-texel.x, texel.y)));
                    neighbor = max(neighbor, MaskAlpha(cell + float2(texel.x, -texel.y)));
                    neighbor = max(neighbor, MaskAlpha(cell + float2(-texel.x, -texel.y)));
                }
                clip(neighbor - 0.5);

                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float sceneDepth = SampleSceneDepth(screenUV);
                float fragEyeDepth = max(input.fragEyeDepth, 1e-4);
                float sceneEyeDepth = SceneEyeDepthFromFragment(fragEyeDepth, input.positionCS.z, sceneDepth);
                float depthBias = max(0.001, fragEyeDepth * 0.00004);
                clip(sceneEyeDepth - fragEyeDepth + depthBias);

                float3 baseColor = _SilhouetteOutlineColor.rgb * _SilhouetteOutlineColorScale;
                if (_SilhouetteOutlineLit <= 0.5)
                    return float4(baseColor, _SilhouetteOutlineColor.a);

                half3 normalWS = SafeNormalize(half3(_SilhouetteOutlineNormalWS.xyz));
                float3 totalLight = _SilhouetteOutlineAmbient.rgb;

                // Evaluate URP Lambert diffuse lighting matching Specular=(0,0,0), Smoothness=0 Lit surfaces
                // without relying on per-object UnityPerDraw light arrays (which CommandBuffer.DrawMesh leaves zeroed).
                if (_SilhouetteMainLightAtten > 0.5)
                {
                    Light mainLight;
                    mainLight.direction = half3(_MainLightPosition.xyz);
                    mainLight.color = _MainLightColor.rgb;
                    mainLight.distanceAttenuation = _SilhouetteMainLightAtten;
                    mainLight.layerMask = _MainLightLayerMask;
                    #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE) || defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                        float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                        mainLight.shadowAttenuation = MainLightShadow(shadowCoord, input.positionWS, half4(1, 1, 1, 1), _MainLightOcclusionProbes);
                    #else
                        mainLight.shadowAttenuation = 1.0h;
                    #endif
                    #if defined(_LIGHT_COOKIES)
                        mainLight.color *= SampleMainLightCookie(input.positionWS);
                    #endif
                    float mainNdotL = saturate(dot(normalWS, mainLight.direction));
                    totalLight += float3(mainLight.color) * (mainLight.distanceAttenuation * mainLight.shadowAttenuation * mainNdotL);
                }

                #if defined(_ADDITIONAL_LIGHTS) || defined(_ADDITIONAL_LIGHTS_VERTEX)
                    #if USE_CLUSTER_LIGHT_LOOP
                        InputData inputData = (InputData)0;
                        inputData.positionWS = input.positionWS;
                        inputData.normalizedScreenSpaceUV = screenUV;
                        [loop] for (uint dirIndex = 0u; dirIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); ++dirIndex)
                        {
                            Light addDirLight = GetAdditionalLight(dirIndex, input.positionWS, half4(1, 1, 1, 1));
                            float addNdotL = saturate(dot(normalWS, addDirLight.direction));
                            totalLight += float3(addDirLight.color) * (addDirLight.distanceAttenuation * addDirLight.shadowAttenuation * addNdotL);
                        }
                        LIGHT_LOOP_BEGIN(0u)
                            Light addLight = GetAdditionalLight(lightIndex, input.positionWS, half4(1, 1, 1, 1));
                            float addNdotL = saturate(dot(normalWS, addLight.direction));
                            totalLight += float3(addLight.color) * (addLight.distanceAttenuation * addLight.shadowAttenuation * addNdotL);
                        LIGHT_LOOP_END
                    #else
                        int addCount = clamp((int)round(_SilhouetteAdditionalLightCount), 0, 16);
                        [loop] for (int i = 0; i < addCount; ++i)
                        {
                            int lightIndex = GetSilhouetteLightIndex(i);
                            Light addLight = GetAdditionalPerObjectLight(lightIndex, input.positionWS);
                            #if USE_STRUCTURED_BUFFER_FOR_LIGHT_DATA
                                half4 occlusionProbeChannels = _AdditionalLightsBuffer[lightIndex].occlusionProbeChannels;
                            #else
                                half4 occlusionProbeChannels = _AdditionalLightsOcclusionProbes[lightIndex];
                            #endif
                            addLight.shadowAttenuation = AdditionalLightShadow(lightIndex, input.positionWS, addLight.direction, half4(1, 1, 1, 1), occlusionProbeChannels);
                            #if defined(_LIGHT_COOKIES)
                                addLight.color *= SampleAdditionalLightCookie(lightIndex, input.positionWS);
                            #endif
                            float addNdotL = saturate(dot(normalWS, addLight.direction));
                            totalLight += float3(addLight.color) * (addLight.distanceAttenuation * addLight.shadowAttenuation * addNdotL);
                        }
                    #endif
                #endif

                float3 litColor = baseColor * totalLight;
                litColor = MixFog(litColor, input.fogFactor);
                return float4(litColor, _SilhouetteOutlineColor.a);
            }
            ENDHLSL
        }
    }
}
