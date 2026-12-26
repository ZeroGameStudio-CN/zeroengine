Shader "ZeroEngine/HubDecoration/PlacementGrid"
{
    Properties
    {
        _GridColor ("Grid Line Color", Color) = (0.58, 0.88, 1.0, 1.0)
        _WashColor ("Plane Wash Color", Color) = (0.12, 0.34, 0.50, 0.08)
        _GridParams ("CellSize, MajorEvery, LineWidthPx, FocusRadius", Vector) = (0.8, 2.0, 1.55, 6.5)
        _ZoneBounds ("SizeU, SizeV, FocusU, FocusV", Vector) = (22.4, 3.2, 11.2, 1.6)
        _ActiveTile ("MinU, MinV, MaxU, MaxV", Vector) = (0, 0, 0, 0)
        _ActiveTileColor ("Active Tile Color", Color) = (0.14, 0.92, 0.68, 1.0)
        _ActiveTileStyle ("Enabled, IsInvalid, Pulse, UnscaledTime", Vector) = (0, 0, 1, 0)
        _SecondaryTile ("MinU, MinV, MaxU, MaxV", Vector) = (0, 0, 0, 0)
        _SecondaryTileColor ("Secondary Tile Color", Color) = (0.14, 0.92, 0.68, 0.65)
        _ZoneStyle ("IsFocused, AlphaMul, BorderWidth, DepthRailU", Vector) = (1, 1, 0.065, -1)
        _VertexColorMode ("Vertex Color Aux Mode", Float) = 0
    }

    SubShader
    {
        Tags { "Queue" = "Transparent+95" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Cull Off
        ZWrite Off
        ZTest LEqual
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            fixed4 _GridColor;
            fixed4 _WashColor;
            float4 _GridParams;
            float4 _ZoneBounds;
            float4 _ActiveTile;
            fixed4 _ActiveTileColor;
            float4 _ActiveTileStyle;
            float4 _SecondaryTile;
            fixed4 _SecondaryTileColor;
            float4 _ZoneStyle;
            float _VertexColorMode;

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            float GridLineCoveragePerAxis(float2 coord, float2 fw, float lineWidthPx, float fadeStart, float fadeEnd)
            {
                float2 halfCell = abs(frac(coord - 0.5) - 0.5);
                float2 distPx = halfCell / max(fw, 1e-5);
                float halfW = max(0.35, lineWidthPx * 0.5);
                float covX = (1.0 - smoothstep(max(0.0, halfW - 0.55), halfW + 0.55, distPx.x))
                           * (1.0 - smoothstep(fadeStart, fadeEnd, fw.x));
                float covY = (1.0 - smoothstep(max(0.0, halfW - 0.55), halfW + 0.55, distPx.y))
                           * (1.0 - smoothstep(fadeStart, fadeEnd, fw.y));
                return max(covX, covY);
            }

            float RectBorderMask(float2 p, float4 rect, float thickness, float2 fw)
            {
                float2 minP = rect.xy;
                float2 maxP = rect.zw;
                if (maxP.x <= minP.x + 1e-4 || maxP.y <= minP.y + 1e-4)
                    return 0.0;
                float2 dMin = p - minP;
                float2 dMax = maxP - p;
                float inside = step(0.0, min(min(dMin.x, dMin.y), min(dMax.x, dMax.y)));
                float2 minEdge = min(dMin, dMax);
                // Keep thin foreshortened borders crisp (~1.3px min) without overflowing small tiles
                float2 halfSpan = (maxP - minP) * 0.35;
                float2 effThick = min(max(float2(thickness, thickness), fw * 1.25), halfSpan);
                float2 aa = max(fw * 0.80, float2(0.008, 0.008));
                float2 maskAxis = 1.0 - smoothstep(max(float2(0.0, 0.0), effThick - aa), effThick + aa, minEdge);
                return inside * max(maskAxis.x, maskAxis.y);
            }

            float RectFillMask(float2 p, float4 rect)
            {
                float2 minP = rect.xy;
                float2 maxP = rect.zw;
                if (maxP.x <= minP.x + 1e-4 || maxP.y <= minP.y + 1e-4)
                    return 0.0;
                return step(minP.x, p.x) * step(p.x, maxP.x) * step(minP.y, p.y) * step(p.y, maxP.y);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // F11: When used as a standalone vertex-color auxiliary shader (Sprites/Default & URP/Unlit stripped),
                // output vertex color directly so occupied footprint tiles and invalid corner badges stay exact.
                if (_VertexColorMode > 0.5)
                    return i.color;

                float2 sizeUV = max(_ZoneBounds.xy, float2(0.1, 0.1));
                float2 p = i.uv * sizeUV;
                float cell = max(_GridParams.x, 0.05);
                float majorEvery = max(_GridParams.y, 1.0);
                float linePx = max(_GridParams.z, 0.75);
                float focusRadius = max(_GridParams.w, 1.0);
                float isFocused = _ZoneStyle.x;
                float alphaMul = _ZoneStyle.y;
                float borderW = max(_ZoneStyle.z, 0.02);
                float railU = _ZoneStyle.w;
                float t = _ActiveTileStyle.w;

                float2 fwWorld = max(fwidth(p), float2(1e-4, 1e-4));
                float2 cellCoord = p / cell;
                float2 fwCell = max(fwidth(cellCoord), float2(1e-4, 1e-4));
                float maxFwCell = max(fwCell.x, fwCell.y);
                float crossFade = 1.0 - smoothstep(0.10, 0.28, maxFwCell);

                // Per-axis analytic AA & grazing fade keeps X depth-lanes razor-sharp even when Z is foreshortened
                float minor = GridLineCoveragePerAxis(cellCoord, fwCell, linePx * (isFocused > 0.5 ? 1.00 : 0.78), 0.11, 0.25);

                float2 majorCoord = p / (cell * majorEvery);
                float2 fwMajor = max(fwidth(majorCoord), float2(1e-4, 1e-4));
                float major = GridLineCoveragePerAxis(majorCoord, fwMajor, linePx * (isFocused > 0.5 ? 1.45 : 1.02), 0.18, 0.42);

                // Subtle architectural corner ticks at grid intersections (attenuated at grazing angles)
                float2 nodeDist = abs(frac(cellCoord - 0.5) - 0.5) * cell;
                float crossMask = (1.0 - smoothstep(0.030, 0.065, length(nodeDist))) * isFocused * crossFade;

                // Soft radial spotlight around active cursor/selected prop (kept strictly below URP Bloom threshold)
                float2 focusP = _ZoneBounds.zw;
                float distToFocus = length(p - focusP);
                float focusBoost = isFocused > 0.5 ? lerp(0.40, 0.90, exp(-pow(distToFocus / focusRadius, 1.85))) : 0.22;

                // Perimeter frame of the zone
                float perim = RectBorderMask(p, float4(0.0, 0.0, sizeUV.x, sizeUV.y), borderW, fwWorld);

                fixed4 col = fixed4(_WashColor.rgb, _WashColor.a * (isFocused > 0.5 ? lerp(0.50, 1.0, focusBoost) : 0.28) * alphaMul);

                float lineAlpha = max(minor * 0.36, major * 0.68) * focusBoost;
                lineAlpha = max(lineAlpha, crossMask * 0.40 * focusBoost);
                lineAlpha = max(lineAlpha, perim * (isFocused > 0.5 ? 0.78 : 0.28));
                lineAlpha *= alphaMul;

                col.rgb = lerp(col.rgb, _GridColor.rgb, saturate(lineAlpha * 1.25));
                col.a = saturate(col.a + lineAlpha * _GridColor.a);

                // Crisp depth / axis guide rail across the active U lane (bloom-safe luminance)
                if (isFocused > 0.5 && railU >= 0.0)
                {
                    float dRail = abs(p.x - railU);
                    float railCore = 1.0 - smoothstep(0.020, 0.055, dRail);
                    float railGlow = (1.0 - smoothstep(0.045, 0.18, dRail)) * 0.18;
                    float dTick = abs(frac(p.y / cell - 0.5) - 0.5) * cell;
                    float tick = (1.0 - smoothstep(0.018, 0.045, dTick)) * (1.0 - smoothstep(0.12, 0.22, dRail));
                    fixed3 railColor = _ActiveTileStyle.y > 0.5 ? _ActiveTileColor.rgb : lerp(_GridColor.rgb, _ActiveTileColor.rgb, 0.55);
                    float railAlpha = saturate(max(railCore * 0.62 + railGlow, tick * 0.70)) * alphaMul;
                    col.rgb = lerp(col.rgb, railColor, railAlpha);
                    col.a = max(col.a, railAlpha);
                }

                // Optional secondary safe-origin footprint tile (during drag preview)
                float secFill = RectFillMask(p, _SecondaryTile);
                if (secFill > 0.5)
                {
                    float secBorder = RectBorderMask(p, _SecondaryTile, 0.058, fwWorld);
                    float secA = max(0.14, secBorder * 0.82) * _SecondaryTileColor.a;
                    col.rgb = lerp(col.rgb, _SecondaryTileColor.rgb, saturate(secA * 1.35));
                    col.a = max(col.a, secA);
                }

                // Active footprint tile (valid emerald pulse OR invalid crimson animated hazard stripes!)
                if (_ActiveTileStyle.x > 0.5)
                {
                    float actFill = RectFillMask(p, _ActiveTile);
                    if (actFill > 0.5)
                    {
                        float isInvalid = _ActiveTileStyle.y;
                        float pulse = _ActiveTileStyle.z;
                        float actBorder = RectBorderMask(p, _ActiveTile, isInvalid > 0.5 ? 0.095 : 0.078, fwWorld);
                        float fillA = isInvalid > 0.5 ? 0.34 : 0.24;

                        if (isInvalid > 0.5)
                        {
                            // Crisp animated diagonal hazard stripes + X cross inside blocked tile
                            float stripePhase = (p.x + p.y) * 3.8 - t * 2.4;
                            float stripes = smoothstep(0.42, 0.58, abs(frac(stripePhase) - 0.5) * 2.0);
                            fillA = lerp(0.24, 0.54, stripes);
                        }

                        float tileA = saturate(max(fillA, actBorder * 0.98) * pulse) * _ActiveTileColor.a;
                        fixed3 tileRgb = lerp(_ActiveTileColor.rgb, fixed3(1.0, 1.0, 1.0), actBorder * 0.22);
                        col.rgb = lerp(col.rgb, tileRgb, saturate(tileA * 1.25));
                        col.a = max(col.a, tileA);
                    }
                }

                return col;
            }
            ENDCG
        }
    }
    Fallback Off
}
