Shader "Hidden/ZeroEngine/Blood/Pixel16"
{
    Properties
    {
        _Ink ("Coverage and impact timing", 2D) = "black" {}
        _DecalParams ("Kind, seed, variation, spread", Vector) = (0,1,0,1)
        _DecalTiming ("Age, opacity, run, direction", Vector) = (0,1,0,1)
        _WallClipRect ("Surface bounds", Vector) = (-100000,-100000,100000,100000)
        _QuadSize ("Engine dimensions", Vector) = (1,1,0,0)
        _WallDepthParams ("WallDepthMeters DepthFactor01 PaletteOverride FadeEnd", Vector) = (0,0,0,18)
        _PigmentColor ("Fluid pigment RGB and respect-global-ink A", Vector) = (1,0.012,0.016,1)
        _FlightProgress ("Time of flight", Float) = -1
        _Trail ("Velocity trail in pixels, width, breakup", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-100"
               "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off
            Offset -2,-2
            ZWrite Off
            ZTest LEqual
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma target 3.0
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float _ZeroBloodPalette;

            TEXTURE2D(_Ink);
            SAMPLER(sampler_Ink);
            CBUFFER_START(UnityPerMaterial)
                float4 _DecalParams, _DecalTiming, _WallClipRect, _QuadSize, _WallDepthParams, _Trail, _PigmentColor;
                float4 _Ink_TexelSize;
                float _FlightProgress;
            CBUFFER_END

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 world : TEXCOORD1;
                float fogFactor : TEXCOORD2;
                half4 color : COLOR;
            };

            Varyings Vert(float3 vertex : POSITION, float2 uv : TEXCOORD0, half4 color : COLOR)
            {
                Varyings o;
                float3 p = vertex;
                if (abs(_DecalParams.x - 1.0) < 0.1)
                    p.xy *= (_Ink_TexelSize.zw / 16.0) / max(_QuadSize.xy, 0.01);
                o.world = TransformObjectToWorld(p);
                o.pos = TransformWorldToHClip(o.world);
                o.uv = uv;
                o.fogFactor = ComputeFogFactor(o.pos.z);
                o.color = color;
                return o;
            }

            float Grain(float2 p)
            {
                float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            half3 ResolveFluidColor(half tone, half4 pigment, bool isInk)
            {
                if (pigment.a > 0.5 && isInk)
                {
                    half ink = saturate(tone * 1.15);
                    return half3(ink * 0.036, ink * 0.072, ink * 0.152);
                }
                return pigment.rgb * tone;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 uv = saturate(i.uv);
                float alpha = _DecalTiming.y;
                float tone = 0.39;
                int kind = (int)round(_DecalParams.x);
                bool isInk = (_WallDepthParams.z > 0.5) || (_WallDepthParams.z >= -0.5 && _ZeroBloodPalette > 0.5);

                if (kind == 5)
                {
                    // Airborne droplets pass per-vertex pigment tint in vertex color (RGB=pigment, A=respectsInk)
                    // so Blood and Oil droplets share one dynamic airborne mesh with zero extra draw calls.
                    half4 dropPigment = (i.color.r + i.color.g + i.color.b) > 0.001 ? i.color : (half4)_PigmentColor;
                    half3 airCol = MixFog(ResolveFluidColor(i.uv.x, dropPigment, isInk), i.fogFactor);
                    return half4(airCol, saturate(i.uv.y));
                }

                if (kind == 1)
                {
                    clip(min(i.world.xy - _WallClipRect.xy, _WallClipRect.zw - i.world.xy));
                    float4 drop = SAMPLE_TEXTURE2D(_Ink, sampler_Ink, uv);
                    clip(drop.a - 0.01);
                    float arrival = _FlightProgress >= 0.0 ? _FlightProgress : _DecalParams.w;
                    clip(arrival - drop.g);
                    clip(_DecalTiming.z - drop.b);
                    float wallDepth = max(0.0, _WallDepthParams.x);
                    float fadeEnd = _WallDepthParams.w > 0.5 ? _WallDepthParams.w : 18.0;
                    float nearShoulder = 1.0 - smoothstep(2.0, fadeEnd, wallDepth);
                    float depthDim = lerp(0.56, 1.0, nearShoulder);
                    float depthAlpha = lerp(0.68, 1.0, nearShoulder);
                    // Wet spots deepen together as their deposits overlap.
                    tone = lerp(0.34, 0.16, drop.r) * lerp(1.0, 0.68, _DecalTiming.x) * depthDim;
                    alpha *= drop.a * depthAlpha;
                }
                else if (kind == 2)
                {
                    if (_DecalTiming.w < 0.0) uv.x = 1.0 - uv.x;
                    if (_DecalParams.z > 0.5) uv.y = 1.0 - uv.y;
                    float2 cell = min(floor(uv * float2(16.0, 8.0)), float2(15.0, 7.0));
                    float grade = SAMPLE_TEXTURE2D(_Ink, sampler_Ink, uv).r;
                    clip(grade - 0.01);
                    float grain = Grain(cell + _DecalParams.y);
                    clip(alpha + 0.22 - grain);
                    tone = lerp(0.31, 0.43, grain) * lerp(1.0, 0.74, _DecalTiming.x);
                    alpha *= grade > 0.59 ? 1.0 : 0.78;
                }
                else
                {
                    // Short trajectory segment rasterized in whole pixels.
                    float2 p = floor(uv * 16.0) - float2(8.0, 8.0);
                    if (_Trail.z >= 0.72) p += 0.5;
                    float2 tail = _Trail.xy;
                    float u = saturate(dot(p, tail) / max(0.02, dot(tail, tail)));
                    float2 q = p - tail * u;
                    float radius = _Trail.z * (1.0 - 0.61 * u);
                    clip(radius * radius - dot(q, q));
                    if (u > 0.5 && u < 0.79 && _Trail.w > 0.54) discard;
                    tone = _DecalParams.z;
                }

                half3 col = MixFog(ResolveFluidColor(tone, (half4)_PigmentColor, isInk), i.fogFactor);
                return half4(col, saturate(alpha));
            }
            ENDHLSL
        }
    }
}
