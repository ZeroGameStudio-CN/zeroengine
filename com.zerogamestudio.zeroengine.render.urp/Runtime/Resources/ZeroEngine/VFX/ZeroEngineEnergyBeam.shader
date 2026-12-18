Shader "ZeroEngine/VFX/EnergyBeam2D"
{
    Properties
    {
        [HDR] _CoreColor ("Core HDR Color", Color) = (2.8, 2.05, 2.15, 1)
        [HDR] _MidColor ("Crimson Body HDR Color", Color) = (2.2, 0.14, 0.18, 1)
        _EdgeColor ("Dark Contrast Rim Color", Color) = (0.36, 0.015, 0.035, 1)
        [HDR] _OuterGlowColor ("Outer Additive Glow Color", Color) = (1.35, 0.08, 0.10, 1)
        [HDR] _ImpactColor ("Endpoint Thermal Flare Color", Color) = (3.2, 2.45, 2.25, 1)

        _BeamProfile ("Beam Profile (0=SleekCrimson, 1=OverdriveCrimson)", Float) = 0
        _CoreWidth ("Core Half Width", Range(0.03, 0.35)) = 0.12
        _BodyWidth ("Body Half Width", Range(0.15, 0.65)) = 0.34
        _RimWidth ("Contrast Rim Width", Range(0.0, 0.25)) = 0.11
        _RimAlpha ("Contrast Rim Opacity", Range(0.0, 1.0)) = 0.72
        _OuterGlowStrength ("Outer Glow Strength", Range(0.0, 2.0)) = 0.65

        _FlowSpeed ("Outward Energy Flow Speed", Float) = 26.0
        _PulseFreq ("Harmonic Pulse Frequency", Float) = 22.0
        _PixelResY ("Cross-Section Pixel Quantization", Float) = 18.0
        _PixelLenScale ("World Length Quantization", Float) = 10.0

        // Driven per-instance via MaterialPropertyBlock (caller-clocked)
        _FlowTime ("Caller Clock Time", Float) = 0
        _BeamLength ("Visible Beam Length (WU)", Float) = 50.0
        _OriginRatio ("Origin Position Along UV.x (0..1)", Range(0, 1)) = 0.5
        _StartHit ("Start Endpoint Clipped On Surface (0/1)", Float) = 0
        _EndHit ("End Endpoint Clipped On Surface (0/1)", Float) = 0
        _Ignition ("Ignition Progress (0..1)", Range(0, 1)) = 1
        _Extinguish ("Extinguish Progress (0..1)", Range(0, 1)) = 0
        _Intensity ("Global Intensity", Float) = 1.0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent+40"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }

        // Premultiplied alpha: supports dark-ruby contrast rim over white surfaces + pure additive HDR outer glow
        Blend One OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _CoreColor;
                half4 _MidColor;
                half4 _EdgeColor;
                half4 _OuterGlowColor;
                half4 _ImpactColor;
                float _BeamProfile;
                float _CoreWidth;
                float _BodyWidth;
                float _RimWidth;
                float _RimAlpha;
                float _OuterGlowStrength;
                float _FlowSpeed;
                float _PulseFreq;
                float _PixelResY;
                float _PixelLenScale;
                float _FlowTime;
                float _BeamLength;
                float _OriginRatio;
                float _StartHit;
                float _EndHit;
                float _Ignition;
                float _Extinguish;
                float _Intensity;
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
                half4 color : COLOR;
            };

            float Hash11(float p)
            {
                p = frac(p * 0.1031);
                p *= p + 33.33;
                p *= p + p;
                return frac(p);
            }

            float Noise1D(float x)
            {
                float i = floor(x);
                float f = frac(x);
                float u = f * f * (3.0 - 2.0 * f);
                return lerp(Hash11(i), Hash11(i + 1.0), u);
            }

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv;
                o.color = input.color;
                return o;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float beamLen = max(0.25, _BeamLength);
                float t = _FlowTime;
                float overdrive = saturate(_BeamProfile);

                // Quantized pixel-art coordinates along cross-section & world distance from origin
                float rawV = abs(input.uv.y - 0.5) * 2.0;
                float qResY = max(6.0, _PixelResY);
                float qV = (floor(rawV * qResY) + 0.5) / qResY;
                float v = lerp(rawV, qV, 0.65);

                float worldX = input.uv.x * beamLen;
                float originWorldX = _OriginRatio * beamLen;
                float distFromOrigin = abs(worldX - originWorldX);
                float qDist = floor(distFromOrigin * max(2.0, _PixelLenScale)) / max(2.0, _PixelLenScale);

                // Ignition snap & pinch-to-filament extinguish
                float ign = saturate(_Ignition);
                float ext = saturate(_Extinguish);
                float ignSnap = smoothstep(0.0, 0.35, ign);
                float ignFlash = (1.0 - smoothstep(0.0, 1.0, ign)) * 0.85;
                float extPinch = 1.0 - ext * ext;
                float extFade = 1.0 - smoothstep(0.55, 1.0, ext);
                float widthScale = max(0.08, lerp(0.35, 1.0, ignSnap) * lerp(1.0, 0.14, ext * ext));

                // Surface-hit endpoint thermal flare (seals seamlessly into SurfaceBurn contact flare)
                float distStart = worldX;
                float distEnd = max(0.0, beamLen - worldX);
                float startTip = _StartHit * exp(-distStart * 1.45);
                float endTip = _EndHit * exp(-distEnd * 1.45);
                float endpointHeat = saturate(startTip + endTip);

                // Soft fade only at OPEN (unclipped) far ends so open sky tips never look cut off
                float openStartFade = lerp(smoothstep(0.0, 0.04, input.uv.x), 1.0, saturate(_StartHit));
                float openEndFade = lerp(smoothstep(0.0, 0.04, 1.0 - input.uv.x), 1.0, saturate(_EndHit));
                float endCapMask = openStartFade * openEndFade;

                // Symmetrical outward-radiating high-speed photon streaks & laser harmonics
                float flowCoord1 = qDist * 0.65 - t * (_FlowSpeed * 0.11);
                float flowCoord2 = qDist * 1.85 - t * (_FlowSpeed * 0.24);
                float streak1 = Noise1D(flowCoord1);
                float streak2 = Noise1D(flowCoord2 + 17.3);

                // Crisp standing laser hum + quantized outward photon packets (no chunky flame blobs)
                float hum = 0.92 + 0.08 * sin(t * _PulseFreq + qDist * 1.4);
                float photonPulse = smoothstep(0.58, 0.95, streak1 * 0.65 + streak2 * 0.35);

                // Subtle razor micro-vibration on outer edge (tighter in P1, hotter electric shimmer in P2)
                float microShimmer = (streak2 - 0.5) * lerp(0.035, 0.085, overdrive);
                float localScale = widthScale * (1.0 + endpointHeat * 0.32 + photonPulse * lerp(0.04, 0.11, overdrive));
                float vScaled = max(0.0, v + microShimmer * (1.0 - smoothstep(0.0, 0.2, v))) / max(0.05, localScale);

                // 1) Dark crimson contrast rim (reads sharply over Izanagi's bright white body)
                float bodyOuter = _BodyWidth;
                float rimOuter = bodyOuter + _RimWidth;
                float rimMask = smoothstep(rimOuter + 0.04, bodyOuter + 0.01, vScaled)
                              * smoothstep(max(0.02, _CoreWidth * 0.8), bodyOuter, vScaled);
                half rimAlpha = (half)(rimMask * _RimAlpha * extPinch);
                half3 rimRgb = _EdgeColor.rgb * rimAlpha;

                // 2) Vivid crimson plasma beam body
                float bodyMask = smoothstep(bodyOuter + 0.05, _CoreWidth * 0.85, vScaled);
                float bodyEnergy = hum * (0.85 + 0.42 * photonPulse + 0.25 * streak2);
                // P2 overdrive adds crisp twin plasma rail filaments flanking the core
                float railPos = _BodyWidth * 0.72;
                float twinRail = overdrive * exp(-pow((vScaled - railPos) / 0.065, 2.0)) * (0.65 + 0.55 * streak1);
                half bodyAlpha = (half)saturate(bodyMask * 0.88 * extPinch);
                half3 bodyRgb = _MidColor.rgb * (half)(bodyMask * bodyEnergy + twinRail * 0.95);

                // 3) Blazing rose-white razor filament core
                float coreW = _CoreWidth * (1.0 + endpointHeat * 0.45 + ignFlash * 0.35);
                float coreMask = smoothstep(coreW + 0.035, coreW * 0.25, vScaled);
                float coreBoost = 1.0 + ignFlash + endpointHeat * 0.85 + photonPulse * 0.30;
                half3 coreColor = lerp(_CoreColor.rgb, _ImpactColor.rgb, (half)endpointHeat);
                half coreAlpha = (half)saturate(coreMask * 0.96);
                half3 coreRgb = coreColor * (half)(coreMask * coreBoost);

                // 4) Soft outer crimson additive bloom (zero alpha contribution -> pure additive glow!)
                float glowFalloff = pow(saturate(1.0 - v), 2.35) * smoothstep(1.0, 0.72, rawV);
                float glowPulse = 0.88 + 0.20 * photonPulse + endpointHeat * 0.75 + ignFlash * 0.5;
                half3 outerGlowRgb = _OuterGlowColor.rgb * (half)(glowFalloff * _OuterGlowStrength * glowPulse * extPinch);

                // Premultiplied Porter-Duff composite: rim -> body -> core -> additive outer glow
                half3 outRgb = rimRgb;
                half outA = rimAlpha;

                outRgb = bodyRgb + outRgb * (1.0h - bodyAlpha);
                outA = bodyAlpha + outA * (1.0h - bodyAlpha);

                outRgb = coreRgb + outRgb * (1.0h - coreAlpha);
                outA = coreAlpha + outA * (1.0h - coreAlpha);

                // Add pure additive outer bloom on top (does not darken background)
                outRgb += outerGlowRgb;

                half finalFade = (half)(endCapMask * extFade * _Intensity * input.color.a);
                outRgb *= input.color.rgb * finalFade;
                outA *= finalFade;

                return half4(outRgb, saturate(outA));
            }
            ENDHLSL
        }
    }
}
