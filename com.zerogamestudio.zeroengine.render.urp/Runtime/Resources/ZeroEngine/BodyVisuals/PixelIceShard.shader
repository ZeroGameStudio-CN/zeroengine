Shader "ZeroEngine/BodyVisuals/PixelIceShard"
{
    Properties
    {
        _Color ("Tint", Color) = (1,1,1,1)
        _PixelDensity ("World pixels per unit", Float) = 16
        _GlowBoost ("Frost highlight boost", Range(0.5,2.2)) = 1.05
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        Pass
        {
            Name "PixelIceShard"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _PixelDensity;
                float _GlowBoost;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 normalWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                half4 color : COLOR;
            };

            Varyings vert(Attributes i)
            {
                Varyings o;
                float3 wp = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(wp);
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                o.uv = i.uv;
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

            half4 frag(Varyings i) : SV_Target
            {
                half a = saturate(i.color.a);
                clip(a - 0.015);

                float nLen = dot(i.normalWS, i.normalWS);
                half vLuma = dot(saturate(i.color.rgb), half3(0.28h, 0.50h, 0.22h));

                // Impact flash & shockwave ring meshes carry no vertex normal stream (nLen == 0).
                bool isFlatEffect = (nLen < 0.01);
                if (isFlatEffect)
                {
                    half3 frostPuff = lerp(SrgbToLinearFast(half3(0.60, 0.85, 0.96)), SrgbToLinearFast(half3(0.88, 0.96, 1.00)), saturate(vLuma));
                    return half4(frostPuff, saturate(a * 0.65));
                }

                // Stylized 4-step solid cel-shaded pixel-art ice rocks & snow flecks (melts via SizeOverLifetime).
                float3 n = normalize(i.normalWS);
                if (n.z < 0.0) n = -n;
                float3 keyDir = normalize(float3(-0.58, 0.74, 0.35));

                float diff = saturate(dot(n, keyDir) * 0.55 + 0.45);
                float grainScale = clamp(_PixelDensity * 0.375, 4.0, 12.0);
                float grain = hash12(floor(i.uv * grainScale + n.xy * 3.0));
                float shade = saturate(diff * 0.78 + vLuma * 0.14 + (grain - 0.5) * 0.08) * clamp(_GlowBoost, 0.75, 1.20);
                float rimeEdge = saturate(1.0 - abs(n.z));

                // Grounded non-emissive 4-step cel palette strictly below URP Bloom.
                half3 cDeepIce   = SrgbToLinearFast(half3(0.11, 0.30, 0.50));
                half3 cEdgeBlue  = SrgbToLinearFast(half3(0.16, 0.42, 0.64));
                half3 cBodyCyan  = SrgbToLinearFast(half3(0.28, 0.55, 0.74));
                half3 cFrostSky  = SrgbToLinearFast(half3(0.47, 0.69, 0.80));
                half3 cSnowWhite = SrgbToLinearFast(half3(0.66, 0.80, 0.86));

                half3 col = shade > 0.77 ? cSnowWhite
                          : (shade > 0.50 ? cFrostSky
                          : (shade > 0.25 ? cBodyCyan : cEdgeBlue));

                // Crisp snow highlight on lit top-left rim vs deep-ice outline on shaded bottom-right rim for deck grounding.
                if (rimeEdge > 0.56)
                    col = diff > 0.48 ? cSnowWhite : cDeepIce;

                // Bright small frost flecks read as crisp snowy pixel ice chips.
                if (vLuma > 0.88h) col = cSnowWhite;

                // Subtle ColorOverLifetime cooling as chunks settle onto the dark deck.
                half settleTint = lerp(0.84h, 1.0h, saturate(vLuma * 1.12h));
                col = min(col * settleTint, half3(0.45, 0.60, 0.69));

                half iceAlpha = vLuma > 0.88h ? 0.96h : (shade > 0.48 ? 0.94h : 0.90h);
                return half4(col, saturate(saturate(a * 1.35h) * iceAlpha));
            }
            ENDHLSL
        }
    }
}
