using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;
using ZeroEngine.Preview.Editor;

namespace ZeroEngine.Inspector
{
    /// <summary>Local starting point. Opening this window never enables the Inspector or changes an asset.</summary>
    internal sealed class InspectorStartWindow : EditorWindow
    {
        private string notice;
        private bool refresh;
        private InspectorAvailability last;
        private float scrollOffset;

        [MenuItem("Tools/ZeroEngine/Inspector/开始使用", false, 2100)]
        internal static void Open()
        {
            var window = GetWindow<InspectorStartWindow>();
            window.titleContent = new GUIContent("ZE Inspector");
            window.minSize = new Vector2(300, 320);
            window.Show();
        }

        private void OnEnable()
        {
            Selection.selectionChanged += RequestRefresh;
            EditorApplication.projectChanged += RequestRefresh;
        }

        private void OnDisable()
        {
            Selection.selectionChanged -= RequestRefresh;
            EditorApplication.projectChanged -= RequestRefresh;
        }

        private void RequestRefresh() => refresh = true;

        private void OnInspectorUpdate()
        {
            if (last == null || refresh || last.enabled != InspectorWorkbench.Enabled ||
                last.pending != InspectorReview.HasPendingProposal || last.editorIdle != Idle) Render();
        }

        private static bool Idle => !EditorApplication.isPlayingOrWillChangePlaymode &&
            !EditorApplication.isCompiling && !EditorApplication.isUpdating;

        public void CreateGUI()
        {
            ZeTheme.Attach(rootVisualElement);
            Render();
        }

        private void Render()
        {
            refresh = false;
            var root = rootVisualElement;
            var previous = root.Q<ScrollView>("start-scroll");
            if (previous != null) scrollOffset = previous.scrollOffset.y;
            root.Clear();
            ZeTheme.Attach(root);

            var state = last = InspectorAvailability.Read();
            string provenance = state.source == "LocalTarball" ? "本地包" : state.source;
            var shell = new ZeWindowShell("ZE Inspector", $"{state.version} · {provenance}", ZeIconType.Sliders);
            shell.tooltip = InspectorWorkbench.PackageId + " · " + state.source;
            shell.SetBadge(state.enabled ? "已启用" : "已关闭", state.enabled ? ZeTone.Success : ZeTone.Neutral);

            var scroll = shell.Q<ScrollView>(className: "ze-shell__scroll");
            if (scroll != null) scroll.name = "start-scroll";

            // 1. Session Gate Card
            var gateSection = new ZeSectionCard("会话门控", ZeCategory.Timing, ZeIconType.Sliders, expanded: true, collapsible: false);
            var sessionView = PreviewSessionView.Build(ConfigFormPreview.Declaration);
            sessionView.style.paddingLeft = 0;
            sessionView.style.paddingRight = 0;
            sessionView.style.paddingTop = 0;
            sessionView.style.paddingBottom = 4;
            gateSection.Add(sessionView);

            var toggle = ZeTheme.CreateButton(
                state.enabled ? "关闭共享 Inspector" : "启用共享 Inspector",
                () => SetEnabledForSession(state.enabled),
                state.enabled ? ZeButtonVariant.Secondary : ZeButtonVariant.Primary);
            toggle.name = "start-toggle";
            toggle.style.marginTop = 6;
            toggle.SetEnabled(state.editorIdle && !(state.pending && state.enabled));
            gateSection.Add(toggle);

            if (state.pending)
                gateSection.Add(new ZeNoticeBanner("存在待审草稿", "请先核对或放弃待审草稿；关闭会话会清空未确认的提案。", ZeTone.Warning));
            if (!string.IsNullOrEmpty(notice))
                gateSection.Add(new ZeNoticeBanner("操作提示", notice, ZeTone.Warning));
            shell.Content.Add(gateSection);

            // 2. Active Asset Workbench Section
            var selected = Selection.activeObject as ScriptableObject;
            bool available = InspectorTargets.IsAsset(selected);
            var assetSection = new ZeSectionCard("配置工作台", ZeCategory.Resource, ZeIconType.Layers, expanded: true, collapsible: false);

            if (available)
            {
                var nameLabel = new Label(selected.name) { enableRichText = false };
                nameLabel.AddToClassList("ze-text-section");
                assetSection.Add(nameLabel);

                var pathLabel = new Label(AssetDatabase.GetAssetPath(selected)) { enableRichText = false };
                pathLabel.AddToClassList("ze-text-caption");
                pathLabel.style.marginTop = 2;
                pathLabel.style.marginBottom = 8;
                assetSection.Add(pathLabel);
            }
            else
            {
                var empty = new ZeEmptyState(
                    "选择一份配置资产",
                    "在 Project 中选中任意 ScriptableObject，或从 Package Manager 导入 Studio Light 示例。",
                    ZeIconType.Sparkles);
                empty.style.marginBottom = 8;
                assetSection.Add(empty);
            }

            var actionRow = new VisualElement();
            actionRow.AddToClassList("ze-row");
            actionRow.AddToClassList("ze-row--wrap");
            actionRow.AddToClassList("ze-row--gap");

            var open = ZeTheme.CreateButton("打开调参工作台", () =>
            {
                if (!Idle || !InspectorWorkbench.Enabled || !selected || selected != Selection.activeObject ||
                    !InspectorTargets.IsAsset(selected)) { RequestRefresh(); return; }
                InspectorWorkbench.Open(selected);
            }, state.enabled ? ZeButtonVariant.Primary : ZeButtonVariant.Tonal);
            open.name = "start-open";
            open.SetEnabled(available && state.enabled && state.editorIdle);
            actionRow.Add(open);

            if (state.pending)
            {
                var review = ZeTheme.CreateButton("查看待审草稿", InspectorProposalWindow.Open, ZeButtonVariant.Tonal);
                review.name = "start-review";
                review.SetEnabled(state.editorIdle);
                actionRow.Add(review);
            }
            assetSection.Add(actionRow);
            shell.Content.Add(assetSection);

            // 3. Environment & Optional Adapters Section
            var integrationSection = new ZeSectionCard("环境与可选集成", ZeCategory.General, ZeIconType.Info, expanded: true);
            string commandStatus = state.connector switch
            {
                "absent" => "未安装（可纯手动调参、审阅、保存与撤销）",
                "unsupported" => $"{state.pipelineVersion} 未验证（适配器面向 1.0.1+ 稳定 1.x）",
                "adapter-missing" => $"{state.pipelineVersion} 已安装，适配器未加载",
                _ => $"{state.pipelineVersion} 适配器已加载（支持 ze.inspector 只读/起草命令）"
            };
            integrationSection.Add(BuildInfoRow("Pipeline", commandStatus));
            integrationSection.Add(BuildInfoRow("Odin", state.odinAdapterLoaded ? "适配器已加载（兼容 OdinEditor 与 PropertyTree）" : "未安装（原生 UI Toolkit 路径完全可用）"));
            integrationSection.Add(BuildInfoRow("Unity", state.unityVersion));
            shell.Content.Add(integrationSection);

            shell.FooterStatus = state.editorIdle ? "编辑器空闲 · 打开此窗口不会修改任何资产" : "编辑器忙碌中，请稍候";
            root.Add(shell);

            if (scroll != null && scrollOffset > 0)
                scroll.schedule.Execute(() => scroll.scrollOffset = new Vector2(0, scrollOffset));
        }

        private static VisualElement BuildInfoRow(string key, string value)
        {
            var row = new VisualElement();
            row.AddToClassList("ze-row");
            row.style.marginBottom = 4;
            var k = new Label(key) { enableRichText = false };
            k.AddToClassList("ze-text-muted");
            k.style.width = 64;
            k.style.flexShrink = 0;
            var v = new Label(value) { enableRichText = false };
            v.AddToClassList("ze-text-caption");
            v.style.flexGrow = 1;
            row.Add(k);
            row.Add(v);
            return row;
        }

        private void SetEnabledForSession(bool wasEnabled)
        {
            if (!Idle || wasEnabled != InspectorWorkbench.Enabled || (wasEnabled && InspectorReview.HasPendingProposal))
            {
                RequestRefresh();
                return;
            }
            notice = null;
            try { ConfigFormPreview.SetUserEnabled(!wasEnabled); }
            catch (Exception ex) { notice = ex.Message; }
            Render();
        }
    }
}
