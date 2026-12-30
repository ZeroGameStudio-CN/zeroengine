using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Tutorial.Editor
{
    /// <summary>Standalone Gameplay version of the original tutorial graph. No dependency on the umbrella editor.</summary>
    public sealed class TutorialGraphEditorWindow : EditorWindow
    {
        [SerializeField] private TutorialSequenceSO sequence;
        [SerializeField] private int selected = -1;
        private TutorialGraphView graph;
        private ObjectField field;
        private VisualElement panel;
        private HelpBox status;
        private Toolbar tools;
        private SerializedObject stepOwner, actionOwner;

        public static void Open(TutorialSequenceSO asset)
        {
            var window = GetWindow<TutorialGraphEditorWindow>();
            window.LoadSequence(asset);
            window.Show();
        }

        [OnOpenAsset(0)]
        public static bool OnOpenAsset(EntityId id, int line)
        {
            if (EditorUtility.EntityIdToObject(id) is not TutorialSequenceSO asset) return false;
            Open(asset);
            return true;
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("教学节点");
            minSize = new Vector2(820, 460);
            Undo.undoRedoPerformed += Rebuild;
            EditorApplication.playModeStateChanged += PlayModeChanged;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= Rebuild;
            EditorApplication.playModeStateChanged -= PlayModeChanged;
            Unbind();
        }

        private void PlayModeChanged(PlayModeStateChange state) => Rebuild();

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            var bar = new Toolbar();
            field = new ObjectField("教程序列") { objectType = typeof(TutorialSequenceSO), allowSceneObjects = false };
            field.style.flexGrow = 1;
            field.RegisterValueChangedCallback(evt => LoadSequence(evt.newValue as TutorialSequenceSO));
            bar.Add(field);
            bar.Add(new ToolbarButton(() => graph.FrameAll()) { text = "全览" });
            bar.Add(new ToolbarButton(() => { if (sequence) TutorialSequenceEditing.Validate(sequence, status); }) { text = "校验" });
            root.Add(bar);
            tools = new Toolbar();
            tools.Add(new ToolbarButton(Add) { text = "＋ 添加步骤" });
            tools.Add(new ToolbarButton(() => SelectResult(TutorialSequenceEditing.Move(sequence, selected, -1))) { text = "前移" });
            tools.Add(new ToolbarButton(() => SelectResult(TutorialSequenceEditing.Move(sequence, selected, 1))) { text = "后移" });
            tools.Add(new ToolbarButton(() => Duplicate(selected)) { text = "复制" });
            tools.Add(new ToolbarButton(() => Remove(selected)) { text = "移除" });
            tools.Add(new ToolbarSpacer { flex = true });
            tools.Add(new ToolbarButton(LayoutSteps) { text = "按顺序排列" });
            tools.Add(new ToolbarButton(Save) { text = "保存序列" });
            root.Add(tools);
            status = new HelpBox("", HelpBoxMessageType.Info);
            root.Add(status);
            var split = new TwoPaneSplitView(1, 345, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1;
            graph = new TutorialGraphView { Pick = Inspect, AddStep = Add, Duplicate = Duplicate, Remove = Remove };
            split.Add(graph);
            panel = new ScrollView { style = { minWidth = 275, paddingLeft = 8, paddingRight = 8 } };
            split.Add(panel);
            root.Add(split);
            Rebuild();
        }

        internal void LoadSequence(TutorialSequenceSO asset)
        {
            sequence = asset;
            selected = -1;
            Rebuild();
        }

        private void Rebuild()
        {
            if (graph == null) return;
            field.SetValueWithoutNotify(sequence);
            bool editable = sequence && !EditorApplication.isPlayingOrWillChangePlaymode;
            tools.SetEnabled(editable);
            graph.SetEnabled(editable);
            panel.SetEnabled(editable);
            status.text = !sequence ? "请拖入教程序列，或双击 Tutorial Sequence 资源。" :
                editable ? "箭头表示执行顺序。拖动只改布局，前移和后移调整顺序。更改可撤销。" : "运行时只读";
            status.messageType = HelpBoxMessageType.Info;
            graph.LoadSequence(sequence, selected);
            Inspect(selected);
        }

        private void Unbind()
        {
            panel?.Unbind();
            panel?.Clear();
            stepOwner?.Dispose();
            actionOwner?.Dispose();
            stepOwner = actionOwner = null;
        }

        private void Inspect(int index)
        {
            Unbind();
            selected = sequence && index < sequence.StepCount ? index : -1;
            if (!sequence) return;
            stepOwner = new SerializedObject(sequence);
            if (selected < 0)
            {
                panel.Add(new Label("序列设置"));
                var iterator = stepOwner.GetIterator();
                if (iterator.NextVisible(true))
                {
                    do
                    {
                        if (iterator.name != "m_Script" && iterator.name != "Steps") panel.Add(new PropertyField(iterator.Copy()));
                    } while (iterator.NextVisible(false));
                }
                panel.Bind(stepOwner);
                return;
            }

            var header = new Button(() => Inspect(-1)) { text = "返回序列设置" };
            panel.Add(header);
            var prop = stepOwner.FindProperty("Steps").GetArrayElementAtIndex(selected);
            prop.isExpanded = true;
            VisualElement editor;
            if (sequence.GetStep(selected) is GuidedActionStep guided)
                editor = ActionFields(prop, guided);
            else
            {
                var fieldEditor = new PropertyField(prop, $"步骤 {selected + 1} · {TutorialStepNode.Title(sequence.GetStep(selected))}");
                fieldEditor.BindProperty(prop);
                editor = fieldEditor;
            }
            panel.Add(editor);
            editor.RegisterCallback<SerializedPropertyChangeEvent>(_ => ScheduleRedraw());
            if (sequence.GetStep(selected) is not GuidedActionStep step || !step.Action) return;
            actionOwner = new SerializedObject(step.Action);
            var box = new Foldout { text = "共享操作（修改会影响所有引用）", value = false };
            foreach (var key in new[] { "DisplayName", "EventKey", "RetryEvent", "Hints", "Options" })
            {
                var p = actionOwner.FindProperty(key);
                p.isExpanded = true;
                box.Add(new PropertyField(p));
            }
            panel.Add(box);
            box.Bind(actionOwner);
            box.RegisterCallback<SerializedPropertyChangeEvent>(_ => ScheduleRedraw());
        }

        private VisualElement ActionFields(SerializedProperty step, GuidedActionStep value)
        {
            var fields = new VisualElement();
            fields.Add(new Label($"步骤 {selected + 1} · {TutorialStepNode.Title(value)}"));
            void Field(string key, string label)
            {
                var property = step.FindPropertyRelative(key);
                var item = new PropertyField(property, label);
                fields.Add(item);
                item.BindProperty(property);
            }
            Field("Action", "操作");
            if (value.Action && value.Action.Options?.Count > 0)
            {
                var choices = new List<string> { "任意（不限定）" };
                var ids = new List<string> { string.Empty };
                foreach (var option in value.Action.Options)
                {
                    if (option == null || string.IsNullOrWhiteSpace(option.Value)) continue;
                    ids.Add(option.Value);
                    choices.Add(choices.Contains(option.Label) ? option.Label + " · " + option.Value : option.Label);
                }
                int current = ids.IndexOf(value.ExpectedValue ?? string.Empty);
                if (current < 0)
                {
                    current = choices.Count;
                    choices.Add("无效值 · " + value.ExpectedValue);
                    ids.Add(value.ExpectedValue);
                }
                var menu = new DropdownField("限定结果", choices, current) { name = "guided-action-value" };
                var owner = stepOwner;
                var path = step.FindPropertyRelative("ExpectedValue").propertyPath;
                menu.RegisterValueChangedCallback(evt =>
                {
                    if (owner != stepOwner || EditorApplication.isPlayingOrWillChangePlaymode) return;
                    int index = choices.IndexOf(evt.newValue);
                    if (index < 0) return;
                    owner.Update();
                    owner.FindProperty(path).stringValue = ids[index];
                    owner.ApplyModifiedProperties();
                    ScheduleRedraw();
                });
                fields.Add(menu);
            }
            else Field("ExpectedValue", "限定值（空为任意）");
            Field("PromptOverride", "仅此步替换提示");
            Field("Description", "节点标题");
            Field("CanSkip", "允许关闭");
            Field("Timeout", "超时秒数（0 不限）");
            Field("StepId", "步骤 ID");
            return fields;
        }

        private void ScheduleRedraw()
        {
            rootVisualElement.schedule.Execute(() =>
            {
                if (!this || !sequence) return;
                graph.LoadSequence(sequence, selected);
                var current = (sequence.GetStep(selected) as GuidedActionStep)?.Action;
                if (current != actionOwner?.targetObject) Inspect(selected);
            });
        }

        private void Add() => TutorialSequenceEditing.ShowMenu(sequence, SelectResult);
        private void Duplicate(int index) => SelectResult(TutorialSequenceEditing.Duplicate(sequence, index));
        private void Remove(int index) => SelectResult(TutorialSequenceEditing.Remove(sequence, index));
        private void SelectResult(int index)
        {
            selected = index;
            Rebuild();
            if (index >= 0) graph.schedule.Execute(() => graph.FrameSelection());
        }

        private void LayoutSteps()
        {
            if (!sequence || EditorApplication.isPlayingOrWillChangePlaymode) return;
            Undo.RecordObject(sequence, "排列教学节点");
            foreach (var step in sequence.Steps) if (step != null) step.EditorPosition = Vector2.zero;
            EditorUtility.SetDirty(sequence);
            Rebuild();
            graph.schedule.Execute(() => graph.FrameAll());
        }

        private void Save()
        {
            if (!sequence || EditorApplication.isPlayingOrWillChangePlaymode) return;
            foreach (var step in sequence.Steps)
                if (step is GuidedActionStep action && action.Action) AssetDatabase.SaveAssetIfDirty(action.Action);
            AssetDatabase.SaveAssetIfDirty(sequence);
            TutorialSequenceEditing.Validate(sequence, status);
        }
    }
}
