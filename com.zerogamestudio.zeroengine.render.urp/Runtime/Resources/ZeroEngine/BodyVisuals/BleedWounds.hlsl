#ifndef ZEROENGINE_BLEED_WOUNDS_INCLUDED
#define ZEROENGINE_BLEED_WOUNDS_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

float visibility()
{
    float pres = _BodyPresence < 0.0 ? smoothstep(0.02, 0.25, _BodyClock)
        : smoothstep(0, 1, saturate(_BodyPresence));
    return pres * _Tint.a * _Opacity;
}

float onsetVisibility()
{
    return smoothstep(0.0, 0.015, _BodyClock) * (1.0 - step(0.5, _BodyRetiring)) * _Tint.a * _Opacity;
}

float flowPhase(int index)
{
    float elapsed = _BodyClock * max(_MotionSpeed, 0) - index * 0.31;
    return frac(max(elapsed, 0) / max(_DripPeriod, 0.45));
}

// =========================================================================
// ONSET LAYER (0.00 .. 0.46s, frame-1 instant, exterior) — Finalized Onset A:
// Sequential wound unzip glint + 6 crisp parabolic arterial/ink spurt beads + floor impact pips
// =========================================================================
void evalBleedOnsetExterior(float2 bodyUV, float2 bodyPx, float torsoX, float footY, float torsoSpan, float bodyH,
    bool isInk, inout float onsetAlpha, inout float onsetTone)
{
    float t = _BodyClock;
    if (_BodyRetiring > 0.5 || t <= 0.002 || t >= 0.46) return;

    [unroll] for (int k = 0; k < 6; k++)
    {
        float launch = 0.01 + (k % 3) * 0.04;
        float dur = 0.36;
        if (t < launch || t >= launch + dur) continue;
        float bt = (t - launch) / dur;

        float side = (k == 1 || k == 3 || k == 5) ? 1.0 : -1.0;
        float sx = torsoX + side * torsoSpan * (k < 2 ? 0.56 : (k < 4 ? 0.46 : 0.24));
        float sy = footY + bodyH * (k == 0 ? 0.57 : k == 1 ? 0.44 : k == 2 ? 0.52 : k == 3 ? 0.38 : k == 4 ? 0.30 : 0.50);
        float dropH = max(4.0, (sy - footY) / bodyPx.y);

        float vx = side * (k < 2 ? 7.6 : (k < 4 ? 5.6 : 4.2));
        float vy = (k < 2) ? 4.8 : (k < 4 ? 3.4 : 2.5);
        float halfG = vy + dropH;

        if (bt < 0.76)
        {
            float at = bt / 0.76;
            float2 pUV = float2(sx + vx * at * bodyPx.x, sy + (vy * at - halfG * at * at) * bodyPx.y);
            float2 c = floor((bodyUV - pUV) / bodyPx + 0.5);
            float env = smoothstep(0.0, 0.06, at) * (1.0 - smoothstep(0.86, 1.0, at));
            bool core = (abs(c.x) < 0.1 && abs(c.y) < 0.1);
            bool tail = (k < 4) && (abs(c.x + side) < 0.1 && abs(c.y - (at < 0.40 ? -1.0 : 1.0)) < 0.1);
            bool rim  = (abs(c.x) + abs(c.y) == 1.0) && !tail;
            if (core)
            {
                float a = 0.98 * env;
                if (a > onsetAlpha) { onsetAlpha = a; onsetTone = isInk ? 0.0 : (at < 0.35 ? 4.0 : 3.0); }
            }
            else if (tail)
            {
                float a = 0.88 * env;
                if (a > onsetAlpha) { onsetAlpha = a; onsetTone = isInk ? 3.0 : 2.0; }
            }
            else if (rim && (isInk || k < 3))
            {
                float a = (isInk ? 0.86 : 0.66) * env;
                if (a > onsetAlpha) { onsetAlpha = a; onsetTone = isInk ? 2.0 : 0.0; }
            }
        }
        else
        {
            // Crisp 1px floor impact splash pop
            float st = (bt - 0.76) / 0.24;
            float2 landUV = float2(sx + vx * bodyPx.x, footY);
            float2 sc = floor((bodyUV - landUV) / bodyPx + 0.5);
            float sp = floor(1.0 + st * 1.8);
            if ((abs(sc.x - side * sp) < 0.1 && abs(sc.y - (st < 0.52 ? 1.0 : 0.0)) < 0.1) ||
                (abs(sc.x) < 0.1 && abs(sc.y) < 0.1 && st < 0.60))
            {
                float a = 0.88 * (1.0 - st);
                if (a > onsetAlpha) { onsetAlpha = a; onsetTone = isInk ? 3.0 : 2.0; }
            }
        }
    }
}

// =========================================================================
// EXTERIOR LAYER (_BodyLayer > 0.5): Onset burst + R19 continuous 4-lane gravity drips
// =========================================================================
half4 renderDrops(Varyings input)
{
    if (_WorldDropsActive > 0.5) return 0;
    float bestAlpha = 0.0;
    float bestTone = 0.0;
    float clock = _BodyClock * max(_MotionSpeed, 0.0);
    float pres = _BodyPresence < 0.0 ? smoothstep(0.02, 0.25, _BodyClock) : smoothstep(0.0, 1.0, saturate(_BodyPresence));
    bool isInk = _VisualPaletteMode > 0.5;

    float2 worldScale = rcp(max(float2(length(_BodyWorldToLocal[0].xyz), length(_BodyWorldToLocal[1].xyz)), float2(0.0001, 0.0001)));
    float artPx = clamp(max(_BodyPixelSize, 0.001) * min(worldScale.x, worldScale.y), 0.048, 0.0625);
    float2 bodyPx = max(artPx / worldScale * _BodyBounds.zw, float2(0.002, 0.002));

    float torsoX    = input.roots01.x;
    float footY     = input.roots01.y;
    float headY     = input.roots01.z;
    float torsoSpan = max(input.roots01.w, 0.028);
    float bodyH     = max(0.10, headY - footY);

    // 1) Crisp Bleed-infliction onset burst (0.00..0.44s, un-damped by slow _BodyPresence fade-in!)
    float onsetAlpha = 0.0, onsetTone = 0.0;
    evalBleedOnsetExterior(input.body, bodyPx, torsoX, footY, torsoSpan, bodyH, isInk, onsetAlpha, onsetTone);
    float onsetFinalA = saturate(onsetAlpha) * onsetVisibility();

    // 2) Continuous steady-state 4-lane gravity weeping drops + grounded floor damp speck
    float impactPulse = 0.0;
    [unroll] for (int d = 0; d < 4; d++)
    {
        float lane   = (d == 0 ? -1.08 : d == 1 ? 1.06 : d == 2 ? -0.44 : 0.38);
        float startH = (d == 0 ?  0.58 : d == 1 ? 0.48 : d == 2 ?  0.34 : 0.52);
        float rx = torsoX + lane * torsoSpan;
        float startY = footY + bodyH * startH;
        float seed = hash21(float2(d + 5.0, 29.0));
        float period = max(_DripPeriod, 0.45) * lerp(0.94, 1.24, seed);
        float cyc = frac(clock / period + d * 0.253);
        float maxFallPx = max(4.0, (startY - footY) / bodyPx.y);

        float gatherEnd = 0.21;
        float fallEnd   = 0.72;
        if (cyc < gatherEnd && _BodyRetiring < 0.5)
        {
            float gt = cyc / gatherEnd;
            float2 gUV = float2(rx, startY - gt * 0.6 * bodyPx.y);
            float2 c = floor((input.body - gUV) / bodyPx + 0.5);
            if (abs(c.x) < 0.1 && abs(c.y) < 0.1)
            {
                bestAlpha = max(bestAlpha, lerp(0.62, 0.96, gt));
                bestTone  = max(bestTone, isInk ? (gt > 0.65 ? 3.0 : 0.0) : (gt > 0.55 ? 3.0 : 2.0));
            }
            else if (gt > 0.45 && abs(c.x) < 0.1 && c.y == 1.0)
            {
                bestAlpha = max(bestAlpha, lerp(0.38, 0.80, gt));
                bestTone  = max(bestTone, 1.0);
            }
            else if (isInk && (abs(c.x) + abs(c.y) == 1.0))
            {
                bestAlpha = max(bestAlpha, lerp(0.42, 0.78, gt));
                bestTone  = max(bestTone, 2.0);
            }
        }
        else if (cyc >= gatherEnd && cyc < fallEnd && _BodyRetiring < 0.5)
        {
            float ft = (cyc - gatherEnd) / (fallEnd - gatherEnd);
            float distPx = (ft * ft * 0.85 + ft * 0.15) * maxFallPx;
            float2 dropUV = float2(rx, startY - distPx * bodyPx.y);
            float2 c = floor((input.body - dropUV) / bodyPx + 0.5);

            float sideSign = (d == 1 || d == 3) ? -1.0 : 1.0;
            bool headPx  = (abs(c.x) < 0.1 && abs(c.y) < 0.1);
            bool bellyPx = (c.y == 0.0 && c.x == sideSign && ft > 0.10);
            bool tailPx  = (abs(c.x) < 0.1 && c.y == 1.0);
            bool tipPx   = (abs(c.x) < 0.1 && c.y == 2.0 && ft > 0.24);
            bool inkRim  = isInk && ((c.y == 0.0 && c.x == -sideSign) || (c.x == 0.0 && c.y == -1.0) || (c.y == 1.0 && abs(c.x) == 1.0 && d < 2));
            bool redRim  = !isInk && ((c.x == 0.0 && c.y == -1.0) || (c.y == 0.0 && c.x == -sideSign));

            if (headPx)
            {
                bestAlpha = max(bestAlpha, 0.98);
                bestTone  = max(bestTone, isInk ? 0.0 : 3.0);
            }
            else if (bellyPx)
            {
                bestAlpha = max(bestAlpha, 0.92);
                bestTone  = max(bestTone, isInk ? 3.0 : 2.0);
            }
            else if (tailPx)
            {
                bestAlpha = max(bestAlpha, 0.90);
                bestTone  = max(bestTone, isInk ? 1.0 : 2.0);
            }
            else if (tipPx)
            {
                bestAlpha = max(bestAlpha, 0.66);
                bestTone  = max(bestTone, isInk ? 2.0 : 1.0);
            }
            else if (inkRim)
            {
                bestAlpha = max(bestAlpha, 0.80);
                bestTone  = max(bestTone, 2.0);
            }
            else if (redRim)
            {
                bestAlpha = max(bestAlpha, 0.72);
                bestTone  = max(bestTone, 0.0);
            }
        }
        else if (cyc >= fallEnd)
        {
            float st = saturate((cyc - fallEnd) / (1.0 - fallEnd));
            float env = 1.0 - st;
            impactPulse = max(impactPulse, sin(st * 3.14159));
            float2 impactUV = float2(rx, footY);
            float2 sc = floor((input.body - impactUV) / bodyPx + 0.5);
            float spread = floor(1.0 + st * 2.2);
            float liftY = st < 0.38 ? 1.0 : 0.0;
            bool lPip = (abs(sc.x + spread) < 0.1 && abs(sc.y - liftY) < 0.1 && st < 0.58);
            bool rPip = (abs(sc.x - spread) < 0.1 && abs(sc.y - liftY) < 0.1 && st < 0.58);
            bool dampSpot = (abs(sc.x) <= 1.0 && abs(sc.y) < 0.1 && st < 0.94);

            if (lPip || rPip)
            {
                bestAlpha = max(bestAlpha, 0.90 * (1.0 - st * 1.12));
                bestTone  = max(bestTone, isInk ? 3.0 : 2.0);
            }
            else if (dampSpot)
            {
                float spotA = (abs(sc.x) < 0.1 ? 0.80 : 0.56) * env;
                if (spotA > bestAlpha)
                {
                    bestAlpha = spotA;
                    bestTone = isInk ? (abs(sc.x) < 0.1 ? 0.0 : 2.0) : (abs(sc.x) < 0.1 ? 2.0 : 1.0);
                }
            }
        }
    }

    float poolGrow = smoothstep(0.16, 0.78, saturate(_BodyClock * 0.60)) * pres;
    if (poolGrow > 0.06)
    {
        float2 pc = floor((input.body - float2(torsoX, footY)) / bodyPx + 0.5);
        float halfW = lerp(2.2, 5.0, poolGrow);
        float2 pq = float2(pc.x / max(halfW, 1.0), (pc.y + 0.4) / 0.85);
        float pDist = dot(pq, pq);
        if (pDist <= 1.0 && pc.y <= 0.1 && pc.y >= -1.1)
        {
            float pA = lerp(isInk ? 0.80 : 0.70, 0.34, pDist) * poolGrow;
            if (pA > bestAlpha)
            {
                bestAlpha = pA;
                bestTone = isInk
                    ? (pDist > 0.50 ? 2.0 : (impactPulse > 0.40 && abs(pc.x) <= 1.1 ? 3.0 : 0.0))
                    : ((pDist < 0.46 && impactPulse > 0.28) ? 3.0 : (pDist < 0.68 ? 2.0 : 0.0));
            }
        }
    }

    float steadyFinalA = saturate(bestAlpha) * visibility();
    float outA = max(onsetFinalA, steadyFinalA);
    if (outA <= 0.01) return 0;
    float outTone = (onsetFinalA >= steadyFinalA) ? onsetTone : bestTone;
    half3 color = bleedRamp(outTone);
    return half4(bleedFinalize(color), outA * step(0.001, _Intensity));
}

// Crisp 1px diagonal hairline cut with progressive unzip onset (Finalized Onset A) + weeping trickle
void evalHairlineWound(float2 p, float dir, float halfLen, float maxRun, float phase, float startDelay,
    inout float bestAlpha, inout float bestTone)
{
    bool isInk = _VisualPaletteMode > 0.5;
    float along  = p.x * dir * 0.78 + p.y * 0.62;
    float across = p.x * -0.62 + p.y * dir * 0.78;

    // Progressive unzip onset with bright 1px cutting glint racing along each cut
    float zipT = 1.0;
    float glintTip = 0.0;
    if (_BodyRetiring < 0.5 && _BodyClock < 0.36)
    {
        zipT = saturate((_BodyClock - startDelay) / 0.15);
        float tipPos = lerp(-halfLen, halfLen, zipT);
        glintTip = step(abs(across), 0.55) * step(abs(along - tipPos), 0.85) * step(0.02, zipT) * step(zipT, 0.98);
    }
    if (zipT <= 0.01) return;

    float maxRevealAlong = lerp(-halfLen, halfLen, zipT);
    float cutCore  = step(abs(across), 0.46) * step(-halfLen, along) * step(along, maxRevealAlong + 0.1);
    float cutDepth = step(abs(across + 1.0), 0.46) * step(-max(0.7, halfLen - 0.5), along) * step(along, maxRevealAlong);

    float down = -p.y;
    float runScale = saturate((_BodyClock - startDelay - 0.08) / 0.28);
    float runLen = floor(lerp(1.0, maxRun, smoothstep(0.06, 0.62, phase)) * runScale + 0.5);
    float wetRun = step(abs(p.x), 0.45) * step(1.0, down) * step(down, runLen);
    float beadTip = step(abs(p.x), 0.45) * step(abs(down - runLen), 0.45) * step(1.5, runLen);

    if (glintTip > 0.5)
    {
        bestAlpha = max(bestAlpha, 0.99);
        bestTone  = max(bestTone, 4.0);
    }
    else if (cutCore > 0.5)
    {
        bestAlpha = max(bestAlpha, 0.94);
        bestTone  = max(bestTone, isInk ? (abs(along) < 0.85 ? 3.0 : 0.0) : (abs(along) < 0.95 ? 2.0 : 1.0));
    }
    else if (cutDepth > 0.5)
    {
        bestAlpha = max(bestAlpha, 0.68);
        bestTone  = max(bestTone, isInk ? 2.0 : 0.0);
    }
    else if (beadTip > 0.5)
    {
        bestAlpha = max(bestAlpha, 0.94);
        bestTone  = max(bestTone, 3.0);
    }
    else if (wetRun > 0.5)
    {
        bestAlpha = max(bestAlpha, 0.82);
        bestTone  = max(bestTone, 1.0);
    }
}

half4 pinnedFragment(Varyings input)
{
    if (_BodyLayer > 0.5)
        return renderDrops(input);

    half sourceAlpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a * input.color.a;
    if (sourceAlpha < 0.02) return 0;

    float bestAlpha = 0.0;
    float bestTone = 0.0;
    bool isInk = _VisualPaletteMode > 0.5;

    float2 worldScale = rcp(max(float2(length(_BodyWorldToLocal[0].xyz), length(_BodyWorldToLocal[1].xyz)), float2(0.0001, 0.0001)));
    float artPx = clamp(max(_BodyPixelSize, 0.001) * min(worldScale.x, worldScale.y), 0.048, 0.0625);
    float2 bodyPx = max(artPx / worldScale * _BodyBounds.zw, float2(0.002, 0.002));

    float torsoX    = input.roots01.x;
    float footY     = input.roots01.y;
    float headY     = input.roots01.z;
    float torsoSpan = max(input.roots01.w, 0.028);
    float bodyH     = max(0.10, headY - footY);
    float hNorm     = saturate((input.body.y - footY) / bodyH);

    float onBodyX = 1.0 - smoothstep(torsoSpan * 1.18, torsoSpan * 1.52, abs(input.body.x - torsoX));
    float torsoGate = onBodyX * smoothstep(0.06, 0.14, hNorm) * (1.0 - smoothstep(0.66, 0.76, hNorm));
    if (torsoGate <= 0.04) return 0;

    float2 w0 = float2(torsoX - torsoSpan * 0.52, footY + bodyH * 0.56);
    float2 w1 = float2(torsoX + torsoSpan * 0.56, footY + bodyH * 0.42);
    float2 w2 = float2(torsoX - torsoSpan * 0.16, footY + bodyH * 0.27);
    float2 p0 = floor((input.body - w0) / bodyPx + 0.5);
    float2 p1 = floor((input.body - w1) / bodyPx + 0.5);
    float2 p2 = floor((input.body - w2) / bodyPx + 0.5);

    evalHairlineWound(p0,  1.0, 2.4, 4.6, flowPhase(0), 0.00, bestAlpha, bestTone);
    evalHairlineWound(p1, -1.0, 2.2, 4.2, flowPhase(1), 0.05, bestAlpha, bestTone);
    evalHairlineWound(p2,  1.0, 1.9, 3.2, flowPhase(2), 0.10, bestAlpha, bestTone);

    bestAlpha *= torsoGate;
    float finalAlpha = saturate(bestAlpha * _WoundStrength);
    if (finalAlpha <= 0.01) return 0;

    // During onset (< 0.35s) let wounds snap crisply without slow _BodyPresence dampening
    float vis = (_BodyRetiring < 0.5 && _BodyClock < 0.35) ? max(visibility(), onsetVisibility()) : visibility();
    half3 woundCol = bleedRamp(bestTone);
    return half4(bleedFinalize(woundCol),
        sourceAlpha * finalAlpha * vis * step(0.001, _Intensity));
}

#endif
