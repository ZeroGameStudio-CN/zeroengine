Shader "ZeroEngine/UI/NodeGraphDisplayEmission"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _GlowRadius ("Emission Spread", Range(0.01,0.08)) = 0.045
        _GlowStrength ("Emission Strength", Range(0,5)) = 3.25
        _ZENodeGraphTime ("NodeGraph Time", Float) = 0
        [HideInInspector] _NodeGraphConnectionFlow ("Connection UV Support", Float) = 1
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
                float4 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float4 uv : TEXCOORD0;
                float4 mask : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            sampler2D _MainTex;
            fixed4 _Color, _TextureSampleAdd;
            float4 _ClipRect;
            float _UIMaskSoftnessX, _UIMaskSoftnessY;
            float _GlowRadius, _GlowStrength;
            float _ZENodeGraphTime;
            static const float ClusterLearnedRate = .44;
            static const float ClusterTravelStart = -.20;
            static const float ClusterTravelEnd = 1.30;
            static const float ClusterTravelCycle = .80;
            static const float ClusterHoverStart = -.14;
            static const float ClusterHoverEnd = 1.18;
            static const float ClusterHoverSeconds = .56;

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

            fixed4 SampleFrame(float2 uv)
            {
                float inside = step(0, uv.x) * step(uv.x, 1) * step(0, uv.y) * step(uv.y, 1);
                return (tex2D(_MainTex, saturate(uv)) + _TextureSampleAdd) * inside;
            }

            float3 BrightFrame(float2 uv)
            {
                fixed4 source = SampleFrame(uv);
                float light = max(source.r, max(source.g, source.b));
                return source.rgb * source.a * smoothstep(.35, .7, light);
            }

            fixed4 ClusterSignal(float4 uv, fixed4 tint)
            {
                bool frontier = uv.w > 5.5;
                float cycle = frac(_ZENodeGraphTime * (frontier ? .40 : ClusterLearnedRate) + uv.x);
                float head, envelope = 1;
                if (frontier)
                {
                    head = lerp(-.10, .48, saturate(cycle / .66));
                    envelope = 1 - smoothstep(.35, .68, cycle);
                }
                else head = lerp(ClusterTravelStart, ClusterTravelEnd, saturate(cycle / ClusterTravelCycle));

                float behind = head - uv.z;
                float hot = 1 - smoothstep(.012, frontier ? .10 : .095, abs(behind));
                float tail = smoothstep(-.015, .07, behind) * (1 - smoothstep(.08, frontier ? .24 : .36, behind));
                float cross = abs(2 * uv.y - 1);
                float haze = exp(-cross * cross * 4) * (1 - smoothstep(.72, 1, cross));
                float core = exp(-cross * cross * 28);
                tint.rgb = lerp(tint.rgb, float3(1, .98, .92), hot * core * .88);
                tint.a *= saturate(hot * (.70 * haze + .78 * core) + tail * (.20 * haze + .56 * core)) * envelope;
                return tint;
            }

            fixed4 ClusterAffordableRing(float4 uv, fixed4 tint)
            {
                float cross = abs(2 * uv.y - 1);
                float profile = exp(-cross * cross * 9.0) * (1 - smoothstep(.75, 1, cross));
                float breath = .38 + .38 * sin(_ZENodeGraphTime * 2.5 + uv.x * 6.2831853);
                float orbit = .72 + .28 * sin((uv.z - _ZENodeGraphTime * .24 + uv.x) * 12.5663706);
                tint.rgb = lerp(tint.rgb, float3(.86, 1, .98), profile * orbit * .35);
                tint.a *= profile * breath * orbit;
                return tint;
            }

            fixed4 ClusterMasteryRing(float4 uv, fixed4 tint)
            {
                float cross = abs(2 * uv.y - 1);
                float core = exp(-cross * cross * 16.0);
                float soft = exp(-cross * cross * 4.5) * (1 - smoothstep(.78, 1, cross));
                float head = frac(_ZENodeGraphTime * .17 + uv.x);
                float wrap = abs(frac(uv.z - head + .5) - .5);
                float glint = exp(-wrap * wrap / (.095 * .095));
                float wrap2 = abs(frac(uv.z - head) - .5);
                float echo = exp(-wrap2 * wrap2 / (.12 * .12)) * .45;
                float shine = saturate(glint + echo);
                tint.rgb = lerp(tint.rgb, float3(1, .97, .86), shine * core * .75);
                tint.a *= (soft * .28 + core * .46) * (.28 + .72 * shine);
                return tint;
            }

            float RankGlint(float position, float age)
            {
                float progress = saturate(age / .32);
                float envelope = smoothstep(0, .17, progress) * (1 - smoothstep(.62, 1, progress));
                float head = lerp(-.06, 1.06, progress);
                return (1 - smoothstep(.045, .31, abs(position - head))) * envelope;
            }

            fixed4 ClusterRankSignal(float4 uv, fixed4 tint)
            {
                float endpointCycle = ClusterTravelCycle * (uv.z - ClusterTravelStart) /
                    (ClusterTravelEnd - ClusterTravelStart);
                float age = frac(_ZENodeGraphTime * ClusterLearnedRate + uv.x - endpointCycle) / ClusterLearnedRate;
                if (uv.w > 8.5)
                {
                    float arrival = ClusterHoverSeconds * (1 - ClusterHoverStart) / (ClusterHoverEnd - ClusterHoverStart);
                    age = _ZENodeGraphTime - uv.x - arrival;
                }
                tint.a *= RankGlint(uv.y, age);
                return tint;
            }

            fixed4 ClusterHoverSignal(float4 uv, fixed4 tint)
            {
                bool frontier = uv.w > 10.5;
                float age = _ZENodeGraphTime - uv.x;
                float progress = saturate(age / (frontier ? .44 : ClusterHoverSeconds));
                float head = lerp(ClusterHoverStart, frontier ? .50 : ClusterHoverEnd, progress);
                float envelope = smoothstep(0, .14, progress) * (1 - smoothstep(.71, 1, progress));
                float spot = 1 - smoothstep(.025, .19, abs(uv.z - head));
                float feather = 1 - smoothstep(.30, 1, abs(2 * uv.y - 1));
                tint.a *= spot * envelope * feather;
                return tint;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                if (i.uv.w > .5)
                {
                    fixed4 rail = i.color;
                    if (i.uv.w > 12.5)
                        rail = ClusterMasteryRing(i.uv, rail);
                    else if (i.uv.w > 11.5)
                        rail = ClusterAffordableRing(i.uv, rail);
                    else if (i.uv.w > 9.5)
                        rail = ClusterHoverSignal(i.uv, rail);
                    else if (i.uv.w > 7.5)
                        rail = ClusterRankSignal(i.uv, rail);
                    else if (i.uv.w > 4.5)
                        rail = ClusterSignal(i.uv, rail);
                    else if (i.uv.w > 1.5)
                    {
                        float cross = (i.uv.y - .5) * 2;
                        float soft = exp(-cross * cross * 6) * (1 - smoothstep(.72, 1, abs(cross)));
                        float core = exp(-cross * cross * 65);
                        float cycle = frac(i.uv.x - _ZENodeGraphTime * .28);
                        float packet = smoothstep(0, .14, cycle) * (1 - smoothstep(.17, .23, cycle));
                        float pulse = packet;
                        if (i.uv.w > 3.5)
                        {
                            float head = 1 - abs(2 * frac(_ZENodeGraphTime * .22 + i.uv.x) - 1);
                            packet = 1 - smoothstep(.015, .15, abs(i.uv.z - head));
                            pulse = packet;
                        }
                        else if (i.uv.w > 2.5)
                        {
                            pulse = (.35 + .25 * sin(_ZENodeGraphTime * 1.6 + i.uv.x * 6.2831853))
                                * pow(saturate(1 - i.uv.z / .42), 2);
                        }
                        rail.rgb = lerp(rail.rgb, 1, core * packet * .45);
                        rail.a *= pulse * (soft * .38 + core * .62);
                    }
                    #ifdef UNITY_UI_CLIP_RECT
                    half2 railCoverage = saturate((_ClipRect.zw - _ClipRect.xy - abs(i.mask.xy)) * i.mask.zw);
                    rail.a *= railCoverage.x * railCoverage.y;
                    #endif
                    #ifdef UNITY_UI_ALPHACLIP
                    clip(rail.a - .001);
                    #endif
                    return rail;
                }

                float r = _GlowRadius;
                float3 glow = BrightFrame(i.uv.xy) * 4;
                glow += (BrightFrame(i.uv.xy + float2(r,0)) + BrightFrame(i.uv.xy - float2(r,0))
                    + BrightFrame(i.uv.xy + float2(0,r)) + BrightFrame(i.uv.xy - float2(0,r))) * 2;
                glow += BrightFrame(i.uv.xy + float2(r,r)) + BrightFrame(i.uv.xy + float2(-r,r))
                    + BrightFrame(i.uv.xy + float2(r,-r)) + BrightFrame(i.uv.xy - float2(r,r));
                glow += BrightFrame(i.uv.xy + float2(2*r,0)) + BrightFrame(i.uv.xy - float2(2*r,0))
                    + BrightFrame(i.uv.xy + float2(0,2*r)) + BrightFrame(i.uv.xy - float2(0,2*r));
                float brightness = max(i.color.r, max(i.color.g, i.color.b));
                float emissionGate = smoothstep(.4, .8, brightness);
                glow *= .05 * i.color.rgb * i.color.a * emissionGate;
                float peak = max(glow.r, max(glow.g, glow.b));
                float haloAlpha = saturate(peak * _GlowStrength);
                float3 haloColor = glow / max(peak, .0001);
                fixed4 source = SampleFrame(i.uv.xy);
                fixed4 core = source * i.color;
                float breath = .98 + .02 * sin(_ZENodeGraphTime * 1.25);
                core.rgb *= lerp(1, breath, emissionGate);
                haloAlpha *= lerp(1, breath, emissionGate);
                float alpha = core.a + haloAlpha * (1 - core.a);
                float3 premultiplied = core.rgb * core.a + haloColor * haloAlpha * (1 - core.a);
                fixed4 color = fixed4(premultiplied / max(alpha, .0001), alpha);
                #ifdef UNITY_UI_CLIP_RECT
                half2 maskCoverage = saturate((_ClipRect.zw - _ClipRect.xy - abs(i.mask.xy)) * i.mask.zw);
                color.a *= maskCoverage.x * maskCoverage.y;
                #endif
                #ifdef UNITY_UI_ALPHACLIP
                clip(color.a - .001);
                #endif
                return color;
            }
            ENDCG
        }
    }
}
