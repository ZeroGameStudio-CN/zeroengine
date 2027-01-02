// URP SRP-Batcher palette adapter preserving premultiplied Sprites/Default output (including non-sprite renderers).
Shader "Hidden/ZeroEngine/Palette/Sprite"
{
    Properties
    {
        [HideInInspector] _VisualPaletteMode ("Palette mode", Float) = 0
        [HideInInspector] _VisualPaletteInk ("Palette ink", Vector) = (.2,.22,.25,1)
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        [MaterialToggle] PixelSnap ("Pixel snap", Float) = 0
        [HideInInspector] _RendererColor ("RendererColor", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
        [PerRendererData] _AlphaTex ("External Alpha", 2D) = "white" {}
        [PerRendererData] _EnableExternalAlpha ("Enable External Alpha", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "CanUseSpriteAtlas" = "True"
            "RenderPipeline" = "UniversalPipeline"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma vertex SpriteVert
            #pragma fragment SpriteFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_local_vertex _ PIXELSNAP_ON
            #pragma multi_compile _ ETC1_EXTERNAL_ALPHA
            #pragma multi_compile _ SKINNED_SPRITE

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_AlphaTex);
            SAMPLER(sampler_AlphaTex);

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _EnableExternalAlpha;
                half _VisualPaletteMode;
                half4 _VisualPaletteInk;
            CBUFFER_END

            #define ZEROENGINE_VISUAL_PALETTE_IN_CBUFFER
            #include "Packages/com.zerogamestudio.zeroengine.render/Runtime/Shaders/VisualPaletteMaterial.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                half4 color       : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_SKINNED_VERTEX_INPUTS
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                half4 color       : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings SpriteVert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                #if UNITY_VERSION < 60070000
                    SetUpSpriteInstanceProperties();
                #endif

                bool hasSpritePerDraw = any(unity_SpriteProps.xy != 0.0h);
                if (hasSpritePerDraw)
                {
                    UNITY_SKINNED_VERTEX_COMPUTE(input);
                }
                half2 spriteFlip = hasSpritePerDraw ? unity_SpriteProps.xy : half2(1.0h, 1.0h);
                half4 spriteColor = hasSpritePerDraw ? unity_SpriteColor : half4(1.0h, 1.0h, 1.0h, 1.0h);

                input.positionOS = UnityFlipSprite(input.positionOS, spriteFlip);
                output.positionCS = TransformObjectToHClip(input.positionOS);
                #ifdef PIXELSNAP_ON
                    float2 hpc = _ScreenParams.xy * 0.5f;
                    float2 pixelPos = round((output.positionCS.xy / output.positionCS.w) * hpc);
                    output.positionCS.xy = pixelPos / hpc * output.positionCS.w;
                #endif
                output.uv = input.uv;
                output.color = input.color * _Color * spriteColor;
                return output;
            }

            half4 SpriteFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                half4 col = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                #ifdef ETC1_EXTERNAL_ALPHA
                    half4 alphaTex = SAMPLE_TEXTURE2D(_AlphaTex, sampler_AlphaTex, input.uv);
                    col.a = lerp(col.a, alphaTex.r, _EnableExternalAlpha);
                #endif
                col *= input.color;
                col.rgb *= col.a;
                return ZEVisualMaterialColor(col);
            }
            ENDHLSL
        }
    }
}
