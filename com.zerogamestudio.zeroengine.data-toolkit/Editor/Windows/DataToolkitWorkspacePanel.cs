using System;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;

namespace ZGS.DataToolkit.Editor
{
    public sealed class DataToolkitWorkspacePanel :
        IEditorWorkspaceVisualElementPanel,
        IEditorWorkspaceFullWidthPanel,
        IEditorWorkspaceRouteReceiver
    {
        private readonly Func<DataToolkitProjectProfile> profileFactory;
        private DataToolkitWindow embeddedView;
        private DataToolkitWorkspaceView workspaceView;
        private float resolvedWidth = -1f;

        public DataToolkitWorkspacePanel(Func<DataToolkitProjectProfile> profileFactory)
        {
            this.profileFactory = profileFactory ?? throw new ArgumentNullException(nameof(profileFactory));
        }

        public float RefreshInterval => 0f;

        public void Activate(EditorWorkspacePanelContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));
            DisposeView();
            resolvedWidth = -1f;
            DataToolkitNavigation.RegisterWorkspaceRoute(context.ModuleId, context.PanelId);
            embeddedView = DataToolkitWindow.CreateEmbedded(profileFactory(), context.RequestRepaint);
        }

        public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));
            if (embeddedView == null)
                Activate(context);

            workspaceView?.Dispose();
            workspaceView = new DataToolkitWorkspaceView(
                embeddedView.Session,
                isEmbedded: true,
                workspaceContext: context,
                onPopOutStandalone: () => embeddedView?.PopOutStandalone());
            return workspaceView;
        }

        public void Deactivate()
        {
            DisposeView();
        }

        public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup)
        {
        }

        public bool TryApplyWorkspaceRoute(string subrouteId)
        {
            return embeddedView != null && embeddedView.TryApplyWorkspaceRoute(subrouteId);
        }

        public void OnGUI(EditorWorkspacePanelContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));
            if (embeddedView == null)
                Activate(context);

            float height = Mathf.Max(440f, context.Owner.position.height - 170f);
            Rect rect = GUILayoutUtility.GetRect(
                Mathf.Max(0f, context.AvailableWidth),
                height,
                GUILayout.ExpandWidth(true),
                GUILayout.Height(height));
            if (Event.current.type == EventType.Layout)
            {
                rect.width = resolvedWidth >= 0f ? resolvedWidth : Mathf.Max(0f, context.AvailableWidth);
                rect.height = height;
            }
            else if (Event.current.type == EventType.Repaint && !Mathf.Approximately(resolvedWidth, rect.width))
            {
                resolvedWidth = rect.width;
                context.RequestRepaint();
            }
            embeddedView.DrawEmbedded(rect);
        }

        public void Dispose()
        {
            DisposeView();
        }

        private void DisposeView()
        {
            workspaceView?.Dispose();
            workspaceView = null;

            if (embeddedView == null)
                return;
            UnityEngine.Object.DestroyImmediate(embeddedView);
            embeddedView = null;
        }
    }
}
