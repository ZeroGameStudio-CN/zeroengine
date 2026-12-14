using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;
using ZeroEngine.Preview;

namespace ZeroEngine.Inspector
{
    [CanEditMultipleObjects, CustomEditor(typeof(ScriptableObject), true, isFallback = true)]
    internal sealed class ConfigFormAssetInspector : ConfigFormFallbackInspector { }

    [CanEditMultipleObjects, CustomEditor(typeof(MonoBehaviour), true, isFallback = true)]
    internal sealed class ConfigFormComponentInspector : ConfigFormFallbackInspector { }

    internal abstract class ConfigFormFallbackInspector : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI()
        {
            if (!InspectorTargets.CanArrange(target)) return null;
            var root = new VisualElement();
            ZeTheme.Attach(root);
            root.AddToClassList("cfg-native-host");
            var toolbar = new Toolbar();
            toolbar.AddToClassList("cfg-native-toolbar");
            var layout = new ToolbarToggle { name = "config-layout", value = true,
                tooltip = "在当前 Inspector 中切换分组布局和 Unity 原始字段" };
            var search = new ToolbarSearchField { name = "inspector-search", tooltip = "查找字段、属性路径或分组" };
            search.style.flexGrow = 1;
            search.style.minWidth = 0;
            toolbar.Add(search);
            toolbar.Add(layout);
            var asset = target as ScriptableObject;
            if (asset && InspectorTargets.IsAsset(asset))
                toolbar.Add(new ToolbarButton(() => ConfigFormPreview.OpenValues(asset)) { text = "工作台" });
            else if (target is MonoBehaviour component)
                toolbar.Add(new ToolbarButton(() => ConfigFormPreview.Open(component)) { text = "编排类型布局", name = "ze-arrange-component" });
            root.Add(toolbar);
            var body = new VisualElement { name = "config-native-fields" };
            root.Add(body);
            var style = ConfigFormWindow.LoadStyleSheet();
            if (style) root.styleSheets.Add(style);
            root.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.F || !ConfigFormWindow.IsPrimaryShortcut(evt)) return;
                if (search.resolvedStyle.display == DisplayStyle.None) return;
                search.Focus();
                search.Q<TextField>()?.Focus();
                evt.StopPropagation();
            }, TrickleDown.TrickleDown);
            ConfigFormInspectorPlan plan = null;
            string issue = null;

            void Draw()
            {
                if (!this || !target) return;
                body.Unbind();
                body.Clear();
                toolbar.style.display = plan != null ? DisplayStyle.Flex : DisplayStyle.None;
                search.style.display = layout.value && plan?.FieldCount > 4 ? DisplayStyle.Flex : DisplayStyle.None;
                if (issue != null) body.Add(new ZeNoticeBanner(issue, tone: ZeTone.Warning));
                if (plan == null || !layout.value)
                    InspectorElement.FillDefaultInspector(body, serializedObject, this);
                else
                {
                    layout.text = plan.Automatic ? "自动布局" : "共享布局";
                    var form = new VisualElement();
                    form.AddToClassList("cfg-form");
                    form.AddToClassList("cfg-native-inspector");
                    ConfigFormPalette.Apply(form);
                    if (targets.Length == 1 && string.IsNullOrWhiteSpace(search.value))
                        form.Add(InspectorAssetOverview.Element(serializedObject,target,plan.Template));
                    var script = new PropertyField { bindingPath = "m_Script", label = "Script" };
                    script.SetEnabled(false);
                    form.Add(script);
                    InspectorFieldView.AppendValueFields(form, serializedObject, plan.Groups, plan.Resolution,
                        writable: true, query: search.value, nativeInspector: true);
                    body.Add(form);
                }
                if (body.panel != null) body.Bind(serializedObject);
            }

            void Resolve()
            {
                if (!this || !target) return;
                plan = null;
                issue = null;
                try { plan = ConfigFormInspectorPlan.Create(this, true); }
                catch (InvalidOperationException error) { issue = error.Message; }
                Draw();
            }

            void GateChanged(bool _) => Resolve();
            void ModeChanged(PlayModeStateChange _)
            {
                var gate = PreviewRuntime.Feature(ConfigFormPreview.Id);
                gate.Changed -= GateChanged;
                gate.Changed += GateChanged;
                Resolve();
            }
            layout.RegisterValueChangedCallback(_ => Draw());
            search.RegisterValueChangedCallback(_ => Draw());
            root.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                InspectorLayoutStore.TemplatesChanged += Resolve;
                EditorApplication.projectChanged += Resolve;
                EditorApplication.playModeStateChanged += ModeChanged;
                PreviewRuntime.Feature(ConfigFormPreview.Id).Changed += GateChanged;
                Resolve();
            });
            root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                InspectorLayoutStore.TemplatesChanged -= Resolve;
                EditorApplication.projectChanged -= Resolve;
                EditorApplication.playModeStateChanged -= ModeChanged;
                PreviewRuntime.Feature(ConfigFormPreview.Id).Changed -= GateChanged;
            });
            Resolve();
            return root;
        }
    }
}
