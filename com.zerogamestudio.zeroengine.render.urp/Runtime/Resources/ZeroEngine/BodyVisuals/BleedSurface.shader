Shader "ZeroEngine/BodyVisuals/BleedSurface"
{
    Properties
    {
        [PerRendererData] _MainTex ("Body texture", 2D) = "white" {}
        [HideInInspector] _BodyMask ("Posed silhouette", 2D) = "black" {}
        _Tint ("Blood color", Color) = (0.78,0.035,0.055,0.95)
        _Intensity ("Brightness", Float) = 1
        _Opacity ("Opacity", Float) = 1
        _PatternScale ("Mark density", Float) = 8
        _MotionSpeed ("Flow speed", Float) = 0.8
        _WoundStrength ("Wound opacity", Range(0,1)) = 0.96
        _DripScale ("Ooze bead size", Range(0.35,2)) = 1.65
        _WoundWidth ("Wet track width", Range(0.5,2)) = 1.65
        _DripPeriod ("Ooze cycle", Range(0.35,3)) = 1.15
        [HideInInspector] _Mode ("Body visual kind", Float) = 6
        [HideInInspector] _BodyClock ("Entity clock", Float) = 0
        [HideInInspector] _BodyPresence ("Presence", Float) = -1
        [HideInInspector] _BodyRetiring ("Retiring", Float) = 0
        [HideInInspector] _PinnedReady ("Wounds ready", Float) = 0
        [HideInInspector] _WorldDropsActive ("World drops active", Float) = 0
        [HideInInspector] _BodyVisibleBoundsTex ("Visible rectangle", 2D) = "black" {}
        [HideInInspector] _BodyLayer ("Surface or droplets", Float) = 0
        [HideInInspector] _BodySurface ("Body appearance", Float) = 1
        [HideInInspector] _BodyPixelSize ("Authored texel", Float) = 0.0625
        [HideInInspector] _BodySourceTexelSize ("Source texel size", Vector) = (1,1,1,1)
        [HideInInspector] _BodySourceUVRect ("Source UV", Vector) = (0,0,1,1)
        [HideInInspector] _EffectPadding ("Side top bottom texels", Vector) = (2,1,4,0)
        [HideInInspector] _RendererColor ("Renderer color", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
        [HideInInspector] _VisualPaletteMode ("Palette mode", Float) = 0
        [HideInInspector] _VisualPaletteInk ("Ink palette", Vector) = (0.2,0.22,0.25,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "CanUseSpriteAtlas"="True" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.zerogamestudio.zeroengine.render/Runtime/Shaders/VisualPalette.hlsl"
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        TEXTURE2D(_BodyMask); SAMPLER(sampler_BodyMask);
        #include "BodyVisibleRect.hlsl"
        #define BLEED_WOUND_COUNT 5
        CBUFFER_START(UnityPerMaterial)
            float4 _BodyBounds, _BodyMask_TexelSize, _BodySourceTexelSize, _BodySourceUVRect, _EffectPadding, _Flip;
            float4x4 _BodyWorldToLocal;
            half4 _Tint, _RendererColor, _VisualPaletteInk;
            float _Intensity, _Opacity, _PatternScale, _MotionSpeed, _WoundStrength, _DripScale, _DripPeriod, _WoundWidth;
            float _Mode, _BodyClock, _BodyPresence, _BodyRetiring, _BodyLayer, _BodySurface, _BodyPixelSize, _VisualPaletteMode;
            float _PinnedReady, _PinnedBlend, _PinnedPixel, _WorldDropsActive;
            float4 _PinnedWounds[BLEED_WOUND_COUNT];
            float4 _PinnedDrops[BLEED_WOUND_COUNT];
            float4 _WoundSurface[BLEED_WOUND_COUNT];
            float4 _WoundUvToBody[BLEED_WOUND_COUNT];
            float4 _PinnedDropBounds;
        CBUFFER_END
        struct Attributes { float4 positionOS:POSITION; float2 uv:TEXCOORD0; half4 color:COLOR; };
        struct Varyings
        {
            float4 positionCS:SV_POSITION;
            float2 uv:TEXCOORD0;
            float2 body:TEXCOORD1;
            float4 roots01:TEXCOORD2;
            float4 roots23:TEXCOORD3;
            float4 valid:TEXCOORD4;
            float4 wounds01:TEXCOORD5;
            float2 wound2:TEXCOORD6;
            #if defined(_ZE_BLEED_WOUNDS)
                float2 world:TEXCOORD7;
            #endif
            half4 color:COLOR;
        };

        float hash21(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

        // Rich, restrained dark-arterial crimson ramp (remaps cleanly via ZEVisualColor into authentic deep sumi-e ink in InkBlack mode).
        half3 bleedRamp(float tone)
        {
            if (_VisualPaletteMode > 0.5)
            {
                // ZEVisualColor multiplies max(r,g,b) by _VisualPaletteInk (~0.22 Linear).
                // Tone 4: crisp onset cutting glint; Tone 3: bright wet ink highlight; Tone 2: smoky contour; Tone 1: dark ink; Tone 0: jet-black core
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

        float maskAtVertex(float2 p)
        {
            if (any(p < 0) || any(p > 1)) return 0;
            return step(0.5, SAMPLE_TEXTURE2D_LOD(_BodyMask, sampler_BodyMask, p, 0).a);
        }

        Varyings bodyVertex(Attributes input)
        {
            Varyings o = (Varyings)0;
            float3 world = TransformObjectToWorld(input.positionOS.xyz * _Flip.xyz);
            #if defined(_ZE_BLEED_WOUNDS)
                if (_PinnedReady > 0.5 && _BodyLayer > 0.5 && _WorldDropsActive < 0.5 && _PinnedDropBounds.z > _PinnedDropBounds.x)
                {
                    float3 quadCenterWS = TransformObjectToWorld(float3(0, 0, 0));
                    world.x = world.x < quadCenterWS.x ? min(world.x, _PinnedDropBounds.x) : max(world.x, _PinnedDropBounds.z);
                    world.y = world.y < quadCenterWS.y ? min(world.y, _PinnedDropBounds.y) : max(world.y, _PinnedDropBounds.w);
                }
                o.world = world.xy;
            #endif
            o.positionCS = TransformWorldToHClip(world);
            o.uv = input.uv;
            o.body = (mul(_BodyWorldToLocal, float4(world, 1)).xy - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            o.color = input.color * _RendererColor;
            return o;
        }

        // Multi-stage padded-canvas & weapon-immune silhouette probe in vertex shader:
        // Stage 1: Uses GPU-reduced _BodyVisibleBoundsTex (1 tap) when bound; falls back to 14x12 scan only if unbound.
        // Stage 2: Upper-body centroid finds headY & torsoX (100% immune to low-hanging weapons like Bear's sword).
        // Stage 3: Fine downward column walk from headY finds exact footY (never stops at head/nose!) + exact torso half-width.
        float4 probeBodyMetrics()
        {
            float visMinX, visMaxX, visMinY, visMaxY;
            float4 reducedVis = ReadBodyVisibleRect(_BodyMask_TexelSize.xy);
            if (HasBodyVisibleRect(reducedVis))
            {
                visMinX = reducedVis.x;
                visMaxX = reducedVis.z;
                visMinY = reducedVis.y;
                visMaxY = reducedVis.w;
            }
            else
            {
                float rawMinX = 1.0, rawMaxX = 0.0, rawMinY = 1.0, rawMaxY = 0.0;
                float anyHit = 0.0;
                for (int r0 = 0; r0 < 14; r0++)
                {
                    float sy = lerp(0.02, 0.98, (r0 + 0.5) / 14.0);
                    for (int c0 = 0; c0 < 12; c0++)
                    {
                        float sx = lerp(0.02, 0.98, (c0 + 0.5) / 12.0);
                        if (maskAtVertex(float2(sx, sy)) > 0.5)
                        {
                            rawMinX = min(rawMinX, sx);
                            rawMaxX = max(rawMaxX, sx);
                            rawMinY = min(rawMinY, sy);
                            rawMaxY = max(rawMaxY, sy);
                            anyHit = 1.0;
                        }
                    }
                }
                if (anyHit < 0.5) return float4(0.5, 0.08, 0.92, 0.16);
                visMinX = max(0.01, rawMinX - 0.045);
                visMaxX = min(0.99, rawMaxX + 0.045);
                visMinY = max(0.01, rawMinY - 0.045);
                visMaxY = min(0.99, rawMaxY + 0.045);
            }

            // Stage 2: Upper-body centroid (top 50% of occupied height) -> exact head+chest torsoX & headY
            float sumX = 0.0, mass = 0.0, headY = visMinY;
            for (int r = 0; r < 6; r++)
            {
                float sy = lerp(visMinY, visMaxY, 0.50 + (r + 0.5) * (0.50 / 6.0));
                for (int c = 0; c < 8; c++)
                {
                    float sx = lerp(visMinX, visMaxX, (c + 0.5) / 8.0);
                    if (maskAtVertex(float2(sx, sy)) > 0.5)
                    {
                        sumX += sx;
                        mass += 1.0;
                        headY = max(headY, sy);
                    }
                }
            }
            float torsoX = mass > 0.5 ? (sumX / mass) : (visMinX + visMaxX) * 0.5;
            if (headY <= visMinY + 0.01) headY = visMaxY;

            // Refine headY upward in small steps so ears/crown aren't clipped
            for (int u = 1; u <= 4; u++)
            {
                float sy = headY + u * 0.015;
                if (sy > 0.99) break;
                float hitU = max(maskAtVertex(float2(torsoX, sy)),
                             max(maskAtVertex(float2(torsoX - 0.035, sy)), maskAtVertex(float2(torsoX + 0.035, sy))));
                if (hitU > 0.5) headY = sy;
            }

            // Stage 3: Walk downward from headY in fine steps across narrow torso column to find EXACT feet Y!
            float colHalf = clamp((visMaxX - visMinX) * 0.32, 0.055, 0.14);
            float stepY = max(0.014, (headY - 0.02) / 26.0);
            float footY = headY;
            int emptyRun = 0;
            for (int k = 1; k <= 26; k++)
            {
                float sy = headY - k * stepY;
                if (sy < 0.01) break;
                float rowHit = 0.0;
                for (int c2 = 0; c2 < 5; c2++)
                {
                    float sx = clamp(torsoX + colHalf * (c2 - 2.0) * 0.5, 0.01, 0.99);
                    rowHit = max(rowHit, maskAtVertex(float2(sx, sy)));
                }
                if (rowHit > 0.5)
                {
                    footY = min(footY, sy);
                    emptyRun = 0;
                }
                else
                {
                    emptyRun++;
                    if (emptyRun >= 3 && (headY - footY) > 0.08) break;
                }
            }
            if (footY >= headY - 0.02) footY = visMinY;

            float realH = max(0.10, headY - footY);
            float midY = footY + realH * 0.38;
            float spanStep = clamp(realH * 0.055, 0.010, 0.024);
            float spanL = spanStep, spanR = spanStep;
            for (int s = 1; s <= 8; s++)
            {
                float d = s * spanStep;
                if (maskAtVertex(float2(torsoX - d, midY)) > 0.5) spanL = d;
                if (maskAtVertex(float2(torsoX + d, midY)) > 0.5) spanR = d;
            }
            float span = clamp((spanL + spanR) * 0.5, realH * 0.16, realH * 0.34);
            return float4(torsoX, max(0.01, footY), min(0.99, max(headY, footY + 0.10)), span);
        }

        Varyings vert(Attributes input)
        {
            Varyings o = bodyVertex(input);
            o.roots01 = (_BodyLayer > 0.5 && _WorldDropsActive > 0.5)
                ? float4(0.5, 0.0, 1.0, 0.12)
                : probeBodyMetrics();
            return o;
        }

        float presence()
        {
            return _BodyPresence < 0 ? smoothstep(0.02, 0.28, _BodyClock) : smoothstep(0, 1, saturate(_BodyPresence));
        }

        #if defined(_ZE_BLEED_WOUNDS)
            #include "BleedWounds.hlsl"
        #endif

        // Synchronized restrained fallback path (matches Variant A of BleedWounds.hlsl so non-partitioned actors stay 100% consistent!)
        half4 fallbackBleed(Varyings input)
        {
            float clock = _BodyClock * max(_MotionSpeed, 0.0);
            float pres = presence();
            bool isInk = _VisualPaletteMode > 0.5;
            float2 worldScale = rcp(max(float2(length(_BodyWorldToLocal[0].xyz), length(_BodyWorldToLocal[1].xyz)), float2(0.0001, 0.0001)));
            float artPx = clamp(max(_BodyPixelSize, 0.001) * min(worldScale.x, worldScale.y), 0.048, 0.0625);
            float2 bodyPx = max(artPx / worldScale * _BodyBounds.zw, float2(0.002, 0.002));
            float torsoX = input.roots01.x, footY = input.roots01.y, headY = input.roots01.z;
            float torsoSpan = max(input.roots01.w, 0.028);
            float bodyH = max(0.10, headY - footY);
            float bestAlpha = 0.0, bestTone = 0.0;

            if (_BodyLayer > 0.5)
            {
                [unroll] for (int d = 0; d < 4; d++)
                {
                    float lane = (d == 0 ? -1.08 : d == 1 ? 1.06 : d == 2 ? -0.44 : 0.38);
                    float startH = (d == 0 ? 0.58 : d == 1 ? 0.48 : d == 2 ? 0.34 : 0.52);
                    float rx = torsoX + lane * torsoSpan;
                    float startY = footY + bodyH * startH;
                    float cyc = frac(clock / max(_DripPeriod, 0.45) + d * 0.253);
                    float maxFallPx = max(4.0, (startY - footY) / bodyPx.y);
                    if (cyc >= 0.21 && cyc < 0.72)
                    {
                        float ft = (cyc - 0.21) / 0.51;
                        float2 dropUV = float2(rx, startY - (ft * ft * 0.85 + ft * 0.15) * maxFallPx * bodyPx.y);
                        float2 c = floor((input.body - dropUV) / bodyPx + 0.5);
                        if (abs(c.x) < 0.1 && (c.y == 0.0 || c.y == 1.0))
                        {
                            bestAlpha = max(bestAlpha, c.y == 0.0 ? 0.96 : 0.86);
                            bestTone  = max(bestTone, isInk ? (c.y == 0.0 ? 0.0 : 2.0) : (c.y == 0.0 ? 3.0 : 2.0));
                        }
                        else if (isInk && c.y == 0.0 && abs(c.x) == 1.0)
                        {
                            bestAlpha = max(bestAlpha, 0.78);
                            bestTone  = max(bestTone, 2.0);
                        }
                    }
                }
                if (bestAlpha <= 0.01) return 0;
                return half4(bleedFinalize(bleedRamp(bestTone)), saturate(bestAlpha) * pres * _Tint.a * _Opacity * step(0.001, _Intensity));
            }

            half sourceAlpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a * input.color.a;
            if (sourceAlpha < 0.02) return 0;
            float hNorm = saturate((input.body.y - footY) / bodyH);
            float onBodyX = 1.0 - smoothstep(torsoSpan * 1.18, torsoSpan * 1.52, abs(input.body.x - torsoX));
            float torsoGate = onBodyX * smoothstep(0.06, 0.14, hNorm) * (1.0 - smoothstep(0.66, 0.76, hNorm));
            float2 w0 = float2(torsoX - torsoSpan * 0.52, footY + bodyH * 0.56);
            float2 w1 = float2(torsoX + torsoSpan * 0.56, footY + bodyH * 0.42);
            float2 p0 = floor((input.body - w0) / bodyPx + 0.5);
            float2 p1 = floor((input.body - w1) / bodyPx + 0.5);
            if ((abs(p0.x * -0.62 + p0.y * 0.78) < 0.46 && abs(p0.x * 0.78 + p0.y * 0.62) <= 2.4) ||
                (abs(p1.x * -0.62 - p1.y * 0.78) < 0.46 && abs(-p1.x * 0.78 + p1.y * 0.62) <= 2.2))
            {
                bestAlpha = 0.88 * torsoGate;
                bestTone = isInk ? 0.0 : 2.0;
            }
            if (bestAlpha <= 0.01) return 0;
            return half4(bleedFinalize(bleedRamp(bestTone)), sourceAlpha * saturate(bestAlpha * _WoundStrength) * pres * _Tint.a * _Opacity * step(0.001, _Intensity));
        }

        half4 frag(Varyings input) : SV_Target
        {
            #if defined(_ZE_BLEED_WOUNDS)
                return pinnedFragment(input);
            #endif
            return fallbackBleed(input);
        }

        Varyings maskVert(Attributes input)
        {
            Varyings o = bodyVertex(input);
            o.positionCS = float4(o.body * 2 - 1, 0, 1);
            #if UNITY_UV_STARTS_AT_TOP
                o.positionCS.y = -o.positionCS.y;
            #endif
            return o;
        }
        half4 maskFrag(Varyings input) : SV_Target
        {
            half a = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a * input.color.a;
            return half4(a, a, a, a);
        }
        ENDHLSL
        Pass
        {
            Name "BodySurface"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma target 3.5 _ZE_BLEED_WOUNDS
            #pragma shader_feature_local _ _ZE_BLEED_WOUNDS
            #pragma vertex vert
            #pragma fragment frag
            ENDHLSL
        }
        Pass
        {
            Name "BodyMask"
            Tags { "LightMode"="BodySilhouette" }
            Blend One One
            BlendOp Max
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex maskVert
            #pragma fragment maskFrag
            ENDHLSL
        }
    }
}
