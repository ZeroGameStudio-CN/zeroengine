using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Localization.Editor
{
    public static class LocalizationEditorMenus
    {
        [MenuItem("Tools/ZeroEngine/Localization/Open Workbench", priority = 100)]
        public static void OpenWorkbench() => LocalizationWorkbenchWindow.ShowWindow();

        [MenuItem("Tools/ZeroEngine/Localization/Compile All Manifest Tables", priority = 110)]
        public static void CompileAllManifests()
        {
            var manifests = FindAllManifests();
            if (manifests.Count == 0) { Debug.LogWarning("[ZeroEngine.Localization] No LocalizationProjectManifestAsset found."); return; }
            foreach (var m in manifests)
            {
                var r = LocalizationTableCompiler.CompileAll(m, createMissingAssets: true);
                Debug.Log($"[ZeroEngine.Localization] Compiled '{m.name}': {r.CompiledTables} table(s), {r.CreatedAssets} created, {r.MissingSources} missing.");
            }
        }

        [MenuItem("Tools/ZeroEngine/Localization/Run Full Quality Audit", priority = 120)]
        public static void RunAuditAllManifests()
        {
            foreach (var m in FindAllManifests())
            {
                var r = LocalizationAuditService.RunAudit(m);
                if (r.HasBlockingErrors) Debug.LogError($"[ZeroEngine.Localization] Audit FAILED '{m.name}': {r.ErrorCount} errors, {r.WarningCount} warnings.\n{r.ToMarkdownSummary(25)}");
                else Debug.Log($"[ZeroEngine.Localization] Audit PASSED '{m.name}': 0 errors, {r.WarningCount} warnings.");
            }
        }

        public static List<LocalizationProjectManifestAsset> FindAllManifests()
        {
            var list = new List<LocalizationProjectManifestAsset>();
            foreach (var g in AssetDatabase.FindAssets("t:LocalizationProjectManifestAsset"))
            {
                var a = AssetDatabase.LoadAssetAtPath<LocalizationProjectManifestAsset>(AssetDatabase.GUIDToAssetPath(g));
                if (a != null) list.Add(a);
            }
            return list;
        }
    }

    /// <summary>Batchmode CI entrypoint: <c>-executeMethod ZeroEngine.Localization.Editor.LocalizationCliRunner.RunAuditFromCli</c>.</summary>
    public static class LocalizationCliRunner
    {
        public static void RunAuditFromCli()
        {
            string[] args = Environment.GetCommandLineArgs();
            string mPath = Arg(args, "-zeLocManifest"), outJson = Arg(args, "-zeLocOutJson"), outMd = Arg(args, "-zeLocOutMd");
            bool fail = !string.Equals(Arg(args, "-zeLocAllowErrors"), "true", StringComparison.OrdinalIgnoreCase);

            var manifests = string.IsNullOrWhiteSpace(mPath) ? LocalizationEditorMenus.FindAllManifests()
                : new List<LocalizationProjectManifestAsset> { AssetDatabase.LoadAssetAtPath<LocalizationProjectManifestAsset>(mPath) ?? throw new InvalidOperationException($"Manifest not found: {mPath}") };

            int errors = 0;
            for (int i = 0; i < manifests.Count; i++)
            {
                var r = LocalizationAuditService.RunAudit(manifests[i]);
                errors += r.ErrorCount;
                if (i == 0 && (!string.IsNullOrWhiteSpace(outJson) || !string.IsNullOrWhiteSpace(outMd)))
                    LocalizationAuditService.WriteReports(r, outJson, outMd);
            }
            if (fail && errors > 0) EditorApplication.Exit(1);
        }

        private static string Arg(string[] args, string flag) { for (int i = 0; i < args.Length - 1; i++) if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase)) return args[i + 1]; return ""; }
    }

    /// <summary>Interactive Editor workbench: compile tables, run 11-gate audits, round-trip glossaries, and export/merge translator delta CSVs.</summary>
    public sealed class LocalizationWorkbenchWindow : EditorWindow
    {
        private LocalizationProjectManifestAsset _manifest;
        private LocalizationAuditReport _lastReport;
        private bool _showErr = true, _showWarn = true, _showInfo = false;
        private string _search = "", _deltaLocale = "en-US";
        private Vector2 _scroll;

        public static void ShowWindow() { var w = GetWindow<LocalizationWorkbenchWindow>("ZE Localization"); w.minSize = new Vector2(680f, 440f); w.Show(); }
        private void OnEnable() { if (_manifest == null) { var all = LocalizationEditorMenus.FindAllManifests(); if (all.Count > 0) _manifest = all[0]; } }

        private void OnGUI()
        {
            _manifest = (LocalizationProjectManifestAsset)EditorGUILayout.ObjectField("Project Manifest", _manifest, typeof(LocalizationProjectManifestAsset), false);
            using (new EditorGUI.DisabledScope(_manifest == null))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Compile CSV -> Assets", GUILayout.Height(24)))
                    { var r = LocalizationTableCompiler.CompileAll(_manifest, createMissingAssets: true); ShowNotification(new GUIContent($"Compiled {r.CompiledTables} ({r.CreatedAssets} new)")); }
                    if (GUILayout.Button("Run 12-Gate Audit", GUILayout.Height(24))) _lastReport = LocalizationAuditService.RunAudit(_manifest);
                    if (GUILayout.Button("Export Glossary CSV", GUILayout.Height(24))) ExportGlossary();
                    if (GUILayout.Button("Import Glossary CSV", GUILayout.Height(24))) ImportGlossary();
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    _deltaLocale = EditorGUILayout.TextField("Translator Locale", _deltaLocale, GUILayout.Width(260));
                    if (GUILayout.Button("Export Missing Delta CSV")) ExportDelta();
                    if (GUILayout.Button("Merge Translated Delta CSV")) MergeDelta();
                    if (GUILayout.Button("Export AI Prompt Pack")) ExportPromptPack();
                }
            }

            if (_lastReport == null) { EditorGUILayout.HelpBox("Select a Manifest and click 'Run 12-Gate Audit'.", MessageType.Info); return; }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _showErr = GUILayout.Toggle(_showErr, $"Errors ({_lastReport.ErrorCount})", EditorStyles.toolbarButton);
                _showWarn = GUILayout.Toggle(_showWarn, $"Warnings ({_lastReport.WarningCount})", EditorStyles.toolbarButton);
                _showInfo = GUILayout.Toggle(_showInfo, $"Info ({_lastReport.InfoCount})", EditorStyles.toolbarButton);
                GUILayout.FlexibleSpace();
                _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField, GUILayout.Width(220));
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            int shown = 0;
            foreach (var f in _lastReport.Findings)
            {
                if ((f.Severity == LocalizationAuditSeverity.Error && !_showErr) || (f.Severity == LocalizationAuditSeverity.Warning && !_showWarn) || (f.Severity == LocalizationAuditSeverity.Info && !_showInfo)) continue;
                string ln = f.ToString();
                if (!string.IsNullOrWhiteSpace(_search) && ln.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                EditorGUILayout.HelpBox(ln, f.Severity == LocalizationAuditSeverity.Error ? MessageType.Error : (f.Severity == LocalizationAuditSeverity.Warning ? MessageType.Warning : MessageType.Info));
                if (++shown >= 200) { EditorGUILayout.HelpBox("Showing first 200 matching findings.", MessageType.Info); break; }
            }
            EditorGUILayout.EndScrollView();
        }

        private void ExportGlossary()
        {
            if (_manifest?.GlossaryAsset == null) { ShowNotification(new GUIContent("No GlossaryAsset assigned.")); return; }
            string p = EditorUtility.SaveFilePanel("Export Glossary CSV", Application.dataPath, _manifest.GlossaryAsset.name + ".csv", "csv");
            if (!string.IsNullOrEmpty(p)) { File.WriteAllText(p, LocalizationGlossaryCodec.ToCsv(_manifest.GlossaryAsset.ToGlossary(), _manifest.ReleaseLocales), new UTF8Encoding(true)); ShowNotification(new GUIContent("Glossary CSV exported.")); }
        }

        private void ImportGlossary()
        {
            if (_manifest?.GlossaryAsset == null) { ShowNotification(new GUIContent("No GlossaryAsset assigned.")); return; }
            string p = EditorUtility.OpenFilePanel("Import Glossary CSV", Application.dataPath, "csv");
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return;
            _manifest.GlossaryAsset.SetFromGlossary(LocalizationGlossaryCodec.FromCsv(File.ReadAllText(p, Encoding.UTF8), _manifest.BuildHeaderLocaleMap()));
            EditorUtility.SetDirty(_manifest.GlossaryAsset); AssetDatabase.SaveAssets(); ShowNotification(new GUIContent("Glossary CSV imported."));
        }

        private void ExportDelta()
        {
            string p = EditorUtility.SaveFilePanel("Export Missing Delta CSV", Application.dataPath, $"delta_{_deltaLocale}.csv", "csv");
            if (!string.IsNullOrEmpty(p)) { LocalizationTableCompiler.ExportDeltaCsvForLocale(_manifest, _deltaLocale, p); ShowNotification(new GUIContent($"Exported {_deltaLocale} delta CSV.")); }
        }

        private void MergeDelta()
        {
            string p = EditorUtility.OpenFilePanel("Merge Translated Delta CSV", Application.dataPath, "csv");
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return;
            var res = LocalizationTableCompiler.MergeDeltaCsvIntoSources(_manifest, _deltaLocale, File.ReadAllText(p, Encoding.UTF8));
            ShowNotification(new GUIContent($"Merged {_deltaLocale}: {res.UpdatedCells} updated, {res.Warnings.Count} warnings"));
        }

        private void ExportPromptPack()
        {
            string p = EditorUtility.SaveFilePanel("Export AI Prompt Pack (JSONL)", Application.dataPath, $"prompt_pack_{_deltaLocale}.jsonl", "jsonl");
            if (!string.IsNullOrEmpty(p))
            {
                LocalizationAuditService.ExportTablePromptPackForLocale(_manifest, _deltaLocale, p, onlyFlaggedOrEmpty: true);
                ShowNotification(new GUIContent($"Exported {_deltaLocale} AI prompt pack."));
            }
        }
    }
}
