using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Inspector
{
    internal sealed class InspectorProposalWindow : EditorWindow
    {
        private string shownId;
        private string status;
        private bool failed, needsRefresh;

        [MenuItem("Tools/ZeroEngine/Inspector/审阅 Agent 草稿", false, 2122)]
        internal static void Open()
        {
            var view = GetWindow<InspectorProposalWindow>();
            view.titleContent = new GUIContent("草稿审阅");
            view.minSize = new Vector2(280, 268);
            view.Show();
        }

        public void CreateGUI()
        {
            ZeTheme.Attach(rootVisualElement);
            Render();
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += Recheck;
            EditorApplication.projectChanged += Recheck;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= Recheck;
            EditorApplication.projectChanged -= Recheck;
        }

        private void OnFocus()
        {
            if (rootVisualElement.ClassListContains(ZeTheme.RootClass) && shownId != InspectorReview.PendingId)
                Render();
            else Recheck();
        }

        private void Recheck() => needsRefresh = true;

        private void OnInspectorUpdate()
        {
            if (needsRefresh || shownId != InspectorReview.PendingId) Render();
        }

        private void Render()
        {
            needsRefresh = false;
            var plan = InspectorReview.Current;
            if (plan != null && plan.id != shownId) status = null;
            shownId = plan?.id;

            var root = rootVisualElement;
            // A replacement gets fresh controls. A queued click on an old button can
            // only reference its original immutable proposal ID.
            root.Clear();
            ZeTheme.Attach(root);

            var shell = new ZeWindowShell(plan?.name ?? "配置改动审阅", InspectorReview.Source ?? "本次会话", ZeIconType.Compare);
            if (plan != null) shell.SetBadge("1 项待审", ZeTone.Warning);

            var scroll = shell.Q<ScrollView>(className: "ze-shell__scroll");
            if (scroll != null) scroll.name = "proposal-scroll";

            string issue = plan == null ? null : InspectorReview.Check(plan.id);
            string recovery = ConfigFormWriteGuard.IsRecovery(status) ? status :
                ConfigFormWriteGuard.IsRecovery(issue) ? issue : null;
            if (recovery != null)
                shell.Content.Add(ConfigFormWriteGuard.Notice(recovery));
            else if (!string.IsNullOrEmpty(status))
                shell.Content.Add(new ZeNoticeBanner(failed ? "审阅未完成" : "审阅状态", status, failed ? ZeTone.Warning : ZeTone.Success));

            if (plan == null)
            {
                if (string.IsNullOrEmpty(status))
                {
                    shell.Content.Add(new ZeEmptyState(
                        InspectorWorkbench.Enabled ? "暂无待审草稿" : "共享 Inspector 已关闭",
                        InspectorWorkbench.Enabled
                            ? "登记可编辑字段后，可由本地演示或 Agent 按原值起草一项单字段修改。"
                            : "请在「开始使用」窗口启用共享 Inspector 后再审阅提案。",
                        ZeIconType.Compare));
                }
                root.Add(shell);
                return;
            }

            string fieldTitle = issue == null ? InspectorReview.Label : plan.field;
            string contextLine = string.IsNullOrEmpty(InspectorReview.Path) ? plan.field : $"{InspectorReview.Path} · {plan.field}";
            var diffCard = InspectorValueComparison.BuildCard(fieldTitle, contextLine, InspectorReview.PendingSignature, plan.before, plan.after);
            diffCard.tooltip = plan.field;
            shell.Content.Add(diffCard);

            if (issue == null)
                shell.Content.Add(new ZeNoticeBanner("安全落盘保护", "仅保存此字段。写入后会校验回读，支持 Unity 原生 Ctrl+Z 撤销。", ZeTone.Info));
            else if (recovery == null)
                shell.Content.Add(new ZeNoticeBanner("提案已失效或不可写入", issue, ZeTone.Warning));

            string id = plan.id;
            var reject = ZeTheme.CreateButton("放弃草稿", () => Decide(id, false), ZeButtonVariant.Secondary);
            reject.name = "proposal-discard";
            shell.AddFooterAction(reject);

            var save = ZeTheme.CreateButton("确认并保存 1 项", () => Decide(id, true), ZeButtonVariant.Primary);
            save.name = "proposal-apply";
            save.SetEnabled(issue == null);
            shell.AddFooterAction(save);

            shell.FooterStatus = issue == null ? "核对前后值后确认落盘" : "请先处理上方提示";
            root.Add(shell);
        }

        internal void Decide(string id, bool accept)
        {
            if (string.IsNullOrEmpty(id) || id != shownId || id != InspectorReview.PendingId)
            {
                if (shownId != InspectorReview.PendingId) Render();
                return;
            }

            string name = InspectorReview.Current.name;
            try
            {
                if (accept)
                {
                    string value = InspectorReview.Accept(id);
                    status = $"{name} 已保存。回读值为 {value}。可用 Unity 撤销。";
                }
                else
                {
                    InspectorReview.Reject(id);
                    status = "已放弃草稿，未保存改动。";
                }
                failed = false;
            }
            catch (Exception ex)
            {
                status = ex.Message;
                failed = true;
            }
            Render();
        }
    }
}
