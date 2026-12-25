using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor
{
    public sealed partial class ZeroEngineDashboard
    {
        private void SelectContext(
            DashboardModule module,
            DashboardSurface surface,
            DashboardPanel panel,
            bool showDrawer)
        {
            _helpModule = module;
            _helpSurface = surface;
            _helpPanel = panel;
            _showContext = showDrawer;
            _showDeveloperInfo = false;
            _contextScroll = Vector2.zero;
            Repaint();
        }

        private void OpenContext(DashboardModule module, DashboardSurface surface, DashboardPanel panel)
        {
            SelectContext(module, surface, panel, showDrawer: true);
            SaveViewState();
            QueueHostStateSync();
        }

        private void ClearContext()
        {
            _helpModule = null;
            _helpSurface = null;
            _helpPanel = null;
            _showContext = false;
            _showDeveloperInfo = false;
        }

        private bool HasContextSelection()
        {
            return _helpModule != null && (_helpSurface != null || _helpPanel != null);
        }

        private void DrawContextDrawer(params GUILayoutOption[] options)
        {
            using (new EditorGUILayout.VerticalScope(EditorUiStyles.Card, options))
                DrawContextContents(canClose: true);
        }

        private bool ShouldShowContextDrawer()
        {
            return _showContext && HasContextSelection();
        }

        private bool UsesSideContextDrawer()
        {
            return ShouldShowContextDrawer() &&
                   EditorUiGUILayout.ResponsiveMode(GetHostWindowWidth()) == EditorUiResponsiveMode.Wide;
        }

        private void DrawContextContents(bool canClose)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(DashboardText.Context, EditorUiStyles.SectionTitle);
                GUILayout.FlexibleSpace();
                if (canClose && GUILayout.Button(
                        new GUIContent(DashboardText.Close, DashboardText.CloseContextTooltip),
                        GUILayout.Width(48f)))
                {
                    _showContext = false;
                    return;
                }
            }

            if (!HasContextSelection())
            {
                GUILayout.Label(DashboardText.ContextEmpty, EditorStyles.wordWrappedMiniLabel);
                return;
            }

            _contextScroll = BeginStableVerticalScrollView(_contextScroll);
            string description = _helpPanel?.Description ?? _helpSurface?.Description ?? _helpModule.Description;
            string usage = _helpPanel?.Usage ?? _helpSurface?.Usage;
            GUILayout.Label(DashboardText.Purpose, EditorStyles.miniBoldLabel);
            GUILayout.Label(string.IsNullOrWhiteSpace(description) ? DashboardText.HeaderSubtitle : description, EditorStyles.wordWrappedLabel);

            EditorGUILayout.Space(EditorUiTokens.SpaceSm);
            GUILayout.Label(DashboardText.CurrentState, EditorStyles.miniBoldLabel);
            DrawContextState();

            if (!string.IsNullOrWhiteSpace(usage))
            {
                EditorGUILayout.Space(EditorUiTokens.SpaceSm);
                GUILayout.Label(DashboardText.Usage, EditorStyles.miniBoldLabel);
                GUILayout.Label(usage, EditorStyles.wordWrappedLabel);
            }

            DrawRelatedResources();

            EditorGUILayout.Space(EditorUiTokens.SpaceSm);
            GUILayout.Label(DashboardText.SafetyAndImpact, EditorStyles.miniBoldLabel);
            DashboardEntrySafety safety = _helpPanel?.Safety ?? _helpSurface?.DefaultEntry.Safety ?? DashboardEntrySafety.Navigation;
            DrawSafetyStatus(safety);
            GUILayout.Label(SafetyTooltip(safety), EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.Space(EditorUiTokens.SpaceSm);
            _showDeveloperInfo = EditorUiGUILayout.Disclosure(
                _showDeveloperInfo,
                new GUIContent(DashboardText.DeveloperInfo, DashboardText.DetailsTooltip));
            if (_showDeveloperInfo)
            {
                DrawTechnicalValue(_helpModule.ModuleId);
                if (_helpPanel != null)
                {
                    DrawTechnicalValue(_helpPanel.FullId);
                    DrawTechnicalValue(_helpPanel.ProviderId);
                    DrawTechnicalValue(_helpPanel.SourcePath);
                }
                else if (_helpSurface != null)
                {
                    foreach (DashboardEntry entry in _helpSurface.Entries)
                        DrawTechnicalValue(EntryTechnicalRoute(entry));
                }
            }
            EndStableVerticalScrollView(ref _contextScrollHasVerticalOverflow);
        }

        private void DrawContextState()
        {
            if (_helpPanel != null)
            {
                string reason = IsAvailable(_helpPanel)
                    ? _failedWorkspacePanels.Contains(_helpPanel.FullId) ? DashboardText.PanelLoadFailed : DashboardText.Ready
                    : _helpPanel.Availability == DashboardEntryAvailability.EditMode
                        ? DashboardText.EditModeOnly(_helpPanel.DisplayName)
                        : DashboardText.PlayModeOnly(_helpPanel.DisplayName);
                GUILayout.Label(reason, EditorStyles.wordWrappedMiniLabel);
                return;
            }

            ActionUiState state = EvaluateAction(_helpSurface.DefaultEntry);
            GUILayout.Label(state.Enabled ? DashboardText.Ready : state.DisabledReason, EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawRelatedResources()
        {
            DashboardEntry[] documentedEntries = _helpSurface?.Entries
                .Where(entry => !string.IsNullOrEmpty(entry.DocumentationPath) ||
                                !string.IsNullOrEmpty(entry.DocumentationUrl))
                .ToArray() ?? Array.Empty<DashboardEntry>();
            DashboardEntry[] references = _helpModule.VisibleReferences.ToArray();
            bool hasModuleDocumentation = !string.IsNullOrEmpty(_helpModule.DocumentationPath) ||
                                          !string.IsNullOrEmpty(_helpModule.DocumentationUrl);
            if (documentedEntries.Length == 0 && references.Length == 0 && !hasModuleDocumentation)
                return;

            EditorGUILayout.Space(EditorUiTokens.SpaceSm);
            GUILayout.Label(DashboardText.RelatedResources, EditorStyles.miniBoldLabel);
            foreach (DashboardEntry entry in documentedEntries)
            {
                DrawDocumentationButtons(
                    string.IsNullOrEmpty(entry.SurfaceActionLabel) ? entry.DisplayName : entry.SurfaceActionLabel,
                    entry.DocumentationPath,
                    entry.DocumentationUrl,
                    _helpModule,
                    entry.Id);
            }
            if (hasModuleDocumentation)
            {
                DrawDocumentationButtons(
                    _helpModule.DisplayName,
                    _helpModule.DocumentationPath,
                    _helpModule.DocumentationUrl,
                    _helpModule,
                    "module");
            }
            foreach (DashboardEntry reference in references)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(reference.DisplayName, EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    DrawReferenceAction(reference);
                }
            }
        }

        private void DrawDocumentationButtons(
            string label,
            string documentationPath,
            string documentationUrl,
            DashboardModule module,
            string keySuffix)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(label, EditorStyles.miniLabel, GUILayout.MinWidth(100f));
                GUILayout.FlexibleSpace();
                if (!string.IsNullOrEmpty(documentationPath) && GUILayout.Button(
                        new GUIContent(DashboardText.Documentation, DashboardText.DocumentationTooltip),
                        GUILayout.Width(64f)))
                {
                    OpenLocalDocumentation(module, documentationPath, keySuffix);
                }
                if (!string.IsNullOrEmpty(documentationUrl) && GUILayout.Button(
                        new GUIContent(DashboardText.Website, DashboardText.WebsiteTooltip),
                        GUILayout.Width(64f)))
                {
                    Application.OpenURL(documentationUrl);
                }
            }
        }

        private static void DrawTechnicalValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            float height = Mathf.Max(16f, EditorStyles.miniLabel.CalcHeight(new GUIContent(value), EditorGUIUtility.currentViewWidth - 56f));
            EditorGUILayout.SelectableLabel(value, EditorStyles.miniLabel, GUILayout.Height(height));
        }
    }
}
