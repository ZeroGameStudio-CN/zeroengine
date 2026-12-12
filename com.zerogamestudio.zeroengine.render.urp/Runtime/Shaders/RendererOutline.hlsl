#ifndef ZE_RENDERER_OUTLINE_INCLUDED
#define ZE_RENDERER_OUTLINE_INCLUDED

// Include after URP Core.hlsl and Core Blit.hlsl. Width is measured at 1080p.
half ZeOutlineShape(half4 color)
{
    return smoothstep(0.05h, 0.42h, max(max(color.r, color.g), max(color.b, color.a)));
}

half ZeOutlineCoverage(float2 uv)
{
    return ZeOutlineShape(SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0));
}

half4 ZeRendererOutline(float2 uv, float width, half4 rimColor, half4 innerColor)
{
    float2 stepUV = abs(_BlitTexture_TexelSize.xy) * max(1.0, width * _ScreenParams.y / 1080.0);
    float2 diagonal = stepUV * 0.7071;
    half4 source = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0);
    half core = ZeOutlineShape(source);
    // Use both sides of the same eight taps. Bright materials keep their white
    // center, thin shapes retain their authored color.
    half4 axial = half4(ZeOutlineCoverage(uv + float2(stepUV.x, 0)), ZeOutlineCoverage(uv - float2(stepUV.x, 0)),
                        ZeOutlineCoverage(uv + float2(0, stepUV.y)), ZeOutlineCoverage(uv - float2(0, stepUV.y)));
    half4 corners = half4(ZeOutlineCoverage(uv + diagonal), ZeOutlineCoverage(uv - diagonal),
                          ZeOutlineCoverage(uv + float2(diagonal.x, -diagonal.y)),
                          ZeOutlineCoverage(uv - float2(diagonal.x, -diagonal.y)));
    half4 hi = max(axial, corners);
    half4 lo = min(axial, corners);
    half outer = saturate(max(max(hi.x, hi.y), max(hi.z, hi.w)) - core);
    half inner = saturate(core - min(min(lo.x, lo.y), min(lo.z, lo.w)));
    half brightness = smoothstep(0.35h, 0.9h, min(source.r, min(source.g, source.b)));
    half tint = (0.08h + 0.15h * brightness) * core + (0.24h + 0.36h * brightness) * inner;
    half outside = rimColor.a * outer;
    half inside = innerColor.a * tint;
    half opacity = saturate(outside + inside);
    half3 color = lerp(rimColor.rgb, innerColor.rgb, inside / max(0.001h, outside + inside));
    return half4(color, opacity);
}

#endif
