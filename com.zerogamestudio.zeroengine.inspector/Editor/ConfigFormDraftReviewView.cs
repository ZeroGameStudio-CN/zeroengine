using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Inspector
{
    internal static class ConfigFormDraftReviewView
    {
        internal static VisualElement Build(ConfigFormValueDraft session, IReadOnlyList<ConfigFormValueDraft.Change> changes,
            Action edit, Action recheck, Action confirm, Action<ConfigFormValueDraft.Change> acceptSource,
            Action<ConfigFormValueDraft.Change> revertDraft)
        {
            var pane = new VisualElement { name = "draft-review-panel" };
            pane.AddToClassList("cfg-draft-review");

            var header = new VisualElement();
            header.AddToClassList("cfg-pane-header");
            var title = new Label($"本次草稿 · {changes.Count} 项改动") { enableRichText = false };
            title.AddToClassList("cfg-pane-title");
            header.Add(title);
            var recheckBtn = ZeTheme.CreateButton("重新核对", recheck, ZeButtonVariant.Secondary, small: true);
            recheckBtn.name = "draft-recheck";
            header.Add(recheckBtn);
            pane.Add(header);

            var scroll = new ScrollView { name = "draft-changes", horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.AddToClassList("cfg-value-scroll");
            pane.Add(scroll);

            foreach (var change in changes)
            {
                VisualElement card;
                if (change.Structured)
                {
                    card = new VisualElement { tooltip = change.Path };
                    card.AddToClassList("ze-diff");
                    ZeTheme.AttachContainerScope(card, ZeDiffCard.StackedThresholdWidth, "ze-diff--stacked");

                    var heading = new VisualElement();
                    heading.AddToClassList("ze-diff__header");
                    var meta = new VisualElement();
                    meta.AddToClassList("ze-diff__meta");
                    var label = new Label(change.Label) { enableRichText = false };
                    label.AddToClassList("ze-diff__field");
                    meta.Add(label);
                    var group = new Label(change.Group) { enableRichText = false };
                    group.AddToClassList("ze-diff__context");
                    meta.Add(group);
                    heading.Add(meta);
                    if (!change.Conflict)
                    {
                        var rev = ZeTheme.CreateButton("撤回此项", () => revertDraft(change), ZeButtonVariant.Secondary, small: true, "恢复这个字段的原值，保留其他草稿");
                        rev.name = "draft-revert-field";
                        heading.Add(rev);
                    }
                    card.Add(heading);

                    AddDifferences(card, session, change);
                    var details = new Foldout { text = "完整字段", value = false };
                    details.RegisterValueChangedCallback(evt =>
                    {
                        if (evt.target != details || !evt.newValue || details.contentContainer.childCount != 0) return;
                        var sides = new VisualElement();
                        sides.AddToClassList("ze-diff__values");
                        sides.Add(Detail(session.Baseline, change.Path, "原值", proposed: false));
                        sides.Add(Detail(session.Data, change.Path, "草稿", proposed: true));
                        details.Add(sides);
                    });
                    card.Add(details);
                }
                else
                {
                    card = InspectorValueComparison.BuildCard(
                        change.Label,
                        change.Group,
                        change.Signature,
                        change.Before,
                        change.After,
                        change.Conflict ? null : () => revertDraft(change));
                    card.tooltip = change.Path;
                }

                if (change.Conflict)
                {
                    var conflictBanner = new ZeNoticeBanner(
                        "源资产已变更",
                        $"磁盘或外部对象当前值为 {change.Current}。",
                        ZeTone.Warning,
                        actionLabel: "此字段采用源值",
                        onAction: () => acceptSource(change));
                    conflictBanner.style.marginTop = 8;
                    var acceptBtn = conflictBanner.Q<Button>();
                    if (acceptBtn != null)
                    {
                        acceptBtn.name = "draft-accept-source";
                        acceptBtn.tooltip = "放弃该字段的草稿，保留其他字段的改动";
                    }
                    card.Add(conflictBanner);
                }
                scroll.Add(card);
            }

            var footer = new VisualElement();
            footer.AddToClassList("cfg-pane-footer");
            var backBtn = ZeTheme.CreateButton("返回调参", edit, ZeButtonVariant.Secondary);
            backBtn.name = "draft-back";
            footer.Add(backBtn);

            var save = ZeTheme.CreateButton($"确认保存 {changes.Count} 项", confirm, ZeButtonVariant.Primary);
            save.name = "draft-confirm";
            save.SetEnabled(changes.Count != 0 && !changes.Any(change => change.Conflict));
            footer.Add(save);
            pane.Add(footer);
            return pane;
        }

        private static void AddDifferences(VisualElement card, ConfigFormValueDraft session, ConfigFormValueDraft.Change change)
        {
            var table = new VisualElement { name = "draft-leaf-diff" };
            table.AddToClassList("cfg-diff-table");
            card.Add(table);
            var header = new VisualElement();
            header.AddToClassList("cfg-diff-line");
            header.Add(Cell("位置", null, "cfg-diff-path"));
            header.Add(Cell("原值", null, "cfg-diff-before"));
            header.Add(Cell("草稿", null, "cfg-diff-after"));
            header.AddToClassList("cfg-diff-columns");
            table.Add(header);
            int shown = 0;
            var next = ZeTheme.CreateButton("显示更多改动", null, ZeButtonVariant.Ghost, small: true);
            next.name = "draft-more-differences";
            next.clicked += Append;
            next.AddToClassList("cfg-accept-source");
            card.Add(next);
            Append();

            void Append()
            {
                using var prior = session.Baseline.FindProperty(change.Path);
                using var after = session.Data.FindProperty(change.Path);
                var rows = ConfigFormPropertyDiff.Page(prior, after, shown, 6, out bool more);
                foreach (var row in rows)
                {
                    var line = new VisualElement();
                    line.AddToClassList("cfg-diff-line");
                    line.Add(Cell(row.Label, null, "cfg-diff-path"));
                    line.Add(Cell(row.Before, row.BeforeDetail, "cfg-diff-before"));
                    line.Add(Cell(row.After, row.AfterDetail, "cfg-diff-after"));
                    table.Add(line);
                }
                shown += rows.Count;
                if (shown == 0) table.Add(new Label("此字段的序列化内容有变化，请展开完整字段核对。"));
                next.style.display = more ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        private static Label Cell(string value, string detail, string style)
        {
            var cell = new Label(value) { tooltip = detail ?? value, enableRichText = false };
            cell.AddToClassList(style);
            return cell;
        }

        private static VisualElement Detail(SerializedObject source, string path, string caption, bool proposed)
        {
            using var property = source.FindProperty(path);
            var cell = new VisualElement();
            cell.AddToClassList("ze-diff__cell");
            if (proposed) cell.AddToClassList("ze-diff__cell--proposed");
            if (property == null) return cell;
            var field = new PropertyField { bindingPath = path, label = caption };
            cell.Add(field);
            field.SetEnabled(false);
            cell.Bind(source);
            return cell;
        }
    }
}
