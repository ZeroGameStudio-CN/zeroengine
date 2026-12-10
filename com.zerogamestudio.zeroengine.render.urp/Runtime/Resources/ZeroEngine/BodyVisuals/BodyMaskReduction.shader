Shader "Hidden/ZeroEngine/BodyVisuals/BodyMaskReduction"
{
    Properties { _MainTex ("Source", 2D) = "black" {} }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);
        float4 _MainTex_TexelSize;

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 uv : TEXCOORD0;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        Varyings vert(Attributes input)
        {
            Varyings output;
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            output.uv = input.uv;
            return output;
        }

        float4 EncodeTiles(Varyings input) : SV_Target
        {
            const int blockSize = 16;
            float2 size = _MainTex_TexelSize.zw;
            float2 tileCount = ceil(size / blockSize);
            float2 first = floor(input.uv * tileCount) * blockSize;
            float4 bounds = 0;
            // R/G encode the inverted minima so both directions use max reduction.
            [loop] for (int y = 0; y < blockSize; ++y)
            {
                [loop] for (int x = 0; x < blockSize; ++x)
                {
                    float2 samplePixel = first + float2(x, y) + 0.5;
                    if (any(samplePixel >= size)) continue;
                    float2 uv = samplePixel / size;
                    float opaque = step(0.5, SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0).a);
                    bounds = max(bounds, float4(1 - uv, uv) * opaque);
                }
            }
            return bounds;
        }

        float4 MergeTiles(Varyings input) : SV_Target
        {
            float2 size = _MainTex_TexelSize.zw;
            float4 bounds = 0;
            [loop] for (int y = 0; y < (int)size.y; ++y)
            {
                [loop] for (int x = 0; x < (int)size.x; ++x)
                {
                    float2 uv = (float2(x, y) + 0.5) / size;
                    bounds = max(bounds, SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0));
                }
            }
            return bounds;
        }
        ENDHLSL

        Pass
        {
            Name "EncodeTiles"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment EncodeTiles
            ENDHLSL
        }

        Pass
        {
            Name "MergeTiles"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment MergeTiles
            ENDHLSL
        }
    }
}
