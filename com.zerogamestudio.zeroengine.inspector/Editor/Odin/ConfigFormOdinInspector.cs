using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Preview;

namespace ZeroEngine.Inspector
{
    [InitializeOnLoad]
    internal static class ConfigFormOdinInspector
    {
        private sealed class Binding
        {
            internal ConfigFormInspectorPlan Plan;
            internal readonly InspectorAssetOverview Overview = new();
            internal PropertyTree Tree;
            internal int Revision = -1;
            internal bool Scheduled;
            internal bool CanOpenWorkbench;
            internal OdinConfigFormBridge Bridge;
            internal ConfigFormInspectorFind Find;
            internal ConfigFormAutomaticOdin Automatic;
            internal string Error;
        }

        private static readonly Dictionary<OdinEditor, Binding> Editors = new();
        private static readonly HashSet<Type> ShowOdin = new();
        private static readonly Dictionary<Type, bool> InheritsOdinBody = new();
        private static readonly ConditionalWeakTable<UnityEditor.Editor, object> GameObjectHeaders = new();
        // Unity exposes the shared tracker publicly. Locked Inspector windows own a separate tracker.
        private static readonly Type InspectorWindowType = typeof(EditorWindow).Assembly.GetType("UnityEditor.InspectorWindow");
        private static readonly PropertyInfo WindowTracker = InspectorWindowType?.GetProperty("tracker",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static int revision;
        private static bool scanScheduled;

        static ConfigFormOdinInspector()
        {
            InspectorWidgetCatalog.KeepNative = field => field.GetCustomAttributesData().Any(attribute =>
            {
                var type = attribute.AttributeType;
                return type.Namespace == "Sirenix.OdinInspector" && !typeof(PropertyGroupAttribute).IsAssignableFrom(type) &&
                       type != typeof(LabelTextAttribute) && type != typeof(TitleAttribute) && type != typeof(PropertyOrderAttribute);
            });
            ConfigFormSuggestedLayout.ExtraGroup = field => field?.GetCustomAttributes<PropertyGroupAttribute>()
                .Where(group => group is BoxGroupAttribute or FoldoutGroupAttribute or TitleGroupAttribute)
                .Select(group => group.GroupID).FirstOrDefault(name => !string.IsNullOrEmpty(name) && name[0] != '$' && name[0] != '@');
            ConfigFormSuggestedLayout.ExtraLabel = field => field?.GetCustomAttribute<LabelTextAttribute>()?.Text;
            UnityEditor.Editor.finishedDefaultHeaderGUI += DrawHeader;
            Selection.selectionChanged += ScheduleScan;
            EditorApplication.hierarchyChanged += ScheduleScan;
            InspectorLayoutStore.TemplatesChanged += InvalidateTemplates;
            EditorApplication.projectChanged += InvalidateTemplates;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            Undo.undoRedoEvent += OnUndoRedo;
            AssemblyReloadEvents.beforeAssemblyReload += ReleaseAll;
            SubscribeGate();
            ScheduleScan();
        }

        private static void DrawHeader(UnityEditor.Editor editor)
        {
            if (!ConfigFormPreview.IsActive || !editor || !editor.target) return;
            if (editor.target is GameObject)
            {
                if (!GameObjectHeaders.TryGetValue(editor, out _))
                {
                    GameObjectHeaders.Add(editor, new object());
                    ScheduleScan();
                }
                return;
            }
            if (editor is not OdinEditor odin || editor.target is not ScriptableObject asset) return;
            var binding = GetBinding(odin);
            if (binding.Revision != revision || !ReferenceEquals(binding.Tree, odin.Tree))
            {
                ScheduleBinding(odin, binding);
                return;
            }
            if (binding.Error != null) EditorGUILayout.HelpBox(binding.Error, MessageType.Warning);
            if (binding.Plan == null)
            {
                if (binding.CanOpenWorkbench)
                {
                    using var bar = new EditorGUILayout.HorizontalScope(EditorStyles.toolbar);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("工作台", EditorStyles.toolbarButton))
                        EditorApplication.delayCall += () => { if (asset) ConfigFormPreview.OpenValues(asset); };
                }
                return;
            }
            if (binding.Automatic != null)
            {
                binding.Automatic.DrawToolbar(DrawActions);
                binding.Overview.Read(odin.serializedObject,asset,null);
                binding.Automatic.DrawAssetHeader(binding.Overview);
            }
            else if (binding.Find != null)
            {
                if (!binding.Find.Draw(odin, DrawActions) && editor.targets.Length == 1)
                {
                    var overview=binding.Overview;
                    overview.Read(odin.serializedObject,asset,binding.Plan.Template);
                    if (!ConfigFormAssetSummary.DrawHeader(odin.Tree,asset,binding.Plan.Template,overview))
                        overview.DrawCompactCaption();
                    overview.DrawLinks();
                }
            }
            else
            {
                using var bar = new EditorGUILayout.HorizontalScope(EditorStyles.toolbar);
                GUILayout.FlexibleSpace();
                DrawActions();
            }

            void DrawActions()
            {
                var type = asset.GetType();
                bool styled = !ShowOdin.Contains(type);
                string label = binding.Plan.Automatic ? "自动布局" : "共享布局";
                if (GUILayout.Toggle(styled, new GUIContent(label, "切换此类型的布局和原版 Odin"),
                    EditorStyles.toolbarButton) != styled) ToggleOriginal(type);
                if (binding.CanOpenWorkbench &&
                    GUILayout.Button(new GUIContent("工作台", "编辑草稿、审查改动或编排字段"), EditorStyles.toolbarButton))
                    EditorApplication.delayCall += () => { if (asset) ConfigFormPreview.OpenValues(asset); };
            }
        }

        private const string ComponentMenu = "CONTEXT/MonoBehaviour/自动 Inspector 布局";
        [MenuItem(ComponentMenu, false, 2110)]
        private static void ToggleComponent(MenuCommand command) => ToggleOriginal(command.context.GetType());

        [MenuItem(ComponentMenu, true)]
        private static bool CanToggleComponent(MenuCommand command)
        {
            if (!ConfigFormPreview.IsActive || command.context is not MonoBehaviour component) return false;
            Menu.SetChecked(ComponentMenu, !ShowOdin.Contains(component.GetType()));
            return Editors.Any(pair => pair.Key && pair.Key.target == component && pair.Value.Plan != null);
        }

        private static void ToggleOriginal(Type type)
        {
            if (!ShowOdin.Add(type)) ShowOdin.Remove(type);
            InvalidateTemplates();
        }

        private static void ScheduleBinding(OdinEditor editor, Binding binding)
        {
            if (binding.Scheduled) return;
            binding.Scheduled = true;
            EditorApplication.delayCall += () =>
            {
                binding.Scheduled = false;
                if (editor) RefreshBinding(editor);
            };
        }

        private static void ScheduleScan()
        {
            if (scanScheduled || !ConfigFormPreview.IsActive) return;
            scanScheduled = true;
            EditorApplication.delayCall += Scan;
        }

        private static void Scan()
        {
            scanScheduled = false;
            if (!ConfigFormPreview.IsActive) return;
            foreach (var retired in Editors.Keys.Where(key => !key).ToArray())
            {
                Release(Editors[retired], false);
                Editors.Remove(retired);
            }
            var shared = ActiveEditorTracker.sharedTracker;
            Attach(shared);
            if (WindowTracker == null) return;
            foreach (var window in Resources.FindObjectsOfTypeAll(InspectorWindowType))
            {
                var tracker = WindowTracker.GetValue(window) as ActiveEditorTracker;
                if (tracker != null && tracker != shared) Attach(tracker);
            }
            void Attach(ActiveEditorTracker tracker)
            {
                foreach (var candidate in tracker.activeEditors)
                    if (candidate is OdinEditor odin && (odin.target is ScriptableObject || odin.target is MonoBehaviour))
                        RefreshBinding(odin);
            }
        }

        internal static bool UsesSharedLayout(OdinEditor editor) => editor && ConfigFormPreview.IsActive &&
            Editors.TryGetValue(editor, out var binding) && binding.Revision == revision && binding.Bridge != null;

        internal static void RefreshBinding(OdinEditor editor)
        {
            if (!editor || !editor.target || editor.target is not (ScriptableObject or MonoBehaviour)) return;
            var binding = GetBinding(editor);
            var tree = editor.Tree;
            if (binding.Revision == revision && ReferenceEquals(binding.Tree, tree)) return;
            Release(binding, ReferenceEquals(binding.Tree, tree));
            binding.Tree = tree;
            binding.CanOpenWorkbench = editor.target is ScriptableObject asset && InspectorTargets.IsAsset(asset);
            try
            {
                binding.Plan = ConfigFormInspectorPlan.Create(editor, CanInferLayout(editor.GetType()));
                if (binding.Plan != null && tree != null && !ShowOdin.Contains(editor.target.GetType()))
                {
                    binding.Bridge = new OdinConfigFormBridge(editor, binding.Plan);
                    if (binding.Plan.Automatic) binding.Automatic = new ConfigFormAutomaticOdin(editor, binding.Plan);
                    else binding.Find = new ConfigFormInspectorFind(tree);
                }
            }
            catch (Exception error)
            {
                Release(binding, true);
                binding.Error = "布局未应用。" + error.GetBaseException().Message;
            }
            binding.Revision = revision;
            editor.Repaint();
        }

        private static bool CanInferLayout(Type editorType)
        {
            if (InheritsOdinBody.TryGetValue(editorType, out bool known)) return known;
            // Some projects register an empty OdinEditor subclass just to associate it with a type.
            for (var type = editorType; type != typeof(OdinEditor); type = type.BaseType)
                if (type == null || type.GetMethods(BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Length != 0)
                    return InheritsOdinBody[editorType] = false;
            return InheritsOdinBody[editorType] = true;
        }

        private static Binding GetBinding(OdinEditor editor)
        {
            if (!Editors.TryGetValue(editor, out var binding)) Editors.Add(editor, binding = new Binding());
            return binding;
        }

        private static void InvalidateTemplates()
        {
            revision++;
            foreach (var pair in Editors)
                if (pair.Key) ScheduleBinding(pair.Key, pair.Value);
            ScheduleScan();
        }

        private static void SubscribeGate()
        {
            var feature = PreviewRuntime.Feature(ConfigFormPreview.Id);
            feature.Changed -= OnGateChanged;
            feature.Changed += OnGateChanged;
        }
        private static void OnPlayModeChanged(PlayModeStateChange _)
        {
            SubscribeGate();
            InvalidateTemplates();
        }
        private static void OnGateChanged(bool _) => InvalidateTemplates();
        private static void OnUndoRedo(in UndoRedoInfo info)
        {
            if (info.undoName is InspectorLayoutStore.SaveTemplateUndo or InspectorLayoutStore.CreateTemplateUndo)
                InvalidateTemplates();
        }
        private static void ReleaseAll()
        {
            foreach (var pair in Editors) Release(pair.Value, pair.Key && ReferenceEquals(pair.Key.Tree, pair.Value.Tree));
            Editors.Clear();
        }
        private static void Release(Binding binding, bool restoreTree)
        {
            binding.Automatic?.Dispose();
            binding.Automatic = null;
            var active = binding.Bridge;
            binding.Bridge = null;
            binding.Find?.Dispose();
            binding.Find = null;
            binding.Plan = null;
            binding.Error = null;
            if (restoreTree) active?.Dispose();
        }
    }
}
