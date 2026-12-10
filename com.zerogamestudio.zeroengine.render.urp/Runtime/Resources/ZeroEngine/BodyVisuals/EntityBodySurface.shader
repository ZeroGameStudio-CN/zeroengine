Shader "ZeroEngine/BodyVisuals/EntityBodySurface"
{
    Properties
    {
        [HideInInspector] _VisualPaletteMode ("Palette mode", Float) = 0
        [HideInInspector] _VisualPaletteInk ("Palette ink", Vector) = (.2,.22,.25,1)

        [PerRendererData] _MainTex ("身体贴图", 2D) = "white" {}
        _FrostMask ("表面纹理遮罩", 2D) = "gray" {}
        [HideInInspector] _FlameAtlas ("Shared flame flipbook", 2D) = "black" {}
        _FrostAmount ("结霜覆盖", Range(0,1)) = 0.72
        _FrostScale ("霜纹尺度", Range(0.2,4)) = 0.9
        _Tint ("效果颜色", Color) = (0.3,0.7,1,0.8)
        _Mode ("表现类型", Float) = 1
        _Intensity ("亮度", Float) = 1
        _Opacity ("透明度", Float) = 1
        _PatternScale ("纹理密度", Float) = 9
        _MotionSpeed ("动画速度", Float) = 1
        _BodyClock ("实体时钟", Float) = 0
        [HideInInspector] _BodyPresence ("Presence", Float) = -1
        [HideInInspector] _BodyRetiring ("Retiring", Float) = 0
        _EffectPadding ("附着层留边（侧/上/下像素）", Vector) = (1,1,1,0)
        [HideInInspector] _BodySurface ("贴体外观", Float) = 1
        [HideInInspector] _BodyMask ("实时身体轮廓", 2D) = "black" {}
        [HideInInspector] _BodyVisibleBoundsTex ("可见身体范围", 2D) = "black" {}
        [HideInInspector] _BodyPixelSize ("来源像素尺寸", Float) = 0.0625
        [HideInInspector] _BodySourceTexelSize ("原图贴图像素尺寸", Vector) = (1,1,1,1)
        [HideInInspector] _BodySourceUVRect ("Sprite原图范围", Vector) = (0,0,1,1)
        [HideInInspector] _BodyLayer ("表面/薄边", Float) = 0
        [HideInInspector] _RendererColor ("Renderer Color", Color) = (1,1,1,1)
        [HideInInspector] _Flip ("Flip", Vector) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "CanUseSpriteAtlas"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.zerogamestudio.zeroengine.render/Runtime/Shaders/VisualPalette.hlsl"
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        TEXTURE2D(_BodyMask); SAMPLER(sampler_BodyMask);
        TEXTURE2D(_FrostMask); SAMPLER(sampler_FrostMask);
        TEXTURE2D(_FlameAtlas); SAMPLER(sampler_FlameAtlas);
        #include "BodyVisibleRect.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float _VisualPaletteMode;
            half4 _VisualPaletteInk;
            float4 _BodyBounds, _BodyMask_TexelSize, _BodySourceTexelSize, _BodySourceUVRect, _EffectPadding, _Flip;
            float4 _FlameAtlas_TexelSize, _FrostMask_TexelSize;
            float4x4 _BodyWorldToLocal;
            half4 _Tint, _RendererColor;
            float _Mode, _Intensity, _Opacity, _PatternScale, _MotionSpeed, _BodyClock, _BodyLayer;
            float _BodyPixelSize, _FrostAmount, _FrostScale, _BodySurface;
            float _BodyPresence, _BodyRetiring;
        CBUFFER_END

        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            float2 body : TEXCOORD1;
            float2 opaqueY : TEXCOORD2;
            float4 visRect : TEXCOORD3;
            half4 color : COLOR;
        };

        half3 SrgbToShader(half3 c)
        {
            #if defined(UNITY_COLORSPACE_GAMMA)
                return c;
            #else
                return c * (c * (c * 0.305306011h + 0.682171111h) + 0.012522878h);
            #endif
        }

        float hash12(float2 p)
        {
            float3 p3 = frac(float3(p.xyx) * 0.1031);
            p3 += dot(p3, p3.yzx + 33.33);
            return frac((p3.x + p3.y) * p3.z);
        }

        float2 hash22(float2 p)
        {
            float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
            p3 += dot(p3, p3.yzx + 33.33);
            return frac((p3.xx + p3.yz) * p3.zy);
        }

        float Bayer4(float2 cell)
        {
            float2 c = floor(frac(cell * 0.25) * 4.0);
            float x0 = step(0.5, fmod(c.x, 2.0));
            float x1 = step(1.5, c.x);
            float y0 = step(0.5, fmod(c.y, 2.0));
            float y1 = step(1.5, c.y);
            return (abs(x0 - y0) * 8.0 + y0 * 4.0 + abs(x1 - y1) * 2.0 + y1 + 0.5) / 16.0;
        }

        float2 opaqueVerticalLimits()
        {
            float2 limits = float2(1, 0);
            [loop] for (int y = 0; y < 32; y++)
            {
                float v = (y + 0.5) / 32.0;
                float row = 0;
                [unroll] for (int x = 0; x < 6; x++)
                    row = max(row, SAMPLE_TEXTURE2D_LOD(_BodyMask, sampler_BodyMask, float2((x + 0.5) / 6.0, v), 0).a);
                if (row > 0.5) { limits.x = min(limits.x, v); limits.y = max(limits.y, v); }
            }
            return limits.y >= limits.x ? saturate(limits + float2(-0.5, 0.5) / 32.0) : float2(0, 1);
        }

        float4 probeElectricVisibleRect()
        {
            float4 reduced = ReadBodyVisibleRect(_BodyMask_TexelSize.xy);
            if (HasBodyVisibleRect(reduced)) return reduced;
            float minX = 1.0, maxX = 0.0, minY = 1.0, maxY = 0.0, hit = 0.0;
            [loop] for (int r = 0; r < 10; r++)
            {
                float v = (r + 0.5) / 10.0;
                [unroll] for (int c = 0; c < 10; c++)
                {
                    float u = (c + 0.5) / 10.0;
                    if (SAMPLE_TEXTURE2D_LOD(_BodyMask, sampler_BodyMask, float2(u, v), 0).a > 0.5)
                    {
                        minX = min(minX, u); maxX = max(maxX, u);
                        minY = min(minY, v); maxY = max(maxY, v);
                        hit = 1.0;
                    }
                }
            }
            return hit > 0.5
                ? saturate(float4(minX - 0.05, minY - 0.05, maxX + 0.05, maxY + 0.05))
                : float4(0, 0, 1, 1);
        }

        Varyings vert(Attributes input)
        {
            Varyings output;
            float3 world = TransformObjectToWorld(input.positionOS.xyz * _Flip.xyz);
            output.positionCS = TransformWorldToHClip(world);
            output.uv = input.uv;
            output.body = (mul(_BodyWorldToLocal, float4(world, 1)).xy - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            bool needLimits = (_Mode > 8.5) ||
                (_BodyLayer > 0.5 && _Mode > 3.5 && _Mode < 4.5);
            bool isElectric = (_Mode > 4.5 && _Mode < 5.5);
            output.opaqueY = needLimits ? opaqueVerticalLimits() : float2(0, 1);
            output.visRect = isElectric ? probeElectricVisibleRect() : float4(0, 0, 1, 1);
            output.color = input.color * _RendererColor;
            return output;
        }

        float maskAt(float2 body)
        {
            if (any(body < 0) || any(body > 1)) return 0;
            return step(0.5, SAMPLE_TEXTURE2D(_BodyMask, sampler_BodyMask, body).a);
        }

        float sourceAlpha(float2 uv)
        {
            if (any(uv < _BodySourceUVRect.xy) || any(uv > _BodySourceUVRect.xy + _BodySourceUVRect.zw)) return 0;
            return step(0.5, SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).a);
        }

        float2 localAt(float2 body) { return (body - 0.5) / max(_BodyBounds.zw, 0.00001) + _BodyBounds.xy; }

        void ComputePixelGrid(float2 body, out float2 worldScale, out float worldStep, out float2 pxUV, out float2 cell)
        {
            worldScale = rcp(max(float2(length(_BodyWorldToLocal[0].xyz), length(_BodyWorldToLocal[1].xyz)), 0.0001));
            float rawWorldPx = max(_BodyPixelSize, 0.001) * min(worldScale.x, worldScale.y);
            // Lock onto crisp 16 PPU (0.0625) ceiling so upscaled actors like TestDummy never get bloated chunky halos.
            worldStep = clamp(rawWorldPx, 0.032, 0.0625);
            float2 localStep = worldStep / worldScale;
            pxUV = localStep * _BodyBounds.zw;
            cell = floor(localAt(body) / max(localStep, 0.00001));
        }

        float maskCellWorld(float2 cell, float2 localStep)
        {
            float2 uv = ((floor(cell) + 0.5) * localStep - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            return maskAt(uv);
        }

        // Analytic broad crystal-plane Voronoi (returns x = approx bisector edge dist, y = facet tone, z = plate breakup ID)
        float3 IceBlockVoronoi(float2 p)
        {
            float2 n = floor(p);
            float2 f = frac(p);
            float md = 8.0;
            float md2 = 8.0;
            float2 bestCell = 0;
            [unroll] for (int j = -1; j <= 1; j++)
            {
                [unroll] for (int i = -1; i <= 1; i++)
                {
                    float2 g = float2(i, j);
                    float2 c = n + g;
                    float2 o = float2(hash12(c + 13.7), hash12(c + 47.3));
                    o = 0.18 + 0.64 * o;
                    float2 r = g + o - f;
                    float d = dot(r, r);
                    if (d < md)
                    {
                        md2 = md;
                        md = d;
                        bestCell = c;
                    }
                    else if (d < md2)
                    {
                        md2 = d;
                    }
                }
            }
            float edgeDist = saturate(sqrt(md2) - sqrt(md));
            float tone = hash12(bestCell + 71.1);
            float plateId = lerp(0.10, 0.95, hash12(bestCell + 19.3));
            return float3(edgeDist, tone, plateId);
        }

        // ---------------------------------------------------------------------
        // FrozenSolid (Mode 9): Stylized 16-PPU pixel-art frosted ice block
        // - Pixel-grid quantized facets, 4-step bright icy-cyan cel ramp & Bayer4 frost dither
        // - Crisp 1px diagonal anime/game shine streaks & sparse stylized cracks (no HD photo noise)
        // - Soft highlight shoulder below URP Bloom so TestDummy/G1/Bear stay vivid & readable
        // - Smooth top-down pixel-dithered natural thaw across full presence [0, 1]
        // ---------------------------------------------------------------------
        half4 RenderFrozenSolidExterior(float2 body, float2 cell, float2 localStep, float clock, float presence, float retiring, float2 opaqueY)
        {
            float inside = maskCellWorld(cell, localStep);
            if (inside > 0.5) return 0;

            float mL  = maskCellWorld(cell + float2(-1, 0), localStep);
            float mR  = maskCellWorld(cell + float2( 1, 0), localStep);
            float mD  = maskCellWorld(cell + float2( 0,-1), localStep);
            float mU  = maskCellWorld(cell + float2( 0, 1), localStep);
            float ring1 = max(max(mL, mR), max(mD, mU));

            float mUL = maskCellWorld(cell + float2(-1, 1), localStep);
            float mUR = maskCellWorld(cell + float2( 1, 1), localStep);
            float mDL = maskCellWorld(cell + float2(-1,-1), localStep);
            float mDR = maskCellWorld(cell + float2( 1,-1), localStep);
            float diag1 = max(max(mUL, mUR), max(mDL, mDR));

            // Crisp 2px pixel-art chamfered ice outline + subtle grounded foot weld
            float mL2 = maskCellWorld(cell + float2(-2, 0), localStep);
            float mR2 = maskCellWorld(cell + float2( 2, 0), localStep);
            float mD2 = maskCellWorld(cell + float2( 0,-2), localStep);
            float mU2 = maskCellWorld(cell + float2( 0, 2), localStep);
            float ring2 = max(max(mL2, mR2), max(mD2, mU2));

            float2 qBody = ((floor(cell) + 0.5) * localStep - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            float hNorm = saturate((qBody.y - opaqueY.x) / max(opaqueY.y - opaqueY.x, 0.05));
            float mL3 = maskCellWorld(cell + float2(-3, 0), localStep);
            float mR3 = maskCellWorld(cell + float2( 3, 0), localStep);
            float mD3 = maskCellWorld(cell + float2( 0,-3), localStep);
            float footWeld = (1.0 - step(0.14, hNorm)) * max(mL3, mR3) * step(0.34, hash12(float2(floor(cell.x * 0.5), cell.y + 3.0)));
            float crownSpur = mD3 * step(0.80, hash12(float2(floor(cell.x * 0.35), 11.3)));
            float c2 = max(
                max(maskCellWorld(cell + float2(-2,-1), localStep), maskCellWorld(cell + float2( 2,-1), localStep)),
                max(maskCellWorld(cell + float2(-2, 1), localStep), maskCellWorld(cell + float2( 2, 1), localStep)));
            float baseCorner = (1.0 - step(0.20, hNorm)) * c2;

            float shell = max(max(ring1, diag1), max(ring2, max(max(footWeld, crownSpur), baseCorner)));
            if (shell < 0.5) return 0;

            float frostNoise = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, qBody * 0.92 + float2(0.13, 0.27)).r;
            float2 vCoord = qBody * float2(3.4, 4.4) + float2(qBody.y * 0.30, 0.0);
            float3 vor = IceBlockVoronoi(vCoord);
            float plateA = vor.z;
            float bayer = Bayer4(cell);

            // Perimeter-organic Cold-style freeze-in and thaw across full presence [0, 1] (zero bottom-to-top elevator!)
            float meltCov = 1.0;
            if (retiring > 0.5 || _BodyPresence >= 0.0)
            {
                // Inner 1px snowy rime nucleates first on freeze-in and lingers last on thaw; outer 2px crust thickens later / melts earlier
                float fineOut = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, qBody * 0.92 + float2(0.132, 0.272)).r;
                float ridgeOut = saturate((frostNoise - fineOut) * 7.5);
                float outerBias = (1.0 - ring1) * 0.24;
                float crystalKey = saturate(0.08 + (1.0 - frostNoise) * 0.42 + (1.0 - plateA) * 0.16 + outerBias - ridgeOut * 0.12);
                float band = smoothstep(crystalKey * 0.74, crystalKey * 0.74 + 0.26, presence);
                if (band <= 0.008) return 0;
                meltCov = band * smoothstep(0.05, 0.48, presence);
            }

            // Crisp outward normal quantized into 3 stylized cel-shaded bevel tones
            float2 outDir = float2((mL + mL2 * 0.6 + mUL * 0.4 + mDL * 0.4) - (mR + mR2 * 0.6 + mUR * 0.4 + mDR * 0.4),
                                   (mD + mD2 * 0.6 + mDL * 0.4 + mDR * 0.4) - (mU + mU2 * 0.6 + mUL * 0.4 + mUR * 0.4));
            float2 outN = length(outDir) > 0.001 ? normalize(outDir) : float2(-0.5, 0.7);
            float keyLight = saturate(dot(outN, normalize(float2(-0.68, 0.73))) * 0.5 + 0.5);

            // Clean, lively 4-step pixel-art cyan-ice palette calibrated strictly BELOW URP Bloom (~0.65-0.74 Linear)
            half3 cShadow = SrgbToShader(half3(0.16, 0.43, 0.65)); // lively stylized ice-blue shaded border
            half3 cMid    = SrgbToShader(half3(0.28, 0.58, 0.76)); // clear bright sky-cyan side wall
            half3 cLight  = SrgbToShader(half3(0.46, 0.70, 0.82)); // fresh icy pastel bevel
            half3 cFrost  = SrgbToShader(half3(0.65, 0.80, 0.86)); // crisp snowy highlight rim
            half3 cSpec   = half3(0.45, 0.60, 0.68);               // crisp pixel shine cap (bloom-free)

            float isInner = ring1;
            float baseFrost = step(bayer, (1.0 - smoothstep(0.0, 0.24, hNorm)) * 0.55);

            half3 col = keyLight > 0.66 ? (isInner > 0.5 ? cLight : cFrost)
                      : (keyLight > 0.34 ? (isInner > 0.5 ? cMid : cLight) : cShadow);
            if (baseFrost > 0.5 && isInner > 0.5) col = cFrost;

            float alpha = isInner > 0.5 ? (keyLight > 0.50 ? 0.84 : 0.72) : (keyLight > 0.58 ? 0.68 : 0.50);
            if (footWeld > 0.5 || crownSpur > 0.5) alpha *= 0.85;

            // Crisp pixel-stepped diagonal shine sweep aligned with interior ice block
            float facetBand = vor.y > 0.66 ? 1.0 : (vor.y > 0.34 ? 0.5 : 0.0);
            float diagCoord = qBody.x * 0.62 + qBody.y * 0.78 + (facetBand - 0.5) * 0.07;
            float sweepCycle = frac(clock * 0.22);
            float sweepBand = step(abs(diagCoord - (sweepCycle * 2.0 - 0.35)), 0.018);
            float staticBand = step(abs(diagCoord - 0.94), 0.016) * step(0.45, keyLight);
            if (max(sweepBand, staticBand) > 0.5) { col = cSpec; alpha = max(alpha, 0.82); }

            // Rare crisp 1px pixel star glint along upper-left rim
            float sparkle = step(0.989, hash12(cell + floor(clock * 2.4) * 7.1)) * step(0.55, keyLight);
            if (sparkle > 0.5) { col = cSpec; alpha = max(alpha, 0.86); }

            col = min(col, half3(0.45, 0.60, 0.68));
            return half4(col * clamp(_Intensity, 0.0, 1.04), saturate(alpha * meltCov * _Tint.a * _Opacity));
        }

        half4 RenderFrozenSolidSurface(half4 source, float2 uv, float2 body, float2 cell, float2 localStep, float clock, float presence, float retiring, float2 opaqueY)
        {
            // Snap all ice features onto the crisp 16-PPU world pixel grid so facets, cracks & shine match pixel sprites!
            float2 qBody = ((floor(cell) + 0.5) * localStep - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            float2 frostUV = qBody * (max(_FrostScale, 0.25) * 0.92) + float2(0.13, 0.27);
            float frostTex = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, frostUV).r;
            float bayer = Bayer4(cell);

            // Coarse graphic Voronoi crystal planes (no noisy HD spiderweb or dark realistic parallax cracks)
            float2 warp = float2(frostTex - 0.5, SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, frostUV + float2(0.37, 0.21)).r - 0.5) * 0.10;
            float2 vCoord = qBody * float2(3.4, 4.4) + float2(qBody.y * 0.30, 0.0) + warp;
            float3 vor = IceBlockVoronoi(vCoord);
            float edgeDist = vor.x;
            float facet    = vor.y;
            float plateA   = vor.z;

            // Perimeter-inward Cold-style dendritic crystallization on BOTH freeze-in and thaw across full presence [0, 1]
            float hNorm = saturate((qBody.y - opaqueY.x) / max(opaqueY.y - opaqueY.x, 0.05));
            float fineFrost = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, frostUV + float2(0.0018, 0.0018)).r;
            float frostRidge = saturate((frostTex - fineFrost) * 8.4);

            // Multi-ring silhouette proximity so ice creeps inward from ALL perimeter edges (ears, limbs, sword) instead of rising bottom-up
            float mL = maskCellWorld(cell + float2(-1, 0), localStep);
            float mR = maskCellWorld(cell + float2( 1, 0), localStep);
            float mD = maskCellWorld(cell + float2( 0,-1), localStep);
            float mU = maskCellWorld(cell + float2( 0, 1), localStep);
            float innerRim1 = 1.0 - min(min(mL, mR), min(mD, mU));
            float edge2 = 1.0 - min(min(maskCellWorld(cell + float2(-2, 0), localStep), maskCellWorld(cell + float2( 2, 0), localStep)),
                                    min(maskCellWorld(cell + float2( 0,-2), localStep), maskCellWorld(cell + float2( 0, 2), localStep)));
            float edge4 = 1.0 - min(min(maskCellWorld(cell + float2(-4, 0), localStep), maskCellWorld(cell + float2( 4, 0), localStep)),
                                    min(maskCellWorld(cell + float2( 0,-4), localStep), maskCellWorld(cell + float2( 0, 4), localStep)));
            float edge6 = 1.0 - min(min(maskCellWorld(cell + float2(-6, 0), localStep), maskCellWorld(cell + float2( 6, 0), localStep)),
                                    min(maskCellWorld(cell + float2( 0,-6), localStep), maskCellWorld(cell + float2( 0, 6), localStep)));
            float edgeProx = saturate(innerRim1 * 0.42 + edge2 * 0.28 + edge4 * 0.18 + edge6 * 0.12);
            float interiorDepth = 1.0 - edgeProx;

            float2 rimOut = float2(mL - mR, mD - mU);
            float topLeftRim = innerRim1 * step(0.18, dot(rimOut, float2(-0.68, 0.73)));
            float botRightRim = innerRim1 * step(0.32, dot(rimOut, float2(0.68, -0.73)));

            float meltCov = 1.0;
            float waveFlash = 0.0;
            float blockKeep = 1.0;
            float thawRime = 0.0;
            if (retiring > 0.5 || _BodyPresence >= 0.0)
            {
                // Unified perimeter-inward crystal seed: outer silhouette & dendritic frost veins freeze FIRST and melt LAST (just like Cold!)
                float crystalSeed = saturate(0.04 + interiorDepth * 0.42 + (1.0 - frostTex) * 0.44 - frostRidge * 0.12 + (plateA - 0.5) * 0.08);
                float crystalBand = smoothstep(crystalSeed * 0.76, crystalSeed * 0.76 + 0.24, presence);
                if (crystalBand <= 0.005) return 0;
                blockKeep = smoothstep(0.28, 0.90, presence);
                float rimeDeposit = smoothstep(0.20, 0.60, frostTex + edgeProx * 0.30);
                meltCov = lerp(rimeDeposit * crystalBand * 0.94, crystalBand, blockKeep);
                thawRime = (1.0 - blockKeep) * rimeDeposit * crystalBand;
                float transGate = retiring > 0.5 ? 1.0 : (1.0 - smoothstep(0.88, 0.99, presence));
                waveFlash = smoothstep(0.10, 0.46, crystalBand) * (1.0 - smoothstep(0.46, 0.86, crystalBand)) * (0.42 + frostRidge * 0.36) * transGate;
            }

            // Clean pixel-art sprite readability: soft Reinhard shoulder kills bright white blowout without dark mud!
            half srcLuma = dot(source.rgb, half3(0.2126h, 0.7152h, 0.0722h));
            half3 compressedSrc = source.rgb / (1.0h + srcLuma * 0.82h);

            // Clean, lively 4-step sky-cyan pixel-art ice palette strictly below URP Bloom (~0.65-0.74 Linear)
            half3 cShadow = SrgbToShader(half3(0.16, 0.43, 0.65)); // lively cool ice-blue shade
            half3 cMid    = SrgbToShader(half3(0.28, 0.58, 0.76)); // clear bright sky-cyan ice
            half3 cLight  = SrgbToShader(half3(0.46, 0.70, 0.82)); // fresh icy pastel cyan facet
            half3 cFrost  = SrgbToShader(half3(0.65, 0.80, 0.86)); // crisp snowy pixel frost / crack
            half3 cSpec   = half3(0.45, 0.60, 0.68);               // crisp diagonal shine streak (bloom-free)

            half3 trappedActor = compressedSrc * half3(0.42h, 0.72h, 0.88h) + cShadow * 0.12h;

            // Quantized 3-step graphic facet planes
            float ang = facet * 6.28318;
            float planeLight = saturate(dot(float2(cos(ang), sin(ang)), normalize(float2(-0.68, 0.73))) * 0.5 + 0.5);
            float facetBand = planeLight > 0.66 ? 1.0 : (planeLight > 0.33 ? 0.5 : 0.0);
            half3 crystalTint = facetBand > 0.75 ? cLight : (facetBand > 0.25 ? cMid : cShadow);

            // Slightly clearer window over center head/face so pixel expressions stay charming & readable
            float faceWindow = (1.0 - smoothstep(0.14, 0.30, abs(qBody.x - 0.50))) *
                               smoothstep(0.56, 0.78, qBody.y) * (1.0 - smoothstep(0.92, 0.99, qBody.y));
            float iceVeil = lerp(0.50, 0.34, faceWindow) + innerRim1 * 0.14;
            half3 col = lerp(trappedActor, crystalTint, saturate(iceVeil));

            // Pixel Bayer-dithered frost stipple hugging grounded base & contour edges (smoothly yields to dendritic rime on thaw)
            float baseZone = (1.0 - smoothstep(0.0, 0.32, hNorm)) * 0.46;
            float frostDensity = saturate(baseZone + innerRim1 * 0.30 + (frostTex - 0.45) * 0.38) * (1.0 - faceWindow * 0.68);
            float pxFrost = step(bayer, frostDensity * 0.56) * blockKeep;
            col = lerp(col, cFrost, pxFrost * 0.50h);

            // Organic feathered dendritic hoarfrost ridges revealed as the solid ice block melts away
            half3 rimeTint = lerp(cLight, cFrost, saturate(frostRidge * 0.75 + innerRim1 * 0.45));
            col = lerp(col, lerp(compressedSrc * half3(0.66h, 0.85h, 0.95h), rimeTint, 0.80h), saturate(thawRime * 0.88));

            // Sparse, crisp 1px pixel-stepped white-ice crack accents (graphic stylized crystal lines)
            float pxCrack = step(edgeDist, 0.044) * step(0.54, facet * 0.60 + frostTex * 0.40) * blockKeep;
            col = lerp(col, cFrost, pxCrack * 0.70h);

            // Crisp 1px inner cel bevel rim
            col = lerp(col, cFrost, topLeftRim * lerp(0.38h, 0.62h, blockKeep));
            col = lerp(col, cShadow, botRightRim * 0.52h * blockKeep);

            // Iconic 2D stylized pixel-stepped diagonal glossy shine streaks (slight per-facet jog, zero bloom!)
            float diagCoord = qBody.x * 0.62 + qBody.y * 0.78 + (facetBand - 0.5) * 0.07;
            float staticWide = step(abs(diagCoord - 0.94), 0.022) * step(0.25, facetBand + hNorm * 0.4);
            float staticThin = step(abs(diagCoord - 0.85), 0.009) * step(0.20, facetBand + hNorm * 0.4);
            float staticLow  = step(abs(diagCoord - 0.54), 0.012) * step(0.45, facetBand);
            float sweepCycle = frac(clock * 0.22);
            float sweepBar   = step(abs(diagCoord - (sweepCycle * 2.0 - 0.35)), 0.018);
            float shineMask  = saturate(max(max(staticWide * 0.52, staticThin * 0.36), max(staticLow * 0.34, sweepBar * 0.62))) * blockKeep;
            col = lerp(col, cSpec, shineMask);

            // Rare crisp 1px pixel diamond twinkle & freeze/thaw wave rim
            float glintTwink = step(0.991, hash12(cell + floor(clock * 2.4) * 13.3)) * step(0.2, pxCrack + pxFrost + topLeftRim + thawRime);
            col = lerp(col, cSpec, saturate(glintTwink * 0.82 + waveFlash * 0.65));

            // Strict Linear ceiling keeps pastel sky-ice crisp with ZERO URP Bloom blowout on Dummy/G1/Bear
            col = min(col, half3(0.45, 0.60, 0.68));

            float cov = saturate(lerp(0.80, 0.66, faceWindow) + pxFrost * 0.08 + pxCrack * 0.10 + innerRim1 * 0.08 + sweepBar * 0.08 * blockKeep + waveFlash * 0.10) * meltCov;
            return half4(col * clamp(_Intensity, 0.0, 1.04), source.a * cov * _Tint.a * _Opacity);
        }

        // ---------------------------------------------------------------------
        // Burning (Mode 3): Sculpted exterior-only 16-PPU leaping pixel fire plumes (fits 9px top padding)
        // ---------------------------------------------------------------------
        half4 RenderBurningExterior(float2 cell, float2 localStep, float clock, float growth, float retiring)
        {
            // Keep fire strictly outside the actor silhouette so faces/details stay readable.
            if (maskCellWorld(cell, localStep) > 0.5) return 0;

            float frame = floor(clock * 11.5);
            float spacing = 7.0;
            float baseCol = floor(cell.x / spacing);

            // Fiery crimson -> blazing vermilion -> rich tangerine -> compact golden base heart (no yellow bead blowout!)
            half3 cEdge  = SrgbToShader(half3(0.58, 0.05, 0.015)); // deep crimson-ember tip & outer lip
            half3 cOuter = SrgbToShader(half3(0.96, 0.20, 0.025)); // blazing scarlet-vermilion body
            half3 cMid   = SrgbToShader(half3(1.00, 0.54, 0.06));  // rich fiery tangerine-amber
            half3 cCore  = half3(0.98, 0.78, 0.20);                // compact bloom-controlled golden root heart
            half3 cRet   = SrgbToShader(half3(0.34, 0.045, 0.02));
            half3 cSmoke = SrgbToShader(half3(0.14, 0.11, 0.13));
            float intensity = clamp(_Intensity, 0.0, 1.65);

            float bestRank = 0.0;
            half4 bestCol = 0;

            // Check own and adjacent flame column centers with organic jitter for hero + secondary plume rhythm
            [unroll] for (int o = -1; o <= 1; o++)
            {
                float colIdx = baseCol + o;
                float colRand = hash12(float2(colIdx, 7.31));
                float rootX = colIdx * spacing + 3.0 + floor((colRand - 0.5) * 4.4);
                if (abs(cell.x - rootX) > 3.6) continue;

                // Scan downward to find the first top silhouette ledge directly under this column
                float rootY = 0.0;
                float found = 0.0;
                [unroll] for (int dy = 1; dy <= 10; dy++)
                {
                    if (found < 0.5)
                    {
                        float cy = cell.y - dy;
                        float occ = maskCellWorld(float2(rootX, cy), localStep);
                        float openAbove = 1.0 - maskCellWorld(float2(rootX, cy + 1.0), localStep);
                        if (occ * openAbove > 0.5)
                        {
                            rootY = cy;
                            found = 1.0;
                        }
                    }
                }
                if (found < 0.5) continue;

                // Anchor seed to (column, coarse ledge band) so ears/shoulders/arms get distinct big & small plumes
                float seed = hash12(float2(colIdx, floor(rootY * 0.22)) + 17.3);
                if (seed < 0.36) continue;

                float2 d = cell - float2(rootX, rootY);
                float isHero = step(0.64, seed);
                float phase = frame * (isHero > 0.5 ? 0.56 : 0.72) + seed * 19.3 + colIdx * 2.1;
                float flicker = sin(phase) * 0.74 + sin(phase * 1.93 + 1.3) * 0.44;
                float baseH = isHero > 0.5
                    ? lerp(4.6, 7.6, frac(seed * 7.13))
                    : lerp(2.5, 4.6, frac(seed * 11.7));
                float maxH = clamp((baseH + (isHero > 0.5 ? 1.05 : 0.75) * flicker) * growth, 0.0, 8.2);
                if (maxH < 1.0) continue;

                float hFrac = saturate((d.y - 0.5) / max(maxH, 0.5));
                float swayAmt = isHero > 0.5 ? (0.35 + hFrac * 1.15) : (0.25 + hFrac * 0.85);
                float sway = clamp(round(sin(hFrac * 3.8 - phase * 1.08) * swayAmt), -1.0, 1.0);
                float sx = d.x - sway;
                float ax = abs(sx);

                float baseW = isHero > 0.5
                    ? lerp(1.75, 2.55, frac(seed * 13.7))
                    : lerp(1.15, 1.65, frac(seed * 17.9));
                // Taper with slight organic waist bulge near base and sharp 1px dancing tip
                float profile = pow(saturate(1.0 - hFrac), 0.78) * (1.0 + 0.14 * sin(hFrac * 3.14159));
                float halfW = baseW * profile;
                // Carve an asymmetric flickering lick notch on upper flank of tall plumes so they read sculpted, not triangular
                float notchSide = sin(phase * 0.55 + seed * 9.0) >= 0.0 ? 1.0 : -1.0;
                float isNotch = isHero * step(0.46, hFrac) * (1.0 - step(0.76, hFrac)) *
                                step(0.5, sx * notchSide) * step(floor(halfW + 0.18), ax);
                float inY = step(0.5, d.y) * (1.0 - step(maxH + 0.15, d.y));
                float inFlame = inY * step(ax, floor(halfW + 0.24)) * (1.0 - isNotch);

                if (inFlame > 0.5)
                {
                    float core = saturate((1.0 - hFrac * 1.38) * (1.0 - ax / max(halfW + 0.55, 0.9)));
                    bool isRimTip = (hFrac >= 0.72) || (ax >= floor(halfW + 0.24) && hFrac >= 0.42);
                    half3 col = (core > 0.62 && hFrac < 0.36) ? cCore
                              : (core > 0.28 && hFrac < 0.62 ? cMid
                              : (isRimTip ? cEdge : cOuter));
                    if (retiring > 0.5)
                        col = lerp(cRet, col, saturate(growth * 1.1));
                    float rank = 2.0 + core + isHero * 0.25;
                    if (rank > bestRank)
                    {
                        bestRank = rank;
                        bestCol = half4(col * intensity, saturate(0.96 * growth * _Opacity));
                    }
                    continue;
                }

                // 2 staggered detached 1px pixel embers pinching off flame tips (clamped strictly inside 9px top padding)
                [unroll] for (int sp = 0; sp < 2; sp++)
                {
                    if (sp == 1 && isHero < 0.5) continue;
                    float tipCycle = frac(clock * (2.1 + seed * 0.85) + seed * 7.1 + sp * 0.48);
                    float tipY = min(floor(maxH + 0.6 + tipCycle * (2.2 + sp * 0.7)), 8.0);
                    float tipX = sway + clamp(round(sin(tipCycle * 6.28 + seed * 11.0 + sp * 3.1) * 0.85), -1.0, 1.0);
                    if (growth > 0.32 && seed > 0.42 && tipCycle < 0.72 && abs(d.x - tipX) < 0.2 && abs(d.y - tipY) < 0.2)
                    {
                        float rank = 1.25 - sp * 0.1;
                        if (rank > bestRank)
                        {
                            bestRank = rank;
                            half3 scol = tipCycle < 0.28 ? cMid : (tipCycle < 0.56 ? cOuter : cEdge);
                            bestCol = half4(scol * intensity, saturate((0.92 - tipCycle * 0.32) * growth * _Opacity));
                        }
                    }
                }

                // Reserve dark soot wisps strictly for retirement fade-out
                if (retiring > 0.5)
                {
                    float smokeCycle = frac(clock * 1.4 + seed * 3.7);
                    float smokeY = min(floor(maxH + 1.0 + smokeCycle * 2.5), 8.0);
                    float smokeX = sway + clamp(round(sin(smokeCycle * 4.5 + seed * 8.0) * 0.8), -1.0, 1.0);
                    if (abs(d.x - smokeX) < 0.6 && abs(d.y - smokeY) < 0.6 && smokeCycle > 0.12 && smokeCycle < 0.84)
                    {
                        float rank = 0.6;
                        if (rank > bestRank)
                        {
                            bestRank = rank;
                            bestCol = half4(cSmoke, 0.52 * (1.0 - smokeCycle) * _Opacity);
                        }
                    }
                }
            }

            if (bestRank > 0.0) return bestCol;

            // Delicate upward-licking crimson/vermilion 1px flank wisps along steep vertical edges (torso/limbs)
            float mL = maskCellWorld(cell + float2(-1, 0), localStep);
            float mR = maskCellWorld(cell + float2( 1, 0), localStep);
            float mD = maskCellWorld(cell + float2( 0,-1), localStep);
            if (max(mL, mR) > 0.5 && mD < 0.5)
            {
                float bandY = floor((cell.y - floor(clock * 9.5)) * 0.45);
                float h = hash12(float2(cell.x * 1.37, bandY) + 41.2);
                if (h > 0.68)
                {
                    half3 wcol = h > 0.90 ? cMid : (h > 0.78 ? cOuter : cEdge);
                    if (retiring > 0.5) wcol = lerp(cRet, wcol, saturate(growth * 1.1));
                    return half4(wcol * intensity, saturate(0.84 * growth * _Opacity));
                }
            }
            return 0;
        }

        // ---------------------------------------------------------------------
        // Electrified (Mode 5): Restrained 1px stepped pixel lightning arcs anchored to true visible body bounds
        // ---------------------------------------------------------------------
        float ElectricBurst(float clock, out float echo)
        {
            float rate = 1.65;
            float cycle = floor(clock * rate);
            float ph = frac(clock * rate);
            float s1 = 0.06 + hash12(float2(cycle, 7.1)) * 0.20;
            float w1 = 0.11 + hash12(float2(cycle, 19.3)) * 0.07;
            float b1 = step(s1, ph) * (1.0 - step(s1 + w1, ph));
            float e1 = step(s1 + w1, ph) * (1.0 - step(s1 + w1 + 0.07, ph));

            float s2 = s1 + w1 + 0.22 + hash12(float2(cycle, 31.7)) * 0.16;
            float w2 = 0.08 + hash12(float2(cycle, 47.9)) * 0.06;
            float b2 = step(s2, ph) * (1.0 - step(s2 + w2, ph));
            float e2 = step(s2 + w2, ph) * (1.0 - step(s2 + w2 + 0.06, ph));

            echo = max(e1, e2);
            return max(b1, b2);
        }

        float JaggedBolt(float2 cell, float tick, float seed, float baseCoord, float bandCenter, float halfSpan, float ampPx, bool horizontal)
        {
            float2 c = horizontal ? cell.yx : cell.xy;
            float segLen = 3.0;
            float seg = floor(c.y / segLen);
            float fracY = frac(c.y / segLen);
            float n0 = (hash12(float2(seg, tick + seed)) - 0.5) * (ampPx * 2.0);
            float n1 = (hash12(float2(seg + 1.0, tick + seed)) - 0.5) * (ampPx * 2.0);
            float boltX = floor(baseCoord + lerp(n0, n1, fracY) + 0.5);
            float prevX = floor(baseCoord + lerp(n0, n1, max(0.0, fracY - 1.0 / segLen)) + 0.5);
            float dist = abs(c.x - boltX);
            float inSpan = step(abs(c.y - bandCenter), halfSpan);

            // Strictly 1px crisp core + minimal 1px cobalt corner bridge only on step jumps
            float bridge = step(min(boltX, prevX) - 0.1, c.x) * step(c.x, max(boltX, prevX) + 0.1);
            float rimPx = (bridge > 0.5 && dist >= 0.48 && dist < 1.55) ? 1.0 : 0.0;
            float mainVal = dist < 0.48 ? 2.0 : rimPx;
            return inSpan * mainVal;
        }

        half4 RenderElectric(float2 body, float2 cell, float2 localStep, float clock, float growth, float retiring, bool exterior, float4 visRect)
        {
            float echo = 0.0;
            float burst = ElectricBurst(clock, echo);
            burst = max(burst, (1.0 - step(0.14, _BodyClock)));
            if (retiring > 0.5) { burst *= growth; echo *= growth; }
            float active = max(burst, echo * 0.50);

            float tick = floor(clock * 14.0);
            float prevTick = tick - 1.0;

            float inside = maskCellWorld(cell, localStep);
            float m1 = max(max(maskCellWorld(cell + float2(1,0), localStep), maskCellWorld(cell + float2(-1,0), localStep)),
                           max(maskCellWorld(cell + float2(0,1), localStep), maskCellWorld(cell + float2(0,-1), localStep)));
            float m2 = max(max(maskCellWorld(cell + float2(2,0), localStep), maskCellWorld(cell + float2(-2,0), localStep)),
                           max(maskCellWorld(cell + float2(0,2), localStep), maskCellWorld(cell + float2(0,-2), localStep)));

            // Tight 1-2px silhouette hug (never a 3px bloated halo around slim 16-PPU characters)
            float nearBody = exterior ? (1.0 - inside) * max(m1, m2) : inside;
            if (nearBody < 0.5) return 0;

            // Bloom-safe crisp high-voltage palette: vivid electric sapphire edge + clean ice-cyan core
            half3 cDark  = SrgbToShader(half3(0.04, 0.18, 0.56));
            half3 cBlue  = SrgbToShader(half3(0.08, 0.58, 1.00));
            half3 cCore  = half3(0.62, 0.90, 1.12);

            half tintMax = max(_Tint.r, max(_Tint.g, _Tint.b));
            half3 tintNorm = tintMax > 0.01 ? _Tint.rgb / tintMax : half3(0.22, 0.62, 1.0);
            cBlue = lerp(cBlue, saturate(tintNorm) * 0.88 + half3(0.06, 0.18, 0.28), 0.30);
            float inten = clamp(_Intensity, 0.0, 1.25);

            // Quiet-gap ambient static cue: delicate 1px perimeter sparks + tiny crackle ticks
            if (active < 0.05)
            {
                if (!exterior || growth < 0.15) return 0;
                float idleTick = floor(clock * 11.0);
                float2 stTile = floor(cell / 8.0);
                float stSeed = hash12(stTile + idleTick * 4.7);
                if (stSeed > 0.78 && (m1 + m2) > 0.5)
                {
                    float2 spC = stTile * 8.0 + 3.0 + floor((hash22(stTile + idleTick * 1.3) - 0.5) * 3.0);
                    float2 sd = abs(cell - spC);
                    if (sd.x + sd.y < 0.5)
                        return half4(cCore * inten, 0.90 * growth * _Tint.a * _Opacity);
                    if (sd.x + sd.y <= 1.1 && stSeed > 0.90)
                        return half4(cBlue * inten, 0.80 * growth * _Tint.a * _Opacity);
                }
                float microSeg = m1 * step(0.90, hash12(floor(cell * 0.45) + idleTick * 9.3)) * step(0.58, hash12(cell + idleTick * 13.1));
                if (microSeg > 0.5)
                    return half4(cBlue * inten, 0.80 * growth * _Tint.a * _Opacity);
                return 0;
            }

            // Anchor bolts strictly to the real visible body rectangle (immune to 12x12/16x16 empty sprite canvases)
            float2 visMinLocal = localAt(visRect.xy);
            float2 visMaxLocal = localAt(visRect.zw);
            float2 visCenterCell = floor(((visMinLocal + visMaxLocal) * 0.5) / max(localStep, 0.00001));
            float2 visSizePx = max((visMaxLocal - visMinLocal) / max(localStep, 0.00001), float2(8.0, 12.0));
            float widthPx = clamp(visSizePx.x, 8.0, 32.0);
            float heightPx = clamp(visSizePx.y, 12.0, 42.0);
            float2 boltCell = cell - visCenterCell;

            // Primary short localized flank arc (6..13px tall, alternates sides & vertical zones — never a full-body lightning rod!)
            float sideA = step(0.5, hash12(float2(tick, 2.3))) * 2.0 - 1.0;
            float baseA = sideA * widthPx * (0.18 + hash12(float2(tick, 5.7)) * 0.24);
            float centerA = (hash12(float2(tick, 11.3)) - 0.5) * heightPx * 0.46;
            float halfA = clamp(heightPx * (0.15 + hash12(float2(tick, 14.9)) * 0.08), 3.0, 6.5);
            float bA = JaggedBolt(boltCell, tick, 3.1, baseA, centerA, halfA, 2.0, false);

            // Secondary brief opposite-flank crackle on ~42% of burst ticks
            float showB = step(0.58, hash12(float2(tick, 27.1)));
            float baseB = -sideA * widthPx * (0.20 + hash12(float2(tick, 33.4)) * 0.24);
            float centerB = -centerA * 0.55 + (hash12(float2(tick, 37.9)) - 0.5) * heightPx * 0.22;
            float halfB = clamp(heightPx * (0.11 + hash12(float2(tick, 41.2)) * 0.05), 2.5, 4.5);
            float bB = showB * JaggedBolt(boltCell, tick, 17.7, baseB, centerB, halfB, 1.8, false);

            // Optional short horizontal cross-arc on ~30% of burst ticks
            float showH = step(0.70, hash12(float2(tick, 53.7)));
            float baseH = (hash12(float2(tick, 9.2)) - 0.5) * heightPx * 0.44;
            float centerH = (hash12(float2(tick, 61.5)) - 0.5) * widthPx * 0.25;
            float halfH = clamp(widthPx * 0.28, 3.0, 6.0);
            float bH = showH * JaggedBolt(boltCell, tick, 41.3, baseH, centerH, halfH, 1.6, true);
            float bolt = max(max(bA, bB), bH);

            // Subtle cobalt afterglow from previous 14fps step
            float prevSideA = step(0.5, hash12(float2(prevTick, 2.3))) * 2.0 - 1.0;
            float prevBaseA = prevSideA * widthPx * (0.18 + hash12(float2(prevTick, 5.7)) * 0.24);
            float prevCenterA = (hash12(float2(prevTick, 11.3)) - 0.5) * heightPx * 0.46;
            float prevHalfA = clamp(heightPx * (0.15 + hash12(float2(prevTick, 14.9)) * 0.08), 3.0, 6.5);
            float ghost = step(1.5, JaggedBolt(boltCell, prevTick, 3.1, prevBaseA, prevCenterA, prevHalfA, 2.0, false));

            // Selective crisp 1px silhouette crackle + compact '+' static pips (never wraps whole perimeter solid)
            float edgeArc = 0.0;
            float edgeHot = 0.0;
            float sparkCross = 0.0;
            if (exterior)
            {
                float arcSeg = hash12(floor(cell * 0.34) + tick * 3.7);
                float arcFine = hash12(floor(cell * 0.58) + tick * 7.3);
                edgeArc = m1 * step(0.82, arcSeg) * step(0.45, arcFine) * burst;
                edgeHot = m1 * step(0.95, arcSeg) * step(0.65, arcFine) * burst;
                float hopArc = m2 * (1.0 - m1) * step(0.93, hash12(floor(cell * 0.40) + tick * 11.1)) * burst;
                edgeArc = max(edgeArc, hopArc);

                float2 spTile = floor(cell / 8.0);
                float spSeed = hash12(spTile + tick * 5.3);
                if (spSeed > 0.88 && (m1 + m2) > 0.5)
                {
                    float2 spC = spTile * 8.0 + 3.0 + floor((hash22(spTile + tick) - 0.5) * 3.0);
                    float2 sd = abs(cell - spC);
                    if ((sd.x < 0.1 && sd.y <= 1.1) || (sd.y < 0.1 && sd.x <= 1.1))
                        sparkCross = (sd.x + sd.y < 0.5) ? 2.0 : 1.0;
                }
            }

            float lvl = max(bolt * step(0.2, burst), max(max(edgeArc, edgeHot * 2.0), sparkCross));
            if (lvl > 1.5)
                return half4(cCore * inten, 0.94 * growth * _Tint.a * _Opacity);
            if (lvl > 0.5)
                return half4(cBlue * inten, 0.86 * growth * _Tint.a * _Opacity);
            if (ghost > 0.5 && active > 0.2)
                return half4(lerp(cDark, cBlue, 0.42) * inten, 0.28 * growth * _Tint.a * _Opacity);
            return 0;
        }

        // ---------------------------------------------------------------------
        // Fallback delicate natural fractal Frost (Mode 2) when EntityBodySurface is used directly
        // ---------------------------------------------------------------------
        half4 RenderFrostSurface(half4 source, float2 uv, float2 body, float2 cell, float2 localStep, float clock, float presence, float growth)
        {
            float2 localUV = (uv - _BodySourceUVRect.xy) / max(_BodySourceUVRect.zw, float2(0.0001, 0.0001));
            float2 fUV = localUV * (max(_FrostScale, 0.25) * 1.04) + float2(0.13, 0.27);
            float frost = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, fUV).r;
            float fine  = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, fUV + float2(0.0016, 0.0016)).r;
            float ridge = saturate((frost - fine) * 8.4);

            float upperRim = 1.0 - maskCellWorld(cell + float2(0, 1), localStep);
            float sideRim  = 1.0 - min(maskCellWorld(cell + float2(1, 0), localStep), maskCellWorld(cell + float2(-1, 0), localStep));
            float deposit  = smoothstep(0.22, 0.62, frost + upperRim * 0.23 + sideRim * 0.07);
            float faceClear = (1.0 - smoothstep(0.11, 0.25, abs(body.x - 0.50))) *
                              smoothstep(0.60, 0.78, body.y) * (1.0 - smoothstep(0.88, 0.98, body.y));
            float coverage = deposit * growth * saturate(_FrostAmount) * (1.0 - faceClear * 0.72);
            float crystalSeed = saturate(0.08 + (1.0 - frost) * 0.46 + localUV.y * 0.22 - upperRim * 0.12);
            if (_BodyPresence >= 0.0) coverage *= smoothstep(crystalSeed, crystalSeed + 0.18, presence);

            half3 safeSrc = min(source.rgb, half3(0.58h, 0.63h, 0.68h));
            half value = dot(safeSrc, half3(0.2126h, 0.7152h, 0.0722h));
            half3 cThin  = SrgbToShader(half3(0.46, 0.70, 0.80));
            half3 cMid   = SrgbToShader(half3(0.63, 0.80, 0.86));
            half3 cTip   = SrgbToShader(half3(0.76, 0.87, 0.91));
            half3 cGlint = SrgbToShader(half3(0.82, 0.91, 0.95));

            half3 rime = lerp(cThin, cMid, saturate(value * 0.42h + frost * 0.58h));
            rime = lerp(rime, cTip, saturate(ridge * 0.72 + upperRim * deposit * 0.48));
            float sparkle = step(0.988, hash12(cell + floor(clock * 2.4) * 11.7)) * step(0.40, deposit);
            rime = lerp(rime, cGlint, sparkle * 0.78);

            half3 chillBase = lerp(safeSrc * half3(0.70h, 0.87h, 0.96h), cThin, 0.22h);
            float baseChill = 0.16 * growth;
            float outAlpha = max(baseChill, coverage * 0.88);
            half3 outCol = lerp(chillBase, lerp(safeSrc * half3(0.68h, 0.85h, 0.95h), rime, 0.78h), saturate(coverage * 1.28));
            outCol = min(outCol, half3(0.47, 0.62, 0.70));
            return half4(outCol * clamp(_Intensity, 0.0, 1.08), source.a * outAlpha * _Tint.a * _Opacity);
        }

        // ---------------------------------------------------------------------
        // Main BodySurface pass
        // ---------------------------------------------------------------------
        half4 BloodSurfaceOriginal(Varyings input)
        {
            float2 worldScale, pxUV, cell;
            float worldStep;
            ComputePixelGrid(input.body, worldScale, worldStep, pxUV, cell);
            float2 localStep = worldStep / worldScale;

            float presence = _BodyPresence < 0.0 ? smoothstep(0.03, 0.45, _BodyClock) : saturate(_BodyPresence);
            float growth = _BodyPresence < 0.0 ? presence : smoothstep(0.0, 1.0, presence);
            float clock = _BodyClock * max(_MotionSpeed, 0.0);

            if (_BodyLayer > 0.5)
            {
                if (input.color.a < 0.001) return 0;
                half4 ext = 0;
                if (_Mode > 8.5)
                    ext = RenderFrozenSolidExterior(input.body, cell, localStep, clock, presence, _BodyRetiring, input.opaqueY);
                else if (_Mode > 2.5 && _Mode < 3.5)
                    ext = RenderBurningExterior(cell, localStep, clock, growth, _BodyRetiring);
                else if (_Mode > 4.5 && _Mode < 5.5)
                    ext = RenderElectric(input.body, cell, localStep, clock, growth, _BodyRetiring, true, input.visRect);
                else if (_Mode > 1.5 && _Mode < 2.5)
                {
                    float outside = 1.0 - maskCellWorld(cell, localStep);
                    float upCrust = maskCellWorld(cell + float2(0, -1), localStep) * step(0.32, hash12(float2(floor(cell.x * 0.5), 11.7)));
                    float icicle  = maskCellWorld(cell + float2(0, 1), localStep) * step(0.84, hash12(float2(cell.x, 31.3)));
                    if (outside * max(upCrust, icicle) >= 0.5)
                    {
                        half3 cCrust = SrgbToShader(half3(0.70, 0.83, 0.89));
                        half3 cIce   = SrgbToShader(half3(0.52, 0.75, 0.84));
                        half3 cGlint = SrgbToShader(half3(0.82, 0.91, 0.95));
                        float twink  = step(0.985, hash12(cell + floor(clock * 2.2) * 7.3));
                        half3 col = twink > 0.5 ? cGlint : (upCrust > 0.5 ? cCrust : cIce);
                        float a = (upCrust > 0.5 ? 0.58 : 0.48) * growth * _Tint.a * _Opacity;
                        ext = half4(min(col, half3(0.47, 0.62, 0.70)) * clamp(_Intensity, 0.0, 1.08), a);
                    }
                }
                else if (_Mode > 3.5 && _Mode < 4.5)
                {
                    // Fallback borderless filled toxic lozenge bubbles when BodyVisibleStatus isn't selected
                    float alpha = 0;
                    half3 col = 0;
                    [unroll] for (int i = 0; i < 4; i++)
                    {
                        float t = clock * 0.35 + i * 0.25;
                        float cyc = floor(t), age = frac(t);
                        float sd = hash12(float2(i + 5.0, cyc + 13.0));
                        float2 cPos = float2(lerp(0.25, 0.75, i / 3.0 + (sd - 0.5) * 0.1), lerp(input.opaqueY.x, input.opaqueY.y, age));
                        float2 cCell = floor(localAt(cPos) / max(localStep, 0.00001));
                        float2 d = cell - cCell;
                        float m = abs(d.x) + abs(d.y);
                        float vis = step(0.08, age) * (1.0 - step(0.88, age)) * step(m, 1.1);
                        if (vis > alpha)
                        {
                            alpha = vis * 0.84;
                            col = (d.x == -1 && d.y == 0) ? SrgbToShader(half3(0.58, 1.0, 0.32)) : saturate(_Tint.rgb);
                        }
                    }
                    ext = half4(col * clamp(_Intensity, 0.0, 2.0), alpha * growth * _Tint.a * _Opacity);
                }
                ext.a *= input.color.a;
                return ext;
            }

            // Surface layer (_BodyLayer <= 0.5)
            if ((_Mode > 3.5 && _Mode < 4.5) || (_Mode > 6.5 && _Mode < 8.5)) return 0;

            half4 source = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
            if (source.a * input.color.a < 0.02) return 0;

            if (_Mode > 8.5)
            {
                half4 r = RenderFrozenSolidSurface(source, input.uv, input.body, cell, localStep, clock, presence, _BodyRetiring, input.opaqueY);
                r.a *= input.color.a;
                return r;
            }

            if (_Mode > 2.5 && _Mode < 3.5)
            {
                // Intermittent warm crimson-orange firelight bounce on contour edges (avoids uniform yellow outline wire!)
                float topRim = 1.0 - maskCellWorld(cell + float2(0, 1), localStep);
                float sideRim = 1.0 - min(maskCellWorld(cell + float2(1, 0), localStep), maskCellWorld(cell + float2(-1, 0), localStep));
                float tick = floor(clock * 10.0);
                float patchTop = step(0.42, hash12(float2(floor(cell.x * 0.28), floor(cell.y * 0.25)) + tick * 2.3));
                float patchSide = step(0.58, hash12(floor(cell * 0.38) + tick * 3.1));
                float ember = max(topRim * patchTop * 0.76, sideRim * patchSide * 0.54) * lerp(0.95, 0.65, saturate(input.body.y));
                if (ember < 0.05) return 0;
                half3 deepRim = SrgbToShader(half3(0.88, 0.20, 0.025));
                half3 warmRim = SrgbToShader(half3(1.00, 0.46, 0.05));
                half3 hotRim  = SrgbToShader(half3(1.00, 0.70, 0.14));
                float h = hash12(cell + tick * 1.7);
                half3 col = (h > 0.80 && topRim > 0.5) ? hotRim : (h > 0.42 ? warmRim : deepRim);
                if (_BodyRetiring > 0.5) col = SrgbToShader(half3(0.38, 0.05, 0.02));
                return half4(col * clamp(_Intensity, 0.0, 1.65), source.a * input.color.a * saturate(ember) * growth * 0.40 * _Opacity);
            }

            if (_Mode > 1.5 && _Mode < 2.5)
            {
                half4 r = RenderFrostSurface(source, input.uv, input.body, cell, localStep, clock, presence, growth);
                r.a *= input.color.a;
                return r;
            }

            if (_Mode > 4.5 && _Mode < 5.5)
            {
                half4 e = RenderElectric(input.body, cell, localStep, clock, growth, _BodyRetiring, false, input.visRect);
                e.a *= source.a * input.color.a;
                return e;
            }

            if (_Mode > 5.5 && _Mode < 6.5)
            {
                // Crisp fallback bleeding lacerations with 3-step pixel crimson ramp
                float2 tile = floor(cell / float2(7, 9));
                float2 part = cell - tile * float2(7, 9);
                float chosen = step(0.62, hash12(tile + 29.3));
                float dir = step(0.5, hash12(tile + 7.7)) * 2.0 - 1.0;
                float slash = step(abs((part.x - 3.0) - dir * (part.y - 5.0) * 0.65), 0.75) * step(3.0, part.y) * step(part.y, 7.0);
                float dripLen = 1.0 + floor(frac(clock * 0.7 + hash12(tile)) * 3.5);
                float drip = step(abs(part.x - 3.0), 0.4) * step(3.0 - dripLen, part.y) * step(part.y, 3.0);
                float mark = max(slash, drip) * chosen * step(0.18, input.body.y) * step(input.body.y, 0.82);
                half3 dark = _Tint.rgb * half3(0.24, 0.08, 0.14);
                half3 wet  = _Tint.rgb * half3(1.25, 0.38, 0.42);
                half3 col  = lerp(dark, wet, step(part.y, 3.5) * 0.75 + step(part.x, 3.1) * 0.35);
                return half4(saturate(col * _Intensity), source.a * input.color.a * mark * growth * 0.88 * _Tint.a * _Opacity);
            }

            // ShadowPulse (Mode 0) & Glow (Mode 1): _BodyMask is not created for Kind < Frozen, so sample _MainTex alpha.
            float2 glowTexel = _BodySourceTexelSize.xy;
            float aR = sourceAlpha(input.uv + float2(glowTexel.x, 0));
            float aL = sourceAlpha(input.uv - float2(glowTexel.x, 0));
            float aU = sourceAlpha(input.uv + float2(0, glowTexel.y));
            float aD = sourceAlpha(input.uv - float2(0, glowTexel.y));
            float rim = 1.0 - min(min(aR, aL), min(aU, aD));
            float2 outDir = float2(aL - aR, aD - aU);
            float2 outN = length(outDir) > 0.001 ? normalize(outDir) : float2(-0.55, 0.83);
            float rimKey = saturate(dot(outN, normalize(float2(-0.62, 0.78))) * 0.5 + 0.5);
            half3 tint = _Tint.rgb;
            if (_Mode < 0.5)
            {
                // Spectral obsidian-amethyst phantom afterimage: Bayer4 interior depth + directional orchid crest rim
                float op = saturate(_Opacity);
                float bayer = Bayer4(cell);
                float aR2 = sourceAlpha(input.uv + float2(glowTexel.x * 2.0, 0));
                float aL2 = sourceAlpha(input.uv - float2(glowTexel.x * 2.0, 0));
                float aU2 = sourceAlpha(input.uv + float2(0, glowTexel.y * 2.0));
                float aD2 = sourceAlpha(input.uv - float2(0, glowTexel.y * 2.0));
                float innerBand = (1.0 - rim) * (1.0 - min(min(aR2, aL2), min(aU2, aD2)));

                float fillVis = op > 0.48 ? 1.0 : step(bayer, saturate(op * 2.05));
                float rimVis  = op > 0.30 ? 1.0 : step(bayer * 0.78, saturate(op * 2.75));

                half3 voidCore  = SrgbToShader(half3(0.11, 0.03, 0.24)) + tint * 0.22;
                half3 voidSmoke = SrgbToShader(half3(0.30, 0.10, 0.56)) + tint * 0.34;
                half3 rimDeep   = SrgbToShader(half3(0.34, 0.10, 0.60)) + tint * 0.28;
                half3 rimMid    = SrgbToShader(half3(0.66, 0.24, 0.94)) + tint * 0.36;
                half3 rimCrest  = half3(0.78, 0.34, 1.12);

                // Subtle Bayer4 depth dither hugging upper/outer edges + rising phantom scan shimmer
                float depthBias = saturate(innerBand * 0.72 + (1.0 - saturate(input.body.y)) * 0.28);
                float smokeStep = step(bayer, depthBias * 0.68);
                float scanLine  = step(0.92, sin(cell.y * 0.55 - clock * 6.5)) * step(bayer, 0.45);
                half3 fillCol   = (smokeStep > 0.5 || scanLine > 0.5) ? voidSmoke : voidCore;

                // Directional rim breaks flat uniform wireframe sticker look
                float crestWave = saturate(rimKey * 0.78 + 0.22 * (0.5 + 0.5 * sin(clock * 4.5 + cell.y * 0.22)));
                half3 rimCol = crestWave > 0.66 ? lerp(rimMid, rimCrest, saturate(op * 1.4))
                             : (crestWave > 0.34 ? rimMid : rimDeep);
                // Delicate phantom shimmer pip right at tail dissolve frontier
                float tailSpark = (op <= 0.48 && rim > 0.5 && rimVis > 0.5 && step(0.86, hash12(cell + floor(clock * 8.0) * 5.3)) > 0.5) ? 1.0 : 0.0;
                if (tailSpark > 0.5) rimCol = rimCrest;

                half3 col = rim > 0.5 ? rimCol : fillCol;
                float vis = rim > 0.5 ? rimVis : fillVis;
                float rimAlpha = lerp(0.56, 0.92, crestWave);
                float fillAlpha = lerp(0.58, 0.72, smokeStep);
                float a = (rim > 0.5 ? rimAlpha : fillAlpha) * vis * saturate(op * 1.45) * max(_Tint.a, 0.65);
                return half4(col * clamp(_Intensity, 0.0, 1.85), source.a * input.color.a * saturate(a));
            }
            else
            {
                // Preserve Linear/HDR _Tint.rgb directly with hue-faithful bloom ceiling so bright white sprites stay crisp!
                float sweep = frac(clock * 0.46);
                float diag = input.body.x * 0.44 + input.body.y * 0.84;
                float center = sweep * 1.98 - 0.38;
                float mainBand = 1.0 - smoothstep(0.010, 0.062, abs(diag - center));
                float thinBand = 1.0 - smoothstep(0.004, 0.022, abs(diag - (center - 0.095)));
                float sheen = saturate(mainBand * 0.64 + thinBand * 0.40);

                // Tiny crisp 1px pixel sparkle pips riding along the traveling sheen wave
                float glint = step(0.968, hash12(cell + floor(clock * 4.2) * 9.7)) * step(0.28, sheen);

                float pulse = 0.86 + 0.14 * sin(clock * 3.8);
                float rimWave = sin(clock * 4.2 + cell.y * 0.24 - cell.x * 0.16) * 0.5 + 0.5;
                float rimFocus = saturate(rimKey * 0.58 + rimWave * 0.42);
                float rimSpark = smoothstep(0.56, 0.94, rimFocus);

                half srcLuma = dot(source.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                half hoodShoulder = rcp(1.0h + srcLuma * 0.36h);

                half tintPeak = max(tint.r, max(tint.g, tint.b));
                half3 tintHue = tintPeak > 0.001h ? tint / tintPeak : half3(0.45h, 0.82h, 0.95h);
                half3 baseGlow = lerp(tint * 0.96h, tintHue * 0.68h, 0.35h);
                half3 hiGlow   = lerp(tint * 1.10h, tintHue * 0.86h + half3(0.18h, 0.24h, 0.26h), 0.50h);
                half3 rimCol   = lerp(baseGlow * 0.88h, hiGlow, rimSpark * 0.72h + 0.24h) * pulse;
                half3 bodyCol  = lerp(baseGlow * 0.88h, hiGlow, saturate(mainBand * 0.88h + thinBand * 0.60h + glint));

                half3 col = (rim > 0.5 ? rimCol : bodyCol) * clamp(_Intensity, 0.0, 1.55);
                // Hue-preserving soft cap keeps luminous aura vivid while preventing white helmet blowout
                half peak = max(col.r, max(col.g, col.b));
                half cap = lerp(0.96h, 0.78h, saturate(srcLuma * 0.95h));
                col *= min(1.0h, cap / max(peak, 0.001h));

                float rimCov = rim * lerp(0.58, 0.88, rimFocus) * lerp(0.82, 1.0, hoodShoulder);
                float bodyCov = sheen * lerp(0.38, 0.52, hoodShoulder) + glint * 0.64;
                float cov = growth * saturate(0.05 + max(rimCov, bodyCov));
                return half4(col, source.a * input.color.a * cov * _Tint.a * _Opacity);
            }
        }

        Varyings maskVert(Attributes input)
        {
            Varyings output;
            float3 world = TransformObjectToWorld(input.positionOS.xyz * _Flip.xyz);
            output.uv = input.uv;
            output.body = (mul(_BodyWorldToLocal, float4(world, 1)).xy - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            output.opaqueY = float2(0, 1);
            output.visRect = float4(0, 0, 1, 1);
            output.color = input.color * _RendererColor;
            output.positionCS = float4(output.body * 2 - 1, 0, 1);
            #if UNITY_UV_STARTS_AT_TOP
                output.positionCS.y = -output.positionCS.y;
            #endif
            return output;
        }

        half4 maskFrag(Varyings input) : SV_Target
        {
            half alpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a * input.color.a;
            return half4(alpha, alpha, alpha, alpha);
        }

        half4 frag(Varyings input) : SV_Target
        {
            half4 color = BloodSurfaceOriginal(input);
            color.a *= step(0.001, _Intensity);
            return _Mode > 5.5 && _Mode < 6.5 ? ZEVisualColor(color, _VisualPaletteMode, _VisualPaletteInk.rgb) : color;
        }
        ENDHLSL

        Pass
        {
            Name "BodySurface"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            ENDHLSL
        }
        Pass
        {
            Name "BodyMask"
            Tags { "LightMode"="BodySilhouette" }
            Blend One One
            BlendOp Max
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex maskVert
            #pragma fragment maskFrag
            ENDHLSL
        }
    }
}
