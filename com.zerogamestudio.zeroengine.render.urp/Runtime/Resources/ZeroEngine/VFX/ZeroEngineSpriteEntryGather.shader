Shader "ZeroEngine/VFX/SpriteEntryGather"
{
    Properties
    {
        _ShadowColor ("Shadow / Underside Color", Color) = (0.02,0.008,0.018,1)
        [HDR] _PrimaryColor ("Primary Droplet Color", Color) = (0.42,0.008,0.022,1)
        [HDR] _EdgeColor ("Grid Rim / Mid Droplet Color", Color) = (1.35,0.018,0.004,1)
        [HDR] _AccentColor ("Bright Droplet Core Color", Color) = (1.38,0.028,0.062,1)
        [HDR] _FlashColor ("Crest / Convergence Flash Color", Color) = (3.10,0.72,0.008,1)
        [Toggle] _PaletteApply ("Apply Visual Palette Remap", Float) = 1
        [HideInInspector] _VisualPaletteMode ("Palette mode", Float) = 0
        [HideInInspector] _VisualPaletteInk ("Palette ink", Vector) = (0.2,0.22,0.25,1)

        _GatherSeconds ("Entry Duration Seconds", Range(0.2,3)) = 0.56
        [Toggle] _GridBoss ("Entry Grid Boss Tier", Float) = 0
        [Enum(Off,0,Balanced,1,BloodSurge,2)] _GridCondense ("Entry Grid Blood Condense Tier", Float) = 2
        _EntryGridTiming ("Entry Grid Timing (t0,t1,t2,t3)", Vector) = (0.26,0.68,0.14,0.12)

        [HideInInspector][PerRendererData] _EntryGridState ("Entry Grid State", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _EntryGridBounds ("Entry Grid Bounds", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _GridFx ("Entry Grid FX (zBackRel, zFrontRel, AnchorArtX, ArtRadiusR)", Vector) = (0.015,-0.045,16,14)
        [HideInInspector][PerRendererData] _GatherSpriteRect ("Grid Metrics (W, H, k, gatherR)", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _GatherBodyRect ("Neighbor Clamp (Rminus, Rplus, seed, active)", Vector) = (0,0,0,0)
        [HideInInspector][PerRendererData] _GatherUvBasis ("Screen Clip (minX, maxX, active, 0)", Vector) = (0,0,0,0)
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

            CBUFFER_START(UnityPerMaterial)
                half4 _EdgeColor;
                half4 _ShadowColor;
                half4 _PrimaryColor;
                half4 _AccentColor;
                half4 _FlashColor;
                half4 _VisualPaletteInk;
                float _VisualPaletteMode;
                float _PaletteApply;
                float _GatherSeconds;
                float4 _GatherUvBasis;
                float4 _GatherSpriteRect;
                float4 _GatherBodyRect;
                float4 _EntryGridState;
                float4 _EntryGridBounds;
                float4 _EntryGridTiming;
                float _GridBoss;
                float _GridCondense;
                float4 _GridFx;
            CBUFFER_END

            struct Attributes
            {
                COMMON_2D_INPUTS
                float4 piece : TEXCOORD2;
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

            float RitualPillarTopY(float p, float4 T, float rows, float k, float H)
            {
                float t0 = max(0.001, T.x);
                float t1 = max(t0 + 0.001, T.y);
                float t2 = max(0.001, T.z);
                float h = max(14.0, H - 2.0);
                float Hp = clamp(floor(0.15 * H + 0.5), 8.0, min(12.0, h));
                if (p < 0.46 * t0 || p >= t1 + t2) return 5.0;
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
                bool surgeMode = _GridCondense >= 1.5;
                float sizeT = saturate((H - 28.0) / 48.0);

                if (!isBeat2)
                {
                    float idx = input.piece.x;
                    float tier = input.piece.y; // 2 = Large teardrop (0..51), 1 = Mid drop (52..143), 0 = Fine blood spray (144..199)

                    float localIdx = tier > 1.5 ? idx : (tier > 0.5 ? (idx - 52.0) : (idx - 144.0));
                    float tierCap = tier > 1.5 ? 52.0 : (tier > 0.5 ? 92.0 : 56.0);
                    float fracCount = surgeMode
                        ? (big > 0.5 ? 1.0 : lerp(0.75, 0.94, sizeT))
                        : (big > 0.5 ? 0.60 : lerp(0.46, 0.56, sizeT));
                    if (localIdx >= ceil(tierCap * fracCount)) return output;

                    float h0 = frac(sin((idx + 1.0) * 12.9898 + seed * 78.233) * 43758.5453);
                    float h1 = frac(sin((idx + 1.0) * 39.3468 + seed * 11.135) * 24634.6345);
                    float h2 = frac(sin((idx + 1.0) * 73.1561 + seed * 52.719) * 19283.4712);
                    float h3 = frac(sin((idx + 1.0) * 91.7324 + seed * 29.417) * 31415.9265);

                    float side = (fmod(idx, 2.0) < 0.5 ? -1.0 : 1.0) * v;
                    float Rs = side < 0.0 ? Rminus : Rplus;
                    if (Rs < 2.0) return output;

                    float yFrac = frac((idx + 0.5) * 0.6180339887 + seed * 0.142857);
                    bool waveB = fmod(floor(idx * 0.5), 2.0) > 0.5;
                    float launch = waveB ? T.x * lerp(0.24, 0.68, h1) : T.x * lerp(0.00, 0.15, h1);
                    float bandTarget = lerp(T.x, T.y, yFrac * 0.72);
                    float arrive = waveB
                        ? min(T.y - 0.04, lerp(T.x * 1.15, max(T.x * 1.38, bandTarget + 0.06), h2))
                        : T.x * lerp(0.76, 1.24, h2);
                    if (p < launch || p >= arrive || arrive <= launch + 0.001) return output;

                    float u = saturate((p - launch) / max(0.001, arrive - launch));
                    float y1 = clamp(floor(H * (0.10 + 0.80 * yFrac) + 0.5), 3.0, H - 2.0);
                    float coreHalfW = min(max(1.5, W * (surgeMode ? 0.36 : 0.24)), max(1.5, Rs - 1.5));
                    float x1 = a + side * floor(lerp(0.0, coreHalfW, h1) + 0.5);

                    bool centerPlunge = surgeMode && h0 < 0.26;
                    bool innerRing = !centerPlunge && h0 < 0.56;
                    float radFrac;
                    if (centerPlunge)
                    {
                        radFrac = lerp(0.02, 0.28, h0 / 0.26);
                    }
                    else if (surgeMode)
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

                    float laneTight = saturate(1.0 - Rs / max(1.0, gatherR));
                    float haloLift = surgeMode ? lerp(0.16, 0.34, h2) : lerp(0.14, 0.26, h2);
                    float dyHalo = (yFrac - 0.38) * H * haloLift
                                 + (centerPlunge ? ((yFrac >= 0.40 ? 1.0 : -0.55) * lerp(0.18, 0.34, h2) * H) : 0.0)
                                 + laneTight * ((yFrac >= 0.36 ? 1.0 : -0.40) * 0.16 * H)
                                 + (h3 - 0.5) * 4.5;
                    float yCap = H + (surgeMode ? 8.0 : 4.5);
                    float y0 = clamp(y1 + dyHalo, 2.5, yCap);

                    float2 p0 = float2(x0, y0);
                    float2 p1 = float2(x1, y1);
                    float flightDist = max(1.0, length(p1 - p0));

                    float swirlMul = surgeMode ? 1.15 : 1.0;
                    float swirlCap = surgeMode ? lerp(2.4, 7.2, h0) : lerp(2.0, 6.0, h0);
                    float swirlAmp = min(flightDist * 0.30, swirlCap)
                                   * (1.0 - 0.55 * laneTight) * (centerPlunge ? 0.45 : 1.0);
                    float swirlSign = (h3 < 0.5 ? -1.0 : 1.0) * side;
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
                    float tailBoost = surgeMode ? 1.38 : 1.0;
                    float tailMax = (tier > 1.5 ? 5.6 : (tier > 0.5 ? 3.8 : 2.4)) * tailBoost;
                    float tailMin = (tier > 1.5 ? 1.5 : (tier > 0.5 ? 1.0 : 0.6)) * lerp(1.0, tailBoost, 0.55);
                    float tailLen = lerp(tailMin, tailMax, smoothstep(0.10, 0.72, u))
                                  * (1.0 - 0.40 * smoothstep(0.88, 1.0, u));
                    tailLen = min(tailLen, max(1.5, flightDist * (surgeMode ? 0.64 : 0.55)));

                    float hotImpact = (tier > 1.5 && h2 > 0.58) ? 1.0 : 0.0;
                    float2 tailEnd = head + tailDir * tailLen;
                    float pad = tier > 1.5 ? (surgeMode ? 3.5 : 3.0) : (tier > 0.5 ? (surgeMode ? 3.0 : 2.5) : 1.5);
                    float2 lo = floor(min(head, tailEnd) - pad);
                    float2 hi = ceil(max(head, tailEnd) + pad);
                    float2 artPos = lerp(lo, hi, input.corner);

                    float4 clipPos;
                    if (!ProjectEntryArtPos(artPos, k, zRel, clipPos))
                        return output;

                    output.positionCS = clipPos;
                    output.bodyPos = artPos;
                    output.corner = tailDir;
                    output.tech = float4(head.x, head.y, tailLen, 1.0);
                    output.gather = float3(tier, u, hotImpact);
                    output.color = half4(0, 0, 0, isFrontLayer ? 1.0h : 0.0h);
                    return output;
                }
                else
                {
                    float b = input.piece.x;
                    float lane = input.piece.y;
                    float row = ceil(b * N * 0.125 - 0.5);
                    if (row < 0.0 || row >= N || floor(8.0 * (row + 0.5) / N) != b)
                        return output;

                    float bandStep = (T.y - T.x) / 7.0;
                    float Tb = T.x + b * bandStep;
                    float s = v * (fmod(b + lane, 2.0) < 1.0 ? 1.0 : -1.0);
                    float Rs = s < 0.0 ? Rminus : Rplus;
                    float P = max(2.0, floor(0.24 * max(5.0, R - 1.0) + 0.5));
                    bool isTopBand = b >= 6.5;

                    if (isTopBand && lane > 1.5) return output;
                    if (!surgeMode && lane > 2.5) return output;

                    float h = fmod(seed + 3.0 * b + (s < 0.0 ? 1.0 : 0.0) + 2.0 * lane, 7.0);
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
                        tier = surgeMode ? 2.0 : 1.0;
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

                    float pTop = RitualPillarTopY(p, T, N, k, H);
                    float frontierTop = max(pTop, EntryScanLineY(p, T, H - 2.0));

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
                    float b2Boost = surgeMode ? 1.60 : 1.0;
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
                    output.tech = float4(head.x, head.y, tailLen, 1.0);
                    output.gather = float3(tier, u, goldEligible);
                    output.color = half4(0, 0, 0, 0.0h);
                    return output;
                }
            }

            Varyings GatherVertex(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output = (Varyings)0;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = float4(0, 0, 0, 1);

                float4 T = _EntryGridTiming;
                float p = _EntryGridState.y;
                if (_EntryGridState.x <= 0.5 || _GridCondense < 0.5 || p >= T.y || p >= T.y + T.z + T.w || _GridFx.w < 4.0)
                    return output;

                return BuildCondenseVertex(input, output);
            }

            half4 GatherFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                if (_EntryGridState.x <= 0.5 || input.tech.w < 0.5)
                    discard;

                if (_GatherUvBasis.z > 0.5)
                {
                    float screenNormX = GetNormalizedScreenSpaceUV(input.positionCS.xy).x;
                    if (_GatherUvBasis.x >= _GatherUvBasis.y || screenNormX < _GatherUvBasis.x || screenNormX > _GatherUvBasis.y)
                        discard;
                }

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

                if (tier > 1.5)
                {
                    float headRad = birthPop ? (boldTier ? 1.05 : 0.85) : (impactEnd ? (boldTier ? 1.20 : 1.05) : (boldTier ? 1.78 : 1.48));
                    bool headCore = rDist <= headRad;
                    float halfW = lerp(boldTier ? 1.28 : 1.08, boldTier ? 0.52 : 0.46, saturate(along / max(1.0, tailLen)));
                    bool tailCore = tailLen > 0.4 && along >= 0.0 && along <= tailLen && perp <= halfW;
                    core = headCore || tailCore;
                    isHeadPix = rDist <= (boldTier ? 1.18 : 1.02);
                    ink = !core && !birthPop && !impactEnd && abs(rel.y + (boldTier ? 2.0 : 1.5)) <= 0.65 && abs(rel.x) <= (boldTier ? 1.35 : 1.05);
                }
                else if (tier > 0.5)
                {
                    float headRad = birthPop ? (boldTier ? 0.78 : 0.65) : (impactEnd ? 0.82 : (boldTier ? 1.32 : 1.12));
                    bool headCore = rDist <= headRad;
                    float halfW = lerp(boldTier ? 0.88 : 0.72, boldTier ? 0.46 : 0.42, saturate(along / max(1.0, tailLen)));
                    bool tailCore = tailLen > 0.35 && along >= 0.0 && along <= tailLen && perp <= halfW;
                    core = headCore || tailCore;
                    isHeadPix = rDist <= (boldTier ? 0.80 : 0.65);
                    ink = !core && !birthPop && !impactEnd && abs(rel.y + 1.2) <= 0.6 && abs(rel.x) <= (boldTier ? 0.85 : 0.6);
                }
                else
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

                half modeCond = _PaletteApply > 0.5 ? (half)_VisualPaletteMode : 0.0h;
                cCond = ZEVisualColor(cCond, modeCond, _VisualPaletteInk.rgb);
                cCond.b = clamp(cCond.b, 0.0h, 0.01171875h);

                half fadeBirth = (half)smoothstep(0.0, 0.07, u);
                half fadeEnd = (half)(1.0 - 0.30 * smoothstep(0.93, 1.0, u));
                half alpha = (ink ? 0.80h : (tailFrac > 0.68 ? 0.90h : 1.0h)) * fadeBirth * fadeEnd;
                return half4(cCond, alpha);
            }
            ENDHLSL
        }
    }
}
