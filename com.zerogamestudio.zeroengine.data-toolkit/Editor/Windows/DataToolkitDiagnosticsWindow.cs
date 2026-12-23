using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;
using ZeroEngine.EditorUI.Toolkit;

namespace ZGS.DataToolkit.Editor
{
    [EditorUiSurface]
    public sealed class DataToolkitDiagnosticsWindow : EditorWindow
    {
        private DataToolkitContext context;
        private IReadOnlyList<IDataToolkitAssetInspectorProvider> inspectorProviders = Array.Empty<IDataToolkitAssetInspectorProvider>();
        private DataToolkitDiagnosticsView diagnosticsView;
        private ZeWindowShell shell;

        public static void Open(
            DataToolkitContext context,
            IReadOnlyList<IDataToolkitAssetInspectorProvider> inspectorProviders)
        {
            var window = GetWindow<DataToolkitDiagnosticsWindow>();
            window.Initialize(context, inspectorProviders);
            window.Show();
        }

        private void Initialize(
            DataToolkitContext nextContext,
            IReadOnlyList<IDataToolkitAssetInspectorProvider> nextInspectorProviders)
        {
            context = nextContext ?? throw new ArgumentNullException(nameof(nextContext));
            inspectorProviders = nextInspectorProviders ?? Array.Empty<IDataToolkitAssetInspectorProvider>();
            titleContent = new GUIContent($"{context.Settings.ProjectId} Data Diagnostics");
            minSize = new Vector2(720f, 420f);
            if (shell != null)
            {
                shell.Title = titleContent.text;
                diagnosticsView?.Bind(context, inspectorProviders, refreshImmediately: true);
            }
        }

        private void CreateGUI()
        {
            rootVisualElement.Clear();
            DataToolkitUiResources.AttachStyles(rootVisualElement);

            string title = context != null ? $"{context.Settings.ProjectId} Data Diagnostics" : "Data Diagnostics";
            shell = new ZeWindowShell(title, "检查器覆盖率与资产索引诊断", ZeIconType.Activity);
            var viewport = shell.EnableViewportBody();

            diagnosticsView = new DataToolkitDiagnosticsView(showCloseButton: false);
            viewport.Add(diagnosticsView);
            rootVisualElement.Add(shell);

            if (context != null)
            {
                diagnosticsView.Bind(context, inspectorProviders, refreshImmediately: true);
            }
            else
            {
                var profile = DataToolkitProjectRegistry.CreateDefaultProfile();
                Initialize(new DataToolkitContext(profile.Settings), profile.AssetInspectorProviders);
            }
        }
    }
}
