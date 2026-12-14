using UnityEngine;
using ZeroEngine.Preview;

namespace ZeroEngine.Inspector
{
    public static class InspectorWorkbench
    {
        public const string PackageId = "com.zerogamestudio.zeroengine.inspector";
        public static bool Enabled => ConfigFormPreview.IsActive;

        /// <summary>Show the same local review for manual and optional command-created drafts.</summary>
        public static void OpenReview() => InspectorProposalWindow.Open();

        public static void SetEnabled(bool enabled)
        {
            if (enabled) ConfigFormPreview.Activate();
            else
            {
                InspectorReview.ClearPending();
                PreviewRuntime.Feature(ConfigFormPreview.Id).SetEnabled(false);
            }
        }
        /// <summary>Author one shared layout for every instance of the component's script.</summary>
        public static void OpenLayout(MonoBehaviour component) => ConfigFormPreview.Open(component);

        public static void Open(ScriptableObject asset, bool arrange = false)
        {
            if (arrange) ConfigFormPreview.Open(asset);
            else ConfigFormPreview.OpenValues(asset);
        }
    }
}
