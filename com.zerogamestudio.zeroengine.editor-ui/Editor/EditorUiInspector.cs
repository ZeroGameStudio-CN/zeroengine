using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.EditorUI
{
    /// <summary>Declares an ordered group of visible root properties for a serialized inspector.</summary>
    public sealed class EditorUiInspectorGroup
    {
        public EditorUiInspectorGroup(
            string key,
            string title,
            IReadOnlyList<string> propertyPaths,
            bool expandedByDefault = true,
            string description = null)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("A group needs a stable key.", nameof(key));

            Key = key;
            Title = title;
            PropertyPaths = propertyPaths ?? throw new ArgumentNullException(nameof(propertyPaths));
            ExpandedByDefault = expandedByDefault;
            Description = description;
        }

        public string Key { get; }
        public string Title { get; }
        public IReadOnlyList<string> PropertyPaths { get; }
        public bool ExpandedByDefault { get; }
        public string Description { get; }
    }

    /// <summary>Draws a configuration inspector with foldout state local to its host.</summary>
    public sealed class EditorUiInspector
    {
        private const string UngroupedKey = "serialized/other";
        private readonly Dictionary<(bool Serialized, string Key), bool> _expanded = new();

        /// <summary>Draws a serialized inspector and applies edits when it starts the editing session.</summary>
        /// <remarks>Existing pending edits stay staged. Use DrawSerializedLayout for explicit host ownership.</remarks>
        public bool DrawSerialized(
            SerializedObject data,
            IReadOnlyList<EditorUiInspectorGroup> groups = null,
            string description = null,
            string ungroupedTitle = null,
            Func<SerializedProperty, GUIContent> fieldLabel = null)
        {
            if (!HasTarget(data))
                return false;

            bool ownsEdits = !data.hasModifiedProperties;
            if (ownsEdits)
                data.UpdateIfRequiredOrScript();

            DrawLayout(data, groups, description, ungroupedTitle, fieldLabel);
            return ownsEdits && data.ApplyModifiedProperties();
        }

        /// <summary>Draws the header and fields in a serialized editing session owned by the host.</summary>
        public void DrawSerializedLayout(
            SerializedObject data,
            IReadOnlyList<EditorUiInspectorGroup> groups = null,
            string description = null,
            string ungroupedTitle = null,
            Func<SerializedProperty, GUIContent> fieldLabel = null)
        {
            if (HasTarget(data))
                DrawLayout(data, groups, description, ungroupedTitle, fieldLabel);
        }

        /// <summary>Suggests Unity field metrics for a measured column in an Editor host.</summary>
        public static (float LabelWidth, bool WideMode) ResolveFieldLayout(float availableWidth)
        {
            if (!(availableWidth > 0f) || float.IsInfinity(availableWidth))
                throw new ArgumentOutOfRangeException(nameof(availableWidth));

            return (Mathf.Clamp(availableWidth * 0.36f, 72f, 166f), availableWidth >= 320f);
        }

        private static bool HasTarget(SerializedObject data)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));
            return data.targetObject;
        }

        private void DrawLayout(
            SerializedObject data,
            IReadOnlyList<EditorUiInspectorGroup> groups,
            string description,
            string ungroupedTitle,
            Func<SerializedProperty, GUIContent> fieldLabel)
        {
            string title = data.isEditingMultipleObjects
                ? $"{data.targetObjects.Length} {L10n.Tr("assets selected")}"
                : data.targetObject.name;
            string typeName = ObjectNames.NicifyVariableName(data.targetObject.GetType().Name);
            EditorUiGUILayout.CompactHeader(title, description, typeName);

            string remainingTitle = ungroupedTitle ?? L10n.Tr("Properties");
            if (groups == null || groups.Count == 0)
                DrawUngrouped(data, remainingTitle, fieldLabel);
            else
                DrawGrouped(data, groups, remainingTitle, fieldLabel);
        }

        private void DrawUngrouped(SerializedObject data, string title, Func<SerializedProperty, GUIContent> fieldLabel)
        {
            using var property = data.GetIterator();
            if (!MoveToField(property, enterChildren: true))
                return;

            DrawSection((true, UngroupedKey), title, () =>
            {
                do
                    DrawProperty(property, fieldLabel);
                while (MoveToField(property));
            }, true, null);
        }

        private void DrawGrouped(
            SerializedObject data,
            IReadOnlyList<EditorUiInspectorGroup> groups,
            string ungroupedTitle,
            Func<SerializedProperty, GUIContent> fieldLabel)
        {
            foreach (var section in ResolveGroups(data, groups, ungroupedTitle))
            {
                DrawSection((true, section.Key), section.Title, () =>
                {
                    foreach (string path in section.PropertyPaths)
                    {
                        using var property = data.FindProperty(path);
                        if (property != null)
                            DrawProperty(property, fieldLabel);
                    }
                }, section.ExpandedByDefault, section.Description);
            }
        }

        private static void DrawProperty(SerializedProperty property, Func<SerializedProperty, GUIContent> fieldLabel)
        {
            GUIContent label = fieldLabel?.Invoke(property);
            if (label == null)
                EditorGUILayout.PropertyField(property, includeChildren: true);
            else
                EditorGUILayout.PropertyField(property, label, includeChildren: true);
        }

        /// <summary>Draws a caller-owned block using the same heading, spacing and foldout behavior.</summary>
        public void Section(
            string key,
            string title,
            Action drawContent,
            bool expandedByDefault = true,
            string description = null)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new ArgumentException("A section needs a stable key.", nameof(key));
            if (drawContent == null)
                throw new ArgumentNullException(nameof(drawContent));

            DrawSection((false, key), title, drawContent, expandedByDefault, description);
        }

        private void DrawSection(
            (bool Serialized, string Key) key,
            string title,
            Action drawContent,
            bool expandedByDefault,
            string description)
        {
            EditorUiStyles.EnsureCurrent();
            using (new EditorGUILayout.VerticalScope(EditorUiStyles.Card))
            {
                bool expanded = _expanded.TryGetValue(key, out bool saved) ? saved : expandedByDefault;
                Rect header = EditorGUILayout.GetControlRect(false, EditorUiTokens.StandardRowHeight,
                    GUILayout.ExpandWidth(true));
                EditorGUI.DrawRect(header, EditorUiPalette.Current.Surface);
                header.xMin += EditorUiTokens.SpaceXs;
                bool next = EditorGUI.Foldout(header, expanded, title, true, EditorUiStyles.InspectorFoldout);
                if (next != expanded)
                    _expanded[key] = next;
                if (!next)
                    return;

                if (!string.IsNullOrWhiteSpace(description))
                    GUILayout.Label(description, EditorUiStyles.HeaderSubtitle);
                GUILayout.Space(EditorUiTokens.SpaceXs);
                drawContent();
            }
        }

        internal static IReadOnlyList<EditorUiInspectorGroup> ResolveGroups(
            SerializedObject data,
            IReadOnlyList<EditorUiInspectorGroup> groups,
            string ungroupedTitle)
        {
            var paths = new List<string>();
            using (var property = data.GetIterator())
            {
                if (MoveToField(property, enterChildren: true))
                {
                    do
                        paths.Add(property.propertyPath);
                    while (MoveToField(property));
                }
            }

            var remaining = new HashSet<string>(paths, StringComparer.Ordinal);
            var sections = new List<EditorUiInspectorGroup>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (groups != null)
            {
                foreach (var group in groups)
                {
                    if (group == null)
                        continue;
                    if (!keys.Add(group.Key))
                        throw new ArgumentException("Duplicate inspector group key: " + group.Key, nameof(groups));

                    var visible = new List<string>();
                    foreach (string path in group.PropertyPaths)
                        if (remaining.Remove(path))
                            visible.Add(path);

                    if (visible.Count > 0)
                        sections.Add(new EditorUiInspectorGroup("serialized/group/" + group.Key,
                            group.Title, visible, group.ExpandedByDefault, group.Description));
                }
            }

            if (remaining.Count > 0)
                sections.Add(new EditorUiInspectorGroup(UngroupedKey, ungroupedTitle, paths.FindAll(remaining.Contains)));
            return sections;
        }

        internal static bool MoveToField(SerializedProperty property, bool enterChildren = false)
        {
            while (property.NextVisible(enterChildren))
            {
                if (property.propertyPath != "m_Script")
                    return true;
                enterChildren = false;
            }
            return false;
        }
    }
}
