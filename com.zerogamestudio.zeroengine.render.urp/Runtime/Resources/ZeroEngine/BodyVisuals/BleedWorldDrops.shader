Shader "ZeroEngine/BodyVisuals/BleedWorldDrops"
{
    Properties
    {
        _Tint ("Blood color", Color) = (0.78,0.035,0.055,0.95)
        _Intensity ("Brightness", Float) = 1
        _Opacity ("Opacity", Float) = 1
        [HideInInspector] _VisualPaletteMode ("Palette mode", Float) = 0
        [HideInInspector] _VisualPaletteInk ("Ink palette", Vector) = (0.2,0.22,0.25,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            Name "BleedWorldDrops"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.zerogamestudio.zeroengine.render/Runtime/Shaders/VisualPalette.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half4 _VisualPaletteInk;
                float _Intensity;
                float _Opacity;
                float _VisualPaletteMode;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 meta : TEXCOORD1; // x=kind (0:drop, 1:splash, 2:stain), y=wPx, z=hPx, w=flashPulse
                half4 color : COLOR;     // r=seed, g=alpha, b=toneBias, a=unused
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 meta : TEXCOORD1;
                half4 color : COLOR;
            };

            Varyings vert(Attributes input)
            {
                Varyings o;
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(world);
                o.uv = input.uv;
                o.meta = input.meta;
                o.color = input.color;
                return o;
            }

            float bayer4(float2 cell)
            {
                float2 c = floor(frac(cell * 0.25) * 4.0);
                float x0 = step(0.5, fmod(c.x, 2.0));
                float x1 = step(1.5, c.x);
                float y0 = step(0.5, fmod(c.y, 2.0));
                float y1 = step(1.5, c.y);
                return (abs(x0 - y0) * 8.0 + y0 * 4.0 + abs(x1 - y1) * 2.0 + y1 + 0.5) / 16.0;
            }

            // Matches BleedSurface.shader bleedRamp() identically for OriginalRed & InkBlack modes.
            half3 bleedRamp(float tone)
            {
                if (_VisualPaletteMode > 0.5)
                {
                    if (tone > 3.5) return half3(1.55, 0.22, 0.22);
                    if (tone > 2.5) return half3(1.00, 0.14, 0.14);
                    if (tone > 1.5) return half3(0.82, 0.10, 0.10);
                    if (tone > 0.5) return half3(0.28, 0.04, 0.04);
                    return half3(0.02, 0.01, 0.01);
                }
                half3 cClot  = _Tint.rgb * half3(0.16, 0.012, 0.022);
                half3 cDeep  = _Tint.rgb * half3(0.72, 0.04, 0.05);
                half3 cFresh = _Tint.rgb * half3(1.28, 0.08, 0.085);
                half3 cGloss = _Tint.rgb * half3(1.56, 0.24, 0.22) + half3(0.12, 0.015, 0.015);
                half3 cGlint = half3(1.48, 0.34, 0.28);
                if (tone > 3.5) return cGlint;
                if (tone > 2.5) return cGloss;
                if (tone > 1.5) return cFresh;
                if (tone > 0.5) return cDeep;
                return cClot;
            }

            half3 bleedFinalize(half3 col)
            {
                half3 scaled = col * clamp(_Intensity, 0.0, 1.6);
                return _VisualPaletteMode > 0.5
                    ? ZEVisualColor(scaled, _VisualPaletteMode, _VisualPaletteInk.rgb)
                    : saturate(scaled);
            }

            half4 frag(Varyings input) : SV_Target
            {
                float intenGate = step(0.001, _Intensity);
                if (intenGate < 0.5) return 0;

                float kind  = input.meta.x;
                float wPx   = max(1.0, round(input.meta.y));
                float hPx   = max(1.0, round(input.meta.z));
                float pulse = saturate(input.meta.w);
                float seed  = input.color.r;
                float env   = saturate(input.color.g);
                float bias  = input.color.b;
                bool isInk  = _VisualPaletteMode > 0.5;

                if (env <= 0.01) return 0;

                float2 cell = floor(clamp(input.uv, 0.0, 0.9999) * float2(wPx, hPx));
                float alpha = 0.0;
                float tone  = 1.0;

                if (kind < 0.5)
                {
                    // Falling drop / onset spurt bead (crisp 16-PPU teardrop or compact 2x2..3x4 bead)
                    float2 center = float2((wPx - 1.0) * 0.5, (hPx - 1.0) * 0.36);
                    float2 d = cell - center;
                    float ax = abs(d.x);
                    if (hPx <= 2.5)
                    {
                        // Compact onset bead or gather bead
                        float m = ax + abs(d.y);
                        if (m < 0.6)
                        {
                            alpha = 0.98;
                            tone = isInk ? 0.0 : (bias > 0.65 ? 4.0 : 3.0);
                        }
                        else if (m <= 1.25)
                        {
                            alpha = isInk ? 0.86 : 0.72;
                            tone = isInk ? 2.0 : (d.y > 0.0 ? 2.0 : 0.0);
                        }
                    }
                    else
                    {
                        // Elongated falling teardrop (3x4): core + belly + tapered 1px tail + subtle rim
                        bool core  = (ax < 0.6 && abs(d.y) < 0.6);
                        bool tail1 = (ax < 0.6 && d.y >= 0.6 && d.y < 1.6);
                        bool tip   = (ax < 0.6 && d.y >= 1.6 && d.y < 2.6);
                        bool belly = (ax >= 0.6 && ax < 1.6 && abs(d.y) < 0.6);
                        bool under = (ax < 0.6 && d.y <= -0.6 && d.y > -1.6);
                        if (core)
                        {
                            alpha = 0.98;
                            tone = isInk ? 0.0 : 3.0;
                        }
                        else if (tail1)
                        {
                            alpha = 0.90;
                            tone = isInk ? 1.0 : 2.0;
                        }
                        else if (belly)
                        {
                            float side = seed > 0.5 ? 1.0 : -1.0;
                            if (d.x * side > 0.0)
                            {
                                alpha = 0.90;
                                tone = isInk ? 3.0 : 2.0;
                            }
                            else
                            {
                                alpha = isInk ? 0.80 : 0.70;
                                tone = isInk ? 2.0 : 0.0;
                            }
                        }
                        else if (tip)
                        {
                            alpha = 0.68;
                            tone = isInk ? 2.0 : 1.0;
                        }
                        else if (under)
                        {
                            alpha = isInk ? 0.78 : 0.66;
                            tone = isInk ? 2.0 : 0.0;
                        }
                    }
                }
                else if (kind < 1.5)
                {
                    // Crisp 1x1 impact splash pip
                    alpha = 0.92;
                    tone = isInk ? (bias > 0.5 ? 3.0 : 0.0) : (bias > 0.5 ? 3.0 : 2.0);
                }
                else if (kind < 2.5)
                {
                    // World-space grounded blood stain / puddle for 2D side-view (wPx = 3..7, hPx = 2)
                    // Anchored flush along the real 2D platform surface with organic tapered wings + wet impact glint
                    float halfW = max(1.0, (wPx - 1.0) * 0.5);
                    float nx = (cell.x - halfW) / max(halfW, 0.5);
                    float ax = abs(nx);
                    bool topRow = cell.y >= 0.5;

                    // Bottom row forms the broad floor contact; top row sits narrower over the wet center
                    float maxR = topRow ? lerp(0.58, 0.74, bias) : 1.02;
                    if (ax > maxR) return 0;
                    // Organic asymmetric notch on tiny stains so repeated puddles never look identical
                    if (topRow && wPx >= 4.5 && abs(cell.x - (seed > 0.5 ? 1.0 : wPx - 2.0)) < 0.1 && bias < 0.45)
                        return 0;

                    // Crisp 16-PPU Bayer4 pixel-dithered vanish during final fade tail
                    if (env < 0.82)
                    {
                        float keep = saturate(env / 0.82);
                        float b = bayer4(cell + floor(seed * 13.0));
                        if (keep < b * 0.94 + 0.03) return 0;
                    }

                    bool isOuter = ax > 0.72;
                    bool isGlint = topRow && ax < 0.42 && pulse > 0.25;
                    alpha = isOuter ? (isInk ? 0.68 : 0.58) : (topRow ? (isInk ? 0.86 : 0.78) : (isInk ? 0.82 : 0.74));
                    if (isInk)
                        tone = isGlint ? 3.0 : (isOuter ? 2.0 : 0.0);
                    else
                        tone = isGlint ? 3.0 : (isOuter ? 1.0 : (topRow ? 2.0 : 1.0));
                }
                else
                {
                    // World-space flat 3D ground blood puddle for HD-2D / 3D scenes (wPx x hPx pixel ellipse)
                    float2 halfDim = max(float2(1.0, 1.0), (float2(wPx, hPx) - 1.0) * 0.5);
                    float2 nd = (cell - halfDim) / max(halfDim, float2(0.5, 0.5));
                    float wobble = (frac(sin(dot(cell + floor(seed * 23.0), float2(12.9898, 78.233))) * 43758.5453) - 0.5) * 0.24;
                    float rad = length(nd) + wobble * smoothstep(0.45, 0.95, length(nd));
                    if (rad > 1.04) return 0;

                    if (env < 0.82)
                    {
                        float keep = saturate(env / 0.82);
                        float b = bayer4(cell + floor(seed * 13.0));
                        if (keep < b * 0.94 + 0.03) return 0;
                    }

                    bool isOuter = rad > 0.72;
                    bool isCenter = rad < 0.44;
                    bool isGlint = isCenter && (nd.x + nd.y) > -0.15 && pulse > 0.20;
                    alpha = isOuter ? (isInk ? 0.70 : 0.60) : (isCenter ? (isInk ? 0.90 : 0.84) : (isInk ? 0.82 : 0.76));
                    if (isInk)
                        tone = isGlint ? 3.0 : (isOuter ? 2.0 : 0.0);
                    else
                        tone = isGlint ? 3.0 : (isOuter ? 1.0 : (isCenter ? 2.0 : 1.0));
                }

                float finalA = saturate(alpha * env) * _Tint.a * _Opacity * intenGate;
                if (finalA <= 0.01) return 0;
                return half4(bleedFinalize(bleedRamp(tone)), finalA);
            }
            ENDHLSL
        }
    }
}
