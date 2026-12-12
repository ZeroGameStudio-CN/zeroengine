Shader "ZeroEngine/UI/NodeGraphStarfield"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _DeepCoreColor ("Deep Core", Color) = (0.013,0.022,0.032,0.97)
        _DeepEdgeColor ("Deep Edge", Color) = (0.005,0.009,0.015,0.99)
        _GridColor ("Telemetry Grid", Color) = (0.34,0.68,0.74,1)
        _StarWarm ("Warm Star", Color) = (0.98,0.90,0.76,1)
        _StarCool ("Cool Star", Color) = (0.72,0.88,0.98,1)
        _ZENodeGraphTime ("NodeGraph Time", Float) = 0
        _ViewTransform ("View Pan & Zoom", Vector) = (0,0,1,1)
        _ViewportSize ("Viewport Size", Vector) = (1600,900,0.000625,0.001111)
        _FocusData ("Focus World Pos Strength Mode", Vector) = (0,0,0,0)
        _PulseData ("Upgrade Pulse Pos Age Mastery", Vector) = (0,0,-1,0)
        _PulseMeta ("ResetAge Unused Unused Unused", Vector) = (-1,0,0,0)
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
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "PreviewType"="Plane" "CanUseSpriteAtlas"="False" }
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
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]
        Pass
        {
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
                float4 mask : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            fixed4 _Color, _TextureSampleAdd;
            float4 _ClipRect;
            float _UIMaskSoftnessX, _UIMaskSoftnessY;
            float _ZENodeGraphTime;

            float4 _DeepCoreColor, _DeepEdgeColor, _GridColor, _StarWarm, _StarCool;
            float4 _ViewTransform, _ViewportSize, _FocusData, _PulseData, _PulseMeta;

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.color = v.color * _Color;
                o.uv = v.uv;
                float2 pixelSize = o.vertex.w;
                pixelSize /= abs(mul((float2x2)UNITY_MATRIX_P, _ScreenParams.xy));
                float4 clipRect = clamp(_ClipRect, -2e10, 2e10);
                o.mask = float4(v.vertex.xy * 2 - clipRect.xy - clipRect.zw,
                    .25 / (.25 * float2(_UIMaskSoftnessX, _UIMaskSoftnessY) + abs(pixelSize)));
                return o;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float2 Hash22(float2 p)
            {
                float n = Hash21(p);
                return float2(n, Hash21(p + n * 17.31 + 3.17));
            }

            float3 StarLayer(float2 coord, float cellSize, float layerZoom, float density, float brightness, float time)
            {
                float2 gv = coord / cellSize;
                float2 id = floor(gv);
                float2 local = frac(gv) - 0.5;
                float rnd = Hash21(id);
                if (rnd > density) return 0;

                float2 jitter = (Hash22(id + 11.7) - 0.5) * 0.72;
                float2 dPx = (local - jitter) * (cellSize * max(layerZoom, 0.35));
                float pxDist = length(dPx);

                float starMag = saturate((density - rnd) / max(density, 0.001));
                float coreRadius = lerp(0.78, 1.25, starMag);
                float core = exp(-(pxDist * pxDist) / (coreRadius * coreRadius));
                float halo = exp(-(pxDist * pxDist) / (3.4 * 3.4)) * (0.06 + 0.08 * starMag);

                float phase = Hash21(id + 37.2) * 6.2831853;
                float speed = 0.55 + Hash21(id + 71.9) * 1.15;
                float twinkle = 0.68 + 0.32 * sin(time * speed + phase);
                float power = (0.30 + 0.70 * starMag * starMag) * twinkle * brightness;

                float temp = Hash21(id + 93.4);
                float3 tint = lerp(_StarCool.rgb, _StarWarm.rgb, smoothstep(0.25, 0.80, temp));
                tint = lerp(float3(0.92, 0.96, 1.0), tint, 0.45);
                return tint * (core + halo) * power;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 viewSize = max(_ViewportSize.xy, float2(1, 1));
                float2 localPos = (i.uv - 0.5) * viewSize;
                float2 pan = _ViewTransform.xy;
                float zoom = max(_ViewTransform.z, 0.05);
                float relZoom = max(_ViewTransform.w, 0.1);
                float2 worldPos = (localPos - pan) / zoom;
                float time = _ZENodeGraphTime;

                float2 norm = (i.uv - 0.5) * float2(1.04, 1.30);
                float radial = saturate(dot(norm, norm));
                float breath = 1.0 + 0.04 * sin(time * 0.45);
                float3 col = lerp(_DeepCoreColor.rgb * breath, _DeepEdgeColor.rgb, smoothstep(0.0, 0.96, radial));
                float baseAlpha = lerp(_DeepCoreColor.a, _DeepEdgeColor.a, smoothstep(0.0, 0.96, radial));

                float shockwaveGridLift = 0;
                float shockwaveStarLift = 0;
                if (_PulseData.z >= 0.0 && _PulseData.z < 0.78)
                {
                    float t = saturate(_PulseData.z / 0.72);
                    float ease = 1.0 - pow(1.0 - t, 2.75);
                    float3 waveTint = lerp(float3(0.38, 0.96, 0.88), float3(1.0, 0.88, 0.54), saturate(_PulseData.w));
                    float dist = length(worldPos - _PulseData.xy);
                    float radius = lerp(30.0, 204.0, ease);
                    float diff = dist - radius;
                    float fade = 1.0 - smoothstep(0.36, 1.0, t);
                    float razor = exp(-diff * diff / (3.2 * 3.2)) * fade;
                    float harmonic = exp(-diff * diff / (22.0 * 22.0)) * fade;
                    float shimmer = 0.78 + 0.22 * sin(dist * 0.14 - t * 18.0);
                    col += waveTint * (razor * 0.095);
                    shockwaveGridLift = harmonic * shimmer * 10.5;
                    shockwaveStarLift = harmonic * 4.4;
                }

                float resetAge = _PulseMeta.x;
                if (resetAge >= 0.0 && resetAge < 0.60)
                {
                    float rt = saturate(resetAge / 0.54);
                    float rease = 1.0 - pow(1.0 - rt, 2.2);
                    float rfade = sin(rt * 3.14159265);
                    float scanY = lerp(0.96, 0.04, rease);
                    float dy = (i.uv.y - scanY) * viewSize.y;
                    float beam = exp(-dy * dy / (3.0 * 3.0)) * rfade;
                    float glow = exp(-dy * dy / (20.0 * 20.0)) * rfade;
                    col += float3(0.54, 0.88, 0.96) * (beam * 0.22 + glow * 0.032);
                    shockwaveGridLift += glow * 5.2;
                    shockwaveStarLift += glow * 1.8;
                }

                float focusLift = 0;
                if (_FocusData.z > 0.005)
                {
                    float fDist = length(worldPos - _FocusData.xy);
                    float spot = exp(-fDist * fDist / (190.0 * 190.0)) * _FocusData.z;
                    float3 spotColor = _FocusData.w > 1.5 ? float3(0.98, 0.80, 0.46)
                        : _FocusData.w > 0.5 ? float3(0.34, 0.88, 0.82)
                        : float3(0.45, 0.60, 0.72);
                    col += spotColor * spot * 0.062;
                    focusLift = spot * 1.45;
                }

                float gridSpacing = 178.0;
                float2 gridLocal = frac(worldPos / gridSpacing + 0.5) - 0.5;
                float2 gridPx = abs(gridLocal) * gridSpacing * zoom;
                float crossX = exp(-gridPx.y * gridPx.y * 1.8) * (1.0 - smoothstep(3.0, 4.5, gridPx.x));
                float crossY = exp(-gridPx.x * gridPx.x * 1.8) * (1.0 - smoothstep(3.0, 4.5, gridPx.y));
                float worldCross = max(crossX, crossY) * (0.024 + smoothstep(1.08, 1.75, relZoom) * 0.036);

                float subSpacing = 89.0;
                float2 subLocal = frac(worldPos / subSpacing + 0.5) - 0.5;
                float subDist = length(subLocal) * subSpacing * zoom;
                float subDot = exp(-subDist * subDist * 1.25) * smoothstep(1.18, 1.85, relZoom) * 0.030;

                float3 gridTint = lerp(_GridColor.rgb, float3(0.98, 0.88, 0.62), saturate(_PulseData.w) * saturate(shockwaveGridLift * 0.25));
                col += gridTint * (worldCross + subDot) * (1.0 + shockwaveGridLift + focusLift);

                float farZoom = max(lerp(1.0, zoom, 0.16), 0.45);
                float2 farDrift = float2(time * 1.4, -time * 0.6);
                float2 farCoord = (localPos - pan * 0.16) / farZoom + farDrift;
                col += StarLayer(farCoord + float2(17.3, 41.9), 68.0, farZoom, 0.16, 0.28 * (1.0 + shockwaveStarLift * 0.35), time);

                float midZoom = max(lerp(1.0, zoom, 0.48), 0.35);
                float2 midDrift = float2(time * 2.6, -time * 1.1);
                float2 midCoord = (localPos - pan * 0.48) / midZoom + midDrift;
                col += StarLayer(midCoord + float2(83.1, -29.4), 118.0, midZoom, 0.13, 0.40 * (1.0 + shockwaveStarLift * 0.75), time * 1.1 + 4.1);

                fixed4 result = fixed4(max(col, 0), baseAlpha) * i.color;

                #ifdef UNITY_UI_CLIP_RECT
                half2 maskCoverage = saturate((_ClipRect.zw - _ClipRect.xy - abs(i.mask.xy)) * i.mask.zw);
                result.a *= maskCoverage.x * maskCoverage.y;
                #endif
                #ifdef UNITY_UI_ALPHACLIP
                clip(result.a - 0.001);
                #endif
                return result;
            }
            ENDCG
        }
    }
}
