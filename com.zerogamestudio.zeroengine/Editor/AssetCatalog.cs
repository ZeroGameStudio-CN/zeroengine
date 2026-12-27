using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Editor
{
    // One instance per window. Asset fields are read live so inspector edits are
    // visible without rebuilding a cached search index.
    [Serializable]
    internal abstract class AssetCatalog<TItem, TGroup, TCategory>
        where TItem : ScriptableObject
        where TGroup : ScriptableObject
        where TCategory : struct, Enum
    {
        private readonly string _itemName;
        private readonly string _groupName;
        private readonly string _itemFile;
        private readonly string _groupFile;
        private readonly string[] _tabs;
        private readonly (string Label, TCategory Value)[] _filters;
        private readonly Dictionary<TCategory, (int Count, int Points)> _counts = new();
        protected readonly List<TItem> Items = new();
        protected readonly List<TGroup> Groups = new();
        private Vector2 _scrollPosition;
        private Vector2 _detailScrollPosition;
        private string _searchFilter = "";
        private TCategory? _filter;
        protected TItem Selected { get; set; }
        private int _tabIndex;

        protected AssetCatalog(string itemName, string groupName, string itemFile, string groupFile,
            params (string Label, TCategory Value)[] filters)
        {
            _itemName = itemName;
            _groupName = groupName;
            _tabs = new[] { itemName + "列表", groupName, "统计" };
            _itemFile = itemFile;
            _groupFile = groupFile;
            _filters = filters;
        }

        protected abstract (TCategory Category, int Order, string Name, string Id) Describe(TItem item);
        protected abstract (int Order, string Name) DescribeGroup(TGroup group);
        protected abstract (Sprite Icon, int Size, string Summary, Color Color) Row(TItem item, bool selected);
        protected abstract string GroupSummary(TGroup group);
        protected abstract void InitializeItem(TItem item, string id);
        protected abstract void InitializeGroup(TGroup group, string id);
        protected abstract void DrawDetails();
        protected abstract void DrawStatistics();

        internal void Refresh()
        {
            Load(Items, CompareItems);
            Load(Groups, (a, b) => DescribeGroup(a).Order.CompareTo(DescribeGroup(b).Order));
        }

        private static void Load<T>(List<T> assets, Comparison<T> compare) where T : ScriptableObject
        {
            assets.Clear();
            foreach (var guid in AssetDatabase.FindAssets("t:" + typeof(T).Name))
            {
                var asset = AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));
                if (asset != null) assets.Add(asset);
            }
            assets.Sort(compare);
        }

        private int CompareItems(TItem a, TItem b)
        {
            var left = Describe(a);
            var right = Describe(b);
            int result = Comparer<TCategory>.Default.Compare(left.Category, right.Category);
            if (result == 0) result = left.Order.CompareTo(right.Order);
            return result != 0 ? result : string.Compare(left.Name, right.Name);
        }

        internal void Draw()
        {
            _tabIndex = GUILayout.Toolbar(_tabIndex, _tabs, GUILayout.Height(30));
            EditorGUILayout.Space(5);
            switch (_tabIndex)
            {
                case 0:
                    EditorGUILayout.BeginHorizontal();
                    DrawList();
                    DrawSelection();
                    EditorGUILayout.EndHorizontal();
                    break;
                case 1:
                    DrawGroups();
                    break;
                case 2:
                    _counts.Clear();
                    DrawStatistics();
                    break;
            }
        }

        private void DrawList()
        {
            EditorGUILayout.BeginVertical(GUILayout.Width(280));
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            _searchFilter = EditorGUILayout.TextField(_searchFilter, EditorStyles.toolbarSearchField);
            if (GUILayout.Button("", GUI.skin.FindStyle("ToolbarSearchCancelButton")))
            {
                _searchFilter = "";
                GUI.FocusControl(null);
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            FilterButton("全部", null);
            foreach (var filter in _filters) FilterButton(filter.Label, filter.Value);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("新建", GUILayout.Height(24)))
            {
                var item = Create<TItem>("新建" + _itemName, _itemFile, InitializeItem);
                if (item != null)
                {
                    Selected = item;
                    Selection.activeObject = item;
                }
            }
            if (GUILayout.Button("刷新", GUILayout.Height(24))) Refresh();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(4);

            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);
            TCategory? lastCategory = null;
            var search = _searchFilter?.ToLower();
            foreach (var item in Items)
            {
                var info = Describe(item);
                if (_filter.HasValue && !Nullable.Equals(_filter, info.Category)) continue;
                if (!string.IsNullOrEmpty(search) && info.Name?.ToLower().Contains(search) != true
                    && info.Id?.ToLower().Contains(search) != true) continue;

                if (!_filter.HasValue && !Nullable.Equals(lastCategory, info.Category))
                {
                    lastCategory = info.Category;
                    EditorGUILayout.LabelField(info.Category.ToString(), EditorStyles.boldLabel);
                }
                DrawItem(item, info.Name);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private void FilterButton(string label, TCategory? value)
        {
            var style = Nullable.Equals(_filter, value) ? EditorStyles.toolbarButton : EditorStyles.miniButton;
            if (GUILayout.Button(label, style)) _filter = value;
        }

        protected static Color RowColor(bool selected) => selected ? new Color(0.3f, 0.6f, 1f) : Color.white;

        private void DrawItem(TItem item, string title)
        {
            var row = Row(item, Selected == item);
            GUI.backgroundColor = row.Color;
            EditorGUILayout.BeginHorizontal("box");
            if (row.Icon != null)
                GUILayout.Box(row.Icon.texture, GUILayout.Width(row.Size), GUILayout.Height(row.Size));
            else
                GUILayout.Box("?", GUILayout.Width(row.Size), GUILayout.Height(row.Size));
            DrawLabels(title, row.Summary);
            EditorGUILayout.EndHorizontal();
            if (Event.current.type == EventType.MouseDown &&
                GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition))
            {
                Selected = item;
                Selection.activeObject = item;
                Event.current.Use();
            }
            GUI.backgroundColor = Color.white;
        }

        private static void DrawLabels(string title, string summary)
        {
            EditorGUILayout.BeginVertical();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            EditorGUILayout.LabelField(summary, EditorStyles.miniLabel);
            EditorGUILayout.EndVertical();
        }

        private void DrawSelection()
        {
            EditorGUILayout.BeginVertical();
            if (Selected == null)
            {
                EditorGUILayout.HelpBox($"选择一个{_itemName}查看详情", MessageType.Info);
                EditorGUILayout.EndVertical();
                return;
            }

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            EditorGUILayout.LabelField(Describe(Selected).Name, EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("定位", EditorStyles.toolbarButton))
            {
                EditorGUIUtility.PingObject(Selected);
                Selection.activeObject = Selected;
            }
            if (GUILayout.Button("编辑", EditorStyles.toolbarButton)) Selection.activeObject = Selected;
            EditorGUILayout.EndHorizontal();

            _detailScrollPosition = EditorGUILayout.BeginScrollView(_detailScrollPosition);
            DrawDetails();
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        private void DrawGroups()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.BeginVertical(GUILayout.Width(250));
            EditorGUILayout.LabelField(_groupName, EditorStyles.boldLabel);
            if (GUILayout.Button("新建" + _groupName, GUILayout.Height(24)))
            {
                var group = Create<TGroup>("新建" + _groupName, _groupFile, InitializeGroup);
                if (group != null) Selection.activeObject = group;
            }

            EditorGUILayout.Space(4);
            foreach (var group in Groups)
            {
                EditorGUILayout.BeginHorizontal("box");
                DrawLabels(DescribeGroup(group).Name, GroupSummary(group));
                if (GUILayout.Button("编辑", GUILayout.Width(40))) Selection.activeObject = group;
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndVertical();

            EditorGUILayout.BeginVertical();
            EditorGUILayout.HelpBox($"选择{_groupName}进行编辑", MessageType.Info);
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
        }

        private T Create<T>(string title, string file, Action<T, string> initialize) where T : ScriptableObject
        {
            var path = EditorUtility.SaveFilePanelInProject(title, file, "asset", "选择保存位置");
            if (string.IsNullOrEmpty(path)) return null;
            var asset = ScriptableObject.CreateInstance<T>();
            initialize(asset, Path.GetFileNameWithoutExtension(path));
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            Refresh();
            return asset;
        }

        protected void CountCategory(TCategory category, int points = 0)
        {
            _counts.TryGetValue(category, out var current);
            _counts[category] = (current.Count + 1, current.Points + points);
        }

        protected void DrawCategoryCounts(string title, bool showPoints = false)
        {
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            foreach (var pair in _counts)
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(pair.Key.ToString(), GUILayout.Width(100));
                if (!showPoints)
                    EditorGUILayout.LabelField($"{pair.Value.Count} 个");
                else
                {
                    EditorGUILayout.LabelField($"{pair.Value.Count} 个", GUILayout.Width(60));
                    EditorGUILayout.LabelField($"{pair.Value.Points} 点");
                }
                float ratio = (float)pair.Value.Count / Items.Count;
                EditorGUI.ProgressBar(GUILayoutUtility.GetRect(100, 16), ratio, $"{ratio * 100:F1}%");
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndVertical();
        }
    }
}
