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

    if (d < 0.0 || d >= T.z + T.w)
        return;

    bool isBorder, isTopRight, isBottomEdge;
    ZEGridCellSeam(q, S.z, isBorder, isTopRight, isBottomEdge);

    // Interior passes straight through to native lit body pixels once snapped shut.
    if (!isBorder)
        return;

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
