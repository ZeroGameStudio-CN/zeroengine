using System;
using TMPro;
using UnityEngine;
using ZGS.Analytics;

namespace ZeroEngine.Feedback
{
    public enum FeedbackTextId
    {
        Title,
        Description,
        ContactOptional,
        AttachmentOptional,
        Send,
        Cancel,
        Uploading,
        Uploaded,
        UploadFailed,
        Retrying
    }

    public enum FeedbackCategory
    {
        Bug,
        Crash,
        Suggestion,
        Other
    }

    public enum FeedbackThemePreset
    {
        Obsidian,
        ParchmentLight,
        CrimsonInk
    }

    public enum FeedbackBackdropMode
    {
        /// <summary>
        /// Displays a soft downsampled blur of the current frame captured when the panel opens
        /// (even when <see cref="FeedbackUiConfiguration.AutoCaptureScreenshotOnOpen"/> is disabled),
        /// falling back automatically to <see cref="Dim"/> when screen capture is unavailable.
        /// </summary>
        BlurredScreen,
        /// <summary>Displays a flat translucent scrim using <see cref="FeedbackUiTheme.OverlayColor"/>.</summary>
        Dim,
        /// <summary>Leaves the backdrop transparent so the host project's own UI background shows through.</summary>
        Transparent
    }

    public enum FeedbackSoundEvent
    {
        Open,
        Close,
        Click,
        Capture,
        Copy,
        SubmitSuccess,
        SubmitError
    }

    public sealed class FeedbackFormData
    {
        public string Description;
        public string Contact;
        public string Category;
        public string[] Attachments = Array.Empty<string>();
    }

    public interface IFeedbackTextResolver
    {
        string Resolve(FeedbackTextId textId);
    }

    public interface IFeedbackRequestDecorator
    {
        void Decorate(FeedbackSubmissionRequest request);
    }

    public interface IFeedbackAttachmentPicker
    {
        void PickAttachments(int remainingSlots, Action<string[]> completed);
    }

    public interface IFeedbackStatusPresenter
    {
        void Show(FeedbackTextId status, string text);
    }

    [Serializable]
    public sealed class FeedbackUiConfiguration
    {
        public FeedbackUiTheme Theme;
        public FeedbackBackdropMode BackdropMode = FeedbackBackdropMode.BlurredScreen;
        public Sprite BrandLogo;
        public IFeedbackTextResolver TextResolver;
        public IFeedbackRequestDecorator RequestDecorator;
        public IFeedbackAttachmentPicker AttachmentPicker;
        public IFeedbackStatusPresenter StatusPresenter;
        public RectTransform Parent;
        public DefaultFeedbackPanelView PanelPrefab;
        [Range(1, 3)] public int MaxAttachments = 3;
        public bool ShowUploadingStatus = true;
        public bool ShowUploadFailureCodes;
        public bool UseDeliveryStatus;
        public bool EnableInGameScreenshot = true;
        public bool EnableNativeFilePicker = true;
        public bool AutoCaptureScreenshotOnOpen = true;
        public bool PreserveDraftOnClose = true;
        public bool ShowCategorySelector;
        public bool ShowDiagnosticNotice = true;
        public bool HandleEscapeInput = true;
        [Range(200, 5000)] public int MaxDescriptionLength = 2000;
        public Func<string> LanguageCodeResolver;
        public Func<string, string> DiagnosticNoticeResolver;
        public Action<FeedbackSoundEvent> OnInteractionSound;
        public Action OnOpened;
        public Action OnClosed;

        internal int AttachmentLimit => Mathf.Clamp(MaxAttachments, 1, 3);
        internal int DescriptionLimit => Mathf.Clamp(MaxDescriptionLength, 200, 5000);
    }

    public sealed class FeedbackPanelSession
    {
        internal FeedbackPanelSession(
            DefaultFeedbackPanelView view,
            GameObject ownedCanvas,
            FeedbackUiConfiguration configuration)
        {
            View = view;
            OwnedCanvas = ownedCanvas;
            Configuration = configuration;
        }

        public DefaultFeedbackPanelView View { get; internal set; }
        internal GameObject OwnedCanvas { get; set; }
        internal FeedbackUiConfiguration Configuration { get; set; }
        internal bool NotifiedOpen { get; set; }
        internal bool Closed { get; set; }

        public bool IsOpen => !Closed && View != null && View.gameObject.activeInHierarchy;

        public void Close(bool force = false) => FeedbackPanel.CloseSession(this, force);
    }

    [CreateAssetMenu(fileName = "FeedbackUiTheme", menuName = "ZeroEngine/UI and Presentation/Feedback/Feedback UI Theme")]
    public sealed class FeedbackUiTheme : ScriptableObject
    {
        public TMP_FontAsset Font;
        public Sprite BrandLogo;
        public Sprite PanelSprite;
        public Sprite ButtonSprite;
        public Color OverlayColor = new Color(0.042f, 0.044f, 0.052f, 0.68f);
        public Color BlurredOverlayColor = new Color(0.042f, 0.045f, 0.054f, 0.38f);
        [Range(0f, 1f)] public float BackdropBlurStrength = 0.42f;
        [Range(0f, 1f)] public float BackdropDesaturation = 0.62f;
        public Color PanelColor = new Color(0.118f, 0.118f, 0.128f, 0.985f);
        public Color SurfaceColor = new Color(0.168f, 0.170f, 0.184f, 1f);
        public Color InputColor = new Color(0.088f, 0.090f, 0.100f, 1f);
        public Color BorderColor = new Color(0.86f, 0.88f, 0.94f, 0.14f);
        public Color FocusBorderColor = new Color(0.92f, 0.94f, 0.98f, 0.46f);
        public Color PrimaryColor = new Color(0.95f, 0.95f, 0.97f, 1f);
        public Color SecondaryColor = new Color(0.156f, 0.158f, 0.170f, 1f);
        public Color AccentColor = new Color(0.95f, 0.95f, 0.97f, 1f);
        public Color TextColor = new Color(0.898f, 0.882f, 0.894f, 1f);
        public Color MutedTextColor = new Color(0.659f, 0.671f, 0.675f, 1f);
        public Color SuccessColor = new Color(0.431f, 0.906f, 0.718f, 1f);
        public Color WarningColor = new Color(0.988f, 0.827f, 0.302f, 1f);
        public Color DangerColor = new Color(1f, 0.706f, 0.671f, 1f);
        [Min(8f)] public float Spacing = 16f;
        [Min(8f)] public float Padding = 28f;

        public static FeedbackUiTheme CreatePreset(FeedbackThemePreset preset)
        {
            var theme = CreateInstance<FeedbackUiTheme>();
            theme.hideFlags = HideFlags.HideAndDontSave;
            ApplyPreset(theme, preset);
            return theme;
        }

        public static void ApplyPreset(FeedbackUiTheme theme, FeedbackThemePreset preset)
        {
            if (theme == null)
                return;

            switch (preset)
            {
                case FeedbackThemePreset.ParchmentLight:
                    theme.OverlayColor = new Color(0.055f, 0.058f, 0.068f, 0.48f);
                    theme.BlurredOverlayColor = new Color(0.945f, 0.940f, 0.932f, 0.34f);
                    theme.BackdropBlurStrength = 0.42f;
                    theme.BackdropDesaturation = 0.48f;
                    theme.PanelColor = new Color(0.969f, 0.965f, 0.953f, 0.99f);
                    theme.SurfaceColor = new Color(0.914f, 0.910f, 0.894f, 1f);
                    theme.InputColor = new Color(0.996f, 0.996f, 0.992f, 1f);
                    theme.BorderColor = new Color(0.12f, 0.12f, 0.14f, 0.15f);
                    theme.FocusBorderColor = new Color(0.12f, 0.12f, 0.14f, 0.48f);
                    theme.PrimaryColor = new Color(0.094f, 0.094f, 0.106f, 1f);
                    theme.SecondaryColor = new Color(0.922f, 0.916f, 0.904f, 1f);
                    theme.AccentColor = new Color(0.094f, 0.094f, 0.106f, 1f);
                    theme.TextColor = new Color(0.094f, 0.094f, 0.106f, 1f);
                    theme.MutedTextColor = new Color(0.420f, 0.431f, 0.455f, 1f);
                    theme.SuccessColor = new Color(0.12f, 0.62f, 0.36f, 1f);
                    theme.WarningColor = new Color(0.76f, 0.50f, 0.06f, 1f);
                    theme.DangerColor = new Color(0.78f, 0.22f, 0.22f, 1f);
                    break;

                case FeedbackThemePreset.CrimsonInk:
                    theme.OverlayColor = new Color(0.042f, 0.040f, 0.046f, 0.68f);
                    theme.BlurredOverlayColor = new Color(0.044f, 0.042f, 0.049f, 0.38f);
                    theme.BackdropBlurStrength = 0.42f;
                    theme.BackdropDesaturation = 0.62f;
                    theme.PanelColor = new Color(0.114f, 0.100f, 0.105f, 0.985f);
                    theme.SurfaceColor = new Color(0.168f, 0.145f, 0.152f, 1f);
                    theme.InputColor = new Color(0.082f, 0.072f, 0.076f, 1f);
                    theme.BorderColor = new Color(0.88f, 0.78f, 0.74f, 0.15f);
                    theme.FocusBorderColor = new Color(0.84f, 0.71f, 0.56f, 0.54f);
                    theme.PrimaryColor = new Color(0.75f, 0.25f, 0.26f, 1f);
                    theme.SecondaryColor = new Color(0.155f, 0.136f, 0.143f, 1f);
                    theme.AccentColor = new Color(0.85f, 0.72f, 0.56f, 1f);
                    theme.TextColor = new Color(0.922f, 0.894f, 0.863f, 1f);
                    theme.MutedTextColor = new Color(0.627f, 0.576f, 0.549f, 1f);
                    theme.SuccessColor = new Color(0.44f, 0.80f, 0.58f, 1f);
                    theme.WarningColor = new Color(0.91f, 0.73f, 0.34f, 1f);
                    theme.DangerColor = new Color(0.93f, 0.48f, 0.45f, 1f);
                    break;

                case FeedbackThemePreset.Obsidian:
                default:
                    // Stitch "Charcoal Utility" monochrome Swiss-utility palette
                    theme.OverlayColor = new Color(0.042f, 0.044f, 0.052f, 0.68f);
                    theme.BlurredOverlayColor = new Color(0.042f, 0.045f, 0.054f, 0.38f);
                    theme.BackdropBlurStrength = 0.42f;
                    theme.BackdropDesaturation = 0.62f;
                    theme.PanelColor = new Color(0.118f, 0.118f, 0.128f, 0.985f);
                    theme.SurfaceColor = new Color(0.168f, 0.170f, 0.184f, 1f);
                    theme.InputColor = new Color(0.088f, 0.090f, 0.100f, 1f);
                    theme.BorderColor = new Color(0.86f, 0.88f, 0.94f, 0.14f);
                    theme.FocusBorderColor = new Color(0.92f, 0.94f, 0.98f, 0.46f);
                    theme.PrimaryColor = new Color(0.95f, 0.95f, 0.97f, 1f);
                    theme.SecondaryColor = new Color(0.156f, 0.158f, 0.170f, 1f);
                    theme.AccentColor = new Color(0.95f, 0.95f, 0.97f, 1f);
                    theme.TextColor = new Color(0.898f, 0.882f, 0.894f, 1f);
                    theme.MutedTextColor = new Color(0.659f, 0.671f, 0.675f, 1f);
                    theme.SuccessColor = new Color(0.431f, 0.906f, 0.718f, 1f);
                    theme.WarningColor = new Color(0.988f, 0.827f, 0.302f, 1f);
                    theme.DangerColor = new Color(1f, 0.706f, 0.671f, 1f);
                    break;
            }
        }

        internal static FeedbackUiTheme CreateRuntimeDefault()
        {
            return CreatePreset(FeedbackThemePreset.Obsidian);
        }
    }
}
