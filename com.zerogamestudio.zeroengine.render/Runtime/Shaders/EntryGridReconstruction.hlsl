#ifndef ZE_ENTRY_GRID_INCLUDED
#define ZE_ENTRY_GRID_INCLUDED

// Deterministic 8-band bottom-to-top arrival schedule with tight 4-column checkerboard stagger
// on lower bands and synchronized top-cap ignition on the crown band (band >= 7).
float ZEGridAt(float2 cellIndex, float4 gridBounds, float4 gridTiming)
{
    float rows = max(1.0, gridBounds.w);
    float row = clamp(cellIndex.y, 0.0, rows - 1.0);
    float band = floor(8.0 * (row + 0.5) / rows);
    if (band >= 7.0)
        return gridTiming.y;

    return lerp(gridTiming.x, gridTiming.y, band / 7.0)
         + 0.036 * frac((cellIndex.x + 2.0 * row) * 0.25);
}

// Art-pixel locked cell border helper (identical in Alpha and Color passes, invariant across zoom).
void ZEGridCellSeam(float2 q, float invCellSigned, out bool isBorder, out bool isTopRight, out bool isBottomEdge)
{
    float k = max(2.0, round(48.0 / max(0.0001, abs(invCellSigned))));
    float2 j = floor(frac(q) * k);
    isBottomEdge = j.y < 0.5;
    bool isLeftEdge = j.x < 0.5;
    isTopRight = j.x >= k - 1.5 || j.y >= k - 1.5;
    isBorder = isBottomEdge || isLeftEdge || isTopRight;
}

// Alpha-only entry grid mask for DepthOnly / DepthNormals / ShadowCaster + Forward Alpha.
// Keeps shadow and depth passes free of BaseColor / Emission / VirtualLight dependencies.
void ZEApplyEntryGridAlpha_float(
    float Alpha,
    float2 XY,
    float4 S,
    float4 B,
    float4 T,
    out float OA)
{
    OA = Alpha;
    [branch] if (S.x <= 0.0001)
        return;

    float2 q = (XY - B.xy) * float2(S.z, abs(S.z));
    float a = ZEGridAt(floor(q), B, T);
    float d = S.y - a;

    if (d < 0.0)
    {
        OA = 0.0;
        return;
    }

    if (d >= T.z)
        return;

    bool isBorder, isTopRight, isBottomEdge;
    ZEGridCellSeam(q, S.z, isBorder, isTopRight, isBottomEdge);

    // Keep interior hollow until the cell snaps shut at d >= T.z.
    if (!isBorder)
        OA = 0.0;
}

void ZEApplyEntryGridAlpha_half(
    half Alpha,
    half2 XY,
    half4 S,
    half4 B,
    half4 T,
    out half OA)
{
    float a;
    ZEApplyEntryGridAlpha_float(Alpha, XY, S, B, T, a);
    OA = (half)a;
}

// Forward-only BaseColor + Emission rim coloring for active hollow frames and decaying cell seams.
// Shared cleanly across all procedural overlay styles with restrained grid lines and crisp gold crests.
void ZEApplyEntryGridColor_float(
    float3 Base,
    float3 Em,
    float2 XY,
    float4 S,
    float4 B,
    float4 T,
    float4 P,
    float4 K,
    out float3 OB,
    out float3 OE)
{
    OB = Base;
    OE = Em;
    [branch] if (S.x <= 0.0001)
        return;

    float2 q = (XY - B.xy) * float2(S.z, abs(S.z));
    float a = ZEGridAt(floor(q), B, T);
    float d = S.y - a;

    if (d < 0.0)
        return;

    // 1) Per-cell wireframe & forge-lock crest while this cell's grid seam is active.
    if (d < T.z + T.w)
    {
        bool isBorder, isTopRight, isBottomEdge;
        ZEGridCellSeam(q, S.z, isBorder, isTopRight, isBottomEdge);

        if (isBorder)
        {
            float rows = max(1.0, B.w);
            float row = clamp(floor(q.y), 0.0, rows - 1.0);
            float band = floor(8.0 * (row + 0.5) / rows);
            float cap = step(6.5, band);

            // Synchronized horizontal forge-lock crest on the bottom art-pixel edge of each band's first row.
            float first = ceil(band * rows * 0.125 - 0.5);
            float seam = 1.0 - step(0.5, abs(row - first));
            float beat = S.y - lerp(T.x, T.y, band / 7.0) - T.z;
            float crest = seam * (isBottomEdge ? 1.0 : 0.0)
                        * step(0.0, beat)
                        * (1.0 - smoothstep(0.014, 0.052, beat));

            // Restrained grid lines: bottom-left obsidian ink, top-right subtle crimson, reserving bright gold for band crests.
            float3 rimRGB = isTopRight ? (0.62 * P.rgb) : (0.012 * P.rgb);
            float3 wave = lerp(P.rgb, K.rgb, lerp(0.52, 1.0, cap));
            rimRGB = lerp(rimRGB, wave, crest);
            rimRGB.b = min(rimRGB.b, 0.01171875);

            // Crown band clears wireframe 30% faster in 3 discrete pixel-art steps so faces/helmets stay pristine.
            float decay = T.w * lerp(1.0, 0.70, cap);
            float rawM = 1.0 - saturate((d - T.z) / max(0.001, decay));
            float m = d < T.z ? 1.0 : floor(rawM * 3.0 + 0.5) / 3.0;
            float invM = 1.0 - m;
            OB = Base * (invM * invM);
            OE = Em * (invM * invM) + rimRGB * m;
        }
    }

    // 2) Optional body settle-ready alert flash packed in S.w (0=Off, 1=SoftNativeSheen, 2=KatanaRazorSweep, 3=CrimsonWhiteAlert).
    // Fires strictly on solidified body pixels (d >= T.z) as invulnerability ends so players read combat readiness cleanly.
    // Preserves natural white/silver and arterial crimson channels (never yellow-casts highlights).
    int flashMode = (int)round(S.w);
    if (flashMode >= 1 && d >= T.z)
    {
        float crownSolid = T.y + T.z;
        float endAt = crownSolid + T.w;
        float ny = saturate(q.y / max(1.0, B.w));
        float nx = saturate(q.x / max(1.0, B.z));

        if (flashMode == 1) // F1: Soft native sheen (100% original color & texture, gentle crisp white-silver lift)
        {
            float startAt = crownSolid - 0.02;
            if (S.y >= startAt && S.y < endAt)
            {
                float ft = saturate((S.y - startAt) / max(0.02, endAt - startAt));
                float rawEnv = ft < 0.28 ? smoothstep(0.0, 0.28, ft) : (1.0 - smoothstep(0.28, 1.0, ft));
                float env = floor(rawEnv * 4.0 + 0.5) * 0.25;
                float3 nativeLift = OB * 1.42 + float3(0.14, 0.14, 0.14);
                OB = lerp(OB, nativeLift, env * 0.65);
                OE += (OB * 0.45 + float3(0.22, 0.21, 0.21)) * env;
            }
        }
        else if (flashMode == 2) // F2: Katana diagonal razor sweep (pure crisp silver-white sheen + thin arterial crimson edge)
        {
            float startAt = crownSolid - 0.06;
            if (S.y >= startAt && S.y < endAt)
            {
                float ft = saturate((S.y - startAt) / max(0.02, endAt - startAt));
                float diag = ny * 0.80 + nx * 0.20;
                float sweepPos = lerp(-0.18, 1.18, ft);
                float distBand = abs(diag - sweepPos);
                float outerBand = step(distBand, 0.17);
                float coreBand = step(distBand, 0.075);
                float endFade = 1.0 - smoothstep(0.86, 1.0, ft);
                float3 crimsonEdge = float3(1.25, 0.06, 0.06);
                float3 silverCore = float3(1.38, 1.35, 1.36);
                float3 sheenCol = lerp(crimsonEdge, silverCore, coreBand);
                OB = lerp(OB, OB * 1.25 + float3(0.32, 0.30, 0.30) * coreBand, outerBand * 0.55 * endFade);
                OE += sheenCol * (0.42 * outerBand + 0.68 * coreBand) * endFade;
            }
        }
        else // F3: Crisp 2-beat combat-ready alert (1-frame razor pure-white snap -> 2-frame blazing arterial crimson pulse)
        {
            float startAt = crownSolid - 0.02;
            if (S.y >= startAt && S.y < endAt)
            {
                float ft = saturate((S.y - startAt) / max(0.02, endAt - startAt));
                float detailKeep = saturate(dot(Base, float3(0.299, 0.587, 0.114)) * 1.25 + 0.48);
                if (ft < 0.26)
                {
                    // Beat 1 (1-2 frames): razor crisp pure-white silhouette flash (classic action hit/ready confirm)
                    float wStr = ft < 0.06 ? 0.65 : 1.0;
                    float3 pureWhite = float3(1.28, 1.26, 1.28) * detailKeep;
                    OB = lerp(OB, pureWhite, 0.72 * wStr);
                    OE += float3(0.95, 0.93, 0.95) * (wStr * detailKeep);
                }
                else if (ft < 0.84)
                {
                    // Beat 2 (2-3 frames): vivid arterial blood-crimson alert pulse decaying cleanly back to native color
                    float ct = saturate((ft - 0.26) / 0.58);
                    float cEnv = floor((1.0 - ct) * 3.0 + 0.5) / 3.0;
                    float3 bloodAlert = float3(1.38, 0.05, 0.05);
                    OB = lerp(OB, lerp(OB, bloodAlert * detailKeep, 0.55), cEnv);
                    OE += bloodAlert * (0.72 * cEnv * detailKeep);
                }
            }
        }
    }
}

void ZEApplyEntryGridColor_half(
    half3 Base,
    half3 Em,
    half2 XY,
    half4 S,
    half4 B,
    half4 T,
    half4 P,
    half4 K,
    out half3 OB,
    out half3 OE)
{
    float3 b, e;
    ZEApplyEntryGridColor_float(Base, Em, XY, S, B, T, P, K, b, e);
    OB = (half3)b;
    OE = (half3)e;
}

// Combined single-node entry point for simple consumers without separate ShadowCaster/Depth optimization.
void ZEApplyEntryGrid_float(
    float3 Base,
    float3 Em,
    float Alpha,
    float2 XY,
    float4 S,
    float4 B,
    float4 T,
    float4 P,
    float4 K,
    out float3 OB,
    out float3 OE,
    out float OA)
{
    ZEApplyEntryGridAlpha_float(Alpha, XY, S, B, T, OA);
    ZEApplyEntryGridColor_float(Base, Em, XY, S, B, T, P, K, OB, OE);
}

void ZEApplyEntryGrid_half(
    half3 Base,
    half3 Em,
    half Alpha,
    half2 XY,
    half4 S,
    half4 B,
    half4 T,
    half4 P,
    half4 K,
    out half3 OB,
    out half3 OE,
    out half OA)
{
    float3 b, e;
    float a;
    ZEApplyEntryGrid_float(
        Base, Em, Alpha, XY,
        S, B, T, P, K,
        b, e, a);
    OB = (half3)b;
    OE = (half3)e;
    OA = (half)a;
}

#endif
