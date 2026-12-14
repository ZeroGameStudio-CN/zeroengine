using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Inspector
{
    internal sealed class ConfigFormChangeWindow : EditorWindow
    {
        private const string Menu = "Assets/对照配置并审查改动";
        [SerializeField] private ScriptableObject[] targets = Array.Empty<ScriptableObject>();

        private readonly HashSet<ScriptableObject> included = new();
        private InspectorSampleLabels sampleLabels;
        private ConfigFormField[] fields = Array.Empty<ConfigFormField>();
        [SerializeField] private ConfigFormChangeSet changes;
        private int selectedField;
        private string proposal = string.Empty;
        private string feedback;
        private bool error;

        [MenuItem(Menu, false, 2120)]
        private static void OpenProjectSelection() => Open(Selection.objects.OfType<ScriptableObject>().ToArray());

        [MenuItem(Menu, true)]
        private static bool CanOpenProjectSelection() =>
            !EditorApplication.isPlayingOrWillChangePlaymode &&
            Selection.objects.All(asset => asset is ScriptableObject) &&
            ConfigFormChangeReview.CanCompare(Selection.objects.OfType<ScriptableObject>().ToArray());

        [MenuItem("Tools/ZeroEngine/Inspector/打开改动清单", false, 2121)]
        private static void OpenSaved()
        {
            var window = GetWindow<ConfigFormChangeWindow>();
            window.SetTitle();
            window.Show();
            window.Import();
        }

        internal static ConfigFormChangeWindow Open(ScriptableObject[] assets)
        {
            var window = GetWindow<ConfigFormChangeWindow>();
            window.SetTitle();
            window.Show();
            window.Run(() =>
            {
                if (window.HasChanges) throw new InvalidOperationException("请先处理当前窗口中的改动清单。");
                if (!ConfigFormChangeReview.CanCompare(assets))
                    throw new InvalidOperationException("请至少选择两份同类型配置。");
                if (!ConfigFormPreview.IsActive) ConfigFormPreview.Activate();
                window.Select(assets);
                window.changes = ConfigFormChangeReview.Create(assets[0]);
            });
            return window;
        }

        private bool HasChanges => changes?.changes?.Count > 0;

        private void SetTitle()
        {
            titleContent = new GUIContent("配置改动审查");
            minSize = new Vector2(680, 340);
        }

        private void OnEnable() => Undo.undoRedoPerformed += Refresh;
        private void OnDisable() => Undo.undoRedoPerformed -= Refresh;
        public override void SaveChanges()
        {
            if (HasChanges) Apply();
            base.SaveChanges();
        }

        public override void DiscardChanges()
        {
            changes?.changes?.Clear();
            base.DiscardChanges();
            Refresh();
        }

        public void CreateGUI()
        {
            if (targets.Length > 0 && fields.Length == 0)
            {
                included.UnionWith(targets.Where(asset => asset));
                Reload();
            }
            Refresh();
        }

        private void Select(ScriptableObject[] assets)
        {
            targets = assets;
            included.Clear();
            included.UnionWith(targets);
            selectedField = 0;
            proposal = string.Empty;
            fields = ConfigFormChangeReview.Fields(targets);
        }

        private void Refresh()
        {
            sampleLabels = new InspectorSampleLabels(targets);
            hasUnsavedChanges = HasChanges;
            if (HasChanges)
                saveChangesMessage = $"将以下 {changes.changes.Count} 项改动写入配置。\n" +
                    string.Join("\n", changes.changes.Take(6).Select(item =>
                        $"{ConfigFormChangeReview.AssetName(item)} · {FieldLabel(item.propertyPath)}   {item.before} → {item.after}"));
            var root = rootVisualElement;
            root.Clear();
            ZeTheme.Attach(root);
            root.AddToClassList("cfg-form");
            root.AddToClassList("cfg-review-workspace");
            ConfigFormPalette.Apply(root);
            var theme = ConfigFormWindow.LoadStyleSheet();
            if (theme && !root.styleSheets.Contains(theme)) root.styleSheets.Add(theme);

            var header = Row();
            header.AddToClassList("cfg-change-header");
            var first = targets.FirstOrDefault(asset => asset);
            var heading = new VisualElement();
            heading.style.flexGrow = 1;
            var title = new Label("配置改动审查");
            title.AddToClassList("cfg-change-title");
            heading.Add(title);
            if (first)
            {
                var context = new Label($"{ObjectNames.NicifyVariableName(first.GetType().Name)} · {targets.Length} 份配置");
                context.AddToClassList("cfg-change-context");
                heading.Add(context);
            }
            header.Add(heading);
            header.Add(new ToolbarButton(Import) { name = "change-import", text = "打开清单" });
            var export = new ToolbarButton(Export) { name = "change-export", text = "导出清单" };
            export.SetEnabled(HasChanges);
            header.Add(export);
            header.Add(new ToolbarButton(() => Run(Reload)) { name = "change-reload", text = "重新读取" });
            root.Add(header);

            if (!string.IsNullOrEmpty(feedback))
            {
                var banner = new ZeNoticeBanner(feedback, tone: error ? ZeTone.Warning : ZeTone.Info) { name = "change-feedback" };
                banner.style.marginLeft = 10;
                banner.style.marginRight = 10;
                banner.style.marginTop = 6;
                root.Add(banner);
            }

            var page = new ScrollView();
            page.style.flexGrow = 1;
            page.AddToClassList("cfg-change-page");
            root.Add(page);
            var columns = new VisualElement();
            columns.AddToClassList("cfg-change-columns");
            page.Add(columns);
            page.RegisterCallback<GeometryChangedEvent>(evt =>
                columns.EnableInClassList("cfg-change-narrow", evt.newRect.width < 720));
            if (fields.Length > 0 && targets.All(asset => asset))
            {
                try { columns.Add(BuildComparison()); }
                catch (InvalidOperationException failure)
                {
                    page.Add(new ZeNoticeBanner(failure.Message, tone: ZeTone.Warning));
                }
            }
            else if (!HasChanges)
                page.Add(new ZeEmptyState("选择要对照的配置", "从 Project 选择至少两份同类型配置，或点击上方「打开清单」导入已保存的改动清单。", ZeIconType.Compare));

            var reviewPanel = new VisualElement();
            reviewPanel.AddToClassList("cfg-change-review");
            reviewPanel.style.flexShrink = 0;
            reviewPanel.style.paddingLeft = 10;
            reviewPanel.style.paddingRight = 10;
            reviewPanel.style.paddingBottom = 8;
            if (HasChanges)
            {
                BuildReview(reviewPanel);
                columns.Add(reviewPanel);
            }
        }

        private VisualElement BuildComparison()
        {
            var panel = new VisualElement();
            panel.AddToClassList("cfg-change-comparison");

            var controls = Row();
            controls.AddToClassList("cfg-change-field-bar");
            var repeated = fields.GroupBy(field => field.Label).Where(group => group.Count() > 1)
                .Select(group => group.Key).ToHashSet();
            var options = fields.Select(field => repeated.Contains(field.Label)
                ? $"{field.Label} ({field.Path})" : field.Label).ToList();
            var selector = new DropdownField("字段", options, selectedField) { name = "change-field" };
            selector.style.flexGrow = 2;
            selector.RegisterValueChangedCallback(_ =>
            {
                if (selectedField == selector.index) return;
                selectedField = selector.index;
                proposal = string.Empty;
                Refresh();
            });
            controls.Add(selector);
            panel.Add(controls);

            var edit = Row();
            edit.AddToClassList("cfg-change-field-bar");
            var input = new TextField("新值") { name = "change-new-value", value = proposal };
            input.style.flexGrow = 1;
            input.RegisterValueChangedCallback(change => proposal = change.newValue);
            edit.Add(input);
            var field = fields[selectedField];
            var rows = targets.Select(asset => new CompareRow(asset, ConfigFormChangeReview.Read(asset, field))).ToArray();
            var stage = ZeTheme.CreateButton("加入清单", () => Run(() => Stage(field, rows)), ZeButtonVariant.Tonal, small: true);
            stage.name = "change-stage";
            edit.Add(stage);
            panel.Add(edit);

            var columns = Row();
            columns.AddToClassList("cfg-change-table-head");
            var checkColumn = Spacer(28);
            checkColumn.AddToClassList("cfg-change-check");
            columns.Add(checkColumn);
            var ownerTitle = new Label("配置");
            ownerTitle.AddToClassList("cfg-change-owner-col");
            columns.Add(ownerTitle);
            columns.Add(ValueCell("当前"));
            columns.Add(ValueCell("草稿"));
            panel.Add(columns);

            var scroll = new ScrollView { name = "change-comparison" };
            scroll.style.maxHeight = 176;
            scroll.style.flexShrink = 0;
            foreach (var row in rows)
            {
                var line = Row();
                line.AddToClassList("cfg-change-table-row");
                var toggle = new Toggle { value = included.Contains(row.Asset), tooltip = "将新值加入这份配置的草稿" };
                toggle.AddToClassList("cfg-change-check");
                toggle.RegisterValueChangedCallback(change =>
                {
                    if (change.newValue) included.Add(row.Asset);
                    else included.Remove(row.Asset);
                });
                line.Add(toggle);
                line.Add(Ping(row.Asset));
                line.Add(ValueCell(row.Current));
                var draft = changes?.changes?.FirstOrDefault(change =>
                    change.propertyPath == field.Path && ConfigFormChangeReview.LoadAsset(change) == row.Asset);
                line.EnableInClassList("cfg-change-has-draft", draft != null);
                var proposedValue = ValueCell(draft?.after ?? "—");
                proposedValue.EnableInClassList("cfg-change-proposed", draft != null);
                line.Add(proposedValue);
                scroll.Add(line);
            }
            panel.Add(scroll);
            return panel;
        }

        private void BuildReview(VisualElement panel)
        {
            var heading = Heading($"待确认 · {changes.changes.Count} 项", flexible: true);
            heading.AddToClassList("cfg-change-section-title");
            panel.Add(heading);
            var list = new ScrollView { name = "change-review" };
            list.style.maxHeight = 190;
            foreach (var entry in changes.changes)
            {
                var card = new VisualElement();
                card.AddToClassList("cfg-change-entry");
                var identity = Row();
                var asset = ConfigFormChangeReview.LoadAsset(entry);
                string name = asset ? sampleLabels.Name(asset) : ConfigFormChangeReview.AssetName(entry);
                var assetTitle = Heading(name, flexible: true);
                if (asset) assetTitle.tooltip = AssetDatabase.GetAssetPath(asset);
                identity.Add(assetTitle);
                var remove = ZeTheme.CreateButton("移除", () => Run(() => changes.changes.Remove(entry)), ZeButtonVariant.Ghost, small: true);
                remove.AddToClassList("cfg-change-quiet");
                identity.Add(remove);
                card.Add(identity);

                var field = Label(FieldLabel(entry.propertyPath), 0);
                field.AddToClassList("cfg-change-context");
                card.Add(field);
                var values = Row();
                values.Add(ValueCell(entry.before));
                values.Add(Label("→", 22));
                var after = ValueCell(entry.after);
                after.AddToClassList("cfg-change-proposed");
                values.Add(after);
                card.Add(values);
                list.Add(card);
            }
            panel.Add(list);

            string problem = ConfigFormChangeReview.Validate(changes);
            if (problem != null) panel.Add(new ZeNoticeBanner(problem, tone: ZeTone.Warning));
            var toolbar = Row();
            toolbar.AddToClassList("cfg-change-footer");
            toolbar.style.justifyContent = Justify.FlexEnd;
            var clear = ZeTheme.CreateButton("清空草稿", () => Run(() => changes.changes.Clear()), ZeButtonVariant.Ghost, small: true);
            clear.AddToClassList("cfg-change-quiet");
            toolbar.Add(clear);
            var apply = ZeTheme.CreateButton($"应用并保存 {changes.changes.Count} 项", () => Run(Apply), ZeButtonVariant.Primary);
            apply.name = "change-apply";
            apply.AddToClassList("cfg-change-apply");
            apply.SetEnabled(problem == null && ConfigFormPreview.IsActive);
            toolbar.Add(apply);
            panel.Add(toolbar);
        }

        private void Stage(ConfigFormField field, IReadOnlyList<CompareRow> rows)
        {
            var additions = new List<ConfigFormChange>();
            foreach (var row in rows.Where(row => included.Contains(row.Asset)))
            {
                var change = ConfigFormChangeReview.Draft(row.Asset, field, proposal);
                if (change.before != row.Current)
                    throw new InvalidOperationException($"{row.Asset.name} 的值已更新，请重新读取再确认。");
                additions.Add(change);
            }

            if (additions.Count == 0) throw new InvalidOperationException("请勾选要加入清单的配置。");
            changes ??= ConfigFormChangeReview.Create(targets[0]);
            foreach (var addition in additions)
            {
                changes.changes.RemoveAll(change => change.assetGuid == addition.assetGuid && change.propertyPath == addition.propertyPath);
                if (addition.before != addition.after) changes.changes.Add(addition);
            }
        }

        private void Apply()
        {
            int count = ConfigFormChangeReview.Apply(changes);
            changes.changes.Clear();
            feedback = $"已保存 {count} 项改动。可用 Unity 撤销本次操作。";
            Reload();
        }

        private void Import()
        {
            if (HasChanges)
            {
                Run(() => throw new InvalidOperationException("请先处理当前窗口中的改动清单。"));
                return;
            }
            string path = EditorUtility.OpenFilePanel("打开配置改动清单", string.Empty, "json");
            if (string.IsNullOrEmpty(path)) return;
            Run(() =>
            {
                var incoming = JsonUtility.FromJson<ConfigFormChangeSet>(File.ReadAllText(path));
                if (incoming?.version != 1 || incoming.changes == null ||
                    incoming.changes.Count == 0 || incoming.changes.Any(change => change == null ||
                        string.IsNullOrEmpty(change.assetGuid) || string.IsNullOrEmpty(change.propertyPath)))
                    throw new InvalidOperationException("清单为空或格式不受支持。");
                var assets = incoming.changes.Select(ConfigFormChangeReview.LoadAsset).Where(asset => asset).Distinct().ToArray();
                if (assets.Length > 0 && !ConfigFormPreview.IsActive) ConfigFormPreview.Activate();
                Select(assets);
                changes = incoming;
                feedback = "已打开改动清单，可以复核每一项当前值和草稿值。";
            });
        }

        private void Export()
        {
            if (!HasChanges) return;
            string path = EditorUtility.SaveFilePanel("保存配置改动清单", string.Empty, "配置改动清单.json", "json");
            if (string.IsNullOrEmpty(path)) return;
            Run(() =>
            {
                File.WriteAllText(path, JsonUtility.ToJson(changes, true));
                feedback = "已保存改动清单。";
            });
        }

        private void Reload()
        {
            string previous = selectedField < fields.Length ? fields[selectedField].Path : null;
            fields = ConfigFormChangeReview.Fields(targets.Where(asset => asset).ToArray());
            selectedField = Mathf.Max(0, Array.FindIndex(fields, field => field.Path == previous));
        }

        private string FieldLabel(string path)
        {
            string label = fields.FirstOrDefault(field => field.Path == path).Label;
            if (!string.IsNullOrEmpty(label)) return label;
            const string suffix = ">k__BackingField";
            if (path.StartsWith("<", StringComparison.Ordinal) && path.EndsWith(suffix, StringComparison.Ordinal))
                path = path.Substring(1, path.Length - suffix.Length - 1);
            return ObjectNames.NicifyVariableName(path);
        }

        private void Run(Action action)
        {
            error = false;
            feedback = null;
            try { action(); }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
            {
                error = true;
                feedback = exception.Message;
            }
            Refresh();
        }

        private static VisualElement Row()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.minHeight = 24;
            row.style.paddingLeft = 6;
            row.style.paddingRight = 6;
            return row;
        }

        private static VisualElement Spacer(int width)
        {
            var space = new VisualElement();
            space.style.width = width;
            space.style.flexShrink = 0;
            return space;
        }

        private static Label Label(string text, int width)
        {
            var label = new Label(text) { tooltip = text };
            if (width > 0) { label.style.width = width; label.style.flexShrink = 0; }
            label.style.overflow = Overflow.Hidden;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.textOverflow = TextOverflow.Ellipsis;
            return label;
        }

        private static Label Heading(string text, int width = 0, bool flexible = false)
        {
            var label = Label(text, width);
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            if (flexible) { label.style.flexGrow = 1; label.style.minWidth = 0; }
            return label;
        }

        private static Label ValueCell(string text)
        {
            var label = new Label(text) { tooltip = text, enableRichText = false };
            label.AddToClassList("cfg-change-value-col");
            return label;
        }

        private Button Ping(ScriptableObject asset)
        {
            var button = new Button(() => EditorGUIUtility.PingObject(asset)) { text = sampleLabels.Name(asset) };
            button.AddToClassList("cfg-change-asset");
            button.tooltip = AssetDatabase.GetAssetPath(asset);
            button.AddToClassList("cfg-change-owner-col");
            button.style.unityTextAlign = TextAnchor.MiddleLeft;
            return button;
        }

        private readonly struct CompareRow
        {
            internal readonly ScriptableObject Asset;
            internal readonly string Current;

            internal CompareRow(ScriptableObject asset, string current)
            {
                Asset = asset;
                Current = current;
            }
        }
    }
}
