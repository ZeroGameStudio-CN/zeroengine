Shader "Hidden/ZeroEngine/ThresholdFocus"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _ThresholdLens;
        CBUFFER_END

        half3 ReadEye(float2 uv)
        {
            return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rgb;
        }

        // Two separable passes over the current camera image. No previous image is retained.
        half3 Focus(float2 uv, float2 axis)
        {
            float2 fromEye = uv - float2(.5, .478);
            float perimeter = saturate(dot(fromEye, fromEye) * 3.12);
            float radius = _ThresholdLens.x * lerp(1.41, 2.33, perimeter);
            float2 delta = axis * radius * _BlitTexture_TexelSize.xy * (_ScreenParams.y / 1080.);
            half3 light = ReadEye(uv) * .144464;
            light += (ReadEye(uv + delta * 1.451) + ReadEye(uv - delta * 1.451)) * .250919;
            light += (ReadEye(uv + delta * 3.389) + ReadEye(uv - delta * 3.389)) * .132823;
            light += (ReadEye(uv + delta * 5.332) + ReadEye(uv - delta * 5.332)) * .039062;
            light += (ReadEye(uv + delta * 7.285) + ReadEye(uv - delta * 7.285)) * .004964;
            return light;
        }

        half4 CrossAperture(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            return half4(Focus(uv, float2(1, 0)), 1);
        }

        half4 AlongAperture(Varyings input) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            float2 uv = input.texcoord;
            half3 color = Focus(uv, float2(0, 1));
            float2 p = uv - float2(.5, .509);
            p.x *= _ScreenParams.x / _ScreenParams.y;
            float radius = dot(p, p);
            float bloom = exp2(-radius * 4.28);
            float falloff = smoothstep(.012, .949, radius);
            float strength = _ThresholdLens.y;
            // Light through the doorway rolls off towards the corners, leaving a dark rim under the lintel.
            half3 fromShade = color * (1. - falloff * .713)
                + half3(.217,.098,.041) * bloom;
            half3 fromDay = color * (1. - falloff * .31)
                + half3(.61,.52,.401) * bloom;
            color = lerp(color, lerp(fromShade, fromDay, _ThresholdLens.z), strength);
            return half4(color, 1);
        }
        ENDHLSL
        Pass
        {
            Name "ThresholdFocusX"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment CrossAperture
            ENDHLSL
        }
        Pass
        {
            Name "ThresholdFocusY"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment AlongAperture
            ENDHLSL
        }
    }
    FallBack Off
}
