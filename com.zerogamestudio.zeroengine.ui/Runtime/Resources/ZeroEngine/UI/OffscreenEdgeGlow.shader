Shader "ZeroEngine/UI/OffscreenEdgeGlow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        // Neutral white default so UGUI Image vertex color drives exact semantic hues (Amber-Gold / Ruby-Crimson).
        _Color ("Tint", Color) = (1, 1, 1, 1)
        _EdgeSide ("Edge Side (0=Left,1=Right,2=Bottom,3=Top)", Float) = 1
        _Pulse ("Continuous Wave Phase", Float) = 0
        _Urgency ("Threat Urgency (0-1)", Range(0, 1)) = 0
        _StyleMode ("Style Mode (0=Smooth,1=SciFiScanline)", Float) = 1
        _ArcTightness ("Arc Tightness", Range(0.6, 4.0)) = 1.65
        _ScanlineDensity ("Scanline Density", Range(8, 64)) = 26
        _Intensity ("Glow Intensity", Range(0.2, 2.5)) = 1.0
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }
    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "False"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        // Luminous non-occluding additive bezel wash; works identically in Built-in RP and URP.
        Blend SrcAlpha One
        ColorMask [_ColorMask]

        Pass
        {
            Name "OffscreenEdgeGlow"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 worldPos : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            fixed4 _Color;
            float4 _ClipRect;
            float _EdgeSide;
            float _Pulse;
            float _Urgency;
            float _StyleMode;
            float _ArcTightness;
            float _ScanlineDensity;
            float _Intensity;

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.worldPos = v.vertex;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color;
                return o;
            }

            fixed4 frag(v2f input) : SV_Target
            {
                float depth;
                float along;
                if (_EdgeSide < 0.5)
                {
                    depth = input.uv.x;
                    along = input.uv.y * 2.0 - 1.0;
                }
                else if (_EdgeSide < 1.5)
                {
                    depth = 1.0 - input.uv.x;
                    along = input.uv.y * 2.0 - 1.0;
                }
                else if (_EdgeSide < 2.5)
                {
                    depth = input.uv.y;
                    along = input.uv.x * 2.0 - 1.0;
                }
                else
                {
                    depth = 1.0 - input.uv.y;
                    along = input.uv.x * 2.0 - 1.0;
                }

                float urgency = saturate(_Urgency);
                bool isSciFi = _StyleMode >= 0.5;
                float aAbs = abs(along);

                // Urgency focuses the arc tightly toward the incoming attack vector.
                float tightness = lerp(_ArcTightness, _ArcTightness + 0.85, urgency);
                float alongEnv = pow(saturate(1.0 - aAbs), tightness);

                // 1) Crisp 1.5-2px luminous hot core flush against the screen bezel
                float coreSharpness = lerp(38.0, 26.0, urgency);
                float coreEnv = pow(saturate(1.0 - aAbs * lerp(1.10, 1.32, urgency)), 1.35);
                float coreStrip = exp(-depth * coreSharpness) * coreEnv;

                // 2) Richly saturated 12-18px color ribbon right inside the bezel
                float colorRibbon = exp(-depth * lerp(6.6, 5.4, urgency)) * alongEnv * lerp(0.60, 0.76, urgency);

                // 3) Silky arched inward vignette tail fading cleanly before inner quad edge
                float archDepth = depth / max(0.18, alongEnv);
                float softTail = exp(-lerp(4.1, 3.5, urgency) * archDepth) * alongEnv * lerp(0.38, 0.50, urgency);

                // 4) Phase-continuous inward warning wave (_Pulse pre-integrated on CPU, zero phase jump)
                float wave1Pos = frac(_Pulse);
                float waveWidth = lerp(0.085, 0.055, urgency);
                float wave1 = exp(-pow((depth - wave1Pos * 0.76) / waveWidth, 2.0))
                    * (1.0 - wave1Pos) * alongEnv * lerp(0.32, 0.56, urgency);

                float wave2Pos = frac(_Pulse + 0.5);
                float wave2 = exp(-pow((depth - wave2Pos * 0.72) / (waveWidth * 0.85), 2.0))
                    * (1.0 - wave2Pos) * alongEnv * (0.38 * smoothstep(0.35, 0.95, urgency));

                float patternMod = 1.0;
                float techTicks = 0.0;
                if (isSciFi)
                {
                    float scanContrast = lerp(0.05, 0.13, urgency);
                    patternMod = (1.0 - scanContrast) + scanContrast * sin((along * _ScanlineDensity + depth * 7.0) * 3.14159265);

                    float tickGate = smoothstep(0.28, 0.82, urgency);
                    float tickMask = smoothstep(0.025, 0.06, depth) * (1.0 - smoothstep(0.11, 0.17, depth));
                    float tickPhase = abs(frac(along * 11.0 + 0.5) - 0.5);
                    float tickLine = 1.0 - smoothstep(0.04, 0.12, tickPhase);
                    techTicks = tickGate * tickMask * tickLine * pow(saturate(1.0 - aAbs * 1.18), 1.65) * 0.42;
                }

                float innerFade = 1.0 - smoothstep(0.72, 1.0, depth);
                float energy = (colorRibbon * patternMod + softTail + coreStrip * lerp(1.05, 1.38, urgency) + (wave1 + wave2) * patternMod + techTicks) * innerFade;
                float alpha = saturate(energy * _Intensity);

                // Hue-preserving luminous core: warm amber-gold keeps golden core, crimson keeps ruby-rose core.
                half3 baseRgb = input.color.rgb;
                half3 tintedHotCore = saturate(baseRgb * 0.62 + half3(0.50, 0.48, 0.44));
                float hotMix = saturate(coreStrip * lerp(0.42, 0.64, urgency) + techTicks * 0.35);
                half3 rgb = lerp(baseRgb, tintedHotCore, hotMix);
                fixed4 color = fixed4(rgb, alpha * input.color.a);

                #ifdef UNITY_UI_CLIP_RECT
                color.a *= UnityGet2DClipping(input.worldPos.xy, _ClipRect);
                #endif
                #ifdef UNITY_UI_ALPHACLIP
                clip(color.a - 0.001);
                #endif
                return color;
            }
            ENDCG
        }
    }
}
