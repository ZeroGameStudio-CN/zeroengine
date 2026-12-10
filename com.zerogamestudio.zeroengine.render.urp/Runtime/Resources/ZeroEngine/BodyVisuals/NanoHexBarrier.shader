Shader "ZeroEngine/BodyVisuals/NanoHexBarrier"
{
    Properties
    {
        _Tint ("Barrier Tint", Color) = (0.78, 0.08, 0.08, 0.94)
        _RimTint ("Node Rim Tint", Color) = (0.94, 0.24, 0.16, 1.0)
        _Opacity ("Opacity", Range(0, 1)) = 1
        _Clock ("Clock", Float) = 0
        _HitClock ("Hit Clock", Float) = -10
        _HitDir ("Hit Direction", Float) = 0
        _DepthLayer ("Depth Layer (-1 Back / 0 Both / 1 Front)", Float) = 0
        _PixelGrid ("Pixel Grid", Vector) = (48, 52, 0, 0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Name "NanoHexBarrier"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
                half4 _RimTint;
                float _Opacity;
                float _Clock;
                float _HitClock;
                float _HitDir;
                float _DepthLayer;
                float4 _PixelGrid;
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

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            void BlendOver(inout half3 dstRgb, inout half dstA, half3 srcRgb, half srcA)
            {
                srcA = saturate(srcA);
                half outA = srcA + dstA * (1.0h - srcA);
                if (outA > 0.0001h)
                    dstRgb = (srcRgb * srcA + dstRgb * dstA * (1.0h - srcA)) / outA;
                dstA = outA;
            }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float4 HexCoords(float2 uv, out float edgeDist)
            {
                const float2 r = float2(1.0, 1.7320508);
                const float2 h = r * 0.5;
                float2 gvA = uv - r * floor(uv / r) - h;
                float2 gvB = (uv - h) - r * floor((uv - h) / r) - h;
                float2 gv = dot(gvA, gvA) < dot(gvB, gvB) ? gvA : gvB;
                float2 id = uv - gv;
                float2 p = abs(gv);
                float dCenter = max(p.x, dot(p, float2(0.5, 0.8660254)));
                edgeDist = saturate(0.5 - dCenter);
                return float4(gv, id);
            }

            // Smooth organic multi-wave fluid field over the curved 3D shell.
            float FluidPlasmaField(float2 e, float z, float clock)
            {
                float2 p = e * float2(1.15, 1.0);
                float w1 = sin(p.y * 3.1 - clock * 1.45 + p.x * 1.6);
                float w2 = cos(p.x * 2.7 + clock * 1.15 - p.y * 1.9);
                float2 q = p + float2(w1, w2) * 0.22;

                float streamA = sin(q.x * 2.6 + q.y * 3.4 - clock * 2.15) * 0.5 + 0.5;
                float streamB = sin(-q.x * 3.2 + q.y * 2.1 - clock * 1.60 + 1.7) * 0.5 + 0.5;
                float streamC = sin((q.y - z * 0.8) * 4.2 - clock * 2.75) * 0.5 + 0.5;
                return saturate(pow(streamA, 2.2) * 0.58 + pow(streamB, 2.6) * 0.44 + pow(streamC, 3.4) * 0.30);
            }

            half4 frag(Varyings input) : SV_Target
            {
                // Finalized R3 Obsidian-Crimson Nano-Hex Shield (F1 Fluid 3D Rotating Nano-Veil + S3 Discrete Honeycomb Hit):
                // - Idle: gossamer 3D Fresnel glass aura with spherical-drifting nano-hex lattice emerging organically along fluid plasma waves.
                // - Hit: whole hexagonal nano-plates instantaneously lock into a curved 3D obsidian-crimson honeycomb wall from the impact side.
                float2 grid = clamp(floor(_PixelGrid.xy * 2.0 + 0.5), float2(64.0, 64.0), float2(144.0, 144.0));
                float2 pxPos = floor(input.uv * grid) + 0.5;
                float2 q = pxPos - grid * 0.5;
                float clock = fmod(max(_Clock, 0.0), 1000.0);

                float rx = grid.x * 0.42;
                float ry = grid.y * 0.455;
                float2 e = float2(q.x / max(rx, 1.0), q.y / max(ry, 1.0));
                float er = length(e);
                if (er > 1.06) return 0;

                bool drawBack = _DepthLayer <= 0.5;
                bool drawFront = _DepthLayer >= -0.5;
                bool isBackOnly = drawBack && !drawFront;

                // Linear-calibrated R3 Obsidian-Crimson palette (zero pink gamma shift, zero Bloom whiteout).
                const half3 baseCol    = half3(0.14h, 0.002h, 0.004h);
                const half3 deepGlow   = half3(0.32h, 0.005h, 0.009h);
                const half3 lineCol    = half3(0.50h, 0.008h, 0.012h);
                const half3 flowCol    = half3(0.72h, 0.018h, 0.022h);
                const half3 hitLineCol = half3(0.78h, 0.018h, 0.022h);
                const half3 hitFillCol = half3(0.18h, 0.003h, 0.006h);
                const half3 sparkCol   = half3(0.95h, 0.16h, 0.09h);

                float z = sqrt(saturate(1.0 - min(er * er, 1.0) * 0.90));
                float3 N = normalize(float3(e.x * 0.88, e.y * 0.88, max(z, 0.12)));
                float3 L = normalize(float3(cos(clock * 0.95) * 0.55 - 0.22, 0.62, 0.64));
                float domeSpec = pow(saturate(dot(N, L)), 3.0);
                float insideDome = 1.0 - smoothstep(0.97, 1.02, er);
                float fresnelShell = pow(saturate(er), 2.8) * insideDome;
                float grazingRim = smoothstep(0.72, 0.99, er) * insideDome;
                float ang = atan2(e.y, e.x);

                // =========================================================================
                // PART A: F1 FLUID 3D ROTATING NANO-VEIL (ORGANIC IDLE FLOW)
                // =========================================================================
                float wallWidth = lerp(0.105, 0.145, saturate(er));
                float fluid = FluidPlasmaField(e, z, clock);

                const float idleHexScale = 3.25;
                float lon = atan2(e.x, max(z, 0.14));
                float lat = asin(clamp(e.y * 0.94, -0.98, 0.98));
                float2 sphereFlowUV = isBackOnly
                    ? float2(-lon * 1.48 - clock * 0.42 + 0.5, lat * 1.55 - clock * 0.30 + 0.35) * (idleHexScale * 0.68)
                    : float2(lon * 1.48 - clock * 0.46, lat * 1.55 - clock * 0.34) * (idleHexScale * 0.68);

                float idleEdgeDist;
                float4 idleHex = HexCoords(sphereFlowUV, idleEdgeDist);
                float2 idleGv = idleHex.xy;
                float idleCellRand = Hash21(idleHex.zw * 1.73 + float2(3.7, 9.1));
                float idleHexLine = 1.0 - smoothstep(wallWidth * 0.40, wallWidth * 0.95, idleEdgeDist);
                float idleHexNode = smoothstep(0.505, 0.568, length(idleGv)) * idleHexLine;

                float centerClear = smoothstep(0.42, 0.84, er);
                float veilWave = smoothstep(0.24, 0.88, fluid);
                float shimmerCell = 0.62 + 0.38 * sin(clock * 2.2 + idleCellRand * 6.283);

                half3 accRgb = 0;
                half accA = 0;

                if (isBackOnly)
                {
                    float rearMist = fresnelShell * lerp(0.02, 0.08, veilWave);
                    float rearDriftHex = idleHexLine * fresnelShell * veilWave * 0.14;
                    BlendOver(accRgb, accA, baseCol * 0.85h, (half)rearMist);
                    BlendOver(accRgb, accA, lineCol * 0.72h, (half)rearDriftHex);
                }
                else
                {
                    float mistA = grazingRim * lerp(0.03, 0.14, veilWave) * (0.65 + 0.35 * domeSpec);
                    BlendOver(accRgb, accA, lerp(baseCol, deepGlow, (half)veilWave), (half)mistA);

                    float hexMask = insideDome * lerp(0.12, 1.0, centerClear) * veilWave * shimmerCell;
                    float driftLineA = idleHexLine * hexMask * lerp(0.10, 0.42, fluid);
                    half3 driftRgb = lerp(lineCol, flowCol, (half)saturate(fluid * 1.15));
                    driftRgb = lerp(driftRgb, sparkCol, (half)(pow(fluid, 3.0) * 0.35 + domeSpec * 0.18));
                    BlendOver(accRgb, accA, driftRgb, (half)driftLineA);

                    float driftNodeA = idleHexNode * hexMask * pow(fluid, 1.6) * 0.56;
                    BlendOver(accRgb, accA, sparkCol, (half)driftNodeA);

                    float rimBand = smoothstep(0.91, 0.99, er) * insideDome;
                    float rimBreak = pow(saturate(sin(ang * 2.0 - clock * 2.2 + sin(e.y * 3.0 + clock)) * 0.5 + 0.5), 2.4);
                    BlendOver(accRgb, accA, lerp(flowCol, sparkCol, (half)(rimBreak * 0.5)), (half)(rimBand * rimBreak * 0.28));
                }

                // =========================================================================
                // PART B: S3 DISCRETE WHOLE-HEXAGON ARMOR WALL ON HIT (LOCKED & RAZOR-SHARP)
                // =========================================================================
                float hitAge = _Clock - _HitClock;
                float hitAlive = step(0.0, hitAge) * (1.0 - smoothstep(0.42, 0.58, hitAge));
                if (hitAlive > 0.001)
                {
                    const float hitHexScale = 3.20;
                    float2 hitDomeUV = isBackOnly
                        ? (-e / (0.72 + 0.28 * z) * (hitHexScale * 0.94) + float2(0.5, 0.35))
                        : (e / (0.62 + 0.38 * z) * hitHexScale);

                    float hitEdgeDist;
                    float4 hitHex = HexCoords(hitDomeUV, hitEdgeDist);
                    float2 hitGv = hitHex.xy;
                    float2 hitHexId = hitHex.zw;
                    float hitCellRand = Hash21(hitHexId * 1.73 + float2(5.2, 11.7));

                    float cellOvalR = length(hitHexId * float2(1.06, 0.96)) / (hitHexScale * 1.32);
                    float tileInDome = step(cellOvalR, 0.97) * step(er, 1.045);
                    if (tileInDome > 0.5)
                    {
                        float hitWallWidth = lerp(0.112, 0.152, saturate(er));
                        float hexOuterLine = 1.0 - smoothstep(hitWallWidth * 0.42, hitWallWidth, hitEdgeDist);
                        float hexInnerBevelLine = (1.0 - smoothstep(0.0, 0.055, abs(hitEdgeDist - hitWallWidth * 1.68))) * 0.48;
                        float hexVertexNode = smoothstep(0.505, 0.568, length(hitGv)) * hexOuterLine;
                        float hexPlateFill = (0.32 + 0.68 * (1.0 - smoothstep(0.0, 0.40, hitEdgeDist))) * (0.68 + 0.52 * domeSpec);

                        float impSide = _HitDir == 0.0 ? 0.0 : -sign(_HitDir);
                        float hitSeed = Hash21(float2(floor(_HitClock * 20.0) * 0.37, _HitDir * 5.1 + 2.3));
                        float2 impE = float2(impSide * 0.84, (hitSeed - 0.5) * 0.34);
                        float impZ = sqrt(saturate(1.0 - dot(impE, impE) * 0.90));
                        float2 impDomeUV = isBackOnly
                            ? (-impE / (0.72 + 0.28 * impZ) * (hitHexScale * 0.94) + float2(0.5, 0.35))
                            : (impE / (0.62 + 0.38 * impZ) * hitHexScale);

                        float cellDist = length(hitHexId - impDomeUV) / (hitHexScale * 2.25);
                        float waveRadius = hitAge * 2.75;
                        float cellWake = smoothstep(waveRadius + 0.05, waveRadius - 0.08, cellDist + hitCellRand * 0.07);
                        float waveCrest = exp(-pow((cellDist - waveRadius + hitCellRand * 0.04) / 0.16, 2.0)) * (1.0 - smoothstep(0.28, 0.54, hitAge)) * hitAlive;
                        float cellDissolve = 1.0 - smoothstep(0.16 + (1.0 - saturate(cellDist)) * 0.12 + hitCellRand * 0.16, 0.44 + hitCellRand * 0.16, hitAge);
                        float hexReveal = saturate(cellWake * cellDissolve * lerp(1.0, 0.26, saturate(cellDist))) * hitAlive;
                        float impactCluster = exp(-pow(cellDist / 0.30, 1.6)) * (1.0 - smoothstep(0.05, 0.26, hitAge)) * hitAlive;

                        if (isBackOnly)
                        {
                            float rearHitFill = hexPlateFill * (hexReveal * 0.12 + waveCrest * 0.12) * hitAlive;
                            float rearHitLine = hexOuterLine * saturate(hexReveal * 0.40 + waveCrest * 0.36 + impactCluster * 0.32);
                            BlendOver(accRgb, accA, baseCol * 0.75h, (half)rearHitFill);
                            BlendOver(accRgb, accA, hitLineCol * 0.80h, (half)rearHitLine);
                        }
                        else
                        {
                            float hitFillA = hexPlateFill * saturate(impactCluster * 0.36 + waveCrest * 0.22 + hexReveal * 0.14);
                            BlendOver(accRgb, accA, hitFillCol, (half)hitFillA);

                            float bevelA = hexInnerBevelLine * saturate(impactCluster * 0.74 + waveCrest * 0.58 + hexReveal * 0.38);
                            BlendOver(accRgb, accA, lerp(lineCol, sparkCol, (half)(domeSpec * 0.40 + impactCluster * 0.32)), (half)bevelA);

                            float hitLineEnergy = saturate(impactCluster * 1.12 + waveCrest * 0.96 + hexReveal * 0.82);
                            half3 hitRgb = lerp(lineCol, hitLineCol, (half)saturate(hitLineEnergy * 0.92));
                            hitRgb = lerp(hitRgb, sparkCol, (half)saturate(impactCluster * 0.24 + waveCrest * 0.12 + domeSpec * hitLineEnergy * 0.16));
                            BlendOver(accRgb, accA, hitRgb, (half)(hexOuterLine * hitLineEnergy));

                            float nodeA = hexVertexNode * saturate(impactCluster * 0.96 + waveCrest * 0.84 + hexReveal * 0.52);
                            BlendOver(accRgb, accA, sparkCol, (half)nodeA);
                        }
                    }
                }

                float breath = 0.96 + 0.04 * sin(clock * 2.0);
                half finalAlpha = accA * _Tint.a * saturate(_Opacity) * (half)breath;
                return half4(accRgb, finalAlpha);
            }
            ENDHLSL
        }
    }
}
