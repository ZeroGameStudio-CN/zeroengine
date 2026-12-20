using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZeroEngine.AI.Editor
{
    [EditorWorkspacePanelProvider("zeroengine.ai")]
    public sealed class FSMWorkbenchPanelProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId) =>
            panelId == "fsm-workbench" ? new Panel() : null;

        private sealed class Panel : IEditorWorkspacePanel
        {
            private readonly EditorWorkspaceAction action = new(
                new GUIContent("打开 FSM 工作台", "在独立窗口中查看状态图、转换矩阵和模拟结果。"),
                FSMWorkbenchWindow.OpenWindow,
                EditorWorkspaceActionSafety.Navigation,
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
