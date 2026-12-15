using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.UI.Offscreen
{
    /// <summary>
    /// Cohesive swept-wing silhouette family synthesized by <see cref="OffscreenMarkerSprites"/>:
    /// - <see cref="SingleWing"/>: crisp sculpted swallowtail wing (Doors with framed icons, CleanMinimal guidance)
    /// - <see cref="SingleWingWithPip"/>: swept swallowtail wing + subtle rear stabilizer diamond pip (standalone guidance / idle enemies)
    /// - <see cref="DoubleWingAlert"/>: razor-sharp double-chevron swept wing (&gt;&gt;) shared across combat alerts for unmistakable urgency without visual clutter
    /// </summary>
    public enum OffscreenArrowVariant
    {
        SingleWing = 0,
        SingleWingWithPip = 1,
        DoubleWingAlert = 2,
    }

    /// <summary>
    /// Generates and caches crisp 128x128 SDF off-screen indicator sprites (swept twin-wing arrows,
    /// double-wing alert chevrons, obsidian chamfered diamond icon tray with corner L-brackets,
    /// soft shadows, and white fill) with zero external texture dependencies.
    /// </summary>
    public sealed class OffscreenMarkerSprites : IDisposable
    {
        public const int DefaultSdfResolution = 128;

        private readonly Dictionary<(OffscreenMarkerPreset preset, OffscreenArrowVariant variant), (Texture2D texture, Sprite sprite)> arrows = new();
        private (Texture2D texture, Sprite sprite) diamondIconFrame;
        private (Texture2D texture, Sprite sprite) softShadow;
        private (Texture2D texture, Sprite sprite) solidWhite;
        private bool disposed;

        public int CachedAssetCount => arrows.Count
            + (diamondIconFrame.sprite ? 1 : 0)
            + (softShadow.sprite ? 1 : 0)
            + (solidWhite.sprite ? 1 : 0);

        /// <summary>Pre-generates all sprites needed by <paramref name="preset"/> to eliminate first-alert allocation hitches.</summary>
        public void PrewarmPreset(OffscreenMarkerPreset preset)
        {
            ThrowIfDisposed();
            GetOrCreateArrow(preset, OffscreenArrowVariant.SingleWing);
            GetOrCreateArrow(preset, OffscreenArrowVariant.SingleWingWithPip);
            GetOrCreateArrow(preset, OffscreenArrowVariant.DoubleWingAlert);
            GetOrCreateIconFrame(preset);
            GetOrCreateSoftShadow();
            GetOrCreateSolidWhite();
        }

        public Sprite GetOrCreateArrow(OffscreenMarkerPreset preset, bool isAlert)
            => GetOrCreateArrow(preset, isAlert ? OffscreenArrowVariant.DoubleWingAlert : OffscreenArrowVariant.SingleWingWithPip);

        public Sprite GetOrCreateArrow(OffscreenMarkerPreset preset, OffscreenArrowVariant variant)
        {
            ThrowIfDisposed();
            var key = (preset, variant);
            if (arrows.TryGetValue(key, out var existing) && existing.sprite)
                return existing.sprite;

            var created = BuildSweptWingArrow(preset, variant, DefaultSdfResolution);
            arrows[key] = created;
            return created.Item2;
        }

        public Sprite GetOrCreateIconFrame(OffscreenMarkerPreset preset)
        {
            ThrowIfDisposed();
            if (diamondIconFrame.sprite)
                return diamondIconFrame.sprite;

            diamondIconFrame = BuildSciFiDiamondFrame(DefaultSdfResolution);
            return diamondIconFrame.sprite;
        }

        public Sprite GetOrCreateSoftShadow()
        {
            ThrowIfDisposed();
            if (softShadow.sprite) return softShadow.sprite;
            softShadow = BuildSoftShadow(64);
            return softShadow.sprite;
        }

        public Sprite GetOrCreateSolidWhite()
        {
            ThrowIfDisposed();
            if (solidWhite.sprite) return solidWhite.sprite;

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                name = "ZE_OffscreenSolidWhite",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color32[4];
            for (int i = 0; i < 4; i++) px[i] = new Color32(255, 255, 255, 255);
            tex.SetPixels32(px);
            tex.Apply(false, true);
            var sprite = Sprite.Create(tex, new Rect(0, 0, 2, 2), new Vector2(0.5f, 0.5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            solidWhite = (tex, sprite);
            return sprite;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;

            foreach (var entry in arrows.Values) DestroyPair(entry);
            arrows.Clear();
            DestroyPair(diamondIconFrame);
            diamondIconFrame = default;
            DestroyPair(softShadow);
            softShadow = default;
            DestroyPair(solidWhite);
            solidWhite = default;
        }

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(OffscreenMarkerSprites));
        }

        private static void DestroyPair((Texture2D texture, Sprite sprite) pair)
        {
            if (pair.sprite) DestroyUnityObject(pair.sprite);
            if (pair.texture) DestroyUnityObject(pair.texture);
        }

        private static void DestroyUnityObject(UnityEngine.Object obj)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        private static (Texture2D, Sprite) BuildSweptWingArrow(OffscreenMarkerPreset preset, OffscreenArrowVariant variant, int resolution)
        {
            var tex = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false)
            {
                name = $"ZE_OffscreenArrow_{preset}_{variant}",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };

            var pixels = new Color32[resolution * resolution];
            float feather = 2.2f / resolution;
            float outlineWidth = preset == OffscreenMarkerPreset.CleanMinimal ? 0.062f : 0.068f;

            for (int y = 0; y < resolution; y++)
            for (int x = 0; x < resolution; x++)
            {
                var p = new Vector2((x + 0.5f) / resolution * 2f - 1f, (y + 0.5f) / resolution * 2f - 1f);

                float dMain;
                float dAccent = 10f;
                switch (variant)
                {
                    case OffscreenArrowVariant.DoubleWingAlert:
                        // Sleek swept twin-wing double-chevron (>>) matching the exact bevel geometry of the primary wing.
                        dMain = SdSymmetricPoly4(
                            p,
                            new Vector2(0.78f, 0f),
                            new Vector2(-0.02f, 0.65f),
                            new Vector2(-0.24f, 0.52f),
                            new Vector2(0.22f, 0f));
                        dAccent = SdSymmetricPoly4(
                            p,
                            new Vector2(0.02f, 0f),
                            new Vector2(-0.52f, 0.48f),
                            new Vector2(-0.69f, 0.36f),
                            new Vector2(-0.29f, 0f));
                        break;

                    case OffscreenArrowVariant.SingleWing:
                        // Pure sculpted swept swallowtail wing (clean silhouette beside framed icon tray & CleanMinimal).
                        dMain = SdSymmetricPoly4(
                            p,
                            new Vector2(0.78f, 0f),
                            new Vector2(-0.18f, 0.63f),
                            new Vector2(-0.42f, 0.47f),
                            new Vector2(-0.04f, 0f));
                        break;

                    case OffscreenArrowVariant.SingleWingWithPip:
                    default:
                        dMain = SdSymmetricPoly4(
                            p,
                            new Vector2(0.78f, 0f),
                            new Vector2(-0.20f, 0.64f),
                            new Vector2(-0.44f, 0.48f),
                            new Vector2(-0.04f, 0f));
                        if (preset == OffscreenMarkerPreset.SciFiTactical)
                            dAccent = Mathf.Abs(p.x + 0.45f) * 0.94f + Mathf.Abs(p.y) * 1.28f - 0.16f;
                        break;
                }

                float dShape = Mathf.Min(dMain, dAccent);
                float outerCoverage = SmoothCoverage(dShape - outlineWidth, feather);
                if (outerCoverage <= 0.001f)
                {
                    pixels[y * resolution + x] = new Color32(0, 0, 0, 0);
                    continue;
                }

                float fillCoverage = SmoothCoverage(dShape, feather);

                // Sculpted metallic bevel with luminous nose spine & crisp dark contrast border.
                float wingShade = p.y >= 0f ? 0.98f : 0.86f;
                float centerRidge = 1f - SmoothStep(0.0f, 0.13f, Mathf.Abs(p.y));
                float noseHighlight = SmoothStep(-0.10f, 0.68f, p.x);
                float edgeBevel = 1f - SmoothStep(0.0f, 0.075f, Mathf.Abs(dShape + 0.028f));
                float accentBoost = dAccent < dMain ? 0.95f : 1.0f;

                float bodyLum = Mathf.Clamp01((wingShade + centerRidge * 0.11f * noseHighlight + edgeBevel * 0.11f) * accentBoost);
                const float outlineR = 0.04f;
                const float outlineG = 0.055f;
                const float outlineB = 0.085f;

                float r = Mathf.Lerp(outlineR, bodyLum, fillCoverage);
                float g = Mathf.Lerp(outlineG, bodyLum, fillCoverage);
                float b = Mathf.Lerp(outlineB, bodyLum, fillCoverage);
                float a = Mathf.Lerp(0.94f, 1.0f, fillCoverage) * outerCoverage;

                pixels[y * resolution + x] = ToColor32(r, g, b, a);
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            var sprite = Sprite.Create(tex, new Rect(0, 0, resolution, resolution), new Vector2(0.5f, 0.5f), resolution);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return (tex, sprite);
        }

        private static (Texture2D, Sprite) BuildSciFiDiamondFrame(int resolution)
        {
            var tex = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false)
            {
                name = "ZE_OffscreenFrame_SciFiDiamond",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };

            var pixels = new Color32[resolution * resolution];
            float feather = 2.2f / resolution;

            for (int y = 0; y < resolution; y++)
            for (int x = 0; x < resolution; x++)
            {
                var p = new Vector2((x + 0.5f) / resolution * 2f - 1f, (y + 0.5f) / resolution * 2f - 1f);
                var q = new Vector2(Mathf.Abs(p.x), Mathf.Abs(p.y));
                pixels[y * resolution + x] = EvaluateSciFiDiamondTray(p, q, feather);
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            var sprite = Sprite.Create(tex, new Rect(0, 0, resolution, resolution), new Vector2(0.5f, 0.5f), resolution);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return (tex, sprite);
        }

        private static Color32 EvaluateSciFiDiamondTray(Vector2 p, Vector2 q, float feather)
        {
            float dDiamond = (q.x + q.y) * 0.70710678f - 0.58f;
            float dCut = Mathf.Max(q.x, q.y) - 0.76f;
            float dBase = Mathf.Max(dDiamond, dCut);

            float horizArm = SdBox(q - new Vector2(0.72f, 0.855f), new Vector2(0.16f, 0.026f));
            float vertArm = SdBox(q - new Vector2(0.855f, 0.72f), new Vector2(0.026f, 0.16f));
            float dBracket = Mathf.Min(horizArm, vertArm);

            float bracketOutline = SmoothCoverage(dBracket - 0.028f, feather);
            float bracketFill = SmoothCoverage(dBracket, feather);

            float diamondOuter = SmoothCoverage(dBase - 0.040f, feather);
            float diamondInside = SmoothCoverage(dBase, feather);

            float totalMask = Mathf.Max(diamondOuter, bracketOutline);
            if (totalMask <= 0.001f)
                return new Color32(0, 0, 0, 0);

            float rimMask = SmoothStep(-0.064f, -0.018f, dBase) * diamondInside;
            float innerHairline = (1f - SmoothStep(0.006f, 0.022f, Mathf.Abs(dBase + 0.132f))) * diamondInside * 0.32f;
            float dirLight = Mathf.Clamp01(0.68f + (-p.x * 0.32f + p.y * 0.48f) * 0.42f);
            float topSheen = Mathf.Exp(-Mathf.Pow((p.y - 0.24f + p.x * 0.2f) * 3.8f, 2f)) * diamondInside * 0.07f;

            float wellLum = 0.092f + topSheen;
            float r = wellLum * 0.76f;
            float g = wellLum * 0.92f;
            float b = wellLum * 1.18f;
            float a = 0.82f * diamondInside;

            float borderOnly = Mathf.Clamp01(diamondOuter - diamondInside);
            r = Mathf.Lerp(r, 0.03f, borderOnly);
            g = Mathf.Lerp(g, 0.045f, borderOnly);
            b = Mathf.Lerp(b, 0.075f, borderOnly);
            a = Mathf.Max(a, borderOnly * 0.90f);

            float rimStrength = Mathf.Clamp01(rimMask + innerHairline);
            float rimLum = Mathf.Clamp01(0.85f * dirLight + 0.22f);
            r = Mathf.Lerp(r, rimLum, rimStrength);
            g = Mathf.Lerp(g, rimLum, rimStrength);
            b = Mathf.Lerp(b, rimLum, rimStrength);
            a = Mathf.Max(a, rimStrength * 0.98f);

            if (bracketOutline > 0.001f)
            {
                float brLum = Mathf.Clamp01(0.92f * dirLight + 0.14f);
                float brR = Mathf.Lerp(0.03f, brLum, bracketFill);
                float brG = Mathf.Lerp(0.045f, brLum, bracketFill);
                float brB = Mathf.Lerp(0.07f, brLum, bracketFill);
                float brA = Mathf.Lerp(0.86f, 0.98f, bracketFill) * bracketOutline;

                r = Mathf.Lerp(r, brR, bracketOutline);
                g = Mathf.Lerp(g, brG, bracketOutline);
                b = Mathf.Lerp(b, brB, bracketOutline);
                a = Mathf.Max(a, brA);
            }

            return ToColor32(r, g, b, a);
        }

        private static (Texture2D, Sprite) BuildSoftShadow(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "ZE_OffscreenSoftShadow",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                var p = new Vector2((x + 0.5f) / size * 2f - 1f, (y + 0.5f) / size * 2f - 1f);
                float r2 = p.sqrMagnitude;
                float a = r2 >= 1f ? 0f : Mathf.Exp(-3.4f * r2) * (1f - r2);
                pixels[y * size + x] = ToColor32(1f, 1f, 1f, a);
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            var sprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return (tex, sprite);
        }

        private static float SdSymmetricPoly4(Vector2 p, Vector2 tip, Vector2 wingOuter, Vector2 wingRear, Vector2 notch)
        {
            var rearBot = new Vector2(wingRear.x, -wingRear.y);
            var outerBot = new Vector2(wingOuter.x, -wingOuter.y);
            float d = Vector2.Dot(p - tip, p - tip);
            float s = 1f;
            SdPolyEdge(p, tip, wingOuter, ref d, ref s);
            SdPolyEdge(p, wingOuter, wingRear, ref d, ref s);
            SdPolyEdge(p, wingRear, notch, ref d, ref s);
            SdPolyEdge(p, notch, rearBot, ref d, ref s);
            SdPolyEdge(p, rearBot, outerBot, ref d, ref s);
            SdPolyEdge(p, outerBot, tip, ref d, ref s);
            return s * Mathf.Sqrt(Mathf.Max(0f, d));
        }

        private static void SdPolyEdge(Vector2 p, Vector2 a, Vector2 b, ref float minSqrDist, ref float sign)
        {
            Vector2 e = b - a;
            Vector2 w = p - a;
            Vector2 proj = w - e * Mathf.Clamp01(Vector2.Dot(w, e) / Mathf.Max(1e-6f, Vector2.Dot(e, e)));
            minSqrDist = Mathf.Min(minSqrDist, Vector2.Dot(proj, proj));

            bool c0 = p.y >= a.y;
            bool c1 = p.y < b.y;
            bool c2 = e.x * w.y > e.y * w.x;
            if ((c0 && c1 && c2) || (!c0 && !c1 && !c2))
                sign = -sign;
        }

        private static float SdBox(Vector2 p, Vector2 halfExtents)
        {
            Vector2 q = new Vector2(Mathf.Abs(p.x), Mathf.Abs(p.y)) - halfExtents;
            float outside = new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude;
            float inside = Mathf.Min(Mathf.Max(q.x, q.y), 0f);
            return outside + inside;
        }

        private static float SmoothCoverage(float signedDistance, float feather)
            => Mathf.Clamp01(0.5f - signedDistance / Mathf.Max(1e-5f, 2f * feather));

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-5f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Color32 ToColor32(float r, float g, float b, float a)
        {
            return new Color32(
                (byte)Mathf.RoundToInt(Mathf.Clamp01(r) * 255f),
                (byte)Mathf.RoundToInt(Mathf.Clamp01(g) * 255f),
                (byte)Mathf.RoundToInt(Mathf.Clamp01(b) * 255f),
                (byte)Mathf.RoundToInt(Mathf.Clamp01(a) * 255f));
        }
    }
}
