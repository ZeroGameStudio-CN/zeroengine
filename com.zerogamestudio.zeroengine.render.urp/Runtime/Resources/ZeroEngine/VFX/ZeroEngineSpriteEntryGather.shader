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

            // Evaluates one faceted 48-PPU gothic Blood Crystal Shard (3x5 to 4x7 px, analytic 1-art-px obsidian ink border,
            // deep blood shadow facet + vivid scarlet lit facet + short stepped pixel afterimage) in O(1) single pass.
            int EvalBloodCrystal(
                float x,
                float y,
                float2 startP,
                float2 endP,
                float u,
                float uAppear,
                float uLaunch,
                float uArrive,
                float halfLen,
                float halfWid,
                float sideSign)
            {
                if (u < uAppear || u > uArrive) return 0;

                float appearT = saturate((u - uAppear) / max(0.01, uLaunch - uAppear));
                float moveT = saturate((u - uLaunch) / max(0.01, uArrive - uLaunch));
                float s = moveT * moveT; // Snappy gravity-like pull into central seal after brief mid-air poise

                // Slight inward arc bend so crystals sweep with dark-fantasy weight rather than robotic straight lines
                float2 delta = endP - startP;
                float2 midP = (startP + endP) * 0.5 + float2(sideSign * 1.5, 2.5);
                float inv = 1.0 - s;
                float2 cur = inv * inv * startP + 2.0 * inv * s * midP + s * s * endP;
                float2 cp = floor(cur + 0.5);

                // Tight early reject before crystal + stepped trail math
                if (abs(x - cp.x) > halfLen + 6.5 || abs(y - cp.y) > halfLen + 6.5) return 0;

                // Axis pointing straight along travel vector toward central seal
                float2 vel = 2.0 * inv * (midP - startP) + 2.0 * s * (endP - midP);
                float vLen = max(0.001, length(vel));
                float2 dir = vel / vLen;
                float2 perp = float2(-dir.y, dir.x);

                // Crisp discrete manifest pop during Beat 1 (0..uLaunch): grows from 45% -> 100% in 2 pixel steps
                float scale = moveT > 0.001 ? lerp(1.0, 0.88, s) : (appearT < 0.45 ? 0.55 : 1.0);
                float hl = max(1.8, halfLen * scale);
                float hw = max(1.1, halfWid * scale);

                float2 d = float2(x - cp.x, y - cp.y);
                float along = dot(d, dir);
                float across = dot(d, perp);
                float diamond = abs(along) / hl + abs(across) / hw;

                // Faceted gothic crystal interior (3-tier palette: deep blood #740A13 + vivid scarlet #F52518, zero yellow!)
                if (diamond <= 1.0)
                {
                    if (along >= hl * 0.42) return 4; // Razor scarlet-crimson leading point
                    if (across * sideSign > 0.12 || along >= hl * 0.10) return 3; // Lit scarlet glass facet
                    return 2; // Coagulated deep-blood shadow facet
                }

                // Analytic 1-art-px obsidian ink border (#10090C) — razor crisp in sunlit grass with 0 neighbor loops!
                float outer = abs(along) / (hl + 1.15) + abs(across) / (hw + 1.15);
                if (outer <= 1.0)
                    return 1;

                // Short stepped pixel afterimage strictly during inward pull (Beat 2)
                if (moveT > 0.10)
                {
                    float mt1 = max(0.0, moveT - 0.13);
                    float s1 = mt1 * mt1;
                    float inv1 = 1.0 - s1;
                    float2 t1 = floor(inv1 * inv1 * startP + 2.0 * inv1 * s1 * midP + s1 * s1 * endP + 0.5);
                    if (abs(x - t1.x) + abs(y - t1.y) <= 1.1)
                        return (abs(x - t1.x) + abs(y - t1.y) < 0.5) ? 3 : 1;

                    float mt2 = max(0.0, moveT - 0.24);
                    float s2 = mt2 * mt2;
                    float inv2 = 1.0 - s2;
                    float2 t2 = floor(inv2 * inv2 * startP + 2.0 * inv2 * s2 * midP + s2 * s2 * endP + 0.5);
                    if (abs(x - t2.x) < 0.5 && abs(y - t2.y) < 0.5)
                        return 2;
                }
                return 0;
            }

            // Evaluates single-pass Blood Crystal Seal telegraph (Style 1) and legacy Rising Sparks (Style 5)
            // ONCE per fragment — analytic obsidian ink on crystals avoids 8-neighbor FXC unroll bloat!
            int EvalEntryLuminousCode(int style, float x, float y, float F, float p, float4 T, float r, float h, float big, float rx)
            {
                float maxX = max(r, rx) + 5.0;
                if (abs(x) > maxX || y < 0.5 || y > h + 4.5)
                    return 0;

                float t0 = max(0.001, T.x);
                float t1 = max(t0 + 0.001, T.y);
                float t2 = max(0.001, T.z);
                float crownAt = t1 + t2;
                if (p >= crownAt) return 0;

                float u = saturate(p / t0);
                float v = saturate((p - t0) / (t1 - t0));
                float w1 = saturate((p - t1) / t2);
                float Y = EntryScanLineY(p, T, h);
                float bFull = max(2.0, floor(0.24 * r + 0.5));
                float bCur = p <= t1 ? bFull : max(1.0, floor(lerp(bFull, 1.0, w1) + 0.5));

                if (style == 1) // BloodCrystalSeal: body-size-adaptive gothic blood crystals -> vertical seal -> summon pillar + grid
                {
                    float bodyH = h + 2.0;
                    float topY = clamp(floor(0.62 * bodyH + 0.5), 10.0, big > 0.5 ? 84.0 : 48.0);
                    float ySeal = clamp(floor(0.24 * bodyH + 0.5), 9.0, big > 0.5 ? 24.0 : 14.0);
                    float pairs = clamp(floor(bodyH / 28.0 + 0.5), 1.0, big > 0.5 ? 3.0 : 2.0);
                    if (big > 0.5) pairs = max(pairs, 2.0);

                    if (F < 0.5) // Back: Beat 3 short pillar root linking seal to floor sigil before Stage 2 launch
                    {
                        if (p < t0 && u >= 0.72)
                        {
                            float rt = saturate((u - 0.72) / 0.28);
                            float rootTop = floor(lerp(5.0, ySeal + 2.0, rt) + 0.5);
                            float rootHalf = max(1.0, floor(bFull * lerp(0.55, 1.0, rt) + 0.5));
                            if (y >= 5.0 && y <= rootTop && abs(x) <= rootHalf + 1.1)
                            {
                                if (abs(x) <= rootHalf + 0.1)
                                {
                                    if (abs(x) < 0.5) return 4;
                                    return abs(x) >= rootHalf - 0.5 ? 3 : 2;
                                }
                                return 1; // Analytic 1px obsidian ink edge
                            }
                        }
                        return 0;
                    }
                    else // Front: Beat 1-2 body-sized blood crystals + Beat 3 gothic vertical seal + Beat 3->4 handoff lock
                    {
                        // Beats 1-2 (u = 0.00..0.84): body-size-adaptive faceted blood crystals converging to (0, ySeal)
                        if (p < t0 && u <= 0.86)
                        {
                            float2 sealP = float2(0.0, ySeal);
                            int best = 0;

                            // Pair 0 (always present; sole compact pair for small enemies like G1)
                            float y0 = pairs < 1.5 ? topY : clamp(floor(0.35 * bodyH + 0.5), 12.0, big > 0.5 ? 46.0 : 28.0);
                            float x0 = max(5.0, floor(rx * (pairs < 1.5 ? 0.96 : 0.92) + 0.5));
                            float hl0 = big > 0.5 ? 3.8 : 3.2;
                            float hw0 = big > 0.5 ? 1.9 : 1.55;
                            best = max(best, EvalBloodCrystal(x, y, float2(-x0, y0), sealP, u, 0.00, 0.24, 0.72, hl0, hw0, -1.0));
                            best = max(best, EvalBloodCrystal(x, y, float2( x0, y0), sealP, u, 0.00, 0.24, 0.72, hl0, hw0,  1.0));

                            // Pair 1 (tall enemies H1 & Bosses: high vertical pair clearly signaling stature above grass)
                            if (pairs >= 1.5)
                            {
                                float x1 = max(5.0, floor(rx * 0.78 + 0.5));
                                float hl1 = big > 0.5 ? 4.1 : 3.5;
                                float hw1 = big > 0.5 ? 2.0 : 1.65;
                                best = max(best, EvalBloodCrystal(x, y, float2(-x1, topY), sealP, u, 0.06, 0.30, 0.80, hl1, hw1, -1.0));
                                best = max(best, EvalBloodCrystal(x, y, float2( x1, topY), sealP, u, 0.06, 0.30, 0.80, hl1, hw1,  1.0));
                            }

                            // Pair 2 + Zenith Crown Shard (Boss tier / oversized bodies: grand 3-pair wide + tall array)
                            if (pairs >= 2.5)
                            {
                                float y2 = clamp(floor(0.49 * bodyH + 0.5), 24.0, 64.0);
                                float x2 = max(8.0, floor(rx * 1.00 + 0.5));
                                best = max(best, EvalBloodCrystal(x, y, float2(-x2, y2), sealP, u, 0.10, 0.34, 0.84, 3.6, 1.8, -1.0));
                                best = max(best, EvalBloodCrystal(x, y, float2( x2, y2), sealP, u, 0.10, 0.34, 0.84, 3.6, 1.8,  1.0));

                                float yTop = min(h - 1.0, topY + 10.0);
                                best = max(best, EvalBloodCrystal(x, y, float2(0.0, yTop), sealP, u, 0.08, 0.32, 0.82, 4.2, 1.9, 1.0));
                            }

                            if (best > 0) return best;
                        }

                        // Beat 3 -> 4 Lock (u >= 0.64 .. p <= t0 + 0.09): Gothic Vertical Blood Seal locking into place + crisp scarlet cross-slit
                        if (u >= 0.64 && p <= t0 + 0.09)
                        {
                            float lockIn = saturate((u - 0.64) / 0.36);
                            float fadeOut = p > t0 ? (1.0 - saturate((p - t0) / 0.09)) : 1.0;
                            float env = lockIn * fadeOut;
                            if (env > 0.15)
                            {
                                float sealHalfH = floor(clamp(0.18 * bodyH, 5.0, big > 0.5 ? 14.0 : 9.0) * (0.45 + 0.55 * lockIn) + 0.5);
                                float sealHalfW = floor((big > 0.5 ? 3.5 : 2.5) * (0.65 + 0.35 * env) + 0.5);
                                float dx = abs(x);
                                float dy = abs(y - ySeal);
                                float sd = dx / max(1.0, sealHalfW) + dy / max(2.0, sealHalfH);
                                if (sd <= 1.0)
                                {
                                    // Crisp gothic diamond seal: inner obsidian cleft + vivid scarlet core + blood body
                                    if (dx < 0.5 && dy <= sealHalfH * 0.65) return p >= t0 - 0.03 ? 5 : 4;
                                    if (sd >= 0.62) return 3;
                                    return 2;
                                }
                                // Analytic 1px obsidian ink outline around central blood seal
                                float sdOut = dx / (max(1.0, sealHalfW) + 1.15) + dy / (max(2.0, sealHalfH) + 1.15);
                                if (sdOut <= 1.0) return 1;

                                // Crisp horizontal blood-scarlet lock slit right at p ~= t0 (launches the bottom-to-top grid)
                                if (p >= t0 - 0.025 && p <= t0 + 0.065)
                                {
                                    float st = saturate((p - (t0 - 0.025)) / 0.09);
                                    float sEnv = sin(st * 3.14159265);
                                    float slitW = floor(clamp(0.55 * rx, 5.0, big > 0.5 ? 18.0 : 12.0) * sEnv + 0.5);
                                    if (sEnv > 0.25 && dy < 0.5 && dx <= slitW)
                                        return dx <= slitW * 0.45 ? 5 : 4;
                                    if (sEnv > 0.45 && abs(dy - 1.0) < 0.5 && dx <= slitW * 0.75)
                                        return 1;
                                }
                            }
                        }
                        return 0;
                    }
                }
                return 0;
            }

            // Evaluates discrete 48-PPU solid structural pixel-art palette code (0=empty, 1=shadow/void, 2=primary, 3=edge, 4=accent, 5=flash)
            // for the 8-neighbor 1-art-px obsidian ink outline pass (kept compact so FXC compiles in <0.4s).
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

                if (style == 1 || style == 5) // BloodCrystalSeal grounded structure (Floor Sigil snaps open at Beat 3 -> Stage 2 Pillar)
                {
                    // Floor blood sigil ignites cleanly at Beat 3 (u = 0.56..0.94) as the mid-air crystals lock into the central seal
                    float ringU = saturate((u - 0.54) / 0.38);
                    float closeScale = p > crownAt ? (1.0 - w2) : 1.0;
                    float ra = floor(r * closeScale + 0.5);
                    bool ringOpen = ringU > 0.02 && ra >= 3.0 && abs(x) <= floor(r * ringU + 0.5);
                    float dyR = y - 5.0;
                    float invRa = 1.0 / max(1.0, ra);
                    float invRi = 1.0 / max(1.0, ra - 2.2);
                    float eOut = (x * x) * (invRa * invRa) + (dyR * dyR) / (3.3 * 3.3);
                    float eIn = (x * x) * (invRi * invRi) + (dyR * dyR) / (1.85 * 1.85);
                    bool inRing = ringOpen && eOut <= 1.0 && eIn > 1.0;
                    bool lockFlash = (p >= t0 - 0.03 && p < t0 + 0.06);
                    float bFull = max(2.0, floor(0.24 * r + 0.5));
                    float bCur = p <= t1 ? bFull : max(1.0, floor(lerp(bFull, 1.0, w1) + 0.5));

                    if (F < 0.5) // Back: rear sigil + diamond runes + Stage 2 summon pillar
                    {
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
                            if (big > 0.5 && bFull + 4.5 <= r)
                            {
                                float subX = bFull + 3.5;
                                float subTop = floor(5.0 + 0.72 * (topY - 5.0) + 0.5);
                                float subHalf = p <= t1 ? 1.0 : (w1 < 0.5 ? 1.0 : 0.0);
                                if (y >= 5.0 && y <= subTop && abs(abs(x) - subX) <= subHalf + 0.2)
                                    return (subTop - y) < 1.5 ? 4 : (abs(abs(x) - subX) >= subHalf - 0.2 ? 3 : 2);
                            }
                        }

                        if (inRing && y >= 5.0)
                        {
                            if (abs(x) <= 1.0 || abs(abs(x) - ra) <= 1.0)
                                return lockFlash ? 5 : 4;
                            return 3;
                        }

                        if (ringOpen && p < crownAt + 0.06)
                        {
                            float dRad = max(2.0, floor(0.65 * ra + 0.5));
                            if (abs(x) <= dRad)
                            {
                                float dyD = floor(2.0 * (1.0 - abs(x) / dRad) + 0.5);
                                if (abs(abs(dyR) - dyD) < 0.5)
                                    return lockFlash ? 3 : 2;
                            }
                            if (big > 0.5)
                            {
                                float dIn = max(2.0, floor(0.38 * ra + 0.5));
                                if (abs(x) <= dIn)
                                {
                                    float dyI = floor(1.5 * (1.0 - abs(x) / dIn) + 0.5);
                                    if (abs(abs(dyR) - dyI) < 0.5)
                                        return lockFlash ? 5 : 4;
                                }
                            }
                        }
                        return 0;
                    }
                    else // Front: front sigil ring + central 3x3 scarlet diamond + side notches + closing pulse
                    {
                        if (ringOpen && abs(x) + abs(y - 2.0) <= 1.1)
                            return (abs(x) + abs(y - 2.0) < 0.5 || lockFlash) ? 5 : 4;

                        if (ringOpen && abs(abs(x) - floor(0.55 * ra + 0.5)) <= 1.0 && abs(y - 2.0) < 0.5)
                            return lockFlash ? 5 : 4;

                        if (inRing && y <= 5.0)
                            return (abs(abs(x) - ra) <= 1.0 || lockFlash) ? 4 : 3;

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
                    float rx = _GatherSpriteRect.w > 1.0 ? _GatherSpriteRect.w : R;
                    float endAt = T.y + T.z + T.w;
                    int style = clamp((int)round(_GridStyle), 1, 5);

                    output.positionCS = float4(0, 0, 0, 1);
                    if (p >= endAt || R < 4.0) return output;

                    // Expand horizontal envelope strictly during Stage 1 crystal convergence (for wide Bosses),
                    // then immediately snap back to tight grounded sigil bounds in Stage 2.
                    float xHalf = (style == 1 && p <= T.x + 0.09) ? (max(R, rx) + 5.0) : (R + 2.0);
                    float xMin = a - xHalf;
                    float xMax = a + xHalf;
                    float yMin = 0.0;
                    float yMax = H + 4.0;

                    if (F > 0.5)
                    {
                        if (style == 1 || style == 5)
                        {
                            // Keep full height strictly during Stage 1 blood crystals + seal lock, then tighten to feet (y <= 11).
                            if (p > T.x + 0.11)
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
                    float rx = _GatherSpriteRect.w > 1.0 ? _GatherSpriteRect.w : R;
                    float4 T = _EntryGridTiming;

                    float2 i = floor(input.bodyPos);
                    float x = i.x - a;
                    float y = i.y;
                    float maxEnvX = (style == 1 && p <= T.x + 0.09) ? (max(R, rx) + 5.0) : (R + 1.0);
                    if (abs(x) > maxEnvX || y < -0.5 || y > h + 4.5)
                        discard;

                    int code = (style == 1 || style == 5)
                        ? EvalEntryLuminousCode(style, x, y, F, p, T, r, h, big, rx)
                        : 0;
                    if (code == 0)
                        code = EvalEntryOverlayCode(style, x, y, F, p, T, r, h, big);
                    bool isInk = false;
                    if (code == 0)
                    {
                        // Exact 8-connected 1-art-px obsidian ink outline around compact solid shapes ONLY (fast FXC compile!).
                        int n = EvalEntryOverlayCode(style, x - 1.0, y, F, p, T, r, h, big)
                              + EvalEntryOverlayCode(style, x + 1.0, y, F, p, T, r, h, big)
                              + EvalEntryOverlayCode(style, x, y - 1.0, F, p, T, r, h, big)
                              + EvalEntryOverlayCode(style, x, y + 1.0, F, p, T, r, h, big)
                              + EvalEntryOverlayCode(style, x - 1.0, y - 1.0, F, p, T, r, h, big)
                              + EvalEntryOverlayCode(style, x + 1.0, y - 1.0, F, p, T, r, h, big)
                              + EvalEntryOverlayCode(style, x - 1.0, y + 1.0, F, p, T, r, h, big)
                              + EvalEntryOverlayCode(style, x + 1.0, y + 1.0, F, p, T, r, h, big);
                        if (n <= 0) discard;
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
