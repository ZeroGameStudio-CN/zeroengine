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
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-90" "RenderType"="Transparent" "DisableBatching"="True" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        float _ZeroBloodPalette;

        CBUFFER_START(UnityPerMaterial)
        float4 _PixelWorldSize;
        float4 _DecalParams; // x=kind(0=floorPuddle, 1=wallSplatter, 2=footprint, 3=fallingDrip), y=seed, z=style(1..4), w=spread(0..1)
        float4 _DecalTiming; // x=oxidation(0..1), y=fade(0..1), z=dripProgress(0..1), w=dirX(-1..1)
        float4 _QuadSize;        // x=worldWidth, y=worldHeight
        float4 _WallClipRect;    // x=minX, y=minY, z=maxX, w=maxY (world XY bounds for wall/pillar clipping)
        float4 _WallDepthParams; // x=wallDepth(m behind actor), y=depthT(0..1), z=paletteOverride, w=fadeEnd(m, <=0.5 falls back to 5.6)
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
            float3 worldPos : TEXCOORD1;
            float fogFactor : TEXCOORD2;
        };

        struct DecalEval
        {
            bool alive;
            half3 trans;
            half3 scatter;
        };

        float Hash21(float2 p)
        {
            p = frac(p * float2(127.1, 311.7));
            p += dot(p, p + 19.19);
            return frac(p.x * p.y);
        }

        float ValueNoise(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            return lerp(lerp(Hash21(i), Hash21(i + float2(1, 0)), f.x),
                        lerp(Hash21(i + float2(0, 1)), Hash21(i + float2(1, 1)), f.x), f.y);
        }

        float Fbm2(float2 p)
        {
            return ValueNoise(p) * 0.65 + ValueNoise(p * 2.13 + 9.4) * 0.35;
        }

        float MergeBlood(float a, float b, float softness)
        {
            float h = saturate(0.5 + 0.5 * (b - a) / max(softness, 0.0001));
            return lerp(b, a, h) - softness * h * (1.0 - h);
        }

        float FacetedDrop(float2 local, float radius, float seed)
        {
            float edge = 1.0 + (Fbm2(local * 11.5 + seed * 14.0) - 0.5) * 0.72;
            float2 dropShape = local * float2(
                lerp(0.75, 1.35, Hash21(float2(seed * 7.3, 2.1))) + saturate(-local.y / max(radius, 0.001)) * 0.16,
                lerp(0.80, 1.45, Hash21(float2(seed * 13.1, 5.7))));
            float2 da = abs(dropShape);
            float facet = max(da.x * 0.94 + da.y * 0.42, da.y * 0.94 + da.x * 0.32);
            float d = lerp(length(dropShape), facet, 0.46) - radius * edge;
            float side = seed < 0.5 ? -1.0 : 1.0;
            float cut = local.x * side + local.y * (0.22 + seed * 0.45) - radius * (0.72 + seed * 0.18);
            return max(d, cut);
        }

        float ResolveSceneFogVisibility(float fogFactor)
        {
            bool anyFogEnabled = false;
            #if defined(FOG_LINEAR_KEYWORD_DECLARED)
            if (FOG_LINEAR) anyFogEnabled = true;
            #elif defined(FOG_LINEAR)
            anyFogEnabled = true;
            #endif
            #if defined(FOG_EXP_KEYWORD_DECLARED)
            if (FOG_EXP) anyFogEnabled = true;
            #elif defined(FOG_EXP)
            anyFogEnabled = true;
            #endif
            #if defined(FOG_EXP2_KEYWORD_DECLARED)
            if (FOG_EXP2) anyFogEnabled = true;
            #elif defined(FOG_EXP2)
            anyFogEnabled = true;
            #endif
            return (anyFogEnabled && IsFogEnabled()) ? saturate(ComputeFogIntensity(fogFactor)) : 1.0;
        }

        Varyings Vert(Attributes input)
        {
            Varyings output;
            float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
            output.positionCS = TransformWorldToHClip(posWS);
            output.uv = input.uv;
            output.worldPos = posWS;
            output.fogFactor = ComputeFogFactor(output.positionCS.z);
            return output;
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
            int style = (int)round(_DecalParams.z);
            float spread = saturate(_DecalParams.w);
            float oxidation = saturate(_DecalTiming.x);
            float dripProgress = saturate(_DecalTiming.z);
            float dirX = _DecalTiming.w;

            // Snap to source pixel grid in decal local world space (crisp hard-edged pixel art).
            float2 px = max(_PixelWorldSize.xy, float2(0.02, 0.02));
            float2 cells = max(float2(6.0, 4.0), floor(_QuadSize.xy / px + 0.5));
            float2 cell = floor(uv * cells);
            float2 qUv = (cell + 0.5) / cells;
            float2 local = (qUv - 0.5) * 2.0; // -1..+1
            float2 oneCell = 2.0 / cells;

            float h1 = Hash21(cell + seed * 17.3);
            float h2 = Hash21(cell * 0.73 + seed * 41.9 + 5.1);

            float sdf = 1.0;
            bool isWetSheen = false;
            bool isDripHead = false;
            bool isCrispDetail = false;
            float wallThickness = 0.0;

            if (kind == 0)
            {
                // Irregular multi-lobe pixel floor puddle.
                float s = max(0.25, spread);
                float2 p = local / s;
                float n = Fbm2(p * 3.6 + seed * 7.1);

                sdf = 10.0;
                [unroll] for (int i = 0; i < 4; i++)
                {
                    float fi = (float)i;
                    float lx = (Hash21(float2(fi + 1.3, seed)) - 0.5) * 1.15;
                    float ly = (Hash21(float2(fi + 7.9, seed + 3.1)) - 0.5) * 0.65;
                    float rx = lerp(0.32, 0.62, Hash21(float2(fi + 13.1, seed)));
                    float ry = lerp(0.26, 0.55, Hash21(float2(fi + 21.7, seed)));
                    float2 d = (p - float2(lx, ly)) / float2(rx, ry);
                    sdf = MergeBlood(sdf, length(d) - 1.0, 0.14);
                }
                sdf += (n - 0.52) * 0.50;

                float outerRing = smoothstep(0.0, 0.45, sdf) * (1.0 - smoothstep(0.45, 0.92, sdf));
                if (outerRing > 0.25 && ValueNoise(p * 9.5 + seed * 29.3) > 0.84)
                {
                    sdf = -0.06;
                    isCrispDetail = true;
                }

                isWetSheen = (sdf < -0.20 && local.y > -0.15 && h1 > 0.76 && h2 > 0.46);
            }
            else if (kind == 1)
            {
                // Organic, asymmetric pixel-art wall splatter with brick voids, streaks, flecks and staggered gravity runs.
                float sgn = abs(dirX) > 0.05 ? sign(dirX) : 1.0;
                float s = max(0.30, spread);

                float hOrgX = Hash21(float2(seed * 1.37, 11.4));
                float hOrgY = Hash21(float2(seed * 2.91, 23.8));
                float hPitch = Hash21(float2(seed * 4.13, 37.2));
                float2 origin = float2(-sgn * lerp(0.14, 0.40, hOrgX), lerp(0.06, 0.42, hOrgY));
                float basePitch = lerp(-0.34, 0.46, hPitch);
                float2 mainAxis = normalize(float2(sgn * cos(basePitch), sin(basePitch)));
                float2 mainPerp = float2(-mainAxis.y, mainAxis.x);

                float2 warp = float2(
                    Fbm2(local * 4.8 + seed * 3.1) - 0.5,
                    Fbm2(local * 4.8 + seed * 9.7 + 12.4) - 0.5) * 0.14;
                float2 wLocal = local + warp;

                float coreSdf = 10.0;
                [unroll] for (int b = 0; b < 4; b++)
                {
                    float fb = (float)b;
                    float hA = Hash21(float2(fb * 5.7 + 1.9, seed));
                    float hB = Hash21(float2(fb * 9.1 + 6.3, seed + 3.7));
                    float hC = Hash21(float2(fb * 13.7 + 12.1, seed + 8.3));
                    float hD = Hash21(float2(fb * 17.3 + 21.5, seed + 14.9));
                    float alongDist = b == 0 ? 0.0 : lerp(0.10, 0.74, pow(hA, 0.85));
                    float perpDist = b == 0 ? 0.0 : (hB - 0.5) * lerp(0.32, 0.62, fb / 3.0);
                    float2 bPos = origin + (mainAxis * alongDist + mainPerp * perpDist) * s;
                    float2 rel = wLocal - bPos;
                    rel -= mainPerp * dot(rel, mainAxis) * (hD - 0.5) * 0.45;
                    float rad = (b == 0 ? 0.185 : b == 1 ? 0.135 : b == 2 ? 0.095 : 0.072) * lerp(0.70, 1.32, hC) * s;
                    float blot = FacetedDrop(rel, rad, hA);
                    float mergeSoft = (b == 1 && hD > 0.35) ? 0.055 : 0.022;
                    coreSdf = MergeBlood(coreSdf, blot, mergeSoft);
                }

                float voidNoise = Fbm2(local * 7.2 + seed * 19.3);
                if (coreSdf < -0.02 && coreSdf > -0.11 && voidNoise > 0.72)
                    coreSdf += 0.085;

                float streakSdf = 10.0;
                [unroll] for (int st = 0; st < 3; st++)
                {
                    float fst = (float)st;
                    float hS1 = Hash21(float2(fst * 6.3 + 2.9, seed + 1.7));
                    float hS2 = Hash21(float2(fst * 10.7 + 7.1, seed + 4.3));
                    float hS3 = Hash21(float2(fst * 14.9 + 13.3, seed + 9.1));
                    float ang = basePitch + (hS1 - 0.5) * 1.15;
                    float2 sDir = normalize(float2(sgn * cos(ang), sin(ang)));
                    float2 sPerp = float2(-sDir.y, sDir.x);
                    float2 sStart = origin + mainPerp * ((hS3 - 0.5) * 0.24) + sDir * lerp(0.02, 0.14, hS1);
                    float2 rel = local - sStart;
                    float along = dot(rel, sDir);
                    float across = dot(rel, sPerp);
                    float len = lerp(0.32, 0.96, hS2) * s;
                    if (along > -0.03 && along < len + 0.08)
                    {
                        float tAlong = saturate(along / max(len, 0.01));
                        float wobble = (ValueNoise(float2(along * 11.0, fst * 9.0 + seed)) - 0.5) * 0.085 * tAlong;
                        float halfW = lerp(0.052, 0.012, pow(tAlong, 0.65)) * lerp(0.75, 1.25, hS3);
                        halfW = max(halfW, oneCell.x * 0.56);
                        float dStreak = length(float2(across - wobble, max(0.0, along - len))) - halfW;
                        float gapHash = Hash21(float2(floor(along * 22.0), fst * 3.7 + seed));
                        float tailBreak = smoothstep(0.38, 0.92, tAlong) * (gapHash < 0.42 ? 0.10 : 0.0);
                        streakSdf = min(streakSdf, dStreak + tailBreak);
                    }
                }

                float dotSdf = 10.0;
                [unroll] for (int k = 0; k < 16; k++)
                {
                    float fk = (float)k;
                    float hK1 = Hash21(float2(fk * 5.7 + 2.3, seed + 1.1));
                    float hK2 = Hash21(float2(fk * 9.3 + 8.7, seed + 4.9));
                    float hK3 = Hash21(float2(fk * 13.9 + 15.1, seed + 8.3));
                    float hK4 = Hash21(float2(fk * 19.1 + 23.7, seed + 12.7));
                    float coneAng = basePitch + (hK2 - 0.5) * (k < 11 ? 1.25 : 2.55);
                    float coneDist = (k < 11 ? lerp(0.16, 0.92, pow(hK1, 0.78)) : lerp(0.45, 1.18, hK1)) * s;
                    float2 flyDir = normalize(float2(sgn * cos(coneAng), sin(coneAng)));
                    float2 dPos = origin + flyDir * coneDist + float2(0.0, (hK4 - 0.5) * 0.20);
                    float2 dRel = local - dPos;
                    float dAlong = dot(dRel, flyDir);
                    float dAcross = dot(dRel, float2(-flyDir.y, flyDir.x));
                    float minPxRad = max(oneCell.x, oneCell.y) * 0.52;
                    float dRad = max(minPxRad, lerp(0.018, 0.050, hK3 * hK3) * s);
                    float elong = lerp(1.0, 2.05, hK4 * smoothstep(0.25, 0.9, hK1));
                    float oneDot = length(float2(dAlong / elong, dAcross)) - dRad;
                    dotSdf = min(dotSdf, oneDot);
                }

                float dripSdf = 10.0;
                [unroll] for (int dIdx = 0; dIdx < 2; dIdx++)
                {
                    float fd = (float)dIdx;
                    float hD1 = Hash21(float2(fd * 11.3 + 4.7, seed + 2.1));
                    float hD2 = Hash21(float2(fd * 17.9 + 9.3, seed + 6.7));
                    float hD3 = Hash21(float2(fd * 23.1 + 15.7, seed + 13.3));
                    float hD4 = Hash21(float2(fd * 29.7 + 21.1, seed + 19.9));
                    if (dIdx == 1 && hD4 < 0.35) continue;

                    float anchorAlong = dIdx == 0 ? lerp(-0.04, 0.24, hD1) : lerp(0.20, 0.62, hD1);
                    float anchorPerp  = (hD3 - 0.5) * 0.26;
                    float2 dAnchor = origin + (mainAxis * anchorAlong + mainPerp * anchorPerp) * s;

                    float localProg = saturate((dripProgress - (dIdx == 0 ? 0.0 : 0.24 + hD3 * 0.22)) / (dIdx == 0 ? 0.92 : 0.68));
                    float maxReach = (dIdx == 0 ? lerp(0.36, 0.96, hD2) : lerp(0.18, 0.58, hD2)) * (style == 2 ? 1.15 : 1.0);
                    float reach = maxReach * localProg;
                    float startY = dAnchor.y;
                    float tipY = startY - reach;

                    if (reach > 0.05 && local.y <= startY + 0.04 && local.y >= tipY - 0.09)
                    {
                        float down = clamp(startY - local.y, 0.0, reach);
                        float stepTier = floor(down * 7.5 + hD4 * 3.0);
                        float jog = (Hash21(float2(stepTier, fd * 13.0 + seed)) - 0.5) * 0.062 * smoothstep(0.05, 0.22, down);
                        float bend = jog + (ValueNoise(float2(down * 6.5, fd * 8.0 + seed)) - 0.5) * 0.048 * smoothstep(0.04, 0.24, down);
                        float across = local.x - (dAnchor.x + bend);
                        float rootFlare = pow(1.0 - saturate(down / 0.14), 2.0) * 0.032;
                        float tipBulge = exp(-pow((down - reach) / 0.05, 2.0)) * 0.022 * smoothstep(0.08, 0.20, reach);
                        float baseW = max(oneCell.x * 0.58, lerp(0.026, 0.019, saturate(down / max(reach, 0.01))));
                        float width = baseW + rootFlare + tipBulge;
                        float trail = length(float2(across, (local.y - (startY - down)) * 0.86)) - width;
                        if (down > 0.22 && down < reach - 0.12 && Hash21(float2(floor(down * 18.0), fd + seed * 3.1)) < 0.14)
                            trail += 0.04;
                        if (down > reach - 0.06 && trail < -0.004) isDripHead = true;
                        dripSdf = min(dripSdf, trail);
                    }
                }

                float bodySdf = MergeBlood(MergeBlood(coreSdf, streakSdf, 0.038), dripSdf, 0.042);
                sdf = min(bodySdf, dotSdf);

                float brickGap = ValueNoise(cell * float2(0.32, 0.58) + seed * 4.3);
                if (sdf > -0.032 && dotSdf > 0.0 && dripSdf > 0.0 && brickGap < 0.28)
                    sdf += 0.042;

                wallThickness = saturate(-sdf * 7.5);
                isCrispDetail = (coreSdf > -0.02) && (sdf < 0.0);
                float upperLeftMask = saturate((-local.x * 0.35 + local.y * 0.65) * 0.5 + 0.5);
                isWetSheen = isDripHead || (sdf < -0.035 && sdf > -0.11 && upperLeftMask > 0.50 && h1 > 0.58);
            }
            else if (kind == 2)
            {
                // Kind 2: Crisp bloody footprint stamp (heel + toe silhouette).
                float2 fp = local;
                float sgn = dirX >= 0.0 ? 1.0 : -1.0;
                float heel = length((fp - float2(-0.34 * sgn, 0.0)) / float2(0.34, 0.62)) - 1.0;
                float toe  = length((fp - float2(0.28 * sgn, 0.04)) / float2(0.44, 0.74)) - 1.0;
                sdf = min(heel, toe) + (h1 - 0.5) * 0.22;
                isWetSheen = (sdf < -0.22 && h2 > 0.64);
            }
            else
            {
                // Kind 3: Crisp falling pixel teardrop.
                float2 dp = local;
                float bead = length((dp - float2(0.0, -0.28)) / float2(0.62, 0.62)) - 1.0;
                float tailW = saturate(0.50 * (1.0 - (dp.y + 0.20) * 0.78));
                float tail = dp.y > -0.28 ? max(abs(dp.x) - tailW, dp.y - 0.92) : 1.0;
                sdf = min(bead, tail);
                isWetSheen = (dp.y < -0.12 && dp.x < 0.05 && sdf < -0.18);
            }

            float dissolveThresh = saturate(h1 * 0.55 + saturate(1.0 + sdf * 1.4) * 0.45);
            if (fade < 0.98 && (fade - dissolveThresh * 0.95) < 0.0)
                return res;
            if (sdf >= 0.0)
                return res;

            res.alive = true;

            bool isInk = (_WallDepthParams.z > 0.5) || (_WallDepthParams.z >= -0.5 && _ZeroBloodPalette > 0.5);
            float oxAmount = oxidation * (style == 2 ? 0.62 : style == 3 ? 0.42 : 0.50);
            float wetStrength = saturate(1.0 - oxAmount * 0.65);
            float fadeBoost = saturate(fade * 1.4);

            if (kind == 1)
            {
                // Physically depth-graded Beer-Lambert optical wall staining.
                float thick = lerp(0.52, 0.96, wallThickness);
                if (isCrispDetail) thick = max(thick, 0.68);
                if (isDripHead) thick = 1.0;

                float wallDepth = max(0.0, _WallDepthParams.x);
                float fogVis = ResolveSceneFogVisibility(fogFactor);
                float fadeEnd = _WallDepthParams.w > 0.5 ? _WallDepthParams.w : 5.6;
                float nearShoulder = 1.0 - smoothstep(1.2, fadeEnd, wallDepth);
                float nearPigment = (0.16 + 0.84 * pow(nearShoulder, 1.25)) * fogVis;
                float nearWet = pow(nearShoulder, 1.90) * wetStrength * fogVis;
                float stainStrength = fadeBoost * lerp(0.76, 0.64, oxAmount) * lerp(0.46, 1.0, nearShoulder) * lerp(0.48, 1.0, fogVis);
                float scatterWeight = fadeBoost * lerp(0.55, 1.0, stainStrength);

                if (isInk)
                {
                    half3 absT = exp(-thick * half3(7.4, 4.6, 1.55));
                    res.trans = lerp(half3(1, 1, 1), absT, stainStrength);
                    half3 pig = lerp(half3(0.018, 0.040, 0.088), half3(0.010, 0.023, 0.052), oxAmount);
                    if (isCrispDetail) pig *= 1.12;
                    pig *= nearPigment;
                    if (isWetSheen && nearWet > 0.08)
                        pig += half3(0.095, 0.165, 0.30) * (isDripHead ? 0.80 : 0.44) * nearWet;
                    res.scatter = pig * scatterWeight;
                }
                else
                {
                    half3 absT = exp(-thick * half3(0.42, 7.8, 6.8));
                    res.trans = lerp(half3(1, 1, 1), absT, stainStrength);

                    half3 freshPig = isCrispDetail ? half3(0.140, 0.0016, 0.0024) : half3(0.120, 0.0013, 0.0020);
                    half3 oxPig    = isCrispDetail ? half3(0.082, 0.0009, 0.0014) : half3(0.070, 0.0008, 0.0012);
                    half3 pig = lerp(freshPig, oxPig, oxAmount);
                    pig *= lerp(1.05, 0.84, wallThickness * 0.45 + (h2 < 0.24 ? 0.18 : 0.0));
                    pig *= nearPigment;
                    if (isWetSheen && nearWet > 0.08)
                        pig += half3(0.24, 0.028, 0.032) * (isDripHead ? 0.82 : 0.42) * nearWet;
                    res.scatter = pig * scatterWeight;
                }
                return res;
            }

            float rimDepth = -0.13;
            bool isRim = !isCrispDetail && ((sdf > rimDepth) || (h2 < 0.14 && sdf > rimDepth * 1.7));

            half3 freshCore, oxCore, freshRim, oxRim, sheenCol;
            if (isInk)
            {
                freshCore = half3(0.028,  0.054,  0.112);
                oxCore    = half3(0.018,  0.036,  0.076);
                freshRim  = half3(0.012,  0.025,  0.054);
                oxRim     = half3(0.009,  0.018,  0.040);
                sheenCol  = half3(0.28,   0.44,   0.70);
            }
            else
            {
                freshCore = half3(0.68,  0.0095, 0.0105);
                oxCore    = half3(0.44,  0.0048, 0.0062);
                freshRim  = half3(0.32,  0.0024, 0.0035);
                oxRim     = half3(0.24,  0.0018, 0.0028);
                sheenCol  = half3(0.96,  0.32,   0.32);
            }

            half3 core = lerp(freshCore, oxCore, oxAmount);
            half3 rim  = lerp(freshRim, oxRim, oxAmount);
            half3 col  = isRim ? rim : (h2 < 0.22 ? lerp(core, rim, 0.24) : core);
            if (isWetSheen && wetStrength > 0.15)
                col = lerp(col, sheenCol, 0.38 * wetStrength);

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
