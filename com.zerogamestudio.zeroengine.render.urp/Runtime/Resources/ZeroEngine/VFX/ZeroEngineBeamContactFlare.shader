Shader "ZeroEngine/VFX/BeamContactFlare2D"
{
    Properties
    {
        [HDR] _CoreColor ("Hot Molten Core HDR", Color) = (3.4, 2.75, 2.35, 1)
        [HDR] _MidColor ("Crimson Splash HDR", Color) = (2.35, 0.16, 0.18, 1)
        _EdgeColor ("Scorch Contrast Rim", Color) = (0.30, 0.015, 0.03, 1)
        [HDR] _GlowColor ("Outer Additive Glow", Color) = (1.5, 0.10, 0.12, 1)

        // 0 = SurfaceBurn (floor/wall hemisphere aligned to +Y normal)
        // 1 = EntitySlice (character intersection slash burst aligned to beam X)
        // 2 = CrossNode (mid-air laser x laser interference diamond glint)
        _ContactMode ("Contact Mode (0=Surface, 1=Entity, 2=Cross)", Float) = 0
        _CrossStretch ("Cross Prism Stretch", Float) = 1.0
        _PixelRes ("Pixel Grid Resolution", Float) = 32.0
        _PulseSpeed ("Flicker Speed", Float) = 24.0
        _FlowTime ("Caller Clock Time", Float) = 0
        _Intensity ("Intensity", Float) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent+48"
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
                half4 _MidColor;
                half4 _EdgeColor;
                half4 _GlowColor;
                float _ContactMode;
                float _CrossStretch;
                float _PixelRes;
                float _PulseSpeed;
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

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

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
                float res = max(12.0, _PixelRes);
                float2 qUv = (floor(input.uv * res) + 0.5) / res;
                float2 p = qUv * 2.0 - 1.0; // [-1, 1]
                float2 rawP = input.uv * 2.0 - 1.0;
                float t = _FlowTime;
                float tick = floor(t * _PulseSpeed);
                float flicker = 0.88 + 0.22 * Hash21(float2(tick, 3.7));

                // Soft circular edge guard so quad borders never clip visibly
                float quadGuard = smoothstep(1.0, 0.78, max(abs(rawP.x), abs(rawP.y)));

                float coreMask = 0.0;
                float bodyMask = 0.0;
                float rimMask = 0.0;
                float glowMask = 0.0;
                float crossChromaMix = 0.0;

                if (_ContactMode < 0.5)
                {
                    // ── Mode 0: SurfaceBurn (Floor / Wall Intersection) ───────────
                    // Surface plane sits at p.y = 0; +Y is outward surface normal.
                    // Clean cut below surface: tiny molten lip down to p.y = -0.16, zero bleed deeper!
                    float belowFade = smoothstep(-0.20, -0.02, p.y);
                    float above = max(0.0, p.y);

                    // Wide flattened plasma dome hugging the floor/wall
                    float2 domeP = float2(p.x * 1.15, (p.y - 0.06) * 2.15);
                    float domeDist = length(domeP);

                    // Animated upward crimson plasma licks / contact arcs along surface
                    float angle = atan2(above + 0.02, p.x);
                    float rays = sin(angle * 7.0 + t * 18.0) * 0.5 + 0.5;
                    float rays2 = sin(angle * 13.0 - t * 27.0) * 0.5 + 0.5;
                    float flameLick = (rays * 0.6 + rays2 * 0.4) * smoothstep(0.0, 0.25, above) * exp(-abs(p.x) * 2.2);

                    // Molten contact streak right along the floor surface seam (p.y ~ 0)
                    float seamHot = exp(-pow(p.y / 0.11, 2.0)) * exp(-pow(p.x / 0.52, 2.0));
                    float seamCore = exp(-pow(p.y / 0.075, 2.0)) * exp(-pow(p.x / 0.26, 2.0));

                    float domeShape = domeDist - flameLick * 0.22;
                    coreMask = saturate((smoothstep(0.32, 0.06, domeDist) + seamCore * 0.85) * belowFade);
                    bodyMask = saturate((smoothstep(0.62, 0.22, domeShape) + seamHot * 0.65) * belowFade);
                    rimMask = saturate(smoothstep(0.76, 0.54, domeShape) * smoothstep(0.28, 0.52, domeShape) * belowFade);

                    // Ground bounce radiance (additive)
                    float bounceDist = length(float2(rawP.x * 0.95, (rawP.y - 0.08) * 1.35));
                    glowMask = pow(saturate(1.0 - bounceDist), 2.1) * smoothstep(-0.30, 0.05, rawP.y);
                }
                else if (_ContactMode < 1.5)
                {
                    // ── Mode 1: EntitySlice (Character / Player Intersection) ─────
                    // Aligned along beam (+X): blazing directional plasma-slice cross burst!
                    float pulse = 0.90 + 0.22 * sin(t * 34.0);
                    // Primary razor slash along beam direction + steep diagonal spark cut
                    float slashMain = exp(-abs(p.y) * 9.0) * exp(-abs(p.x) * 1.65);
                    float diag1 = exp(-abs(p.x * 0.68 - p.y * 0.73) * 11.0) * exp(-length(p) * 2.3);
                    float diag2 = exp(-abs(p.x * 0.68 + p.y * 0.73) * 11.0) * exp(-length(p) * 2.6);
                    float centerStar = exp(-length(p * float2(1.2, 1.5)) * 4.5);

                    float combined = (slashMain * 1.1 + diag1 * 0.85 + diag2 * 0.65 + centerStar * 1.35) * pulse;
                    coreMask = smoothstep(0.68, 1.25, combined);
                    bodyMask = smoothstep(0.24, 0.72, combined);
                    rimMask = smoothstep(0.12, 0.26, combined) * (1.0 - bodyMask);
                    glowMask = pow(saturate(1.0 - length(rawP * float2(0.85, 1.15))), 2.2) * 0.95;
                }
                else
                {
                    // ── Mode 2: CrossNode (Mid-Air Beam x Beam Interference) ─────
                    // Balanced optical pinch: crisp faceted diamond core + 4-way crosshair glints
                    // + subtle warm gold-crimson chroma separation + tight dark contrast rim + sleek ripple ring
                    float stretch = clamp(_CrossStretch, 1.0, 1.35);
                    float stretchNorm = saturate((stretch - 1.0) / 0.35);
                    float2 prismP = float2(p.x / lerp(1.0, 1.24, stretchNorm), p.y);
                    float r = length(p);
                    float diamond = abs(prismP.x) * 0.92 + abs(prismP.y) * 1.08;

                    // Razor-sharp bisector & orthogonal optical crosshair glints protruding past beam width
                    float spikeX = exp(-abs(p.y) * 13.5) * exp(-abs(p.x) * (2.25 / lerp(1.0, 1.20, stretchNorm)));
                    float spikeY = exp(-abs(p.x) * 14.5) * exp(-abs(p.y) * 3.05);

                    // Sleek 1-pixel resonant interference ripple expanding from the crossing pinch
                    float ph = frac(t * 2.6);
                    float ringR = lerp(0.24, 0.72, ph);
                    float ringFade = (1.0 - ph) * smoothstep(0.0, 0.14, ph);
                    float microRing = exp(-pow((r - ringR) / 0.045, 2.0)) * ringFade * 0.78;

                    float prismCore = smoothstep(0.29, 0.06, diamond) + (spikeX * 0.78 + spikeY * 0.56);
                    float prismBody = smoothstep(0.46, 0.16, diamond) + (spikeX * 0.95 + spikeY * 0.72);

                    coreMask = saturate(prismCore);
                    bodyMask = saturate(prismBody * 0.92 + microRing);

                    // Tight dark-crimson contrast rim so the collision node separates clearly over bright white beams
                    rimMask = saturate(smoothstep(0.58, 0.42, diamond) * smoothstep(0.24, 0.42, diamond) * (1.0 - coreMask * 0.80));
                    crossChromaMix = 0.38;
                    glowMask = pow(saturate(1.0 - length(rawP * 1.08)), 2.5) * 0.74;
                }

                // Premultiplied composite: contrast rim -> crimson body -> hot molten core -> additive glow
                half rimA = (half)(rimMask * 0.76);
                half3 outRgb = _EdgeColor.rgb * rimA;
                half outA = rimA;

                half bodyA = (half)saturate(bodyMask * 0.92);
                half3 tintedMid = lerp(_MidColor.rgb, half3(2.95h, 0.62h, 0.16h), (half)crossChromaMix);
                half3 bodyRgb = tintedMid * (half)(bodyMask * flicker);
                outRgb = bodyRgb + outRgb * (1.0h - bodyA);
                outA = bodyA + outA * (1.0h - bodyA);

                half coreA = (half)saturate(coreMask * 0.98);
                half3 coreRgb = _CoreColor.rgb * (half)(coreMask * flicker);
                outRgb = coreRgb + outRgb * (1.0h - coreA);
                outA = coreA + outA * (1.0h - coreA);

                // Pure additive outer bounce glow
                outRgb += _GlowColor.rgb * (half)(glowMask * flicker);

                half fade = (half)(quadGuard * _Intensity * input.color.a);
                outRgb *= input.color.rgb * fade;
                outA *= fade;

                return half4(outRgb, saturate(outA));
            }
            ENDHLSL
        }
    }
}
