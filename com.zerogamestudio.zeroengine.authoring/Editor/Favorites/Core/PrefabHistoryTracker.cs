using UnityEditor;
using UnityEditor.SceneManagement;

namespace ZeroEngine.Favorites.Editor
{
    [InitializeOnLoad]
    public static class PrefabHistoryTracker
    {
        static PrefabHistoryTracker()
        {
            PrefabStage.prefabStageOpened += OnPrefabStageOpened;
        }

        private static void OnPrefabStageOpened(PrefabStage stage)
        {
            if (stage != null && PrefabHistoryStore.Shared.Enabled)
                PrefabHistoryStore.Shared.Record(stage.assetPath);
        }
    }
}
