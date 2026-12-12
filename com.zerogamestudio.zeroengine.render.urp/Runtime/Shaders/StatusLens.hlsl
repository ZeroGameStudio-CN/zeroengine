#ifndef ZE_STATUS_LENS_INCLUDED
#define ZE_STATUS_LENS_INCLUDED

// Normalized screen space throughout. The caller supplies its camera scale/bias and clock.
float2 ZEStatusLensUV(float2 uv, float aspect, float clock, float weight, float sway)
{
    float2 p = (uv - .5) * float2(aspect, 1);
    float angle = weight * sway * (.0083 * sin(clock * .56) + .004 * sin(clock * .91 + .8));
    float s, c;
    sincos(angle, s, c);
    p = float2(c * p.x - s * p.y, s * p.x + c * p.y);
    p /= 1 + weight * (.012 + .004 * sin(clock * .47));
    uv = p / float2(aspect, 1) + .5;
    return uv + weight * sway * float2(.0026 * sin(uv.y * 8 + clock * .72) + .0013 * sin(clock * .49),
        .0019 * sin(uv.x * 9 - clock * .59));
}

half3 ZEStatusRead(TEXTURE2D_PARAM(source, sourceSampler), float2 uv, float4 scaleBias)
{
    return SAMPLE_TEXTURE2D(source, sourceSampler, saturate(uv) * scaleBias.xy + scaleBias.zw).rgb;
}

// The optional soft-focus path uses a separable 3x3 kernel in one pass.
// Pass a literal flag so the compiler can strip the four diagonal taps for the cross.
half3 ZEStatusLensColor(TEXTURE2D_PARAM(source, sourceSampler), float2 uv, float4 scaleBias,
    float aspect, float blurRadius, float2 echo, float dispersion, bool softFocus)
{
    float2 pixel = float2(1 / aspect, 1) * blurRadius;
    half3 color = ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv, scaleBias);
    if (blurRadius > .00001)
    {
        half3 blur = ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv + float2(pixel.x, 0), scaleBias)
                   + ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv - float2(pixel.x, 0), scaleBias)
                   + ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv + float2(0, pixel.y), scaleBias)
                   + ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv - float2(0, pixel.y), scaleBias);
        if (softFocus)
        {
            // [0.30, 0.40, 0.30] in each axis. Weights sum to one even during the fade.
            float2 diagonal = float2(pixel.x, -pixel.y);
            half3 corners = ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv + pixel, scaleBias)
                          + ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv - pixel, scaleBias)
                          + ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv + diagonal, scaleBias)
                          + ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv - diagonal, scaleBias);
            color = color * .16 + blur * .12 + corners * .09;
        }
        else
        {
            color = color * .48 + blur * .13;
        }
    }
    half3 lead = ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv + echo, scaleBias);
    half3 trail = ZEStatusRead(TEXTURE2D_ARGS(source, sourceSampler), uv - echo * .8, scaleBias);
    color = color * .87 + lead * .089 + trail * .041;
    color.r = lerp(color.r, lead.r, dispersion);
    color.b = lerp(color.b, trail.b, dispersion);
    return color;
}

// Keep the original lighter cross for existing callers.
half3 ZEStatusLensColor(TEXTURE2D_PARAM(source, sourceSampler), float2 uv, float4 scaleBias,
    float aspect, float blurRadius, float2 echo, float dispersion)
{
    return ZEStatusLensColor(TEXTURE2D_ARGS(source, sourceSampler), uv, scaleBias,
        aspect, blurRadius, echo, dispersion, false);
}

// Coverage, upper reflection, lower shadow and a glint. Break one side of the film before it fades.
float4 ZEThinFilm(float2 p, float rupture, float slant)
{
    p.x += slant * p.y;
    p *= lerp(float2(.94, 1.06), float2(1.01, .88), rupture);
    float radius = length(p);
    float2 normal = p / max(radius, .001);
    float light = dot(normal, float2(-.49, .872));
    float coverage = 1 - smoothstep(.76, 1.05, radius);
    float lip = smoothstep(.66, .84, radius) * (1 - smoothstep(.92, 1.085, radius));
    float split = 1 - rupture * smoothstep(-.62, .40, normal.x - .32 * normal.y);
    float lit = lip * smoothstep(-.16, .92, light) * split;
    float shade = lip * smoothstep(.11, .96, -light) * split;
    float glint = 1 - smoothstep(.075, .31, length(p - float2(-.35, .67)));
    return float4(coverage, lit, shade, glint * split * (1 - rupture));
}

#endif
