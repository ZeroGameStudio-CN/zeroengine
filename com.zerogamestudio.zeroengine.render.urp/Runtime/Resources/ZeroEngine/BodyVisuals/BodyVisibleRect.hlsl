#ifndef ZEROENGINE_BODY_VISIBLE_RECT
#define ZEROENGINE_BODY_VISIBLE_RECT

TEXTURE2D(_BodyVisibleBoundsTex);
SAMPLER(sampler_BodyVisibleBoundsTex);

float4 ReadBodyVisibleRect(float2 maskTexel)
{
    float4 encoded = SAMPLE_TEXTURE2D_LOD(_BodyVisibleBoundsTex, sampler_BodyVisibleBoundsTex, 0.5, 0);
    if (encoded.x + encoded.z < .5 || encoded.y + encoded.w < .5) return 0;
    maskTexel = max(abs(maskTexel), .00001);
    // Round back to source texels. The 8-bit fallback can quantize the last
    // centre to 1; the first occupied texel must still lie inside the mask.
    float2 first = min(1 - maskTexel, round((1 - encoded.xy) / maskTexel - 0.5) * maskTexel);
    float2 last = (round(encoded.zw / maskTexel - 0.5) + 1) * maskTexel;
    return saturate(float4(first, last));
}

bool HasBodyVisibleRect(float4 bounds)
{
    return all(bounds.zw > bounds.xy);
}

#endif
