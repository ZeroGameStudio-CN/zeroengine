using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.EditorUI
{
    public class SearchableStringPickerWindow : EditorWindow
    {
        public readonly struct Option
        {
            public readonly string Label;
            public readonly string Value;

            public Option(string label, string value)
            {
                Label = string.IsNullOrWhiteSpace(label) ? value ?? string.Empty : label;
                Value = value ?? string.Empty;
            }
        }

        /// <summary>Localized labels for a searchable dropdown. Missing labels use the default text.</summary>
        public readonly struct DropdownText
        {
            public DropdownText(string noOptions, string noMatches, string manualInput)
            {
                NoOptions = noOptions;
                NoMatches = noMatches;
                ManualInput = manualInput;
            }

            public string NoOptions { get; }
            public string NoMatches { get; }
            public string ManualInput { get; }
        }

        protected List<Option> allOptions;
        private List<(Option option, int score)> scoredOptions;
        private List<Option> filteredOptions;
        private Action<string> onSelect;
        private Action onManualInput;
        private string dropdownTitle;
        private DropdownText dropdownText;

        private string searchText = "";
        private Vector2 scrollPos;
        private int selectedIndex = -1;
        private bool focusRequested;
        private string initialSelectText = "";
        private static SearchableStringPickerWindow currentInstance;
        private static GUIStyle dropdownPadding;

        public static void Open(List<string> options, Action<string> onSelect, Rect memoryRect, string initialText)
        {
            Open(options?.Select(option => new Option(option, option)).ToList(), onSelect, memoryRect, initialText);
        }

        public static void Open(List<Option> options, Action<string> onSelect, Rect memoryRect, string initialText) =>
            OpenUtility<SearchableStringPickerWindow>(options, onSelect, memoryRect, initialText);

        public static void OpenDropdown(List<Option> options, Action<string> onSelect, Rect screenAnchor,
            string title, Action onManualInput = null, DropdownText text = default) =>
            OpenDropdown<SearchableStringPickerWindow>(options, onSelect, screenAnchor, title, onManualInput, text);

        protected static void OpenUtility<TWindow>(List<Option> options, Action<string> onSelect,
            Rect memoryRect, string initialText) where TWindow : SearchableStringPickerWindow
        {
            var window = CreatePicker<TWindow>(options, onSelect, initialText);
            window.titleContent = new GUIContent("Select Value");
            window.position = memoryRect;
            window.ShowUtility();
        }

        protected static void OpenDropdown<TWindow>(List<Option> options, Action<string> onSelect,
            Rect screenAnchor, string title, Action onManualInput, DropdownText text)
            where TWindow : SearchableStringPickerWindow
        {
            var window = CreatePicker<TWindow>(options, onSelect, string.Empty);
            window.dropdownTitle = string.IsNullOrWhiteSpace(title) ? "Select Value" : title;
            window.dropdownText = text;
            window.onManualInput = onManualInput;
            window.titleContent = new GUIContent(window.dropdownTitle);
            if (window.allOptions.Count > 0)
                window.selectedIndex = 0;
            float listHeight = Mathf.Clamp(4f + window.allOptions.Count * 22f, 34f, 220f);
            window.ShowAsDropDown(screenAnchor, new Vector2(320f, listHeight + (onManualInput == null ? 56f : 78f)));
        }

        private static TWindow CreatePicker<TWindow>(List<Option> options, Action<string> onSelect,
            string initialText) where TWindow : SearchableStringPickerWindow
        {
            if (currentInstance)
                currentInstance.Close();

            var window = CreateInstance<TWindow>();
            currentInstance = window;
            window.allOptions = options == null ? new List<Option>() : new List<Option>(options);
            window.filteredOptions = new List<Option>(window.allOptions);
            window.scoredOptions = new List<(Option, int)>();
            window.onSelect = onSelect;
            window.initialSelectText = initialText ?? string.Empty;
            window.focusRequested = true;
            return window;
        }

        protected void OnDestroy()
        {
            if (currentInstance == this) currentInstance = null;
        }

        protected void OnGUI()
        {
            if (focusRequested)
            {
                GUI.FocusControl("SearchField");
                if (!string.IsNullOrEmpty(initialSelectText))
                {
                    searchText = initialSelectText;
                    ApplyFilter();
                }

                focusRequested = false;
            }

            HandleKeyboardInput();

            bool isDropdown = dropdownTitle != null;
            var bodyStyle = isDropdown
                ? dropdownPadding ??= new GUIStyle { padding = new RectOffset(8, 8, 7, 7) }
                : GUIStyle.none;
            using var body = new EditorGUILayout.VerticalScope(bodyStyle);
            if (isDropdown)
                EditorGUILayout.LabelField(dropdownTitle, EditorStyles.boldLabel);
            else
                EditorGUILayout.Space();

            EditorGUI.BeginChangeCheck();
            GUI.SetNextControlName("SearchField");
            searchText = EditorGUILayout.TextField(searchText,
                isDropdown ? EditorStyles.toolbarSearchField : EditorStyles.textField);
            if (EditorGUI.EndChangeCheck())
            {
                ApplyFilter();
            }

            scrollPos = EditorGUILayout.BeginScrollView(scrollPos,
                isDropdown ? GUILayout.ExpandHeight(true) : GUILayout.Height(300));
            if (isDropdown && filteredOptions.Count == 0)
            {
                string message = allOptions.Count == 0
                    ? dropdownText.NoOptions ?? "No options"
                    : dropdownText.NoMatches ?? "No matching options";
                EditorGUILayout.LabelField(message, EditorStyles.centeredGreyMiniLabel);
            }

            for (int i = 0; i < filteredOptions.Count; i++)
            {
                var option = filteredOptions[i];
                var rect = EditorGUILayout.GetControlRect(false,
                    isDropdown ? 21f : EditorGUIUtility.singleLineHeight);

                if (i == selectedIndex)
                    EditorGUI.DrawRect(rect, new Color(0.24f, 0.48f, 0.90f));
                else if (isDropdown && rect.Contains(Event.current.mousePosition))
                    EditorGUI.DrawRect(rect, EditorGUIUtility.isProSkin
                        ? new Color(1f, 1f, 1f, 0.07f)
                        : new Color(0f, 0f, 0f, 0.07f));

                DrawOptionWithHighlight(rect, option.Label, searchText);

                if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
                {
                    ConfirmSelection(option);
                }
            }

            EditorGUILayout.EndScrollView();
            if (onManualInput != null &&
                GUILayout.Button(dropdownText.ManualInput ?? "Enter manually", EditorStyles.miniButton))
            {
                onManualInput();
                Close();
            }
        }

        private void DrawOptionWithHighlight(Rect rect, string text, string search)
        {
            if (string.IsNullOrEmpty(search))
            {
                EditorGUI.LabelField(rect, text);
                return;
            }

            var matchIndices = new HashSet<int>();
            int searchIndex = 0;

            for (int i = 0; i < text.Length && searchIndex < search.Length; i++)
            {
                if (char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(search[searchIndex]))
                {
                    matchIndices.Add(i);
                    searchIndex++;
                }
            }

            var builder = new System.Text.StringBuilder();
            bool inHighlight = false;

            for (int i = 0; i < text.Length; i++)
            {
                bool isHighlighted = matchIndices.Contains(i);

                if (isHighlighted && !inHighlight)
                {
                    builder.Append("<color=red>");
                    inHighlight = true;
                }
                else if (!isHighlighted && inHighlight)
                {
                    builder.Append("</color>");
                    inHighlight = false;
                }

                builder.Append(text[i]);
            }

            if (inHighlight) builder.Append("</color>");

            var labelStyle = new GUIStyle(GUI.skin.label)
            {
                richText = true
            };

            EditorGUI.LabelField(rect, builder.ToString(), labelStyle);
        }

        private void HandleKeyboardInput()
        {
            var e = Event.current;
            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.DownArrow)
                {
                    selectedIndex = Mathf.Min(filteredOptions.Count - 1, selectedIndex + 1);
                    e.Use();
                }
                else if (e.keyCode == KeyCode.UpArrow)
                {
                    selectedIndex = Mathf.Max(0, selectedIndex - 1);
                    e.Use();
                }
                else if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    if (selectedIndex >= 0 && selectedIndex < filteredOptions.Count)
                    {
                        var option = filteredOptions[selectedIndex];
                        if (dropdownTitle != null ||
                            string.Equals(searchText, option.Label, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(searchText, option.Value, StringComparison.OrdinalIgnoreCase))
                        {
                            ConfirmSelection(option);
                        }
                        else
                        {
                            searchText = option.Label;
                            ApplyFilter();
                        }
                    }

                    e.Use();
                }
                else if (e.keyCode == KeyCode.Tab)
                {
                    if (selectedIndex >= 0 && selectedIndex < filteredOptions.Count)
                    {
                        searchText = filteredOptions[selectedIndex].Label;
                        ApplyFilter();
                    }

                    e.Use();
                }
                else if (e.keyCode == KeyCode.Escape)
                {
                    Close();
                    e.Use();
                }
            }
        }

        protected void ConfirmSelection(Option option)
        {
            onSelect?.Invoke(option.Value);
            Close();
        }

        private void ApplyFilter()
        {
            if (string.IsNullOrEmpty(searchText))
            {
                filteredOptions = new List<Option>(allOptions);
            }
            else
            {
                scoredOptions = allOptions
                    .Select(x => (x, CalculateFuzzyScore($"{x.Label} {x.Value}", searchText)))
                    .Where(pair => pair.Item2 > 0)
                    .OrderByDescending(pair => pair.Item2)
                    .ThenBy(pair => pair.Item1.Label.Length)
                    .ToList();

                filteredOptions = scoredOptions.Select(pair => pair.Item1).ToList();
            }

            if (!string.IsNullOrEmpty(searchText))
            {
                // A stable ID is ordinal even though fuzzy search is case-insensitive.
                selectedIndex = filteredOptions.FindIndex(x => string.Equals(x.Value, searchText, StringComparison.Ordinal));
                if (selectedIndex < 0)
                    selectedIndex = filteredOptions.FindIndex(x =>
                        string.Equals(x.Label, searchText, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(x.Value, searchText, StringComparison.OrdinalIgnoreCase));
            }

            if (selectedIndex == -1 && filteredOptions.Count > 0)
            {
                selectedIndex = 0;
            }
        }

        protected int CalculateFuzzyScore(string candidate, string pattern)
        {
            candidate = candidate.ToLower();
            pattern = pattern.ToLower();

            int score = 0;
            int consecutive = 0;
            int lastMatch = -1;
            int ci = 0;

            foreach (var t in pattern)
            {
                bool matched = false;
                while (ci < candidate.Length)
                {
                    if (candidate[ci] == t)
                    {
                        matched = true;
                        score += 100;
                        if (lastMatch + 1 == ci)
                        {
                            consecutive++;
                            score += consecutive * 15;
                        }
                        else
                        {
                            consecutive = 0;
                        }

                        lastMatch = ci;
                        ci++;
                        break;
                    }

                    ci++;
                }

                if (!matched)
                    return 0;
            }

            return score;
        }
    }
}
