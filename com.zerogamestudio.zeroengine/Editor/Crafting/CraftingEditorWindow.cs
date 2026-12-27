using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Crafting;

namespace ZeroEngine.Editor.Crafting
{
    /// <summary>
    /// 合成配方编辑器窗口
    /// </summary>
    [ZeroEngine.EditorUI.EditorUiSurface]
    public class CraftingEditorWindow : EditorWindow
    {
        private CraftingCatalog _catalog = new();

        public static void ShowWindow()
        {
            var window = GetWindow<CraftingEditorWindow>("Recipe Editor");
            window.minSize = new Vector2(900, 600);
        }

        private void OnEnable() => _catalog.Refresh();
        private void OnFocus() => _catalog.Refresh();

        private void OnGUI()
        {
            ZeroEngine.EditorUI.EditorUiGUILayout.Header("Recipe Editor", "Manage crafting recipes and books");
            _catalog.Draw();
        }
    }

    [System.Serializable]
    internal sealed class CraftingCatalog : AssetCatalog<CraftingRecipeSO, RecipeBookSO, RecipeCategory>
    {
        private readonly Dictionary<RecipeUnlockType, int> _unlockCount = new();

        internal CraftingCatalog()
            : base("配方", "配方书", "New Recipe", "New Recipe Book",
                ("武器", RecipeCategory.Weapon), ("防具", RecipeCategory.Armor),
                ("消耗", RecipeCategory.Consumable))
        {
        }

        protected override (RecipeCategory Category, int Order, string Name, string Id) Describe(CraftingRecipeSO item)
            => (item.Category, item.SortOrder, item.DisplayName, item.RecipeId);

        protected override (int Order, string Name) DescribeGroup(RecipeBookSO group)
            => (group.SortOrder, group.DisplayName);

        protected override void InitializeItem(CraftingRecipeSO item, string id)
            => item.DisplayName = item.RecipeId = id;

        protected override void InitializeGroup(RecipeBookSO group, string id)
            => group.DisplayName = group.BookId = id;

        protected override string GroupSummary(RecipeBookSO group)
            => $"{group.Recipes?.Count ?? 0} 个配方";

        protected override (Sprite Icon, int Size, string Summary, Color Color) Row(CraftingRecipeSO item, bool selected)
        {
            var output = item.GetMainOutput();
            var icon = output != null && output.Icon != null ? output.Icon : item.Icon;
            string time = item.CraftTime > 0 ? $"{item.CraftTime}秒" : "即时";
            string success = item.SuccessRate < 1f ? $"{item.SuccessRate * 100:F0}%" : "100%";
            return (icon, 32, $"{item.Ingredients.Count}材料 | {time} | {success}", RowColor(selected));
        }

        protected override void DrawDetails()
        {
            // 基本信息
            EditorGUILayout.LabelField("基本信息", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField("ID", Selected.RecipeId);
            EditorGUILayout.LabelField("分类", Selected.Category.ToString());
            EditorGUILayout.LabelField("合成时间", Selected.CraftTime > 0 ? $"{Selected.CraftTime} 秒" : "即时");
            EditorGUILayout.LabelField("成功率", $"{Selected.SuccessRate * 100:F0}%");
            if (Selected.GreatSuccessRate > 0)
            {
                EditorGUILayout.LabelField("大成功率", $"{Selected.GreatSuccessRate * 100:F0}%");
            }
            if (!string.IsNullOrEmpty(Selected.RequiredWorkbench))
            {
                EditorGUILayout.LabelField("需要工作台", Selected.RequiredWorkbench);
            }
            EditorGUI.indentLevel--;

            EditorGUILayout.Space(10);

            // 材料
            EditorGUILayout.LabelField($"材料 ({Selected.Ingredients.Count})", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            foreach (var ingredient in Selected.Ingredients)
            {
                if (ingredient.Item != null)
                {
                    EditorGUILayout.BeginHorizontal();
                    if (ingredient.Item.Icon != null)
                    {
                        GUILayout.Box(ingredient.Item.Icon.texture, GUILayout.Width(20), GUILayout.Height(20));
                    }
                    string consumed = ingredient.IsConsumed ? "" : " (不消耗)";
                    EditorGUILayout.LabelField($"{ingredient.Item.ItemName} x{ingredient.Amount}{consumed}");
                    EditorGUILayout.EndHorizontal();
                }
            }
            EditorGUI.indentLevel--;

            EditorGUILayout.Space(10);

            // 产出
            EditorGUILayout.LabelField($"产出 ({Selected.Outputs.Count})", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            foreach (var output in Selected.Outputs)
            {
                if (output.Item != null)
                {
                    EditorGUILayout.BeginHorizontal();
                    if (output.Item.Icon != null)
                    {
                        GUILayout.Box(output.Item.Icon.texture, GUILayout.Width(20), GUILayout.Height(20));
                    }
                    string probStr = output.Probability < 1f ? $" ({output.Probability * 100:F0}%)" : "";
                    string bonusStr = output.BonusAmount > 0 ? $" (+{output.BonusAmount})" : "";
                    EditorGUILayout.LabelField($"{output.Item.ItemName} x{output.BaseAmount}{bonusStr}{probStr}");
                    EditorGUILayout.EndHorizontal();
                }
            }
            EditorGUI.indentLevel--;

            EditorGUILayout.Space(10);

            // 解锁条件
            EditorGUILayout.LabelField("解锁条件", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField("解锁方式", Selected.UnlockType.ToString());
            switch (Selected.UnlockType)
            {
                case RecipeUnlockType.Level:
                    EditorGUILayout.LabelField("需要等级", Selected.UnlockLevel.ToString());
                    break;
                case RecipeUnlockType.Quest:
                    EditorGUILayout.LabelField("需要任务", Selected.UnlockQuestId);
                    break;
                case RecipeUnlockType.Achievement:
                    EditorGUILayout.LabelField("需要成就", Selected.UnlockAchievementId);
                    break;
                case RecipeUnlockType.Item:
                    if (Selected.UnlockItem != null)
                    {
                        EditorGUILayout.LabelField("学习物品", Selected.UnlockItem.ItemName);
                    }
                    break;
                case RecipeUnlockType.Relationship:
                    EditorGUILayout.LabelField("NPC", Selected.UnlockRelationshipNpcId);
                    EditorGUILayout.LabelField("好感等级", Selected.UnlockRelationshipLevel.ToString());
                    break;
            }
            EditorGUI.indentLevel--;

            // 技能
            if (!string.IsNullOrEmpty(Selected.SkillId))
            {
                EditorGUILayout.Space(10);
                EditorGUILayout.LabelField("技能经验", EditorStyles.boldLabel);
                EditorGUI.indentLevel++;
                EditorGUILayout.LabelField("技能ID", Selected.SkillId);
                EditorGUILayout.LabelField("经验奖励", Selected.ExpReward.ToString());
                if (Selected.RequiredSkillLevel > 0)
                {
                    EditorGUILayout.LabelField("需要等级", Selected.RequiredSkillLevel.ToString());
                }
                EditorGUI.indentLevel--;
            }
        }

        protected override void DrawStatistics()
        {
            EditorGUILayout.LabelField("配方统计", EditorStyles.boldLabel);
            EditorGUILayout.Space(10);

            // 总览
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("总览", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"配方总数: {Items.Count}");
            EditorGUILayout.LabelField($"配方书数: {Groups.Count}");
            EditorGUILayout.EndVertical();

            EditorGUILayout.Space(10);

            _unlockCount.Clear();
            int instantCount = 0;
            int timedCount = 0;

            foreach (var recipe in Items)
            {
                CountCategory(recipe.Category);
                _unlockCount.TryGetValue(recipe.UnlockType, out int count);
                _unlockCount[recipe.UnlockType] = count + 1;

                if (recipe.CraftTime > 0)
                    timedCount++;
                else
                    instantCount++;
            }

            DrawCategoryCounts("分类统计");
            EditorGUILayout.Space(10);

            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("解锁方式统计", EditorStyles.boldLabel);
            foreach (var kvp in _unlockCount)
            {
                EditorGUILayout.LabelField($"{kvp.Key}: {kvp.Value}");
            }

            EditorGUILayout.Space(5);
            EditorGUILayout.LabelField($"即时合成: {instantCount}");
            EditorGUILayout.LabelField($"延时合成: {timedCount}");

            EditorGUILayout.EndVertical();
        }
    }
}
