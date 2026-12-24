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
        [HideInInspector][PerRendererData] _EntryGridTiming ("Entry Grid Timing", Vector) = (0.16,0.68,0.14,0.12)
        [Toggle] _GridBoss ("Entry Grid Boss Tier", Float) = 0
        [Enum(PureBlood,0,RitualPillar,1,RiftSlash,2,BloodFlame,3,MatrixScan,4)] _GridStyle ("Entry Grid VFX Style", Float) = 1
        [Enum(Off,0,Balanced,1,BloodSurge,2,BloodVortex,3)] _GridCondense ("Entry Grid Blood Condense Tier", Float) = 0
        [Enum(Off,0,SoftSheen,1,RazorSweep,2,CombatSnapGlint,3)] _GridSettleFlash ("Settle Alert Flash", Float) = 0
        [Enum(Off,0,OpeningStar,1,BloodBurst,2,DualGlint,3)] _GridSparkle ("Entry Sparkle Particles", Float) = 0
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
                float _GridCondense;
                float _GridSettleFlash;
                float _GridSparkle;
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

            float RitualBandTop(float b, float rows, float k, float Hp, float h)
            {
                float row = ceil(b * rows * 0.125 - 0.5);
                return clamp(k * (row + 1.0) - 1.0, Hp, h);
            }

            float RitualPillarTopY(float p, float4 T, float rows, float k, float H, out bool pillarOff)
            {
                float t0 = max(0.001, T.x);
                float t1 = max(t0 + 0.001, T.y);
                float t2 = max(0.001, T.z);
                float h = max(14.0, H - 2.0);
                float Hp = clamp(floor(0.15 * H + 0.5), 8.0, min(12.0, h));
                pillarOff = (p < 0.46 * t0) || (p >= t1 + t2);
                if (pillarOff) return 5.0;
                if (p < t0)
                    return floor(lerp(5.0, Hp, saturate((p - 0.46 * t0) / (0.54 * t0))) + 0.5);
                if (p < t1)
                {
                    float z = 7.0 * saturate((p - t0) / (t1 - t0));
                    float b = min(6.0, floor(z));
                    return floor(lerp(RitualBandTop(b, rows, k, Hp, h), RitualBandTop(b + 1.0, rows, k, Hp, h), z - b) + 0.5);
                }
                return floor(lerp(RitualBandTop(7.0, rows, k, Hp, h), h, saturate((p - t1) / t2)) + 0.5);
            }

            bool ProjectEntryArtPos(float2 artPos, float k, float zTargetRel, out float4 clipPos)
            {
                float2 q = artPos / k;
                float3 worldP = TransformObjectToWorld(float3(q.x, q.y, 0.0));
                float3 camFwd = -UNITY_MATRIX_V[2].xyz;
                float camSign = camFwd.z >= 0.0 ? 1.0 : -1.0;
                float3 ray = (unity_OrthoParams.w > 0.5) ? camFwd : (worldP - _WorldSpaceCameraPos);
                if (abs(ray.z) < 0.001)
                {
                    clipPos = float4(0, 0, 0, 1);
                    return false;
                }

                float3 shiftedWorld = worldP + ray * ((zTargetRel * camSign) / ray.z);
                float3 viewPos = TransformWorldToView(shiftedWorld);
                if (-viewPos.z <= _ProjectionParams.y + 0.005)
                    shiftedWorld = worldP;
                clipPos = TransformWorldToHClip(shiftedWorld);
                return true;
            }

            // Evaluates discrete 48-PPU pixel-art palette code (0=empty, 1=shadow/void, 2=primary, 3=edge, 4=accent, 5=flash)
            // for each of the 4 zero-clutter procedural GPU entry styles.
            int EvalEntryOverlayCode(int style, float x, float y, float F, float p, float4 T, float r, float h, float big, float pillarTopY, bool pillarOff)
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

                if (style == 1) // RitualPillar: floor blood sigil + centered summon pillar
                {
                    float closeScale = p > crownAt ? (1.0 - w2) : 1.0;
                    float ra = floor(r * closeScale + 0.5);
                    bool ringOpen = ra >= 3.0 && abs(x) <= floor(r * u + 0.5);
                    float dyR = y - 5.0;
                    float invRa = 1.0 / max(1.0, ra);
                    float invRi = 1.0 / max(1.0, ra - 2.2);
                    float eOut = (x * x) * (invRa * invRa) + (dyR * dyR) / (3.3 * 3.3);
                    float eIn = (x * x) * (invRi * invRi) + (dyR * dyR) / (1.85 * 1.85);
                    bool inRing = ringOpen && eOut <= 1.0 && eIn > 1.0;

                    if (F < 0.5) // Back: rear ring half + inscribed diamond sigil + vertical blood pillar
                    {
                        // Monotonic vertical central summon pillar (no top drop at t0 handoff)
                        if (!pillarOff)
                        {
                            float topY = max(5.0, pillarTopY);
                            float bFull = max(2.0, floor(0.24 * r + 0.5));
                            float bCur = p <= t1 ? bFull : max(1.0, floor(lerp(bFull, 1.0, w1) + 0.5));
                            float dTop = topY - y;
                            float bRow = dTop < 3.0 ? max(0.0, bCur - (3.0 - max(0.0, floor(dTop)))) : bCur;
                            if (y >= 5.0 && y <= topY && abs(x) <= bRow + 0.2)
                            {
                                if (abs(x) < 0.5 && y >= 6.0 && y <= topY - 1.0)
                                    return dTop <= 1.5 ? 5 : 4;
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
                        }

                        if (inRing && y >= 5.0)
                            return (abs(x) <= 1.0 || abs(abs(x) - ra) <= 1.0) ? 4 : 3;

                        // Inscribed floor diamond sigil
                        if (ringOpen && p < crownAt + 0.06)
                        {
                            float dRad = max(2.0, floor(0.65 * ra + 0.5));
                            if (abs(x) <= dRad)
                            {
                                float dyD = floor(2.0 * (1.0 - abs(x) / dRad) + 0.5);
                                if (abs(abs(dyR) - dyD) < 0.5)
                                    return 2;
                            }
                            if (big > 0.5)
                            {
                                float dIn = max(2.0, floor(0.38 * ra + 0.5));
                                if (abs(x) <= dIn)
                                {
                                    float dyI = floor(1.5 * (1.0 - abs(x) / dIn) + 0.5);
                                    if (abs(abs(dyR) - dyI) < 0.5)
                                        return 4;
                                }
                            }
                        }
                        return 0;
                    }
                    else // Front: front ring half + 3x3 central gold diamond + carved notches (face/body stay open)
                    {
                        if (ringOpen && abs(x) + abs(y - 2.0) <= 1.1)
                            return (abs(x) + abs(y - 2.0) < 0.5) ? 5 : 4;

                        if (ringOpen && abs(abs(x) - floor(0.55 * ra + 0.5)) <= 1.0 && abs(y - 2.0) < 0.5)
                            return 4;

                        if (inRing && y <= 5.0)
                            return (abs(abs(x) - ra) <= 1.0) ? 4 : 3;

                        // Crisp ground shockwave pulse when pillar collapses (.76..0.92)
                        if (p >= crownAt - 0.05 && p < endAt - 0.02)
                        {
                            float st = saturate((p - (crownAt - 0.05)) / (endAt - crownAt + 0.03));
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

            float2 EvalBloodSwirlPoint(float2 p0, float2 p1, float u, float swirlAmp, float swirlSign, float minSafeX, float maxSafeX)
            {
                float2 delta = p1 - p0;
                float dist = max(1.0, length(delta));
                float2 perpDir = float2(-delta.y, delta.x) / dist;
                float ease = u * u * (0.40 + 0.60 * u);
                float2 pos = lerp(p0, p1, ease) + perpDir * (sin(3.14159265 * u) * swirlAmp * swirlSign);
                pos.x = clamp(pos.x, minSafeX, maxSafeX);
                pos.y = max(1.5, pos.y);
                return pos;
            }

            Varyings BuildCondenseVertex(Attributes input, Varyings output)
            {
                float4 S = _EntryGridState;
                float4 B = _EntryGridBounds;
                float4 T = _EntryGridTiming;
                float p = S.y;
                float zBackRel = _GridFx.x;
                float zFrontRel = _GridFx.y;
                float a = _GridFx.z;
                float R = _GridFx.w;
                float W = max(12.0, _GatherSpriteRect.x);
                float H = max(16.0, _GatherSpriteRect.y);
                float k = max(2.0, _GatherSpriteRect.z);
                float gatherR = _GatherSpriteRect.w > 1.0 ? _GatherSpriteRect.w : max(16.0, R * 1.6);
                float N = max(1.0, B.w);
                float big = step(0.5, _GridBoss);

                if (R < 5.0) return output;

                bool hasClamp = _GatherBodyRect.w > 0.5;
                float Rminus = hasClamp ? min(gatherR, max(0.0, _GatherBodyRect.x)) : gatherR;
                float Rplus = hasClamp ? min(gatherR, max(0.0, _GatherBodyRect.y)) : gatherR;
                float seed = hasClamp ? floor(_GatherBodyRect.z + 0.5) : 0.0;
                float v = fmod(seed, 2.0) < 1.0 ? 1.0 : -1.0;

                bool isBeat2 = input.piece.z > 0.5;
                bool isFrontLayer = input.piece.w > 2.5;
                float zRel = isFrontLayer ? zFrontRel : zBackRel;
                int condenseMode = clamp((int)round(_GridCondense), 1, 3);
                bool pureBloodStyle = _GridStyle < 0.5;
                float sizeT = saturate((H - 28.0) / 48.0);

                if (!isBeat2)
                {
                    float idx = input.piece.x;
                    float tier = input.piece.y; // 2 = Large teardrop (0..51), 1 = Mid drop (52..143), 0 = Fine blood spray (144..199)

                    // Continuous body-size scaling across dense blood swarm (200 quads max):
                    // Tier 1 (Balanced): ~96 normal / ~120 Boss.
                    // Tier 2 (BloodSurge) & Tier 3 (BloodVortex): small ~150..160, medium/large ~178..188, Boss 200 full dense cloud!
                    float localIdx = tier > 1.5 ? idx : (tier > 0.5 ? (idx - 52.0) : (idx - 144.0));
                    float tierCap = tier > 1.5 ? 52.0 : (tier > 0.5 ? 92.0 : 56.0);
                    float activeMax;
                    if (condenseMode <= 1)
                    {
                        float frac1 = big > 0.5 ? 0.60 : lerp(0.46, 0.56, sizeT);
                        activeMax = ceil(tierCap * frac1);
                    }
                    else
                    {
                        float fracCount = big > 0.5 ? 1.0 : lerp(condenseMode >= 3 ? 0.80 : 0.75, 0.94, sizeT);
                        activeMax = ceil(tierCap * fracCount);
                    }
                    if (localIdx >= activeMax) return output;

                    float h0 = frac(sin((idx + 1.0) * 12.9898 + seed * 78.233) * 43758.5453);
                    float h1 = frac(sin((idx + 1.0) * 39.3468 + seed * 11.135) * 24634.6345);
                    float h2 = frac(sin((idx + 1.0) * 73.1561 + seed * 52.719) * 19283.4712);
                    float h3 = frac(sin((idx + 1.0) * 91.7324 + seed * 29.417) * 31415.9265);

                    float side = (fmod(idx, 2.0) < 0.5 ? -1.0 : 1.0) * v;
                    float Rs = side < 0.0 ? Rminus : Rplus;
                    if (Rs < 2.0) return output;

                    // Stratified golden-ratio vertical coverage across the full silhouette (above grass tips -> crown).
                    float yFrac = frac((idx + 0.5) * 0.6180339887 + seed * 0.142857);

                    // Seamless 2-wave blood convergence: Wave A blooms immediately and slams into lower silhouette as grid ignites;
                    // Wave B synchronizes with ascending mid/upper silhouette bands so blood flows continuously straight into the pixel grid.
                    bool waveB = fmod(floor(idx * 0.5), 2.0) > 0.5;
                    float launch = waveB
                        ? T.x * lerp(0.24, 0.68, h1)
                        : T.x * lerp(0.00, 0.15, h1);
                    float bandTarget = lerp(T.x, T.y, yFrac * 0.72);
                    float arrive = waveB
                        ? min(T.y - 0.04, lerp(T.x * 1.15, max(T.x * 1.38, bandTarget + 0.06), h2))
                        : T.x * lerp(0.76, 1.24, h2);
                    if (p < launch || p >= arrive || arrive <= launch + 0.001) return output;

                    float u = saturate((p - launch) / max(0.001, arrive - launch));

                    // Target lands across the actual character silhouette width (condensing straight into the emerging grid body!).
                    float y1 = clamp(floor(H * (0.10 + 0.80 * yFrac) + 0.5), 3.0, H - 2.0);
                    float targetSpanW = pureBloodStyle ? 0.36 : 0.28;
                    float coreHalfW = min(max(1.5, W * (condenseMode >= 2 ? targetSpanW : 0.24)), max(1.5, Rs - 1.5));
                    float x1 = a + side * floor(lerp(0.0, coreHalfW, h1) + 0.5);

                    // Dense 3-zone volume fill (center plunge + tight inner aura + outer whip ring) for rich cohesive blood mass.
                    bool centerPlunge = condenseMode >= 2 && h0 < 0.26;
                    bool innerRing = !centerPlunge && h0 < 0.56;
                    float radFrac;
                    if (centerPlunge)
                    {
                        radFrac = lerp(0.02, 0.28, h0 / 0.26);
                    }
                    else if (condenseMode >= 2)
                    {
                        float tOuter = saturate((h0 - 0.56) / 0.44);
                        float tInner = saturate((h0 - 0.26) / 0.30);
                        radFrac = tier > 1.5
                            ? (innerRing ? lerp(0.28, 0.62, tInner) : lerp(0.62, 1.00, tOuter))
                            : (tier > 0.5
                                ? (innerRing ? lerp(0.24, 0.58, tInner) : lerp(0.58, 0.96, tOuter))
                                : lerp(0.16, 1.00, h0));
                    }
                    else
                    {
                        bool t1Inner = h0 < 0.44;
                        radFrac = tier > 1.5
                            ? (t1Inner ? lerp(0.38, 0.68, h0 / 0.44) : lerp(0.68, 0.98, (h0 - 0.44) / 0.56))
                            : (tier > 0.5
                                ? (t1Inner ? lerp(0.28, 0.62, h0 / 0.44) : lerp(0.62, 0.94, (h0 - 0.44) / 0.56))
                                : lerp(0.24, 0.95, h0));
                    }

                    float ovalScale = (yFrac > 0.78 || yFrac < 0.14) ? 0.76 : 1.0;
                    float safeReach = max(1.5, Rs - 2.0);
                    float dxMag = min(gatherR * radFrac * ovalScale, safeReach);
                    float x0 = a + side * (centerPlunge ? dxMag : max(2.0, dxMag));

                    // Dense-wave lane compression boosts vertical pull so 8-enemy waves stay juicy inside their own lanes.
                    float laneTight = saturate(1.0 - Rs / max(1.0, gatherR));
                    float haloLift = condenseMode >= 3 ? lerp(0.20, 0.40, h2)
                                   : (condenseMode == 2 ? lerp(0.16, 0.34, h2) : lerp(0.14, 0.26, h2));
                    float dyHalo = (yFrac - 0.38) * H * haloLift
                                 + (centerPlunge ? ((yFrac >= 0.40 ? 1.0 : -0.55) * lerp(0.18, 0.34, h2) * H) : 0.0)
                                 + laneTight * ((yFrac >= 0.36 ? 1.0 : -0.40) * 0.16 * H)
                                 + (h3 - 0.5) * 4.5;
                    float yCap = H + (condenseMode >= 3 ? 11.0 : (condenseMode == 2 ? 8.0 : 4.5));
                    float y0 = clamp(y1 + dyHalo, 2.5, yCap);

                    float2 p0 = float2(x0, y0);
                    float2 p1 = float2(x1, y1);
                    float flightDist = max(1.0, length(p1 - p0));

                    // Tier 3 uses unified coherent vortex chirality + stronger spiral sweep; Tier 1/2 use lively organic arcs.
                    float swirlMul = condenseMode >= 3 ? 1.55 : (condenseMode == 2 ? 1.15 : 1.0);
                    float swirlCap = condenseMode >= 3 ? lerp(3.5, 10.5, h0)
                                   : (condenseMode == 2 ? lerp(2.4, 7.2, h0) : lerp(2.0, 6.0, h0));
                    float swirlAmp = min(flightDist * (condenseMode >= 3 ? 0.42 : 0.30), swirlCap)
                                   * (1.0 - 0.55 * laneTight) * (centerPlunge ? 0.45 : 1.0);
                    float swirlSign = condenseMode >= 3
                        ? v
                        : ((h3 < 0.5 ? -1.0 : 1.0) * side);
                    swirlAmp = min(swirlAmp * swirlMul, flightDist * 0.52);

                    float minSafeX = a - max(0.0, Rminus - 1.5);
                    float maxSafeX = a + max(0.0, Rplus - 1.5);

                    float2 pos = EvalBloodSwirlPoint(p0, p1, u, swirlAmp, swirlSign, minSafeX, maxSafeX);
                    float2 posPrev = EvalBloodSwirlPoint(p0, p1, max(0.0, u - 0.03), swirlAmp, swirlSign, minSafeX, maxSafeX);
                    float2 posNext = EvalBloodSwirlPoint(p0, p1, min(1.0, u + 0.03), swirlAmp, swirlSign, minSafeX, maxSafeX);
                    float2 vel = posNext - posPrev;
                    float speed = length(vel);
                    float2 tailDir = speed > 0.001 ? (-vel / speed) : normalize((p0 - p1) + float2(0.001, 0.0));

                    float2 head = floor(pos + 0.5);
                    float tailBoost = condenseMode >= 3 ? 1.62 : (condenseMode == 2 ? 1.38 : 1.0);
                    float tailMax = (tier > 1.5 ? 5.6 : (tier > 0.5 ? 3.8 : 2.4)) * tailBoost;
                    float tailMin = (tier > 1.5 ? 1.5 : (tier > 0.5 ? 1.0 : 0.6)) * lerp(1.0, tailBoost, 0.55);
                    float tailLen = lerp(tailMin, tailMax, smoothstep(0.10, 0.72, u))
                                  * (1.0 - 0.40 * smoothstep(0.88, 1.0, u));
                    tailLen = min(tailLen, max(1.5, flightDist * (condenseMode >= 2 ? 0.64 : 0.55)));

                    // Pure arterial blood crimson (subtle bright scarlet impact sheen only).
                    float hotImpact = (tier > 1.5 && h2 > 0.58) ? 1.0 : 0.0;

                    float2 tailEnd = head + tailDir * tailLen;
                    float pad = tier > 1.5 ? (condenseMode >= 2 ? 3.5 : 3.0) : (tier > 0.5 ? (condenseMode >= 2 ? 3.0 : 2.5) : 1.5);
                    float2 lo = floor(min(head, tailEnd) - pad);
                    float2 hi = ceil(max(head, tailEnd) + pad);
                    float2 artPos = lerp(lo, hi, input.corner);

                    float4 clipPos;
                    if (!ProjectEntryArtPos(artPos, k, zRel, clipPos))
                        return output;

                    output.positionCS = clipPos;
                    output.bodyPos = artPos;
                    output.corner = tailDir;
                    output.tech = float4(head.x, head.y, tailLen, -3.0);
                    output.gather = float3(tier, u, hotImpact);
                    output.color = half4(0, 0, 0, isFrontLayer ? 1.0h : 0.0h);
                    return output;
                }
                else
                {
                    float b = input.piece.x;
                    float lane = input.piece.y; // 0..3 (4 dense grid-feeding blood droplets per band)
                    float j = b;

                    float row = ceil(b * N * 0.125 - 0.5);
                    if (row < 0.0 || row >= N || floor(8.0 * (row + 0.5) / N) != b)
                        return output;

                    float bandStep = (T.y - T.x) / 7.0;
                    float Tb = T.x + b * bandStep;
                    float s = v * (fmod(b + lane, 2.0) < 1.0 ? 1.0 : -1.0);

                    float Rs = s < 0.0 ? Rminus : Rplus;
                    float P = max(2.0, floor(0.24 * max(5.0, R - 1.0) + 0.5));
                    bool isTopBand = b >= 6.5;

                    // Keep crown band (band 7) clean (2 light droplets max so face/helmet stay crisp).
                    if (isTopBand && lane > 1.5) return output;
                    // Tier 1 keeps 3 lanes (0..2); Tier 2/3 activate all 4 lanes per band for dense grid-feeding blood streams!
                    if (condenseMode <= 1 && lane > 2.5) return output;

                    float h = fmod(seed + 3.0 * j + (s < 0.0 ? 1.0 : 0.0) + 2.0 * lane, 7.0);
                    float rowBaseY = clamp(k * row, 1.0, H - 3.0);
                    float rowTopY = clamp(k * (row + 1.0) - 1.0, 1.0, H - 3.0);

                    float d1, y1, y0, launch, maxTravel, tier, goldEligible;
                    if (isTopBand)
                    {
                        d1 = min(P, max(1.0, R - 4.0));
                        y1 = rowBaseY;
                        y0 = y1 + 1.5;
                        launch = max(T.x * 0.85, Tb - bandStep * 1.15);
                        maxTravel = 6.0;
                        tier = 0.0;
                        goldEligible = 0.0;
                    }
                    else if (lane < 0.5)
                    {
                        d1 = min(P, max(1.0, R - 4.0));
                        y1 = rowTopY;
                        y0 = min(H - 1.5, y1 + 2.5 + fmod(h, 3.0));
                        launch = max(T.x * 0.78, Tb - bandStep * 1.55);
                        maxTravel = 11.0 + fmod(h, 5.0);
                        tier = condenseMode >= 2 ? 2.0 : 1.0;
                        goldEligible = 1.0;
                    }
                    else if (lane < 1.5)
                    {
                        d1 = min(P, max(1.0, R - 4.0));
                        y1 = rowBaseY;
                        y0 = min(H - 1.5, y1 + 2.0);
                        launch = max(T.x * 0.80, Tb - bandStep * 1.25);
                        maxTravel = 9.0 + fmod(h, 4.0);
                        tier = 1.0;
                        goldEligible = 0.0;
                    }
                    else if (lane < 2.5)
                    {
                        d1 = min(P + 2.0, max(1.0, R - 3.0));
                        y1 = lerp(rowBaseY, rowTopY, 0.5);
                        y0 = min(H - 1.5, y1 + 3.0);
                        launch = max(T.x * 0.82, Tb - bandStep * 1.05);
                        maxTravel = 13.0 + fmod(h, 4.0);
                        tier = 1.0;
                        goldEligible = 0.0;
                    }
                    else
                    {
                        d1 = min(P + 1.0, max(1.0, R - 3.0));
                        y1 = rowTopY;
                        y0 = min(H - 1.5, y1 + 1.5);
                        launch = max(T.x * 0.84, Tb - bandStep * 0.90);
                        maxTravel = 7.0 + fmod(h, 4.0);
                        tier = 0.0;
                        goldEligible = 0.0;
                    }

                    if (Rs - d1 < 3.0) return output;

                    float col = clamp(floor((a + s * d1) / k), 0.0, max(0.0, B.z - 1.0));
                    float arrive = min(T.y, ZEGridAt(float2(col, row), B, T));
                    if (p < launch || p >= arrive || arrive <= launch + 0.005) return output;

                    float D = min(gatherR, Rs) - 2.0;
                    float d0 = min(D, d1 + maxTravel);
                    if (d0 < d1 + 1.0) return output;

                    bool pillarOff;
                    float pTop = RitualPillarTopY(p, T, N, k, H, pillarOff);
                    if (!pureBloodStyle && pillarOff) return output;
                    float frontierTop = pureBloodStyle ? max(pTop, EntryScanLineY(p, T, H - 2.0)) : pTop;

                    float u = saturate((p - launch) / max(0.001, arrive - launch));
                    float w = 1.0 - u;
                    float d = d1 + (d0 - d1) * w * (1.0 + 0.45 * u);
                    float y = y1 + (y0 - y1) * w * (1.0 - 0.18 * u);
                    float topExtent = tier > 1.5 ? 2.0 : (tier > 0.5 ? 1.5 : 1.0);
                    float maxAnchorY = min(H - 2.0, frontierTop + 2.0 - topExtent);
                    if (maxAnchorY < 1.0) return output;
                    y = clamp(min(y, maxAnchorY), 1.0, maxAnchorY);
                    float x = a + s * d;

                    float2 head = floor(float2(x, y) + 0.5);
                    float2 tailDir = normalize(float2(s * (d0 - d1), max(0.0, y0 - y1) * 0.65) + float2(s * 0.001, 0.0));
                    float b2Boost = condenseMode >= 2 ? 1.60 : 1.0;
                    float tailLen = (tier > 1.5 ? 3.4 : (tier > 0.5 ? 2.6 : 1.5)) * b2Boost * smoothstep(0.08, 0.65, u) * (1.0 - 0.50 * smoothstep(0.84, 1.0, u));
                    tailLen = min(tailLen, (d0 - d1) * 0.68);

                    float2 tailEnd = head + tailDir * tailLen;
                    float pad = tier > 1.5 ? 3.0 : (tier > 0.5 ? 2.5 : 1.5);
                    float2 lo = floor(min(head, tailEnd) - pad);
                    float2 hi = ceil(max(head, tailEnd) + pad);
                    float2 artPos = lerp(lo, hi, input.corner);

                    float4 clipPos;
                    if (!ProjectEntryArtPos(artPos, k, zBackRel, clipPos))
                        return output;

                    output.positionCS = clipPos;
                    output.bodyPos = artPos;
                    output.corner = tailDir;
                    output.tech = float4(head.x, head.y, tailLen, -3.0);
                    output.gather = float3(tier, u, goldEligible);
                    output.color = half4(0, 0, 0, 0.0h);
                    return output;
                }
            }

            Varyings BuildSparkleVertex(Attributes input, Varyings output)
            {
                int mode = clamp((int)round(_GridSparkle), 0, 3);
                if (mode <= 0) return output;

                float4 S = _EntryGridState;
                float4 T = _EntryGridTiming;
                float p = S.y;
                float zFrontRel = _GridFx.y;
                float a = _GridFx.z;
                float R = _GridFx.w;
                float W = max(12.0, _GatherSpriteRect.x);
                float H = max(16.0, _GatherSpriteRect.y);
                float k = max(2.0, _GatherSpriteRect.z);
                float gatherR = _GatherSpriteRect.w > 1.0 ? _GatherSpriteRect.w : max(18.0, R * 1.6);
                float big = step(0.5, _GridBoss);
                if (R < 5.0) return output;

                bool hasClamp = _GatherBodyRect.w > 0.5;
                float Rminus = hasClamp ? min(gatherR, max(0.0, _GatherBodyRect.x)) : gatherR;
                float Rplus = hasClamp ? min(gatherR, max(0.0, _GatherBodyRect.y)) : gatherR;
                float seed = hasClamp ? floor(_GatherBodyRect.z + 0.5) : 0.0;
                float v = fmod(seed, 2.0) < 1.0 ? 1.0 : -1.0;

                float idx = input.piece.x; // 0..23
                float sizeT = saturate((H - 28.0) / 48.0);
                float bodyScale = max(sizeT, big * 0.65);

                float h0 = frac(sin((idx + 17.0) * 19.317 + seed * 41.137) * 43758.5453);
                float h1 = frac(sin((idx + 17.0) * 53.719 + seed * 17.893) * 24634.6345);
                float h2 = frac(sin((idx + 17.0) * 89.123 + seed * 63.271) * 19283.4712);
                float h3 = frac(sin((idx + 17.0) * 113.41 + seed * 29.731) * 31415.9265);

                float minSafeX = a - max(0.0, Rminus - 1.5);
                float maxSafeX = a + max(0.0, Rplus - 1.5);
                float safeHalf = min(Rminus, Rplus);

                float shapeType = 2.0; // 0=4-pt main cross star, 1=8-pt burst star, 2=twinkle mini-star, 3=radial needle
                float2 centerArt = float2(a, floor(0.50 * H + 0.5));
                float paramA = 0.0;
                float2 cornerPack = float2(0.0, 0.0);
                float lifeU = 0.0;
                float intensity = 0.0;
                float crimsonMix = 0.0;
                float2 lo = 0.0;
                float2 hi = 0.0;

                if (mode == 1) // S1: Iconic Blazing HDR Opening Cross-Star Flash + crisp satellite twinkles (p = 0.00 -> 0.25)
                {
                    float maxSat = big > 0.5 ? 8.0 : floor(lerp(5.0, 7.5, sizeT) + 0.5);
                    if (idx > maxSat) return output;

                    if (idx < 0.5)
                    {
                        float tEnd = min(T.x, 0.24);
                        if (p < 0.0 || p >= tEnd) return output;
                        lifeU = saturate(p / max(0.01, tEnd));
                        float rise = smoothstep(0.0, 0.18, lifeU);
                        float fallX = 1.0 - smoothstep(0.36, 0.92, lifeU);
                        float fallY = 1.0 - smoothstep(0.42, 1.00, lifeU);
                        float envX = rise * fallX;
                        float envY = rise * fallY;
                        intensity = max(envX, envY);
                        if (intensity < 0.05) return output;

                        float armXMax = min(max(8.0, safeHalf - 1.5), lerp(16.0, 28.0, bodyScale));
                        float armYMax = lerp(18.0, 32.0, bodyScale);
                        float armX = floor(armXMax * pow(max(0.001, envX), 0.52) + 0.5);
                        float armY = floor(armYMax * pow(max(0.001, envY), 0.62) + 0.5);
                        float coreR = max(2.0, floor(lerp(3.5, 5.5, bodyScale) * pow(intensity, 0.60) + 0.5));
                        if (armX < 1.0 && armY < 1.0) return output;

                        shapeType = 0.0;
                        centerArt = float2(a, floor(0.50 * H + 0.5));
                        paramA = armX;
                        cornerPack = float2(armY, coreR);
                        float padX = armX + 3.0;
                        float padY = armY + 3.0;
                        lo = floor(centerArt - float2(padX, padY));
                        hi = ceil(centerArt + float2(padX, padY));
                    }
                    else
                    {
                        float tStart = lerp(0.01, 0.07, h0);
                        float tEnd = min(T.x + 0.02, tStart + lerp(0.14, 0.19, h1));
                        if (p < tStart || p >= tEnd) return output;
                        lifeU = saturate((p - tStart) / max(0.01, tEnd - tStart));
                        float env = sin(3.14159265 * lifeU);
                        intensity = pow(max(0.0, env), 0.50);
                        if (intensity < 0.08) return output;

                        float side = (fmod(idx, 2.0) < 0.5 ? 1.0 : -1.0) * v;
                        float Rs = side < 0.0 ? Rminus : Rplus;
                        if (Rs < 3.0) return output;

                        float rStart = min(Rs - 2.0, gatherR * lerp(0.28, 0.82, h2));
                        float rNow = lerp(rStart, rStart * 0.40, lifeU * lifeU);
                        float cx = clamp(floor(a + side * rNow + 0.5), minSafeX, maxSafeX);
                        float cy = clamp(floor(H * lerp(0.16, 0.86, h3) + (0.5 - lifeU) * 1.5 + 0.5), 3.0, H + 5.0);
                        float maxRad = (big > 0.5 || sizeT > 0.45) ? (h1 > 0.40 ? 4.0 : 3.0) : (h1 > 0.50 ? 4.0 : 3.0);
                        float rad = floor(maxRad * intensity + 0.45);
                        if (rad < 1.0) return output;

                        shapeType = 2.0;
                        centerArt = float2(cx, cy);
                        paramA = rad;
                        cornerPack = float2(rad, 1.5);
                        crimsonMix = h2 > 0.55 ? 0.25 : 0.0;
                        float pad = rad + 3.0;
                        lo = floor(centerArt - pad);
                        hi = ceil(centerArt + pad);
                    }
                }
                else if (mode == 2) // S2: Blood-Born Blazing Glitter & Radial Flare Burst (pure scattered sparkle particles, p = 0.00 -> 0.34)
                {
                    bool isNeedle = idx >= 12.0;
                    float localIdx = isNeedle ? (idx - 12.0) : idx;
                    float maxPerHalf = big > 0.5 ? 12.0 : floor(lerp(8.0, 11.0, sizeT) + 0.5);
                    if (localIdx >= maxPerHalf) return output;

                    float side = (fmod(localIdx, 2.0) < 0.5 ? -1.0 : 1.0) * v;
                    float Rs = side < 0.0 ? Rminus : Rplus;
                    if (Rs < 3.0) return output;

                    if (!isNeedle)
                    {
                        bool wave2 = localIdx >= (maxPerHalf * 0.55);
                        float tStart = wave2 ? lerp(0.08, 0.15, h0) : lerp(0.00, 0.05, h0);
                        float tEnd = tStart + lerp(0.15, 0.20, h1);
                        if (p < tStart || p >= tEnd) return output;
                        lifeU = saturate((p - tStart) / max(0.01, tEnd - tStart));
                        float env = sin(3.14159265 * lifeU);
                        intensity = pow(max(0.0, env), 0.46);
                        if (intensity < 0.08) return output;

                        float yFrac = frac((localIdx + 0.5) * 0.6180339887 + seed * 0.17);
                        float r0 = min(Rs - 2.0, gatherR * lerp(0.18, 0.90, h2));
                        float rNow = lerp(r0, r0 * (wave2 ? 0.34 : 0.52), lifeU * lifeU);
                        float cx = clamp(floor(a + side * rNow + 0.5), minSafeX, maxSafeX);
                        float cy = clamp(floor(H * (0.10 + 0.82 * yFrac) + (h3 - 0.5) * 4.0 + 0.5), 3.0, H + 6.0);
                        float maxRad = h1 > 0.35 ? (bodyScale > 0.40 ? 5.0 : 4.0) : 3.0;
                        float rad = floor(maxRad * intensity + 0.45);
                        if (rad < 1.0) return output;

                        shapeType = 2.0;
                        centerArt = float2(cx, cy);
                        paramA = rad;
                        cornerPack = float2(rad, maxRad >= 4.0 ? 2.0 : 1.5);
                        crimsonMix = h2 > 0.50 ? 0.20 : 0.0;
                        float pad = rad + 3.0;
                        lo = floor(centerArt - pad);
                        hi = ceil(centerArt + pad);
                    }
                    else
                    {
                        float tStart = lerp(0.00, 0.06, h0);
                        float tEnd = tStart + lerp(0.15, 0.22, h1);
                        if (p < tStart || p >= tEnd) return output;
                        lifeU = saturate((p - tStart) / max(0.01, tEnd - tStart));
                        float easeOut = 1.0 - (1.0 - lifeU) * (1.0 - lifeU);
                        intensity = smoothstep(0.0, 0.15, lifeU) * (1.0 - smoothstep(0.45, 1.0, lifeU));
                        if (intensity < 0.06) return output;

                        float angle = lerp(-0.95, 1.15, h2);
                        float2 dir = normalize(float2(side * cos(angle), sin(angle) * 0.92 + 0.12));
                        float2 origin = float2(a + side * min(Rs * 0.26, gatherR * lerp(0.08, 0.22, h3)), H * lerp(0.22, 0.78, h1));
                        float travel = min(max(5.0, Rs - 3.0), gatherR * lerp(0.46, 0.92, h0));
                        float2 headPos = origin + dir * (travel * easeOut);
                        headPos.x = clamp(headPos.x, minSafeX, maxSafeX);
                        headPos.y = clamp(headPos.y, 2.5, H + 8.0);
                        headPos = floor(headPos + 0.5);

                        float needleLen = lerp(5.0, 10.5, bodyScale * 0.55 + h2 * 0.45) * (0.45 + 0.55 * sin(3.14159265 * lifeU));
                        needleLen = min(needleLen, max(3.0, travel * 0.65));
                        float2 tailEnd = headPos - dir * needleLen;

                        shapeType = 3.0;
                        centerArt = headPos;
                        paramA = needleLen;
                        cornerPack = dir;
                        crimsonMix = h3 > 0.50 ? 0.25 : 0.0;
                        lo = floor(min(headPos, tailEnd) - 3.0);
                        hi = ceil(max(headPos, tailEnd) + 3.0);
                    }
                }
                else // S3 (mode == 3): Dual-Beat Sparkle Particles (Opening Glint 0.00..0.21 + Foreground Lock-In Burst 0.62..0.77, ZERO entity flash!)
                {
                    if (idx < 9.0)
                    {
                        // Beat A: Compact sharp opening blood-spawn glint (p = 0.00 -> 0.21)
                        float maxOpenSat = big > 0.5 ? 8.0 : floor(lerp(5.0, 7.0, sizeT) + 0.5);
                        if (idx > maxOpenSat) return output;

                        if (idx < 0.5)
                        {
                            float tEnd = 0.21;
                            if (p < 0.0 || p >= tEnd) return output;
                            lifeU = saturate(p / tEnd);
                            float env = smoothstep(0.0, 0.18, lifeU) * (1.0 - smoothstep(0.38, 1.0, lifeU));
                            intensity = env;
                            if (intensity < 0.06) return output;

                            float armX = floor(min(max(7.0, safeHalf - 1.5), lerp(11.0, 19.0, bodyScale)) * pow(env, 0.55) + 0.5);
                            float armY = floor(lerp(13.0, 22.0, bodyScale) * pow(env, 0.65) + 0.5);
                            float coreR = max(2.0, floor(lerp(2.6, 4.0, bodyScale) * pow(env, 0.60) + 0.5));
                            if (armX < 1.0 && armY < 1.0) return output;

                            shapeType = 0.0;
                            centerArt = float2(a, floor(0.48 * H + 0.5));
                            paramA = armX;
                            cornerPack = float2(armY, coreR);
                            lo = floor(centerArt - float2(armX + 3.0, armY + 3.0));
                            hi = ceil(centerArt + float2(armX + 3.0, armY + 3.0));
                        }
                        else
                        {
                            float tStart = lerp(0.01, 0.06, h0);
                            float tEnd = tStart + lerp(0.12, 0.16, h1);
                            if (p < tStart || p >= tEnd) return output;
                            lifeU = saturate((p - tStart) / max(0.01, tEnd - tStart));
                            intensity = pow(max(0.0, sin(3.14159265 * lifeU)), 0.50);
                            if (intensity < 0.08) return output;

                            float side = (fmod(idx, 2.0) < 0.5 ? 1.0 : -1.0) * v;
                            float Rs = side < 0.0 ? Rminus : Rplus;
                            if (Rs < 3.0) return output;
                            float rNow = lerp(min(Rs - 2.0, gatherR * lerp(0.28, 0.78, h2)), gatherR * 0.20, lifeU * lifeU);
                            float cx = clamp(floor(a + side * rNow + 0.5), minSafeX, maxSafeX);
                            float cy = clamp(floor(H * lerp(0.16, 0.84, h3) + 0.5), 3.0, H + 4.0);
                            float rad = floor(lerp(2.5, 3.6, h1) * intensity + 0.45);
                            if (rad < 1.0) return output;

                            shapeType = 2.0;
                            centerArt = float2(cx, cy);
                            paramA = rad;
                            cornerPack = float2(rad, 1.5);
                            lo = floor(centerArt - (rad + 3.0));
                            hi = ceil(centerArt + (rad + 3.0));
                        }
                    }
                    else
                    {
                        // Beat B: Crisp foreground Ready/Lock-In Sparkle Burst firing right as the top pixel band locks solid (p = 0.62 -> 0.77, before UseLiveBody handoff!)
                        float settleStart = max(0.56, T.y - 0.06); // 0.62
                        float settleEnd = min(0.775, T.y + 0.095); // 0.775
                        if (p < settleStart || p >= settleEnd) return output;

                        float bIdx = idx - 9.0; // 0..14
                        if (bIdx < 0.5)
                        {
                            // Main Blazing 8-Point Burst Glint right at upper chest / shoulder line
                            lifeU = saturate((p - settleStart) / max(0.02, settleEnd - settleStart - 0.01));
                            float env = smoothstep(0.0, 0.22, lifeU) * (1.0 - smoothstep(0.42, 1.0, lifeU));
                            intensity = env;
                            if (intensity < 0.06) return output;

                            float armX = floor(min(max(8.0, safeHalf - 1.5), lerp(14.0, 24.0, bodyScale)) * pow(env, 0.52) + 0.5);
                            float armY = floor(lerp(15.0, 26.0, bodyScale) * pow(env, 0.60) + 0.5);
                            float coreR = max(2.0, floor(lerp(3.2, 5.0, bodyScale) * pow(env, 0.60) + 0.5));
                            if (armX < 1.0 && armY < 1.0) return output;

                            shapeType = 1.0;
                            centerArt = float2(a, floor(0.60 * H + 0.5));
                            paramA = armX;
                            cornerPack = float2(armY, coreR);
                            lo = floor(centerArt - float2(armX + 3.0, armY + 3.0));
                            hi = ceil(centerArt + float2(armX + 3.0, armY + 3.0));
                        }
                        else if (bIdx < 8.0)
                        {
                            // 5..7 Foreground Twinkle Stars popping around silhouette shoulders/crown
                            float sLocal = bIdx - 1.0;
                            float maxPop = big > 0.5 ? 7.0 : floor(lerp(5.0, 6.5, sizeT) + 0.5);
                            if (sLocal >= maxPop) return output;

                            float tStart = settleStart + lerp(0.00, 0.03, h0);
                            float tEnd = min(settleEnd, tStart + lerp(0.10, 0.13, h1));
                            if (p < tStart || p >= tEnd) return output;
                            lifeU = saturate((p - tStart) / max(0.01, tEnd - tStart));
                            intensity = pow(max(0.0, sin(3.14159265 * lifeU)), 0.48);
                            if (intensity < 0.08) return output;

                            float side = (fmod(sLocal, 2.0) < 0.5 ? 1.0 : -1.0) * v;
                            float Rs = side < 0.0 ? Rminus : Rplus;
                            if (Rs < 3.0) return output;
                            float rStart = min(Rs - 2.0, W * lerp(0.24, 0.52, h2));
                            float rEnd = min(Rs - 1.5, rStart + lerp(5.0, 11.0, bodyScale * 0.5 + h3 * 0.5));
                            float easeOut = 1.0 - (1.0 - lifeU) * (1.0 - lifeU);
                            float cx = clamp(floor(a + side * lerp(rStart, rEnd, easeOut) + 0.5), minSafeX, maxSafeX);
                            float cy = clamp(floor(H * lerp(0.30, 0.94, h1) + easeOut * lerp(1.5, 5.0, h0) + 0.5), 3.0, H + 7.0);
                            float rad = floor(lerp(2.8, 4.2, bodyScale * 0.4 + h2 * 0.6) * intensity + 0.45);
                            if (rad < 1.0) return output;

                            shapeType = 2.0;
                            centerArt = float2(cx, cy);
                            paramA = rad;
                            cornerPack = float2(rad, 1.5);
                            crimsonMix = h2 > 0.50 ? 0.25 : 0.0;
                            lo = floor(centerArt - (rad + 3.0));
                            hi = ceil(centerArt + (rad + 3.0));
                        }
                        else
                        {
                            // 5..7 Crisp Radial Spark Needles snapping outward from chest/torso at ready pop
                            float nLocal = bIdx - 8.0;
                            float maxN = big > 0.5 ? 7.0 : floor(lerp(5.0, 6.5, sizeT) + 0.5);
                            if (nLocal >= maxN) return output;

                            float tStart = settleStart + lerp(0.00, 0.025, h0);
                            float tEnd = min(settleEnd, tStart + lerp(0.10, 0.13, h1));
                            if (p < tStart || p >= tEnd) return output;
                            lifeU = saturate((p - tStart) / max(0.01, tEnd - tStart));
                            float easeOut = 1.0 - (1.0 - lifeU) * (1.0 - lifeU);
                            intensity = smoothstep(0.0, 0.16, lifeU) * (1.0 - smoothstep(0.45, 1.0, lifeU));
                            if (intensity < 0.06) return output;

                            float side = (fmod(nLocal, 2.0) < 0.5 ? -1.0 : 1.0) * v;
                            float Rs = side < 0.0 ? Rminus : Rplus;
                            if (Rs < 3.0) return output;

                            float angle = lerp(-0.75, 1.15, h2);
                            float2 dir = normalize(float2(side * cos(angle), sin(angle) + 0.18));
                            float2 origin = float2(a + side * min(Rs * 0.22, W * 0.18), H * lerp(0.42, 0.78, h3));
                            float travel = min(max(5.0, Rs - 2.5), lerp(10.0, 19.0, bodyScale * 0.6 + h0 * 0.4));
                            float2 headPos = origin + dir * (travel * easeOut);
                            headPos.x = clamp(headPos.x, minSafeX, maxSafeX);
                            headPos.y = clamp(headPos.y, 3.0, H + 8.0);
                            headPos = floor(headPos + 0.5);

                            float needleLen = lerp(4.5, 8.5, bodyScale * 0.5 + h1 * 0.5) * (0.45 + 0.55 * sin(3.14159265 * lifeU));
                            float2 tailEnd = headPos - dir * needleLen;

                            shapeType = 3.0;
                            centerArt = headPos;
                            paramA = needleLen;
                            cornerPack = dir;
                            crimsonMix = h2 > 0.55 ? 0.25 : 0.0;
                            lo = floor(min(headPos, tailEnd) - 3.0);
                            hi = ceil(max(headPos, tailEnd) + 3.0);
                        }
                    }
                }

                float2 artPos = lerp(lo, hi, input.corner);
                float4 clipPos;
                if (!ProjectEntryArtPos(artPos, k, zFrontRel, clipPos))
                    return output;

                output.positionCS = clipPos;
                output.bodyPos = artPos;
                output.corner = cornerPack;
                output.tech = float4(centerArt.x, centerArt.y, paramA, -4.0);
                output.gather = float3(shapeType, lifeU, intensity);
                output.color = half4((half)crimsonMix, 0.0h, 0.0h, 1.0h);
                return output;
            }

            Varyings GatherVertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                if (_EntryGridState.x > .5)
                {
                    float4 S = _EntryGridState;
                    float4 B = _EntryGridBounds;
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
                    int style = clamp((int)round(_GridStyle), 0, 4);

                    output.positionCS = float4(0, 0, 0, 1);
                    if (p >= endAt || R < 4.0) return output;

                    if (F > 3.5)
                    {
                        if (_GridSparkle < 0.5)
                            return output;
                        return BuildSparkleVertex(input, output);
                    }

                    if (F > 1.5)
                    {
                        if (_GridCondense < 0.5 || (style != 0 && style != 1) || p >= T.y)
                            return output;
                        return BuildCondenseVertex(input, output);
                    }

                    // Style 0 (PureBlood): skip pillar/sigil overlay quads completely (blood particles -> pixel grid only).
                    if (style == 0)
                        return output;

                    // Tight dynamic per-layer art-pixel bounding box to minimize fragment overdraw.
                    float xMin = a - R - 1.0;
                    float xMax = a + R + 2.0;
                    float yMin = 0.0;
                    float yMax = H + 1.0;

                    if (style == 1)
                    {
                        if (F > 0.5)
                        {
                            // Front ritual ring & shockwave sit strictly at the feet (art-px y in [0..6]).
                            yMax = min(yMax, 7.0);
                        }
                        else
                        {
                            bool pillarOff;
                            float pillarTopY = RitualPillarTopY(p, T, max(1.0, B.w), k, H, pillarOff);
                            yMax = min(yMax, pillarOff ? 10.0 : max(10.0, pillarTopY + 2.0));
                        }
                    }
                    else if (F > 0.5)
                    {
                        if (style == 2)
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
                    float4 clipPos;
                    if (!ProjectEntryArtPos(artPos, k, F > 0.5 ? zFrontRel : zBackRel, clipPos))
                        return output;

                    output.positionCS = clipPos;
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
                    // Per-camera screen-space horizontal safety clip across ALL external procedural VFX (shards + pillar + sigil).
                    if (_GatherUvBasis.z > 0.5)
                    {
                        float screenNormX = GetNormalizedScreenSpaceUV(input.positionCS.xy).x;
                        if (_GatherUvBasis.x >= _GatherUvBasis.y || screenNormX < _GatherUvBasis.x || screenNormX > _GatherUvBasis.y)
                            discard;
                    }

                    // Foreground pure-GPU 48-PPU pixel sparkle / flash particles (blazing HDR bloom-ready silver-white + arterial crimson rim, zero yellow cast).
                    if (input.tech.w < -3.5)
                    {
                        float2 i = floor(input.bodyPos);
                        float2 cPos = input.tech.xy;
                        float paramA = input.tech.z;
                        float shapeType = input.gather.x;
                        float intensity = input.gather.z;
                        half crimsonMix = input.color.r;

                        half3 coreHot = lerp(half3(4.80h, 4.70h, 5.10h), half3(4.60h, 3.30h, 3.55h), crimsonMix);
                        half3 midFlare = half3(3.60h, 1.35h, 1.48h);
                        half3 rimCrimson = half3(3.20h, 0.12h, 0.16h);

                        int tone = 0; // 0=discard, 1=HDR arterial crimson rim/tip, 2=HDR rose-silver flare, 3=blazing HDR white-silver core
                        if (shapeType < 1.5) // Shape 0 (4-pt sculpted cross star) or Shape 1 (8-pt burst star)
                        {
                            float armX = paramA;
                            float armY = input.corner.x;
                            float coreR = input.corner.y;
                            float dx = abs(i.x - cPos.x);
                            float dy = abs(i.y - cPos.y);
                            float manh = dx + dy;

                            // Sculpted 3px-root tapered arms (wide diamond base -> crisp 1px needle tips) for strong 1080p readability!
                            float fx = saturate(dx / max(1.0, armX));
                            float fy = saturate(dy / max(1.0, armY));
                            float hHalf = lerp(1.55, 0.42, pow(fx, 0.65));
                            float vHalf = lerp(1.55, 0.42, pow(fy, 0.65));
                            bool onH = (dx <= armX + 0.1) && (dy <= hHalf);
                            bool onV = (dy <= armY + 0.1) && (dx <= vHalf);
                            bool inCore = manh <= coreR + 0.1;

                            bool onDiag = false;
                            float diagFrac = 1.0;
                            if (shapeType > 0.5)
                            {
                                float diagArm = max(3.0, floor(min(armX, armY) * 0.62 + 0.5));
                                float dMax = max(dx, dy);
                                diagFrac = dMax / diagArm;
                                float dTol = lerp(1.15, 0.52, diagFrac);
                                onDiag = (abs(dx - dy) <= dTol) && (dMax <= diagArm + 0.1);
                            }

                            if (inCore)
                            {
                                tone = (manh <= max(1.0, coreR - 1.0)) ? 3 : 2;
                            }
                            else if (onH || onV)
                            {
                                float fracArm = onH ? fx : fy;
                                bool innerAxis = onH ? (dy < 0.55) : (dx < 0.55);
                                if (innerAxis)
                                    tone = fracArm < 0.68 ? 3 : (fracArm < 0.88 ? 2 : 1);
                                else
                                    tone = fracArm < 0.35 ? 2 : 1;
                            }
                            else if (onDiag)
                            {
                                tone = diagFrac < 0.45 ? 3 : (diagFrac < 0.78 ? 2 : 1);
                            }
                            else if (manh <= coreR + 1.65)
                            {
                                tone = 1;
                            }
                        }
                        else if (shapeType < 2.5) // Shape 2: Bold twinkling HDR mini-star / diamond sparkle (5x5 -> 9x9)
                        {
                            float rad = paramA;
                            float dx = abs(i.x - cPos.x);
                            float dy = abs(i.y - cPos.y);
                            float manh = dx + dy;

                            if (manh <= 1.15)
                            {
                                tone = 3;
                            }
                            else if ((dy < 0.55 && dx <= rad + 0.1) || (dx < 0.55 && dy <= rad + 0.1))
                            {
                                tone = (max(dx, dy) <= max(1.5, rad - 1.2)) ? 3 : 2;
                            }
                            else if (rad >= 2.5 && manh <= 2.25)
                            {
                                tone = 2;
                            }
                            else if (rad >= 2.0 && dx <= 1.55 && dy <= 1.55 && manh <= 3.1)
                            {
                                tone = 1;
                            }
                        }
                        else // Shape 3: Bold velocity-aligned HDR radial spark needle (2px hot head -> tapered crimson tail)
                        {
                            float needleLen = max(2.0, paramA);
                            float2 dir = normalize(input.corner + float2(0.0001, 0.0));
                            float2 nDir = float2(-dir.y, dir.x);
                            float2 rel = i - cPos;
                            float along = dot(rel, dir);
                            float perp = abs(dot(rel, nDir));
                            float tFrac = saturate(-along / needleLen);
                            float halfW = lerp(1.15, 0.48, tFrac);
                            if (perp <= halfW && along >= -needleLen && along <= 1.1)
                            {
                                tone = (tFrac < 0.38 && perp <= 0.72) ? 3 : (tFrac < 0.72 ? 2 : 1);
                            }
                        }

                        if (tone <= 0) discard;

                        half3 col = tone == 3 ? coreHot : (tone == 2 ? midFlare : rimCrimson);
                        if (_PaletteApply > 0.5 && _VisualPaletteMode > 0.5)
                            col = ZEVisualColor(col, (half)_VisualPaletteMode, _VisualPaletteInk.rgb);
                        half alpha = (tone == 3 ? 1.0h : (tone == 2 ? 0.96h : 0.90h)) * (half)saturate(intensity * 1.65 + 0.20);
                        return half4(col, alpha);
                    }

                    // Velocity-aligned 48-PPU pixel-art blood condensation droplets (0 texture reads, vivid arterial crimson + local underside contrast).
                    if (input.tech.w < -2.5)
                    {
                        float2 i = floor(input.bodyPos);
                        float pCond = _EntryGridState.y;
                        float4 TCond = _EntryGridTiming;
                        float kCond = max(2.0, _GatherSpriteRect.z);

                        // Back-layer droplets discard cleanly behind already-solidified grid cells once Beat 2 starts.
                        if (input.color.a < 0.5h && pCond >= TCond.x)
                        {
                            float2 cell = floor((i + 0.5) / kCond);
                            if (pCond >= ZEGridAt(cell, _EntryGridBounds, TCond))
                                discard;
                        }

                        float2 head = input.tech.xy;
                        float tailLen = input.tech.z;
                        float2 tDir = normalize(input.corner + float2(0.0001, 0.0));
                        float2 nDir = float2(-tDir.y, tDir.x);
                        float tier = input.gather.x;
                        float u = input.gather.y;
                        float goldEligible = input.gather.z;

                        float2 rel = i - head;
                        float along = dot(rel, tDir);
                        float perp = abs(dot(rel, nDir));
                        float rDist = length(rel);

                        bool birthPop = u < 0.08;
                        bool impactEnd = u > 0.92;
                        bool core = false;
                        bool ink = false;
                        bool isHeadPix = false;
                        bool boldTier = _GridCondense >= 1.5;

                        if (tier > 1.5) // Large plump blood teardrop (3x3 Balanced / 4x4 Bold + tapered crimson blood streak)
                        {
                            float headRad = birthPop ? (boldTier ? 1.05 : 0.85) : (impactEnd ? (boldTier ? 1.20 : 1.05) : (boldTier ? 1.78 : 1.48));
                            bool headCore = rDist <= headRad;
                            float halfW = lerp(boldTier ? 1.28 : 1.08, boldTier ? 0.52 : 0.46, saturate(along / max(1.0, tailLen)));
                            bool tailCore = tailLen > 0.4 && along >= 0.0 && along <= tailLen && perp <= halfW;
                            core = headCore || tailCore;
                            isHeadPix = rDist <= (boldTier ? 1.18 : 1.02);
                            ink = !core && !birthPop && !impactEnd && abs(rel.y + (boldTier ? 2.0 : 1.5)) <= 0.65 && abs(rel.x) <= (boldTier ? 1.35 : 1.05);
                        }
                        else if (tier > 0.5) // Mid arterial blood droplet (5-px / chunky 3x3 drop + trailing crimson streak)
                        {
                            float headRad = birthPop ? (boldTier ? 0.78 : 0.65) : (impactEnd ? 0.82 : (boldTier ? 1.32 : 1.12));
                            bool headCore = rDist <= headRad;
                            float halfW = lerp(boldTier ? 0.88 : 0.72, boldTier ? 0.46 : 0.42, saturate(along / max(1.0, tailLen)));
                            bool tailCore = tailLen > 0.35 && along >= 0.0 && along <= tailLen && perp <= halfW;
                            core = headCore || tailCore;
                            isHeadPix = rDist <= (boldTier ? 0.80 : 0.65);
                            ink = !core && !birthPop && !impactEnd && abs(rel.y + 1.2) <= 0.6 && abs(rel.x) <= (boldTier ? 0.85 : 0.6);
                        }
                        else // Fine crimson blood spray streak (crisp 2-4px moving blood fleck, zero black outline)
                        {
                            bool headCore = rDist <= (boldTier ? 0.78 : 0.65);
                            bool tailCore = tailLen > 0.35 && along >= 0.0 && along <= tailLen && perp <= (boldTier ? 0.55 : 0.48);
                            core = headCore || tailCore;
                            isHeadPix = headCore;
                        }

                        if (!core && !ink) discard;

                        half3 tailCol = lerp(_PrimaryColor.rgb, _EdgeColor.rgb, 0.78h);
                        half3 bodyCol = lerp(_EdgeColor.rgb, _AccentColor.rgb, 0.72h);
                        half3 brightBlood = _AccentColor.rgb * half3(1.38h, 1.45h, 1.0h) + half3(0.10h, 0.025h, 0.0h);
                        half3 crimsonFlare = lerp(brightBlood, _FlashColor.rgb * half3(1.20h, 0.58h, 0.40h), 0.42h);

                        float tailFrac = saturate(along / max(1.0, tailLen));
                        half3 cCond = lerp(bodyCol, tailCol, (half)smoothstep(0.32, 0.95, tailFrac));
                        if (isHeadPix)
                            cCond = lerp(brightBlood, crimsonFlare, (half)(0.12 + 0.35 * smoothstep(0.76, 0.98, u)));
                        if (isHeadPix && goldEligible > 0.5 && u >= 0.84)
                            cCond = crimsonFlare;
                        if (ink)
                            cCond = lerp(_ShadowColor.rgb, _PrimaryColor.rgb, 0.75h);

                        half modeCond = _PaletteApply > .5 ? (half)_VisualPaletteMode : 0.0h;
                        cCond = ZEVisualColor(cCond, modeCond, _VisualPaletteInk.rgb);
                        cCond.b = clamp(cCond.b, 0.0h, 0.01171875h);

                        half fadeBirth = (half)smoothstep(0.0, 0.07, u);
                        half fadeEnd = (half)(1.0 - 0.30 * smoothstep(0.93, 1.0, u));
                        half alpha = (ink ? 0.80h : (tailFrac > 0.68 ? 0.90h : 1.0h)) * fadeBirth * fadeEnd;
                        return half4(cCond, alpha);
                    }

                    // 2-quad pure-GPU 48-PPU procedural pixel-art VFX overlay (zero texture samples, 8-neighbor 1px obsidian ink).
                    int style = clamp((int)round(input.tech.x), 1, 4);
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

                    bool pillarOff = true;
                    float pillarTopY = 5.0;
                    if (style == 1)
                    {
                        float H = max(16.0, _GatherSpriteRect.y);
                        float k = max(2.0, _GatherSpriteRect.z);
                        pillarTopY = RitualPillarTopY(p, T, max(1.0, _EntryGridBounds.w), k, H, pillarOff);
                        // Early reject upper empty air before 8-neighbor outline evaluation.
                        if (y >= 10.0)
                        {
                            if (F > 0.5 || pillarOff || y > pillarTopY + 1.5)
                                discard;
                            float bFull = max(2.0, floor(0.24 * r + 0.5));
                            float xExtent = (big > 0.5) ? (bFull + 6.0) : (bFull + 1.5);
                            if (abs(x) > xExtent)
                                discard;
                        }
                    }

                    int code = EvalEntryOverlayCode(style, x, y, F, p, T, r, h, big, pillarTopY, pillarOff);
                    bool isInk = false;
                    if (code == 0)
                    {
                        // Exact 8-connected 1-art-px obsidian ink outline around unified shape mask (Dilate8(M, 1) - M).
                        int n = EvalEntryOverlayCode(style, x - 1.0, y, F, p, T, r, h, big, pillarTopY, pillarOff)
                              + EvalEntryOverlayCode(style, x + 1.0, y, F, p, T, r, h, big, pillarTopY, pillarOff)
                              + EvalEntryOverlayCode(style, x, y - 1.0, F, p, T, r, h, big, pillarTopY, pillarOff)
                              + EvalEntryOverlayCode(style, x, y + 1.0, F, p, T, r, h, big, pillarTopY, pillarOff)
                              + EvalEntryOverlayCode(style, x - 1.0, y - 1.0, F, p, T, r, h, big, pillarTopY, pillarOff)
                              + EvalEntryOverlayCode(style, x + 1.0, y - 1.0, F, p, T, r, h, big, pillarTopY, pillarOff)
                              + EvalEntryOverlayCode(style, x - 1.0, y + 1.0, F, p, T, r, h, big, pillarTopY, pillarOff)
                              + EvalEntryOverlayCode(style, x + 1.0, y + 1.0, F, p, T, r, h, big, pillarTopY, pillarOff);
                        if (n <= 0) discard;
                        isInk = true;
                    }

                    half3 c;
                    if (isInk || code == 1)
                        c = _ShadowColor.rgb;
                    else if (code == 2)
                        c = _PrimaryColor.rgb;
                    else if (code == 3)
                        c = _EdgeColor.rgb;
                    else if (code == 4)
                        c = _AccentColor.rgb;
                    else
                        c = _FlashColor.rgb;

                    half mode = _PaletteApply > .5 ? (half)_VisualPaletteMode : 0.0h;
                    c = ZEVisualColor(c, mode, _VisualPaletteInk.rgb);
                    c.b = clamp(c.b, 0.0h, 0.01171875h);

                    half alpha = isInk ? 0.94h : (code == 1 ? 0.96h : saturate(_EdgeColor.a + 0.08h));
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
