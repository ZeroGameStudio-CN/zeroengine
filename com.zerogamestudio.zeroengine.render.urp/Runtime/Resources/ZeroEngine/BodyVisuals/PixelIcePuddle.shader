Shader "ZeroEngine/BodyVisuals/PixelIcePuddle"
{
    Properties
    {
        _Color ("Tint", Color) = (1,1,1,1)
        _PixelScale ("Grid cells", Vector) = (8, 4, 0, 0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        Pass
        {
            Name "PixelIcePuddle"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float4 _PixelScale;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 worldXY : TEXCOORD1;
                half4 color : COLOR;
            };

            Varyings vert(Attributes i)
            {
                Varyings o;
                float3 wp = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(wp);
                o.uv = i.uv;
                o.worldXY = wp.xy;
                o.color = i.color * _Color;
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

            half4 frag(Varyings i) : SV_Target
            {
                half a = saturate(i.color.a);
                clip(a - 0.02);

                // Discrete 16-PPU world-locked pixel ice crumbs & subtle dark-cool deck frost specks
                // (never forms a glowing continuous horizontal bar along the floor!).
                float2 grid = clamp(_PixelScale.xy, float2(6.0, 3.0), float2(12.0, 6.0));
                float2 cell = floor(saturate(i.uv) * grid);
                float2 qUV = (cell + 0.5) / grid;
                float2 p = (qUV - 0.5) * 2.0;

                float2 worldPx = floor(i.worldXY * 16.0);
                float r2 = dot(p, p);
                if (r2 > 0.92) return 0;

                // Sparse scattered micro-chips & frost grains rather than a solid filled oval.
                float grain = hash12(worldPx * 0.73 + cell * 1.91);
                float radialKeep = saturate((0.92 - r2) / 0.72);
                float mask = radialKeep * (0.42 + grain * 0.85);
                if (mask < 0.56) return 0;

                // Bayer 4x4 pixel-by-pixel evaporation in melt tail.
                float lifeCov = a > 0.68 ? 1.0 : saturate(a / 0.68);
                if (step(bayer4(worldPx), lifeCov * 1.08) < 0.5) return 0;

                // Dark-cool subtle slate-ice crumbs that sit naturally on dark decks (strictly non-glowing).
                half3 cSlateIce  = SrgbToLinearFast(half3(0.11, 0.24, 0.36));
                half3 cFrostDust = SrgbToLinearFast(half3(0.20, 0.37, 0.49));
                half3 cCrispChip = SrgbToLinearFast(half3(0.34, 0.52, 0.62));

                bool isMicroChip = (grain > 0.74 && r2 < 0.52);
                half3 col = isMicroChip ? cCrispChip : (grain > 0.48 ? cFrostDust : cSlateIce);
                col = min(col, half3(0.22, 0.34, 0.43));

                half outA = saturate((isMicroChip ? 0.52h : 0.24h) * saturate(a * 1.15h));
                return half4(col, outA);
            }
            ENDHLSL
        }
    }
}
