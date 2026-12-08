#ifndef ZEROENGINE_VISUAL_PALETTE_MATERIAL_INCLUDED
#define ZEROENGINE_VISUAL_PALETTE_MATERIAL_INCLUDED
#include "VisualPalette.hlsl"

half _VisualPaletteMode;
half4 _VisualPaletteInk;

half4 ZEVisualMaterialColor(half4 source)
{
    return ZEVisualColor(source, _VisualPaletteMode, _VisualPaletteInk.rgb);
}

half4 ZEVisualMaterialColor(half4 source, half contribution)
{
    return ZEVisualMaterialColor(source, _VisualPaletteMode, _VisualPaletteInk.rgb, contribution);
}
#endif
