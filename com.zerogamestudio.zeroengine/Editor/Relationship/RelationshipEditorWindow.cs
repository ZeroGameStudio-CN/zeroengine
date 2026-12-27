using UnityEditor;
using UnityEngine;
using ZeroEngine.Relationship;

namespace ZeroEngine.Editor.Relationship
{
    /// <summary>
    /// 好感度编辑器窗口
    /// </summary>
    [ZeroEngine.EditorUI.EditorUiSurface]
    public class RelationshipEditorWindow : EditorWindow
    {
        private RelationshipCatalog _catalog = new();

        public static void ShowWindow()
        {
            var window = GetWindow<RelationshipEditorWindow>("Relationship Editor");
            window.minSize = new Vector2(900, 600);
        }

        private void OnEnable() => _catalog.Refresh();
        private void OnFocus() => _catalog.Refresh();

        private void OnGUI()
        {
            ZeroEngine.EditorUI.EditorUiGUILayout.Header("Relationship Editor", "Manage NPC relationships and groups");
            _catalog.Draw();
        }
    }

    [System.Serializable]
    internal sealed class RelationshipCatalog : AssetCatalog<RelationshipDataSO, RelationshipGroupSO, NpcType>
    {
        internal RelationshipCatalog()
            : base("NPC", "NPC组", "New NPC Relationship", "New NPC Group",
                ("普通", NpcType.Normal), ("可攻略", NpcType.Romanceable), ("商人", NpcType.Merchant))
        {
        }

        protected override (NpcType Category, int Order, string Name, string Id) Describe(RelationshipDataSO item)
            => (item.NpcType, item.SortOrder, item.DisplayName, item.NpcId);

        protected override (int Order, string Name) DescribeGroup(RelationshipGroupSO group)
            => (group.SortOrder, group.DisplayName);

        protected override void InitializeItem(RelationshipDataSO item, string id)
            => item.DisplayName = item.NpcId = id;

        protected override void InitializeGroup(RelationshipGroupSO group, string id)
            => group.DisplayName = group.GroupId = id;

        protected override string GroupSummary(RelationshipGroupSO group)
            => $"{group.Members?.Count ?? 0} 个NPC";

        protected override (Sprite Icon, int Size, string Summary, Color Color) Row(RelationshipDataSO item, bool selected)
        {
            var color = RowColor(selected);
            if (item.NpcType == NpcType.Romanceable)
                color = selected ? new Color(0.8f, 0.4f, 0.6f) : new Color(1f, 0.9f, 0.95f);
            var text = $"{item.Thresholds?.Count ?? 0}等级 | {item.LikedGifts?.Count ?? 0}喜好 | {item.Events?.Count ?? 0}事件";
            return (item.Portrait, 40, text, color);
        }

        protected override void DrawDetails()
        {
            // 基本信息
            EditorGUILayout.LabelField("基本信息", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField("ID", Selected.NpcId);
            EditorGUILayout.LabelField("类型", Selected.NpcType.ToString());
            EditorGUILayout.LabelField("初始好感度", Selected.InitialPoints.ToString());
            if (Selected.DailyDecay > 0)
            {
                EditorGUILayout.LabelField("每日衰减", Selected.DailyDecay.ToString());
            }
            EditorGUILayout.LabelField("每日送礼上限", Selected.MaxGiftsPerDay.ToString());
            EditorGUILayout.LabelField("每日对话上限", Selected.MaxTalksPerDay.ToString());
            EditorGUILayout.LabelField("对话好感度", Selected.TalkPoints.ToString());
            if (!string.IsNullOrEmpty(Selected.Description))
            {
                EditorGUILayout.LabelField("描述", Selected.Description, EditorStyles.wordWrappedLabel);
            }
            EditorGUI.indentLevel--;

            EditorGUILayout.Space(10);

            // 等级阈值
            EditorGUILayout.LabelField($"等级阈值 ({Selected.Thresholds?.Count ?? 0})", EditorStyles.boldLabel);
            if (Selected.Thresholds != null && Selected.Thresholds.Count > 0)
            {
                EditorGUI.indentLevel++;
                foreach (var threshold in Selected.Thresholds)
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField(threshold.Level.ToString(), GUILayout.Width(100));
                    EditorGUILayout.LabelField($">= {threshold.RequiredPoints} 点");
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUI.indentLevel--;
            }

            EditorGUILayout.Space(10);

            // 礼物偏好
            EditorGUILayout.LabelField($"礼物偏好 (喜欢: {Selected.LikedGifts?.Count ?? 0}, 讨厌: {Selected.DislikedGifts?.Count ?? 0})", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;

            if (Selected.LikedGifts != null && Selected.LikedGifts.Count > 0)
            {
                EditorGUILayout.LabelField("喜欢:", EditorStyles.miniBoldLabel);
                foreach (var gift in Selected.LikedGifts)
                {
                    if (gift.Item != null)
                    {
                        EditorGUILayout.BeginHorizontal();
                        if (gift.Item.Icon != null)
                        {
                            GUILayout.Box(gift.Item.Icon.texture, GUILayout.Width(20), GUILayout.Height(20));
                        }
                        EditorGUILayout.LabelField($"{gift.Item.ItemName} ({gift.Preference}) +{gift.PointsChange}");
                        EditorGUILayout.EndHorizontal();
                    }
                }
            }

            if (Selected.DislikedGifts != null && Selected.DislikedGifts.Count > 0)
            {
                EditorGUILayout.LabelField("讨厌:", EditorStyles.miniBoldLabel);
                foreach (var gift in Selected.DislikedGifts)
                {
                    if (gift.Item != null)
                    {
                        EditorGUILayout.BeginHorizontal();
                        if (gift.Item.Icon != null)
                        {
                            GUILayout.Box(gift.Item.Icon.texture, GUILayout.Width(20), GUILayout.Height(20));
                        }
                        EditorGUILayout.LabelField($"{gift.Item.ItemName} ({gift.Preference}) {gift.PointsChange}");
                        EditorGUILayout.EndHorizontal();
                    }
                }
            }

            EditorGUILayout.LabelField($"默认礼物: +{Selected.DefaultGiftPoints}");
            EditorGUI.indentLevel--;

            EditorGUILayout.Space(10);

            // 事件
            EditorGUILayout.LabelField($"好感度事件 ({Selected.Events?.Count ?? 0})", EditorStyles.boldLabel);
            if (Selected.Events != null && Selected.Events.Count > 0)
            {
                EditorGUI.indentLevel++;
                foreach (var evt in Selected.Events)
                {
                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField($"[{evt.RequiredLevel}] {evt.DisplayName}");
                    if (evt.OneTime)
                    {
                        GUILayout.Label("一次性", EditorStyles.miniLabel, GUILayout.Width(40));
                    }
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUI.indentLevel--;
            }
        }

        protected override void DrawStatistics()
        {
            EditorGUILayout.LabelField("好感度统计", EditorStyles.boldLabel);
            EditorGUILayout.Space(10);

            // 总览
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("总览", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"NPC总数: {Items.Count}");
            EditorGUILayout.LabelField($"NPC组数: {Groups.Count}");
            EditorGUILayout.EndVertical();

            EditorGUILayout.Space(10);

            int totalGifts = 0;
            int totalEvents = 0;

            foreach (var npc in Items)
            {
                CountCategory(npc.NpcType);
                totalGifts += (npc.LikedGifts?.Count ?? 0) + (npc.DislikedGifts?.Count ?? 0);
                totalEvents += npc.Events?.Count ?? 0;
            }

            DrawCategoryCounts("类型统计");
            EditorGUILayout.Space(10);

            // 内容统计
            EditorGUILayout.BeginVertical("box");
            EditorGUILayout.LabelField("内容统计", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"礼物偏好总数: {totalGifts}");
            EditorGUILayout.LabelField($"好感度事件总数: {totalEvents}");
            EditorGUILayout.EndVertical();
        }
    }
}
