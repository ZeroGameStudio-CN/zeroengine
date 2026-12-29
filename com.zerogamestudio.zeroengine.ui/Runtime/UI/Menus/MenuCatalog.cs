using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.UI.Menus
{
    /// <summary>Application data only. Individual screens do not own a global theme or input singleton.</summary>
    [Serializable]
    public sealed class MenuStyle
    {
        public string foreground = "#FFF6E4", secondary = "#E5DAC6", accent = "#EDC78D";
        public string ink = "#15191B", paper = "#FFF0D6", shadow = "#0C0F12";
        public float itemSize = 34, titleItemSize = 36, headingSize = 48, bodySize = 28, noteSize = 23;
        public float left = .064f, start = .212f, columnWidth = .4f;
        public float row = 59, groupGap = 29, fieldHeight = 67, spacing = 9;
        public float commandShade = .45f, panelShade = .69f;
        public int visibleRecords = 4;
        public float busySeconds = 1.6f;

        internal Color Parse(string color)
        {
            if (!ColorUtility.TryParseHtmlString(color, out var parsed))
                throw new ArgumentException($"Invalid menu color '{color}'.");
            return parsed;
        }

        internal void Validate()
        {
            Parse(foreground); Parse(secondary); Parse(accent); Parse(ink); Parse(paper); Parse(shadow);
            if (!(itemSize > 0 && titleItemSize > 0 && headingSize > 0 && bodySize > 0 && noteSize > 0 &&
                left >= 0 && left < .5f && start >= 0 && start < 1 && columnWidth > 0 && left + columnWidth <= 1 &&
                row > 0 && fieldHeight > 0 && groupGap >= 0 && visibleRecords > 0 && visibleRecords <= 12 &&
                commandShade > 0 && commandShade <= 1 && panelShade > 0 && panelShade <= 1 && busySeconds > 0))
                throw new ArgumentException("Menu dimensions must fit within the configured surface.");
        }
    }

    [Serializable]
    public sealed class MenuRow
    {
        public string id, key, kind = "action";
        public bool separate;
        public int tab;
        public float min, max = 1f;
    }

    [Serializable]
    public sealed class MenuLabelSource
    {
        public string id, path;
        public bool reuseButton;
    }

    [Serializable]
    public sealed class MenuScreen
    {
        public string id, kind, heading, caption;
        public string[] tabs = Array.Empty<string>();
        public MenuRow[] rows = Array.Empty<MenuRow>();
        public string emptyKey, removeKey, backKey, onKey, offKey;
        public string message, panelPath;
        public MenuLabelSource[] labels = Array.Empty<MenuLabelSource>();
    }

    /// <summary>Keys are application tokens. Resolve, fonts and binding hints belong to the current session.</summary>
    public interface IMenuResources
    {
        string Text(string key);
        TMP_FontAsset Font(bool display);
        Texture Backdrop { get; }
        Texture Selection { get; }
        string Hints(bool title);
        event Action Changed;
    }

    [Serializable]
    public sealed class MenuCatalog
    {
        public MenuStyle style = new MenuStyle();
        public MenuScreen[] screens = Array.Empty<MenuScreen>();

        public static MenuCatalog Read(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) throw new ArgumentException(nameof(json));
            var catalog = new MenuCatalog();
            JsonUtility.FromJsonOverwrite(json, catalog);
            catalog.Validate();
            return catalog;
        }

        public void Validate()
        {
            if (style == null || screens == null || screens.Length == 0)
                throw new ArgumentException("A menu catalog requires a style and screens.");
            style.Validate();
            var screenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var page in screens)
            {
                if (page == null || string.IsNullOrWhiteSpace(page.id) || !screenIds.Add(page.id))
                    throw new ArgumentException("Menu screen IDs must be unique and nonempty.");
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var paths = new HashSet<string>(StringComparer.Ordinal);
                foreach (var source in page.labels ?? Array.Empty<MenuLabelSource>())
                {
                    if (source == null || string.IsNullOrWhiteSpace(source.id) || string.IsNullOrWhiteSpace(source.path)
                        || !ids.Add(source.id) || !paths.Add(source.path) || source.path.StartsWith("/", StringComparison.Ordinal))
                        throw new ArgumentException($"Invalid or duplicate menu label on {page.id}.");
                }
                switch (page.kind)
                {
                    case "summary":
                        if (string.IsNullOrWhiteSpace(page.heading) || string.IsNullOrWhiteSpace(page.message))
                            throw new ArgumentException($"Missing summary text for {page.id}.");
                        goto case "list";
                    case "title": case "list": case "form":
                        if (page.rows == null || page.rows.Length == 0)
                            throw new ArgumentException($"Missing rows for {page.id}.");
                        break;
                    case "records":
                        if (string.IsNullOrEmpty(page.emptyKey) || string.IsNullOrEmpty(page.removeKey) ||
                            string.IsNullOrEmpty(page.backKey)) throw new ArgumentException($"Missing record labels for {page.id}.");
                        break;
                    case "panel":
                        if (string.IsNullOrWhiteSpace(page.panelPath))
                            throw new ArgumentException($"Missing panel root on {page.id}.");
                        continue;
                    case "splash":
                        if (string.IsNullOrWhiteSpace(page.heading) || string.IsNullOrWhiteSpace(page.message))
                            throw new ArgumentException($"Missing splash text on {page.id}.");
                        continue;
                    case "dialog": case "loading": case "notice":
                        continue;
                    default: throw new ArgumentException($"Unknown menu screen kind '{page.kind}'.");
                }
                if (page.kind == "form" && (page.tabs == null || page.tabs.Length == 0))
                    throw new ArgumentException($"Missing tabs for {page.id}.");
                var rowIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in page.rows ?? Array.Empty<MenuRow>())
                {
                    if (row == null || string.IsNullOrWhiteSpace(row.id) || !rowIds.Add(row.id) || string.IsNullOrEmpty(row.key))
                        throw new ArgumentException($"Missing or duplicate row on {page.id}.");
                    if (page.kind != "form") continue;
                    if (row.tab < -2 || row.tab >= page.tabs.Length)
                        throw new ArgumentException($"Unknown tab for {row.id}.");
                    switch (row.kind)
                    {
                        case "slider":
                            if (!(row.max > row.min)) throw new ArgumentException($"Empty slider range for {row.id}.");
                            break;
                        case "toggle":
                            if (string.IsNullOrEmpty(page.onKey) || string.IsNullOrEmpty(page.offKey))
                                throw new ArgumentException($"Missing switch labels for {row.id}.");
                            break;
                        case "dropdown": case "action": case "label": break;
                        default: throw new ArgumentException($"Unknown field kind for {row.id}.");
                    }
                    if (row.tab == -1 && row.kind != "action")
                        throw new ArgumentException("The footer accepts actions only.");
                }
            }
        }

        /// <summary>Optional pre-manager loading cover. Use a dedicated canvas, never a shared HUD root.</summary>
        public MenuPage CreateCover(string id, RectTransform host, IMenuResources resources)
        {
            if (!host) throw new ArgumentNullException(nameof(host));
            if (resources == null) throw new ArgumentNullException(nameof(resources));
            var spec = Array.Find(screens, s => s.id == id && s.kind == "loading");
            if (spec == null) throw new ArgumentException($"Missing loading screen '{id}'.");
            var root = UIRuntimeObjectFactory.CreateFallbackRectChild("LoadingSurface",host);
            root.gameObject.layer = host.gameObject.layer;
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.offsetMin = root.offsetMax = Vector2.zero;
            try
            {
                var page = root.gameObject.AddComponent<MenuPage>();
                page.Construct(null,null,spec,style,resources);
                return page;
            }
            catch
            {
                UnityEngine.Object.Destroy(root.gameObject);
                throw;
            }
        }

        /// <summary>Configure the instantiated view before its first OnCreate. Retains prefab lifetime and load ownership.</summary>
        public void BindPrefab<T>(UIViewConfig config, string id, IMenuResources resources, Action<T, MenuPage> bind = null)
            where T : UIViewBase
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (resources == null) throw new ArgumentNullException(nameof(resources));
            if (config.HasRuntimeBuilder || config.HasPrefabBinding)
                throw new InvalidOperationException("A view can have only one active builder.");
            var screen = Array.Find(screens, item => item.id == id)
                ?? throw new ArgumentException($"Unknown menu screen '{id}'.");
            config.preparePrefab = (manager, view) =>
            {
                if (!(view is T host) || host.TryGetComponent<MenuPage>(out _))
                    throw new InvalidOperationException($"Unexpected menu host for '{id}'.");
                var page = host.gameObject.AddComponent<MenuPage>();
                page.Construct(manager, host, screen, style, resources);
                bind?.Invoke(host, page);
            };
            if (screen.kind == "notice") config.passiveOverlay = true;
            PrepareTransitions(config);
        }

        /// <summary>Bind once, to a fresh registration for this UIManager. No prefab is loaded for this entry.</summary>
        public void Bind<T>(UIViewConfig config, string id, IMenuResources resources, Action<T, MenuPage> bind)
            where T : UIViewBase
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (resources == null) throw new ArgumentNullException(nameof(resources));
            if (bind == null) throw new ArgumentNullException(nameof(bind));
            if (config.HasRuntimeBuilder || config.HasPrefabBinding) throw new InvalidOperationException("A view can have only one active builder.");
            var screen = Array.Find(screens, item => item.id == id);
            if (screen == null) throw new ArgumentException($"Unknown menu screen '{id}'.");
            if (screen.kind == "panel" || screen.labels?.Length > 0)
                throw new ArgumentException("Use BindPrefab for screens with authored references.");
            if (screen.kind == "notice") config.passiveOverlay = true;
            config.runtimeBuilder = (manager, root) =>
            {
                var view = root.gameObject.AddComponent<T>();
                var page = root.gameObject.AddComponent<MenuPage>();
                page.Construct(manager, view, screen, style, resources);
                bind(view, page);
                return view;
            };
            config.prefab = null;
            config.resourcePath = null;
#if ZEROENGINE_ADDRESSABLES
            config.prefabReference = null;
#endif
            PrepareTransitions(config);
        }

        private static void PrepareTransitions(UIViewConfig config)
        {
            // Retain the manager's modal input policy. The page owns the visible scrim.
            config.maskColor = Color.clear;
            if (config.openAnimation == UIAnimationType.Custom) config.openAnimation = UIAnimationType.Fade;
            if (config.closeAnimation == UIAnimationType.Custom) config.closeAnimation = UIAnimationType.Fade;
        }
    }
}
