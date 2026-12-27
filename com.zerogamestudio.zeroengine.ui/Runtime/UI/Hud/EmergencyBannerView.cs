using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Hud
{
    /// <summary>
    /// Parameterized configuration for the multi-stage EVA-inspired emergency warning banner.
    /// Zero game-specific strings or external dependencies.
    /// </summary>
    public sealed class EmergencyBannerOptions
    {
        public string Title = "WARNING";
        public string Classification = "PATTERN: RED";
        public string WingCaption = "EMERGENCY";
        public string[] TelemetryRegisters =
        {
            "SIG 0x17  //  BREACH",
            "SIG 0x1B  //  BREACH",
            "SIG 0x27  //  BREACH",
            "SIG 0x2F  //  BREACH"
        };

        public Color BackgroundInk = new Color32(6, 7, 11, 255);
        public Color PrimaryRed = new Color32(217, 30, 54, 255);
        public Color HighlightRed = new Color32(255, 46, 59, 255);
        public Color AccentAmber = new Color32(255, 152, 36, 255);
        public Color InkIvory = new Color32(248, 246, 242, 255);
        public Color TitleOutline = new Color(0.48f, 0.01f, 0.04f, 1f);

        public Action<TMP_Text> ApplyFont;

        public static EmergencyBannerOptions CreateDefault(string title, Action<TMP_Text> applyFont = null) =>
            new EmergencyBannerOptions { Title = title ?? string.Empty, ApplyFont = applyFont };
    }

    /// <summary>
    /// Multi-stage NERV-style emergency warning banner (horizon crimson laser slash, opposing hazard rails,
    /// radial hex ignition, inward lock brackets, undistorted title punch + chromatic slice echoes,
    /// alternating wing badges, and reverse rail clamp + CRT horizon flash-pinch exit).
    /// Driven deterministically by normalized progress [0..1] via Advance(float).
    /// </summary>
    public sealed class EmergencyBannerView : IDisposable
    {
        private readonly EmergencyBannerOptions options;
        private readonly string[] registers;
        private readonly RectTransform root;
        private readonly RectTransform panel;
        private readonly CanvasGroup group;
        private readonly CanvasGroup panelGroup;
        private readonly TextMeshProUGUI title;
        private readonly Material titleMaterial;
        private readonly Material bannerMaterial;
        private readonly RectTransform[] echoText = new RectTransform[2];
        private readonly CanvasGroup[] echoGroups = new CanvasGroup[2];
        private readonly TextMeshProUGUI pattern;
        private readonly TextMeshProUGUI registerText;
        private readonly TextMeshProUGUI port;
        private readonly TextMeshProUGUI starboard;
        private readonly CanvasGroup patternGate;
        private readonly CanvasGroup registerGate;
        private readonly CanvasGroup portGate;
        private readonly CanvasGroup starboardGate;

        private Vector2 canvasSize;
        private Vector4 bannerEdges;
        private float titleWidth;
        private float layoutUnit;
        private float halfLock;
        private int registerIndex;
        private bool disposed;

        public bool IsVisible => !disposed && root && root.gameObject.activeSelf && group.alpha > .01f;
        public RectTransform Root => root;
        public RectTransform Panel => panel;
        public TMP_Text TitleLabel => title;
        public float PortBadgeAlpha => portGate ? portGate.alpha : 0f;
        public float StarboardBadgeAlpha => starboardGate ? starboardGate.alpha : 0f;

        public EmergencyBannerView(Transform parentCanvas, EmergencyBannerOptions bannerOptions = null)
        {
            options = bannerOptions ?? new EmergencyBannerOptions();
            registers = options.TelemetryRegisters != null && options.TelemetryRegisters.Length > 0
                ? options.TelemetryRegisters
                : new[] { "SIG 0x17  //  BREACH" };

            root = CreateRect("EmergencyBanner", parentCanvas, Vector2.zero, Vector2.one);
            group = root.gameObject.AddComponent<CanvasGroup>();
            group.interactable = group.blocksRaycasts = false;

            panel = CreateRect("WarningField", root, Vector2.zero, Vector2.one);
            panelGroup = panel.gameObject.AddComponent<CanvasGroup>();
            panelGroup.interactable = panelGroup.blocksRaycasts = false;

            var shader = EditorialHudShader.Load();
            if (shader && shader.isSupported)
            {
                bannerMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                bannerMaterial.SetFloat(EditorialHudShader.PropMode, EditorialHudShader.ModeEmergencyBanner);
                bannerMaterial.SetColor(EditorialHudShader.PropColorA, options.BackgroundInk);
                bannerMaterial.SetColor(EditorialHudShader.PropColorB, options.PrimaryRed);
                bannerMaterial.SetColor(EditorialHudShader.PropAccentTop, options.HighlightRed);
                bannerMaterial.SetColor(EditorialHudShader.PropAccentBottom, options.AccentAmber);
                bannerMaterial.SetColor(EditorialHudShader.PropBorderColor, options.InkIvory);
                CreateImage(root, Color.white).material = bannerMaterial;
            }
            else
            {
                CreateImage(panel, options.BackgroundInk);
            }

            title = CreateLabel("HeroTitle", panel, new Vector2(.14f, .14f), new Vector2(.86f, .86f), options.Title ?? string.Empty);
            title.enableVertexGradient = false;
            title.color = options.InkIvory;
            title.fontStyle = FontStyles.Bold;
            title.characterSpacing = 1.5f;
            title.alignment = TextAlignmentOptions.Center;
            title.fontSize = title.fontSizeMax = 140f;
            title.fontSizeMin = 30f;
            title.enableAutoSizing = true;
            title.richText = false;
            title.textWrappingMode = TextWrappingModes.NoWrap;
            title.overflowMode = TextOverflowModes.Truncate;
            options.ApplyFont?.Invoke(title);

            if (title.fontSharedMaterial && title.fontSharedMaterial.HasProperty("_FaceDilate"))
            {
                titleMaterial = new Material(title.fontSharedMaterial) { hideFlags = HideFlags.HideAndDontSave };
                titleMaterial.SetFloat("_FaceDilate", .10f);
                if (titleMaterial.HasProperty("_OutlineWidth")) titleMaterial.SetFloat("_OutlineWidth", .04f);
                if (titleMaterial.HasProperty("_OutlineColor")) titleMaterial.SetColor("_OutlineColor", options.TitleOutline);
                title.fontSharedMaterial = titleMaterial;
                title.UpdateMeshPadding();
            }

            var preferred = title.GetPreferredValues(title.text, Mathf.Infinity, Mathf.Infinity);
            titleWidth = preferred.x * Mathf.Min(1f, 116f / Mathf.Max(1f, preferred.y));

            panel.localScale = Vector3.one;
            Vector2 middle = new Vector2(.5f, .5f);
            CreateEcho(0, .53f, .60f, middle, middle, options.HighlightRed);
            CreateEcho(1, .39f, .44f, middle, middle, options.InkIvory);

            pattern = CreateCaption("Classification", options.Classification ?? string.Empty, options.AccentAmber, 12f);
            registerText = CreateCaption("TelemetryRegister", registers[0], options.HighlightRed, 6f);
            Color badgeInk = bannerMaterial ? options.BackgroundInk : options.HighlightRed;
            port = CreateCaption("PortBadge", options.WingCaption ?? string.Empty, badgeInk, 1f);
            starboard = CreateCaption("StarboardBadge", options.WingCaption ?? string.Empty, badgeInk, 1f);
            port.fontStyle = starboard.fontStyle = FontStyles.Bold | FontStyles.Italic;

            patternGate = pattern.gameObject.AddComponent<CanvasGroup>();
            registerGate = registerText.gameObject.AddComponent<CanvasGroup>();
            portGate = port.gameObject.AddComponent<CanvasGroup>();
            starboardGate = starboard.gameObject.AddComponent<CanvasGroup>();

            LayoutBanner();
            root.gameObject.SetActive(false);
        }

        public void Advance(float progress)
        {
            if (disposed || !root) return;
            bool visible = progress >= 0f && progress < 1f;
            if (root.gameObject.activeSelf != visible) root.gameObject.SetActive(visible);
            if (!visible) return;

            float t = Mathf.Clamp01(progress);
            LayoutBanner();

            float phase = Mathf.Repeat(t - .12f, .24f);
            float beat = t < .12f ? 1f - t / .12f
                : t < .84f ? Mathf.Max(Flash(phase, .04f), .72f * Flash(phase, .125f))
                : Mathf.InverseLerp(.89f, .96f, t);
            float lockShift = t < .11f || t >= .89f ? -1f : 84f * RemainingTravel(t - .11f, .105f);
            Vector2 left = AdvanceBadge(port, portGate, -1f, t - .155f, t >= .844f);
            Vector2 right = AdvanceBadge(starboard, starboardGate, 1f, t - .175f, t >= .858f);

            if (bannerMaterial)
            {
                bannerEdges.w = lockShift;
                bannerMaterial.SetVector(EditorialHudShader.PropEdgeParams, bannerEdges);
                bannerMaterial.SetVector(EditorialHudShader.PropSweepParams, new Vector4(left.x, right.x, left.y, right.y));
                bannerMaterial.SetVector(EditorialHudShader.PropSignalParams, new Vector4(t, beat, RailOpening(t, .045f), RailOpening(t, .055f)));
            }

            group.alpha = t > 0f ? 1f : 0f;
            panelGroup.alpha = t >= .12f && t < .89f ? 1f : 0f;
            patternGate.alpha = (t >= .15f && t < .168f) || (t >= .186f && t < .87f) ? 1f : 0f;
            registerGate.alpha = (t >= .17f && t < .188f) || (t >= .206f && t < .882f) ? 1f : 0f;

            float split = t >= .12f && t < .139f ? 14f : t >= .156f && t < .174f ? -9f : 0f;
            float room = (2f + Mathf.Max(0f, lockShift)) / Mathf.Max(1f, halfLock - 38f);
            float punch = 1f + Mathf.Min(room, .22f * RemainingTravel(t - .12f, .068f));
            var scale = new Vector3(punch, punch, 1f);
            title.rectTransform.localScale = scale;
            for (int i = 0; i < echoText.Length; i++)
            {
                echoText[i].localScale = scale;
                echoText[i].anchoredPosition = new Vector2((i == 0 ? split : -split) * layoutUnit, 0f);
                echoGroups[i].alpha = split == 0f ? 0f : 1f;
            }

            int index = t < .25f ? 0 : Mathf.FloorToInt(t * 12f) % registers.Length;
            if (index != registerIndex)
            {
                registerIndex = index;
                registerText.text = registers[index];
            }
        }

        /// <summary>
        /// Convenience helper that plays an emergency banner to completion over unscaled time and disposes automatically.
        /// </summary>
        public static IDisposable Play(Transform parentCanvas, EmergencyBannerOptions bannerOptions, float durationSeconds = 2.2f)
        {
            if (!parentCanvas) return null;
            var view = new EmergencyBannerView(parentCanvas, bannerOptions);
            var runner = view.root.gameObject.AddComponent<EmergencyBannerRunner>();
            runner.Begin(view, Mathf.Max(0.1f, durationSeconds));
            return runner;
        }

        private void LayoutBanner()
        {
            Vector2 size = root.rect.size;
            if (size == canvasSize || size.x <= 1f || size.y <= 1f) return;
            canvasSize = size;
            layoutUnit = size.y / 1080f;
            float unit = layoutUnit;
            float width = size.x / unit;
            float axis = Mathf.Lerp(.49f, .45f, Mathf.InverseLerp(1920f, 2400f, width));
            panel.anchorMin = new Vector2(0f, axis - .11f);
            panel.anchorMax = new Vector2(1f, axis + .11f);
            halfLock = Mathf.Min(width * .28f, Mathf.Clamp(titleWidth * .5f + 46f, 268f, 540f));
            float wing = width * .5f - halfLock;
            float center = halfLock + wing * .5f;
            float badge = Mathf.Clamp(wing * .5f - 78f, 56f, 182f);
            bannerEdges = new Vector4(center, badge, 118.8f, 0f);
            if (bannerMaterial) bannerMaterial.SetVector(EditorialHudShader.PropSize, new Vector4(width, 1080f, axis, halfLock));

            float heroWidth = halfLock * 2f - 76f;
            Place(title, 0f, 0f, heroWidth, 116f, 140f);
            for (int i = 0; i < echoText.Length; i++)
                Place(echoText[i].GetComponent<TextMeshProUGUI>(), 0f, 0f, heroWidth, 116f, 140f);
            Place(pattern, 0f, 76f, 300f, 28f, 23f);
            Place(registerText, 0f, -76f, 300f, 24f, 18f);
            Place(port, -center, 0f, badge * 2f - 56f, 48f, 43f);
            Place(starboard, center, 0f, badge * 2f - 56f, 48f, 43f);

            void Place(TextMeshProUGUI label, float x, float y, float w, float h, float sizeMax)
            {
                var rect = label.rectTransform;
                if (rect.parent == panel) rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
                rect.sizeDelta = new Vector2(Mathf.Max(1f, w), h) * unit;
                rect.anchoredPosition = new Vector2(x, y) * unit;
                label.fontSizeMin = 1f;
                label.fontSize = label.fontSizeMax = sizeMax * unit;
            }
        }

        private Vector2 AdvanceBadge(TextMeshProUGUI label, CanvasGroup gate, float side, float age, bool off)
        {
            float shift = 72f * RemainingTravel(age, .05f);
            bool blinkOff = (age >= .02f && age < .04f) || (age >= .06f && age < .08f);
            float state = off || age < 0f ? -1f : blinkOff ? 0f : 1f;
            gate.alpha = state > 0f ? 1f : 0f;
            label.rectTransform.anchoredPosition = new Vector2(side * (bannerEdges.x + shift) * layoutUnit, 0f);
            return new Vector2(shift, state);
        }

        private TextMeshProUGUI CreateCaption(string labelName, string value, Color color, float tracking)
        {
            var label = CreateLabel(labelName, panel, Vector2.zero, Vector2.one, value);
            label.font = title.font;
            label.richText = false;
            label.color = color;
            label.alignment = TextAlignmentOptions.Center;
            label.fontStyle = FontStyles.Bold;
            label.characterSpacing = tracking;
            label.enableAutoSizing = true;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Truncate;
            return label;
        }

        private void CreateEcho(int index, float low, float high, Vector2 min, Vector2 max, Color color)
        {
            var clip = CreateRect("SignalSlice", panel, new Vector2(0f, low), new Vector2(1f, high));
            clip.gameObject.AddComponent<RectMask2D>();
            echoGroups[index] = clip.gameObject.AddComponent<CanvasGroup>();
            var echo = CreateLabel("TitleSignalEcho", clip,
                new Vector2(min.x, (min.y - low) / (high - low)),
                new Vector2(max.x, (max.y - low) / (high - low)),
                title.text);
            echo.font = title.font;
            echo.fontSharedMaterial = title.fontSharedMaterial;
            echo.richText = title.richText;
            echo.fontStyle = title.fontStyle;
            echo.characterSpacing = title.characterSpacing;
            echo.alignment = title.alignment;
            echo.color = color;
            echo.enableAutoSizing = true;
            echo.fontSize = echo.fontSizeMax = title.fontSizeMax;
            echo.fontSizeMin = title.fontSizeMin;
            echo.textWrappingMode = title.textWrappingMode;
            echo.overflowMode = title.overflowMode;
            echoText[index] = echo.rectTransform;
            echoGroups[index].alpha = 0f;
        }

        private static float RemainingTravel(float age, float duration)
        {
            float remaining = 1f - Mathf.Clamp01(age / duration);
            return remaining * remaining;
        }

        private static float RailOpening(float t, float start)
        {
            if (t >= .89f)
            {
                float clamp = Mathf.InverseLerp(.89f, .96f, t);
                return 1f - clamp * clamp;
            }
            float age = t - start;
            return age < .056f
                ? 1.04f * (1f - RemainingTravel(age, .056f))
                : Mathf.SmoothStep(1.04f, 1f, (age - .056f) / .024f);
        }

        private static float Flash(float time, float center)
        {
            float pulse = Mathf.Clamp01(1f - Mathf.Abs(time - center) / .04f);
            return pulse * pulse * (3f - 2f * pulse);
        }

        private static TextMeshProUGUI CreateLabel(string labelName, Transform parent, Vector2 min, Vector2 max, string value)
        {
            var text = CreateRect(labelName, parent, min, max).gameObject.AddComponent<TextMeshProUGUI>();
            text.raycastTarget = false;
            text.text = value;
            return text;
        }

        private static Image CreateImage(RectTransform node, Color color)
        {
            var image = node.gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            image.color = color;
            return image;
        }

        private static RectTransform CreateRect(string rectName, Transform parent, Vector2 min, Vector2 max)
        {
            var rect = new GameObject(rectName, typeof(RectTransform)).GetComponent<RectTransform>();
            if (parent) rect.gameObject.layer = parent.gameObject.layer;
            rect.SetParent(parent, false);
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return rect;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (root)
            {
                root.gameObject.SetActive(false);
                if (Application.isPlaying) UnityEngine.Object.Destroy(root.gameObject);
                else UnityEngine.Object.DestroyImmediate(root.gameObject);
            }
            if (titleMaterial)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(titleMaterial);
                else UnityEngine.Object.DestroyImmediate(titleMaterial);
            }
            if (bannerMaterial)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(bannerMaterial);
                else UnityEngine.Object.DestroyImmediate(bannerMaterial);
            }
        }

        private sealed class EmergencyBannerRunner : MonoBehaviour, IDisposable
        {
            private EmergencyBannerView view;
            private float duration;
            private float startedAt;
            private bool disposed;

            internal void Begin(EmergencyBannerView target, float playDuration)
            {
                view = target;
                duration = playDuration;
                startedAt = Time.unscaledTime;
                view.Advance(0f);
            }

            private void LateUpdate()
            {
                if (disposed || view == null) return;
                float progress = (Time.unscaledTime - startedAt) / duration;
                if (progress >= 1f)
                {
                    Dispose();
                    return;
                }
                view.Advance(progress);
            }

            private void OnDestroy() => disposed = true;

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                var target = view;
                view = null;
                target?.Dispose();
            }
        }
    }
}
