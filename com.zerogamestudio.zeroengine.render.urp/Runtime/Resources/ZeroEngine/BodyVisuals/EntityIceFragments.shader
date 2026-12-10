Shader "ZeroEngine/BodyVisuals/EntityIceFragments"
{
    Properties
    {
        _MainTex ("Posed alpha", 2D) = "white" {}
        _FrostMask ("Natural frost mask", 2D) = "gray" {}
        _Opacity ("Opacity", Range(0,1)) = 1
        _Age ("Normalized age", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            TEXTURE2D(_FrostMask); SAMPLER(sampler_FrostMask);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_TexelSize;
                float _Opacity;
                float _Age;
            CBUFFER_END

            struct A
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float2 edge : TEXCOORD1;
                float2 dirWS : TEXCOORD2;
                half4 color : COLOR;
            };

            struct V
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 edge : TEXCOORD1;
                float2 dirWS : TEXCOORD2;
                float3 normalWS : TEXCOORD3;
                half4 color : COLOR;
            };

            V vert(A i)
            {
                V o;
                float3 wp = TransformObjectToWorld(i.vertex.xyz);
                o.vertex = TransformWorldToHClip(wp);
                o.uv = i.uv;
                o.edge = i.edge;
                o.dirWS = i.dirWS;
                float3 n = length(i.normal) > 0.001 ? i.normal : float3(0, 0, 1);
                o.normalWS = normalize(TransformObjectToWorldNormal(n));
                o.color = i.color;
                return o;
            }

            half3 SrgbToLinearFast(half3 c)
            {
                #if defined(UNITY_COLORSPACE_GAMMA)
                    return c;
                #else
                    return c * (c * (c * 0.305306011h + 0.682171111h) + 0.012522878h);
                #endif
            }

            float hash12(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float bayer4(float2 cell)
            {
                float2 c = floor(frac(cell * 0.25) * 4.0);
                float x0 = step(0.5, fmod(c.x, 2.0));
                float x1 = step(1.5, c.x);
                float y0 = step(0.5, fmod(c.y, 2.0));
                float y1 = step(1.5, c.y);
                return (abs(x0 - y0) * 8.0 + y0 * 4.0 + abs(x1 - y1) * 2.0 + y1 + 0.5) / 16.0;
            }

            half4 frag(V i) : SV_Target
            {
                // Compute screen-space Jacobian before any clip() so 2x2 helper-lane derivatives stay exact.
                float2 texDims = max(_MainTex_TexelSize.zw, float2(1.0, 1.0));
                float2 invTexDims = rcp(texDims);
                float2 uvPx = i.uv * texDims;
                float2 dUdx = ddx(uvPx);
                float2 dUdy = ddy(uvPx);
                float2 dEd = float2(ddx(i.edge.x), ddy(i.edge.x));

                float2 pxCoord = floor(uvPx);
                float2 uvSnap = (pxCoord + 0.5) * invTexDims;

                // Crisp nearest-texel source alpha + 4-neighbor sprite outer silhouette rim detection.
                half alpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvSnap).a;
                clip(alpha - 0.14);

                float2 stepUV = invTexDims;
                half aL = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvSnap - float2(stepUV.x, 0.0)).a;
                half aR = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvSnap + float2(stepUV.x, 0.0)).a;
                half aD = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvSnap - float2(0.0, stepUV.y)).a;
                half aU = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvSnap + float2(0.0, stepUV.y)).a;
                bool isSpriteRim = min(min(aL, aR), min(aD, aU)) < 0.14;

                // Exact Jacobian pixel-grid snapping turns every Voronoi cut into clean, hard pixel staircases
                // locked to native sprite texels (zero smooth vector diagonals AND zero salt-and-pepper fuzz!).
                float2 subPx = (pxCoord + 0.5) - uvPx;
                float det = dUdx.x * dUdy.y - dUdx.y * dUdy.x;
                float eSnap = i.edge.x;
                float edgePerPx = 0.008;
                if (abs(det) > 1e-6)
                {
                    float2 gradEdgePx = float2(
                         dUdy.y * dEd.x - dUdx.y * dEd.y,
                        -dUdy.x * dEd.x + dUdx.x * dEd.y) / det;
                    float gLen = length(gradEdgePx);
                    if (gLen > 1e-5 && gLen < 0.5)
                    {
                        edgePerPx = gLen;
                        eSnap = i.edge.x + clamp(dot(gradEdgePx, subPx), -gLen * 1.5, gLen * 1.5);
                    }
                }

                // Coherent low-frequency crystal facet step (1px clean notches, never woolly white-noise fuzz).
                float seed = i.edge.y;
                float pxDist = eSnap / max(edgePerPx, 1e-5);
                float chipRamp = saturate((_Age - 0.010) / 0.045);
                float facetWave = sin(dot(pxCoord, float2(0.45, -0.37)) + seed * 19.3) * 0.5 + 0.5;
                float cleanStep = step(0.72, facetWave) * 0.65 * chipRamp;
                float cutPx = pxDist - cleanStep;
                clip(cutPx);

                float bayer = bayer4(pxCoord);

                // Quantized live-rotated 2D cel bevel direction.
                float2 key2D = normalize(float2(-0.62, 0.78));
                float dirLen = length(i.dirWS);
                float2 dNorm = dirLen > 0.001 ? (i.dirWS / dirLen) : key2D;
                float bevelDot = dot(dNorm, key2D);

                float3 n = normalize(i.normalWS);
                if (n.z < 0.0) n = -n;
                float chunkLift = (dot(n, normalize(float3(-0.5, 0.65, 0.55))) - 0.55) * 0.24;

                // Clean 4-step hard-faceted pixel-art cyan-ice palette strictly BELOW URP Bloom (~0.65 Linear).
                half3 cEdgeBlue  = SrgbToLinearFast(half3(0.13, 0.36, 0.58)); // crisp dark-ice pixel outline
                half3 cBodyCyan  = SrgbToLinearFast(half3(0.27, 0.54, 0.73)); // solid sky-cyan ice facet
                half3 cFrostSky  = SrgbToLinearFast(half3(0.47, 0.69, 0.81)); // bright frosted ice facet
                half3 cSnowWhite = SrgbToLinearFast(half3(0.66, 0.80, 0.86)); // crisp top-left snow crystal rim

                // Channel-packed from IceShellFragments: R=chipSnow, G=settledBlend, A=pieceAlpha.
                float chipSnow = saturate(i.color.r);
                float settled  = saturate(i.color.g);
                float coarseFrost = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, (floor(pxCoord * 0.35) + 0.5) * 0.05 + float2(seed * 0.73, seed * 0.31)).r;

                // Solid hard-cel ice interior with subtle Bayer dither ONLY across the mid-band transition
                // (reads as crisp sculpted pixel ice blocks instead of noisy speckled frost!).
                float frostSignal = saturate(0.22 + bevelDot * 0.38 + chunkLift + chipSnow * 0.24 + (coarseFrost - 0.50) * 0.26);
                half3 col = frostSignal > 0.60 ? cFrostSky
                          : (frostSignal < 0.38 ? cBodyCyan
                          : (step(bayer, saturate((frostSignal - 0.38) / 0.22)) > 0.5 ? cFrostSky : cBodyCyan));

                // Clean graphic diagonal anime gleam stripe inside solid interior facets.
                float gleamAxis = dot(dNorm, float2(0.72, 0.69));
                float isGleam = step(abs(gleamAxis - 0.14), 0.11) * step(-0.04, bevelDot) * step(1.5, cutPx);
                if (isGleam > 0.5 && !isSpriteRim) col = lerp(cFrostSky, cSnowWhite, 0.75h);

                // Unbroken, razor-crisp 1-sprite-pixel outline around BOTH cut seams AND original sprite silhouette.
                bool isCutRim   = cutPx < 1.12;
                bool isOuterRim = isCutRim || isSpriteRim;
                bool isLitEdge  = bevelDot > 0.06;
                if (isCutRim)
                    col = isLitEdge ? cSnowWhite : cEdgeBlue;
                else if (isSpriteRim)
                    col = isLitEdge ? cFrostSky : cEdgeBlue;
                else if (cutPx < 2.05 && bevelDot > 0.34)
                    col = cFrostSky;

                // Subtle rare 1px crystal glint while airborne.
                float twinkle = step(0.984, hash12(pxCoord + floor(_Age * 8.0) * 5.3 + seed * 17.0)) * step(settled, 0.55);
                if (twinkle > 0.5) col = cSnowWhite;

                // Brief frosty snap right at fracture moment (_Age 0..0.035).
                float crackPop = saturate(1.0 - _Age / 0.035);
                col = lerp(col, cSnowWhite, crackPop * (isCutRim ? 0.38h : 0.08h));

                // Cool & dim grounded chunks gently so they sit naturally on dark decks.
                col *= lerp(1.0h, 0.82h, settled);
                col = min(col, half3(0.45, 0.60, 0.69));

                // Crisp Bayer 4x4 pixel-dithered vanish in the crumble/melt tail.
                float op = saturate(_Opacity);
                float chunkFade = saturate(i.color.a * op);
                if (chunkFade < 0.88)
                {
                    float keep = saturate(chunkFade / 0.88);
                    clip(keep - bayer * 0.94 + 0.03);
                }

                float iceAlpha = isOuterRim ? 0.96 : (frostSignal > 0.52 ? 0.93 : 0.88);
                half outAlpha = saturate(alpha * iceAlpha * saturate(chunkFade * 1.22));
                clip(outAlpha - 0.02);

                return half4(col, outAlpha);
            }
            ENDHLSL
        }
    }
}
