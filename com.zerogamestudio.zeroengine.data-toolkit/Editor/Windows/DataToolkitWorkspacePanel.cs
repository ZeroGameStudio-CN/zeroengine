using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZGS.DataToolkit.Editor
{
    public sealed class DataToolkitWorkspacePanel :
        IEditorWorkspacePanel, IEditorWorkspaceFullWidthPanel, IEditorWorkspaceRouteReceiver
    {
        private readonly Func<DataToolkitProjectProfile> profileFactory;
        private DataToolkitWindow embeddedView;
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
            embeddedView = DataToolkitWindow.CreateEmbedded(profileFactory(), context.RequestRepaint);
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
            return embeddedView != null && embeddedView.TrySelectWorkspaceType(subrouteId);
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
                // GetRect returns a placeholder here. Areas need real dimensions
                // during Layout too, so their controls are sized before Repaint.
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
            if (embeddedView == null)
                return;
            UnityEngine.Object.DestroyImmediate(embeddedView);
            embeddedView = null;
        }
    }
}
