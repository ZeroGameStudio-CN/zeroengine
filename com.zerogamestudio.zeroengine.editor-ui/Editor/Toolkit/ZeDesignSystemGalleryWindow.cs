using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Interactive showcase & visual QA workbench for the ZeroEngine Editor UI 2.0 Design System.
    /// Allows live switching between Dark/Light themes and Narrow/Medium/Wide breakpoints while exercising
    /// every shared UI Toolkit component.
    /// </summary>
    public sealed class ZeDesignSystemGalleryWindow : EditorWindow
    {
        private sealed class DemoAssetRow
        {
            public string Name;
            public string Category;
            public float MemoryMb;
            public string Status;
        }

        private static readonly ZePickerOption[] DemoPickerOptions =
        {
            new("DamageOnHitboxActionData", "碰撞箱动作伤害", "DamageOnHitboxActionData", "战斗", "damage hitbox 伤害", ZeTone.Danger),
            new("AttackMovementData", "攻击位移", "AttackMovementData", "运动", "move dash lunge 位移", ZeTone.Accent),
            new("AfterImageData", "残影特效", "AfterImageData", "表现", "vfx trail echo 残影", ZeTone.Info),
            new("WeaponChargeData", "武器蓄力", "WeaponChargeData", "时序", "charge hold 蓄力", ZeTone.Warning),
            new("StaminaUsageData", "体力消耗", "StaminaUsageData", "资源", "cost energy 体力", ZeTone.Success),
            new("ParryData", "弹反判定", "ParryData", "战斗", "counter deflect 弹反", ZeTone.Danger),
            new("SuperArmorData", "霸体窗口", "SuperArmorData", "战斗", "poise hyperarmor 霸体", ZeTone.Danger),
            new("WeaponMagazineData", "武器弹匣", "WeaponMagazineData", "资源", "ammo reload 弹药", ZeTone.Success),
        };

        private static readonly DemoAssetRow[] DemoTableRows =
        {
            new() { Name = "Hero_Slash_Atlas.png", Category = "Texture", MemoryMb = 16.4f, Status = "超标" },
            new() { Name = "Boss_Arena_Lightmap.exr", Category = "Texture", MemoryMb = 24.8f, Status = "超标" },
            new() { Name = "Combat_BGM_Loop.wav", Category = "Audio", MemoryMb = 8.2f, Status = "复核" },
            new() { Name = "UI_Icons_Shared.png", Category = "Texture", MemoryMb = 2.1f, Status = "正常" },
            new() { Name = "DualBlade_Mesh.fbx", Category = "Mesh", MemoryMb = 1.4f, Status = "正常" },
            new() { Name = "VFX_BloodSplash_Sheet.png", Category = "Texture", MemoryMb = 6.5f, Status = "复核" },
        };

        private bool _previewDark;
        private int _forcedViewportIndex; // 0 = Auto, 1 = Narrow (380), 2 = Medium (580), 3 = Wide (920)
        private ZeWindowShell _shell;
        private ZeVirtualTable<DemoAssetRow> _table;
        private Label _pickedLabel;

        [MenuItem("Tools/ZeroEngine/Editor UI/Design System Gallery", false, 900)]
        public static ZeDesignSystemGalleryWindow Open()
        {
            var window = GetWindow<ZeDesignSystemGalleryWindow>("ZE Design System 2.0");
            window.minSize = new Vector2(340f, 460f);
            window.Show();
            return window;
        }

        private void OnEnable()
        {
            _previewDark = EditorGUIUtility.isProSkin;
        }

        public void CreateGUI()
        {
            BuildGallery(rootVisualElement, _previewDark, _forcedViewportIndex);
        }

        /// <summary>Builds the full interactive gallery into any root container (also reusable by tests/previews).</summary>
        public void BuildGallery(VisualElement host, bool darkTheme, int viewportIndex = 0)
        {
            _previewDark = darkTheme;
            _forcedViewportIndex = viewportIndex;

            host.Clear();
            ZeTheme.Attach(host, isDarkOverride: _previewDark);
            ApplyViewportOverride(host);

            _shell = new ZeWindowShell(
                "ZeroEngine Design System",
                "统一 UI Toolkit 底座 · 10 项商业级共享控件",
                ZeIconType.Sparkles);
            _shell.SetBadge("v2.0 Preview", ZeTone.Accent);

            var themeSwitch = new ZeSegmentedControl(new[] { "深色", "浅色" }, _previewDark ? 0 : 1, minWidthPerOption: 42f);
            themeSwitch.style.width = 104;
            themeSwitch.SelectionChanged += idx =>
            {
                _previewDark = idx == 0;
                ZeTheme.SetTheme(host, _previewDark);
                host.MarkDirtyRepaint();
                _shell.FooterStatus = _previewDark ? "当前主题：深色 (Dark)" : "当前主题：浅色 (Light)";
            };
            _shell.AddHeaderAction(themeSwitch);

            var vpSwitch = new ZeSegmentedControl(new[] { "自适应", "窄 380", "中 580", "宽 920" }, _forcedViewportIndex, minWidthPerOption: 46f);
            vpSwitch.style.minWidth = 220;
            vpSwitch.style.marginRight = 8;
            vpSwitch.style.marginBottom = 4;
            vpSwitch.SelectionChanged += idx =>
            {
                _forcedViewportIndex = idx;
                ApplyViewportOverride(host);
            };
            _shell.AddToolbarElement(vpSwitch);

            var searchBar = new ZeSearchBar("筛选下方资源表或按 Ctrl+F 聚焦…");
            searchBar.style.minWidth = 200;
            searchBar.AddFilterChip("over", "仅看超标");
            searchBar.AddFilterChip("tex", "仅贴图");
            searchBar.BindShortcut(host);
            _shell.AddToolbarElement(searchBar);

            // 1. Banners
            _shell.Content.Add(new ZeNoticeBanner(
                "全仓统一 UI Toolkit 底座已就绪",
                "所有新工具与旗舰插件共享 Token、响应式断点与 Painter2D 矢量控件；Odin 混合场景保留隔离桥接。",
                ZeTone.Info,
                actionLabel: "打开组件选择器",
                onAction: () => OpenDemoPicker(host),
                dismissible: true));

            // 2. Interactive Form Controls Section
            var controlsSection = new ZeSectionCard("核心调参控件", ZeCategory.Timing, ZeIconType.Sliders, expanded: true);
            controlsSection.SetCount(5, ZeTone.Accent);

            var meter = new ZeMeterSlider("击杀阈值", 0f, 100f, 25f, "%");
            meter.ValueChanged += v => _shell.FooterStatus = $"击杀阈值 -> {v.ToString("0.#", CultureInfo.InvariantCulture)} %";
            controlsSection.Add(meter);

            var range = new ZeRangeSlider("暴击区间", 0f, 100f, new Vector2(18f, 62f), "°");
            range.ValueChanged += v => _shell.FooterStatus = $"暴击区间 -> [{v.x:0.#}, {v.y:0.#}]";
            controlsSection.Add(range);

            var modeSeg = new ZeSegmentedControl(new[] { "Soft", "Rim", "Spot", "Custom" }, 1, "灯光模式");
            modeSeg.SelectionChanged += i => _shell.FooterStatus = $"灯光模式 -> {modeSeg.SelectedOption}";
            controlsSection.Add(modeSeg);

            var pad = new ZePad2D("击退与瞄准偏移", new Vector2(-2f, -2f), new Vector2(2f, 2f), new Vector2(0.45f, 0.30f), "m");
            pad.ValueChanged += v => _shell.FooterStatus = $"二维偏移 -> ({v.x:0.##}, {v.y:0.##})";
            controlsSection.Add(pad);

            var pickerRow = new VisualElement();
            pickerRow.AddToClassList("ze-row");
            pickerRow.AddToClassList("ze-row--gap");
            var openPickerBtn = ZeTheme.CreateButton("＋ 添加技能 / 武器组件 (模糊搜索)", null, ZeButtonVariant.Tonal);
            openPickerBtn.clicked += () => OpenDemoPicker(openPickerBtn);
            pickerRow.Add(openPickerBtn);
            _pickedLabel = new Label("未选择组件") { enableRichText = false };
            _pickedLabel.AddToClassList("ze-text-caption");
            pickerRow.Add(_pickedLabel);
            controlsSection.Add(pickerRow);

            _shell.Content.Add(controlsSection);

            // 3. Diff Review Section
            var diffSection = new ZeSectionCard("安全草稿审阅 (Diff Card)", ZeCategory.Combat, ZeIconType.Compare, expanded: true);
            diffSection.SetBadgeText("2 项待审", ZeTone.Warning);
            diffSection.Add(new ZeDiffCard(
                "击杀触发阈值",
                "0.15",
                "0.25",
                contextPath: "Skill_4_2 · 暴食之血 II / 触发条件",
                deltaText: "+0.10",
                deltaTone: ZeTone.Accent,
                onRevert: () => _shell.FooterStatus = "已撤回：击杀触发阈值"));
            diffSection.Add(new ZeDiffCard(
                "攻击连段说明",
                "两段斩击，第二段附带轻度击退。",
                "三段连斩，末段命中恢复 12% 体力并触发 0.15s 霸体窗口与残影拖尾效果。",
                contextPath: "Weapon_DualBlade · 双刃·改 / 描述",
                deltaText: "文本变更",
                deltaTone: ZeTone.Info,
                onRevert: () => _shell.FooterStatus = "已撤回：攻击连段说明"));
            _shell.Content.Add(diffSection);

            // 4. Virtual Sortable Table Section
            var tableSection = new ZeSectionCard("虚拟滚动资源审计表 (Virtual Table)", ZeCategory.Resource, ZeIconType.Layers, expanded: true);
            var columns = new[]
            {
                new ZeTableColumn<DemoAssetRow>("name", "资源名称", r => r.Name, flexGrow: 2.2f),
                new ZeTableColumn<DemoAssetRow>("cat", "类型", r => r.Category, width: 72f, muted: true),
                new ZeTableColumn<DemoAssetRow>("mem", "显存 (MB)", r => r.MemoryMb.ToString("0.0", CultureInfo.InvariantCulture), width: 84f, rightAlign: true,
                    comparer: (a, b) => a.MemoryMb.CompareTo(b.MemoryMb)),
                new ZeTableColumn<DemoAssetRow>("status", "状态", r => r.Status, width: 64f,
                    makeCell: () =>
                    {
                        var wrap = new VisualElement();
                        wrap.style.justifyContent = Justify.Center;
                        wrap.style.alignItems = Align.FlexEnd;
                        wrap.Add(ZeTheme.CreateBadge(string.Empty));
                        return wrap;
                    },
                    bindCell: (cell, row) =>
                    {
                        var badge = cell.Q<Label>();
                        badge.text = row.Status;
                        var tone = row.Status == "超标" ? ZeTone.Danger : row.Status == "复核" ? ZeTone.Warning : ZeTone.Success;
                        ZeTheme.ApplyToneModifier(badge, "ze-badge", tone);
                    })
            };

            _table = new ZeVirtualTable<DemoAssetRow>(columns, rowHeight: 28f);
            _table.style.height = 204;
            _table.SetItems(DemoTableRows);
            _table.SortBy(2, descending: true, notify: false);
            _table.SelectionChanged += row => _shell.FooterStatus = $"选中资源：{row.Name} ({row.MemoryMb:0.0} MB · {row.Status})";
            tableSection.Add(_table);
            _shell.Content.Add(tableSection);

            void RefreshTableFilter()
            {
                string q = searchBar.Value.Trim();
                bool onlyOver = searchBar.IsFilterChipActive("over");
                bool onlyTex = searchBar.IsFilterChipActive("tex");
                var filtered = DemoTableRows.Where(r =>
                    (!onlyOver || r.Status == "超标") &&
                    (!onlyTex || r.Category == "Texture") &&
                    (q.Length == 0 || r.Name.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                     r.Category.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                     r.Status.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                _table.SetItems(filtered);
                searchBar.SetMatchCount(filtered.Count, DemoTableRows.Length);
            }

            searchBar.QueryChanged += _ => RefreshTableFilter();
            searchBar.FilterChipToggled += (_, _) => RefreshTableFilter();
            RefreshTableFilter();

            // 5. Empty State preview
            var emptySection = new ZeSectionCard("空状态与引导卡 (Empty State)", ZeCategory.Media, ZeIconType.None, expanded: false);
            emptySection.Add(new ZeEmptyState(
                "尚未编排此脚本的类型布局",
                "拖拽字段分组即可保存为跨资产复用的模板，零代码侵入且随时可切回原版 Inspector。",
                ZeIconType.Sparkles,
                "创建首个模板",
                () => _shell.FooterStatus = "触发：创建首个模板"));
            _shell.Content.Add(emptySection);

            _shell.FooterStatus = "就绪 · 点击各组件、拖动滑条/2D 坐标或切换深浅色与宽度断点体验效果";
            _shell.AddFooterAction(ZeTheme.CreateButton("重置筛选", () =>
            {
                searchBar.SetValueWithoutNotify(string.Empty);
                searchBar.SetFilterChipActive("over", false, notify: false);
                searchBar.SetFilterChipActive("tex", false, notify: false);
                RefreshTableFilter();
            }, ZeButtonVariant.Ghost));
            _shell.AddFooterAction(ZeTheme.CreateButton("确认保存 2 项", () =>
            {
                _shell.FooterStatus = "演示：已确认保存 2 项草稿（无实际文件写入）";
            }, ZeButtonVariant.Primary));

            host.Add(_shell);
        }

        private void OpenDemoPicker(VisualElement anchor)
        {
            ZeTypePickerPopup.OpenBelow(anchor, DemoPickerOptions, option =>
            {
                if (_pickedLabel != null)
                    _pickedLabel.text = $"已选：{option.DisplayName} ({option.SecondaryText}) · [{option.Category}]";
                if (_shell != null)
                    _shell.FooterStatus = $"选择器返回：{option.DisplayName}";
            });
        }

        private void ApplyViewportOverride(VisualElement host)
        {
            switch (_forcedViewportIndex)
            {
                case 1:
                    ZeTheme.SetLockedWidth(host, 380f);
                    break;
                case 2:
                    ZeTheme.SetLockedWidth(host, 580f);
                    break;
                case 3:
                    ZeTheme.SetLockedWidth(host, 920f);
                    break;
                default:
                    ZeTheme.SetLockedWidth(host, null);
                    break;
            }
        }
    }
}
