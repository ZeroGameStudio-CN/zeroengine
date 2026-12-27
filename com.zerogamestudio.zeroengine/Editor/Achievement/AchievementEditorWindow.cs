using UnityEditor;
using UnityEngine;
using ZeroEngine.Achievement;

namespace ZeroEngine.Editor.Achievement
{
    /// <summary>
    /// 成就编辑器窗口
    /// </summary>
    [ZeroEngine.EditorUI.EditorUiSurface]
    public class AchievementEditorWindow : EditorWindow
    {
        private AchievementCatalog _catalog = new();

        public static void ShowWindow()
        {
            var window = GetWindow<AchievementEditorWindow>("Achievement Editor");
            window.minSize = new Vector2(900, 600);
        }

        private void OnEnable() => _catalog.Refresh();
        private void OnFocus() => _catalog.Refresh();

        private void OnGUI()
        {
            ZeroEngine.EditorUI.EditorUiGUILayout.Header("Achievement Editor", "Manage achievements and groups");
            _catalog.Draw();
        }
    }

    [System.Serializable]
    internal sealed class AchievementCatalog : AssetCatalog<AchievementSO, AchievementGroupSO, AchievementCategory>
    {
        internal AchievementCatalog()
            : base("成就", "成就组", "New Achievement", "New Achievement Group",
                ("战斗", AchievementCategory.Combat), ("收集", AchievementCategory.Collection),
                ("探索", AchievementCategory.Exploration))
        {
        }

        protected override (AchievementCategory Category, int Order, string Name, string Id) Describe(AchievementSO item)
            => (item.Category, item.SortOrder, item.DisplayName, item.AchievementId);

        protected override (int Order, string Name) DescribeGroup(AchievementGroupSO group)
            => (group.SortOrder, group.DisplayName);

        protected override void InitializeItem(AchievementSO item, string id)
            => item.DisplayName = item.AchievementId = id;

        protected override void InitializeGroup(AchievementGroupSO group, string id)
            => group.DisplayName = group.GroupId = id;

        protected override string GroupSummary(AchievementGroupSO group)
            => $"{group.Achievements?.Count ?? 0} 个成就 | {group.GetTotalPoints()} 点";

        protected override (Sprite Icon, int Size, string Summary, Color Color) Row(AchievementSO item, bool selected)
        {
            var color = RowColor(selected);
            if (item.IsHidden)
                color = selected ? new Color(0.5f, 0.5f, 0.7f) : new Color(0.8f, 0.8f, 0.9f);
            var text = $"{item.Points}点 | {item.Conditions?.Count ?? 0}条件 | {item.Rewards?.Count ?? 0}奖励";
            return (item.Icon, 32, text, color);
        }

        protected override void DrawDetails()
        {
            // 基本信息
            EditorGUILayout.LabelField("基本信息", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField("ID", Selected.AchievementId);
            EditorGUILayout.LabelField("分类", Selected.Category.ToString());
            EditorGUILayout.LabelField("点数", Selected.Points.ToString());
            EditorGUILayout.LabelField("隐藏", Selected.IsHidden ? "是" : "否");
            EditorGUILayout.LabelField("可重复", Selected.Repeatable ? "是" : "否");
            if (!string.IsNullOrEmpty(Selected.Description))
            {
                EditorGUILayout.LabelField("描述", Selected.Description, EditorStyles.wordWrappedLabel);
            }
            EditorGUI.indentLevel--;

            EditorGUILayout.Space(10);

            // 条件
            EditorGUILayout.LabelField($"完成条件 ({Selected.Conditions?.Count ?? 0})", EditorStyles.boldLabel);
            if (Selected.Conditions != null && Selected.Conditions.Count > 0)
            {
                EditorGUI.indentLevel++;
                for (int i = 0; i < Selected.Conditions.Count; i++)
                {
                    var condition = Selected.Conditions[i];
                    if (condition != null)
                    {
                        string typeName = condition.GetType().Name.Replace("Condition", "");
                        EditorGUILayout.LabelField($"{i + 1}. [{typeName}] {condition.Description}");
                    }
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(10);

            // 奖励
            EditorGUILayout.LabelField($"奖励 ({Selected.Rewards?.Count ?? 0})", EditorStyles.boldLabel);
            if (Selected.Rewards != null && Selected.Rewards.Count > 0)
            {
                EditorGUI.indentLevel++;
                for (int i = 0; i < Selected.Rewards.Count; i++)
                {
                    var reward = Selected.Rewards[i];
                    if (reward != null)
                    {
                        string typeName = reward.GetType().Name.Replace("Reward", "");
                        EditorGUILayout.LabelField($"{i + 1}. [{typeName}] {reward.Description}");
                    }
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(10);

            // 前置条件
            if (Selected.Prerequisites != null && Selected.Prerequisites.Count > 0)
            {
                EditorGUILayout.LabelField($"前置成就 ({Selected.Prerequisites.Count})", EditorStyles.boldLabel);
                EditorGUI.indentLevel++;
                foreach (var prereq in Selected.Prerequisites)
                {
                    if (prereq != null)
                    {
                        EditorGUILayout.BeginHorizontal();
                        EditorGUILayout.LabelField(prereq.DisplayName);
                        if (GUILayout.Button("→", GUILayout.Width(24)))
                        {
                            Selected = prereq;
                            Selection.activeObject = prereq;
                        }
                        EditorGUILayout.EndHorizontal();
                    }
                }
                EditorGUI.indentLevel--;
            }

            if (Selected.RequiredLevel > 0)
            {
                EditorGUILayout.LabelField("需要等级", Selected.RequiredLevel.ToString());
            }

            // 标签
            if (Selected.Tags != null && Selected.Tags.Count > 0)
            {
                EditorGUILayout.Space(10);
                EditorGUILayout.LabelField("标签", EditorStyles.boldLabel);
                EditorGUILayout.BeginHorizontal();
                foreach (var tag in Selected.Tags)
                {
                    GUILayout.Label(tag, "AssetLabel");
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        protected override void DrawStatistics()
        {
            EditorGUILayout.LabelField("成就统计", EditorStyles.boldLabel);
            EditorGUILayout.Space(10);

            // 总览
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("总览", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"成就总数: {Items.Count}");

            int totalPoints = 0;
            int totalConditions = 0;
            int totalRewards = 0;
            int hiddenCount = 0;
            int repeatableCount = 0;

            foreach (var ach in Items)
            {
                totalPoints += ach.Points;
                CountCategory(ach.Category, ach.Points);
                totalConditions += ach.Conditions?.Count ?? 0;
                totalRewards += ach.Rewards?.Count ?? 0;
                if (ach.IsHidden) hiddenCount++;
                if (ach.Repeatable) repeatableCount++;
            }

            EditorGUILayout.LabelField($"总点数: {totalPoints}");
            EditorGUILayout.LabelField($"成就组数: {Groups.Count}");
            EditorGUILayout.EndVertical();

            EditorGUILayout.Space(10);

            DrawCategoryCounts("分类统计", showPoints: true);
            EditorGUILayout.Space(10);

            // 条件/奖励统计
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("条件/奖励统计", EditorStyles.boldLabel);

            EditorGUILayout.LabelField($"条件总数: {totalConditions}");
            EditorGUILayout.LabelField($"奖励总数: {totalRewards}");
            EditorGUILayout.LabelField($"隐藏成就: {hiddenCount}");
            EditorGUILayout.LabelField($"可重复成就: {repeatableCount}");
            EditorGUILayout.EndVertical();
        }
    }
}
