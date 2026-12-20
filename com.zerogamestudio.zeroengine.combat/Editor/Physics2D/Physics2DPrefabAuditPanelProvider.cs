using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Combat.Editor
{
    [EditorWorkspacePanelProvider("zeroengine.combat")]
    public sealed class Physics2DPrefabAuditPanelProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId) =>
            panelId == "physics2d-prefab-audit" ? new Panel() : null;

        private sealed class Panel : IEditorWorkspacePanel
        {
            private readonly EditorWorkspaceAction action = new(
                new GUIContent("检查项目预制体", "使用项目适配器扫描预制体，在控制台查看结果。"),
                Physics2DPrefabAuditRunner.RunProjectAuditFromMenu,
                EditorWorkspaceActionSafety.ReadOnly,
                EditorWorkspaceActionStyle.Primary);

            public float RefreshInterval => 0f;
            public void Activate(EditorWorkspacePanelContext context) { }
            public void Deactivate() { }
            public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
            public void OnGUI(EditorWorkspacePanelContext context) => context.DrawAction(action);
            public void Dispose() { }
        }
    }
}
