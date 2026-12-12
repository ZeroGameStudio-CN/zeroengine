Shader "Hidden/ZeroEngine/Blood/Spatial"
{
    Properties
    {
        _BaseColor ("Blood tint", Color) = (1,.1,.1,1)
        [HideInInspector] _Shadow ("Contact shadow", Float) = 0
        [HideInInspector] _ZWrite ("Depth write", Float) = 1
        [HideInInspector] _PixelWorldSize ("Source world texel XY", Vector) = (.0625,.0625,0,0)
        [HideInInspector] _IsStrand ("Viscous blood strand", Float) = 0
        [HideInInspector] _StrandBreak ("Strand breakup progress", Range(0,1)) = 0
        [HideInInspector] _BloodOxidation ("Oxidation progress", Range(0,1)) = 0
        [HideInInspector] _BloodArtStyle ("Art direction style", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite [_ZWrite]
            Cull Back
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float _ZeroBloodPalette;

            CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half _Shadow;
            float4 _PixelWorldSize;
            half _IsStrand;
            half _StrandBreak;
            half _BloodOxidation;
            half _BloodArtStyle;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 local : TEXCOORD0;
                half2 tint : TEXCOORD1;
                float4 gridAxes : TEXCOORD2;
                float2 gridOrigin : TEXCOORD3;
                float3 gridClip : TEXCOORD4;
                half3 localNormal : TEXCOORD5;
                half scaleFlat : TEXCOORD6;
            };

            float2 BloodScreenPoint(float4 clip)
            {
                return (clip.xy / max(.00001, clip.w) * .5 + .5) * _ScreenParams.xy;
            }

            float2 BloodGridCoordinate(float2 screen, float2 origin, float4 axes)
            {
                float2 delta = screen - origin;
                float determinant = axes.x * axes.w - axes.y * axes.z;
                return float2(delta.x * axes.w - delta.y * axes.z,
                    axes.x * delta.y - axes.y * delta.x) / determinant;
            }

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                float3 center = TransformObjectToWorld(float3(0,0,0));
                float2 stepSize = max(_PixelWorldSize.xy, float2(.0001,.0001));
                output.gridOrigin = BloodScreenPoint(TransformWorldToHClip(center));
                float2 x = BloodScreenPoint(TransformWorldToHClip(center + float3(stepSize.x,0,0))) - output.gridOrigin;
                float2 y = BloodScreenPoint(TransformWorldToHClip(center + float3(0,stepSize.y,0))) - output.gridOrigin;
                x *= max(1, length(x)) / max(.00001, length(x));
                y *= max(1, length(y)) / max(.00001, length(y));
                if (abs(x.x * y.y - x.y * y.x) < .0001)
                {
                    x = float2(max(1,length(x)),0);
                    y = float2(0,max(1,length(y)));
                }
                output.gridAxes = float4(x,y);
                float2 cell = floor(BloodGridCoordinate(BloodScreenPoint(output.positionCS), output.gridOrigin, output.gridAxes) + .5);
                float2 screen = output.gridOrigin + x * cell.x + y * cell.y;
                output.positionCS.xy = (screen / _ScreenParams.xy * 2 - 1) * output.positionCS.w;
                output.gridClip = output.positionCS.xyw;
                output.local = input.positionOS.xyz;
                output.tint = input.color.ra;
                float nLen = length(input.normalOS);
                output.localNormal = nLen > .001 ? (half3)(input.normalOS / nLen) : half3(0, 1, 0);
                float sx = length(UNITY_MATRIX_M._m00_m10_m20);
                float sy = length(UNITY_MATRIX_M._m01_m11_m21);
                float sz = length(UNITY_MATRIX_M._m02_m12_m22);
                output.scaleFlat = (half)(sy / max(max(sx, sz), .0001));
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half alpha = _BaseColor.a * input.tint.y;
                clip(alpha - .015);

                float2 screen = (input.gridClip.xy / input.gridClip.z * .5 + .5) * _ScreenParams.xy;
                float2 cell = floor(BloodGridCoordinate(screen, input.gridOrigin, input.gridAxes));
                half h1 = frac(sin(dot(cell, float2(12.9898, 78.233))) * 43758.5453);

                // Baseline (artStyle == 0): 100% pixel-exact parity with original ZeroEngine SpatialBlood.shader.
                if (_BloodArtStyle < 0.5)
                {
                    if (_Shadow > .5)
                    {
                        half edge = floor(saturate(1 - length(input.local.xz) * .85) * 3) / 3;
                        return half4(_BaseColor.rgb, alpha * edge);
                    }
                    clip(alpha - h1 * .98);
                    return half4(_BaseColor.rgb * input.tint.x, 1);
                }

                half h2 = frac(sin(dot(cell, float2(39.346, 11.135))) * 43758.5453);
                bool isInk = (_ZeroBloodPalette > 0.5);

                if (_Shadow > .5)
                {
                    // Stepped pixel-art contact rim beneath droplets, puddles and debris.
                    half rShadow = length(input.local.xz) + (h1 - .5) * .12;
                    half edge = floor(saturate(1 - rShadow * .88) * 3) / 3;
                    clip(edge - .01);
                    half3 shadowCol = _BaseColor.rgb;
                    if (!isInk) shadowCol += half3(.035, .003, .008);
                    return half4(shadowCol, alpha * edge);
                }

                half3 baseCol = _BaseColor.rgb * input.tint.x;

                // Viscous blood strands: pixel-beaded breakup and deep arterial shading.
                if (_IsStrand > .5)
                {
                    half bead = frac(dot(cell, float2(.23, .19)) + h1 * .32);
                    if (_StrandBreak > .01)
                    {
                        half breakMask = _StrandBreak * 1.18 - bead * .52 - h2 * .32;
                        clip(.55 - breakMask);
                    }
                    clip(alpha - h1 * .96);
                    half3 darkTone = isInk ? baseCol * .66 : baseCol * half3(.54, .24, .34);
                    half3 midTone = isInk ? baseCol * .96 : baseCol * half3(.92, .78, .82);
                    half3 col = lerp(darkTone, midTone, step(.38, bead));
                    if (bead > .84 && h2 > .58)
                    {
                        half3 glint = isInk ? half3(.55, .64, .74) : half3(1.0, .48, .50);
                        col = lerp(col, glint, .42);
                    }
                    return half4(col, 1);
                }

                // Bone fragments: warm desaturated ivory (BloodBurstView uses (0.68, 0.61, 0.51) * shade).
                bool isBone = !isInk && _BaseColor.g > _BaseColor.r * .72 && _BaseColor.b > _BaseColor.r * .55;
                if (isBone)
                {
                    clip(alpha - h1 * .98);
                    half3 col = baseCol;
                    if (input.localNormal.y > .45) col = min(half3(1, .97, .90), baseCol * 1.24);
                    else if (input.localNormal.y < -.2 || input.localNormal.z > .45) col = baseCol * half3(.68, .63, .58);
                    else col = baseCol * 1.04;
                    return half4(col, 1);
                }

                // Ground puddles: MakeStamp(surface:true) has stepped top tiers at 0.13*k and flattened scale.
                bool isPuddleTop = input.localNormal.y > .9 && input.local.y > .08 && input.local.y < .56 &&
                    abs(frac(input.local.y / .13 + .5) - .5) < .08;
                bool isPuddleSide = abs(input.localNormal.y) < .1 && input.local.y >= -.005 && input.local.y <= .54 &&
                    input.tint.x > .7 && input.scaleFlat < .34;
                bool isPuddle = (isPuddleTop || isPuddleSide) &&
                    abs(input.local.x) <= 1.02 && abs(input.local.z) <= 1.02;

                if (isPuddle)
                {
                    half r = length(input.local.xz);
                    // Organic rim-inward drying dissolve when fading out.
                    half dissolveThresh = saturate(h1 * .56 + saturate(r * .92) * .44);
                    clip(alpha - dissolveThresh * .96);

                    half edgeMetric = r + (h1 - .5) * .26;
                    bool isRim = edgeMetric > .64 || input.localNormal.y < .5;
                    half shadeScale = clamp(baseCol.r / max(.55, .72), .68, 1.24);
                    half3 rimCol = isInk ? baseCol * .60 : baseCol * half3(.46, .20, .30);
                    half3 coreCol = h2 < .26
                        ? (isInk ? baseCol * .82 : baseCol * half3(.76, .52, .62))
                        : (isInk ? baseCol * 1.04 : baseCol * 1.04);
                    int artStyle = (int)round(_BloodArtStyle);
                    if (artStyle > 0 && !isInk)
                    {
                        half3 styleRim, styleMid, styleCore;
                        if (artStyle == 1) { styleRim = half3(.34, .0026, .0036); styleMid = half3(.54, .0060, .0070); styleCore = half3(.76, .010, .011); }
                        else if (artStyle == 2) { styleRim = half3(.28, .0020, .0030); styleMid = half3(.44, .0045, .0060); styleCore = half3(.66, .008, .010); }
                        else if (artStyle == 3) { styleRim = half3(.38, .0035, .0065); styleMid = half3(.64, .012, .011); styleCore = half3(.92, .022, .014); }
                        else { styleRim = half3(.24, .0018, .0030); styleMid = half3(.38, .004, .006); styleCore = h1 > .54 ? half3(.78, .012, .012) : half3(.46, .005, .007); }
                        rimCol = styleRim * shadeScale;
                        coreCol = (h2 < .26 ? styleMid : styleCore) * shadeScale;
                    }
                    half ox = saturate(_BloodOxidation) * (artStyle == 2 ? .60 : artStyle == 3 ? .40 : .48);
                    if (ox > .001)
                    {
                        half3 oxTarget = isInk ? half3(.020, .042, .088) : half3(.44, .0048, .0062) * shadeScale;
                        coreCol = lerp(coreCol, oxTarget, ox * .52);
                        rimCol = lerp(rimCol, oxTarget * .68, ox * .42);
                    }
                    half3 col = isRim ? rimCol : coreCol;

                    half sheenFade = saturate(1.0 - ox * .85);
                    if (!isRim && sheenFade > .15 && r < .52 && input.local.x < .24 && input.local.z > -.24 && h1 > .78 && h2 > .44)
                    {
                        half3 sheen = isInk ? half3(.14, .22, .36) : (artStyle == 4 ? half3(.74, .012, .007) : (artStyle == 3 ? half3(1.0, .20, .05) : half3(1.0, .09, .06)));
                        col = lerp(col, sheen, .58 * sheenFade);
                    }
                    return half4(col, 1);
                }

                // Whole pixel blocks dissolve together, retaining solid volume/depth.
                clip(alpha - h1 * .98);

                // Flesh chunks: darkened saturated crimson (BloodBurstView uses sourceTint * 0.55).
                bool isFlesh = !isInk && _BaseColor.r < .62 && _BaseColor.r > _BaseColor.g * 1.9;
                if (isFlesh)
                {
                    half3 lifted = baseCol * half3(1.36, 1.14, 1.22);
                    half3 col = input.localNormal.y < -.15
                        ? lifted * half3(.56, .34, .44)
                        : (h2 < .28 ? lifted * half3(.78, .58, .66) : lifted);
                    if (input.localNormal.y > .42 && h1 > .72)
                        col = lerp(col, half3(.96, .36, .40), .48);
                    return half4(col, 1);
                }

                // Airborne blood droplets and closed volume clots.
                int dropArt = (int)round(_BloodArtStyle);
                if (dropArt > 0 && !isInk)
                {
                    half dropScale = clamp(_BaseColor.r / .72, .62, 1.28) * input.tint.x;
                    if (dropArt == 1) baseCol = half3(.78, .010, .011) * dropScale;
                    else if (dropArt == 2) baseCol = half3(.68, .008, .010) * dropScale;
                    else if (dropArt == 3) baseCol = half3(.94, .022, .014) * dropScale;
                    else baseCol = (h1 > .48 ? half3(.82, .014, .012) : half3(.44, .005, .007)) * dropScale;
                }
                half3 dropCol = baseCol;
                if (input.localNormal.y < -.25 || input.localNormal.z > .45)
                    dropCol = isInk ? baseCol * .64 : baseCol * half3(.58, .28, .38);
                else if (input.localNormal.y > .35)
                {
                    dropCol = isInk ? baseCol * 1.12 : baseCol * 1.06;
                    if (h1 > .78 && h2 > .42)
                    {
                        half3 glint = isInk ? half3(.60, .68, .78) : half3(1.0, .54, .56);
                        dropCol = lerp(dropCol, glint, .52);
                    }
                }
                else if (h2 < .24)
                    dropCol = isInk ? baseCol * .84 : baseCol * half3(.82, .62, .70);

                return half4(dropCol, 1);
            }
            ENDHLSL
        }
    }
}
