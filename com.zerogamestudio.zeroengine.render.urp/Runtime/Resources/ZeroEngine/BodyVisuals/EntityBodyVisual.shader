Shader "ZeroEngine/BodyVisuals/EntityBodyVisual"
{
    Properties
    {
        [HideInInspector] _VisualPaletteMode ("Palette mode", Float) = 0
        [HideInInspector] _VisualPaletteInk ("Palette ink", Vector) = (.2,.22,.25,1)

        [PerRendererData] _MainTex ("身体贴图", 2D) = "white" {}
        _Tint ("效果颜色", Color) = (0.16,0.07,0.28,0.65)
        _Mode ("表现类型", Float) = 0
        _Intensity ("亮度", Float) = 1
        _Opacity ("透明度", Float) = 1
        _PatternScale ("纹理密度", Float) = 9
        _MotionSpeed ("流动速度", Float) = 1.4
        _BodyClock ("实体时钟", Float) = 0
        [HideInInspector] _BodyPresence ("Presence", Float) = -1
        [HideInInspector] _BodyRetiring ("Retiring", Float) = 0
        [HideInInspector] _BodyMask ("实时身体轮廓", 2D) = "black" {}
        [HideInInspector] _BodyPixelSize ("来源像素尺寸", Float) = 0.0625
        [HideInInspector] _BodySourceUVRect ("Sprite原图范围", Vector) = (0,0,1,1)
        [HideInInspector] _BodyLayer ("表面或附着层", Float) = 0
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
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        TEXTURE2D(_BodyMask); SAMPLER(sampler_BodyMask);
        CBUFFER_START(UnityPerMaterial)
            float _VisualPaletteMode;
            half4 _VisualPaletteInk;
            float4 _MainTex_TexelSize, _BodyMask_TexelSize, _BodySourceUVRect, _Flip, _BodyBounds;
            float4x4 _BodyWorldToLocal;
            half4 _Tint, _RendererColor;
            float _Mode, _Intensity, _Opacity, _PatternScale, _MotionSpeed, _BodyClock, _BodyLayer, _BodyPixelSize;
            float _BodyPresence, _BodyRetiring;
        CBUFFER_END

        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
        struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float2 body : TEXCOORD1; half alpha : COLOR; };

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

        float Bayer4(float2 cell)
        {
            float2 c = floor(frac(cell * 0.25) * 4.0);
            float x0 = step(0.5, fmod(c.x, 2.0));
            float x1 = step(1.5, c.x);
            float y0 = step(0.5, fmod(c.y, 2.0));
            float y1 = step(1.5, c.y);
            return (abs(x0 - y0) * 8.0 + y0 * 4.0 + abs(x1 - y1) * 2.0 + y1 + 0.5) / 16.0;
        }

        Varyings vert(Attributes input)
        {
            Varyings output;
            float3 world = TransformObjectToWorld(input.positionOS.xyz * _Flip.xyz);
            output.positionCS = TransformWorldToHClip(world);
            output.uv = input.uv;
            output.body = (mul(_BodyWorldToLocal, float4(world, 1)).xy - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            output.alpha = input.color.a * _RendererColor.a;
            return output;
        }

        float2 pixelCell(float2 body)
        {
            float2 ws = rcp(max(float2(length(_BodyWorldToLocal[0].xyz), length(_BodyWorldToLocal[1].xyz)), 0.0001));
            float worldStep = clamp(max(_BodyPixelSize, 0.001) * min(ws.x, ws.y), 0.032, 0.0625);
            float2 local = (body - 0.5) / max(_BodyBounds.zw, 0.00001) + _BodyBounds.xy;
            return floor(local * ws / worldStep);
        }

        float pixelMask(float2 cell)
        {
            float2 ws = rcp(max(float2(length(_BodyWorldToLocal[0].xyz), length(_BodyWorldToLocal[1].xyz)), 0.0001));
            float worldStep = clamp(max(_BodyPixelSize, 0.001) * min(ws.x, ws.y), 0.032, 0.0625);
            float2 local = (floor(cell) + 0.5) * (worldStep / ws);
            float2 uv = (local - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            if (any(uv < 0) || any(uv > 1)) return 0;
            return step(0.5, SAMPLE_TEXTURE2D(_BodyMask, sampler_BodyMask, uv).a);
        }

        half4 atmosphere(float2 body)
        {
            if (_Mode < 1.5) return 0; // ShadowPulse/Glow have no _BodyMask
            float2 cell = pixelCell(body);
            float inside = pixelMask(cell);
            if (inside > 0.5) return 0;
            float presence = _BodyPresence < 0.0 ? 1.0 : smoothstep(0.0, 1.0, _BodyPresence);
            if (_Mode < 2.5)
            {
                float colSeed = hash12(float2(floor(cell.x * 0.5), 13.7));
                float cap = pixelMask(cell + float2(0, -1)) * step(0.35, colSeed);
                float tip = pixelMask(cell + float2(0, 1)) * step(0.75, hash12(float2(cell.x, 31.1)));
                float a = max(cap, tip) * 0.85 * presence;
                if (_BodyPresence >= 0.0) a *= step(hash12(floor(cell / 3.0)) * 0.65, _BodyPresence);
                half3 c = cap > 0.5 ? SrgbToShader(half3(0.84, 0.97, 1.0)) : SrgbToShader(half3(0.34, 0.82, 0.98));
                return half4(c * clamp(_Intensity, 0.0, 2.0), a * _Tint.a * _Opacity * step(0.001, _Intensity));
            }
            // Restrained exterior-only pixel flames (1-3px wide, <=5px tall)
            float frame = floor(_BodyClock * _MotionSpeed * 11.0);
            float2 tileSize = float2(6.0, 9.0);
            float2 tile = floor(cell / tileSize);
            float seed = hash12(tile + 8.9);
            if (seed < 0.52) return 0;
            float2 root = tile * tileSize + float2(3.0, 1.0 + floor(seed * 2.0));
            float rooted = 0;
            [unroll] for (int i = 0; i < 3; i++)
            {
                float2 cand = root + float2(i == 1 ? -2 : i == 2 ? 2 : 0, 0);
                float openUp = 1.0 - pixelMask(cand + float2(0, 1));
                if (rooted < 0.5 && pixelMask(cand) * openUp > 0.5) { root = cand; rooted = 1; }
            }
            if (rooted < 0.5) return 0;
            float2 d = cell - root;
            float maxH = clamp((3.0 + floor(seed * 3.0)) * presence, 0.0, 5.0);
            float hFrac = saturate(d.y / max(maxH, 0.5));
            float sway = clamp(round(sin(hFrac * 3.6 - frame * 0.65 + seed * 12.0)), -1.0, 1.0);
            float ax = abs(d.x - sway);
            float hw = floor(1.25 * (1.0 - hFrac) + 0.15);
            float flame = step(1.0, d.y) * (1.0 - step(maxH, d.y)) * step(ax, hw);
            half3 cOut = SrgbToShader(half3(0.92, 0.21, 0.03));
            half3 cMid = SrgbToShader(half3(1.00, 0.64, 0.08));
            half3 cHot = half3(1.32, 1.14, 0.42);
            half3 color = (hFrac < 0.35 && ax < 0.5) ? cHot : (hFrac < 0.68 ? cMid : cOut);
            return half4(color * clamp(_Intensity, 0.0, 2.0), flame * _Tint.a * _Opacity * step(0.001, _Intensity));
        }

        half sourceAlphaAt(float2 uv)
        {
            if (any(uv < _BodySourceUVRect.xy) || any(uv > _BodySourceUVRect.xy + _BodySourceUVRect.zw)) return 0;
            return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).a;
        }

        half4 frag(Varyings input) : SV_Target
        {
            if (_BodyLayer > 0.5) return atmosphere(input.body);
            half4 source = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
            if (source.a * input.alpha < 0.02) return 0;

            float2 texel = _MainTex_TexelSize.xy;
            half aR = sourceAlphaAt(input.uv + float2(texel.x, 0));
            half aL = sourceAlphaAt(input.uv - float2(texel.x, 0));
            half aU = sourceAlphaAt(input.uv + float2(0, texel.y));
            half aD = sourceAlphaAt(input.uv - float2(0, texel.y));
            half inner = min(min(aR, aL), min(aU, aD));
            half edge = step(0.25, source.a - inner);
            float2 outDir = float2(aL - aR, aD - aU);
            float2 outN = length(outDir) > 0.001 ? normalize(outDir) : float2(-0.55, 0.83);
            float rimKey = saturate(dot(outN, normalize(float2(-0.62, 0.78))) * 0.5 + 0.5);
            float2 cell = pixelCell(input.body);
            float clock = _BodyClock * max(_MotionSpeed, 0.0);

            // ShadowPulse (Mode 0): spectral obsidian-amethyst phantom afterimage + directional orchid crest rim
            if (_Mode < 0.5)
            {
                float op = saturate(_Opacity);
                float bayer = Bayer4(cell);
                half inner2 = min(
                    min(sourceAlphaAt(input.uv + float2(texel.x * 2.0, 0)),
                        sourceAlphaAt(input.uv - float2(texel.x * 2.0, 0))),
                    min(sourceAlphaAt(input.uv + float2(0, texel.y * 2.0)),
                        sourceAlphaAt(input.uv - float2(0, texel.y * 2.0))));
                float innerBand = (1.0 - edge) * step(0.25, source.a - inner2);
                half3 voidCore  = SrgbToShader(half3(0.11, 0.03, 0.24)) + _Tint.rgb * 0.22;
                half3 voidSmoke = SrgbToShader(half3(0.30, 0.10, 0.56)) + _Tint.rgb * 0.34;
                half3 rimDeep   = SrgbToShader(half3(0.34, 0.10, 0.60)) + _Tint.rgb * 0.28;
                half3 rimMid    = SrgbToShader(half3(0.66, 0.24, 0.94)) + _Tint.rgb * 0.36;
                half3 rimCrest  = half3(0.78, 0.34, 1.12);

                float fillVis = op > 0.48 ? 1.0 : step(bayer, saturate(op * 2.05));
                float rimVis  = op > 0.30 ? 1.0 : step(bayer * 0.78, saturate(op * 2.75));
                float smokeStep = step(bayer, saturate(innerBand * 0.72 + (1.0 - saturate(input.body.y)) * 0.28) * 0.68);
                float scanLine  = step(0.92, sin(cell.y * 0.55 - clock * 6.5)) * step(bayer, 0.45);
                half3 fillCol   = (smokeStep > 0.5 || scanLine > 0.5) ? voidSmoke : voidCore;

                float crestWave = saturate(rimKey * 0.78 + 0.22 * (0.5 + 0.5 * sin(clock * 4.5 + cell.y * 0.22)));
                half3 rimCol = crestWave > 0.66 ? lerp(rimMid, rimCrest, saturate(op * 1.4))
                             : (crestWave > 0.34 ? rimMid : rimDeep);
                if (op <= 0.48 && edge > 0.5 && rimVis > 0.5 && step(0.86, hash12(cell + floor(clock * 8.0) * 5.3)) > 0.5)
                    rimCol = rimCrest;

                float vis = edge > 0.5 ? rimVis : fillVis;
                half3 col = edge > 0.5 ? rimCol : fillCol;
                float a = (edge > 0.5 ? lerp(0.56, 0.92, crestWave) : lerp(0.58, 0.72, smokeStep)) * vis * saturate(op * 1.45) * max(_Tint.a, 0.65);
                return half4(col * clamp(_Intensity, 0.0, 1.85), source.a * input.alpha * saturate(a) * step(0.001, _Intensity));
            }

            // Glow (Mode 1): bloom-calibrated directional pixel aura + double feathered diagonal sheen + glint pips
            if (_Mode < 1.5)
            {
                float presence = _BodyPresence < 0.0 ? 1.0 : smoothstep(0.0, 1.0, _BodyPresence);
                float sweep = frac(clock * 0.46);
                float diag = input.body.x * 0.44 + input.body.y * 0.84;
                float center = sweep * 1.98 - 0.38;
                float mainBand = 1.0 - smoothstep(0.010, 0.062, abs(diag - center));
                float thinBand = 1.0 - smoothstep(0.004, 0.022, abs(diag - (center - 0.095)));
                float sheen = saturate(mainBand * 0.64 + thinBand * 0.40);
                float glint = step(0.968, hash12(cell + floor(clock * 4.2) * 9.7)) * step(0.28, sheen);

                float pulse = 0.86 + 0.14 * sin(clock * 3.8);
                float rimWave = sin(clock * 4.2 + cell.y * 0.24 - cell.x * 0.16) * 0.5 + 0.5;
                float rimFocus = saturate(rimKey * 0.58 + rimWave * 0.42);
                half srcLuma = dot(source.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                half hoodShoulder = rcp(1.0h + srcLuma * 0.36h);

                half tintPeak = max(_Tint.r, max(_Tint.g, _Tint.b));
                half3 tintHue = tintPeak > 0.001h ? _Tint.rgb / tintPeak : half3(0.45h, 0.82h, 0.95h);
                half3 baseGlow = lerp(_Tint.rgb * 0.96h, tintHue * 0.68h, 0.35h);
                half3 hiGlow   = lerp(_Tint.rgb * 1.10h, tintHue * 0.86h + half3(0.18h, 0.24h, 0.26h), 0.50h);
                half3 rimCol   = lerp(baseGlow * 0.88h, hiGlow, smoothstep(0.56, 0.94, rimFocus) * 0.72h + 0.24h) * pulse;
                half3 bodyCol  = lerp(baseGlow * 0.88h, hiGlow, saturate(mainBand * 0.88h + thinBand * 0.60h + glint));
                half3 col = (edge > 0.5 ? rimCol : bodyCol) * clamp(_Intensity, 0.0, 1.55);
                half peak = max(col.r, max(col.g, col.b));
                half cap = lerp(0.96h, 0.78h, saturate(srcLuma * 0.95h));
                col *= min(1.0h, cap / max(peak, 0.001h));

                float rimCov = edge * lerp(0.58, 0.88, rimFocus) * lerp(0.82, 1.0, hoodShoulder);
                float bodyCov = sheen * lerp(0.38, 0.52, hoodShoulder) + glint * 0.64;
                float cov = saturate(0.05 + max(rimCov, bodyCov)) * presence;
                return half4(col, source.a * input.alpha * _Tint.a * saturate(_Opacity) * cov * step(0.001, _Intensity));
            }

            // Frost (Mode 2) & Burning (Mode 3) fallback
            float presence = _BodyPresence < 0.0 ? 1.0 : smoothstep(0.0, 1.0, _BodyPresence);
            if (_Mode < 2.5)
            {
                float2 tile = floor(cell / 4.0);
                float sd = hash12(tile + 17.3);
                float patch = step(lerp(0.66, 0.34, edge), sd) * step(hash12(tile) * 0.65, presence);
                half3 col = edge > 0.5 ? SrgbToShader(half3(0.82, 0.96, 1.0)) : SrgbToShader(half3(0.26, 0.78, 0.96));
                return half4(col * clamp(_Intensity, 0.0, 2.0), source.a * input.alpha * max(patch * 0.72, edge * 0.85 * presence) * _Tint.a * saturate(_Opacity) * step(0.001, _Intensity));
            }
            float flick = step(0.45, hash12(floor(cell * 0.5) + floor(_BodyClock * _MotionSpeed * 9.0)));
            half3 ember = SrgbToShader(half3(1.0, 0.45, 0.07));
            return half4(ember * clamp(_Intensity, 0.0, 2.0), source.a * input.alpha * edge * flick * 0.45 * presence * _Tint.a * saturate(_Opacity) * step(0.001, _Intensity));
        }

        Varyings maskVert(Attributes input)
        {
            Varyings output = vert(input);
            output.positionCS = float4(output.body * 2 - 1, 0, 1);
            #if UNITY_UV_STARTS_AT_TOP
                output.positionCS.y = -output.positionCS.y;
            #endif
            return output;
        }
        half4 maskFrag(Varyings input) : SV_Target
        {
            half alpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a * input.alpha;
            return half4(alpha, alpha, alpha, alpha);
        }
        ENDHLSL

        Pass
        {
            Name "EntityBodyVisual"
            Tags { "LightMode"="SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            ENDHLSL
        }
        Pass
        {
            Name "BodySilhouette"
            Tags { "LightMode"="BodySilhouette" }
            Blend One OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex maskVert
            #pragma fragment maskFrag
            ENDHLSL
        }
    }
}
