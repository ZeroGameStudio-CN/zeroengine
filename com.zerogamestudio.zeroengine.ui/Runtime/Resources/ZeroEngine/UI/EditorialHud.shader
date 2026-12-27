Shader "ZeroEngine/UI/EditorialHud"
{
    Properties
    {
        [PerRendererData] _MainTex("Sprite Texture", 2D) = "white" {}
        _Color("Tint", Color) = (1,1,1,1)
        _Mode("0=HudPlate 1=EmergencyBanner 2=PortraitDiamondClip", Float) = 0
        _Size("Width, Height, TopPadOrAxis, StyleOrHalfLock", Vector) = (400, 100, 0, 0)
        _ColorA("Primary Surface Ink", Color) = (0.027, 0.031, 0.047, 0.925)
        _ColorB("Secondary / Alarm Base", Color) = (0.851, 0.118, 0.212, 1)
        _AccentTop("Accent Primary", Color) = (0.910, 0.792, 0.573, 1)
        _AccentBottom("Accent Secondary", Color) = (0.973, 0.965, 0.949, 1)
        _BorderColor("Highlight / Ivory", Color) = (0.973, 0.965, 0.949, 1)
        _EdgeParams("Layout Parameters", Vector) = (0, 0, 0, 0)
        _SignalParams("Clock, ActivityOrBeat, ProgressOrTopRail, ExitOrBottomRail", Vector) = (0, 0, 1, 0)
        _SweepParams("Emergency Badge Params", Vector) = (0, 0, -1, -1)
        _UvRect("Sprite Outer UV", Vector) = (0, 0, 1, 1)
        _StencilComp("Stencil Comparison", Float) = 8
        _Stencil("Stencil ID", Float) = 0
        _StencilOp("Stencil Operation", Float) = 0
        _StencilWriteMask("Stencil Write Mask", Float) = 255
        _StencilReadMask("Stencil Read Mask", Float) = 255
        _ColorMask("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip("Use Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 texcoord : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 worldPosition : TEXCOORD1;
            };

            sampler2D _MainTex;
            fixed4 _TextureSampleAdd;
            fixed4 _Color;
            float4 _ClipRect;
            float _Mode;
            float4 _Size;
            float4 _ColorA;
            float4 _ColorB;
            float4 _AccentTop;
            float4 _AccentBottom;
            float4 _BorderColor;
            float4 _EdgeParams;
            float4 _SignalParams;
            float4 _SweepParams;
            float4 _UvRect;

            v2f vert(appdata_t v)
            {
                v2f o;
                o.worldPosition = v.vertex;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                o.color = v.color * _Color;
                return o;
            }

            float SdDiamond(float2 p, float r) { return (abs(p.x) + abs(p.y) - max(r, 0.5)) * 0.70710678; }

            // Accumulate coverage in premultiplied form, then unassociate once for UI straight-alpha blend.
            void HudOver(inout float4 dst, float3 tint, float coverage)
            {
                dst = lerp(dst, float4(tint, 1.0), saturate(coverage));
            }

            float HudInside(float d, float px) { return saturate(0.5 - d / px); }
            float HudStroke(float d, float width, float px) { return HudInside(abs(d) - 0.5 * max(px, width), px); }
            float HudSpan(float x, float a, float b, float px) { return HudInside(max(a - x, x - b), px); }

            // Keep low-opacity engraving dark in both linear and gamma projects.
            float3 HudTint(float3 ink, float3 metal, float weight)
            {
                #ifdef UNITY_COLORSPACE_GAMMA
                return lerp(ink, metal, weight);
                #else
                float3 t = lerp(sqrt(ink), sqrt(metal), weight);
                return t * t;
                #endif
            }

            // A folded quill. Its inner edge rises at 45 degrees and the outer edge tapers to a point.
            float HudQuill(float2 p, float reach, float px)
            {
                float t = saturate((p.x - 20.0) / max(1.0, reach - 20.0));
                float hi = min(p.x, 20.0 + 2.0 * t);
                float lo = min(p.x * 0.60, 15.0 + 7.0 * t);
                return HudInside(max(max(p.y - hi, lo - p.y), p.x - reach), px);
            }

            float4 HudMilestone(float2 p, float w, float h, float px, float reveal)
            {
                float x = abs(p.x - w * 0.5), y = p.y - h * 0.5 + 4.0;
                float title = _EdgeParams.x, wing = w * 0.5 - title;
                float3 gold = _AccentTop.rgb, ivory = _AccentBottom.rgb;
                float4 dst = 0;
                float crown = p.y - (h - 13.5);
                float2 halo = float2(x / (title + 116.0), y / max(1.0, h * 0.5 + (y < 0.0 ? -4.0 : 4.0)));
                float shade = 1.0 - smoothstep(0.18, 1.0, dot(halo, halo));
                HudOver(dst, _ColorA.rgb, shade * 0.86);

                float d = SdDiamond(float2(x, crown), 11.5);
                float rule = HudStroke(crown, 1.0, px) * smoothstep(13.0, 16.0, x);
                rule += HudStroke(p.y - 6.5, 1.0, px) * 0.56;
                float sheen = 1.0 - smoothstep(14.0, title + 54.0, x);
                HudOver(dst, lerp(gold, ivory, 0.16 * sheen), rule * sheen * 0.82 * reveal);
                HudOver(dst, _ColorA.rgb, HudInside(d, px));
                HudOver(dst, gold, HudStroke(d, 1.4, px) * 0.92);
                float gem = SdDiamond(float2(x * 1.45, crown), 6.5);
                float3 crystal = lerp(gold, ivory, saturate(0.5 + crown * 0.22));
                float spark = 1.0 - smoothstep(0.0, 2.4, abs(p.x - w * 0.5 + 1.0) + abs(crown - 1.0));
                HudOver(dst, lerp(crystal, float3(1.0, 1.0, 1.0), spark), HudInside(gem, px));

                float reach = lerp(32.0, wing - 18.0, reveal);
                float2 q = float2(x - title - 14.0, y + 10.0);
                float primary = HudQuill(q, reach, px);
                float second = HudQuill((q - float2(12.0, -5.0)) / 0.70, reach, px / 0.70);
                float t = saturate(q.x / wing);
                float glint = saturate(1.0 - abs(t - reveal) * 8.0) * (1.0 - reveal);
                float facet = saturate((q.y - min(q.x * 0.80, 17.5 + 5.0 * t)) * 1.2 + 0.5);
                float3 metal = lerp(gold * 0.78, ivory, saturate(facet * 0.85 + glint));
                HudOver(dst, gold, second * (0.84 - t * 0.56));
                HudOver(dst, metal, primary * (1.0 - t * 0.38));
                return dst;
            }

            float HudMark(float2 q, float kind, float px)
            {
                if (kind > 1.5)
                {
                    float bar = abs(q.x + 3.0) - q.y - 6.0;
                    return HudStroke(bar * 0.7071, 2.8, px) * HudSpan(q.x, -8.5, 9.0, px);
                }
                q.y *= kind > 0.5 ? 1.0 : -1.0;
                float stem = HudStroke(q.x, 3.1 + 0.10 * q.y, px) * HudSpan(q.y, -1.0, 9.0, px);
                return max(stem, HudInside(SdDiamond(q + float2(0.0, 6.5), 2.9), px));
            }

            float HudOpenEnd(float tail, float inset, float slope, float px, out float rule)
            {
                float tip = tail + slope * inset;
                float bevel = (tip + inset - 10.0) * 0.70710678;
                rule = HudStroke(min(inset, bevel), 1.0, px) * HudInside(4.0 - tip, px);
                return smoothstep(0.0, 18.0, tail) * HudInside(-bevel - 0.5, px);
            }

            float4 HudCallout(float2 p, float w, float h, float px, bool critical, float strike)
            {
                float3 metal = _AccentTop.rgb, ivory = _AccentBottom.rgb;
                float4 dst = 0;
                float2 q = p - float2(critical ? 32.0 : 25.0, h * 0.5);
                float tail = w - p.x - (critical ? 18.0 : 10.0) * (1.0 - p.y / h);
                float flank = (q.x + 8.0 - abs(q.y)) * 0.70710678;
                float clipLeft = HudInside(-flank, px);
                float margin = min(p.y, h - p.y);
                float edge = saturate(1.0 - q.x / w);
                float field = 0.0, rim = 0.0;
                if (critical)
                {
                    float cut = HudInside(-tail, px);
                    field = clipLeft * cut;
                    rim = HudStroke(min(margin, flank) - 0.5, 1.0, px) * cut * edge * edge * 0.76;
                }
                else
                {
                    float fade = HudOpenEnd(tail, margin - 5.5, (q.y > 0.0 ? 10.0 : -10.0) / h, px, rim);
                    field = clipLeft * fade * 0.90 * smoothstep(0.0, 10.0, margin);
                    rim *= clipLeft * lerp(0.42, 0.36 * edge * edge, smoothstep(10.0, 38.0, tail));
                }
                float wash = saturate(1.0 - max(0.0, q.x) / (critical ? 156.0 : 78.0));
                float tint = wash * wash * (critical ? 0.31 + strike * 0.22 : 0.08);
                float3 ink = HudTint(_ColorA.rgb, metal, tint);
                float light = saturate(1.0 - (h - p.y) / (critical ? 0.55 * h : 14.0));
                ink = HudTint(ink, ivory, light * light * 0.048);
                if (critical) ink = HudTint(ink, metal, 0.035 * (1.0 - smoothstep(0.0, 9.0, p.y)));
                HudOver(dst, ink, field * _ColorA.a);
                HudOver(dst, metal, rim);

                float radius = critical ? 30.0 : 23.0;
                float outer = SdDiamond(q, radius);
                float inner = SdDiamond(q, radius - 6.0);
                float corners = smoothstep(3.0, 7.0, abs(abs(q.x) - abs(q.y)));
                HudOver(dst, _ColorA.rgb, HudInside(outer, px) * 0.98);
                HudOver(dst, metal, HudStroke(outer, 1.5, px) * corners * (critical ? 1.0 : 0.76));
                if (critical)
                {
                    float bevel = smoothstep(-20.0, 20.0, q.y) * 0.48 + step(abs(q.x), q.y) * 0.16;
                    float3 ruby = HudTint(metal * 0.64, metal, bevel + 0.30);
                    ruby = lerp(ruby, ivory, strike * 0.23);
                    HudOver(dst, ruby, HudInside(inner, px));
                    HudOver(dst, metal, HudStroke(inner, 1.4, px));
                    float notch = HudStroke(tail - 2.0, 3.0, px) * HudSpan(p.y, 11.0, h - 11.0, px);
                    HudOver(dst, metal, notch + HudStroke(tail, 1.0, px) * 0.32);
                    float spike = max(abs(q.x) - 2.2 - 0.12 * q.y, abs(q.y - 5.5) + abs(q.x) - 9.5);
                    float pointD = SdDiamond(q + float2(0.0, 10.5), 3.8);
                    if (_EdgeParams.z < 0.5) HudOver(dst, ivory, HudInside(min(spike, pointD), px));
                }
                else
                {
                    HudOver(dst, HudTint(_ColorA.rgb, metal, 0.13), HudInside(inner, px));
                    HudOver(dst, metal, HudStroke(inner, 1.7, px));
                    if (_EdgeParams.z < 0.5) HudOver(dst, lerp(metal, ivory, 0.25), HudMark(q, _EdgeParams.y, px));
                }
                return dst;
            }

            float4 HudTelemetry(float2 p, float w, float h, float px, float time)
            {
                float4 dst = 0;
                float r = w - p.x, v = abs(p.y - h * 0.5);
                float shade = smoothstep(0.0, _EdgeParams.x, p.x) * smoothstep(0.0, _EdgeParams.y + 2.0, r);
                HudOver(dst, _ColorA.rgb, shade * (1.0 - smoothstep(0.14 * h, 0.5 * h, v)) * 0.68);
                float node = _EdgeParams.y + _EdgeParams.z + 3.5;
                float2 q = float2(r - node, p.y - 6.5);
                float len = clamp(w - node - 6.0, 1.0, 132.0);
                float trace = HudStroke(q.y, 1.0, px) * HudSpan(q.x, 7.0, len, px);
                float pulse = saturate(1.0 - abs(q.x / len - 1.0 + frac(time * 0.52)) * 12.0);
                float level = trace * (1.0 - smoothstep(0.0, len, q.x)) * (0.50 + pulse * 0.48);
                HudOver(dst, _AccentTop.rgb, level + HudInside(SdDiamond(q, 3.5), px) * 0.82);
                return dst;
            }

            float HudWave(float2 p, float px, float time, float voice)
            {
                float k = clamp(floor(p.x * 0.25), 0.0, 8.0);
                float envelope = 1.0 - abs(k - 4.0) * 0.19;
                float idle = 2.0 + envelope * (2.0 + 1.6 * cos(k * 2.9));
                float live = 2.0 + envelope * (5.0 + 4.0 * sin(k * 2.35 - time * 15.0));
                float amp = floor(lerp(idle, live, voice) + 0.5);
                return HudStroke(p.x - k * 4.0 - 2.0, 2.0, px) * HudInside(abs(p.y) - amp, px);
            }

            void HudPortrait(inout float4 dst, float2 p, float2 size, float px, float reveal)
            {
                float2 q = p - float2(size.x, size.y - _Size.z) * 0.5;
                float radius = size.x * 0.5 - 3.5;
                float slope = radius / max(1.0, (size.y + _Size.z) * 0.5 - 4.5);
                float2 a = abs(q) * float2(1.0, slope);
                float d = (a.x + a.y - radius) * rsqrt(1.0 + slope * slope);
                float3 accent = _AccentTop.rgb;
                float3 ink = _ColorA.rgb;

                HudOver(dst, ink, HudInside(d - 1.5, px));
                float facets = step(a.x, a.y) * 0.32 + step(0.0, q.x) * 0.16;
                float hatch = step(0.78, frac((p.x + p.y) * 0.125)) * 0.22;
                float3 recess = HudTint(ink, accent, _AccentBottom.a * (0.96 + facets + hatch));
                HudOver(dst, recess, HudInside(d + 5.0, px));

                float bite = abs(a.x - a.y);
                float arc = HudStroke(d, 1.6, px) * smoothstep(4.0, 9.0, bite);
                float inner = HudStroke(d + 4.8, 1.0, px) * 0.48;
                float tip = HudStroke(d, 3.0, px) * HudInside(abs(q.y) - 10.0, px);
                HudOver(dst, accent, max(arc, tip) * reveal + inner);

                float foot = HudSpan(q.x, -radius + 6.0, radius + 2.0, px);
                HudOver(dst, ink, foot * HudSpan(p.y, size.y - 4.0, size.y, px));
                HudOver(dst, accent, foot * HudStroke(p.y - size.y + 3.5, 1.0, px) * 0.78);
            }

            float4 HudRadio(float2 p, float w, float h, float px, float time, float voice, float open, float close)
            {
                h -= _Size.z;
                p.y = h - p.y;
                float2 portrait = _EdgeParams.xy;
                float nameEnd = _EdgeParams.z, axis = _EdgeParams.w;
                float3 accent = _AccentTop.rgb;
                float4 dst = 0;
                float reveal = open * (1.0 - smoothstep(0.0, 0.78, close));
                float fold = nameEnd + 56.0;
                float drop = clamp(p.x - fold, 0.0, axis);
                float fromTop = p.y - drop;
                float fromLeft = p.x - portrait.x * 0.5 - clamp(p.y - portrait.y + 8.0, 0.0, portrait.x * 0.46);
                float tail = w - p.x - 14.0 * saturate(p.y / h);
                float topEdge = fromTop - 0.5;
                if (p.x > fold && p.x < fold + axis) topEdge *= 0.70710678;
                float upper = step(fromTop, h - p.y);
                float rim = 0.0;
                float fade = HudOpenEnd(tail, min(topEdge, h - p.y - 0.5), (upper * 28.0 - 14.0) / h, px, rim);
                float face = HudInside(max(-fromLeft, -fromTop), px) * fade;
                float tint = 1.0 - smoothstep(portrait.x * 0.8, fold + 40.0, p.x);
                float3 ink = HudTint(_ColorA.rgb, accent, tint * (0.04 + 0.06 * (1.0 - smoothstep(0.0, 40.0, p.y))));
                float lip = saturate(1.0 - fromTop / 14.0);
                ink = HudTint(ink, accent, lip * lip * 0.065);
                HudOver(dst, ink, face * _ColorA.a);

                float wire = saturate((p.x - fold) / max(1.0, w - fold));
                float trace = 1.0 - smoothstep(reveal, reveal + 0.06, wire);
                float gleam = saturate(1.0 - abs(reveal - wire) * 14.0) * (1.0 - close);
                float elbow = min(abs(p.x - fold), abs(p.x - fold - axis));
                float spec = upper * step(0.5, axis) * (1.0 - smoothstep(0.0, 5.0, elbow));
                float head = 0.74 - wire * 0.58 + gleam * 0.42 + spec * 0.18;
                float weight = lerp(0.46, lerp(0.20, head, upper), smoothstep(10.0, 38.0, tail));
                rim *= HudInside(-fromLeft, px) * weight * lerp(1.0, trace, upper);
                HudOver(dst, lerp(accent, _AccentBottom.rgb, spec), rim);
                if (axis > 0.5)
                {
                    float wave = HudWave(p - float2(nameEnd + 12.0, axis), px, time, voice);
                    HudOver(dst, _AccentBottom.rgb, wave * (0.82 + 0.18 * voice) * reveal);
                }
                else
                {
                    float separator = HudInside(SdDiamond(p - float2(nameEnd + 14.0, h * 0.5), 4.0), px);
                    HudOver(dst, accent, separator * reveal);
                }
                if (portrait.x > 0.0)
                    HudPortrait(dst, p, portrait, px, reveal);
                else
                    HudOver(dst, accent, HudSpan(p.x, 0.0, 3.0, px) * HudSpan(p.y, 10.0, h - 10.0, px));
                return dst;
            }

            float AlarmHex(float2 p, out float2 cellCenter)
            {
                float2 tile = float2(1.7320508, 1.0) * 32.0;
                float2 a = (frac(p / tile + 0.5) - 0.5) * tile;
                float2 b = (frac(p / tile) - 0.5) * tile;
                float2 delta = dot(a, a) < dot(b, b) ? a : b;
                cellCenter = p - delta;
                float2 cell = abs(delta);
                return max(cell.y, dot(cell, float2(0.8660254, 0.5))) - 16.0;
            }

            float3 AlarmField(float2 q, float px, float t, float beat, float3 red)
            {
                float x = abs(q.x), y = abs(q.y), u = x - _Size.w;
                float3 ink = _ColorA.rgb, amber = _AccentBottom.rgb;
                float flank = smoothstep(-42.0, 96.0, u) * (1.0 - smoothstep(0.40, 0.51, x / _Size.x));
                float density = flank * (1.0 - smoothstep(56.0, 104.0, y));
                float scan = q.y - lerp(108.0, -108.0, frac(t * 3.0));
                float wake = saturate(1.0 - abs(scan - 12.0) / 26.0);
                float2 cellCenter;
                float grid = HudStroke(AlarmHex(q, cellCenter), 1.1, px);
                float front = 0.0;
                if (t < 0.155)
                {
                    float age = t - 0.050 - 0.080 * saturate(length(cellCenter) * 2.0 / _Size.x);
                    float live = step(0.0, age);
                    front = live * saturate(1.0 - age / 0.021);
                    density *= live;
                    flank *= live;
                }
                float shade = density * (0.12 + 0.09 * beat + grid * (0.26 + wake * 0.28));
                shade += 0.12 * smoothstep(45.0, 109.0, y);
                float4 dst = float4(HudTint(ink, red, shade), 1.0);
                if (front > 0.0)
                    HudOver(dst, lerp(red, amber, front), front * (0.24 + 0.76 * grid));
                HudOver(dst, red, flank * (0.46 * HudStroke(scan, 1.4, px) + 0.08 * wake));

                float tick = floor(u / 11.0 + 0.5);
                float peak = saturate(1.0 - abs(frac(tick / 31.0 - t * 3.0) - 0.5) * 9.0);
                float amp = 2.0 + 2.5 * step(0.9, frac(tick * 0.2 + 0.95)) + (9.0 + 7.0 * beat) * peak * peak;
                float ticks = HudStroke(u - tick * 11.0, 2.2, px) * HudInside(abs(y - 62.0) - amp, px);
                HudOver(dst, lerp(red, amber, peak), ticks * flank * (0.52 + peak * 0.48));

                float2 badge = q.x < 0.0 ? _SweepParams.xz : _SweepParams.yw;
                if (badge.y >= 0.0)
                {
                    float bx = abs(x - (_EdgeParams.x + badge.x)) - _EdgeParams.y;
                    float stamp = max(max(bx, y - 29.0), (bx + y - 14.0) * 0.707107);
                    float angle = bx + y - badge.x * 0.24;
                    float arrows = max(HudStroke(angle - 33.0, 5.5, px), HudStroke(angle - 43.0, 2.0, px));
                    HudOver(dst, red, arrows * HudInside(y - 20.0, px));
                    HudOver(dst, red, HudStroke(stamp - 4.5, 1.1, px) * 0.80);
                    float3 enamel = badge.y > 0.5 ? lerp(red, amber, 0.06 + beat * 0.14) : ink;
                    HudOver(dst, enamel, HudInside(stamp, px));
                }

                if (_EdgeParams.w < 0.0) return dst.rgb;
                x -= _EdgeParams.w;
                u -= _EdgeParams.w;
                float2 inset = float2(-u, 87.0 - y);
                float bracket = max(HudSpan(inset.x, 0.0, 52.0, px) * HudSpan(inset.y, 0.0, 6.0, px),
                                    HudSpan(inset.x, 0.0, 7.0, px) * HudSpan(inset.y, 0.0, 31.0, px));
                float rule = HudStroke(y - 76.0, 1.0, px) * HudSpan(x, 162.0, _Size.w - 28.0, px);
                HudOver(dst, red, bracket + 0.68 * rule);
                float jewel = SdDiamond(float2(x - 159.0, y - 76.0), 4.0);
                HudOver(dst, amber, HudInside(jewel, px));
                float lockD = SdDiamond(float2(u, q.y), 14.0);
                float reticle = HudStroke(lockD, 2.2, px) + HudStroke(q.y, 1.2, px) * HudSpan(abs(u), 9.0, 22.0, px);
                HudOver(dst, red, reticle);
                HudOver(dst, lerp(amber, _BorderColor.rgb, beat), HudInside(lockD + 6.0, px));
                return dst.rgb;
            }

            float4 AlarmHorizon(float4 under, float2 q, float px, float t)
            {
                float reach = saturate(t / 0.045) * (1.0 - smoothstep(0.96, 1.0, t));
                float power = 1.0 - smoothstep(0.055, 0.082, t) + smoothstep(0.925, 0.96, t);
                float tip = abs(q.x) - 0.5 * _Size.x * reach;
                float span = HudInside(tip, px);
                float halo = saturate(1.0 - abs(q.y) / 22.0);
                float dart = saturate(1.0 - abs(tip) / 42.0 - abs(q.y) / 12.0);
                float flare = saturate(1.0 - abs(q.x) / 102.0 - abs(q.y) / 46.0);
                flare *= 1.0 - smoothstep(0.0, 0.052, t) + step(0.96, t) * 4.0 * reach * (1.0 - reach);
                power *= smoothstep(0.0, 0.055, reach);
                float4 dst = float4(under.rgb * under.a, under.a);
                HudOver(dst, _AccentTop.rgb, power * (0.62 * span * halo * halo + dart + flare));
                HudOver(dst, _AccentBottom.rgb, power * (span * HudStroke(q.y, 2.8 * px, px) + dart * dart));
                HudOver(dst, _BorderColor.rgb, power * (span * HudStroke(q.y, 1.6 * px, px) + flare * flare));
                return float4(dst.rgb / max(0.0001, dst.a), dst.a);
            }

            float4 HudAnomaly(float2 uv)
            {
                float2 q = (uv - float2(0.5, _Size.z)) * _Size.xy;
                float px = max(0.001, fwidth(q.y));
                float t = _SignalParams.x, beat = _SignalParams.y;
                float shutter = q.y < 0.0 ? _SignalParams.w : _SignalParams.z;
                float fromRail = lerp(1.0, _EdgeParams.z, shutter) - abs(q.y);
                float2 edge = abs(uv * 2.0 - 1.0);
                float vignette = max(smoothstep(0.78, 1.0, edge.x), smoothstep(0.90, 1.0, edge.y));
                float strobe = 0.32 * saturate(1.0 - abs(t - 0.009) / 0.011)
                             + 0.22 * saturate(1.0 - abs(t - 0.045) / 0.010);
                float rim = vignette * vignette * ((0.04 + 0.10 * beat) * saturate(max(_SignalParams.z, _SignalParams.w)) + strobe);
                float4 result = float4(_ColorB.rgb, rim);
                UNITY_BRANCH
                if (shutter > 0.0 && fromRail >= -px)
                {
                    float3 red = lerp(_ColorB.rgb, _AccentTop.rgb, 0.25 + 0.75 * beat);
                    float4 band = float4(AlarmField(q, px, t, beat, red), 1.0);

                    float brake = saturate(((q.y < 0.0 ? 0.135 : 0.125) - t) / 0.080);
                    float travel = t - (2.5 * 0.080 / 3.0) * brake * brake * brake;
                    float track = q.x + fromRail + (q.y < 0.0 ? 1.0 : -1.0) * travel * 352.0;
                    float tooth = HudSpan(frac(track / 44.0) * 44.0, 3.0, 26.0, px * 1.414214);
                    float key = HudSpan(frac(track / 176.0) * 176.0, 30.0, 35.0, px * 1.414214);
                    float rail = HudSpan(fromRail, 3.0, 18.0, px);
                    float3 stripe = lerp(_ColorA.rgb, red, tooth);
                    HudOver(band, lerp(stripe, _AccentBottom.rgb, key), rail * smoothstep(0.06, 0.20, shutter));
                    float wire = HudStroke(fromRail - 20.5, 1.0, px) * 0.76 + HudStroke(fromRail - 1.0, 2.0, px);
                    float core = 1.0 - smoothstep(0.015, 0.16, shutter);
                    HudOver(band, red, wire + core);
                    HudOver(band, _BorderColor.rgb, core * 0.8 * HudStroke(q.y, 1.0, px));
                    result = float4(band.rgb, lerp(rim, 0.976, HudInside(-fromRail, px)));
                }
                UNITY_BRANCH
                if (t < 0.082 || t > 0.925) result = AlarmHorizon(result, q, px, t);
                return result;
            }

            float4 HudPortraitPhoto(float2 uv)
            {
                float2 span = max(float2(0.000001, 0.000001), _UvRect.zw - _UvRect.xy);
                float2 q = ((uv - _UvRect.xy) / span - 0.5) * _Size.xy + _Size.zw;
                float d = abs(q.x) + abs(q.y) * _EdgeParams.y - _EdgeParams.x;
                float4 photo = tex2D(_MainTex, uv) + _TextureSampleAdd;
                photo.a *= HudInside(d, max(0.001, fwidth(d)));
                return photo;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 rgb = 0;
                float alpha = 0;

                if (_Mode < 0.5)
                {
                    float w = max(2.0, _Size.x);
                    float h = max(2.0, _Size.y);
                    float2 p = i.uv * float2(w, h);
                    float px = clamp(fwidth(p.x), 0.5, 2.0);
                    float clock = _SignalParams.x;
                    float activity = saturate(_SignalParams.y);
                    float progress = saturate(_SignalParams.z);
                    float collapse = saturate(_SignalParams.w);
                    float4 ink = 0;
                    if (_Size.w < 0.5)
                        ink = HudMilestone(p, w, h, px, progress);
                    else if (_Size.w < 2.5)
                        ink = HudCallout(p, w, h, px, _Size.w > 1.5, activity);
                    else if (_Size.w < 3.5)
                        ink = HudTelemetry(p, w, h, px, clock);
                    else
                        ink = HudRadio(p, w, h, px, clock, activity, progress, collapse);
                    alpha = ink.a;
                    rgb = ink.rgb / max(0.0001, alpha);
                }
                else if (_Mode < 1.5)
                {
                    float4 alert = HudAnomaly(i.uv);
                    rgb = alert.rgb;
                    alpha = alert.a;
                }
                else
                {
                    float4 photo = HudPortraitPhoto(i.uv);
                    rgb = photo.rgb;
                    alpha = photo.a;
                }

                fixed4 outColor = fixed4(rgb * i.color.rgb, saturate(alpha * i.color.a));

                #ifdef UNITY_UI_CLIP_RECT
                outColor.a *= UnityGet2DClipping(i.worldPosition.xy, _ClipRect);
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(outColor.a - 0.001);
                #endif

                return outColor;
            }
            ENDCG
        }
    }
}
