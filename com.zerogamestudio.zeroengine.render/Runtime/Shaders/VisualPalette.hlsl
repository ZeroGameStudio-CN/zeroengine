#ifndef ZEROENGINE_VISUAL_PALETTE_INCLUDED
#define ZEROENGINE_VISUAL_PALETTE_INCLUDED
// Values are explicit shader-space coefficients; callers choose any colour-space conversion.
half3 ZEVisualColor(half3 source, half mode, half3 ink)
{
    if (mode < .5) return source;
    return max(source.r, max(source.g, source.b)) * ink;
}
half4 ZEVisualColor(half4 source, half mode, half3 ink) { return half4(ZEVisualColor(source.rgb, mode, ink),source.a); }

// In ink mode, additive light becomes dark pigment coverage. The original
// blend supplies either raw light (1) or light weighted by source alpha (2).
#define ZEROENGINE_VISUAL_PALETTE_ADDITIVE 1
half4 ZEVisualMaterialColor(half4 source, half mode, half3 ink, half contribution)
{
    if (mode < .5) return source;
    if (contribution < .5) return ZEVisualColor(source, mode, ink);
    half energy = max(0, max(source.r, max(source.g, source.b)));
    if (contribution > 1.5) energy *= source.a;
    half coverage = saturate(energy);
    return half4(ink * lerp(.35, 1, coverage), coverage);
}
#endif
