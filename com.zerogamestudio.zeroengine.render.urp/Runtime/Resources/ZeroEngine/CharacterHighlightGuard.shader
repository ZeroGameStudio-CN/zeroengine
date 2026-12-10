Shader "Hidden/ZeroEngine/CharacterHighlightGuard"
{
    Properties
    {
        _GuardActorTex("Actor Texture", 2D) = "white" {}
        _GuardActorST("Actor ST", Vector) = (1,1,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        TEXTURE2D(_GuardActorTex); SAMPLER(sampler_GuardActorTex);
        TEXTURE2D_X(_GuardSceneColor);
        TEXTURE2D_X(_GuardRestoreDelta);
        float4 _GuardActorST;
        float4 _GuardSceneScaleBias;
        float4 _ZeroCharWhiteGuard;   // x: strength, y: knee (linear), z: ceiling (linear), w: chromaProtect
        float4 _GuardPostScaleBias;
        float4 _GuardPostTexelHalf;
        float4 _GuardRestoreScaleBias;
        float4 _GuardRestoreTexelHalf;
        float4 _GuardRestoreParams;   // x: restoreStrength, y: maxGain, zw: unused
        float4 _GuardRestorePanini;   // xy: viewExtents, z: paniniD, w: paniniS
        float4 _GuardRestoreDistort1; // xy: center, zw: axisMultiplier
        float4 _GuardRestoreDistort2; // x: theta/invTheta, y: sigma, z: invScale, w: intensity100

        struct GuardAttributes
        {
            float3 positionOS : POSITION;
            float2 uv : TEXCOORD0;
            float4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct GuardVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float alpha : TEXCOORD1;
            float fragEyeDepth : TEXCOORD2;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        struct GuardMrtOutput
        {
            float4 color : SV_Target0;
            float4 restoreDelta : SV_Target1;
        };

        struct RestoreVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        GuardVaryings GuardVert(GuardAttributes input)
        {
            GuardVaryings output;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            float3 posWS = TransformObjectToWorld(input.positionOS);
            output.positionCS = TransformWorldToHClip(posWS);
            output.fragEyeDepth = -TransformWorldToView(posWS).z;
            output.uv = input.uv;
            output.alpha = input.color.a;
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

        float3 ApplyCharacterHighlightGuard(float3 color)
        {
            float strength = saturate(_ZeroCharWhiteGuard.x);
            if (strength <= 0.001) return color;
            float3 c = max(color, 0);
            float peak = max(c.r, max(c.g, c.b));
            float knee = max(_ZeroCharWhiteGuard.y, 0.01);
            if (peak <= knee) return color;

            float ceiling = max(_ZeroCharWhiteGuard.z, knee + 0.05);
            float headroom = ceiling - knee;
            float over = peak - knee;
            float compressedPeak = knee + headroom * (over / (over + headroom));

            float whiteWeight = 1.0;
            if (_ZeroCharWhiteGuard.w > 0.5)
            {
                float3 normalized = c / peak;
                float valley = min(normalized.r, min(normalized.g, normalized.b));
                float minPerceptual = pow(saturate(valley), 0.454545);
                whiteWeight = smoothstep(0.38, 0.68, minPerceptual);
            }

            float targetPeak = lerp(peak, compressedPeak, whiteWeight * strength);
            return c * (targetPeak / peak);
        }

        float4 SampleGuardedActorSource(GuardVaryings input)
        {
            float2 srcUV = input.uv * _GuardActorST.xy + _GuardActorST.zw;
            float alpha = SAMPLE_TEXTURE2D(_GuardActorTex, sampler_GuardActorTex, srcUV).a * input.alpha;
            clip(alpha - 0.01);
            float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
            float sceneDepth = SampleSceneDepth(screenUV);
            float fragEyeDepth = max(input.fragEyeDepth, 1e-4);
            float sceneEyeDepth = SceneEyeDepthFromFragment(fragEyeDepth, input.positionCS.z, sceneDepth);
            float depthTolerance = max(0.002, fragEyeDepth * 0.00008);
            clip(depthTolerance - abs(fragEyeDepth - sceneEyeDepth));
            float2 sceneUV = screenUV * _GuardSceneScaleBias.xy + _GuardSceneScaleBias.zw;
            return SAMPLE_TEXTURE2D_X(_GuardSceneColor, sampler_PointClamp, sceneUV);
        }

        float4 GuardFrag(GuardVaryings input) : SV_Target0
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float4 original = SampleGuardedActorSource(input);
            return float4(ApplyCharacterHighlightGuard(original.rgb), original.a);
        }

        GuardMrtOutput GuardFragMRT(GuardVaryings input)
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float4 original = SampleGuardedActorSource(input);
            float strength = saturate(_ZeroCharWhiteGuard.x);
            float peak = max(original.r, max(original.g, original.b));
            float knee = max(_ZeroCharWhiteGuard.y, 0.01);

            GuardMrtOutput output;
            if (strength <= 0.001 || peak <= knee)
            {
                output.color = original;
                output.restoreDelta = 0.0;
                return output;
            }

            float3 origRgb = max(original.rgb, 0.0);
            float3 compressed = ApplyCharacterHighlightGuard(origRgb);
            float3 delta = max(origRgb - compressed, 0.0);
            float compressedPeak = max(compressed.r, max(compressed.g, compressed.b));

            output.color = float4(compressed, original.a);
            output.restoreDelta = float4(delta, compressedPeak);
            return output;
        }

        float2 ApplyLensDistortionBackward(float2 uv, float4 p1, float4 p2)
        {
            uv = (uv - 0.5) * p2.z + 0.5;
            float2 ruv = p1.zw * (uv - 0.5 - p1.xy);
            float ru = length(ruv);
            UNITY_BRANCH
            if (p2.w > 0.0)
            {
                float wu = ru * p2.x;
                ru = tan(wu) * rcp(ru * p2.y + HALF_MIN);
                uv = uv + ruv * (ru - 1.0);
            }
            else if (ru > 1e-5)
            {
                ru = rcp(ru) * p2.x * atan(ru * p2.y);
                uv = uv + ruv * (ru - 1.0);
            }
            return uv;
        }

        float2 ApplyPaniniBackward(float2 uv, float4 params)
        {
            float d = params.z;
            float2 viewPos = (2.0 * uv - 1.0) * params.xy * params.w;
            float2 projPos;
            UNITY_BRANCH
            if (1.0 - abs(d) > 1e-5)
            {
                float viewDist = 1.0 + d;
                float viewHypSq = viewPos.x * viewPos.x + viewDist * viewDist;
                float isectD = viewPos.x * d;
                float isectDiscrim = max(viewHypSq - isectD * isectD, 0.0);
                float cylDistMinusD = (-isectD * viewPos.x + viewDist * sqrt(isectDiscrim)) / viewHypSq;
                float cylDist = cylDistMinusD + d;
                float2 cylPos = viewPos * (cylDist / viewDist);
                projPos = cylPos / max(cylDist - d, 1e-5);
            }
            else
            {
                const float viewDist = 2.0;
                const float viewDistSq = 4.0;
                float viewHyp = sqrt(viewPos.x * viewPos.x + viewDistSq);
                float cylHyp = viewHyp - (viewPos.x * viewPos.x) / viewHyp;
                float cylHypFrac = cylHyp / viewHyp;
                float cylDist = viewDist * cylHypFrac;
                float2 cylPos = viewPos * cylHypFrac;
                projPos = cylPos / max(cylDist - 1.0, 1e-5);
            }

            float2 projNdc = projPos / params.xy;
            return projNdc * 0.5 + 0.5;
        }

        RestoreVaryings RestoreVert(Attributes input)
        {
            RestoreVaryings output;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
            output.uv = GetFullScreenTriangleTexCoord(input.vertexID);
            return output;
        }

        float4 RestoreFrag(RestoreVaryings input) : SV_Target0
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.uv;
            float2 postUV = uv * _GuardPostScaleBias.xy + _GuardPostScaleBias.zw;
            float4 postColor = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, postUV);

            float restoreStrength = saturate(_GuardRestoreParams.x);
            if (restoreStrength <= 0.001) return postColor;

            float2 srcUV = uv;
            UNITY_BRANCH
            if (abs(_GuardRestoreDistort2.w) > 1e-4)
            {
                srcUV = ApplyLensDistortionBackward(srcUV, _GuardRestoreDistort1, _GuardRestoreDistort2);
                srcUV = clamp(srcUV, _GuardPostTexelHalf.xy, 1.0 - _GuardPostTexelHalf.xy);
            }

            UNITY_BRANCH
            if (_GuardRestorePanini.z > 1e-5)
            {
                srcUV = ApplyPaniniBackward(srcUV, _GuardRestorePanini);
            }

            float2 clampedUV = clamp(srcUV, _GuardRestoreTexelHalf.xy, 1.0 - _GuardRestoreTexelHalf.xy);
            float2 deltaUV = clampedUV * _GuardRestoreScaleBias.xy + _GuardRestoreScaleBias.zw;
            float4 deltaSample = SAMPLE_TEXTURE2D_X(_GuardRestoreDelta, sampler_LinearClamp, deltaUV);

            float3 delta = max(deltaSample.rgb, 0.0);
            float compressedPeak = deltaSample.a;
            float deltaPeak = max(delta.r, max(delta.g, delta.b));
            if (deltaPeak <= 1e-4 || compressedPeak <= 1e-4) return postColor;

            float3 compressed = delta * (compressedPeak / deltaPeak);
            float maxGain = max(_GuardRestoreParams.y, 0.0);
            float3 gain = clamp(max(postColor.rgb, 0.0) / max(compressed, 1e-4), 0.0, maxGain);
            float3 restored = postColor.rgb + delta * gain * restoreStrength;
            return float4(restored, postColor.a);
        }
        ENDHLSL

        Pass
        {
            Name "CharacterHighlightGuard"
            Blend Off
            HLSLPROGRAM
            #pragma vertex GuardVert
            #pragma fragment GuardFrag
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "CharacterHighlightGuardMRT"
            Blend Off
            HLSLPROGRAM
            #pragma vertex GuardVert
            #pragma fragment GuardFragMRT
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "CharacterHighlightRestore"
            Blend Off
            HLSLPROGRAM
            #pragma vertex RestoreVert
            #pragma fragment RestoreFrag
            ENDHLSL
        }
    }
}
