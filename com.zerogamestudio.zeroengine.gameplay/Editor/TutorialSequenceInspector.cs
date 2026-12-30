using System;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

[assembly: InternalsVisibleTo("ZeroEngine.Gameplay.Tests.Editor")]

namespace ZeroEngine.Tutorial.Editor
{
    [CustomEditor(typeof(TutorialSequenceSO))]
    public sealed class TutorialSequenceInspector : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            var sequence = (TutorialSequenceSO)target;
            var root = new VisualElement();
            var toolbar = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            toolbar.Add(new Button(() => TutorialGraphEditorWindow.Open(sequence)) { text = "打开节点编辑器" });
            var add = new Button(() => TutorialSequenceEditing.ShowMenu(sequence, _ => serializedObject.Update()))
                { text = "Add step" };
            add.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            toolbar.Add(add);
            var validation = new HelpBox("", HelpBoxMessageType.Info);
            toolbar.Add(new Button(() => TutorialSequenceEditing.Validate(sequence, validation)) { text = "Validate" });
            root.Add(toolbar);
            root.Add(validation);
            InspectorElement.FillDefaultInspector(root, serializedObject, this);
            return root;
        }
    }

    internal static class TutorialSequenceEditing
    {
        internal static void Validate(TutorialSequenceSO sequence, HelpBox status)
        {
            bool valid = sequence.Validate(out var errors);
            status.text = valid ? "配置有效。场景目标与操作结果需在运行时验证。" : string.Join("\n", errors);
            status.messageType = valid ? HelpBoxMessageType.Info : HelpBoxMessageType.Error;
        }

        internal static void ShowMenu(TutorialSequenceSO sequence, Action<int> select)
        {
            if (!sequence || EditorApplication.isPlayingOrWillChangePlaymode) return;
            var menu = new GenericMenu();
            var actions = AssetDatabase.FindAssets("t:TutorialActionSO", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath).Select(AssetDatabase.LoadAssetAtPath<TutorialActionSO>)
                .Where(a => a).GroupBy(a => string.IsNullOrWhiteSpace(a.DisplayName) ? a.name : a.DisplayName)
                .OrderBy(group => group.Key);
            foreach (var group in actions)
            {
                bool disambiguate = group.Count() > 1;
                foreach (var action in group)
                {
                    string label = disambiguate ? group.Key + " · " + AssetDatabase.GetAssetPath(action) : group.Key;
                    menu.AddItem(new GUIContent("引导操作/" + label.Replace('/', '／')), false,
                        () => select(Insert(sequence, new GuidedActionStep { Action = action })));
                }
            }
            foreach (var type in TypeCache.GetTypesDerivedFrom<TutorialStep>()
                .Where(t => !t.IsAbstract && !t.ContainsGenericParameters && t.IsSerializable &&
                    t.GetConstructor(Type.EmptyTypes) != null && !(t.Namespace ?? string.Empty).Contains(".Tests"))
                .OrderBy(t => t.Name))
            {
                var selected = type;
                menu.AddItem(new GUIContent(type.Name), false,
                    () => select(Insert(sequence, (TutorialStep)Activator.CreateInstance(selected))));
            }
            menu.ShowAsContext();
        }

        private static void AssignIds(TutorialStep step)
        {
            step.StepId = Guid.NewGuid().ToString("N");
            if (step is CompositeStep group && group.SubSteps != null)
                foreach (var child in group.SubSteps) if (child != null) AssignIds(child);
        }

        internal static int Insert(TutorialSequenceSO sequence, TutorialStep step, int index = -1)
        {
            if (!sequence || step == null || EditorApplication.isPlayingOrWillChangePlaymode) return -1;
            Undo.RecordObject(sequence, "添加教学步骤");
            AssignIds(step);
            if (index < 0) index = sequence.StepCount;
            sequence.Steps.Insert(index, step);
            EditorUtility.SetDirty(sequence);
            return index;
        }

        internal static int Duplicate(TutorialSequenceSO sequence, int index)
        {
            if (sequence.GetStep(index) == null || EditorApplication.isPlayingOrWillChangePlaymode) return -1;
            // Unity clones managed references deeply and preserves references to shared action assets.
            var copy = UnityEngine.Object.Instantiate(sequence);
            try
            {
                var step = copy.Steps[index];
                var pos = step.EditorPosition;
                if (pos == Vector2.zero) pos = TutorialGraphView.DefaultPosition(index);
                step.EditorPosition = pos + new Vector2(48, 210);
                return Insert(sequence, step, index + 1);
            }
            finally { UnityEngine.Object.DestroyImmediate(copy); }
        }

        internal static int Move(TutorialSequenceSO sequence, int index, int delta)
        {
            int other = index + delta;
            if (EditorApplication.isPlayingOrWillChangePlaymode || sequence.GetStep(index) == null ||
                sequence.GetStep(other) == null || Math.Abs(delta) != 1) return index;
            Undo.RecordObject(sequence, "调整教学顺序");
            var a = sequence.Steps[index];
            var b = sequence.Steps[other];
            (a.EditorPosition, b.EditorPosition) = (b.EditorPosition, a.EditorPosition);
            sequence.Steps[index] = b;
            sequence.Steps[other] = a;
            EditorUtility.SetDirty(sequence);
            return other;
        }

        internal static int Remove(TutorialSequenceSO sequence, int index)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || index < 0 || index >= sequence.StepCount) return -1;
            Undo.RecordObject(sequence, "移除教学步骤");
            sequence.Steps.RemoveAt(index);
            EditorUtility.SetDirty(sequence);
            return Math.Min(sequence.StepCount - 1, index);
        }
    }
}
