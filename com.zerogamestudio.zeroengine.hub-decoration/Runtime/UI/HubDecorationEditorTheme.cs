using System;
using TMPro;
using UnityEngine;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.UI
{
    public enum HubEditorLayoutStyle
    {
        /// <summary>
        /// Full-height soft-feathered obsidian left scrim + optional backdrop stream shader +
        /// pure unboxed flush-left typography with 3px left accent bar &amp; left gradient focus wash.
        /// Matches POB's Eclipse editorial visual language out of the box.
        /// </summary>
        EditorialLeftScrim = 0,

        /// <summary>
        /// Compact translucent floating card docked on the right side without a full-screen scrim.
        /// Ideal for top-down 2D/3D sandbox or cozy builders.
        /// </summary>
        DockedCard = 1
    }

    public enum HubEditorShortcutAction
    {
        None = 0,
        PrevSlot = 1,
        NextSlot = 2,
        Cancel = 3
    }

    /// <summary>
    /// Theme &amp; skin contract for <see cref="HubDecorationEditorPanel"/>.
    /// Can be authored as a Unity asset OR created programmatically via <see cref="CreateEditorialPreset"/>
    /// / <see cref="CreateDockedCardPreset"/> so each game supplies only its palette, font, and optional shader.
    /// </summary>
    [CreateAssetMenu(fileName = "HubDecorationEditorTheme", menuName = "ZeroEngine/Hub Decoration/Editor UI Theme")]
    public sealed class HubDecorationEditorTheme : ScriptableObject
    {
        [Header("Layout Skeleton")]
        public HubEditorLayoutStyle layoutStyle = HubEditorLayoutStyle.EditorialLeftScrim;
        [Range(320f, 560f)] public float panelWidth = 432f;
        [Range(24f, 160f)] public float editorialLeftMargin = 78f;
        [Range(16f, 64f)] public float dockedCardMargin = 28f;
        public int canvasSortingOrder = 180;

        [Header("Copy")]
        public string eyebrowText = "HUB DECORATION // BASE";
        public string readOnlyEyebrowText = "REMOTE HOST // READ-ONLY";
        public string titleText = "基地装饰";
        public string readOnlyBannerText = "正在参观房主基地（只读）· 离队后自动还原个人布局";
        public string commitButtonText = "保存并退出";
        public string cancelButtonText = "取消";
        public string closeReadOnlyButtonText = "关闭预览";

        [Header("Palette (Default: Obsidian / Ivory / Crimson 3-Tone Editorial)")]
        public Color inkFocused = new Color32(248, 246, 242, 255);
        public Color inkIdle = new Color32(172, 172, 182, 244);
        public Color inkSecondary = new Color32(152, 154, 166, 236);
        public Color inkSubtle = new Color32(232, 232, 238, 128);
        public Color accent = new Color32(218, 46, 70, 255);
        public Color warningAccent = new Color32(226, 166, 74, 255);
        public Color dangerAccent = new Color32(218, 46, 70, 255);
        public Color scrimColor = new Color32(7, 8, 12, 255);
        public Color cardBackground = new Color(0.055f, 0.062f, 0.088f, 0.90f);
        public Color hairlineColor = new Color(1f, 1f, 1f, 0.22f);
        public Color focusWashColor = new Color(0.78f, 0.14f, 0.24f, 0.30f);
        public Color warningWashColor = new Color(0.86f, 0.58f, 0.22f, 0.26f);

        [Header("Editorial Scrim & Optional Backdrop Stream")]
        [Range(0.05f, 0.45f)] public float scrimSolidStop = 0.18f;
        [Range(0.45f, 0.95f)] public float scrimFadeEnd = 0.68f;
        [Range(0.4f, 1f)] public float scrimMaxAlpha = 0.89f;
        [Range(0f, 0.4f)] public float scrimMinAlpha = 0.16f;
        public Material streamMaterial;
        [Range(0.3f, 1f)] public float streamWidthRatio = 0.78f;
        [Range(0f, 0.6f)] public float streamOpacity = 0.24f;

        [Header("Typography")]
        public TMP_FontAsset font;
        public float eyebrowFontSize = 13f;
        public float titleFontSize = 34f;
        public float sectionFontSize = 15f;
        public float slotTitleFontSize = 22f;
        public float itemFontSize = 21f;
        public float metaFontSize = 14f;
        public float actionFontSize = 16f;
        public float footerFontSize = 22f;
        public float characterSpacing = 1.2f;

        // Runtime hooks (non-serialized, optional)
        [NonSerialized] public Action<Material> ConfigureStreamMaterial;
        [NonSerialized] public Func<string, string> Localizer;
        [NonSerialized] public Func<HubEditorShortcutAction> ShortcutPoller;
        [NonSerialized] public Func<IHubSlotHighlighter> HighlighterFactory;

        public string Localize(string fallbackText)
        {
            if (Localizer != null)
            {
                string localized = Localizer(fallbackText);
                if (!string.IsNullOrEmpty(localized))
                    return localized;
            }
            return fallbackText ?? string.Empty;
        }

        public static HubDecorationEditorTheme CreateEditorialPreset(
            TMP_FontAsset font = null,
            Material streamMaterial = null,
            Action<Material> configureStreamMaterial = null)
        {
            var theme = CreateInstance<HubDecorationEditorTheme>();
            theme.hideFlags = HideFlags.DontSave;
            theme.layoutStyle = HubEditorLayoutStyle.EditorialLeftScrim;
            theme.font = font;
            theme.streamMaterial = streamMaterial;
            theme.ConfigureStreamMaterial = configureStreamMaterial;
            return theme;
        }

        public static HubDecorationEditorTheme CreateDockedCardPreset(TMP_FontAsset font = null)
        {
            var theme = CreateInstance<HubDecorationEditorTheme>();
            theme.hideFlags = HideFlags.DontSave;
            theme.layoutStyle = HubEditorLayoutStyle.DockedCard;
            theme.panelWidth = 408f;
            theme.font = font;
            theme.accent = new Color(0.28f, 0.72f, 0.96f, 1f);
            theme.focusWashColor = new Color(0.24f, 0.64f, 0.92f, 0.28f);
            theme.cardBackground = new Color(0.06f, 0.08f, 0.12f, 0.92f);
            return theme;
        }
    }
}
