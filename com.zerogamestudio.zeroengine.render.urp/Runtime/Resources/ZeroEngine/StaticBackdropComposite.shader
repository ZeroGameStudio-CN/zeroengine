Shader "Hidden/ZeroEngine/StaticBackdropComposite"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Cull Off
        Blend Off

        // Pass 0: Capture exact 1:1 native HDR/LDR Color into _cachedColorRt (zero flip, zero filtering).
        Pass
        {
            Name "CaptureStaticColor"
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragCaptureColor
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D_X(_ZEStaticSourceColor);

            half4 FragCaptureColor(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                int2 coord = int2(input.positionCS.xy);
                return LOAD_TEXTURE2D_X(_ZEStaticSourceColor, coord);
            }
            ENDHLSL
        }

        // Pass 1: Capture exact 1:1 raw hardware depth into R32_SFloat (zero flip, zero filtering).
        Pass
        {
            Name "CaptureStaticDepth"
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragCaptureDepth
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D_X_FLOAT(_ZEStaticSourceDepth);

            float FragCaptureDepth(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                int2 coord = int2(input.positionCS.xy);
                return LOAD_TEXTURE2D_X(_ZEStaticSourceDepth, coord).r;
            }
            ENDHLSL
        }

        // Pass 2: Restore cached 100% native Color + Depth into active URP targets (exact 1:1 pixel load).
        Pass
        {
            Name "RestoreStaticColorAndDepth"
            ZWrite On
            ZTest Always

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragRestore
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D(_ZEStaticBackdropColor);
            TEXTURE2D_FLOAT(_ZEStaticBackdropDepth);

            struct RestoreOutput
            {
                half4 color : SV_Target;
                float depth : SV_Depth;
            };

            RestoreOutput FragRestore(Varyings input)
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                int2 coord = int2(input.positionCS.xy);
                RestoreOutput o;
                o.color = LOAD_TEXTURE2D(_ZEStaticBackdropColor, coord);
                o.depth = LOAD_TEXTURE2D(_ZEStaticBackdropDepth, coord).r;
                return o;
            }
            ENDHLSL
        }

        // Pass 3: Sync combined activeDepthTexture into a separate DepthOnly prepass _CameraDepthTexture (e.g. when SSAO is active).
        Pass
        {
            Name "SyncDepthToAttachment"
            ColorMask 0
            ZWrite On
            ZTest Always

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragSyncDepth
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D_X_FLOAT(_ZEStaticSourceDepth);

            float FragSyncDepth(Varyings input) : SV_Depth
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                int2 coord = int2(input.positionCS.xy);
                return LOAD_TEXTURE2D_X(_ZEStaticSourceDepth, coord).r;
            }
            ENDHLSL
        }

        // Pass 4: Color-only 1:1 restore (ZWrite Off, NO SV_Depth, preserves 100% hardware Hi-Z compression).
        Pass
        {
            Name "RestoreStaticColorOnly"
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragRestoreColorOnly
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D(_ZEStaticBackdropColor);

            half4 FragRestoreColorOnly(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                int2 coord = int2(input.positionCS.xy);
                return LOAD_TEXTURE2D(_ZEStaticBackdropColor, coord);
            }
            ENDHLSL
        }

        // Pass 5: Hardware-merge static depth into R32_SFloat _CameraDepthTexture (Reversed-Z: Max keeps nearest depth).
        Pass
        {
            Name "MergeStaticDepthReversedZ"
            ZWrite Off
            ZTest Always
            Blend One One
            BlendOp Max

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragMergeDepth
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D_X_FLOAT(_ZEStaticSourceDepth);

            float FragMergeDepth(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                int2 coord = int2(input.positionCS.xy);
                return LOAD_TEXTURE2D_X(_ZEStaticSourceDepth, coord).r;
            }
            ENDHLSL
        }

        // Pass 6: Hardware-merge static depth into R32_SFloat _CameraDepthTexture (Standard-Z: Min keeps nearest depth).
        Pass
        {
            Name "MergeStaticDepthStandardZ"
            ZWrite Off
            ZTest Always
            Blend One One
            BlendOp Min

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragMergeDepthStd
            #pragma target 3.5

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D_X_FLOAT(_ZEStaticSourceDepth);

            float FragMergeDepthStd(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                int2 coord = int2(input.positionCS.xy);
                return LOAD_TEXTURE2D_X(_ZEStaticSourceDepth, coord).r;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
