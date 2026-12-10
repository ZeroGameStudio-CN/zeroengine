Shader "ZeroEngine/BodyVisuals/EntityBodySpecks"
{
    Properties
    {
        [HideInInspector] _VisualPaletteMode ("Palette mode", Float) = 0
        [HideInInspector] _VisualPaletteInk ("Palette ink", Vector) = (.2,.22,.25,1)

        _Tint ("Color", Color) = (0.72,0.91,1,0.9)
        _Intensity ("Brightness", Float) = 1
        _Opacity ("Opacity", Float) = 1
        _Snow ("Snowflake", Float) = 1
        [HideInInspector] _Blood ("Blood drop", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "CanUseSpriteAtlas"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        Pass
        {
            Name "EntityBodySpecks"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.zerogamestudio.zeroengine.render/Runtime/Shaders/VisualPalette.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float _VisualPaletteMode;
                half4 _VisualPaletteInk;
                half4 _Tint;
                float _Intensity, _Opacity, _Snow, _Blood;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };

            half3 SrgbToShader(half3 c)
            {
                #if defined(UNITY_COLORSPACE_GAMMA)
                    return c;
                #else
                    return c * (c * (c * 0.305306011h + 0.682171111h) + 0.012522878h);
                #endif
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                output.color = input.color;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                // Blood takes precedence over default _Snow=1 so blood drops are never hijacked by snow.
                // Retains discrete 9x7 / 3x4 hard-cell blood glyphs for callers using BodyStatusSpecks directly.
                if (_Blood > 0.5)
                {
                    float frame = min(floor(input.color.g * 4), 3);
                    float2 grid = input.color.b > .5 ? float2(9, 7) : float2(3, 4);
                    float2 cell = floor(min(input.uv, 0.999) * grid);
                    float shape, core;
                    if (input.color.b > .5)
                    {
                        float reach = frame < 1 ? 4 : frame < 2 ? 6 : 8;
                        float baseCluster = step(1, cell.x) * step(cell.x, 4) * step(1, cell.y) * step(cell.y, 3);
                        float middle = step(4, cell.x) * step(cell.x, 6) * step(2, cell.y) * step(cell.y, 4);
                        float tip = step(7, cell.x) * step(3, cell.y) * step(cell.y, 4);
                        float fork = step(5, cell.x) * step(cell.x, 6) * step(5, cell.y) * step(cell.y, 5);
                        float lower = step(3, cell.x) * step(cell.x, 4) * step(cell.y, 0);
                        shape = max(max(baseCluster, middle), max(tip, max(fork, lower))) * step(cell.x, reach);
                        float fleck = frac(sin(dot(cell, float2(12.9898, 78.233)) + input.color.r * 17) * 43758.5453);
                        shape *= frame < 3 ? 1 : step(.35, fleck);
                        core = step(abs(cell.y - (cell.x < 4 ? 2 : 3)), .1);
                    }
                    else
                    {
                        shape = step(abs(cell.x - 1) + abs(cell.y - 1.5), 1.5);
                        core = step(cell.x, .5);
                    }
                    half3 bloodColor = saturate(_Tint.rgb * lerp(.72, 1.32, core));
                    return half4(ZEVisualColor(bloodColor * _Intensity, _VisualPaletteMode, _VisualPaletteInk.rgb),
                        shape * input.color.a * _Tint.a * _Opacity);
                }

                if (_Snow > 0.5)
                {
                    // Crisp 5x5 pixel-art twinkling diamond & crystal chip with dark cyan bevel + white glint
                    float seed = input.color.r;
                    float age = input.color.g;
                    float2 cell = floor(min(input.uv, 0.999) * 5.0) - 2.0;
                    float m = abs(cell.x) + abs(cell.y);
                    float shape = 0.0;
                    float isCore = 0.0;
                    float isDark = 0.0;
                    if (seed < 0.45)
                    {
                        float twinkle = step(0.5, frac(age * 3.0 + seed * 5.0));
                        float arm = (abs(cell.x) < 0.1 && abs(cell.y) <= (twinkle > 0.5 ? 2.1 : 1.1)) ||
                                    (abs(cell.y) < 0.1 && abs(cell.x) <= (twinkle > 0.5 ? 2.1 : 1.1)) ? 1.0 : 0.0;
                        shape = max(arm, step(m, 1.1));
                        isCore = step(m, 0.1);
                        isDark = step(1.5, m) * step(0.0, cell.x - cell.y);
                    }
                    else
                    {
                        float diag = abs(cell.x + cell.y * (seed < 0.72 ? 0.5 : -0.5));
                        shape = step(diag, 1.05) * step(abs(cell.y), 1.6);
                        isCore = step(cell.y, 1.1) * step(0.0, cell.y) * step(cell.x, 0.1);
                        isDark = step(0.5, cell.x) + step(cell.y, -0.5);
                    }
                    if (shape < 0.5) return 0;
                    half3 cDeep   = SrgbToShader(half3(0.09, 0.40, 0.68));
                    half3 cMid    = SrgbToShader(half3(0.36, 0.82, 0.96));
                    half3 cBright = half3(0.74, 0.94, 1.06);
                    half3 col = isCore > 0.5 ? cBright : (isDark > 0.5 ? cDeep : cMid);
                    return half4(col * clamp(_Intensity, 0.0, 2.0), input.color.a * _Opacity * 0.96 * step(0.001, _Intensity));
                }

                // Burning rising pixel embers (compact hard-edged 3x5 spark with subtle crimson tail sway)
                float2 cell = floor(min(input.uv, 0.999) * float2(3, 5));
                float drift = input.color.r > 0.5 ? 2.0 : 0.0;
                float head = step(abs(cell.x - 1.0), 0.1) * step(3.0, cell.y) * step(cell.y, 4.0);
                float body = step(abs(cell.x - 1.0), 0.1) * step(2.0, cell.y) * step(cell.y, 2.0);
                float tail = step(abs(cell.x - (input.color.a > 0.72 ? drift : 1.0)), 0.1) * step(1.0, cell.y) * step(cell.y, 1.0) * step(0.45, input.color.a);
                float shape = max(max(head, body), tail);
                if (shape < 0.5) return 0;

                half3 cCore = half3(1.02, 0.80, 0.22);
                half3 cMid  = SrgbToShader(half3(1.00, 0.48, 0.05));
                half3 cTail = SrgbToShader(half3(0.84, 0.14, 0.02));
                half3 col = head > 0.5 ? cCore : (body > 0.5 ? cMid : cTail);
                return half4(col * clamp(_Intensity, 0.0, 1.65), saturate(input.color.a * _Opacity * step(0.001, _Intensity)));
            }
            ENDHLSL
        }
    }
}
