Shader "ZeroEngine/BodyVisuals/EntityBodyStatusFinal"
{
    Properties
    {
        [PerRendererData] _MainTex ("身体贴图", 2D) = "white" {}
        _FrostMask ("贴体霜纹遮罩", 2D) = "gray" {}
        _FlameAtlas ("火焰序列（4×4）", 2D) = "black" {}
        _FrostAmount ("结霜覆盖", Range(0,1)) = 0.72
        _FrostScale ("霜纹尺度", Range(0.2,4)) = 0.9
        _FireBackRegion ("背侧火焰（位置XY/尺寸WH）", Vector) = (0.30,0.65,0.32,0.4)
        _FireFrontRegion ("袖侧火焰（位置XY/尺寸WH）", Vector) = (0.74,0.44,0.14,0.21)
        [Toggle] _UseLocalizedFire ("局部序列帧火焰", Float) = 1
        _Tint ("效果颜色", Color) = (0.3,0.7,1,0.8)
        _Mode ("表现类型", Float) = 2
        _Intensity ("亮度", Float) = 1
        _Opacity ("透明度", Float) = 1
        _PatternScale ("兼容纹理密度", Float) = 9
        _MotionSpeed ("动画速度", Float) = 1
        _BodyClock ("实体时钟", Float) = 0
        [HideInInspector] _BodyPresence ("Presence", Float) = -1
        [HideInInspector] _BodyRetiring ("Retiring", Float) = 0
        _EffectPadding ("附着层留边（侧/上/下像素）", Vector) = (1,1,1,0)
        [HideInInspector] _BodyMask ("实时身体轮廓", 2D) = "black" {}
        [HideInInspector] _BodyPixelSize ("来源像素尺寸", Float) = 0.0625
        [HideInInspector] _BodySourceTexelSize ("原图贴图像素尺寸", Vector) = (1,1,1,1)
        [HideInInspector] _BodySourceUVRect ("Sprite原图范围", Vector) = (0,0,1,1)
        [HideInInspector] _BodyLayer ("表面/霜边/火焰/火星", Float) = 0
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
        TEXTURE2D(_FrostMask); SAMPLER(sampler_FrostMask);
        TEXTURE2D(_FlameAtlas); SAMPLER(sampler_FlameAtlas);
        CBUFFER_START(UnityPerMaterial)
            float4 _BodyBounds, _BodySourceTexelSize, _BodySourceUVRect, _EffectPadding, _Flip;
            float4 _FireBackRegion, _FireFrontRegion, _FrostMask_TexelSize;
            float4x4 _BodyWorldToLocal;
            half4 _Tint, _RendererColor;
            float _Mode, _Intensity, _Opacity, _PatternScale, _MotionSpeed, _BodyClock, _BodyLayer;
            float _BodyPixelSize, _FrostAmount, _FrostScale, _UseLocalizedFire;
            float _BodyPresence, _BodyRetiring;
        CBUFFER_END

        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; half4 color : COLOR; };
        struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float2 body : TEXCOORD1; half4 color : COLOR; };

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

        Varyings vert(Attributes input)
        {
            Varyings output;
            float3 world = TransformObjectToWorld(input.positionOS.xyz * _Flip.xyz);
            output.positionCS = TransformWorldToHClip(world);
            output.uv = input.uv;
            output.body = (mul(_BodyWorldToLocal, float4(world, 1)).xy - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            output.color = input.color * _RendererColor;
            return output;
        }

        float maskAt(float2 body)
        {
            if (any(body < 0) || any(body > 1)) return 0;
            return step(0.5, SAMPLE_TEXTURE2D(_BodyMask, sampler_BodyMask, body).a);
        }

        float2 localAt(float2 body) { return (body - 0.5) / max(_BodyBounds.zw, 0.00001) + _BodyBounds.xy; }

        void PixelGrid(float2 body, out float2 localStep, out float2 cell)
        {
            float2 ws = rcp(max(float2(length(_BodyWorldToLocal[0].xyz), length(_BodyWorldToLocal[1].xyz)), 0.0001));
            float worldStep = clamp(max(_BodyPixelSize, 0.001) * min(ws.x, ws.y), 0.032, 0.0625);
            localStep = worldStep / ws;
            cell = floor(localAt(body) / max(localStep, 0.00001));
        }

        float maskCell(float2 cell, float2 localStep)
        {
            float2 uv = ((floor(cell) + 0.5) * localStep - _BodyBounds.xy) * _BodyBounds.zw + 0.5;
            return maskAt(uv);
        }

        half4 frag(Varyings input) : SV_Target
        {
            // Ember particle layer (hard-edged pixel diamond ember)
            if (_BodyLayer > 2.5)
            {
                float2 c = floor(min(input.uv, 0.999) * 3.0) - 1.0;
                float shape = step(abs(c.x) + abs(c.y), 1.1);
                half3 col = (abs(c.x) + abs(c.y) < 0.5) ? half3(1.35, 1.18, 0.45) : SrgbToShader(half3(0.95, 0.34, 0.04));
                return half4(col, shape * input.color.a * _Opacity * step(0.001, _Intensity));
            }
            // Localized 4x4 flame flipbook layer (narrowed sleek silhouette + alpha-gated pixel fire)
            if (_BodyLayer > 1.5)
            {
                float2 tile = min(floor(input.uv * 4.0), 3.0);
                float2 q = frac(input.uv * 4.0);
                q.x = (q.x - 0.5) / 0.72 + 0.5;
                if (q.x < 0.0 || q.x > 1.0) return 0;
                q = (floor(q * float2(12, 16)) + 0.5) / float2(12, 16);
                half4 flameTex = SAMPLE_TEXTURE2D_LOD(_FlameAtlas, sampler_FlameAtlas, (tile + q) * 0.25, 0);
                float heat = dot(flameTex.rgb, half3(0.28, 0.58, 0.14));
                float alpha = step(0.14, max(flameTex.r, max(flameTex.g, flameTex.b))) * step(0.08, flameTex.a);
                half3 cEdge = SrgbToShader(half3(0.45, 0.05, 0.02));
                half3 cOut  = SrgbToShader(half3(0.92, 0.21, 0.03));
                half3 cMid  = SrgbToShader(half3(1.00, 0.64, 0.08));
                half3 cCore = half3(1.35, 1.16, 0.42);
                half3 color = heat > 0.68 ? cCore : (heat > 0.40 ? cMid : (heat > 0.22 ? cOut : cEdge));
                return half4(color * clamp(_Intensity, 0.0, 2.2), alpha * input.color.a * _Tint.a * _Opacity * step(0.001, _Intensity));
            }

            float2 localStep, cell;
            PixelGrid(input.body, localStep, cell);
            float presence = _BodyPresence < 0.0 ? smoothstep(0.05, 0.75, _BodyClock) : saturate(_BodyPresence);
            float growth = smoothstep(0.0, 1.0, presence);
            float clock = _BodyClock * max(_MotionSpeed, 0.0);

            // Exterior delicate powdery hoarfrost top dusting + very sparse micro-icicle tips (never a neon outline)
            if (_BodyLayer > 0.5)
            {
                if (_Mode > 2.5) return 0;
                float outside = 1.0 - maskCell(cell, localStep);
                if (outside < 0.5) return 0;

                float bodyBelow = maskCell(cell + float2(0, -1), localStep);
                float bodyAbove = maskCell(cell + float2(0,  1), localStep);

                float capSeed = hash12(float2(floor(cell.x * 0.5), 11.7));
                float snowCap = bodyBelow * step(0.32, capSeed);
                float colRnd  = hash12(float2(cell.x, 43.9));
                float icicle1 = bodyAbove * step(0.84, colRnd);

                float crystalSeed = hash12(floor(cell * 0.33) + 5.1) * 0.72;
                float vis = _BodyPresence >= 0.0 ? step(crystalSeed, presence) : step(0.15, growth);
                float shape = max(snowCap, icicle1) * vis;
                if (shape < 0.5) return 0;

                half3 cSnow  = SrgbToShader(half3(0.70, 0.83, 0.89));
                half3 cIce   = SrgbToShader(half3(0.52, 0.75, 0.84));
                half3 cGlint = SrgbToShader(half3(0.82, 0.91, 0.95));

                float twink = step(0.985, hash12(cell + floor(clock * 2.2) * 7.3));
                half3 col = twink > 0.5 ? cGlint : (snowCap > 0.5 ? cSnow : cIce);
                float alpha = (snowCap > 0.5 ? 0.58 : 0.48) * input.color.a * _Tint.a * _Opacity * step(0.001, _Intensity);
                return half4(min(col, half3(0.47, 0.62, 0.70)) * clamp(_Intensity, 0.0, 1.08), alpha);
            }

            // Surface layer (_BodyLayer <= 0.5)
            half4 source = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
            if (source.a * input.color.a < 0.02) return 0;

            if (_Mode > 2.5)
            {
                float back = saturate(1.0 - length((input.body - _FireBackRegion.xy) / float2(0.23, 0.20)));
                float front = saturate(1.0 - length((input.body - _FireFrontRegion.xy) / float2(0.13, 0.16)));
                float heat = max(back, front) * growth;
                half3 warm = source.rgb * SrgbToShader(half3(1.0, 0.68, 0.42)) + SrgbToShader(half3(0.28, 0.07, 0.02)) * heat;
                return half4(warm, source.a * input.color.a * heat * 0.22 * _Tint.a * _Opacity * step(0.001, _Intensity));
            }

            // Natural feathered dendritic hoarfrost using the original fractal frost mask (no hard camo blotches!)
            float2 localUV = (input.uv - _BodySourceUVRect.xy) / max(_BodySourceUVRect.zw, float2(0.0001, 0.0001));
            float2 fUV = localUV * (max(_FrostScale, 0.25) * 1.04) + float2(0.13, 0.27);
            float frost = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, fUV).r;
            float fine  = SAMPLE_TEXTURE2D(_FrostMask, sampler_FrostMask, fUV + float2(0.0016, 0.0016)).r;
            float ridge = saturate((frost - fine) * 8.4);

            float upRim   = 1.0 - maskCell(cell + float2(0, 1), localStep);
            float sideRim = 1.0 - min(maskCell(cell + float2(1, 0), localStep), maskCell(cell + float2(-1, 0), localStep));

            float deposit = smoothstep(0.22, 0.62, frost + upRim * 0.23 + sideRim * 0.07);
            float faceClear = (1.0 - smoothstep(0.11, 0.25, abs(input.body.x - 0.50))) *
                              smoothstep(0.60, 0.78, input.body.y) * (1.0 - smoothstep(0.88, 0.98, input.body.y));
            float coverage = deposit * growth * saturate(_FrostAmount) * (1.0 - faceClear * 0.72);

            // Crystals connect organically on entry and separate cleanly on retirement
            float crystalSeed = saturate(0.08 + (1.0 - frost) * 0.46 + localUV.y * 0.22 - upRim * 0.12);
            if (_BodyPresence >= 0.0) coverage *= smoothstep(crystalSeed, crystalSeed + 0.18, presence);

            // Airy, clean pale sky-ice white ramp (below BaseShip URP Bloom, richer dendritic ridges on ears/shoulders)
            half3 safeSrc = min(source.rgb, half3(0.58h, 0.63h, 0.68h));
            half value = dot(safeSrc, half3(0.2126h, 0.7152h, 0.0722h));
            half3 cThin  = SrgbToShader(half3(0.46, 0.70, 0.80));
            half3 cMid   = SrgbToShader(half3(0.63, 0.80, 0.86));
            half3 cTip   = SrgbToShader(half3(0.76, 0.87, 0.91));
            half3 cGlint = SrgbToShader(half3(0.82, 0.91, 0.95));

            half3 rime = lerp(cThin, cMid, saturate(value * 0.42h + frost * 0.58h));
            rime = lerp(rime, cTip, saturate(ridge * 0.72 + upRim * deposit * 0.48));
            float sparkle = step(0.988, hash12(cell + floor(clock * 2.4) * 17.1)) * step(0.40, deposit);
            rime = lerp(rime, cGlint, sparkle * 0.78);

            // Gentle cool body chill on bare fur so the whole actor reads as chilled without losing detail
            half3 chillBase = lerp(safeSrc * half3(0.70h, 0.87h, 0.96h), cThin, 0.22h);
            float baseChill = 0.16 * growth;
            float outAlpha = max(baseChill, coverage * 0.88) * _Tint.a * _Opacity * step(0.001, _Intensity);
            half3 outCol = lerp(chillBase, lerp(safeSrc * half3(0.68h, 0.85h, 0.95h), rime, 0.78h), saturate(coverage * 1.28));
            outCol = min(outCol, half3(0.47, 0.62, 0.70));
            return half4(outCol * clamp(_Intensity, 0.0, 1.08), source.a * input.color.a * outAlpha);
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
            half alpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a * input.color.a;
            return half4(alpha, alpha, alpha, alpha);
        }
        ENDHLSL

        Pass
        {
            Name "BodyStatusFinal"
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
