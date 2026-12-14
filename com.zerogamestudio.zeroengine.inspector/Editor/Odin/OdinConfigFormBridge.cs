using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Sirenix.OdinInspector;
using Sirenix.OdinInspector.Editor;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal sealed class OdinConfigFormBridge : IDisposable
    {
        private readonly PropertyTree tree;
        private readonly OdinAttributeProcessorLocator original;
        private readonly ScopedLocator locator;
        private readonly OdinPropertyResolverLocator previousResolver;
        private readonly SingletonGroupLocator singletonLocator;
        internal static bool IsAutomaticTree(PropertyTree value) => value.AttributeProcessorLocator is ScopedLocator scoped && scoped.Automatic;

        internal static bool IsAuthoredTree(PropertyTree tree) => tree.AttributeProcessorLocator is ScopedLocator scoped && !scoped.Automatic;

        // Unity draws one default header for the GameObject. A component owns its own Odin tree.
        internal static void DrawComponentOverview(InspectorProperty group)
        {
            var tree=group.Tree;
            if (tree.AttributeProcessorLocator is not ScopedLocator scope || !scope.ComponentLayout ||
                !ReferenceEquals(group.Parent,tree.RootProperty)) return;
            foreach (var child in tree.RootProperty.Children)
            {
                if (!child.State.Visible || child.GetAttribute<ConfigFormCommonGroupAttribute>()==null &&
                    child.GetAttribute<ConfigFormSectionAttribute>()==null) continue;
                bool visible=false;
                foreach (var field in child.Children)
                    if (field.State.Visible) { visible=true; break; }
                if (!visible) continue;
                if (ReferenceEquals(group,child) && tree.UnitySerializedObject?.targetObject is MonoBehaviour component)
                {
                    scope.Overview.Read(tree.UnitySerializedObject,component,scope.ComponentLayout);
                    scope.Overview.DrawCompactCaption();
                    scope.Overview.DrawLinks();
                }
                return;
            }
        }

        internal OdinConfigFormBridge(OdinEditor editor, ConfigFormInspectorPlan plan)
        {
            var rules = new Dictionary<string, LayoutRule>(StringComparer.Ordinal);
            var usedGroups = new HashSet<string>(StringComparer.Ordinal);
            int pinnedIndex = 0;
            for (int groupIndex = 0; groupIndex < plan.Groups.Count; groupIndex++)
            {
                var group = plan.Groups[groupIndex];
                if (group.fields.Count == 0) continue;
                string name = string.IsNullOrWhiteSpace(group.label) ? "未命名分组" : group.label.Trim().Replace('/', '／');
                if (!usedGroups.Add(name))
                    throw new InvalidOperationException("请给每个分组使用不同的名称。");

                for (int index = 0; index < group.fields.Count; index++)
                {
                    var slot = group.fields[index];
                    using var property = !plan.Automatic && slot.pinned ? editor.serializedObject.FindProperty(slot.path) : null;
                    bool pinned = ConfigFormLayout.CanPin(property);
                    var rule = new LayoutRule(name, slot.label, groupIndex, pinned ? pinnedIndex++ : index, pinned, slot, group.role, group.pairShortFields);
                    rules.Add(ConfigFormLayout.MemberName(slot.path), rule);
                }
            }

            tree = editor.Tree ?? throw new InvalidOperationException("Odin 检视器尚未完成初始化。");
            var retainedParents = plan.Automatic ? new Dictionary<string, List<string>>() : FindRetainedParents(tree.RootProperty, rules);
            original = tree.AttributeProcessorLocator;
            locator = new ScopedLocator(original ?? DefaultOdinAttributeProcessorLocator.Instance,
                new Processor(rules, retainedParents, plan.Automatic),
                editor.target is MonoBehaviour && editor.targets.Length==1 ? plan.Template : null);
            previousResolver = tree.PropertyResolverLocator;
            if (!plan.Automatic && rules.Count > 0 && rules.Values
                .GroupBy(rule => (rule.Pinned, rule.Pinned ? string.Empty : rule.Group)).All(group => group.Count() == 1))
                singletonLocator = new SingletonGroupLocator(previousResolver,tree.TargetType);

            try
            {
                tree.AttributeProcessorLocator = locator;
                if (singletonLocator != null) tree.PropertyResolverLocator = singletonLocator;
                RefreshTree();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            bool restoreAttributes = ReferenceEquals(tree.AttributeProcessorLocator,locator);
            bool restoreResolver = singletonLocator != null && ReferenceEquals(tree.PropertyResolverLocator,singletonLocator);
            if (restoreAttributes) tree.AttributeProcessorLocator = original;
            if (restoreResolver) tree.PropertyResolverLocator = previousResolver;
            if (restoreAttributes || restoreResolver) RefreshTree();
        }

        private void RefreshTree()
        {
            tree.RootProperty.RefreshSetup();
            tree.UpdateTree();
        }

        private static Dictionary<string, List<string>> FindRetainedParents(
            InspectorProperty root, IReadOnlyDictionary<string, LayoutRule> rules)
        {
            var anchors = new HashSet<string>(StringComparer.Ordinal);
            var untouched = new List<(string Member, string Group)>();
            Visit(root);

            // Moving a group's only direct member can leave its untouched subgroups without a parent.
            var retained = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (member, group) in untouched)
            {
                string parent = group;
                for (int separator = parent.LastIndexOf('/'); separator > 0; separator = parent.LastIndexOf('/'))
                {
                    parent = parent.Substring(0, separator);
                    if (!anchors.Add(parent)) continue;
                    if (!retained.TryGetValue(member, out var parents))
                        retained.Add(member, parents = new List<string>());
                    parents.Add(parent);
                }
            }

            return retained;

            void Visit(InspectorProperty container)
            {
                foreach (var child in container.Children)
                {
                    if (child.Info.PropertyType == PropertyType.Group)
                    {
                        Visit(child);
                        continue;
                    }

                    string member = ConfigFormLayout.MemberName(child.Name);
                    if (rules.ContainsKey(member)) continue;
                    foreach (var group in child.GetAttributes<PropertyGroupAttribute>())
                    {
                        anchors.Add(group.GroupID);
                        untouched.Add((member, group.GroupID));
                    }
                }
            }
        }

        private sealed class LayoutRule
        {
            internal readonly string Group;
            internal readonly string Label;
            internal readonly int GroupIndex;
            internal readonly int FieldIndex;
            internal readonly bool Pinned;
            internal readonly ConfigFormSlot Slot;
            internal readonly InspectorSectionRole Role;
            internal readonly bool PairShortFields;

            internal LayoutRule(string group, string label, int groupIndex, int fieldIndex, bool pinned, ConfigFormSlot slot, InspectorSectionRole role, bool pairShortFields)
            {
                Group = group;
                Label = label;
                GroupIndex = groupIndex;
                FieldIndex = fieldIndex;
                Pinned = pinned;
                Slot = slot;
                Role = role;
                PairShortFields = pairShortFields;
            }
        }

        [OdinDontRegister]
        private sealed class Processor : OdinAttributeProcessor
        {
            private readonly IReadOnlyDictionary<string, LayoutRule> rules;
            private readonly IReadOnlyDictionary<string, List<string>> retainedParents;
            private readonly bool automatic;
            internal bool Automatic => automatic;

            internal Processor(IReadOnlyDictionary<string, LayoutRule> rules,
                IReadOnlyDictionary<string, List<string>> retainedParents, bool automatic)
            {
                this.rules = rules;
                this.retainedParents = retainedParents;
                this.automatic = automatic;
            }

            internal bool RestoreMember(InspectorProperty root, InspectorPropertyInfo copy)
            {
                var member=copy.GetMemberInfo();
                if (member==null || !rules.TryGetValue(ConfigFormLayout.MemberName(member.Name),out var rule)) return false;
                var attributes=copy.GetEditableAttributesList();
                attributes.RemoveAll(attribute => attribute is InspectorWidgetAttribute);
                ProcessChildMemberAttributes(root,member,attributes);
                copy.Order=rule.FieldIndex;
                return true;
            }

            public override bool CanProcessChildMemberAttributes(InspectorProperty parent, MemberInfo member)
            {
                if (!ReferenceEquals(parent, parent.Tree.RootProperty)) return false;
                if (automatic) return true;
                string name = ConfigFormLayout.MemberName(member.Name);
                return rules.ContainsKey(name) || retainedParents.ContainsKey(name);
            }

            public override bool CanProcessSelfAttributes(InspectorProperty property)
            {
                var member = property.Info.GetMemberInfo();
                return ConfigFormFieldVisuals.CanPreview(member) || ConfigFormFieldVisuals.HasNames(member);
            }

            // Odin's polymorphic dictionary entries can reuse child metadata built before this tree was bound.
            // The self pass sees the actual resolved member and stays local to this Inspector.
            public override void ProcessSelfAttributes(InspectorProperty property, List<Attribute> attributes)
            {
                var member = property.Info.GetMemberInfo();
                if (ConfigFormFieldVisuals.CanPreview(member)) attributes.Add(new ConfigFormVisualFieldAttribute());
                ConfigFormFieldVisuals.Localize(member, attributes);
            }

            public override void ProcessChildMemberAttributes(
                InspectorProperty parent, MemberInfo member, List<Attribute> attributes)
            {
                string name = ConfigFormLayout.MemberName(member.Name);
                if (automatic)
                {
                    attributes.Add(new ConfigFormSearchMemberAttribute());
                    // Explicit Odin composition, ordering, buttons and Odin-only data keep their own drawers.
                    if (!rules.TryGetValue(name, out var inferred) ||
                        attributes.Any(a => a is PropertyGroupAttribute or PropertyOrderAttribute)) return;
                    attributes.RemoveAll(a => a is HeaderAttribute);
                    attributes.Add(new ConfigFormSectionAttribute(inferred.Group, inferred.GroupIndex < 2,
                        -1000f + inferred.GroupIndex, inferred.GroupIndex, pairShortFields: inferred.PairShortFields));
                    attributes.Add(new PropertyOrderAttribute(inferred.FieldIndex));
                    return;
                }
                if (retainedParents.TryGetValue(name, out var parents))
                {
                    foreach (string group in parents)
                        attributes.Add(new FoldoutGroupAttribute(group, false));
                    return;
                }

                if (!rules.TryGetValue(name, out var rule)) return;
                if (rule.Slot.display.widget != InspectorWidget.Default && rule.Slot.display.Valid && member is FieldInfo fieldMember)
                {
                    using var serialized = parent.Tree.UnitySerializedObject?.FindProperty(rule.Slot.path);
                    var binding = InspectorFieldBinding.Create(serialized, fieldMember, rule.Slot.display);
                    if (binding != null) attributes.Add(new InspectorWidgetAttribute(binding));
                }
                attributes.RemoveAll(attribute => attribute is PropertyGroupAttribute or PropertyOrderAttribute or TitleAttribute or HeaderAttribute);
                if (!string.IsNullOrWhiteSpace(rule.Label))
                {
                    attributes.RemoveAll(attribute => attribute is LabelTextAttribute);
                    attributes.Add(new LabelTextAttribute(rule.Label));
                }

                if (rule.Pinned)
                {
                    if (member is FieldInfo field && (field.FieldType == typeof(Sprite) || field.FieldType == typeof(Texture2D)) &&
                        attributes.OfType<PreviewFieldAttribute>().FirstOrDefault() is { Height: > 36f } preview)
                    {
                        attributes.Remove(preview);
                        attributes.Add(new PreviewFieldAttribute(preview.PreviewGetter, 36f, preview.Alignment, preview.FilterMode));
                    }
                    attributes.Add(new ConfigFormCommonGroupAttribute());
                }
                else
                    attributes.Add(new ConfigFormSectionAttribute(rule.Group, rule.GroupIndex < 2, -1000f + rule.GroupIndex, role: rule.Role, pairShortFields: rule.PairShortFields));
                attributes.Add(new PropertyOrderAttribute(rule.FieldIndex));
            }
        }

        // With one field per group, Odin's combined finalizer can return the ungrouped default
        // infos: grouping did not change the count. Keep the native member set and use its two
        // public grouping stages separately only for this shape and the standard root resolver.
        private sealed class SingletonGroupLocator : OdinPropertyResolverLocator
        {
            private readonly OdinPropertyResolverLocator previous;
            private readonly Type nativeType, replacementType;

            internal SingletonGroupLocator(OdinPropertyResolverLocator previous, Type target)
            {
                this.previous = previous ?? DefaultOdinPropertyResolverLocator.Instance;
                nativeType = typeof(ProcessedMemberPropertyResolver<>).MakeGenericType(target);
                replacementType = typeof(SingletonMemberResolver<>).MakeGenericType(target);
            }

            public override OdinPropertyResolver GetResolver(InspectorProperty property)
            {
                var native = previous.GetResolver(property);
                if (!ReferenceEquals(property,property.Tree.RootProperty) || native?.GetType()!=nativeType) return native;
                try { return OdinPropertyResolver.Create(replacementType,property); }
                finally { (native as IDisposable)?.Dispose(); }
            }
        }

        [OdinDontRegister]
        private sealed class SingletonMemberResolver<T> : ProcessedMemberPropertyResolver<T>
        {
            protected override InspectorPropertyInfo[] GetPropertyInfos()
            {
                var originalInfos = base.GetPropertyInfos();
                if (Property.Tree.AttributeProcessorLocator is not ScopedLocator scope ||
                    originalInfos.Any(info => info.PropertyType==PropertyType.Group)) return originalInfos;

                var members = new List<InspectorPropertyInfo>(originalInfos.Length);
                bool changed = false;
                foreach (var originalInfo in originalInfos)
                {
                    var copy = originalInfo.CreateCopy();
                    changed |= scope.RestoreMember(Property,copy);
                    members.Add(copy);
                }
                if (!changed) return originalInfos;

                var order = new Dictionary<InspectorPropertyInfo,float>();
                InspectorPropertyInfoUtility.BuildPropertyGroups(Property,typeof(T),members,true,ref order);
                return InspectorPropertyInfoUtility.PerformAndBakePostGroupOrdering(members,order);
            }
        }

        private sealed class ScopedLocator : OdinAttributeProcessorLocator
        {
            private readonly OdinAttributeProcessorLocator previous;
            private readonly Processor layout;
            internal bool Automatic => layout.Automatic;

            internal readonly ConfigFormLayout ComponentLayout;
            internal readonly InspectorAssetOverview Overview;

            internal ScopedLocator(OdinAttributeProcessorLocator previous, Processor layout, ConfigFormLayout componentLayout)
            {
                this.previous = previous;
                this.layout = layout;
                ComponentLayout = componentLayout;
                if (componentLayout) Overview = new InspectorAssetOverview();
            }

            internal bool RestoreMember(InspectorProperty root, InspectorPropertyInfo info) => layout.RestoreMember(root,info);

            public override List<OdinAttributeProcessor> GetSelfProcessors(InspectorProperty property)
            {
                var processors = previous.GetSelfProcessors(property);
                if (!layout.CanProcessSelfAttributes(property)) return processors;
                var result = processors == null ? new List<OdinAttributeProcessor>() : new List<OdinAttributeProcessor>(processors);
                result.Add(layout);
                return result;
            }

            public override List<OdinAttributeProcessor> GetChildProcessors(InspectorProperty parent, MemberInfo member)
            {
                var processors = previous.GetChildProcessors(parent, member);
                if (!layout.CanProcessChildMemberAttributes(parent, member)) return processors;

                var result = processors == null ? new List<OdinAttributeProcessor>() : new List<OdinAttributeProcessor>(processors);
                result.Add(layout);
                return result;
            }
        }
    }
}
