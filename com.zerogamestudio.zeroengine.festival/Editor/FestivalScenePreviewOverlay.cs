using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using ZeroEngine.Festival.Unity;

namespace ZeroEngine.Festival.Editor
{
    /// <summary>
    /// Compact SceneView Overlay so artists and designers can toggle festival previews directly
    /// while placing standalone decoration prefabs in Prefab Stage or Scenes.
    /// </summary>
    [Overlay(typeof(SceneView), OverlayId, "节日预览", defaultDisplay = false)]
    public sealed class FestivalScenePreviewOverlay : IMGUIOverlay
    {
        public const string OverlayId = "zeroengine.festival.scene-preview";

        public override void OnGUI()
        {
            FestivalCatalogAsset catalog = FestivalEditorPreviewController.GetOrFindCatalog();
            FestivalSnapshot current = Application.isPlaying
                ? FestivalRuntime.Current
                : FestivalEditorPreviewController.EditPreviewSnapshot;

            GUILayout.BeginVertical(GUILayout.MinWidth(180));

            string status = Application.isPlaying
                ? (current != null && current.HasActiveFestival ? $"运行中：{current.PrimaryFestival.DisplayName}" : "运行中：原版")
                : (FestivalEditorPreviewController.IsEditPreviewActive && current != null && current.HasActiveFestival
                    ? $"预览中：{current.PrimaryFestival.DisplayName}"
                    : "未预览（原状）");

            GUILayout.Label(status, EditorStyles.miniBoldLabel);

            if (GUILayout.Button(Application.isPlaying ? "恢复自动" : "还原原状"))
                FestivalEditorPreviewController.ClearPreview();

            if (catalog != null && catalog.Festivals != null)
            {
                for (int i = 0; i < catalog.Festivals.Count; i++)
                {
                    FestivalDefinitionAsset def = catalog.Festivals[i];
                    if (def == null) continue;
                    bool isCurrent = current != null && current.IsPrimary(def.FestivalId);
                    if (GUILayout.Button(isCurrent ? $"● {def.DisplayName}" : def.DisplayName))
                        FestivalEditorPreviewController.PreviewFestival(def.FestivalId, catalog);
                }
            }
            else
            {
                EditorGUILayout.HelpBox("未找到 FestivalCatalogAsset", MessageType.None);
            }

            GUILayout.EndVertical();
        }
    }
}
