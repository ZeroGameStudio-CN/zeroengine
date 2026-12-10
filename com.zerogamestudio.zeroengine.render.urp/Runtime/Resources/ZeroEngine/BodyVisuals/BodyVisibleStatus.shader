Shader "ZeroEngine/BodyVisuals/BodyVisibleStatus"
{
    Properties
    {
        [PerRendererData] _MainTex ("Body texture", 2D) = "white" {}
        [HideInInspector] _BodyMask ("Posed silhouette", 2D) = "black" {}
        [HideInInspector] _BodyVisibleBoundsTex ("Visible rectangle", 2D) = "black" {}
        [HideInInspector] _BodySourceTexelSize ("Source texel size", Vector) = (1,1,1,1)
        [HideInInspector] _BodySourceUVRect ("Source UV range", Vector) = (0,0,1,1)
        [HideInInspector] _BodyPixelSize ("Source pixel", Float) = .0625
        [HideInInspector] _BodySurface ("Body look", Float) = 1
        [HideInInspector] _BodyPresence ("Presence", Float) = -1
        [HideInInspector] _BodyRetiring ("Retiring", Float) = 0
        [HideInInspector] _BodyLayer ("Layer", Float) = 0
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
        [HideInInspector] _RendererColor ("Renderer color", Color) = (1,1,1,1)
        _EffectPadding ("Side top bottom texels", Vector) = (4,2,2,0)
        _Mode ("Status", Float) = 4
        _Tint ("Color", Color) = (.72,.24,.95,.78)
        _Intensity ("Intensity", Float) = 1
        _Opacity ("Opacity", Float) = 1
        _PatternScale ("Pattern scale", Float) = 9
        _MotionSpeed ("Motion speed", Float) = 1
        _BodyClock ("Entity clock", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "CanUseSpriteAtlas"="True" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            Name "VisibleStatus"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            TEXTURE2D(_BodyMask); SAMPLER(sampler_BodyMask);
            #include "BodyVisibleRect.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BodyBounds, _BodyMask_TexelSize, _Flip;
                float4x4 _BodyWorldToLocal;
                half4 _Tint, _RendererColor;
                float _Mode, _Intensity, _Opacity, _MotionSpeed, _BodyClock, _BodyLayer, _BodyPixelSize, _BodyPresence;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 body : TEXCOORD1;
                float4 visible : TEXCOORD2;
                float4 torso : TEXCOORD3;
                half4 color : COLOR;
            };

            half3 SrgbToShader(half3 c)
            {
                #if defined(UNITY_COLORSPACE_GAMMA)
                    return c;
                #else
                    return c * (c * (c * 0.305306011h + 0.682171111h) + 0.012522878h);
                #endif
            }

            float hash12(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float Bayer4(float2 cell)
            {
                float2 c = floor(frac(cell * 0.25) * 4.0);
                float x0 = step(0.5, fmod(c.x, 2.0));
                float x1 = step(1.5, c.x);
                float y0 = step(0.5, fmod(c.y, 2.0));
                float y1 = step(1.5, c.y);
                return (abs(x0 - y0) * 8.0 + y0 * 4.0 + abs(x1 - y1) * 2.0 + y1 + 0.5) / 16.0;
            }

            float maskLod(float2 p)
            {
                if (any(p < 0.0) || any(p > 1.0)) return 0.0;
                return step(0.5, SAMPLE_TEXTURE2D_LOD(_BodyMask, sampler_BodyMask, p, 0).a);
            }

            // Weapon-immune, animation-stable torso probe in vertex shader:
            // High-density 20x6 upper-body centroid + 5-row averaged torso span prevents 1..2px idle-breathing horizontal jitter
            // while keeping outstretched weapons (e.g. Bear's giant sword) completely ignored.
            // Returns float4(torsoX, footY, headY, torsoHalfSpanUV).
            float4 probeTorsoMetrics(float4 visible)
            {
                if (!HasBodyVisibleRect(visible)) return float4(0.5, 0.0, 1.0, 0.12);
                float bodyH = max(0.04, visible.w - visible.y);
                float sumX = 0.0, mass = 0.0;
                for (int r = 0; r < 6; r++)
                {
                    float sy = lerp(visible.y, visible.w, 0.48 + (r + 0.5) * (0.42 / 6.0));
                    for (int c = 0; c < 20; c++)
                    {
                        float sx = lerp(visible.x, visible.z, (c + 0.5) / 20.0);
                        if (maskLod(float2(sx, sy)) > 0.5)
                        {
                            sumX += sx;
                            mass += 1.0;
                        }
                    }
                }
                float torsoX = mass > 0.5 ? (sumX / mass) : (visible.x + visible.z) * 0.5;
                float spanStep = clamp(bodyH * 0.032, 0.004, 0.015);
                float spanAcc = 0.0;
                for (int row = 0; row < 5; row++)
                {
                    float ry = lerp(visible.y, visible.w, 0.36 + row * 0.09);
                    float sL = spanStep, sR = spanStep;
                    for (int s = 1; s <= 12; s++)
                    {
                        float d = s * spanStep;
                        if (maskLod(float2(torsoX - d, ry)) > 0.5) sL = d;
                        if (maskLod(float2(torsoX + d, ry)) > 0.5) sR = d;
                    }
                    spanAcc += (sL + sR) * 0.5;
                }
                float span = clamp(spanAcc * 0.2, bodyH * 0.17, bodyH * 0.30);
                return float4(torsoX, visible.y, visible.w, span);
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                float3 world = TransformObjectToWorld(input.positionOS.xyz * _Flip.xyz);
                output.positionCS = TransformWorldToHClip(world);
                output.uv = input.uv;
                output.body = (mul(_BodyWorldToLocal, float4(world, 1)).xy - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
                bool needTorso = (_Mode > 6.5 && _Mode < 7.5);
                output.visible = (_BodyLayer > 0.5 || needTorso) ? ReadBodyVisibleRect(_BodyMask_TexelSize.xy) : 0;
                output.torso = needTorso ? probeTorsoMetrics(output.visible) : float4(0.5, 0.0, 1.0, 0.12);
                output.color = input.color * _RendererColor;
                return output;
            }

            float2 localAt(float2 body) { return (body - 0.5) / max(_BodyBounds.zw, 0.00001) + _BodyBounds.xy; }

            float maskCell(float2 pixCell, float2 localStep)
            {
                float2 uv = ((floor(pixCell) + 0.5) * localStep - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
                if (any(uv < 0) || any(uv > 1)) return 0;
                return step(0.5, SAMPLE_TEXTURE2D(_BodyMask, sampler_BodyMask, uv).a);
            }

            float2 WorldScale2D()
            {
                return rcp(max(float2(length(_BodyWorldToLocal[0].xyz), length(_BodyWorldToLocal[1].xyz)), 0.0001));
            }

            // Authored crisp 11x11 pixel-art skull interior mask (x in 0..10, y in 0..10, center = 5)
            float SkullFill(float x, float y)
            {
                if (x < 2 || x > 8 || y < 1 || y > 9) return 0;
                if (y == 9 && (x < 3 || x > 7)) return 0;
                if (y <= 3 && (x < 3 || x > 7)) return 0;
                return 1;
            }

            // -----------------------------------------------------------------
            // Poisoned (Mode 4): Crisp pixel-art rising skull glyphs + popping toxic bubbles
            // -----------------------------------------------------------------
            half4 poisonBubbles(float2 body, float clock, float growth, float4 visible)
            {
                float2 ws = WorldScale2D();
                float worldPx = clamp(max(_BodyPixelSize, 0.001) * min(ws.x, ws.y), 0.048, 0.0625);
                float2 localStep = worldPx / ws;
                float2 pxUV = localStep * _BodyBounds.zw;
                float2 worldCell = floor(localAt(body) / max(localStep, 0.00001));

                float bottom = visible.y + pxUV.y * 5.0;
                float top = max(bottom + pxUV.y * 12.0, visible.w + pxUV.y * 3.0);

                // Honor _Tint hue with rich Linear-space toxic contrast (NO exterior outline per art direction, bloom-safe forehead)
                half tintPeak = max(_Tint.r, max(_Tint.g, _Tint.b));
                half3 tintNorm = tintPeak > 0.01 ? _Tint.rgb / tintPeak : half3(0.72, 0.24, 0.95);
                half3 cCavity  = SrgbToShader(half3(0.09, 0.01, 0.16));
                half3 cShadow  = lerp(SrgbToShader(half3(0.35, 0.08, 0.58)), tintNorm * 0.25, 0.45);
                half3 cMid     = lerp(SrgbToShader(half3(0.70, 0.24, 0.92)), tintNorm * 0.64, 0.45);
                half3 cHigh    = lerp(SrgbToShader(half3(0.84, 0.54, 0.94)), tintNorm * 0.52 + half3(0.22, 0.14, 0.28), 0.35);
                half3 cAcid    = SrgbToShader(half3(0.54, 0.92, 0.32)); // controlled venomous lime pip highlight
                half3 cMist    = lerp(cHigh, cAcid, 0.36);              // harmonic orchid-chartreuse pop droplet

                float bestA = 0.0;
                half3 bestCol = 0;

                // 3 crisp un-outlined pixel-art skulls swaying upward along distinct lanes
                [unroll] for (int i = 0; i < 3; i++)
                {
                    float t = clock / 3.1 + i * 0.333;
                    float cyc = floor(t), age = frac(t);
                    float seed = hash12(float2(i + 17.0, cyc + 39.0));
                    float lane = 0.22 + ((i * 2) % 3) * 0.28 + (seed - 0.5) * 0.08;
                    float rise = age + age * (1.0 - age) * 0.24;
                    float2 centerUV = float2(lerp(visible.x, visible.z, lane), lerp(bottom, top, rise));
                    centerUV.x += sin(age * 4.2 + seed * 6.28318) * pxUV.x * 2.2;
                    float2 centerCell = floor(localAt(centerUV) / max(localStep, 0.00001));
                    float2 g = worldCell - centerCell + float2(5.0, 5.0);

                    if (g.x < 0 || g.x > 10 || g.y < -3 || g.y > 10) continue;

                    float fade = smoothstep(0.0, 0.14, age) * (1.0 - smoothstep(0.72, 1.0, age));
                    if (fade < 0.04) continue;

                    // Subtle trailing toxic fume pip drifting below rising skull
                    float fumeX = 5.0 + clamp(round(sin(age * 9.0 + seed * 6.0)), -1.0, 1.0);
                    float fumeY = -1.0 - floor(frac(age * 3.0 + seed) * 2.0);
                    if (abs(g.x - fumeX) < 0.1 && abs(g.y - fumeY) < 0.1 && age > 0.16 && age < 0.80)
                    {
                        float fa = 0.42 * fade * (1.0 - frac(age * 3.0 + seed) * 0.55);
                        if (fa > bestA) { bestA = fa; bestCol = g.y > -1.5 ? cMid : cShadow; }
                    }

                    if (g.y < 0) continue;
                    float fill = SkullFill(g.x, g.y);
                    if (fill > 0.5)
                    {
                        bool isEye = ((g.x == 3 || g.x == 4 || g.x == 6 || g.x == 7) && (g.y == 5 || g.y == 6));
                        bool isNose = (g.x == 5 && g.y == 4);
                        bool isToothGap = ((g.x == 4 || g.x == 6) && (g.y == 1 || g.y == 2));
                        bool isHi = (g.y == 9 && g.x >= 3 && g.x <= 6) || (g.y == 8 && g.x >= 2 && g.x <= 4) || (g.y == 7 && g.x == 2);
                        bool isSh = (g.y == 4 && g.x == 8) || (g.y == 3 && g.x == 7) || (g.y == 1 && g.x == 7);
                        // Single crisp venomous lime eye glint pulsing inside upper-left socket corner
                        bool isEyeGlint = (g.x == 3 && g.y == 6) && sin(clock * 5.5 + i * 2.3) > 0.15;

                        half3 col = cMid;
                        if (isEyeGlint) col = cAcid;
                        else if (isEye || isNose || isToothGap) col = cCavity;
                        else if (isHi) col = cHigh;
                        else if (isSh) col = cShadow;

                        float a = 0.94 * fade;
                        if (a > bestA) { bestA = a; bestCol = col; }
                    }
                }

                // 5 borderless filled toxic lozenge bubbles rising & popping into 4 diagonal spray pixels
                [unroll] for (int b = 0; b < 5; b++)
                {
                    float t = clock / (1.85 + b * 0.14) + b * 0.213 + 0.11;
                    float cyc = floor(t), age = frac(t);
                    float seed = hash12(float2(b + 51.0, cyc + 73.0));
                    float lane = 0.12 + b * 0.19 + (seed - 0.5) * 0.08;
                    float2 centerUV = float2(lerp(visible.x, visible.z, lane), lerp(visible.y + pxUV.y, top, age));
                    centerUV.x += sin(age * 6.0 + seed * 6.283) * pxUV.x * 1.4;
                    float2 cCell = floor(localAt(centerUV) / max(localStep, 0.00001));
                    float2 d = worldCell - cCell;
                    if (max(abs(d.x), abs(d.y)) > 3.1) continue;

                    float vis = step(0.05, age) * step(0.15, growth);
                    if (vis < 0.5) continue;

                    if (age < 0.82)
                    {
                        float big = step(0.45, seed) * step(0.28, age);
                        float m = abs(d.x) + abs(d.y);
                        float maxM = big > 0.5 ? 2.1 : 1.1;
                        if (m <= maxM)
                        {
                            bool glint = big > 0.5 ? (d.x == -1 && d.y == 1) : (d.x == -1 && d.y == 0);
                            bool deep  = (d.x > 0 && d.y <= 0);
                            half3 col = glint ? cAcid : (d.y > 0 ? cHigh : (deep ? cShadow : cMid));
                            float a = m < 0.5 ? 0.78 : (glint ? 0.96 : 0.84);
                            if (a > bestA) { bestA = a; bestCol = col; }
                        }
                    }
                    else
                    {
                        // Soft asymmetric orchid->chartreuse micro-pop droplets (avoids harsh 2x2 neon-lime '::' stamp!)
                        float popT = saturate((age - 0.82) / 0.18);
                        float flip = seed > 0.5 ? 1.0 : -1.0;
                        float stepOut = popT < 0.50 ? 1.0 : 2.0;
                        float lift = popT < 0.45 ? 0.0 : 1.0;
                        bool p0 = (d.x == -flip * stepOut && d.y == 1.0);
                        bool p1 = (d.x ==  flip * stepOut && d.y == lift);
                        bool p2 = (popT < 0.62 && d.x == 0.0 && d.y == -1.0);
                        if (p0 || p1 || p2)
                        {
                            float a = lerp(0.68, 0.24, popT) * (p2 ? 0.72 : 1.0);
                            half3 pcol = p0 ? (popT < 0.42 ? cMist : cHigh) : (p1 ? cHigh : cMid);
                            if (a > bestA) { bestA = a; bestCol = pcol; }
                        }
                    }
                }

                if (bestA < 0.01) return 0;
                return half4(bestCol * clamp(_Intensity, 0.0, 1.65), saturate(bestA * growth) * _Tint.a * _Opacity * step(0.001, _Intensity));
            }

            // -----------------------------------------------------------------
            // Weakened (Mode 7): Finalized stack-friendly, weapon-immune body debuff
            // Body surface: subtle drained desaturation + pixel-quantized Bayer4 downward exhaustion sweep
            // Exterior: 4 staggered slender 5x3 un-outlined 16-PPU pixel downward chevrons ('v')
            //           gliding smoothly & strictly vertically along real outer torso flanks
            // -----------------------------------------------------------------
            half4 weaknessSurface(Varyings input, float clock, float growth)
            {
                half4 src = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                half srcA = src.a * input.color.a;
                if (srcA < 0.02) return 0;

                float2 ws = WorldScale2D();
                float worldPx = clamp(max(_BodyPixelSize, 0.001) * min(ws.x, ws.y), 0.048, 0.0625);
                float2 localStep = worldPx / ws;
                float2 pxUV = localStep * _BodyBounds.zw;
                float2 pixCell = floor(localAt(input.body) / max(localStep, 0.00001));

                float torsoX    = input.torso.x;
                float footY     = input.torso.y;
                float headY     = input.torso.z;
                float torsoSpan = max(input.torso.w, pxUV.x * 3.5);
                float bodyH     = max(0.08, headY - footY);
                float onBodyX   = 1.0 - smoothstep(torsoSpan * 1.15, torsoSpan * 1.48, abs(input.body.x - torsoX));

                // Pixel-quantized downward exhaustion band over real torso
                float drop = frac(clock * 0.62);
                float barY = lerp(footY + bodyH * 0.85, footY, drop * 0.65 + drop * drop * 0.35);
                float dyPx = abs(input.body.y - barY) / max(pxUV.y, 0.0001);
                float band = (1.0 - smoothstep(0.6, 3.0, dyPx)) * onBodyX;
                float dither = step(Bayer4(pixCell), saturate(band * 0.95));

                half luma = dot(src.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                half3 cDrain = SrgbToShader(half3(0.26, 0.18, 0.10));
                half3 sapped = lerp(half3(luma, luma, luma) * half3(0.78h, 0.68h, 0.56h), cDrain, 0.38h);

                float a = (0.19 + dither * 0.13) * growth;
                return half4(sapped * clamp(_Intensity, 0.0, 1.25), srcA * saturate(a) * _Tint.a * _Opacity * step(0.001, _Intensity));
            }

            // Finalized slender 5x3 un-outlined 16-PPU pixel downward chevron 'v' (5 pixels, bloom-free, jitter-free)
            float SmallChevronFill(float2 d)
            {
                if (d.y ==  1 && abs(d.x) == 2) return 1.0;
                if (d.y ==  0 && abs(d.x) == 1) return 1.0;
                if (d.y == -1 && d.x == 0) return 1.0;
                return 0.0;
            }

            half4 weaknessMark(float2 body, float clock, float growth, float4 torso)
            {
                float2 ws = WorldScale2D();
                float worldPx = clamp(max(_BodyPixelSize, 0.001) * min(ws.x, ws.y), 0.048, 0.0625);
                float2 localStep = worldPx / ws;
                float2 pxUV = localStep * _BodyBounds.zw;
                float2 localPos = localAt(body);

                float torsoX    = torso.x;
                float footY     = torso.y;
                float headY     = torso.z;
                float torsoSpan = max(torso.w, pxUV.x * 3.5);
                float bodyH     = max(0.08, headY - footY);

                // Un-outlined bloom-free warm-amber palette (3-stop gradient pointing downward, ZERO exterior outline)
                half3 cAmber = SrgbToShader(half3(0.76, 0.44, 0.10));
                half3 cGold  = SrgbToShader(half3(0.92, 0.64, 0.18));
                half3 cHi    = SrgbToShader(half3(0.98, 0.84, 0.42));

                float bestA = 0.0;
                half3 bestCol = 0;

                // 4 staggered slender 5x3 un-outlined 16-PPU chevrons gliding smoothly & vertically along real torso flanks
                // Sampled in continuous arrow-local pixel space (exact 16-PPU square pixels, ZERO grid jumping or Bayer flicker!)
                float topUV = footY + bodyH * 0.76;
                float botUV = footY + pxUV.y * 2.2;
                [unroll] for (int i = 0; i < 4; i++)
                {
                    float age = frac(clock * 0.62 + i * 0.25);
                    float side = (i % 2 == 0) ? -1.0 : 1.0;
                    float laneOff = (i < 2) ? 2.0 : 3.2;
                    float xUV = torsoX + side * (torsoSpan + pxUV.x * laneOff);
                    float startY = (i < 2) ? topUV : (footY + bodyH * 0.66);
                    float sink = age * 0.50 + age * age * 0.50;
                    float yUV = lerp(startY, botUV, sink);

                    float2 centerLocal = localAt(float2(xUV, yUV));
                    float2 d = floor((localPos - centerLocal) / max(localStep, 0.00001) + 0.5);
                    if (abs(d.x) > 2.2 || d.y < -1.2 || d.y > 1.2) continue;

                    float fade = smoothstep(0.0, 0.14, age) * (1.0 - smoothstep(0.70, 1.0, age));
                    if (fade < 0.03) continue;

                    if (SmallChevronFill(d) > 0.5)
                    {
                        half3 col = (d.y < -0.5) ? cHi : ((d.y < 0.5) ? cGold : cAmber);
                        float a = 0.95 * fade;
                        if (a > bestA) { bestA = a; bestCol = col; }
                    }
                }

                if (bestA < 0.01) return 0;
                return half4(bestCol * clamp(_Intensity, 0.0, 1.05), saturate(bestA * growth) * _Tint.a * _Opacity * step(0.001, _Intensity));
            }

            // -----------------------------------------------------------------
            // Resonating (Mode 8): ZERO floor ring, ZERO body scanline bar, 100% SuperArmor-safe!
            // Leaves the entire 1px adjacent outline band (dist <= 1px) completely empty for SuperArmor's solid HDR outline,
            // pulsing a detached 2..3px horizontal jade-mint Bayer4 acoustic ghost echo on a crisp chime beat + 46% calm rest.
            // -----------------------------------------------------------------
            half4 resonanceRings(float2 body, float clock, float growth, float4 torso)
            {
                // Crisp chime beat (~1.16s): 54% detached horizontal acoustic ghost vibration -> 46% clean stillness
                // Reject rest/zero-intensity uniformly BEFORE silhouette neighbor mask reads!
                if (_Intensity <= 0.001 || growth <= 0.001) return 0;
                float beat = frac(clock * 0.86);
                if (beat >= 0.54) return 0;

                float bt = beat / 0.54;
                float chimeEnv = smoothstep(0.0, 0.14, bt) * pow(1.0 - bt, 1.10);
                if (chimeEnv < 0.04) return 0;

                float2 ws = WorldScale2D();
                float worldPx = clamp(max(_BodyPixelSize, 0.001) * min(ws.x, ws.y), 0.044, 0.0625);
                float2 localStep = worldPx / ws;
                float2 pixCell = floor(localAt(body) / max(localStep, 0.00001));

                // Strictly skip sprite interior AND the 1px immediate outline band (reserved 100% for SuperArmor outline!)
                if (maskCell(pixCell, localStep) > 0.5) return 0;
                float near1 = max(
                    max(max(maskCell(pixCell + float2( 1, 0), localStep), maskCell(pixCell + float2(-1, 0), localStep)),
                        max(maskCell(pixCell + float2( 0, 1), localStep), maskCell(pixCell + float2( 0,-1), localStep))),
                    max(max(maskCell(pixCell + float2( 1, 1), localStep), maskCell(pixCell + float2(-1, 1), localStep)),
                        max(maskCell(pixCell + float2( 1,-1), localStep), maskCell(pixCell + float2(-1,-1), localStep))));
                if (near1 > 0.5) return 0;

                // Emerald-jade-mint palette (distinctly green-mint so it never clashes with Level-1 electric-blue SuperArmor or Cold!)
                half3 cTeal   = SrgbToShader(half3(0.08, 0.72, 0.50));
                half3 cMint   = SrgbToShader(half3(0.30, 0.92, 0.68));
                half3 cBright = SrgbToShader(half3(0.68, 0.98, 0.84));

                // Rapid 2-step outward acoustic hum: pops to 3px on chime strike, vibrates 3px <-> 2px, then settles & dissolves cleanly
                bool outerPulse = (bt < 0.24) || (bt < 0.56 && fmod(floor(bt * 22.0), 2.0) < 0.5);
                float shiftPx = outerPulse ? 3.0 : 2.0;

                float hitOuter = max(maskCell(pixCell + float2(shiftPx, 0.0), localStep),
                                     maskCell(pixCell - float2(shiftPx, 0.0), localStep));
                float hitInner = max(maskCell(pixCell + float2(2.0, 0.0), localStep),
                                     maskCell(pixCell - float2(2.0, 0.0), localStep));

                if (max(hitOuter, hitInner) < 0.5) return 0;

                // Standing-wave vertical shimmer + crisp pixel Bayer4 halftone dissolve (clearly reads as vibrating ghost, NEVER a solid SuperArmor rim!)
                float wave = 0.66 + 0.34 * sin(pixCell.y * 0.56 + clock * 9.0);
                float density = saturate(chimeEnv * wave * (hitOuter > 0.5 ? 1.38 : 0.78));
                if (step(Bayer4(pixCell), density) < 0.5) return 0;

                float bestA = (hitOuter > 0.5 ? 0.76 : 0.44) * chimeEnv * wave;
                half3 bestCol = (hitOuter > 0.5 && bt < 0.28) ? cBright : (hitOuter > 0.5 ? cMint : cTeal);

                return half4(bestCol * clamp(_Intensity, 0.0, 1.32), saturate(bestA * growth) * _Tint.a * _Opacity * step(0.001, _Intensity));
            }

            half4 frag(Varyings input) : SV_Target
            {
                float growth = _BodyPresence < 0.0 ? smoothstep(0.04, 0.65, _BodyClock) : smoothstep(0.0, 1.0, _BodyPresence);
                float clock = _BodyClock * max(_MotionSpeed, 0.0);
                if (_BodyLayer < 0.5)
                {
                    if (_Mode > 6.5 && _Mode < 7.5) return weaknessSurface(input, clock, growth);
                    return 0;
                }
                if (!HasBodyVisibleRect(input.visible)) return 0;
                if (_Mode < 4.5) return poisonBubbles(input.body, clock, growth, input.visible);
                if (_Mode < 7.5) return weaknessMark(input.body, clock, growth, input.torso);
                return resonanceRings(input.body, clock, growth, input.torso);
            }
            ENDHLSL
        }
        UsePass "ZeroEngine/BodyVisuals/EntityBodySurface/BodyMask"
    }
}
