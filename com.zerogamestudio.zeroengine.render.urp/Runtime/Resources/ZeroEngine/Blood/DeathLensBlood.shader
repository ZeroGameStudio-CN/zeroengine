Shader "Hidden/ZeroEngine/Blood/DeathLens"
{
    Properties
    {
        _LensParams ("Age Duration Seed Style", Vector) = (0, 2.6, 17, 1)
        _ImpactDir ("Hit direction XY + Aspect + Intensity", Vector) = (1, 0.2, 1.777, 1)
        _LensMode ("IsDeath ExternalVignetteActive Unused2", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Overlay+5" "RenderType"="Transparent" "DisableBatching"="True" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        float _ZeroBloodPalette;

        CBUFFER_START(UnityPerMaterial)
        float4 _LensParams; // x=age(s), y=duration(s), z=seed, w=style(1..4)
        float4 _ImpactDir;  // x=dirX(-1..1), y=dirY, z=aspect, w=intensity
        float4 _LensMode;   // x=isDeath (0=hit stationary edge beads, 1=death fuller edge beads), y=externalVignetteActive (1=skip double-vignette)
        CBUFFER_END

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

        struct LensEval
        {
            bool alive;
            half3 trans;
            half3 scatter;
        };

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        float Noise(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(Hash21(i), Hash21(i + float2(1, 0)), f.x),
                        lerp(Hash21(i + float2(0, 1)), Hash21(i + float2(1, 1)), f.x), f.y);
        }

        float MergeBlood(float a, float b, float softness)
        {
            float h = saturate(0.5 + 0.5 * (b - a) / max(softness, 0.0001));
            return lerp(b, a, h) - softness * h * (1.0 - h);
        }

        // Pure peripheral wet-glass blood droplets hugging the HUD-safe outer rim.
        float EvalLensBloodSdf(float2 uv, float age, float t, float seed, float dirX, float aspect, float intensity, int style, float isDeath)
        {
            float2 p = float2(uv.x * aspect, 1.0 - uv.y); // p.y = 0 at top edge, 1 at bottom edge
            float dist = 10.0;

            int dropCount = isDeath > 0.5 ? 6 : 5;
            bool rightBias = dirX >= 0.0;

            [unroll] for (int i = 0; i < 6; i++)
            {
                if (i >= dropCount) break;
                float fi = (float)i;
                float hS = Hash21(float2(fi + 31.4, 76.2 + seed));
                float2 jit = float2(Hash21(float2(fi + 4.7, seed)), Hash21(float2(fi + 17.3, seed + 9.1))) - 0.5;

                float cx, cy, baseRad;
                if (rightBias)
                {
                    if      (i == 0) { cx = 0.944; cy = 0.31; baseRad = 0.036; }
                    else if (i == 1) { cx = 0.918; cy = 0.83; baseRad = 0.032; }
                    else if (i == 2) { cx = 0.962; cy = 0.57; baseRad = 0.024; }
                    else if (i == 3) { cx = 0.048; cy = 0.28; baseRad = 0.028; }
                    else if (i == 4) { cx = 0.036; cy = 0.54; baseRad = 0.023; }
                    else             { cx = 0.215; cy = 0.048; baseRad = 0.024; }
                }
                else
                {
                    if      (i == 0) { cx = 0.050; cy = 0.28; baseRad = 0.036; }
                    else if (i == 1) { cx = 0.034; cy = 0.53; baseRad = 0.030; }
                    else if (i == 2) { cx = 0.190; cy = 0.050; baseRad = 0.025; }
                    else if (i == 3) { cx = 0.936; cy = 0.80; baseRad = 0.028; }
                    else if (i == 4) { cx = 0.956; cy = 0.38; baseRad = 0.024; }
                    else             { cx = 0.790; cy = 0.952; baseRad = 0.023; }
                }

                float2 centre = float2(cx, cy) + jit * float2(0.016, 0.032);

                float travel = 0.0;
                if (isDeath > 0.5)
                {
                    float slip = saturate((age - 0.55 - hS * 0.25) / 1.90);
                    travel = slip * slip * lerp(0.006, 0.016, hS);
                }
                float2 restedCentre = centre + float2(0.0, travel);

                float2 local = p - float2(restedCentre.x * aspect, restedCentre.y);
                local.x += local.y * (hS - 0.5) * 0.45;

                float onset = smoothstep(0.0, 0.035 + hS * 0.018, age);
                float sizeScale = isDeath > 0.5 ? 1.20 : 1.00;
                float radius = baseRad * sizeScale * lerp(0.86, 1.16, hS) * onset * intensity;
                float edge = 1.0 + (Noise(local * 44.0 + hS * 12.0) - 0.5) * 0.50;

                float2 dropShape = local * float2(1.0 + saturate(-local.y / max(radius, 0.0001)) * (0.16 + hS * 0.14), 1.12 + hS * 0.30);
                float2 dropAbs = abs(dropShape);
                float facetDist = max(dropAbs.x * 0.95 + dropAbs.y * 0.42, dropAbs.y * 0.95 + dropAbs.x * 0.32);
                float mainDrop = lerp(length(dropShape), facetDist, 0.42) - radius * edge;

                float cutSide = hS < 0.5 ? -1.0 : 1.0;
                mainDrop = max(mainDrop, local.x * cutSide + local.y * 0.36 - radius * (0.78 + hS * 0.12));

                float sat1 = length(local - float2(radius * (1.28 + hS * 0.32) * cutSide, -radius * (0.52 + hS * 0.34))) - radius * (0.28 + hS * 0.10);
                float sat2 = length(local - float2(-radius * (1.02 + hS * 0.36) * cutSide, radius * (0.88 + hS * 0.28))) - radius * (0.19 + hS * 0.08);
                float sat3 = length(local - float2(radius * (0.45 + hS * 0.40) * cutSide, radius * (1.18 + hS * 0.25))) - radius * (0.13 + hS * 0.06);
                float oneDrop = MergeBlood(mainDrop, sat1, 0.0035);
                oneDrop = min(oneDrop, min(sat2, sat3));

                dist = MergeBlood(dist, oneDrop, 0.0032);
            }

            float clearCentre = 0.56 - length((uv - float2(0.5, 0.49)) * float2(aspect, 1.0));
            float clearBottomLeftHud = min(0.35 - uv.x, 0.25 - uv.y);
            float clearTopRightHud   = min(uv.x - 0.79, uv.y - 0.85);
            float clearTopLeftHud    = min(0.08 - uv.x, uv.y - 0.83);
            float clearAll = max(clearCentre, max(max(clearBottomLeftHud, clearTopRightHud), clearTopLeftHud));
            return max(dist, clearAll);
        }

        Varyings Vert(Attributes input)
        {
            Varyings output;
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            output.uv = input.uv;
            return output;
        }

        LensEval EvaluateLens(float2 uv)
        {
            LensEval res;
            res.alive = false;
            res.trans = half3(1, 1, 1);
            res.scatter = half3(0, 0, 0);

            float age = _LensParams.x;
            float duration = max(0.35, _LensParams.y);
            float t = saturate(age / duration);
            if (t <= 0.001 || t >= 0.999) return res;

            float seed = _LensParams.z;
            int style = (int)round(_LensParams.w);
            float dirX = abs(_ImpactDir.x) > 0.05 ? sign(_ImpactDir.x) : 1.0;
            float aspect = max(0.5, _ImpactDir.z);
            float intensity = saturate(_ImpactDir.w);
            float isDeath = _LensMode.x;
            float externalVigActive = _LensMode.y;

            float2 lensGrid = float2(aspect, 1.0) * 300.0;
            float2 lensCell = floor(uv * lensGrid);
            float2 lensUv = lerp(uv, (lensCell + 0.5) / lensGrid, 0.58);

            float fadeOut = 1.0 - smoothstep(isDeath > 0.5 ? 0.62 : 0.44, 0.98, t);
            float d = EvalLensBloodSdf(lensUv, age, t, seed, dirX, aspect, intensity, style, isDeath);
            d += (1.0 - fadeOut) * 0.018;

            // Evaluate screen-space derivatives BEFORE any per-pixel early return so 2x2 quad gradients stay well-defined.
            float2 rawGrad = float2(ddx(d), ddy(d));
            float aa = max(length(rawGrad) * 0.65, 0.0010);
            float mask = 1.0 - smoothstep(-aa, aa, d);

            float vig = 0.0;
            if (externalVigActive < 0.5)
            {
                float centerDist = length((uv - float2(0.5, 0.49)) * float2(aspect, 1.0));
                float cornerBias = saturate(0.35 + (uv.x - 0.5) * dirX * 1.05);
                float clearHud = max(max(min(0.35 - uv.x, 0.25 - uv.y), min(uv.x - 0.79, uv.y - 0.85)), min(0.08 - uv.x, uv.y - 0.83));
                float hudSafe = 1.0 - smoothstep(-0.025, 0.0, clearHud);
                vig = smoothstep(0.78, 1.22, centerDist) * cornerBias * (isDeath > 0.5 ? 0.065 : 0.035) * fadeOut * hudSafe;
            }

            if (mask <= 0.005 && vig <= 0.004) return res;

            res.alive = true;

            float thickness = 0.22 + smoothstep(0.0, 0.020, -d) * 0.54;
            float meniscus = exp(-max(-d, 0.0) / 0.0034) * mask;
            thickness += meniscus * 0.16;
            float grain = floor(Hash21(lensCell + seed) * 3.0) * 0.5;
            thickness *= 0.90 + grain * 0.12;
            float steppedThick = lerp(thickness, floor(thickness * 6.0 + 0.5) / 6.0, 0.45);

            float2 grad = rawGrad / max(length(rawGrad), 0.00001);
            float2 lightDir = normalize(float2(-0.58, 0.82));
            float rim = exp(-abs(d + 0.0016) / max(aa * 1.05, 0.0009));
            float highlight = pow(saturate(dot(grad, lightDir)), 14.0) * rim * (0.34 + 0.52 * grain);
            float wetShoulder = exp(-max(-d - 0.0018, 0.0) / 0.0072) * pow(saturate(dot(grad, lightDir)), 10.0) * mask * (0.95 + 0.30 * grain);

            float maxPresence = isDeath > 0.5 ? 0.78 : 0.68;
            float dropPresence = mask * lerp(0.54, maxPresence, saturate(steppedThick)) * fadeOut;

            bool isInk = (_LensMode.z > 0.5) || (_LensMode.z >= -0.5 && _ZeroBloodPalette > 0.5);
            if (isInk)
            {
                half3 dropT = exp(-steppedThick * half3(8.6, 5.0, 2.0));
                half3 vigT  = exp(-vig * half3(2.8, 1.8, 0.9));
                res.trans = lerp(vigT, dropT, dropPresence);

                half3 dropScatter = half3(0.046, 0.102, 0.220) * (1.0 - dropT.b)
                                  + half3(0.32, 0.46, 0.72) * highlight
                                  + half3(0.095, 0.175, 0.31) * wetShoulder;
                half3 vigScatter = half3(0.012, 0.026, 0.056) * vig;
                res.scatter = vigScatter * (1.0 - dropPresence) + dropScatter * dropPresence;
            }
            else
            {
                half3 dropT = exp(-steppedThick * half3(1.38, 10.2, 8.5));
                half3 vigT  = exp(-vig * half3(0.55, 2.6, 2.2));
                res.trans = lerp(vigT, dropT, dropPresence);

                half3 dropScatter = half3(0.44, 0.012, 0.022) * (1.0 - dropT.r)
                                  + half3(0.42, 0.068, 0.082) * highlight
                                  + half3(0.115, 0.020, 0.028) * wetShoulder;
                half3 vigScatter = half3(0.055, 0.002, 0.004) * vig;
                res.scatter = vigScatter * (1.0 - dropPresence) + dropScatter * dropPresence;
            }

            return res;
        }
        ENDHLSL

        Pass
        {
            Name "DeathLensAbsorb"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend DstColor Zero
            ColorMask RGB
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragAbsorb
            half4 FragAbsorb(Varyings input) : SV_Target
            {
                LensEval e = EvaluateLens(input.uv);
                if (!e.alive) discard;
                return half4(e.trans, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DeathLensScatter"
            Tags { "LightMode"="UniversalForward" }
            Blend One One
            ColorMask RGB
            ZWrite Off
            ZTest Always
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragScatter
            half4 FragScatter(Varyings input) : SV_Target
            {
                LensEval e = EvaluateLens(input.uv);
                if (!e.alive) discard;
                return half4(e.scatter, 0.0);
            }
            ENDHLSL
        }
    }
}
