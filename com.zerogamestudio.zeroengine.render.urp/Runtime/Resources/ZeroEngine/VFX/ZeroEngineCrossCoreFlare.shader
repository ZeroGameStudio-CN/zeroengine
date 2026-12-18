Shader "ZeroEngine/VFX/CrossCoreFlare2D"
{
    Properties
    {
        [HDR] _CoreColor ("Core HDR Color", Color) = (3.0, 2.35, 2.35, 1)
        [HDR] _RingColor ("Crimson Ring HDR Color", Color) = (2.1, 0.14, 0.16, 1)
        _RimColor ("Contrast Rim Color", Color) = (0.32, 0.015, 0.03, 1)

        // 0 = Compact Active Beam Origin Glint, 1 = Collapsing Crimson Lock-On Ring
        _ChargeMode ("Mode (0=ActiveGlint, 1=LockRing)", Float) = 0
        _Progress ("Normalized Progress (0..1)", Range(0, 1)) = 0.5
        _PixelRes ("Pixel Resolution", Float) = 32.0
        _FlowTime ("Caller Clock Time", Float) = 0
        _Intensity ("Intensity", Float) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent+46"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }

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
                half4 _CoreColor;
                half4 _RingColor;
                half4 _RimColor;
                float _ChargeMode;
                float _Progress;
                float _PixelRes;
                float _FlowTime;
                float _Intensity;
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
                float res = max(16.0, _PixelRes);
                float2 qUv = (floor(input.uv * res) + 0.5) / res;
                float2 p = qUv * 2.0 - 1.0;
                float2 rawP = input.uv * 2.0 - 1.0;
                float r = length(p);
                float quadGuard = smoothstep(1.0, 0.84, max(abs(rawP.x), abs(rawP.y)));

                float coreMask = 0.0;
                float ringMask = 0.0;
                float rimMask = 0.0;
                float glowMask = 0.0;

                if (_ChargeMode > 0.5)
                {
                    // Collapsing razor-thin crimson lock-on ring + 4 orthogonal firing ticks
                    // Center stays completely transparent so the original golden sword reads cleanly!
                    float prog = saturate(_Progress);
                    float radius = lerp(0.86, 0.24, prog * prog);
                    float thickness = lerp(0.032, 0.048, prog);
                    float ringDist = abs(r - radius);
                    ringMask = smoothstep(thickness + 0.025, thickness * 0.35, ringDist);
                    rimMask = smoothstep(thickness + 0.065, thickness + 0.02, ringDist) * (1.0 - ringMask);

                    // 4 crisp cardinal cross ticks sliding inward along 0/90/180/270
                    float onH = smoothstep(0.055, 0.02, abs(p.y)) * step(radius - 0.14, abs(p.x)) * step(abs(p.x), radius + 0.14);
                    float onV = smoothstep(0.055, 0.02, abs(p.x)) * step(radius - 0.14, abs(p.y)) * step(abs(p.y), radius + 0.14);
                    float ticks = saturate(onH + onV);
                    coreMask = ticks * (0.55 + 0.45 * prog) + ringMask * prog * 0.65;
                    glowMask = exp(-ringDist * 7.5) * (0.35 + 0.45 * prog);
                }
                else
                {
                    // Compact restrained active cross-beam origin jewel (never blocks the sword halo)
                    float pulse = 0.90 + 0.15 * sin(_FlowTime * 26.0);
                    float diamond = abs(p.x) + abs(p.y);
                    float spikeH = exp(-abs(p.y) * 14.0) * exp(-abs(p.x) * 2.4);
                    float spikeV = exp(-abs(p.x) * 14.0) * exp(-abs(p.y) * 2.4);
                    coreMask = saturate((smoothstep(0.24, 0.04, diamond) + (spikeH + spikeV) * 0.65) * pulse);
                    ringMask = saturate((smoothstep(0.42, 0.14, diamond) + (spikeH + spikeV) * 0.90) * pulse);
                    rimMask = saturate(smoothstep(0.52, 0.36, diamond) * (1.0 - ringMask));
                    glowMask = pow(saturate(1.0 - length(rawP)), 2.8) * 0.72 * pulse;
                }

                half rimA = (half)(rimMask * 0.65);
                half3 outRgb = _RimColor.rgb * rimA;
                half outA = rimA;

                half ringA = (half)saturate(ringMask * 0.88);
                outRgb = _RingColor.rgb * (half)ringMask + outRgb * (1.0h - ringA);
                outA = ringA + outA * (1.0h - ringA);

                half coreA = (half)saturate(coreMask * 0.95);
                outRgb = _CoreColor.rgb * (half)coreMask + outRgb * (1.0h - coreA);
                outA = coreA + outA * (1.0h - coreA);

                outRgb += _RingColor.rgb * (half)(glowMask * 0.65);

                half fade = (half)(quadGuard * _Intensity * input.color.a);
                outRgb *= input.color.rgb * fade;
                outA *= fade;

                return half4(outRgb, saturate(outA));
            }
            ENDHLSL
        }
    }
}
