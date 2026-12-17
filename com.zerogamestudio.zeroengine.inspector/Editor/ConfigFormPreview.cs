using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Preview;

namespace ZeroEngine.Inspector
{
    [InitializeOnLoad]
    [FeatureGate(Id, "共享配置", FeatureReleaseStage.Released,
        Group = "开发工具", Summary = "为已启用的配置类型应用共享布局，并审查成组的资产改动。",
        Entrance = OpenMenu, DevelopmentAssetRoots = new[] { InspectorLayoutStore.AssetRoot })]
    internal static class ConfigFormPreview
    {
        internal const string Id = "ze-inspector";
        internal const string OpenMenu = "Tools/ZeroEngine/Inspector/编排选中的配置";
        internal const string SaveValuesUndo = "保存配置表单数值";
        internal const string SaveValuesAndTemplateUndo = "保存配置数值与布局";
        private const string EnableMenu = "Tools/ZeroEngine/Inspector/启用共享 Inspector";
        private const string WorkbenchMenu = "Tools/ZeroEngine/Inspector/调参工作台";
        private const string EnabledPrefKey = "ZeroEngine.Inspector.SharedInspectorEnabled";

        internal static readonly FeatureGateDescriptor Declaration =
            typeof(ConfigFormPreview).GetCustomAttribute<FeatureGateAttribute>().ToDescriptor();

        internal static PreviewFeature Gate => FeatureGateRuntime.Register(Declaration);

        static ConfigFormPreview()
        {
            ApplyUserPreference();
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredEditMode)
                ApplyUserPreference();
        }

        private static void ApplyUserPreference()
        {
            var feature = Gate;
            if (!EditorPrefs.GetBool(EnabledPrefKey, true))
                feature.SetEnabled(false);
        }

        internal static void SetUserEnabled(bool enabled)
        {
            EditorPrefs.SetBool(EnabledPrefKey, enabled);
            InspectorWorkbench.SetEnabled(enabled);
        }

        internal static bool IsActive =>
            !EditorApplication.isPlayingOrWillChangePlaymode && Gate.IsEnabled;

        [MenuItem(EnableMenu, false, 2110)]
        private static void ToggleEnabled() => SetUserEnabled(!IsActive);

        [MenuItem(EnableMenu, true)]
        private static bool CanToggleEnabled()
        {
            Menu.SetChecked(EnableMenu, IsActive);
            return !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        [MenuItem(OpenMenu, false, 2120)]
        [MenuItem("Assets/编排共享表单", false, 2110)]
        internal static void OpenSelected() => InspectorTargets.Choose(Selection.activeObject, Open);

        [MenuItem(OpenMenu, true)]
        [MenuItem("Assets/编排共享表单", true)]
        private static bool CanOpenSelected() =>
            !EditorApplication.isPlayingOrWillChangePlaymode && InspectorTargets.CanChoose(Selection.activeObject);

        [MenuItem(WorkbenchMenu, false, 2116)]
        [MenuItem("Assets/调参工作台", false, 2109)]
        private static void OpenWorkbench() => OpenValues(Selection.activeObject as ScriptableObject);

        [MenuItem(WorkbenchMenu, true)]
        [MenuItem("Assets/调参工作台", true)]
        private static bool CanOpenWorkbench() => !EditorApplication.isPlayingOrWillChangePlaymode && InspectorTargets.IsAsset(Selection.activeObject as ScriptableObject);

        [MenuItem("CONTEXT/MonoBehaviour/编排类型布局", false, 2111)]
        private static void ArrangeComponent(MenuCommand command) => Open(command.context);

        [MenuItem("CONTEXT/MonoBehaviour/编排类型布局", true)]
        private static bool CanArrangeComponent(MenuCommand command) =>
            !EditorApplication.isPlayingOrWillChangePlaymode && InspectorTargets.CanArrange(command.context);

        internal static void Open(UnityEngine.Object source) => OpenWorkspace(source, true);
        internal static void OpenValues(ScriptableObject source) => OpenWorkspace(source, false);

        private static void OpenWorkspace(UnityEngine.Object source, bool arrange)
        {
            var window = EditorWindow.GetWindow<ConfigFormWindow>();
            window.titleContent = new GUIContent("配置工作台");
            window.minSize = new Vector2(300, 350);
            window.Show();
            window.OpenSample(source);
            if (window.IsEditing(source)) window.ShowMode(arrange);
        }

        internal static void Activate()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("请在编辑模式使用共享配置。");
            Gate.SetEnabled(true);
        }

        internal static ConfigFormLayout LoadTemplate(UnityEngine.Object sample) => InspectorLayoutStore.Load(sample);
    }
}
