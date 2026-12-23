Shader "ZeroEngine/VFX/SpriteEntryGather"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)

        [Enum(Legacy,0,OverlaySlashRift,1,OpaqueShellSlashRift,2)] _EntryMode ("Entry Mode", Float) = 1
        [Enum(Original,0,Scan,1,Glitch,2)] _ReconstructStyle ("Reconstruction Style", Float) = 1
        [Toggle] _FlowGather ("Curved Flow Fragments (Legacy)", Float) = 1
        [Toggle] _FlowCraft ("Crisp Pixel Flow Craft", Float) = 0
        _FlowTiming ("Flow Timing (Base,Span,Jitter,Outer)", Vector) = (0.42,0.39,0.05,0.12)

        _ShadowColor ("Shadow / Void Slice Color", Color) = (0.02,0.008,0.018,1)
        [HDR] _PrimaryColor ("Primary Shard Color", Color) = (0.42,0.008,0.022,1)
        [HDR] _AccentColor ("Accent Slash Color", Color) = (1.38,0.028,0.062,1)
        [HDR] _FlashColor ("Convergence Flash Color", Color) = (2.35,1.92,1.96,1)
        [Toggle] _PaletteApply ("Apply Visual Palette Remap", Float) = 0
        [HideInInspector] _VisualPaletteMode ("Palette mode", Float) = 0
        [HideInInspector] _VisualPaletteInk ("Palette ink", Vector) = (0.2,0.22,0.25,1)

        _GatherSeconds ("Optional Gathering Seconds", Range(0,3)) = 0.56
        _GatherEnd ("Gather Convergence End", Range(0.15,0.65)) = 0.355
        _BodyRevealAt ("Live Body Reveal Progress", Range(0.20,0.85)) = 0.365
        _GlitchEnd ("Glitch Slash End", Range(0.35,0.85)) = 0.59
        _PeelStart ("Finisher Peel Start", Range(0.40,0.85)) = 0.60
        _PeelEnd ("Finisher Peel End", Range(0.55,0.98)) = 0.86
        _EntrySettleAt ("Body Settled Progress", Range(0.60,1.0)) = 0.90

        _GatherSpread ("Gathering Spread", Range(0.1,2)) = 0.68
        _GatherMaxWorldSpread ("Maximum Gathering Reach", Range(0.5,6)) = 2.15
        _GatherPacketScale ("Flying Packet Scale", Range(0.4,2)) = 1
        _ShardOuterRadius ("Outer Shard Max Radius", Range(0.5,2.0)) = 1.22
        _ShardStreakMax ("Max Flight Streak Length", Range(1.0,5.0)) = 2.9

        _GlitchBands ("Horizontal Slice Bands", Range(4,24)) = 12
        _GlitchSteps ("Glitch Cadence Steps", Range(8,48)) = 24
        _GlitchMaxPixels ("Max Glitch Pixel Offset", Range(2,32)) = 13
        _SlashTilt ("Primary Slash Tilt", Range(-0.5,0.5)) = 0.24
        _CrossSlashStrength ("Secondary X-Slash Strength", Range(0,1)) = 0
        _CrossSlashAt ("Secondary X-Slash Peak", Range(0.38,0.65)) = 0.485
        [Enum(Interleaved,0,CenterOutward,1,BottomToTop,2)] _PeelPattern ("Finisher Peel Pattern", Float) = 0

        [HDR] _EdgeColor ("Legacy Fragment Glow", Color) = (0.12,0.57,0.96,0.83)
        [HideInInspector][PerRendererData] _GatherWorldScale ("World scale", Float) = 1
        [PerRendererData] _Fade ("Live Body Opacity", Range(0,1)) = 1
        [HideInInspector] _GatherGpuProjection ("GPU pose projection", Float) = 1
        [HideInInspector][PerRendererData] _GatherChunks ("Fragment Mesh", Float) = 0
        [HideInInspector][PerRendererData] _GatherBodyMesh ("Settled body mesh", Float) = 0
        [HideInInspector][PerRendererData] _GatherProgress ("Gather Progress", Range(0,1)) = 0
        [HideInInspector][PerRendererData] _GatherTint ("Fragment Tint", Color) = (1,1,1,1)
        [HideInInspector][PerRendererData] _GatherUvBasis ("Sprite UV Basis", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _GatherSpriteRect ("Sprite Local Rect", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _GatherBodyRect ("Opaque Body Local Rect", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _GatherPixelUnit ("Pixel Local Size", Float) = 0
        [HideInInspector][PerRendererData] _EntryGridState ("Entry Grid State", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _EntryGridBounds ("Entry Grid Bounds", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _EntryGridTiming ("Entry Grid Timing", Vector) = (0.38,0.76,0.11,0.07)
        [Toggle] _GridBoss ("Entry Grid Boss Tier", Float) = 0
        [Enum(RitualConverge,1,RiftSlash,2,BloodFlame,3,MatrixScan,4,RitualSparks,5)] _GridStyle ("Entry Grid VFX Style", Float) = 1
        [HideInInspector][PerRendererData] _GridFx ("Entry Grid FX (zBackRel, zFrontRel, AnchorArtX, ArtRadiusR)", Vector) = (0.015,-0.045,16,14)
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" "CanUseSpriteAtlas"="True" }
        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

        Pass
        {
            Name "ENTRYGATHER"

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex GatherVertex
            #pragma fragment GatherFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"
            #include "Packages/com.zerogamestudio.zeroengine.render/Runtime/Shaders/VisualPalette.hlsl"
            #include "Packages/com.zerogamestudio.zeroengine.render/Runtime/Shaders/EntryGridReconstruction.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half4 _EdgeColor;
                half4 _GatherTint;
                half4 _ShadowColor;
                half4 _PrimaryColor;
                half4 _AccentColor;
                half4 _FlashColor;
                half4 _VisualPaletteInk;
                float _VisualPaletteMode;
                float _PaletteApply;
                float _Fade;
                float _ReconstructStyle;
                float _FlowGather;
                float _FlowCraft;
                float4 _FlowTiming;
                float _EntryMode;
                float _GatherChunks;
                float _GatherProgress;
                float _GatherBodyMesh;
                float _GatherSpread, _GatherMaxWorldSpread, _GatherPacketScale, _GatherWorldScale;
                float _GatherEnd, _BodyRevealAt, _GlitchEnd, _PeelStart, _PeelEnd, _EntrySettleAt;
                float _ShardOuterRadius, _ShardStreakMax;
                float _GlitchBands, _GlitchSteps, _GlitchMaxPixels, _SlashTilt;
                float _CrossSlashStrength, _CrossSlashAt, _PeelPattern;
                float4 _GatherUvBasis;
                float4 _GatherSpriteRect;
                float4 _GatherBodyRect;
                float _GatherPixelUnit;
                float4 _EntryGridState;
                float4 _EntryGridBounds;
                float4 _EntryGridTiming;
                float _GridBoss;
                float _GridStyle;
                float4 _GridFx;
            CBUFFER_END

            struct Attributes
            {
                COMMON_2D_INPUTS
                half4 color : COLOR;
                float4 flight : TEXCOORD1;
                float4 piece : TEXCOORD2;
                float2 contour : TEXCOORD3;
                float4 tech : TEXCOORD4;
                float2 corner : TEXCOORD5;
            };

            struct Varyings
            {
                COMMON_2D_OUTPUTS_SHARED
                half4 color : COLOR;
                float3 gather : TEXCOORD1;
                float4 tech : TEXCOORD2;
                float2 corner : TEXCOORD3;
                float2 bodyPos : TEXCOORD4;
            };

            float EntryHash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float2 LocalUvOffset(float2 local)
            {
                return _GatherUvBasis.xy * local.x + _GatherUvBasis.zw * local.y;
            }

            float ContourAlpha(float2 local, float2 uv)
            {
                if (any(local < _GatherSpriteRect.xy) || any(local > _GatherSpriteRect.zw)) return 0;
                return SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0).a;
            }

            float2 AlphaContour(float2 center, float2 uv, float2 fallback)
            {
                if (_GatherPixelUnit <= 0) return fallback;
                if (ContourAlpha(center, uv) < .1) return 0;
                float nearest = 17.0 * _GatherPixelUnit;
                float2 offset = 0;
                [loop] for (int ray = 0; ray < 8; ray++)
                {
                    float angle = ray * .785398163;
                    float2 direction = float2(cos(angle), sin(angle));
                    [loop] for (int step = 1; step <= 8; step++)
                    {
                        float distance = step * 2.0 * _GatherPixelUnit;
                        if (distance >= nearest) break;
                        float2 delta = direction * distance;
                        if (ContourAlpha(center + delta, uv + LocalUvOffset(delta)) >= .1) continue;
                        nearest = distance;
                        offset = direction * max(0, distance - _GatherPixelUnit);
                        break;
                    }
                }
                return offset;
            }

            float EntryTriWave(float z)
            {
                return 1.0 - 4.0 * abs(frac(z) - 0.5);
            }

            float EntryScanLineY(float p, float4 T, float h)
            {
                float t0 = max(0.001, T.x);
                float t1 = max(t0 + 0.001, T.y);
                float t2 = max(0.001, T.z);
                if (p <= t0) return 1.0;
                if (p <= t1)
                {
                    float v = saturate((p - t0) / (t1 - t0));
                    return floor(lerp(1.0, 0.875 * h, v) + 0.5);
                }
                float w1 = saturate((p - t1) / t2);
                return floor(lerp(0.875 * h, h, w1) + 0.5);
            }

            int EvalConvergingMote(float x, float y, float2 startP, float2 bendP, float2 endP, float u, float uStart, float uEnd)
            {
                if (u < uStart || u > uEnd) return 0;
                float mt = saturate((u - uStart) / max(0.01, uEnd - uStart));
                float s = mt * sqrt(mt); // Snappy ease-in pull into the ritual core
                float inv = 1.0 - s;
                float2 cur = inv * inv * startP + 2.0 * inv * s * bendP + s * s * endP;
                float2 mp = floor(cur + 0.5);

                // Tight early reject before evaluating luminous 5x5 star-orb + 4-step curved comet tail
                if (abs(x - mp.x) > 8.5 || abs(y - mp.y) > 8.5) return 0;

                float dx = abs(x - mp.x);
                float dy = abs(y - mp.y);
                float dMan = dx + dy;

                // Bold 5x5 luminous pixel star-orb (codes 6..9 skip heavy black-blob outline so orbs glow vividly!)
                if (dMan <= 2.1)
                {
                    if (dMan < 0.5) return 9; // Blazing white-gold center
                    if (dMan <= 1.1) return s > 0.45 ? 9 : 8; // 3x3 molten gold cross
                    if (dx < 0.5 || dy < 0.5) return 8; // Cardinal star tips
                    return 7; // Crisp bright crimson corners
                }

                // 4-step directional luminous comet tail tracing exact Bezier velocity
                if (mt > 0.08)
                {
                    float mt1 = max(0.0, mt - 0.075);
                    float s1 = mt1 * sqrt(mt1);
                    float inv1 = 1.0 - s1;
                    float2 p1 = floor(inv1 * inv1 * startP + 2.0 * inv1 * s1 * bendP + s1 * s1 * endP + 0.5);
                    if (abs(x - p1.x) + abs(y - p1.y) <= 1.1)
                        return (abs(x - p1.x) + abs(y - p1.y) < 0.5) ? 8 : 7;

                    float mt2 = max(0.0, mt - 0.145);
                    float s2 = mt2 * sqrt(mt2);
                    float inv2 = 1.0 - s2;
                    float2 p2 = floor(inv2 * inv2 * startP + 2.0 * inv2 * s2 * bendP + s2 * s2 * endP + 0.5);
                    if (abs(x - p2.x) < 0.5 && abs(y - p2.y) < 0.5)
                        return 7;

                    float mt3 = max(0.0, mt - 0.215);
                    float s3 = mt3 * sqrt(mt3);
                    float inv3 = 1.0 - s3;
                    float2 p3 = floor(inv3 * inv3 * startP + 2.0 * inv3 * s3 * bendP + s3 * s3 * endP + 0.5);
                    if (abs(x - p3.x) < 0.5 && abs(y - p3.y) < 0.5)
                        return 6;
                }
                return 0;
            }

            int EvalRisingSpark(float x, float y, float laneX, float climbH, float p, float pStart, float lifeSpan, float flutterSeed, float maxAbsX)
            {
                if (p < pStart || p >= pStart + lifeSpan) return 0;
                float lt = saturate((p - pStart) / max(0.01, lifeSpan));
                float ease = 1.0 - (1.0 - lt) * (1.0 - lt);
                float sy = floor(5.0 + climbH * ease + 0.5);
                float sx = clamp(floor(laneX + 1.6 * EntryTriWave(lt * 1.45 + flutterSeed) + 0.5), -maxAbsX, maxAbsX);

                if (abs(x - sx) > 2.5 || abs(y - sy) > 4.5) return 0;

                float dx = abs(x - sx);
                float dy = y - sy;
                // Bold luminous hand-pixelled rising teardrop ember (codes 6..9: crimson halo + molten gold/flash core)
                if (lt < 0.65)
                {
                    if (dx < 0.5 && abs(dy) < 0.5) return 9;
                    if (dx < 0.5 && abs(dy - 1.0) < 0.5) return 8;
                    if (dx <= 1.1 && abs(dy) < 0.5) return lt < 0.42 ? 8 : 7;
                    if (dx < 0.5 && abs(dy - 2.0) < 0.5 && lt < 0.45) return 7;
                    if (dx <= 1.1 && abs(dy + 1.0) < 0.5) return dx < 0.5 ? 8 : 6;
                    if (dx < 0.5 && abs(dy + 2.0) < 0.5) return 7;
                    if (dx < 0.5 && abs(dy + 3.0) < 0.5) return 6;
                }
                else if (lt < 0.96)
                {
                    if (dx < 0.5 && abs(dy) < 0.5) return 9;
                    if (dx <= 1.1 && abs(dy) < 0.5) return 7;
                    if (dx < 0.5 && abs(dy + 1.0) < 0.5) return 8;
                    if (dx < 0.5 && abs(dy + 2.0) < 0.5) return 6;
                }
                return 0;
            }

            // Evaluates discrete 48-PPU pixel-art palette code (0=empty, 1=shadow/void, 2=primary, 3=edge, 4=accent, 5=flash)
            // for each zero-clutter procedural GPU entry style:
            // 1 = RitualConverge (Two-Stage: Sigil + Converging Motes Telegraph -> Cross-Star Ignition -> Pillar + Grid)
            // 2 = RiftSlash, 3 = BloodFlame, 4 = MatrixScan,
            // 5 = RitualSparks   (Two-Stage: Molten Sigil + Rising Pixel Sparks Telegraph -> Hearth Surge -> Pillar + Grid)
            int EvalEntryOverlayCode(int style, float x, float y, float F, float p, float4 T, float r, float h, float big)
            {
                if (abs(x) > r + 0.5 || y < 0.5 || y > h + 0.5)
                    return 0;

                float t0 = max(0.001, T.x);
                float t1 = max(t0 + 0.001, T.y);
                float t2 = max(0.001, T.z);
                float t3 = max(0.001, T.w);
                float crownAt = t1 + t2;
                float endAt = crownAt + t3;
                if (p >= endAt) return 0;

                float u = saturate(p / t0);
                float v = saturate((p - t0) / (t1 - t0));
                float w1 = saturate((p - t1) / t2);
                float w2 = saturate((p - crownAt) / t3);
                float w = saturate((p - t1) / (t2 + t3));
                float Y = EntryScanLineY(p, T, h);

                if (style == 1 || style == 5) // Two-Stage Blood Ritual Telegraph (p < t0) -> Pillar + Body Grid (p >= t0)
                {
                    bool isSparks = (style == 5);
                    float ringU = saturate(u / (isSparks ? 0.30 : 0.36));
                    float closeScale = p > crownAt ? (1.0 - w2) : 1.0;
                    float ra = floor(r * closeScale + 0.5);
                    bool ringOpen = ra >= 3.0 && abs(x) <= floor(r * ringU + 0.5);
                    float dyR = y - 5.0;
                    float invRa = 1.0 / max(1.0, ra);
                    float invRi = 1.0 / max(1.0, ra - 2.2);
                    float eOut = (x * x) * (invRa * invRa) + (dyR * dyR) / (3.3 * 3.3);
                    float eIn = (x * x) * (invRi * invRi) + (dyR * dyR) / (1.85 * 1.85);
                    bool inRing = ringOpen && eOut <= 1.0 && eIn > 1.0;
                    bool chargePulse = (p < t0 && u >= 0.62) || (p >= t0 && p < t0 + 0.07);
                    float bFull = max(2.0, floor(0.24 * r + 0.5));
                    float bCur = p <= t1 ? bFull : max(1.0, floor(lerp(bFull, 1.0, w1) + 0.5));

                    if (F < 0.5) // Back: rear sigil + diamond runes + Stage 1 telegraph wisps/hearth + Stage 2 summon pillar
                    {
                        // Stage 2: Vertical central summon pillar launches strictly AT p >= t0 in lockstep with body grid
                        if (p >= t0 && p < crownAt)
                        {
                            float topY = max(6.0, Y);
                            float dTop = topY - y;
                            float bRow = dTop < 3.0 ? max(0.0, bCur - (3.0 - max(0.0, floor(dTop)))) : bCur;
                            if (y >= 5.0 && y <= topY && abs(x) <= bRow + 0.2)
                            {
                                if (abs(x) < 0.5 && y >= 6.0 && y <= topY - 1.0)
                                    return dTop <= 4.0 ? 5 : 4;
                                if (abs(x) >= bRow - 0.5 || dTop < 1.5)
                                    return 3;
                                return 2;
                            }
                            // Boss flanking secondary sub-pillars
                            if (big > 0.5 && bFull + 4.5 <= r)
                            {
                                float subX = bFull + 3.5;
                                float subTop = floor(5.0 + 0.72 * (topY - 5.0) + 0.5);
                                float subHalf = p <= t1 ? 1.0 : (w1 < 0.5 ? 1.0 : 0.0);
                                if (y >= 5.0 && y <= subTop && abs(abs(x) - subX) <= subHalf + 0.2)
                                    return (subTop - y) < 1.5 ? 4 : (abs(abs(x) - subX) >= subHalf - 0.2 ? 3 : 2);
                            }

                            // Stage 2 clean flanking sparks tightly hugging the rising pillar (luminous codes 6..9, zero external scatter)
                            if (v > 0.04 && v < 0.78)
                            {
                                float flankX = min(r - 2.0, bCur + 2.5);
                                if (!isSparks)
                                {
                                    // Variant A: 2 crisp paired luminous rune-sparks gliding up alongside pillar top
                                    float sY1 = floor(clamp(Y - 4.0, 7.0, h - 2.0) + 0.5);
                                    float sY2 = floor(clamp(Y - 11.0, 6.0, h - 4.0) + 0.5);
                                    if (abs(abs(x) - flankX) < 0.5 && (abs(y - sY1) < 0.5 || abs(y - sY2) < 0.5))
                                        return 9;
                                    if (abs(abs(x) - flankX) < 0.5 && (abs(y - (sY1 - 1.0)) < 0.5 || abs(y - (sY2 - 1.0)) < 0.5))
                                        return 8;
                                    if (abs(abs(x) - flankX) < 0.5 && (abs(y - (sY1 - 2.0)) < 0.5 || abs(y - (sY2 - 2.0)) < 0.5))
                                        return 7;
                                }
                                else
                                {
                                    // Variant B: 4 bold rising flank embers riding up beside the pillar
                                    float spanH = clamp(0.72 * h, 20.0, 38.0);
                                    int fs = 0;
                                    fs = max(fs, EvalRisingSpark(x, y, -flankX, spanH, p, t0 + 0.01, 0.34, 0.13, r - 2.0));
                                    fs = max(fs, EvalRisingSpark(x, y,  flankX, spanH, p, t0 + 0.06, 0.34, 0.57, r - 2.0));
                                    fs = max(fs, EvalRisingSpark(x, y, -min(r - 2.0, flankX + 2.0), spanH * 0.84, p, t0 + 0.13, 0.30, 0.31, r - 2.0));
                                    fs = max(fs, EvalRisingSpark(x, y,  min(r - 2.0, flankX + 2.0), spanH * 0.84, p, t0 + 0.18, 0.30, 0.79, r - 2.0));
                                    if (fs > 0) return fs;
                                }
                            }
                        }

                        // Variant B Stage 1 Telegraph Back Elements: molten floor hearth pool + luminous rising wisps + ignition spire
                        if (isSparks && p < t0 + 0.04)
                        {
                            // Rising twin luminous energy ribbons from sigil rim (u = 0.20..1.0) foreshadowing pillar launch
                            if (u >= 0.20)
                            {
                                float wt = saturate((u - 0.20) / 0.80);
                                float wispX = max(3.0, floor(0.48 * r + 0.5));
                                float wispH = floor(lerp(3.0, clamp(0.38 * h, 12.0, 22.0), wt) + 0.5);
                                if (y >= 5.0 && y <= 5.0 + wispH)
                                {
                                    float stepDrift = floor(1.1 * EntryTriWave((y - 5.0) * 0.13 - wt * 1.8) + 0.5);
                                    float wx = abs(abs(x) - (wispX + stepDrift));
                                    if (wx < 0.5)
                                        return (y >= 5.0 + wispH - 3.0) ? 9 : 8;
                                    if (wx <= 1.1 && y <= 5.0 + wispH * 0.75)
                                        return 7;
                                }
                            }
                            // Central building molten hearth spire (u = 0.45..1.0) right before pillar bursts up
                            if (u >= 0.45)
                            {
                                float ht = saturate((u - 0.45) / 0.55);
                                float peakH = floor(lerp(4.0, clamp(0.28 * h, 10.0, 16.0), ht) + 0.5);
                                float dyP = y - 5.0;
                                if (dyP >= 0.0 && dyP <= peakH)
                                {
                                    float pw = floor((bFull + 1.5) * (1.0 - dyP / max(1.0, peakH + 1.0)) + 0.5);
                                    if (abs(x) <= pw + 0.1)
                                        return (abs(x) <= max(0.0, pw - 1.5) && dyP <= peakH * 0.65) ? 9 : (abs(x) >= pw - 0.5 ? 7 : 8);
                                }
                            }
                            // Glowing molten inner floor crucible inside ellipse
                            if (ringOpen && u >= 0.12)
                            {
                                float cRad = max(2.0, floor(0.72 * ra * saturate((u - 0.08) / 0.50) + 0.5));
                                float eCore = (x * x) / (cRad * cRad) + (dyR * dyR) / (2.0 * 2.0);
                                if (eCore <= 1.0)
                                    return (eCore <= 0.36 && u > 0.45) ? 5 : (eCore <= 0.68 ? 4 : 3);
                            }
                        }
                        // Variant A Stage 1 Telegraph Back Element: faint vertical lock-beam pulsing up center (u = 0.50..1.0)
                        if (!isSparks && p < t0 && u >= 0.50)
                        {
                            float lt = saturate((u - 0.50) / 0.50);
                            float beamH = floor(lerp(4.0, clamp(0.42 * h, 14.0, 24.0), lt) + 0.5);
                            if (abs(x) < 0.5 && y >= 6.0 && y <= 6.0 + beamH)
                                return (fmod(floor(y), 2.0) < 0.5 || lt > 0.72) ? 8 : 7;
                        }

                        // Rear half of floor blood sigil ring
                        if (inRing && y >= 5.0)
                        {
                            if (abs(x) <= 1.0 || abs(abs(x) - ra) <= 1.0)
                                return chargePulse ? 5 : 4;
                            return chargePulse && isSparks ? 4 : 3;
                        }

                        // Inscribed floor diamond sigil
                        if (ringOpen && p < crownAt + 0.06)
                        {
                            float dRad = max(2.0, floor(0.65 * ra + 0.5));
                            if (abs(x) <= dRad)
                            {
                                float dyD = floor(2.0 * (1.0 - abs(x) / dRad) + 0.5);
                                if (abs(abs(dyR) - dyD) < 0.5)
                                    return (p < t0 && u > 0.60) ? 3 : 2;
                            }
                            if (big > 0.5)
                            {
                                float dIn = max(2.0, floor(0.38 * ra + 0.5));
                                if (abs(x) <= dIn)
                                {
                                    float dyI = floor(1.5 * (1.0 - abs(x) / dIn) + 0.5);
                                    if (abs(abs(dyR) - dyI) < 0.5)
                                        return chargePulse ? 5 : 4;
                                }
                            }
                        }
                        return 0;
                    }
                    else // Front: front sigil ring + Stage 1 telegraph pixel particles & ignition climax + Stage 2 shockwave
                    {
                        if (!isSparks)
                        {
                            // Variant A Stage 1 Telegraph (p < t0): 3 symmetric pairs of bold luminous star-orbs + curved comet tails converging into (0, 5)
                            if (p <= t0 + 0.015)
                            {
                                float2 coreP = float2(0.0, 5.0);
                                float hMid = clamp(floor(0.46 * h + 0.5), 17.0, 28.0);
                                float hHi = clamp(floor(0.68 * h + 0.5), 24.0, 38.0);
                                int mc = 0;

                                // Pair 0: outer low-sweeping luminous star-orbs
                                mc = max(mc, EvalConvergingMote(x, y, float2(-0.95 * r, 12.0), float2(-0.54 * r, 16.0), coreP, u, 0.02, 0.82));
                                mc = max(mc, EvalConvergingMote(x, y, float2( 0.95 * r, 12.0), float2( 0.54 * r, 16.0), coreP, u, 0.02, 0.82));
                                // Pair 1: mid-high curving luminous star-orbs
                                mc = max(mc, EvalConvergingMote(x, y, float2(-0.86 * r, hMid), float2(-0.36 * r, hMid * 0.74), coreP, u, 0.10, 0.90));
                                mc = max(mc, EvalConvergingMote(x, y, float2( 0.86 * r, hMid), float2( 0.36 * r, hMid * 0.74), coreP, u, 0.10, 0.90));
                                // Pair 2: upper-inner plunging luminous star-orbs
                                mc = max(mc, EvalConvergingMote(x, y, float2(-0.48 * r, hHi), float2(-0.15 * r, hHi * 0.58), coreP, u, 0.20, 0.98));
                                mc = max(mc, EvalConvergingMote(x, y, float2( 0.48 * r, hHi), float2( 0.15 * r, hHi * 0.58), coreP, u, 0.20, 0.98));
                                // Boss zenith plunge orb
                                if (big > 0.5)
                                {
                                    float hTop = clamp(floor(0.82 * h + 0.5), 30.0, 48.0);
                                    mc = max(mc, EvalConvergingMote(x, y, float2(0.0, hTop), float2(0.0, hTop * 0.55), coreP, u, 0.14, 0.96));
                                }
                                if (mc > 0) return mc;

                                // Glowing luminous core charge star at (0, 5) swelling as orbs arrive (u = 0.40..1.0)
                                if (u >= 0.40)
                                {
                                    float cr = u >= 0.72 ? 3.1 : 2.1;
                                    float dc = abs(x) + abs(y - 5.0);
                                    if (dc <= cr) return dc <= 1.1 ? 9 : (dc <= 2.1 ? 8 : 7);
                                }
                            }

                            // Variant A Ignition Climax (p in [t0 - 0.02, t0 + 0.10]): bold 48-PPU luminous cross-star + expanding ground ring
                            if (p >= t0 - 0.02 && p <= t0 + 0.10)
                            {
                                float it = saturate((p - (t0 - 0.02)) / 0.12);
                                float starEnv = sin(it * 3.14159265);
                                float armX = floor(r * starEnv + 0.5);
                                float armY = floor(clamp(0.50 * h, 14.0, 26.0) * starEnv + 0.5);
                                float dCore = abs(x) + abs(y - 6.0);
                                if (starEnv > 0.16)
                                {
                                    if (dCore <= (starEnv > 0.55 ? 3.1 : 2.1))
                                        return dCore <= 1.5 ? 9 : 8;
                                    if (abs(y - 6.0) <= 0.5 && abs(x) <= armX)
                                        return abs(x) <= armX * 0.55 ? 9 : 8;
                                    if (abs(y - 6.0) <= 1.2 && abs(x) <= armX * 0.45)
                                        return 7;
                                    if (abs(x) <= 0.5 && y >= 5.0 && y <= 6.0 + armY)
                                        return (y - 6.0) <= armY * 0.55 ? 9 : 8;
                                    if (abs(x) <= 1.2 && y >= 5.0 && y <= 6.0 + armY * 0.42)
                                        return 7;
                                }
                                // Expanding luminous ignition ground shockwave launching the body grid
                                if (p >= t0)
                                {
                                    float rt = saturate((p - t0) / 0.10);
                                    float ir = floor(lerp(max(3.0, 0.25 * r), r, rt) + 0.5);
                                    float ieOut = (x * x) / (ir * ir) + (dyR * dyR) / (3.3 * 3.3);
                                    float ieIn = (x * x) / max(1.0, (ir - 1.6) * (ir - 1.6)) + (dyR * dyR) / (1.9 * 1.9);
                                    if (y <= 6.0 && ieOut <= 1.0 && ieIn > 1.0)
                                        return rt < 0.52 ? 9 : 8;
                                }
                            }
                        }
                        else
                        {
                            // Variant B Stage 1 Telegraph (p < t0 + 0.14): 8 bold luminous rising pixel sparks venting from floor sigil
                            if (p < t0 + 0.14)
                            {
                                float climbLo = clamp(floor(0.52 * h + 0.5), 18.0, 28.0);
                                float climbHi = clamp(floor(0.76 * h + 0.5), 25.0, 40.0);
                                float maxSparkX = max(4.0, r - 2.0);
                                int sc = 0;

                                sc = max(sc, EvalRisingSpark(x, y, -0.64 * r, climbLo,        p, 0.01, 0.30, 0.11, maxSparkX));
                                sc = max(sc, EvalRisingSpark(x, y,  0.64 * r, climbLo * 1.08, p, 0.04, 0.30, 0.63, maxSparkX));
                                sc = max(sc, EvalRisingSpark(x, y, -0.30 * r, climbHi * 0.94, p, 0.08, 0.32, 0.37, maxSparkX));
                                sc = max(sc, EvalRisingSpark(x, y,  0.30 * r, climbHi,        p, 0.12, 0.32, 0.81, maxSparkX));
                                sc = max(sc, EvalRisingSpark(x, y,  0.00,     climbHi * 1.06, p, 0.16, 0.30, 0.23, maxSparkX));
                                sc = max(sc, EvalRisingSpark(x, y, -0.48 * r, climbLo * 1.15, p, 0.21, 0.28, 0.49, maxSparkX));
                                sc = max(sc, EvalRisingSpark(x, y,  0.48 * r, climbLo * 1.15, p, 0.24, 0.28, 0.91, maxSparkX));
                                sc = max(sc, EvalRisingSpark(x, y,  0.00,     climbLo * 1.20, p, 0.28, 0.24, 0.05, maxSparkX));
                                if (sc > 0) return sc;
                            }

                            // Variant B Ignition Surge (p in [t0 - 0.02, t0 + 0.11]): bold upward molten chevron flare launching pillar + grid
                            if (p >= t0 - 0.02 && p <= t0 + 0.11)
                            {
                                float et = saturate((p - (t0 - 0.02)) / 0.13);
                                float env = sin(et * 3.14159265);
                                float flareH = floor(lerp(6.0, clamp(0.40 * h, 14.0, 24.0), env) + 0.5);
                                float dyF = y - 4.0;
                                if (env > 0.16 && dyF >= 0.0 && dyF <= flareH)
                                {
                                    float fw = floor((bFull + 3.0) * env * (1.0 - dyF / max(1.0, flareH + 1.0)) + 0.5);
                                    if (abs(x) <= fw + 0.1)
                                        return (abs(x) <= max(0.0, fw - 1.5) && dyF <= flareH * 0.58) ? 9 : (abs(x) >= fw - 0.5 ? 7 : 8);
                                }
                            }
                        }

                        // Shared front ritual ring + central 3x3 gold gem + side notches (body/face stay completely open in Stage 2)
                        if (ringOpen && abs(x) + abs(y - 2.0) <= 1.1)
                            return (abs(x) + abs(y - 2.0) < 0.5 || chargePulse) ? 5 : 4;

                        if (ringOpen && abs(abs(x) - floor(0.55 * ra + 0.5)) <= 1.0 && abs(y - 2.0) < 0.5)
                            return chargePulse ? 5 : 4;

                        if (inRing && y <= 5.0)
                            return (abs(abs(x) - ra) <= 1.0 || chargePulse) ? 4 : 3;

                        // Crisp ground shockwave pulse when pillar collapses (.82..0.94)
                        if (p >= crownAt - 0.04 && p < endAt - 0.01)
                        {
                            float st = saturate((p - (crownAt - 0.04)) / max(0.01, endAt - crownAt + 0.03));
                            float sr = floor(lerp(max(3.0, 0.35 * r), r, st) + 0.5);
                            float seOut = (x * x) / (sr * sr) + (dyR * dyR) / (3.2 * 3.2);
                            float seIn = (x * x) / max(1.0, (sr - 1.4) * (sr - 1.4)) + (dyR * dyR) / (2.0 * 2.0);
                            if (y <= 5.0 && seOut <= 1.0 && seIn > 1.0)
                                return st < 0.45 ? 5 : 4;
                        }
                        return 0;
                    }
                }
                else if (style == 2) // RiftSlash: diagonal obsidian space tear + 2 curved blades & cross-stars
                {
                    float hSpan = max(4.0, h - 5.0);
                    float t = (y - 3.0) / hSpan;
                    float c = floor(0.46 * r * (2.0 * saturate(t) - 1.0) + 0.5);
                    float openW = smoothstep(0.0, 0.25, v) * (1.0 - 0.35 * w1);
                    float dOpen = floor(0.24 * r * 4.0 * saturate(t) * (1.0 - saturate(t)) * openW + 0.5);

                    if (F < 0.5) // Back: diagonal obsidian rift + crimson/gold lips
                    {
                        if (t < 0.0 || t > 1.0) return 0;
                        if (p < t0)
                        {
                            if (t > u) return 0;
                            if (abs(x - c) < 0.5)
                                return (u - t) < 0.18 ? 5 : 3;
                            return 0;
                        }
                        if (p >= crownAt)
                        {
                            if (t < w2) return 0;
                            float dClose = floor(0.18 * r * 4.0 * t * (1.0 - t) * (1.0 - w2) + 0.5);
                            if (abs(t - w2) < 0.08 && abs(x - c) <= dClose + 1.0)
                                return 5;
                            if (abs(x - c) <= dClose + 0.2)
                                return abs(x - c) >= dClose - 0.5 ? 3 : 1;
                            return 0;
                        }
                        float d = max(1.0, dOpen);
                        if (abs(x - c) <= d + 0.2)
                        {
                            if (x - c >= d - 0.5)
                                return (t > 0.28 && t < 0.72) ? 4 : 3;
                            if (c - x >= d - 0.5)
                                return 3;
                            return 1; // Obsidian void core
                        }
                        return 0;
                    }
                    else // Front: 2 tight opposing curved blade-arcs + attached 5x5 (7x7 Boss) cross-stars at tips
                    {
                        if (p < t0 || p >= crownAt) return 0;
                        float shrink = 1.0 - w1;
                        float arm = big > 0.5 ? 3.0 : 2.0;

                        // Arc 1 (lower-left, s = -1, t in [0.12, 0.48])
                        float a1 = saturate((p - t0) / max(0.01, (t1 - t0) * 0.65));
                        if (a1 > 0.05)
                        {
                            float tipT1 = lerp(0.12, 0.48, a1);
                            float tipY1 = floor(3.0 + tipT1 * hSpan + 0.5);
                            float tipC1 = floor(0.46 * r * (2.0 * tipT1 - 1.0) + 0.5);
                            float tipD1 = max(1.0, floor(0.24 * r * 4.0 * tipT1 * (1.0 - tipT1) * openW + 0.5));
                            float tipOff1 = floor(0.22 * r * 4.0 * a1 * (1.0 - a1) * shrink + 0.5);
                            float tipX1 = tipC1 - (tipD1 + 1.0 + tipOff1);
                            if (w1 < 0.65)
                            {
                                float dx1 = abs(x - tipX1), dy1 = abs(y - tipY1);
                                if ((dx1 < 0.5 && dy1 <= arm) || (dy1 < 0.5 && dx1 <= arm))
                                    return (dx1 + dy1 < 0.5) ? 5 : 4;
                            }
                            if (t >= 0.12 && t <= tipT1)
                            {
                                float j1 = (t - 0.12) / 0.36;
                                float off1 = floor(0.22 * r * 4.0 * j1 * (1.0 - j1) * shrink + 0.5);
                                float xB1 = c - (max(1.0, dOpen) + 1.0 + off1);
                                if (abs(x - xB1) < 0.5)
                                    return (a1 - j1 < 0.22) ? 5 : 4;
                                if (abs(x - (xB1 + 1.0)) < 0.5)
                                    return big > 0.5 ? 4 : 2;
                            }
                        }

                        // Arc 2 (upper-right, s = +1, t in [0.44, 0.80])
                        float a2 = saturate((p - (t0 + (t1 - t0) * 0.32)) / max(0.01, (t1 - t0) * 0.72));
                        if (a2 > 0.05)
                        {
                            float tipT2 = lerp(0.44, 0.80, a2);
                            float tipY2 = floor(3.0 + tipT2 * hSpan + 0.5);
                            float tipC2 = floor(0.46 * r * (2.0 * tipT2 - 1.0) + 0.5);
                            float tipD2 = max(1.0, floor(0.24 * r * 4.0 * tipT2 * (1.0 - tipT2) * openW + 0.5));
                            float tipOff2 = floor(0.22 * r * 4.0 * a2 * (1.0 - a2) * shrink + 0.5);
                            float tipX2 = tipC2 + (tipD2 + 1.0 + tipOff2);
                            if (w1 < 0.75)
                            {
                                float dx2 = abs(x - tipX2), dy2 = abs(y - tipY2);
                                if ((dx2 < 0.5 && dy2 <= arm) || (dy2 < 0.5 && dx2 <= arm))
                                    return (dx2 + dy2 < 0.5) ? 5 : 4;
                            }
                            if (t >= 0.44 && t <= tipT2)
                            {
                                float j2 = (t - 0.44) / 0.36;
                                float off2 = floor(0.22 * r * 4.0 * j2 * (1.0 - j2) * shrink + 0.5);
                                float xB2 = c + (max(1.0, dOpen) + 1.0 + off2);
                                if (abs(x - xB2) < 0.5)
                                    return (a2 - j2 < 0.22) ? 5 : 4;
                                if (abs(x - (xB2 - 1.0)) < 0.5)
                                    return big > 0.5 ? 4 : 2;
                            }
                        }
                        return 0;
                    }
                }
                else if (style == 3) // BloodFlame: sculpted 3-tongue pixel flame plume + attached diamond sparks
                {
                    float hMul = p < t0 ? (0.28 * u) : (p <= t1 ? (0.28 + 0.72 * v) : max(0.0, 1.0 - w));
                    float mainH = floor((h - 2.0) * hMul + 0.5);
                    if (mainH < 2.0 || y < 2.0) return 0;

                    if (F < 0.5) // Back: continuous 3-tongue flame silhouette union
                    {
                        float bestDepth = -10.0;
                        // Tongue 0: left (-0.42r, 0.34r, 0.64)
                        float h0 = max(2.0, floor(mainH * 0.64 + 0.5));
                        float tL = (y - 2.0) / h0;
                        if (tL >= 0.0 && tL <= 1.0)
                        {
                            float cx0 = floor(-0.42 * r + 0.12 * r * tL * EntryTriWave(tL - 2.0 * v + 0.17) + 0.5);
                            float bw0 = floor(0.34 * r * (1.0 - tL * tL) + 0.5);
                            bestDepth = max(bestDepth, bw0 - abs(x - cx0));
                        }
                        // Tongue 1: center (0, 0.45r, 1.0)
                        float tM = (y - 2.0) / mainH;
                        if (tM >= 0.0 && tM <= 1.0)
                        {
                            float cx1 = floor(0.12 * r * tM * EntryTriWave(tM - 2.0 * v) + 0.5);
                            float bw1 = floor(0.45 * r * (1.0 - tM * tM) + 0.5);
                            bestDepth = max(bestDepth, bw1 - abs(x - cx1));
                        }
                        // Tongue 2: right (+0.42r, 0.33r, 0.78)
                        float h2 = max(2.0, floor(mainH * 0.78 + 0.5));
                        float tR = (y - 2.0) / h2;
                        if (tR >= 0.0 && tR <= 1.0)
                        {
                            float cx2 = floor(0.42 * r + 0.12 * r * tR * EntryTriWave(tR - 2.0 * v + 0.43) + 0.5);
                            float bw2 = floor(0.33 * r * (1.0 - tR * tR) + 0.5);
                            bestDepth = max(bestDepth, bw2 - abs(x - cx2));
                        }

                        if (bestDepth < -0.1) return 0;

                        // Boss obsidian negative-space inner flame sigil
                        if (big > 0.5 && tM > 0.20 && tM < 0.46 && bestDepth >= 3.0 && abs(x) <= 1.0)
                            return 1;

                        if (bestDepth >= 2.8 && tM <= 0.46)
                            return (y <= 5.0 && bestDepth >= 3.5) ? 5 : 4;
                        if (bestDepth >= 1.5)
                            return 3;
                        return 2;
                    }
                    else // Front: lower 28% narrow molten core + 2 attached diamond sparks at 78% of side tongues
                    {
                        float fH = max(2.0, floor(mainH * 0.28 + 0.5));
                        float tf = (y - 2.0) / fH;
                        if (tf >= 0.0 && tf <= 1.0)
                        {
                            float cxF = floor(0.08 * r * tf * EntryTriWave(tf - 2.0 * v) + 0.5);
                            float bwF = floor(0.18 * r * (1.0 - tf * tf) + 0.5);
                            if (abs(x - cxF) <= bwF + 0.1)
                                return (y <= 4.0 || abs(x - cxF) < 0.5) ? 5 : 4;
                        }

                        // Attached side-tongue diamond sparks (never detach from tongue centerlines)
                        if (p >= t0 && w < 0.78)
                        {
                            float yL = floor(2.0 + 0.78 * mainH * 0.64 + 0.5);
                            float cxL = floor(-0.42 * r + 0.12 * r * 0.78 * EntryTriWave(0.78 - 2.0 * v + 0.17) + 0.5);
                            float dL = abs(x - cxL) + abs(y - yL);

                            float yR = floor(2.0 + 0.78 * mainH * 0.78 + 0.5);
                            float cxR = floor(0.42 * r + 0.12 * r * 0.78 * EntryTriWave(0.78 - 2.0 * v + 0.43) + 0.5);
                            float dR = abs(x - cxR) + abs(y - yR);

                            float dm = min(dL, dR);
                            if (big > 0.5)
                            {
                                if (dm < 0.5) return 5;
                                if (abs(dm - 3.0) < 0.5) return 4;
                            }
                            else
                            {
                                if (dm <= 2.1) return dm < 0.5 ? 5 : 4;
                            }
                        }
                        return 0;
                    }
                }
                else // Style 4: MatrixScan: 4 corner L-brackets + 1 precision horizontal molten-gold scan blade
                {
                    float rx = p < t0 ? floor(lerp(0.62 * r, r, u) + 0.5) : r;
                    float fullArm = clamp(floor(0.32 * r + 0.5), 4.0, 8.0);
                    float armL = p < t0 ? max(2.0, floor(fullArm * u + 0.5))
                               : (p > crownAt ? floor(fullArm * (1.0 - w2) + 0.5) : fullArm);
                    float yBot = 2.0;
                    float yTop = h - 1.0;

                    if (F < 0.5) // Back: 4 crisp L-bracket corner locks (zero full box, zero grid clutter)
                    {
                        if (armL < 1.0) return 0;
                        float ax = abs(x);
                        bool onH = (ax >= rx - armL && ax <= rx + 0.2) && ((y >= yBot && y <= yBot + 1.2) || (y >= yTop - 1.2 && y <= yTop));
                        bool onV = (ax >= rx - 1.2 && ax <= rx + 0.2) && ((y >= yBot && y <= yBot + armL) || (y >= yTop - armL && y <= yTop));
                        if (onH || onV)
                        {
                            bool goldTick = (abs(ax - (rx - 1.0)) < 0.5 && (abs(y - (yBot + 1.0)) < 0.5 || abs(y - (yTop - 1.0)) < 0.5));
                            if (goldTick) return 4;
                            bool outerEdge = (abs(ax - rx) < 0.5 || abs(y - yBot) < 0.5 || abs(y - yTop) < 0.5);
                            return outerEdge ? 3 : 2;
                        }
                        // Boss secondary inner short L-brackets inset 3px
                        if (big > 0.5 && armL >= 3.0 && rx >= 8.0)
                        {
                            float rx2 = rx - 3.0;
                            float a2 = min(3.0, armL - 1.0);
                            float yB2 = yBot + 3.0;
                            float yT2 = yTop - 3.0;
                            bool inH2 = (ax >= rx2 - a2 && ax <= rx2 + 0.2) && (abs(y - yB2) < 0.5 || abs(y - yT2) < 0.5);
                            bool inV2 = (abs(ax - rx2) < 0.5) && ((y >= yB2 && y <= yB2 + a2) || (y >= yT2 - a2 && y <= yT2));
                            if (inH2 || inV2) return 4;
                        }
                        return 0;
                    }
                    else // Front: 1 razor horizontal scan blade + 2x3 mechanical lock heads + central gold core
                    {
                        if (p < t0 * 0.45) return 0;
                        float yScan = clamp(Y, yBot, yTop);
                        float span = max(0.0, floor((r - 2.0) * (p > crownAt ? (1.0 - w2) : 1.0) + 0.5));
                        if (span < 1.0) return 0;
                        float ax = abs(x);
                        float coreHalf = big > 0.5 ? 2.5 : 1.5;

                        // Mechanical 2x3 lock heads at both tips
                        if (abs(ax - span) <= 1.1 && abs(y - yScan) <= 1.1)
                            return (abs(ax - span) < 0.5 && abs(y - yScan) < 0.5) ? 5 : 3;

                        // 1px bright gold-crimson scan blade + 1px dark crimson underside
                        if (ax <= span)
                        {
                            if (abs(y - yScan) < 0.5)
                                return ax <= coreHalf ? 5 : 4;
                            if (abs(y - (yScan - 1.0)) < 0.5)
                                return 2;
                        }
                        return 0;
                    }
                }
            }

            Varyings GatherVertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                if (_EntryGridState.x > .5)
                {
                    float4 S = _EntryGridState;
                    float4 T = _EntryGridTiming;
                    float p = S.y;
                    float F = input.piece.w;
                    float zBackRel = _GridFx.x;
                    float zFrontRel = _GridFx.y;
                    float a = _GridFx.z;
                    float R = _GridFx.w;
                    float H = max(16.0, _GatherSpriteRect.y);
                    float k = max(2.0, _GatherSpriteRect.z);
                    float endAt = T.y + T.z + T.w;
                    int style = clamp((int)round(_GridStyle), 1, 5);

                    output.positionCS = float4(0, 0, 0, 1);
                    if (p >= endAt || R < 4.0) return output;

                    // Tight per-layer art-pixel bounding box to minimize fragment overdraw.
                    float xMin = a - R - 2.0;
                    float xMax = a + R + 2.0;
                    float yMin = 0.0;
                    float yMax = H + 1.0;

                    if (F > 0.5)
                    {
                        if (style == 1 || style == 5)
                        {
                            // Keep full height during Stage 1 telegraph + ignition, then tighten strictly to feet (y <= 11).
                            if (p > T.x + 0.16)
                                yMax = min(yMax, 11.0);
                        }
                        else if (style == 2)
                        {
                            if (p < T.x || p >= T.y + T.z) return output;
                        }
                        else if (style == 4)
                        {
                            if (p < T.x * 0.45) return output;
                            float yScan = clamp(EntryScanLineY(p, T, H - 2.0), 2.0, H - 3.0);
                            yMin = max(0.0, yScan - 3.0);
                            yMax = min(H + 1.0, yScan + 3.0);
                        }
                    }

                    float2 artPos = lerp(float2(xMin, yMin), float2(xMax, yMax), input.corner);
                    float2 q = artPos / k;
                    float3 worldP = TransformObjectToWorld(float3(q.x, q.y, 0.0));

                    // Ray-aligned perspective/ortho depth projection so Back & Front register pixel-for-pixel on screen.
                    float3 camFwd = -UNITY_MATRIX_V[2].xyz;
                    float camSign = camFwd.z >= 0.0 ? 1.0 : -1.0;
                    float3 ray = (unity_OrthoParams.w > 0.5) ? camFwd : (worldP - _WorldSpaceCameraPos);
                    if (abs(ray.z) < 0.001) return output;

                    float zTarget = (F > 0.5 ? zFrontRel : zBackRel) * camSign;
                    float3 shiftedWorld = worldP + ray * (zTarget / ray.z);
                    float3 viewPos = TransformWorldToView(shiftedWorld);
                    if (-viewPos.z <= _ProjectionParams.y + 0.005)
                        shiftedWorld = worldP;

                    output.positionCS = TransformWorldToHClip(shiftedWorld);
                    output.bodyPos = artPos;
                    output.corner = input.corner;
                    output.tech = float4((float)style, F, a, R);
                    output.gather = float3(H - 2.0, step(0.5, _GridBoss), p);
                    return output;
                }

                bool slashRift = _GatherChunks > .5 && _ReconstructStyle > .5 && _ReconstructStyle < 1.5 && _EntryMode > .5;
                if (slashRift)
                {
                    float cullEnd = max(.65, _PeelEnd + .04);
                    if (_GatherProgress <= .004 || _GatherProgress >= cullEnd)
                    {
                        output.positionCS = float4(0, 0, 0, 1);
                        return output;
                    }
                }
                else if ((_GatherChunks <= .5 && _Fade <= 0) ||
                    (_GatherChunks > .5 && _ReconstructStyle > .5 &&
                     (_GatherProgress <= input.tech.y || _GatherProgress >= input.tech.x + (_FlowCraft > .5 ? .028 : .010))))
                {
                    output.positionCS = float4(0, 0, 0, 1);
                    return output;
                }

                float3 position = input.positionOS;
                output.gather = 0;
                output.tech = input.tech;
                output.corner = input.corner;
                output.bodyPos = 0;

                if (_GatherChunks > .5)
                {
                    if (slashRift)
                    {
                        float4 rect = (_GatherBodyRect.z > _GatherBodyRect.x && _GatherBodyRect.w > _GatherBodyRect.y)
                            ? _GatherBodyRect : _GatherSpriteRect;
                        float2 bodySize = max(rect.zw - rect.xy, float2(.001, .001));
                        float2 bp = saturate((input.piece.xy - rect.xy) / bodySize);
                        float unit = max(.0001, _GatherPixelUnit);
                        float seed = input.piece.w;
                        float secondary = input.tech.z;
                        float2 rawChip = position.xy - input.piece.xy;
                        float p = saturate(_GatherProgress);

                        float gatherEnd = clamp(_GatherEnd, .15, .65);
                        float clusterHash = EntryHash21(floor(bp * 8.0) + float2(1.7, 3.1));
                        float launch = lerp(0.0, gatherEnd * .24, seed * .55 + clusterHash * .45);
                        if (p <= launch)
                        {
                            output.positionCS = float4(0, 0, 0, 1);
                            return output;
                        }
                        float arrive = lerp(gatherEnd * .76, gatherEnd, secondary * .45 + clusterHash * .55);
                        float rawT = saturate((p - launch) / max(.06, arrive - launch));
                        float travel = lerp(rawT * sqrt(rawT), rawT * rawT, .45);

                        float2 chip = rawChip;
                        float2 offset = 0;
                        if (travel < .999)
                        {
                            float reach = min(bodySize.y * max(.35, _GatherSpread),
                                max(.6, _GatherMaxWorldSpread) / max(.0001, _GatherWorldScale));
                            float clusterAngle = EntryHash21(floor(bp * 6.0) + float2(9.1, 2.3)) * 6.2831853;
                            float angle = lerp(frac(seed * 17.13 + secondary * 7.31) * 6.2831853, clusterAngle, .42);
                            float tier = frac(seed * 11.71 + secondary * 3.17);
                            float isOuter = step(.42, tier);
                            float outerMax = max(.75, _ShardOuterRadius);
                            float outerRadius = lerp(.62, outerMax, frac(seed * 31.71 + clusterHash * .65));
                            float2 center = (rect.xy + rect.zw) * .5;
                            float sine, cosine;
                            sincos(angle, sine, cosine);
                            float2 tangent = float2(-sine, cosine);
                            float2 innerStart = lerp(center, input.piece.xy, .70) + reach * float2(cosine * .48, sine * .30 + .06);
                            float2 outerStart = center + reach * float2(cosine * outerRadius * 1.18, sine * outerRadius * .56 + .10);
                            float2 start = lerp(innerStart, outerStart, isOuter) - input.piece.xy;
                            float swirlSign = clusterHash < .5 ? -1.0 : 1.0;
                            float2 bend = start * .38 + tangent * reach * lerp(.06, .16, secondary) * swirlSign;
                            float remaining = 1.0 - travel;
                            offset = remaining * remaining * start + 2.0 * remaining * travel * bend;

                            float2 velocity = 2.0 * remaining * (bend - start) - 2.0 * travel * bend;
                            float2 dir = velocity * rsqrt(max(dot(velocity, velocity), .00001));
                            float midFlight = sin(rawT * 3.14159265);
                            float prominent = step(.60, frac(seed * 37.17 + clusterHash));
                            float streakMax = max(2.2, _ShardStreakMax);
                            float longAxis = lerp(1.0, lerp(2.1, streakMax, secondary), prominent * (.35 + .65 * midFlight));
                            float crossAxis = lerp(.68, lerp(.90, 1.12, seed), prominent);
                            float2 shaped = rawChip * lerp(float2(longAxis, crossAxis), float2(1.0, 1.0), smoothstep(.72, 1.0, travel));
                            chip = dir * shaped.x + float2(-dir.y, dir.x) * shaped.y;
                        }

                        // Beat 2: spatial horizontal glitch-slash tearing
                        float bandCount = max(4.0, floor(_GlitchBands + .5));
                        float bandId = min(bandCount - 1.0, floor(bp.y * bandCount));
                        float tick = floor(p * max(8.0, _GlitchSteps));
                        float bandHash = EntryHash21(float2(bandId, 1.9));
                        float tickHash = EntryHash21(float2(bandId * 3.7 + tick, 8.3));
                        float glitchStart = max(.05, gatherEnd - .015);
                        float glitchEnd = max(glitchStart + .08, _GlitchEnd);
                        float glitchAmp = smoothstep(glitchStart, glitchStart + .045, p)
                            * (1.0 - smoothstep(glitchEnd - .09, glitchEnd, p));
                        float jumpU = saturate((tickHash - .34) / .66);
                        float bandJump = step(.34, tickHash) * (bandHash < .5 ? -1.0 : 1.0)
                            * lerp(4.0, max(5.0, _GlitchMaxPixels), jumpU * (2.0 - jumpU)) * unit * glitchAmp;

                        offset.x += bandJump;
                        offset = floor(offset / unit + .5) * unit;
                        float2 basePos = input.piece.xy + offset;
                        if (travel < .999)
                            basePos.y = max(basePos.y, rect.y + unit * .25);

                        position.xy = basePos + chip;
                        output.bodyPos = bp;
                        output.gather = float3(travel, launch, glitchAmp);
                        output.color = _GatherTint * _Color;
                    }
                    else if (_ReconstructStyle > .5)
                    {
                        float arrival = input.tech.x, launch = input.tech.y;
                        float rawTravel = saturate((_GatherProgress - launch) / max(.05, arrival - launch));
                        float travel = _FlowCraft > .5
                            ? lerp(rawTravel * rawTravel, smoothstep(0, 1, rawTravel), .30)
                            : smoothstep(0, 1, rawTravel);
                        float height = _GatherSpriteRect.w - _GatherSpriteRect.y;
                        float reach = min(height * max(.1, _GatherSpread), max(.5, _GatherMaxWorldSpread) / max(.0001, _GatherWorldScale));
                        float seed = input.piece.w, secondary = input.tech.z;
                        float side = secondary < .5 ? -1.0 : 1.0;
                        float unit = max(.0001, _GatherPixelUnit);
                        float2 chip = (position.xy - input.piece.xy) * lerp(max(.4, _GatherPacketScale), 1, travel);
                        float2 offset;
                        if (_ReconstructStyle < 1.5)
                        {
                            if (_FlowGather > .5 && _FlowCraft > .5)
                            {
                                float2 C = input.piece.xy;
                                float t = travel;
                                float r = frac(seed * 31.71 + secondary);
                                float w = frac(seed * 23.17 + secondary * 3.71);
                                float ang = frac(seed * 17.13 + secondary * 7.31) * 6.2831853;
                                float sn, cs;
                                sincos(ang, sn, cs);
                                float outerThreshold = 1.0 - saturate(_FlowTiming.w);
                                float outer = step(outerThreshold, frac(seed * 11.71 + secondary));
                                float radius = lerp(lerp(.16, .39, r), lerp(.68, 1.00, r), outer);
                                float2 D = reach * radius * float2(cs, sn * .58);
                                float low = min(0.0, _GatherSpriteRect.y + .5 * unit - C.y);
                                D.y = low + abs(D.y - low);
                                float hand = 2.0 * step(.5, w) - 1.0;
                                float2 B = .40 * D + hand * float2(-D.y, D.x) * lerp(.20, .38, outer);
                                B.y = max(low, B.y);
                                float u = 1.0 - t;
                                offset = u * u * D + 2.0 * u * t * B;

                                float k = frac(seed * 37.17 + secondary);
                                float2 size = float2(1.0 + step(.64, k), 1.0 + step(.92, k));
                                float cLen = length(input.corner - .5);
                                float tile = cLen > .001 ? length(position.xy - C) / cLen : unit;
                                float shardUnit = max(unit, tile * .5) * max(.4, _GatherPacketScale);
                                chip = (input.corner - .5) * size * shardUnit;
                            }
                            else if (_FlowGather > .5)
                            {
                                float angle = frac(seed * 17.13 + secondary * 7.31) * 6.2831853;
                                float radius = lerp(.56, 1.12, frac(seed * 31.71 + secondary));
                                float2 center = (_GatherSpriteRect.xy + _GatherSpriteRect.zw) * .5;
                                float sine, cosine;
                                sincos(angle, sine, cosine);
                                float2 tangent = float2(-sine, cosine);
                                float outer = step(.88, frac(seed * 11.71 + secondary));
                                float2 nearby = lerp(center, input.piece.xy, .88) + reach * float2(cosine, sine * .62) * .13;
                                float2 distant = center + reach * float2(cosine * radius, sine * radius * .48 + .06) * .62;
                                float2 start = lerp(nearby, distant, outer) - input.piece.xy;
                                float2 bend = start * .38 + tangent * reach * lerp(.035, .095, secondary);
                                float remaining = 1 - travel;
                                offset = remaining * remaining * start + 2 * remaining * travel * bend;
                                float2 velocity = 2 * remaining * (bend - start) - 2 * travel * bend;
                                float2 direction = velocity * rsqrt(max(dot(velocity, velocity), .00001));
                                float prominent = step(.50, frac(seed * 37.17 + secondary));
                                float longAxis = lerp(.90, lerp(1.8, 2.6, secondary), prominent);
                                float crossAxis = lerp(.62, lerp(.9, 1.2, seed), prominent);
                                float2 shaped = chip * float2(longAxis, crossAxis) * lerp(1, .82, travel);
                                chip = direction * shaped.x + float2(-direction.y, direction.x) * shaped.y;
                            }
                            else
                            {
                                offset = float2(side * reach * lerp(.08, .20, seed) * (1 - smoothstep(0, .72, travel)),
                                    (secondary - .5) * 6 * _GatherPixelUnit * (1 - smoothstep(.48, 1, travel)));
                                chip *= lerp(.72, 1, travel);
                            }
                        }
                        else
                        {
                            float angle = (secondary - .5) * 2.4 * (1 - travel);
                            float sn = sin(angle), cs = cos(angle);
                            chip = float2(chip.x * cs - chip.y * sn, chip.x * sn + chip.y * cs) * lerp(1.55, 1, travel);
                            float band = floor(input.tech.w * 7);
                            float glitch = (frac(sin(band * 17.13 + floor(_GatherProgress * 15)) * 143.7) - .5);
                            offset = float2(side * reach * .15 * (1 - travel) + glitch * reach * .06 * (1 - travel),
                                (secondary - .5) * reach * .18 * (1 - travel));
                        }
                        offset = floor(offset / unit + .5) * unit;
                        position.xy = input.piece.xy + chip + offset;
                        if (_FlowGather > .5 && _ReconstructStyle < 1.5)
                            position.y = max(input.piece.y + offset.y, _GatherSpriteRect.y + unit * .35) + chip.y;
                        output.color = _GatherTint * _Color;
                        output.gather = float3(travel, launch, seed);
                    }
                    else
                    {
                        float2 centerUv = input.uv + LocalUvOffset(input.piece.xy - input.positionOS.xy);
                        float2 contour = AlphaContour(input.piece.xy, centerUv, input.contour);
                        float depth = _GatherPixelUnit > 0 ? saturate(length(contour) / (8.0 * _GatherPixelUnit)) : input.flight.w;
                        float2 outward = dot(contour, contour) > .000001 ? normalize(contour)
                            : input.flight.xy * rsqrt(max(dot(input.flight.xy, input.flight.xy), .0001));
                        float spread = _GatherPixelUnit > 0 ? lerp(5.0, 12.0, input.piece.w) * _GatherPixelUnit : .3;
                        float2 origin = contour + outward * spread;
                        float launch = lerp(.015, .09, input.piece.w);
                        float approach = smoothstep(0, 1, saturate((_GatherProgress - launch) / .34));
                        float fillStart = lerp(.32, .48, depth);
                        float fill = smoothstep(0, 1, saturate((_GatherProgress - fillStart) / lerp(.35, .45, depth)));
                        float2 tangent = float2(-outward.y, outward.x);
                        float2 shape = lerp(float2(.73, 1), float2(1, .72), input.piece.w);
                        float2 size = lerp(input.piece.z * shape, float2(1, 1), smoothstep(.35, .98, fill));
                        position.xy = input.piece.xy + (position.xy - input.piece.xy) * size;
                        float2 offset = lerp(origin, contour, approach) * (1.0 - fill);
                        position.xy += offset + tangent * input.flight.z * (4.0 * approach * (1.0 - approach));
                        output.color = _GatherTint * _Color;
                        output.gather = float3(fill, launch, input.piece.w);
                    }
                }
                else
                {
                    if (_GatherBodyMesh > .5)
                        output.color = input.color * _Color;
                    else
                    {
                        #if UNITY_VERSION < 60070000
                        SetUpSpriteInstanceProperties();
                        #endif
                        position = UnityFlipSprite(position, unity_SpriteProps.xy);
                        output.color = input.color * _Color * unity_SpriteColor;
                    }
                }

                output.positionCS = TransformObjectToHClip(position);
                output.uv = input.uv;
                return output;
            }

            half4 GatherFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                if (_EntryGridState.x > .5)
                {
                    // 2-quad pure-GPU 48-PPU procedural pixel-art VFX overlay (zero texture samples, 8-neighbor 1px obsidian ink).
                    int style = clamp((int)round(input.tech.x), 1, 5);
                    float F = input.tech.y;
                    float a = input.tech.z;
                    float R = input.tech.w;
                    float r = max(5.0, R - 1.0);
                    float h = input.gather.x;
                    float big = input.gather.y;
                    float p = input.gather.z;
                    float4 T = _EntryGridTiming;

                    float2 i = floor(input.bodyPos);
                    float x = i.x - a;
                    float y = i.y;
                    if (abs(x) > R + 0.5 || y < -0.5 || y > h + 2.5)
                        discard;

                    int code = EvalEntryOverlayCode(style, x, y, F, p, T, r, h, big);
                    bool isInk = false;
                    if (code == 0)
                    {
                        // Exact 8-connected 1-art-px obsidian ink outline ONLY around grounded structural shapes (codes 1..5),
                        // keeping luminous energy orbs/sparks (codes 6..9) vividly glowing without dark-smudge blobs on bright grass.
                        int c0 = EvalEntryOverlayCode(style, x - 1.0, y, F, p, T, r, h, big);
                        int c1 = EvalEntryOverlayCode(style, x + 1.0, y, F, p, T, r, h, big);
                        int c2 = EvalEntryOverlayCode(style, x, y - 1.0, F, p, T, r, h, big);
                        int c3 = EvalEntryOverlayCode(style, x, y + 1.0, F, p, T, r, h, big);
                        int c4 = EvalEntryOverlayCode(style, x - 1.0, y - 1.0, F, p, T, r, h, big);
                        int c5 = EvalEntryOverlayCode(style, x + 1.0, y - 1.0, F, p, T, r, h, big);
                        int c6 = EvalEntryOverlayCode(style, x - 1.0, y + 1.0, F, p, T, r, h, big);
                        int c7 = EvalEntryOverlayCode(style, x + 1.0, y + 1.0, F, p, T, r, h, big);
                        bool nearSolid = (c0 >= 1 && c0 <= 5) || (c1 >= 1 && c1 <= 5)
                                      || (c2 >= 1 && c2 <= 5) || (c3 >= 1 && c3 <= 5)
                                      || (c4 >= 1 && c4 <= 5) || (c5 >= 1 && c5 <= 5)
                                      || (c6 >= 1 && c6 <= 5) || (c7 >= 1 && c7 <= 5);
                        if (!nearSolid) discard;
                        isInk = true;
                    }

                    half3 c;
                    if (isInk || code == 1)
                        c = _ShadowColor.rgb;
                    else if (code == 2 || code == 6)
                        c = _PrimaryColor.rgb;
                    else if (code == 3 || code == 7)
                        c = _EdgeColor.rgb;
                    else if (code == 4 || code == 8)
                        c = _AccentColor.rgb;
                    else
                        c = _FlashColor.rgb;

                    half mode = _PaletteApply > .5 ? (half)_VisualPaletteMode : 0.0h;
                    c = ZEVisualColor(c, mode, _VisualPaletteInk.rgb);
                    c.b = min(c.b, .0118h);

                    half alpha = isInk ? 0.94h : (code == 1 ? 0.96h : (code >= 8 ? 1.0h : (code == 6 ? 0.90h : saturate(_EdgeColor.a + 0.08h))));
                    return half4(c, alpha);
                }

                half4 sprite = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * input.color;

                if (_GatherChunks > .5)
                {
                    if (_ReconstructStyle > .5 && _ReconstructStyle < 1.5 && _EntryMode > .5)
                    {
                        clip(sprite.a - (1.0 / 255.0));

                        bool isOverlay = _EntryMode < 1.5;
                        float p = saturate(_GatherProgress);
                        float2 bp = input.bodyPos;
                        float travel = input.gather.x;
                        float launch = input.gather.y;
                        float glitchAmp = input.gather.z;

                        half paletteActive = _PaletteApply > .5 ? (half)_VisualPaletteMode : 0.0h;
                        half3 shadowCol = _ShadowColor.rgb;
                        half3 primaryCol = ZEVisualColor(_PrimaryColor.rgb, paletteActive, _VisualPaletteInk.rgb);
                        half3 accentCol = ZEVisualColor(_AccentColor.rgb, paletteActive, _VisualPaletteInk.rgb);
                        half3 flashCol = _FlashColor.rgb;

                        float bandCount = max(4.0, floor(_GlitchBands + .5));
                        float bandId = min(bandCount - 1.0, floor(bp.y * bandCount));
                        half alpha = sprite.a >= .85h ? 1.0h : sprite.a;

                        float glitchEnd = max(.35, _GlitchEnd);
                        float peelStart = max(glitchEnd, _PeelStart);
                        float peelEnd = max(peelStart + .05, _PeelEnd);

                        // Beat 3: deterministic finisher flash-cut sweep (zero random clumping)
                        if (p >= glitchEnd)
                        {
                            if (p >= peelEnd) clip(-1.0);
                            if (isOverlay && p <= peelStart) clip(-1.0);

                            float peelT = saturate((p - peelStart) / max(.05, peelEnd - peelStart));
                            float slot;
                            float slotCount;
                            if (_PeelPattern < .5)
                            {
                                // Coprime interleave spreads active cut bands cleanly across height.
                                float stride = (fmod(bandCount, 5.0) > .5) ? 5.0 : 7.0;
                                float k = bandId * stride;
                                slot = k - bandCount * floor(k / bandCount);
                                slotCount = bandCount;
                            }
                            else if (_PeelPattern < 1.5)
                            {
                                // Center-outward symmetric paired collapse.
                                slot = floor(abs(bandId - (bandCount - 1.0) * .5));
                                slotCount = ceil(bandCount * .5);
                            }
                            else
                            {
                                // Bottom-to-top deterministic sweep.
                                slot = bandId;
                                slotCount = bandCount;
                            }

                            float left = slot + 1.0 - peelT * slotCount;
                            if (left <= 0.0) clip(-1.0);

                            if (isOverlay)
                            {
                                // Mode 1 (OverlaySlashRift): real lit body is already live underneath;
                                // only render the active firing razor scan-cut streak.
                                if (left > 1.0) clip(-1.0);
                                float whiteThreshold = (_PeelPattern >= .5 && _PeelPattern < 1.5) ? .40 : .58;
                                half3 cutCol = lerp(accentCol, flashCol, (half)step(left, whiteThreshold));
                                return half4(cutCol, alpha * .92h);
                            }
                            else
                            {
                                // Mode 2 (OpaqueShellSlashRift): stylized obsidian/primary energy shell peeling off.
                                half3 shellCol = lerp(shadowCol, primaryCol, .35h);
                                if (p > peelStart)
                                {
                                    float whiteThreshold = (_PeelPattern >= .5 && _PeelPattern < 1.5) ? .36 : .62;
                                    shellCol = lerp(shellCol, accentCol, (half)step(left, 1.0));
                                    shellCol = lerp(shellCol, flashCol, (half)step(left, whiteThreshold));
                                }
                                return half4(shellCol, alpha);
                            }
                        }

                        // Beat 1: clustered pixel shards accelerating inward
                        if (travel < .995)
                        {
                            float fadeIn = smoothstep(launch, launch + .04, p);
                            float shardTone = EntryHash21(floor(bp * 12.0) + float2(input.tech.z * 5.7, 2.9));
                            float headHot = smoothstep(.70, .95, travel);
                            half3 packetCol = shardTone < .34
                                ? lerp(shadowCol, primaryCol, .42h)
                                : (shardTone < .91
                                    ? lerp(primaryCol, accentCol, (half)((shardTone - .34) / .57))
                                    : lerp(accentCol, flashCol, .72h));
                            packetCol = lerp(packetCol, flashCol, (half)(headHot * (.24 + .66 * step(.55, shardTone))));
                            half3 arriveTarget = isOverlay ? lerp(accentCol, flashCol, .85h) : lerp(shadowCol, primaryCol, .40h);
                            half3 col = lerp(packetCol, arriveTarget, (half)smoothstep(.88, .995, travel));
                            alpha *= (half)fadeIn;
                            clip(alpha - (1.0 / 255.0));
                            return half4(col, alpha);
                        }

                        // Beat 2: convergence HDR impact flash + horizontal spatial glitch-slash + optional X-slash
                        float flashPeak = clamp(_BodyRevealAt, .15, .75);
                        float slashX = .50 + (bp.y - .50) * _SlashTilt;
                        float distFromCut = abs(bp.x - slashX);

                        float impactQ = (p - flashPeak) * 25.0;
                        float slashQ = (p - (flashPeak + .010)) * 19.0;
                        float bodyFlash = exp(-impactQ * impactQ);
                        float slashFlash = exp(-slashQ * slashQ);

                        float crossStrength = saturate(_CrossSlashStrength);
                        float slashRedCore = step(distFromCut, .095 + .025 * crossStrength) * slashFlash;
                        float slashWhiteCore = step(distFromCut, .036 + .009 * crossStrength) * slashFlash;

                        float riftT = smoothstep(flashPeak, max(flashPeak + .12, glitchEnd - .03), p);
                        float slitHalf = riftT * .68;
                        float riftEnv = smoothstep(flashPeak - .015, flashPeak + .025, p) * (1.0 - smoothstep(glitchEnd - .10, glitchEnd - .01, p));
                        float lipBand = step(abs(distFromCut - slitHalf), .075) * riftEnv;
                        float hotLip = step(abs(distFromCut - slitHalf), .028) * riftEnv;

                        float tick = floor(p * max(8.0, _GlitchSteps));
                        float bFlash = EntryHash21(float2(bandId * 5.3 + tick, 2.7));
                        float isGlitchStripe = step(.58, bFlash) * glitchAmp;
                        half3 stripeCol = (p >= flashPeak + .025 && bFlash < .70) ? shadowCol : accentCol;

                        float crossRed = 0.0;
                        float crossWhite = 0.0;
                        if (crossStrength > .01 && p > flashPeak + .045 && p < glitchEnd)
                        {
                            float crossDist = abs(abs(bp.x - .50) - abs(bp.y - .50) * .56);
                            float crossQ = (p - _CrossSlashAt) * 25.0;
                            float crossPulse = exp(-crossQ * crossQ) * crossStrength;
                            crossRed = step(crossDist, .068) * crossPulse;
                            crossWhite = step(crossDist, .028) * crossPulse;
                        }

                        if (isOverlay)
                        {
                            // Mode 1 (OverlaySlashRift): zero fake unlit body color!
                            // Before _BodyRevealAt, keep silhouette locked in hot convergence energy;
                            // once the real lit body activates inside the pure flash peak, render ONLY VFX overlays.
                            float stripeCov = isGlitchStripe * .92;
                            float accentCov = saturate(bodyFlash * .85 + slashRedCore + lipBand + crossRed);
                            float flashCov = saturate(bodyFlash * .94 + slashWhiteCore + hotLip + crossWhite);
                            float overlayCov = saturate(max(stripeCov, max(accentCov, flashCov)));
                            if (p < _BodyRevealAt)
                            {
                                half3 preRevealCol = lerp(lerp(shadowCol, accentCol, .65h), flashCol, (half)saturate(bodyFlash * .88 + .22));
                                return half4(preRevealCol, alpha);
                            }
                            clip(overlayCov - .02);
                            half3 col = stripeCol;
                            col = lerp(col, accentCol, (half)accentCov);
                            col = lerp(col, flashCol, (half)flashCov);
                            return half4(col, alpha * (half)overlayCov);
                        }
                        else
                        {
                            // Mode 2 (OpaqueShellSlashRift): stylized obsidian/primary energy shell (no unlit albedo jump).
                            half3 col = lerp(lerp(shadowCol, primaryCol, .35h), stripeCol, (half)(isGlitchStripe * .90));
                            col = lerp(col, accentCol, (half)saturate(bodyFlash * .55 + slashRedCore + lipBand + crossRed));
                            col = lerp(col, flashCol, (half)saturate(bodyFlash * .82 + slashWhiteCore + hotLip + crossWhite));
                            return half4(col, alpha);
                        }
                    }
                    else if (_ReconstructStyle > .5)
                    {
                        half paletteActive = _PaletteApply > .5 ? (half)_VisualPaletteMode : 0.0h;
                        if (_FlowGather > .5 && _ReconstructStyle < 1.5 && _FlowCraft > .5)
                        {
                            float a = input.tech.x;
                            float l = input.tech.y;
                            float p = _GatherProgress;
                            float k = frac(input.gather.z * 37.17 + input.tech.z);
                            float2 size = float2(1.0 + step(.64, k), 1.0 + step(.92, k));
                            float2 ij = min(floor(saturate(input.corner) * size), size - 1.0);
                            float shape = 1.0 - (1.0 - ij.x) * ij.y;
                            float ink = (size.x - 1.0) * (1.0 - ij.x) * (1.0 - ij.y);

                            float h = frac(input.gather.z * 19.73 + input.tech.z * 13.17);
                            half3 c = lerp(_PrimaryColor.rgb, _EdgeColor.rgb, (half)step(.22, h));
                            c = lerp(c, _AccentColor.rgb, (half)step(.80, h));

                            float crest = smoothstep(a - .076, a - .024, p)
                                        * (1.0 - smoothstep(a - .014, a + .018, p));
                            float hot = crest * step(.84, h);

                            c = lerp(c, _FlashColor.rgb, (half)hot);
                            c = lerp(c, _ShadowColor.rgb, (half)ink);

                            float fadeIn = smoothstep(l, l + .032, p);
                            float handoff = 1.0 - smoothstep(a - .012, a + .025, p);

                            sprite.a = saturate(sprite.a * 1.4h) * (half)(shape * fadeIn * handoff) * _EdgeColor.a;
                            sprite.rgb = ZEVisualColor(c, paletteActive, _VisualPaletteInk.rgb);
                        }
                        else
                        {
                            float arrival = input.tech.x, launch = input.tech.y;
                            float fadeIn = smoothstep(launch, launch + .055, _GatherProgress);
                            float handoff = 1 - smoothstep(arrival - .045, arrival + .010, _GatherProgress);
                            float white = 1 - saturate(abs(_GatherProgress - (arrival - .025)) * 28);
                            sprite.a *= fadeIn * handoff;
                            if (_ReconstructStyle > 1.5)
                            {
                                float diagonal = (input.tech.z < .5 ? input.corner.x : 1 - input.corner.x) + input.corner.y;
                                sprite.a *= step(diagonal, lerp(1.05, 1.85, input.gather.x));
                            }
                            half3 edgeRgb = ZEVisualColor(_EdgeColor.rgb, paletteActive, _VisualPaletteInk.rgb);
                            sprite.rgb = lerp(edgeRgb * .85h, half3(1.35, 1.65, 1.9), white * .75);
                            if (_FlowGather > .5 && _ReconstructStyle < 1.5)
                            {
                                float prominent = step(.50, frac(input.gather.z * 37.17 + input.tech.z));
                                float2 corner = input.corner * 2 - 1;
                                float width = lerp(.10, .82, smoothstep(-1, .25, corner.x)) * (1 - smoothstep(.48, 1, corner.x));
                                float kite = smoothstep(-.07, .07, width - abs(corner.y));
                                float grain = smoothstep(-.05, .05, 1.25 - abs(corner.x) - abs(corner.y));
                                sprite.a *= lerp(grain * .58, kite * .88, prominent) * _EdgeColor.a;
                                float head = prominent * smoothstep(.05, .6, corner.x) * (1 - input.gather.x);
                                sprite.rgb = lerp(edgeRgb * .82h, half3(1.65, 1.45, 1.3), saturate(white * .65 + head * .28));
                            }
                        }
                    }
                    else
                    {
                        float fadeIn = smoothstep(max(0, input.gather.y - .025), input.gather.y + .08, _GatherProgress);
                        float settled = smoothstep(.65, .98, input.gather.x);
                        float focus = smoothstep(.80, .98, input.gather.z);
                        float spark = lerp(.86, 1.0, focus);
                        sprite.a *= fadeIn * lerp(spark, 1.0, settled) * (1.0 - smoothstep(.70, .94, _GatherProgress));
                        half paletteActive = _PaletteApply > .5 ? (half)_VisualPaletteMode : 0.0h;
                        half3 edgeRgb = ZEVisualColor(_EdgeColor.rgb, paletteActive, _VisualPaletteInk.rgb);
                        sprite.rgb = edgeRgb * lerp(.85, 1.45, focus);
                    }
                }
                else
                {
                    sprite.a *= smoothstep(0, 1, _Fade);
                }

                clip(sprite.a - (1.0 / 255.0));
                return sprite;
            }
            ENDHLSL
        }
    }
}
