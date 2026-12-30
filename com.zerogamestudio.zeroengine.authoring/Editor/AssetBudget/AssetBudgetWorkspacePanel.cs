using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.AssetBudget
{
    [EditorWorkspacePanelProvider("zeroengine.asset-budget")]
    public sealed class AssetBudgetWorkspacePanelProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId) =>
            string.Equals(panelId, "asset-budget", StringComparison.Ordinal) ? new AssetBudgetWorkspacePanel() : null;
    }

    internal sealed class AssetBudgetWorkspacePanel : IEditorWorkspaceVisualElementPanel, IEditorWorkspaceFullWidthPanel
    {
        private static readonly string[] CategoryTabs =
        {
            "全部", "RGBA32", "Readable贴图", "2D Mip", "网格", "长音效", "大字体", "死自发光",
            "URP变体", "DX12", "IL2CPP", "动态TMP", "NPOT", "Lightmap", "Mono爆音", "相位损失", "PBR色域"
        };

        private AssetBudgetProfile _profile;
        private AssetBudgetReport _report;
        private int _categoryFilter = -1;
        private string _statusMessage = "请选择或创建 AssetBudgetProfile，然后执行只读扫描。";
        private VisualElement _resultHost;
        private ZeNoticeBanner _statusBanner;
        private Button _scanBtn, _newBtn;

        public float RefreshInterval => 0f;
        public void Deactivate() => _resultHost = null;
        public void Tick(EditorWorkspacePanelContext context, double t) { }
        public void OnGUI(EditorWorkspacePanelContext context) { }
        public void Dispose() => _resultHost = null;

        public void Activate(EditorWorkspacePanelContext context)
        {
            if (_profile == null && AssetDatabase.FindAssets("t:AssetBudgetProfile").FirstOrDefault() is { Length: > 0 } guid)
                _profile = AssetDatabase.LoadAssetAtPath<AssetBudgetProfile>(AssetDatabase.GUIDToAssetPath(guid));
        }

        public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
        {
            var root = new VisualElement { style = { flexGrow = 1, flexDirection = FlexDirection.Column, minHeight = 0, paddingLeft = 10, paddingRight = 10, paddingTop = 8, paddingBottom = 8 } };
            ZeTheme.Attach(root);

            var top = new ZeSectionCard("ZeroEngine 资源与内存预算审计", ZeCategory.Resource, ZeIconType.Database, true, false);
            var bar = new VisualElement(); bar.AddToClassList("ze-row"); bar.AddToClassList("ze-row--wrap");
            var field = new ObjectField("预算配置档") { objectType = typeof(AssetBudgetProfile), allowSceneObjects = false, value = _profile, style = { flexGrow = 1, marginRight = 6 } };
            field.RegisterValueChangedCallback(e => { _profile = e.newValue as AssetBudgetProfile; SyncHeaderButtons(); });
            _newBtn = ZeTheme.CreateButton("新建配置档", () => CreateProfile(field), ZeButtonVariant.Secondary, true); _newBtn.style.marginRight = 6;
            _scanBtn = ZeTheme.CreateButton("扫描（只读）", RunScan, ZeButtonVariant.Primary, true);
            bar.Add(field); bar.Add(_newBtn); bar.Add(_scanBtn);
            top.Add(bar);

            _statusBanner = new ZeNoticeBanner(_statusMessage, null, ZeTone.Info) { style = { marginTop = 6 } };
            top.Add(_statusBanner);
            root.Add(top);

            var scroll = new ScrollView(ScrollViewMode.Vertical) { style = { flexGrow = 1, minHeight = 0 } };
            _resultHost = scroll.contentContainer;
            root.Add(scroll);
            SyncHeaderButtons();
            RenderReport();
            return root;
        }

        private void SyncHeaderButtons()
        {
            if (_scanBtn != null) _scanBtn.SetEnabled(_profile != null);
            if (_newBtn != null) _newBtn.style.display = _profile == null ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void CreateProfile(ObjectField field)
        {
            string path = EditorUtility.SaveFilePanelInProject("创建 AssetBudgetProfile", "AssetBudgetProfile", "asset", "选择资源预算配置档保存路径");
            if (string.IsNullOrEmpty(path)) return;
            var created = ScriptableObject.CreateInstance<AssetBudgetProfile>();
            AssetDatabase.CreateAsset(created, path); AssetDatabase.SaveAssets();
            _profile = created; field.SetValueWithoutNotify(_profile);
            _statusMessage = "已创建默认配置档：" + path;
            SyncHeaderButtons(); RenderReport();
        }

        private void RunScan()
        {
            if (_profile == null) return;
            _report = AssetBudgetScanner.Scan(_profile);
            _statusMessage = $"扫描完成：发现 {_report.findings.Count} 项，预计可省显存 {_report.totalEstVramSavedBytes / 1048576.0:F2} MiB / CPU 内存 {_report.totalEstCpuRamSavedBytes / 1048576.0:F2} MiB / 磁盘 {_report.totalEstDiskSavedBytes / 1048576.0:F2} MiB。";
            RenderReport();
        }

        private void RenderReport()
        {
            _statusBanner?.SetContent(_statusMessage);
            if (_resultHost == null) return;
            _resultHost.Clear();
            if (_report == null) { _resultHost.Add(new ZeEmptyState("等待扫描", "点击上方「扫描（只读）」执行预算审计。", ZeIconType.Database)); return; }

            int safeCount = _report.findings.Count(f => f.autoFixSafe);
            var actions = new VisualElement { style = { marginBottom = 6 } }; actions.AddToClassList("ze-row"); actions.AddToClassList("ze-row--wrap");
            var fixBtn = ZeTheme.CreateButton($"应用安全项自动修复 ({safeCount})", () =>
            {
                if (!EditorUtility.DisplayDialog("确认批量安全修复", $"即将修改 {safeCount} 个标记为自动安全的资源导入设置（不改法线贴图、像素 Point 贴图与 m_IsReadable）。是否继续？", "确认修复", "取消")) return;
                int applied = AssetBudgetFixer.ApplySafeFixes(_report.findings);
                _report = AssetBudgetScanner.Scan(_profile);
                _statusMessage = $"已安全修复 {applied} 项并重新扫描，剩余 {_report.findings.Count} 项。";
                RenderReport();
            }, ZeButtonVariant.Primary, true);
            fixBtn.SetEnabled(safeCount > 0); fixBtn.style.marginRight = 6;
            var exportBtn = ZeTheme.CreateButton("导出 JSON 报告", () =>
            {
                string path = EditorUtility.SaveFilePanel("导出资源预算报告", "", "asset-budget-report.json", "json");
                if (string.IsNullOrEmpty(path)) return;
                File.WriteAllText(path, JsonUtility.ToJson(_report, true));
                _statusMessage = "已导出报告：" + path; _statusBanner?.SetContent(_statusMessage);
            }, ZeButtonVariant.Secondary, true);
            actions.Add(fixBtn); actions.Add(exportBtn); _resultHost.Add(actions);

            var chips = new VisualElement { style = { marginBottom = 6 } }; chips.AddToClassList("ze-row"); chips.AddToClassList("ze-row--wrap");
            for (int i = 0; i < CategoryTabs.Length; i++)
            {
                int filterVal = i - 1;
                var chip = ZeTheme.CreateButton(CategoryTabs[i], () => { _categoryFilter = filterVal; RenderReport(); },
                    _categoryFilter == filterVal ? ZeButtonVariant.Tonal : ZeButtonVariant.Ghost, true);
                chip.style.marginRight = 4; chip.style.marginBottom = 4; chips.Add(chip);
            }
            _resultHost.Add(chips);

            foreach (var f in _report.findings)
            {
                if (_categoryFilter >= 0 && (int)f.category != _categoryFilter) continue;
                string assetPath = f.assetPath;
                var card = new VisualElement { style = { paddingLeft = 8, paddingRight = 8, paddingTop = 5, paddingBottom = 5, marginBottom = 4, borderBottomWidth = 1, borderBottomColor = new Color(0.5f, 0.5f, 0.5f, 0.16f) } };
                var top = new VisualElement(); top.AddToClassList("ze-row");
                var b = ZeTheme.CreateBadge(f.category.ToString(), f.autoFixSafe ? ZeTone.Success : ZeTone.Warning); b.style.marginRight = 6;
                top.Add(b);
                top.Add(new Label(assetPath) { enableRichText = false, style = { flexGrow = 1, overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis } });
                top.Add(ZeTheme.CreateButton("定位", () => { var obj = AssetDatabase.LoadMainAssetAtPath(assetPath); if (obj) EditorGUIUtility.PingObject(obj); }, ZeButtonVariant.Ghost, true));
                card.Add(top);
                card.Add(new Label($"{f.detail} | 建议：{f.recommendedAction}") { enableRichText = false, style = { fontSize = 11, opacity = 0.72f, whiteSpace = WhiteSpace.Normal, marginTop = 2 } });
                _resultHost.Add(card);
            }
        }
    }
}
