using System;
using System.Collections.Generic;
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
        /// Preserves v2 serialized enum value 0.
        /// </summary>
        EditorialLeftScrim = 0,

        /// <summary>
        /// Compact translucent floating card docked on the right side without a full-screen scrim.
        /// Preserves v2 serialized enum value 1.
        /// </summary>
        DockedCard = 1,

        /// <summary>
        /// Flagship spatial decoration workbench: unobstructed room viewport (80%+ clear),
        /// compact top floating toolbar (load bar, presets, zone/track/slot/grid toggles, festival toggle, undo/redo, save/exit),
        /// interactive world-space pins, zero-collider grid plane click/drag, floating contextual action bar
        /// with X/Y/Z nudge &amp; rotation next to the selected prop, horizontal bottom visual thumbnail card dock,
        /// and minimal top visitor banner in ReadOnly mode.
        /// </summary>
        BottomVisualDock = 2
    }

    public enum HubEditorShortcutAction
    {
        None = 0,
        PrevSlot = 1,
        NextSlot = 2,
        Cancel = 3,
        ToggleOverview = 4,
        Undo = 5,
        Redo = 6,
        MoveLeft = 7,
        MoveRight = 8,
        MoveForwardOrUp = 9,
        MoveBackOrDown = 10,
        Rotate = 11,
        ToggleGrid = 12,
        Flip = 13,
        CycleVariant = 14,
        Remove = 15,
        MoveVertUp = 16,
        MoveVertDown = 17
    }

    /// <summary>
    /// Theme &amp; skin contract for <see cref="HubDecorationEditorPanel"/>.
    /// Can be authored as a Unity asset OR created programmatically via <see cref="CreateBottomDockPreset"/>,
    /// <see cref="CreateEditorialPreset"/>, or <see cref="CreateDockedCardPreset"/> so each game supplies
    /// only its palette, font, and optional camera/input hooks.
    /// </summary>
    [CreateAssetMenu(fileName = "HubDecorationEditorTheme", menuName = "ZeroEngine/Hub Decoration/Editor UI Theme")]
    public sealed class HubDecorationEditorTheme : ScriptableObject
    {
        [Header("Layout Skeleton")]
        public HubEditorLayoutStyle layoutStyle = HubEditorLayoutStyle.BottomVisualDock;
        [Range(320f, 560f)] public float panelWidth = 432f;
        [Range(24f, 160f)] public float editorialLeftMargin = 92f;
        [Range(16f, 64f)] public float dockedCardMargin = 28f;
        [Range(168f, 250f)] public float bottomDockHeight = 198f;
        [Range(44f, 68f)] public float topBarHeight = 52f;
        [Range(112f, 176f)] public float cardWidth = 136f;
        [Range(112f, 160f)] public float cardHeight = 134f;
        public int canvasSortingOrder = 180;

        [Header("Copy")]
        public string eyebrowText = "HUB DECORATION // BASE";
        public string readOnlyEyebrowText = "REMOTE HOST // VISITING";
        public string titleText = "基地装饰";
        public string readOnlyBannerText = "正在参观房主基地 · 离队后自动还原个人布局";
        public string commitButtonText = "保存退出";
        public string cancelButtonText = "取消";
        public string closeReadOnlyButtonText = "收起提示";

        [Header("Palette (Default: Obsidian / Ivory / Crimson 3-Tone Editorial)")]
        public Color inkFocused = new Color32(248, 246, 242, 255);
        public Color inkIdle = new Color32(182, 184, 194, 244);
        public Color inkSecondary = new Color32(148, 152, 166, 236);
        public Color inkSubtle = new Color32(232, 232, 238, 142);
        public Color accent = new Color32(218, 46, 70, 255);
        public Color warningAccent = new Color32(226, 166, 74, 255);
        public Color dangerAccent = new Color32(218, 46, 70, 255);
        public Color scrimColor = new Color32(7, 8, 12, 255);
        public Color cardBackground = new Color(0.048f, 0.055f, 0.080f, 0.88f);
        public Color itemCardBackground = new Color(0.082f, 0.092f, 0.128f, 0.92f);
        public Color itemCardSelectedBackground = new Color(0.165f, 0.078f, 0.105f, 0.96f);
        public Color hairlineColor = new Color(1f, 1f, 1f, 0.20f);
        public Color focusWashColor = new Color(0.78f, 0.14f, 0.24f, 0.30f);
        public Color warningWashColor = new Color(0.86f, 0.58f, 0.22f, 0.26f);

        [Header("Grid & Selection Highlight Palette")]
        public Color gridLineColor = new Color(0.60f, 0.88f, 1.0f, 1f);
        public Color validFootprintColor = new Color(0.14f, 0.92f, 0.68f, 1f);
        public Color invalidFootprintColor = new Color(0.98f, 0.22f, 0.30f, 1f);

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
        public float actionFontSize = 15f;
        public float footerFontSize = 20f;
        public float characterSpacing = 1.2f;

        // Runtime hooks (non-serialized, optional)
        [NonSerialized] public Action<Material> ConfigureStreamMaterial;
        [NonSerialized] public Func<string, string> Localizer;
        [NonSerialized] public Func<HubEditorShortcutAction> ShortcutPoller;
        [NonSerialized] public Func<IHubSlotHighlighter> HighlighterFactory;
        [NonSerialized] public Func<IHubGridVisualizer> GridVisualizerFactory;
        [NonSerialized] public Func<IHubSelectionHighlighter> SelectionHighlighterFactory;
        [NonSerialized] public Func<IReadOnlyDictionary<string, GameObject>> MountedInstancesProvider;
        [NonSerialized] public Func<HubDecorationSession> ActiveSessionProvider;
        [NonSerialized] public Func<IHubDecorationCameraController> CameraControllerFactory;
        [NonSerialized] public Func<IHubDecorationGhostPreview> GhostPreviewFactory;
        [NonSerialized] public Func<IHubDecorationThumbnailProvider> ThumbnailProviderFactory;
        [NonSerialized] public Func<Camera> WorldCameraProvider;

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

        public static HubDecorationEditorTheme CreateBottomDockPreset(TMP_FontAsset font = null)
        {
            var theme = CreateInstance<HubDecorationEditorTheme>();
            theme.hideFlags = HideFlags.DontSave;
            theme.layoutStyle = HubEditorLayoutStyle.BottomVisualDock;
            theme.font = font;
            return theme;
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
