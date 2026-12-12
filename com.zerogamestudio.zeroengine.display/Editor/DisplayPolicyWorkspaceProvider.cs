using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Display.Editor
{
    [EditorWorkspacePanelProvider("zeroengine.display")]
    public sealed class DisplayPolicyWorkspaceProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId) =>
            panelId == "validate-display-policy" ? new ValidationPanel() : null;

        private sealed class ValidationPanel : IEditorWorkspacePanel
        {
            private readonly EditorWorkspaceAction _validate = new EditorWorkspaceAction(
                new GUIContent("检查显示策略资源", "扫描项目中的 DisplayPolicyAsset，在控制台列出警告和检查总数。"),
                DisplayPolicyAssetValidator.ValidateAllProjectAssets,
                EditorWorkspaceActionSafety.ReadOnly,
                EditorWorkspaceActionStyle.Primary);

            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public void Deactivate() { }
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) => context.DrawAction(_validate);
            public void Dispose() { }
        }
    }
}
