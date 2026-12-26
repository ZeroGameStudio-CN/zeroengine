Shader "Hidden/ZeroEngine/Blood/Decal"
{
    Properties
    {
        _PixelWorldSize ("Source world texel XY", Vector) = (0.0625, 0.0625, 0, 0)
        _DecalParams ("Kind Seed Style Spread", Vector) = (0, 1, 1, 1)
        _DecalTiming ("Oxidation Fade DripProgress DirX", Vector) = (0, 1, 0, 0)
        _QuadSize ("World quad size XY", Vector) = (1.6, 0.9, 0, 0)
        _WallClipRect ("World XY Clip Rect (minX, minY, maxX, maxY)", Vector) = (-100000, -100000, 100000, 100000)
        _WallDepthParams ("WallDepthMeters DepthFactor01 PaletteOverride FadeEnd", Vector) = (0, 0, 0, 0)
        _PigmentColor ("Fluid pigment RGB and respect-global-ink A", Vector) = (1, 0.014, 0.015, 1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-90" "RenderType"="Transparent" "DisableBatching"="True" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        float _ZeroBloodPalette;

        CBUFFER_START(UnityPerMaterial)
        float4 _PixelWorldSize;
        float4 _DecalParams;     // x=kind(0=floor,1=wall,2=footprint,3=drip), y=seed, z=style, w=spread
        float4 _DecalTiming;     // x=oxidation, y=fade, z=dripProgress, w=dirX
        float4 _QuadSize;
        float4 _WallClipRect;
        float4 _WallDepthParams; // x=wallDepth, y=depthT, z=paletteOverride, w=fadeEnd
        float4 _PigmentColor;    // rgb=pigment scale, a>0.5 respects global Ink palette
        CBUFFER_END

        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
        struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 worldPos : TEXCOORD1; float fogFactor : TEXCOORD2; };
        struct DecalEval { bool alive; half3 trans; half3 scatter; };

        float Hash21(float2 p)
        {
            p = frac(p * float2(127.1, 311.7));
            p += dot(p, p + 19.19);
            return frac(p.x * p.y);
        }

        float ValueNoise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(Hash21(i), Hash21(i + float2(1, 0)), f.x),
                        lerp(Hash21(i + float2(0, 1)), Hash21(i + float2(1, 1)), f.x), f.y);
        }

        float Fbm2(float2 p) { return ValueNoise(p) * 0.65 + ValueNoise(p * 2.13 + 9.4) * 0.35; }

        float MergeFluid(float a, float b, float s)
        {
            float h = saturate(0.5 + 0.5 * (b - a) / max(s, 0.0001));
            return lerp(b, a, h) - s * h * (1.0 - h);
        }

        Varyings Vert(Attributes input)
        {
            Varyings o;
            o.worldPos = TransformObjectToWorld(input.positionOS.xyz);
            o.positionCS = TransformWorldToHClip(o.worldPos);
            o.uv = input.uv;
            o.fogFactor = ComputeFogFactor(o.positionCS.z);
            return o;
        }

        DecalEval EvaluateDecal(float2 uv, float3 worldPos, float fogFactor)
        {
            DecalEval res;
            res.alive = false;
            res.trans = half3(1, 1, 1);
            res.scatter = half3(0, 0, 0);

            if (worldPos.x < _WallClipRect.x || worldPos.x > _WallClipRect.z ||
                worldPos.y < _WallClipRect.y || worldPos.y > _WallClipRect.w)
                return res;

            float fade = saturate(_DecalTiming.y);
            if (fade <= 0.01) return res;

            int kind = (int)round(_DecalParams.x);
            float seed = _DecalParams.y;
            float spread = max(0.25, saturate(_DecalParams.w));
            float oxidation = saturate(_DecalTiming.x);
            float dripProgress = saturate(_DecalTiming.z);
            float dirX = _DecalTiming.w;

            float2 px = max(_PixelWorldSize.xy, float2(0.02, 0.02));
            float2 cells = max(float2(6.0, 4.0), floor(_QuadSize.xy / px + 0.5));
            float2 cell = floor(uv * cells);
            float2 local = ((cell + 0.5) / cells - 0.5) * 2.0;
            float2 oneCell = 2.0 / cells;
            float h1 = Hash21(cell + seed * 17.3);
            float h2 = Hash21(cell * 0.73 + seed * 41.9 + 5.1);

            float sdf = 1.0;
            bool isWetSheen = false;
            bool isCrispDetail = false;

            if (kind == 0)
            {
                // Multi-lobe pixel floor puddle / micro-puddle.
                float2 p = local / spread;
                sdf = 10.0;
                [unroll] for (int i = 0; i < 4; i++)
                {
                    float fi = (float)i;
                    float2 c = float2((Hash21(float2(fi + 1.3, seed)) - 0.5) * 1.15, (Hash21(float2(fi + 7.9, seed + 3.1)) - 0.5) * 0.65);
                    float2 r = float2(lerp(0.32, 0.62, Hash21(float2(fi + 13.1, seed))), lerp(0.26, 0.55, Hash21(float2(fi + 21.7, seed))));
                    sdf = MergeFluid(sdf, length((p - c) / r) - 1.0, 0.14);
                }
                sdf += (Fbm2(p * 3.6 + seed * 7.1) - 0.52) * 0.50;
                isWetSheen = (sdf < -0.20 && local.y > -0.15 && h1 > 0.76 && h2 > 0.46);
            }
            else if (kind == 1)
            {
                // Compact procedural pixel wall splatter (used only when unified PixelBlood16 tracks are disabled).
                float sgn = abs(dirX) > 0.05 ? sign(dirX) : 1.0;
                float2 origin = float2(-sgn * lerp(0.14, 0.34, Hash21(float2(seed, 11.4))), lerp(0.06, 0.34, Hash21(float2(seed, 23.8))));
                float2 wLocal = local + (Fbm2(local * 4.8 + seed * 3.1) - 0.5) * 0.14;
                sdf = 10.0;
                [unroll] for (int b = 0; b < 4; b++)
                {
                    float fb = (float)b;
                    float2 off = b == 0 ? 0.0 : float2(sgn * lerp(0.12, 0.68, Hash21(float2(fb * 5.7, seed))), (Hash21(float2(fb * 9.1, seed)) - 0.5) * 0.55) * spread;
                    float rad = (b == 0 ? 0.21 : b == 1 ? 0.15 : 0.095) * spread;
                    sdf = MergeFluid(sdf, length(wLocal - (origin + off)) - rad, 0.05);
                }
                [unroll] for (int k = 0; k < 8; k++)
                {
                    float fk = (float)k;
                    float2 dPos = origin + float2(sgn * lerp(0.22, 0.92, Hash21(float2(fk * 5.7, seed))), (Hash21(float2(fk * 9.3, seed)) - 0.5) * 0.85) * spread;
                    float dRad = max(max(oneCell.x, oneCell.y) * 0.55, lerp(0.02, 0.05, Hash21(float2(fk * 13.9, seed))) * spread);
                    sdf = min(sdf, length(local - dPos) - dRad);
                }
                float reach = lerp(0.32, 0.82, Hash21(float2(seed, 9.3))) * dripProgress;
                if (reach > 0.05 && local.y <= origin.y && local.y >= origin.y - reach)
                {
                    float w = max(oneCell.x * 0.58, 0.024);
                    sdf = MergeFluid(sdf, abs(local.x - origin.x) - w, 0.03);
                }
                isCrispDetail = sdf < -0.02;
                isWetSheen = (sdf < -0.05 && h1 > 0.62);
            }
            else if (kind == 2)
            {
                float sgn = dirX >= 0.0 ? 1.0 : -1.0;
                float heel = length((local - float2(-0.34 * sgn, 0.0)) / float2(0.34, 0.62)) - 1.0;
                float toe  = length((local - float2(0.28 * sgn, 0.04)) / float2(0.44, 0.74)) - 1.0;
                sdf = min(heel, toe) + (h1 - 0.5) * 0.22;
            }
            else
            {
                float bead = length((local - float2(0.0, -0.28)) / float2(0.62, 0.62)) - 1.0;
                float tailW = saturate(0.50 * (1.0 - (local.y + 0.20) * 0.78));
                float tail = local.y > -0.28 ? max(abs(local.x) - tailW, local.y - 0.92) : 1.0;
                sdf = min(bead, tail);
                isWetSheen = (local.y < -0.12 && sdf < -0.18);
            }

            float dissolveThresh = saturate(h1 * 0.55 + saturate(1.0 + sdf * 1.4) * 0.45);
            if (sdf >= 0.0 || (fade < 0.98 && (fade - dissolveThresh * 0.95) < 0.0))
                return res;

            res.alive = true;
            bool isInk = _PigmentColor.a > 0.5 && ((_WallDepthParams.z > 0.5) || (_WallDepthParams.z >= -0.5 && _ZeroBloodPalette > 0.5));
            float oxAmount = oxidation * 0.50;
            float fadeBoost = saturate(fade * 1.4);

            half3 basePig = isInk ? half3(0.036, 0.072, 0.152) : (half3)_PigmentColor.rgb;
            if (kind == 1)
            {
                float wallDepth = max(0.0, _WallDepthParams.x);
                float fadeEnd = _WallDepthParams.w > 0.5 ? _WallDepthParams.w : 5.6;
                float nearShoulder = 1.0 - smoothstep(1.2, fadeEnd, wallDepth);
                float strength = fadeBoost * lerp(0.74, 0.60, oxAmount) * lerp(0.46, 1.0, nearShoulder);
                half3 absT = isInk ? exp(-0.8 * half3(7.4, 4.6, 1.55)) : lerp(half3(1, 1, 1), saturate(basePig * 0.65 + 0.08), 0.85);
                res.trans = lerp(half3(1, 1, 1), absT, strength);
                half3 pig = basePig * lerp(0.14, 0.08, oxAmount) * (0.20 + 0.80 * nearShoulder);
                if (isWetSheen && nearShoulder > 0.3) pig += basePig * 0.12 * nearShoulder;
                res.scatter = pig * fadeBoost;
                return res;
            }

            half tone = lerp(0.66, 0.42, oxAmount) * (sdf > -0.13 ? 0.52 : 1.0);
            half3 col = basePig * tone;
            if (isWetSheen) col = lerp(col, basePig * 0.95 + 0.16, 0.30 * (1.0 - oxAmount));
            half alpha = (kind == 2 ? 0.82 : kind == 3 ? 0.96 : 0.94) * fadeBoost;
            res.trans = half3(1.0 - alpha, 1.0 - alpha, 1.0 - alpha);
            res.scatter = col * alpha;
            return res;
        }
        ENDHLSL

        Pass
        {
            Name "BloodDecalAbsorb"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend DstColor Zero
            ColorMask RGB
            ZWrite Off
            ZTest LEqual
            Offset -2, -2
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragAbsorb
            #pragma multi_compile_fog
            half4 FragAbsorb(Varyings input) : SV_Target
            {
                DecalEval e = EvaluateDecal(input.uv, input.worldPos, input.fogFactor);
                if (!e.alive) discard;
                return half4(e.trans, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "BloodDecalScatter"
            Tags { "LightMode"="UniversalForward" }
            Blend One One
            ColorMask RGB
            ZWrite Off
            ZTest LEqual
            Offset -2, -2
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragScatter
            #pragma multi_compile_fog
            half4 FragScatter(Varyings input) : SV_Target
            {
                DecalEval e = EvaluateDecal(input.uv, input.worldPos, input.fogFactor);
                if (!e.alive) discard;
                return half4(e.scatter, 0.0);
            }
            ENDHLSL
        }
    }
}
