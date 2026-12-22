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
        [HideInInspector][PerRendererData] _GridFx ("Entry Grid FX (dZ, AnchorX, HeightCells, Seed)", Vector) = (0,0,1,0)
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

                    // R10 procedural zero-CPU entry particles baked into the same static resident mesh:
                    // piece = (pairIndex, side [-1/+1], role [1=ground rift, 2=rising embers, 3=crown sparks], front [0/1]).
                    [branch] if (input.piece.z > .5)
                    {
                        float j = input.piece.x;
                        float s = input.piece.y;
                        float r = input.piece.z;
                        float F = input.piece.w;
                        float big = step(.5, _GridBoss);
                        float X = _GridFx.y;
                        float H = max(1.0, _GridFx.z);
                        float artPerCell = max(1.0, 48.0 / max(.0001, abs(S.z)));
                        float R = min(.56 * B.z, (.34 + .07 * big) * H);
                        float h = EntryHash21(float2(j + 13.0 * r, s + 7.0 * _GridFx.w));
                        float g = frac(17.17 * h + .31);
                        float2 q = float2(X, 0.0);
                        float2 n = float2(1.0, 1.0);
                        float A = 0.0;
                        float hot = 0.0;
                        float len = 0.0;
                        float E = T.y + T.z + T.w;
                        output.positionCS = float4(0, 0, 0, 1);

                        if (r < 1.5) // Ground ignition rift (bidirectional forge fissure at feet)
                        {
                            float u = smoothstep(0.0, .14, p);
                            float v = smoothstep(.22, .46, p);
                            float inner = lerp(.18, 0.0, F);
                            float outer = lerp(1.08, .78, F);
                            q.x += s * R * u * lerp(inner, outer, v);
                            q.y = .32; // Clears ankle grass seam cleanly in HD-2D ground scenes.
                            len = R * u * (outer - inner) * (1.0 - v);
                            A = (.76 + .24 * F) * smoothstep(0.0, .035, p) * (1.0 - v);
                            hot = (.35 + .65 * F) * (1.0 - smoothstep(.18, .36, p));
                            n.y = 2.0 + big * F;
                        }
                        else if (r < 2.5) // Rising silhouette embers (24 Enemy / 32 Boss across 8 vertical bands)
                        {
                            float lane = step(7.5, j);
                            float b = j - 8.0 * lane;
                            if (lane > big && fmod(b, 2.0) > .5) return output;
                            float start = lerp(T.x * .65, T.y * .92, b / 7.0) + .015 + .035 * h + .04 * lane;
                            float life = (b > 6.5 && lane < .5) ? max(.10, E - start) : (.22 + .08 * g);
                            if (p < start || p >= start + life) return output;
                            float t = saturate((p - start) / max(.001, life));
                            float u = t * (2.0 - t);
                            float drift = (.055 + .075 * g) * u + .028 * (2.0 * h - 1.0) * 4.0 * t * (1.0 - t);
                            q.x += s * (R * (.66 + .48 * h) + H * drift);
                            q.y = H * ((b + .35) * .125 + (.16 + .14 * g) * u);
                            n = float2(1.0 + step(.70, g), 2.0 + floor(2.5 * h) + big);
                            A = (.82 + .18 * F) * smoothstep(0.0, .10, t) * (1.0 - smoothstep(.48, 1.0, t));
                            hot = step(.45, g) * (1.0 - .45 * t);
                        }
                        else // Crown lock-in radial burst sparks (8 Enemy / 12 Boss)
                        {
                            float pairs = 4.0 + 2.0 * big;
                            float start = T.y + T.z * .35 + .018 * h;
                            if (j >= pairs || p < start || p >= E) return output;
                            float t = saturate((p - start) / max(.001, E - start));
                            float k = (j + .5) / pairs;
                            float2 D = normalize(float2(1.05 - k * .85, .24 + k * .95));
                            float u = 1.0 - (1.0 - t) * (1.0 - t);
                            float reach = H * (.24 + .10 * g + .06 * big);
                            q += H * float2(s * .14, .88) + float2(s, 1.0) * D * reach * u;
                            n = 1.0 + round(D * (3.4 + big - 1.8 * t));
                            A = 1.0 * (1.0 - smoothstep(.30, 1.0, t));
                            hot = (1.0 - .35 * step(1.5, j)) * (1.0 - .5 * t);
                        }

                        if (A < .004) return output;

                        float4 C = TransformObjectToHClip(float3(q, F * _GridFx.x));
                        if (C.w <= .0001) return output;

                        // Art-pixel-locked screen alignment (crisp pixel-art blocks matching sprite PPU across 720p/1080p/4K).
                        float2 res = _ScaledScreenParams.xy;
                        float py = UNITY_MATRIX_P[1][1];
                        float ppc = abs(py) * res.y / max(.0001, 2.0 * C.w * abs(S.z));
                        float pxPerArt = max(2.0, round(ppc / artPerCell));
                        if (r < 1.5)
                        {
                            n.x = round(len * artPerCell);
                            if (n.x < 1.0) return output;
                        }

                        float2 px = round((C.xy / C.w * .5 + .5) * res);
                        float2 off = input.corner * n;
                        if (r < 1.5) off.y += 1.0 * (1.0 - F);
                        off *= pxPerArt * float2(s * sign(S.z), sign(py));
                        C.xy = ((px + off) * 2.0 / res - 1.0) * C.w;

                        output.positionCS = C;
                        output.corner = input.corner;
                        output.tech = float4(r, n, A);
                        output.gather = float3(hot, h, F);
                        return output;
                    }

                    // Early-cull all silhouette cell shards once crown ignites (p >= T.y).
                    if (p >= T.y)
                    {
                        output.positionCS = float4(0, 0, 0, 1);
                        return output;
                    }

                    float2 i = input.piece.xy;
                    float a = ZEGridAt(i, B, T);
                    float h = frac(dot(i, float2(.75488, .56984)) + .13);
                    float o = step(1.0 - saturate(_FlowTiming.w), frac(11.0 * h + .37));
                    float l = max(0.0, a - lerp(.21, .32, o));
                    float2 uv = _GatherSpriteRect.xy + LocalUvOffset(i + .5);
                    if (any(i >= B.zw) || p < l || p >= a ||
                        any(uv < _GatherBodyRect.xy) || any(uv >= _GatherBodyRect.zw))
                    {
                        output.positionCS = float4(0, 0, 0, 1);
                        return output;
                    }

                    float arriveAt = max(l + .001, a - .06);
                    float t = saturate((p - l) / max(.001, arriveAt - l));
                    float u = 1.0 - t * t;
                    float s = h < .5 ? -1.0 : 1.0;
                    float R = min(_GatherMaxWorldSpread * abs(S.z), B.w * max(.1, _GatherSpread));
                    float2 D = R * lerp(.26, .90, o) * float2(s, .10 + .25 * h);
                    float2 C = .38 * D + .28 * s * float2(-D.y, D.x);
                    float2 offset = u * u * D + 2.0 * u * (1.0 - u) * C;

                    float packetScale = clamp(_GatherPacketScale, .75, 1.8);
                    float2 size = lerp(float2(3.2, 1.4), float2(2.2, 2.2), step(a - .06, p)) * packetScale;
                    float pxStep = max(.05, S.w);
                    float2 q = i + .5 + (round(offset / pxStep) + (input.corner - .5) * size) * pxStep;

                    output.positionCS = TransformObjectToHClip(float3(q, 0));
                    output.bodyPos = q;
                    output.uv = uv;
                    output.gather = float3(a, l, h);
                    output.color = _GatherTint * _Color;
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
                    // R10 procedural GPU entry particles: zero texture samples, integer pixel staircase, InkBlack safe.
                    [branch] if (input.tech.x > .5)
                    {
                        float r = input.tech.x;
                        float2 n = max(float2(1.0, 1.0), round(input.tech.yz));
                        float2 ij = min(floor(saturate(input.corner) * n), n - 1.0);
                        half hot = (half)saturate(input.gather.x);
                        half3 c;

                        if (r < 1.5)
                        {
                            // Ground rift: obsidian ink base row, vivid crimson blade, molten-gold outer spearhead tip.
                            c = ij.y < .5 ? _ShadowColor.rgb
                                : (ij.y > 1.5 ? lerp(_EdgeColor.rgb, _AccentColor.rgb, .60h) : _EdgeColor.rgb);
                            if (ij.y > .5 && ij.x >= n.x - 3.0)
                                c = lerp(_AccentColor.rgb, _FlashColor.rgb, hot);
                        }
                        else
                        {
                            // Integer Bresenham-like staircase spark along major axis.
                            bool wide = n.x > n.y;
                            float2 v = wide ? ij : ij.yx;
                            float2 d = (wide ? n : n.yx) - 1.0;
                            float minor = round(v.x * d.y / max(1.0, d.x));
                            clip(.49 - abs(v.y - minor));

                            c = v.x < .5 ? _PrimaryColor.rgb : _EdgeColor.rgb;
                            if (v.x >= d.x - .5)
                                c = lerp(_AccentColor.rgb, _FlashColor.rgb, hot);
                        }

                        half mode = _PaletteApply > .5 ? (half)_VisualPaletteMode : 0.0h;
                        c = ZEVisualColor(c, mode, _VisualPaletteInk.rgb);
                        c.b = min(c.b, .0119h);
                        half alpha = (half)input.tech.w * _EdgeColor.a;
                        clip(alpha - (1.0h / 255.0h));
                        return half4(c, alpha);
                    }

                    float4 B = _EntryGridBounds;
                    float4 T = _EntryGridTiming;
                    float p = _EntryGridState.y;
                    float a = input.gather.x;
                    float l = input.gather.y;
                    float h = input.gather.z;

                    if (p >= a)
                        discard;
                    if (all(input.bodyPos >= 0.0) && all(input.bodyPos < B.zw) && p >= ZEGridAt(floor(input.bodyPos), B, T))
                        discard;

                    clip(SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, input.uv, 0).a - .25);

                    half3 c = h < .20 ? _ShadowColor.rgb
                            : (h < .68 ? _PrimaryColor.rgb : _EdgeColor.rgb);
                    if (p >= a - .06)
                        c = h > .94 ? _FlashColor.rgb : lerp(_EdgeColor.rgb, _AccentColor.rgb, .45h);

                    half paletteActive = _PaletteApply > .5 ? (half)_VisualPaletteMode : 0.0h;
                    c = ZEVisualColor(c, paletteActive, _VisualPaletteInk.rgb);
                    c.b = min(c.b, .0119h);

                    half alpha = _EdgeColor.a * (half)smoothstep(l, l + .025, p);
                    clip(alpha - (1.0 / 255.0));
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
