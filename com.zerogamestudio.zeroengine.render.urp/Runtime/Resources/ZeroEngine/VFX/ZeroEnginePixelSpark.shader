Shader "ZeroEngine/VFX/PixelSpark2D"
{
    Properties
    {
        _HdrScale ("HDR Intensity", Float) = 2.6
        _HotCoreMix ("White-Hot Center Mix", Range(0, 1)) = 0.72
        _ShapeMode ("Shape (0=PixelSquare, 1=PixelStreak)", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent+52"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }

        // Premultiplied alpha so dark-crimson embers stay readable over light floor tiles AND white sparks bloom
        Blend One OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _HdrScale;
                float _HotCoreMix;
                float _ShapeMode;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv;
                o.color = input.color;
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float2 p = input.uv * 2.0 - 1.0;
                float d;
                if (_ShapeMode > 0.5)
                {
                    // Crisp elongated pixel spark streak
                    d = max(abs(p.x) * 0.92, abs(p.y) * 1.45);
                }
                else
                {
                    // Crisp chunky pixel-art square ember
                    d = max(abs(p.x), abs(p.y));
                }

                float solid = step(d, 0.88);
                float core = step(d, 0.48);
                float glow = pow(saturate(1.0 - length(p)), 2.2) * 0.45;

                half3 baseCol = lerp(input.color.rgb, half3(1.0, 0.95, 0.92), (half)(core * _HotCoreMix));
                half a = (half)(solid * input.color.a);
                half3 rgb = baseCol * (half)(_HdrScale * (solid + glow) * input.color.a);
                return half4(rgb, saturate(a * 0.85));
            }
            ENDHLSL
        }
    }
}
