using System;
using System.IO;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>Responsive width tiers for window-level chrome.</summary>
    public enum ZeBreakpoint
    {
        Narrow = 0,
        Medium = 1,
        Wide = 2
    }

    /// <summary>Semantic severity tones shared across badges, banners and status states.</summary>
    public enum ZeTone
    {
        Neutral = 0,
        Accent = 1,
        Info = 2,
        Success = 3,
        Warning = 4,
        Danger = 5
    }

    /// <summary>Category color accents for section cards and inspectors.</summary>
    public enum ZeCategory
    {
        General = 0,
        Timing = 1,
        Motion = 2,
        Media = 3,
        Resource = 4,
        Combat = 5
    }

    /// <summary>Button visual hierarchy.</summary>
    public enum ZeButtonVariant
    {
        Secondary = 0,
        Primary = 1,
        Tonal = 2,
        Ghost = 3,
        Danger = 4
    }

    /// <summary>
    /// Single-source WCAG AA calibrated palette matching <c>ZeTokens.uss</c> byte-for-byte.
    /// Used by Painter2D controls and verified by automated contrast contract tests.
    /// </summary>
    public readonly struct ZeThemePalette
    {
        public readonly Color Base;
        public readonly Color Surface;
        public readonly Color Inset;
        public readonly Color TextPrimary;
        public readonly Color TextSecondary;
        public readonly Color TextMuted;
        public readonly Color TextOnAccent;
        public readonly Color Accent;
        public readonly Color AccentHover;
        public readonly Color AccentSoft;
        public readonly Color AccentText;
        public readonly Color FocusRing;
        public readonly Color Info;
        public readonly Color InfoSoft;
        public readonly Color Success;
        public readonly Color SuccessSoft;
        public readonly Color Warning;
        public readonly Color WarningSoft;
        public readonly Color Danger;
        public readonly Color DangerSoft;
        public readonly Color Track;
        public readonly Color ThumbFill;
        public readonly Color ThumbBorder;
        public readonly Color GridLine;
        public readonly Color AxisLine;

        internal ZeThemePalette(
            Color @base, Color surface, Color inset,
            Color textPrimary, Color textSecondary, Color textMuted, Color textOnAccent,
            Color accent, Color accentHover, Color accentSoft, Color accentText, Color focusRing,
            Color info, Color infoSoft, Color success, Color successSoft,
            Color warning, Color warningSoft, Color danger, Color dangerSoft,
            Color track, Color thumbFill, Color thumbBorder, Color gridLine, Color axisLine)
        {
            Base = @base;
            Surface = surface;
            Inset = inset;
            TextPrimary = textPrimary;
            TextSecondary = textSecondary;
            TextMuted = textMuted;
            TextOnAccent = textOnAccent;
            Accent = accent;
            AccentHover = accentHover;
            AccentSoft = accentSoft;
            AccentText = accentText;
            FocusRing = focusRing;
            Info = info;
            InfoSoft = infoSoft;
            Success = success;
            SuccessSoft = successSoft;
            Warning = warning;
            WarningSoft = warningSoft;
            Danger = danger;
            DangerSoft = dangerSoft;
            Track = track;
            ThumbFill = thumbFill;
            ThumbBorder = thumbBorder;
            GridLine = gridLine;
            AxisLine = axisLine;
        }
    }

    /// <summary>
    /// Entry point for the ZeroEngine Editor UI 2.0 UI Toolkit Design System.
    /// Attaches scoped stylesheets (.ze-root) with dynamic UPM / Assets/ fallback resolution,
    /// manages root and container-scoped responsive breakpoints, and guarantees single-source
    /// palette parity between USS and Painter2D controls.
    /// </summary>
    public static class ZeTheme
    {
        public const string TokensSheetPath = "Packages/com.zerogamestudio.zeroengine.editor-ui/Editor/Toolkit/Styles/ZeTokens.uss";
        public const string LayoutSheetPath = "Packages/com.zerogamestudio.zeroengine.editor-ui/Editor/Toolkit/Styles/ZeLayout.uss";
        public const string ControlsSheetPath = "Packages/com.zerogamestudio.zeroengine.editor-ui/Editor/Toolkit/Styles/ZeControls.uss";

        public const float NarrowMaxWidth = 440f;
        public const float MediumMaxWidth = 720f;

        public const string RootClass = "ze-root";
        public const string DarkClass = "ze-dark";
        public const string LightClass = "ze-light";
        public const string NarrowClass = "ze-narrow";
        public const string MediumClass = "ze-medium";
        public const string WideClass = "ze-wide";

        private sealed class RootState
        {
            public bool ListenerRegistered;
            public bool? ThemeOverride;
            public float? LockedWidth;
        }

        private sealed class ContainerState
        {
            public float Threshold;
            public string StackedClass;
            public bool Registered;
        }

        private static readonly ConditionalWeakTable<VisualElement, RootState> Roots = new();
        private static readonly ConditionalWeakTable<VisualElement, ContainerState> Containers = new();

        private static StyleSheet _tokensSheet;
        private static StyleSheet _layoutSheet;
        private static StyleSheet _controlsSheet;
        private static bool _sheetsResolved;
        private static bool _loggedMissingSheetWarning;

        static ZeTheme()
        {
            EditorApplication.projectChanged += InvalidateStylesheetCache;
        }

        private static Color32 C(byte r, byte g, byte b, byte a = 255) => new(r, g, b, a);

        private static readonly ZeThemePalette DarkPalette = new(
            @base: C(25, 26, 29), surface: C(38, 40, 45), inset: C(20, 21, 24),
            textPrimary: C(234, 232, 227), textSecondary: C(182, 180, 174), textMuted: C(152, 154, 159), textOnAccent: C(255, 255, 255),
            accent: C(73, 104, 131), accentHover: C(84, 118, 148), accentSoft: C(42, 52, 62), accentText: C(162, 188, 211), focusRing: C(162, 188, 211),
            info: C(155, 183, 208), infoSoft: C(35, 47, 58),
            success: C(148, 190, 179), successSoft: C(33, 50, 46),
            warning: C(212, 182, 138), warningSoft: C(52, 46, 36),
            danger: C(214, 156, 156), dangerSoft: C(56, 38, 40),
            track: C(62, 66, 74), thumbFill: C(234, 232, 227), thumbBorder: C(24, 25, 29),
            gridLine: new Color(1f, 1f, 1f, 0.06f), axisLine: new Color(1f, 1f, 1f, 0.22f));

        private static readonly ZeThemePalette LightPalette = new(
            @base: C(234, 231, 224), surface: C(245, 243, 238), inset: C(250, 249, 245),
            textPrimary: C(35, 37, 40), textSecondary: C(80, 83, 89), textMuted: C(94, 97, 104), textOnAccent: C(255, 255, 255),
            accent: C(70, 102, 130), accentHover: C(58, 87, 112), accentSoft: C(220, 228, 235), accentText: C(53, 83, 109), focusRing: C(53, 83, 109),
            info: C(55, 89, 117), infoSoft: C(220, 229, 237),
            success: C(51, 99, 87), successSoft: C(219, 233, 229),
            warning: C(120, 87, 42), warningSoft: C(239, 230, 216),
            danger: C(138, 69, 69), dangerSoft: C(239, 224, 224),
            track: C(186, 181, 171), thumbFill: C(250, 249, 245), thumbBorder: C(120, 117, 110),
            gridLine: new Color(0f, 0f, 0f, 0.07f), axisLine: new Color(0f, 0f, 0f, 0.22f));

        /// <summary>Returns the exact WCAG AA calibrated palette for Dark or Light skin.</summary>
        public static ZeThemePalette GetPalette(bool isDark) => isDark ? DarkPalette : LightPalette;

        /// <summary>Returns the palette resolved for the nearest themed ancestor of <paramref name="context"/>.</summary>
        public static ZeThemePalette GetPalette(VisualElement context) => GetPalette(!IsLight(context));

        /// <summary>
        /// Resolves the responsive breakpoint for a panel width.
        /// Unknown/NaN widths default to <see cref="ZeBreakpoint.Medium"/> until layout resolves.
        /// </summary>
        public static ZeBreakpoint ResolveBreakpoint(float width)
        {
            if (float.IsNaN(width) || width <= 0f) return ZeBreakpoint.Medium;
            if (width < NarrowMaxWidth) return ZeBreakpoint.Narrow;
            if (width < MediumMaxWidth) return ZeBreakpoint.Medium;
            return ZeBreakpoint.Wide;
        }

        /// <summary>
        /// Attaches the full ZeroEngine Design System to <paramref name="root"/>.
        /// Idempotent even when <c>.ze-root</c> was pre-applied in UXML; preserves explicit overrides on re-attach.
        /// </summary>
        public static void Attach(VisualElement root, bool? isDarkOverride = null)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));

            EnsureSheetsLoaded();
            AddSheetIfMissing(root, _tokensSheet);
            AddSheetIfMissing(root, _layoutSheet);
            AddSheetIfMissing(root, _controlsSheet);

            root.AddToClassList(RootClass);

            var state = Roots.GetOrCreateValue(root);
            if (!state.ListenerRegistered)
            {
                state.ListenerRegistered = true;
                root.RegisterCallback<GeometryChangedEvent>(OnRootGeometryChanged);
            }

            if (isDarkOverride.HasValue)
                state.ThemeOverride = isDarkOverride.Value;

            bool effectiveDark = state.ThemeOverride ?? EditorGUIUtility.isProSkin;
            ApplyThemeClasses(root, effectiveDark);

            float effectiveWidth = state.LockedWidth ?? root.layout.width;
            ApplyBreakpoint(root, ResolveBreakpoint(effectiveWidth));
        }

        /// <summary>Explicitly overrides Dark/Light theme on a root, or passes null to follow Unity Editor skin.</summary>
        public static void SetThemeOverride(VisualElement root, bool? isDarkOverride)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            var state = Roots.GetOrCreateValue(root);
            state.ThemeOverride = isDarkOverride;
            ApplyThemeClasses(root, isDarkOverride ?? EditorGUIUtility.isProSkin);
        }

        /// <summary>Explicitly sets Dark or Light theme class on a themed root (persists across re-attach).</summary>
        public static void SetTheme(VisualElement root, bool isDark) => SetThemeOverride(root, isDark);

        /// <summary>
        /// Locks the root breakpoint to a simulated width (e.g. for preview/testing) so subsequent
        /// <see cref="GeometryChangedEvent"/> notifications do not overwrite it. Pass null to return to auto mode.
        /// </summary>
        public static ZeBreakpoint SetLockedWidth(VisualElement root, float? lockedWidth)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            var state = Roots.GetOrCreateValue(root);
            state.LockedWidth = lockedWidth;
            float effective = lockedWidth ?? root.layout.width;
            var bp = ResolveBreakpoint(effective);
            ApplyBreakpoint(root, bp);
            return bp;
        }

        /// <summary>Returns whether the nearest themed ancestor is currently in Light mode.</summary>
        public static bool IsLight(VisualElement element)
        {
            for (var cursor = element; cursor != null; cursor = cursor.parent)
            {
                if (cursor.ClassListContains(LightClass)) return true;
                if (cursor.ClassListContains(DarkClass)) return false;
            }
            return !EditorGUIUtility.isProSkin;
        }

        /// <summary>Applies the responsive class for a known width without locking future resize events.</summary>
        public static ZeBreakpoint ApplyWidth(VisualElement root, float width)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            var bp = ResolveBreakpoint(width);
            ApplyBreakpoint(root, bp);
            return bp;
        }

        /// <summary>Applies a specific breakpoint class directly.</summary>
        public static void ApplyBreakpoint(VisualElement root, ZeBreakpoint breakpoint)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            root.EnableInClassList(NarrowClass, breakpoint == ZeBreakpoint.Narrow);
            root.EnableInClassList(MediumClass, breakpoint == ZeBreakpoint.Medium);
            root.EnableInClassList(WideClass, breakpoint == ZeBreakpoint.Wide);
        }

        /// <summary>
        /// Registers container-scoped responsiveness: toggles <paramref name="stackedClass"/> whenever
        /// <paramref name="container"/>'s own layout width drops below <paramref name="stackedThreshold"/>,
        /// regardless of the outer window width.
        /// </summary>
        public static void AttachContainerScope(VisualElement container, float stackedThreshold, string stackedClass)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (string.IsNullOrEmpty(stackedClass)) throw new ArgumentException("Class name required.", nameof(stackedClass));

            var state = Containers.GetOrCreateValue(container);
            state.Threshold = stackedThreshold;
            state.StackedClass = stackedClass;
            if (!state.Registered)
            {
                state.Registered = true;
                container.RegisterCallback<GeometryChangedEvent>(OnContainerGeometryChanged);
            }

            if (!float.IsNaN(container.layout.width) && container.layout.width > 0f)
                container.EnableInClassList(stackedClass, container.layout.width < stackedThreshold);
        }

        /// <summary>Applies container-scoped width directly (deterministic helper for tests and fixed previews).</summary>
        public static bool ApplyContainerWidth(VisualElement container, float width)
        {
            if (container == null || !Containers.TryGetValue(container, out var state)) return false;
            if (float.IsNaN(width) || width <= 0f) return container.ClassListContains(state.StackedClass);
            bool stacked = width < state.Threshold;
            container.EnableInClassList(state.StackedClass, stacked);
            return stacked;
        }

        /// <summary>Creates a styled Design System button.</summary>
        public static Button CreateButton(string text, Action onClick, ZeButtonVariant variant = ZeButtonVariant.Secondary, bool small = false, string tooltip = null)
        {
            var button = new Button(onClick)
            {
                text = text ?? string.Empty,
                tooltip = tooltip ?? string.Empty,
                enableRichText = false
            };
            button.AddToClassList("ze-btn");
            if (small) button.AddToClassList("ze-btn--sm");
            switch (variant)
            {
                case ZeButtonVariant.Primary:
                    button.AddToClassList("ze-btn--primary");
                    break;
                case ZeButtonVariant.Tonal:
                    button.AddToClassList("ze-btn--tonal");
                    break;
                case ZeButtonVariant.Ghost:
                    button.AddToClassList("ze-btn--ghost");
                    break;
                case ZeButtonVariant.Danger:
                    button.AddToClassList("ze-btn--danger");
                    break;
            }
            return button;
        }

        /// <summary>Creates a compact pill badge with semantic tone.</summary>
        public static Label CreateBadge(string text, ZeTone tone = ZeTone.Neutral, string tooltip = null)
        {
            var label = new Label(text ?? string.Empty)
            {
                tooltip = tooltip ?? string.Empty,
                enableRichText = false
            };
            label.AddToClassList("ze-badge");
            ApplyToneModifier(label, "ze-badge", tone);
            return label;
        }

        /// <summary>Single-source accent color for Painter2D controls.</summary>
        public static Color ResolveAccentColor(VisualElement context) => GetPalette(context).Accent;

        /// <summary>Single-source track color for Painter2D controls.</summary>
        public static Color ResolveTrackColor(VisualElement context) => GetPalette(context).Track;

        /// <summary>Single-source grid line color for Painter2D controls.</summary>
        public static Color ResolveGridColor(VisualElement context) => GetPalette(context).GridLine;

        /// <summary>Single-source axis line color for Painter2D controls.</summary>
        public static Color ResolveAxisColor(VisualElement context) => GetPalette(context).AxisLine;

        /// <summary>Single-source thumb fill & border colors for Painter2D controls.</summary>
        public static (Color Fill, Color Border) ResolveThumbColors(VisualElement context)
        {
            var p = GetPalette(context);
            return (p.ThumbFill, p.ThumbBorder);
        }

        /// <summary>Checks whether all three Design System USS assets are loadable (UPM or Assets/ layout).</summary>
        public static bool AreStylesheetsAvailable()
        {
            EnsureSheetsLoaded();
            return _tokensSheet != null && _layoutSheet != null && _controlsSheet != null;
        }

        /// <summary>Forces re-resolution of cached USS assets (useful after asset reimport or relocation).</summary>
        public static void InvalidateStylesheetCache()
        {
            _tokensSheet = null;
            _layoutSheet = null;
            _controlsSheet = null;
            _sheetsResolved = false;
            _loggedMissingSheetWarning = false;
        }

        internal static void ApplyToneModifier(VisualElement element, string prefix, ZeTone tone)
        {
            element.EnableInClassList(prefix + "--accent", tone == ZeTone.Accent);
            element.EnableInClassList(prefix + "--info", tone == ZeTone.Info);
            element.EnableInClassList(prefix + "--success", tone == ZeTone.Success);
            element.EnableInClassList(prefix + "--warning", tone == ZeTone.Warning);
            element.EnableInClassList(prefix + "--danger", tone == ZeTone.Danger);
        }

        private static void ApplyThemeClasses(VisualElement root, bool isDark)
        {
            root.EnableInClassList(DarkClass, isDark);
            root.EnableInClassList(LightClass, !isDark);
        }

        private static void EnsureSheetsLoaded()
        {
            if (_sheetsResolved && _tokensSheet != null && _layoutSheet != null && _controlsSheet != null)
                return;
            if (_sheetsResolved)
                return;

            _sheetsResolved = true;

            // 1. Canonical UPM package path (zero asset search)
            var t = AssetDatabase.LoadAssetAtPath<StyleSheet>(TokensSheetPath);
            var l = AssetDatabase.LoadAssetAtPath<StyleSheet>(LayoutSheetPath);
            var c = AssetDatabase.LoadAssetAtPath<StyleSheet>(ControlsSheetPath);
            if (t != null && l != null && c != null)
            {
                _tokensSheet = t;
                _layoutSheet = l;
                _controlsSheet = c;
                return;
            }

            // 2. Co-located Assets/ fallback: require all three sheets from the same /Toolkit/Styles directory
            string[] guids = AssetDatabase.FindAssets("ZeTokens t:StyleSheet");
            string resolvedDir = null;
            int completeCandidates = 0;

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(path)) continue;
                if (!string.Equals(Path.GetFileNameWithoutExtension(path), "ZeTokens", StringComparison.Ordinal))
                    continue;

                string normalized = path.Replace('\\', '/');
                if (normalized.IndexOf("/Toolkit/Styles/", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                string dir = normalized.Substring(0, normalized.LastIndexOf('/'));
                var candTokens = AssetDatabase.LoadAssetAtPath<StyleSheet>(dir + "/ZeTokens.uss");
                var candLayout = AssetDatabase.LoadAssetAtPath<StyleSheet>(dir + "/ZeLayout.uss");
                var candControls = AssetDatabase.LoadAssetAtPath<StyleSheet>(dir + "/ZeControls.uss");
                if (candTokens != null && candLayout != null && candControls != null)
                {
                    completeCandidates++;
                    if (resolvedDir == null)
                    {
                        resolvedDir = dir;
                        _tokensSheet = candTokens;
                        _layoutSheet = candLayout;
                        _controlsSheet = candControls;
                    }
                }
            }

            if (completeCandidates > 1)
            {
                Debug.LogWarning(
                    $"[ZeroEngine.EditorUI] Multiple Design System stylesheet directories found ({completeCandidates}); using '{resolvedDir}'.");
            }

            if (_tokensSheet == null || _layoutSheet == null || _controlsSheet == null)
            {
                _tokensSheet ??= t;
                _layoutSheet ??= l;
                _controlsSheet ??= c;

                if (!_loggedMissingSheetWarning)
                {
                    _loggedMissingSheetWarning = true;
                    Debug.LogWarning(
                        "[ZeroEngine.EditorUI] One or more Design System stylesheets could not be resolved " +
                        $"(Tokens={_tokensSheet != null}, Layout={_layoutSheet != null}, Controls={_controlsSheet != null}). " +
                        "Verify Editor/Toolkit/Styles/ZeTokens.uss, ZeLayout.uss and ZeControls.uss exist together in the package or Assets folder.");
                }
            }
        }

        private static void AddSheetIfMissing(VisualElement root, StyleSheet sheet)
        {
            if (sheet != null && !root.styleSheets.Contains(sheet))
                root.styleSheets.Add(sheet);
        }

        private static void OnRootGeometryChanged(GeometryChangedEvent evt)
        {
            if (evt.target != evt.currentTarget || evt.currentTarget is not VisualElement root) return;
            if (Roots.TryGetValue(root, out var state) && state.LockedWidth.HasValue) return;
            ApplyWidth(root, evt.newRect.width);
        }

        private static void OnContainerGeometryChanged(GeometryChangedEvent evt)
        {
            if (evt.target != evt.currentTarget || evt.currentTarget is not VisualElement container) return;
            ApplyContainerWidth(container, evt.newRect.width);
        }
    }
}
