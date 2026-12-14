using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    // An inferred layout belongs to its Inspector. Only an explicit workbench save creates an asset.
    internal sealed class ConfigFormInspectorPlan
    {
        internal readonly ConfigFormLayout Template;
        internal readonly IReadOnlyList<ConfigFormGroup> Groups;
        internal readonly ConfigFormResolution Resolution;
        internal readonly int FieldCount;
        internal bool Automatic => !Template;

        private ConfigFormInspectorPlan(SerializedObject source, ConfigFormLayout template)
        {
            Template = template;
            var fields = ConfigFormLayout.ReadFields(source);
            FieldCount = fields.Count;
            Groups = template ? template.groups : ConfigFormSuggestedLayout.Build(source, fields);
            Resolution = ConfigFormLayoutResolver.Resolve(fields, Groups);
            if (!Resolution.CanEdit) throw new InvalidOperationException(string.Join("\n", Resolution.Issues));
        }

        internal static ConfigFormInspectorPlan Create(UnityEditor.Editor editor, bool allowAutomatic)
        {
            if (!editor || !ConfigFormPreview.IsActive) return null;
            var target = editor.target;
            var script = InspectorTargets.Script(target);
            if (!script) return null;
            var template = InspectorLayoutStore.Load(target);
            if (!template && (!allowAutomatic || !InspectorTargets.IsProjectScript(script))) return null;
            foreach (var selected in editor.targets)
                if (!selected || selected.GetType() != target.GetType() || InspectorTargets.Script(selected) != script) return null;
            if (template && (template.version != ConfigFormLayout.CurrentVersion || template.targetScript != script))
                throw new InvalidOperationException("布局模板与所选配置类型不匹配。");
            return new ConfigFormInspectorPlan(editor.serializedObject, template);
        }
    }
}
