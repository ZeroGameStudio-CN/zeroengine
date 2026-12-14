using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    [Serializable]
    internal sealed class ConfigFormSlot
    {
        public string path;
        public string signature;
        public string label;
        public bool pinned;
        public bool linkInSummary;
        public InspectorDisplay display;

        internal ConfigFormSlot Copy() => new() { path = path, signature = signature, label = label, pinned = pinned, linkInSummary = linkInSummary, display = display };

        internal void Bind(ConfigFormField field)
        {
            path = field.Path;
            signature = field.Signature;
        }
    }

    [Serializable]
    internal sealed class ConfigFormGroup
    {
        public string label;
        public InspectorSectionRole role;
        public bool pairShortFields;
        public List<ConfigFormSlot> fields = new();

        internal ConfigFormGroup Copy() => new()
        {
            label = label,
            role = role,
            pairShortFields = pairShortFields,
            fields = fields?.ConvertAll(field => field?.Copy()) ?? new List<ConfigFormSlot>()
        };
    }

    [UnityEngine.Scripting.APIUpdating.MovedFrom(true,"POB.Editor.ConfigForms","POB.ConfigForms.Editor","ConfigFormLayout")]
    public sealed class ConfigFormLayout : ScriptableObject
    {
        internal const int CurrentVersion = 1;

        [SerializeField] internal int version = CurrentVersion;
        [SerializeField] internal MonoScript targetScript;
        [SerializeField] internal string assetKind;
        [SerializeField] internal InspectorTone coverTone;
        [SerializeField] internal List<ConfigFormGroup> groups = new();

        internal void CopyFrom(ConfigFormLayout source)
        {
            version = source.version;
            targetScript = source.targetScript;
            assetKind = source.assetKind;
            coverTone = source.coverTone;
            groups = source.groups?.ConvertAll(group => group?.Copy()) ?? new List<ConfigFormGroup>();
        }

        internal static string MemberName(string path)
        {
            const string suffix = ">k__BackingField";
            return path.StartsWith("<", StringComparison.Ordinal) && path.EndsWith(suffix, StringComparison.Ordinal)
                ? path.Substring(1, path.Length - suffix.Length - 1)
                : path;
        }

        internal static List<ConfigFormField> ReadFields(SerializedObject source)
        {
            source.UpdateIfRequiredOrScript();
            using var property = source.GetIterator();
            var fields = new List<ConfigFormField>();
            for (bool enterChildren = true; property.NextVisible(enterChildren); enterChildren = false)
            {
                if (property.propertyPath == "m_Script") continue;
                var signature = $"{property.propertyType}:{property.type}";
                fields.Add(new ConfigFormField(property.propertyPath, property.displayName, signature));
            }

            return fields;
        }

        internal static bool CanPin(SerializedProperty property) =>
            property != null && ((property.isArray && property.propertyType != SerializedPropertyType.String) ||
                property.propertyType is SerializedPropertyType.Integer or SerializedPropertyType.Float or
                    SerializedPropertyType.Enum or SerializedPropertyType.Boolean or SerializedPropertyType.ObjectReference);
    }
}
