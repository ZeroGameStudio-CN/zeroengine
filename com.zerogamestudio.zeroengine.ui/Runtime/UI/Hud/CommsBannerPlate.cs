using System;
using TMPro;
using UnityEngine;
using UnityEngine.U2D;
using UnityEngine.UI;

namespace ZeroEngine.UI.Hud
{
    /// <summary>
    /// Procedural plate, layout measurement, and unified pixel-art portrait framing for live-radio comms banners.
    /// Zero Pixel Crushers or game-specific dependencies.
    /// </summary>
    public sealed class CommsBannerPlate : IDisposable
    {
        public const float DefaultDesktopMaxWidth = 864f;
        public const float DefaultMobileMaxWidth = 884f;
        private const float DefaultDesktopTextOnlyMaxWidth = 920f;
        private const float NameTracking = 2.6f;

        private readonly EditorialHudTheme theme;
        private readonly Action<UnityEngine.Object> releaseOwned;
        private readonly RectTransform chrome;
        private readonly RectTransform nameRect;
        private readonly Image plateImage;
        private readonly TMP_Text nameLabel;
        private readonly Material plateMat;
        private readonly RectMask2D portraitMask;
        private Material diamondMat;
        private Material previousMaterial;
        private Image clippedPortrait;

        private readonly Transform originalNameParent;
        private readonly int originalNameSibling;
        private readonly float originalNameFontSize;
        private readonly float originalNameSpacing;
        private readonly bool originalNameAutoSize;
        private readonly bool originalMaskEnabled;
        private readonly TextAlignmentOptions originalNameAlignment;
        private readonly TextWrappingModes originalNameWrapping;
        private readonly TextOverflowModes originalNameOverflow;
        private readonly Vector2Int originalMaskSoftness;

        private TMP_Text body;
        private float originalBodySpacing;
        private TextWrappingModes originalBodyWrapping;
        private Color actorAccent;
        private bool hasCachedLayout;
        private bool cachedHasPortrait;
        private bool cachedMobile;
        private bool disposed;
        private string cachedBody;
        private string cachedName;
        private float cachedMaxWidth;
        private TMP_FontAsset cachedFont;
        private LayoutMetrics cachedLayout;

        public bool IsReady => plateImage != null && plateMat != null;

        public CommsBannerPlate(
            RectTransform chrome,
            RectTransform mask,
            Image portrait,
            RectTransform nameRect,
            TMP_Text nameLabel,
            Shader hudShader = null,
            EditorialHudTheme hudTheme = null,
            Action<UnityEngine.Object> releaseOwned = null)
        {
            theme = hudTheme ?? EditorialHudTheme.CreateDefault();
            actorAccent = theme.CommsNameIvory;
            this.chrome = chrome;
            this.nameRect = nameRect;
            this.nameLabel = nameLabel;
            this.releaseOwned = releaseOwned ?? DefaultRelease;

            originalNameParent = nameRect ? nameRect.parent : null;
            originalNameSibling = nameRect ? nameRect.GetSiblingIndex() : 0;
            originalNameFontSize = nameLabel ? nameLabel.fontSize : 24f;
            originalNameAutoSize = nameLabel && nameLabel.enableAutoSizing;
            originalNameAlignment = nameLabel ? nameLabel.alignment : TextAlignmentOptions.Left;
            originalNameSpacing = nameLabel ? nameLabel.characterSpacing : 0f;
            originalNameWrapping = nameLabel ? nameLabel.textWrappingMode : TextWrappingModes.Normal;
            originalNameOverflow = nameLabel ? nameLabel.overflowMode : TextOverflowModes.Overflow;

            var shader = hudShader ? hudShader : EditorialHudShader.Load();
            if (!chrome || !mask || !portrait || !shader || !shader.isSupported) return;

            plateImage = new GameObject("EditorialCommsPlate", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            plateImage.gameObject.layer = chrome.gameObject.layer;
            plateImage.transform.SetParent(chrome, false);
            plateImage.raycastTarget = false;
            var rect = plateImage.rectTransform;
            rect.SetAsFirstSibling();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            plateMat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            plateMat.SetFloat(EditorialHudShader.PropMode, EditorialHudShader.ModeHudPlate);
            plateMat.SetColor(EditorialHudShader.PropColorA, theme.CommsRibbonInk);
            plateImage.material = plateMat;

            portraitMask = mask.GetComponent<RectMask2D>();
            if (portraitMask)
            {
                originalMaskEnabled = portraitMask.enabled;
                originalMaskSoftness = portraitMask.softness;
                portraitMask.enabled = true;
                portraitMask.softness = Vector2Int.zero;
            }
        }

        public static Rect MeasureSpritePixels(Sprite sprite)
        {
            if (!sprite) return new Rect(0f, 0f, 1f, 1f);
            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = -min;
            var vertices = sprite.GetVertexAttribute<Vector3>(UnityEngine.Rendering.VertexAttribute.Position);
            Vector2 pivot = sprite.pivot;
            float ppu = sprite.pixelsPerUnit;
            for (int i = 0; i < vertices.Length; i++)
            {
                var pixel = (Vector2)vertices[i] * ppu + pivot;
                min = Vector2.Min(min, pixel);
                max = Vector2.Max(max, pixel);
            }
            return max.x > min.x && max.y > min.y
                ? Rect.MinMaxRect(min.x, min.y, max.x, max.y)
                : new Rect(Vector2.zero, sprite.rect.size);
        }

        public static bool IsCutoutPortrait(Sprite sprite, Rect pixelBounds)
        {
            if (!sprite || sprite.rect.width <= 1f || sprite.rect.height <= 1f) return false;
            if (pixelBounds.width < sprite.rect.width * .94f || pixelBounds.height < sprite.rect.height * .94f) return true;

            var vertices = sprite.GetVertexAttribute<Vector3>(UnityEngine.Rendering.VertexAttribute.Position);
            var indices = sprite.GetIndices();
            float doubleArea = 0f;
            for (int i = 2; i < indices.Length; i += 3)
            {
                var a = vertices[indices[i - 2]];
                Vector3 b = vertices[indices[i - 1]] - a, c = vertices[indices[i]] - a;
                doubleArea += Mathf.Abs(b.x * c.y - b.y * c.x);
            }
            if (doubleArea <= 0f) return false;
            float ppu = sprite.pixelsPerUnit;
            if (doubleArea * ppu * ppu < 2f * .88f * pixelBounds.width * pixelBounds.height) return true;

            Vector2 center = pixelBounds.center - sprite.pivot;
            Vector2 corner = pixelBounds.size * .49f;
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector2 p = (Vector2)vertices[i] * ppu - center;
                if (Mathf.Abs(p.x) >= corner.x && Mathf.Abs(p.y) >= corner.y) return false;
            }
            return true;
        }

        public static float ResolvePortraitBreakoutTop(bool hasPortrait, bool mobile) =>
            hasPortrait ? (mobile ? 14f : 16f) : 0f;

        public static float ResolveBodyFontSize(bool mobile) => mobile ? 24f : 27f;
        public static float ResolveNameFontSize(bool mobile) => mobile ? 20f : 22f;
        public static float ResolveBodyCharacterSpacing() => 1.2f;

        public void ConfigureBody(TMP_Text label, bool mobile)
        {
            if (!label) return;
            if (!body)
            {
                body = label;
                originalBodySpacing = label.characterSpacing;
                originalBodyWrapping = label.textWrappingMode;
            }
            label.enableAutoSizing = false;
            label.fontSize = ResolveBodyFontSize(mobile);
            label.characterSpacing = ResolveBodyCharacterSpacing();
            label.textWrappingMode = TextWrappingModes.Normal;
            label.color = theme.InkIvory;
        }

        public void SetActorAccent(Color accent) =>
            actorAccent = accent.a > 0.001f ? accent : (Color)theme.CommsNameIvory;

        public static void ResolveActorPalette(Color rawAccent, out Color accentColor, out Color nameColor, out float washAlpha)
        {
            Color ivory = new Color32(250, 248, 244, 255);
            float ar = Mathf.Clamp01(rawAccent.r), ag = Mathf.Clamp01(rawAccent.g), ab = Mathf.Clamp01(rawAccent.b);
            accentColor = new Color(ivory.r * (0.06f + 0.94f * ar), ivory.g * (0.06f + 0.94f * ag), ivory.b * (0.06f + 0.94f * ab), 1f);
            float luma = 0.2126f * ar + 0.7152f * ag + 0.0722f * ab;
            nameColor = Color.Lerp(accentColor, ivory, Mathf.Max(0.28f, 0.70f - luma));
            nameColor.a = 1f;
            washAlpha = Mathf.Clamp(0.32f - 0.22f * luma, 0.10f, 0.26f);
        }

        public readonly struct LayoutMetrics
        {
            public readonly Vector2 CardSize;
            public readonly float AvatarWidth;
            public readonly float AvatarHeight;
            public readonly float TextX;
            public readonly float TextY;
            public readonly float TextWidth;
            public readonly float BodyHeight;
            public readonly float NameWidth;
            public readonly bool SingleLine;
            public readonly bool CompactNoPortrait;

            public LayoutMetrics(Vector2 size, Vector2 avatar, Rect text, float nameWidth, bool single, bool compact)
            {
                CardSize = size;
                AvatarWidth = avatar.x;
                AvatarHeight = avatar.y;
                TextX = text.x;
                TextY = text.y;
                TextWidth = text.width;
                BodyHeight = text.height;
                NameWidth = nameWidth;
                SingleLine = single;
                CompactNoPortrait = compact;
            }
        }

        public LayoutMetrics MeasureLayout(TMP_Text bodyLabel, bool hasPortrait, bool mobile, float maxAllowedWidth)
        {
            if (nameLabel) ConfigureName(mobile);
            string message = bodyLabel ? bodyLabel.text ?? string.Empty : string.Empty;
            string speaker = nameLabel ? nameLabel.text ?? string.Empty : string.Empty;
            float desktopCap = theme != null ? theme.CommsDesktopMaxWidth : DefaultDesktopMaxWidth;
            float mobileCap = theme != null ? theme.CommsMobileMaxWidth : DefaultMobileMaxWidth;
            float textOnlyCap = theme != null ? theme.CommsDesktopTextOnlyMaxWidth : DefaultDesktopTextOnlyMaxWidth;
            float limit = Mathf.Min(maxAllowedWidth, mobile ? mobileCap : hasPortrait ? desktopCap : textOnlyCap);
            var font = bodyLabel ? bodyLabel.font : null;

            if (hasCachedLayout && cachedHasPortrait == hasPortrait && cachedMobile == mobile
                && Mathf.Approximately(cachedMaxWidth, limit) && cachedFont == font
                && cachedBody == message && cachedName == speaker)
                return cachedLayout;

            float nameWidth = speaker.Length == 0 || !nameLabel ? 0f : Even(nameLabel.GetPreferredValues(speaker).x + 4f);
            Vector2 avatar = hasPortrait ? new Vector2(mobile ? 134f : 150f, mobile ? 96f : 106f) : Vector2.zero;
            float start = hasPortrait ? avatar.x + 16f : 26f;
            float end = mobile ? 46f : 54f;
            Vector2 natural = bodyLabel ? bodyLabel.GetPreferredValues(message) : Vector2.zero;
            bool single = !message.Contains('\n') && start + natural.x + 6f + end <= limit;
            bool compact = !hasPortrait && single && start + nameWidth + 30f + natural.x + 6f + end <= limit;
            float x = compact ? start + nameWidth + 30f : start;
            float available = Mathf.Max(1f, limit - x - end);
            Vector2 measured = single || !bodyLabel ? natural : bodyLabel.GetPreferredValues(message, available, Mathf.Infinity);

            // Centre-pivoted card: lock width when a portrait is present so short/long lines never shift the aperture.
            float minWidth = compact ? 140f : Mathf.Max(mobile ? 166f : 186f, nameWidth + 110f);
            float width = hasPortrait || !single ? available : Mathf.Min(available, Mathf.Max(minWidth, Even(measured.x + 6f)));
            float bodyHeight = Even(Mathf.Max(ResolveBodyFontSize(mobile) * 1.35f, measured.y + 4f));
            float top = compact ? 0f : mobile ? 40f : 44f;
            float height = Even(Mathf.Max(avatar.y, top + bodyHeight + (compact ? 22f : 16f)));
            if (compact) top = (height - bodyHeight) * 0.5f;
            else if (single) top = Mathf.Round((height + top - bodyHeight - 10f) * 0.5f);

            hasCachedLayout = true;
            cachedHasPortrait = hasPortrait;
            cachedMobile = mobile;
            cachedMaxWidth = limit;
            cachedBody = message;
            cachedName = speaker;
            cachedFont = font;
            return cachedLayout = new LayoutMetrics(
                new Vector2(hasPortrait ? limit : x + width + end, height),
                avatar,
                new Rect(x, top, width, bodyHeight),
                nameWidth,
                single,
                compact);
        }

        public void Arrange(in LayoutMetrics m, float elapsed, float entryEase, float exitProgress, float transmission, bool mobile, float topPad)
        {
            if (disposed || !IsReady) return;
            ResolveActorPalette(actorAccent, out Color accent, out Color nameCol, out float wash);
            float axis = m.CompactNoPortrait ? 0f : mobile ? 22f : 24f;
            float nameX = m.CompactNoPortrait ? 26f : m.TextX;
            if (nameRect && nameLabel)
            {
                if (nameRect.parent != chrome) nameRect.SetParent(chrome, false);
                nameLabel.color = nameCol;
                float mid = m.CompactNoPortrait ? m.CardSize.y * 0.5f : axis;
                LocalTopLeft(nameRect, new Vector2(nameX, 16f - mid), new Vector2(m.NameWidth + 8f, 32f));
            }

            var plate = plateImage.rectTransform;
            if (!Mathf.Approximately(plate.offsetMax.y, topPad)) plate.offsetMax = new Vector2(0f, topPad);
            plateMat.SetVector(EditorialHudShader.PropSize, new Vector4(m.CardSize.x, m.CardSize.y + topPad, topPad, 4f));
            plateMat.SetColor(EditorialHudShader.PropAccentTop, accent);
            plateMat.SetColor(EditorialHudShader.PropAccentBottom, new Color(nameCol.r, nameCol.g, nameCol.b, wash));
            plateMat.SetVector(EditorialHudShader.PropEdgeParams, new Vector4(m.AvatarWidth, m.AvatarHeight, nameX + m.NameWidth, axis));
            plateMat.SetVector(EditorialHudShader.PropSignalParams, new Vector4(elapsed, transmission, entryEase, exitProgress));
        }

        public void ApplyPortraitFraming(
            RectTransform maskRect,
            Image targetPortrait,
            Sprite sprite,
            Rect pixelBounds,
            in LayoutMetrics m,
            bool cutout,
            float topPad,
            float unitsPerPixel)
        {
            if (disposed || !maskRect || !targetPortrait || !sprite || m.AvatarWidth <= 1f) return;
            float boxW = m.AvatarWidth;
            float boxH = m.AvatarHeight + topPad - (cutout ? 4f : 0f);
            unitsPerPixel = Mathf.Clamp(unitsPerPixel, .001f, boxH * .1f);

            maskRect.anchorMin = maskRect.anchorMax = new Vector2(0f, 1f);
            maskRect.pivot = new Vector2(0f, 1f);
            var targetScale = chrome.lossyScale;
            var parentScale = maskRect.parent ? maskRect.parent.lossyScale : Vector3.one;
            maskRect.localScale = new Vector3(
                parentScale.x != 0f ? targetScale.x / parentScale.x : 1f,
                parentScale.y != 0f ? targetScale.y / parentScale.y : 1f,
                1f);
            maskRect.sizeDelta = new Vector2(boxW, boxH);
            maskRect.position = chrome.TransformPoint(new Vector3(chrome.rect.xMin, chrome.rect.yMax + topPad, 0f));

            var rect = targetPortrait.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            rect.localScale = Vector3.one;
            float w = Mathf.Max(1f, pixelBounds.width);
            float h = Mathf.Max(1f, pixelBounds.height);
            float fit;
            Vector2 offset;
            if (cutout)
            {
                RestorePortrait();
                fit = Mathf.Min(1.04f * boxW / sprite.rect.height, (boxW - 3f * unitsPerPixel) / w);
                float dx = (sprite.rect.width * .5f - pixelBounds.center.x) * fit;
                float slack = (boxW - w * fit) * .5f - unitsPerPixel;
                dx = Mathf.Clamp(0f, dx - slack, dx + slack);
                float crop = Mathf.Max(0f, h * fit + 2.5f * unitsPerPixel - boxH);
                offset = new Vector2(
                    Mathf.Round(dx / unitsPerPixel) * unitsPerPixel,
                    (sprite.rect.height * .5f - pixelBounds.yMin) * fit - boxH * .5f - crop);
            }
            else
            {
                float radius = boxW * .5f - 3.5f;
                float slope = radius / (boxH * .5f - 4.5f);
                float inner = radius - 5.3f * Mathf.Sqrt(1f + slope * slope);
                float focus = w < .85f * h ? .76f : .54f;
                fit = Mathf.Max(2f * (inner + unitsPerPixel) / w, (inner / slope + unitsPerPixel) / ((1f - focus) * h));
                offset = (sprite.rect.size * .5f - new Vector2(pixelBounds.center.x, pixelBounds.yMin + h * focus)) * fit;
                ClipPortrait(targetPortrait, sprite, fit, offset, inner, slope);
            }
            rect.sizeDelta = sprite.rect.size * fit;
            rect.anchoredPosition = offset;
        }

        private void ClipPortrait(Image image, Sprite sprite, float fit, Vector2 offset, float radius, float slope)
        {
            if (!plateMat) return;
            if (!diamondMat)
            {
                diamondMat = new Material(plateMat.shader) { hideFlags = HideFlags.HideAndDontSave };
                diamondMat.SetFloat(EditorialHudShader.PropMode, EditorialHudShader.ModePortraitDiamondClip);
            }
            if (image.material != diamondMat)
            {
                RestorePortrait();
                clippedPortrait = image;
                previousMaterial = image.material;
                image.material = diamondMat;
            }
            Vector4 pad = UnityEngine.Sprites.DataUtility.GetPadding(sprite);
            Vector2 size = (sprite.rect.size - new Vector2(pad.x + pad.z, pad.y + pad.w)) * fit;
            offset += new Vector2(pad.x - pad.z, pad.y - pad.w) * (.5f * fit);
            var rendered = image.materialForRendering;
            void Set(int id, Vector4 value)
            {
                diamondMat.SetVector(id, value);
                if (rendered && rendered != diamondMat && rendered.shader == diamondMat.shader)
                    rendered.SetVector(id, value);
            }
            Set(EditorialHudShader.PropSize, new Vector4(size.x, size.y, offset.x, offset.y));
            Set(EditorialHudShader.PropEdgeParams, new Vector4(radius, slope, 0f, 0f));
            Set(EditorialHudShader.PropUvRect, UnityEngine.Sprites.DataUtility.GetOuterUV(sprite));
        }

        public void RestorePortrait()
        {
            if (clippedPortrait && clippedPortrait.material == diamondMat)
                clippedPortrait.material = previousMaterial;
            clippedPortrait = null;
            previousMaterial = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (nameRect && originalNameParent)
            {
                nameRect.SetParent(originalNameParent, false);
                nameRect.SetSiblingIndex(originalNameSibling);
            }
            if (body)
            {
                body.characterSpacing = originalBodySpacing;
                body.textWrappingMode = originalBodyWrapping;
            }
            if (nameLabel)
            {
                nameLabel.fontSize = originalNameFontSize;
                nameLabel.enableAutoSizing = originalNameAutoSize;
                nameLabel.alignment = originalNameAlignment;
                nameLabel.characterSpacing = originalNameSpacing;
                nameLabel.textWrappingMode = originalNameWrapping;
                nameLabel.overflowMode = originalNameOverflow;
            }
            if (portraitMask)
            {
                portraitMask.enabled = originalMaskEnabled;
                portraitMask.softness = originalMaskSoftness;
            }
            RestorePortrait();
            if (diamondMat) releaseOwned?.Invoke(diamondMat);
            if (plateMat) releaseOwned?.Invoke(plateMat);
            if (plateImage && plateImage.gameObject) releaseOwned?.Invoke(plateImage.gameObject);
        }

        private static float Even(float pixels) => 2f * Mathf.Ceil(pixels * 0.5f);

        private static void DefaultRelease(UnityEngine.Object obj)
        {
            if (!obj) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        private void ConfigureName(bool mobile)
        {
            nameLabel.enableAutoSizing = false;
            nameLabel.fontSize = ResolveNameFontSize(mobile);
            nameLabel.fontStyle = FontStyles.Bold;
            nameLabel.alignment = TextAlignmentOptions.MidlineLeft;
            nameLabel.characterSpacing = NameTracking;
            nameLabel.textWrappingMode = TextWrappingModes.NoWrap;
            nameLabel.overflowMode = TextOverflowModes.Overflow;
        }

        private static void LocalTopLeft(RectTransform r, Vector2 pos, Vector2 size)
        {
            r.anchorMin = r.anchorMax = new Vector2(0f, 1f);
            r.pivot = new Vector2(0f, 1f);
            r.localScale = Vector3.one;
            r.anchoredPosition = pos;
            r.sizeDelta = size;
        }
    }
}
