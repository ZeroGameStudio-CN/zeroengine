using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using ZeroEngine.Festival.Unity;

namespace ZeroEngine.Festival.Editor
{
    public enum FestivalPreviewMode
    {
        None = 0,
        FestivalId = 1,
        Date = 2
    }

    /// <summary>
    /// Controls non-destructive EditMode preview (with pre-save restoration guards)
    /// and PlayMode hot-switching for ZeroEngine.Festival.
    /// </summary>
    [InitializeOnLoad]
    public static class FestivalEditorPreviewController
    {
        private const string StartupAutoPreviewKey = "ZeroEngine.Festival.StartupAutoPreviewId";
        private const string LastCatalogGuidKey = "ZeroEngine.Festival.LastCatalogGuid";

        private static readonly List<IFestivalPreviewTarget> ActivePreviewTargets = new List<IFestivalPreviewTarget>();
        private static readonly List<IFestivalEditorPreviewHook> PreviewHooks = new List<IFestivalEditorPreviewHook>();

        private static FestivalCatalogAsset _catalog;
        private static FestivalPreviewMode _editPreviewMode = FestivalPreviewMode.None;
        private static string _editPreviewFestivalId = string.Empty;
        private static DateTime _editPreviewDate = DateTime.Today;
        private static FestivalSnapshot _editPreviewSnapshot;
        private static bool _suspendedForSave;
        private static bool _resumeScheduled;
        private static bool _hooksActive;

        public static event Action OnPreviewStateChanged;

        public static bool IsEditPreviewActive => _editPreviewMode != FestivalPreviewMode.None && !_suspendedForSave;
        public static FestivalPreviewMode EditPreviewMode => _editPreviewMode;
        public static string EditPreviewFestivalId => _editPreviewFestivalId;
        public static DateTime EditPreviewDate => _editPreviewDate;
        public static FestivalSnapshot EditPreviewSnapshot => _editPreviewSnapshot;
        public static int ActivePreviewTargetCount => ActivePreviewTargets.Count;

        public static string StartupPlayModeFestivalId
        {
            get => EditorPrefs.GetString(StartupAutoPreviewKey, string.Empty);
            set
            {
                if (string.IsNullOrWhiteSpace(value))
                    EditorPrefs.DeleteKey(StartupAutoPreviewKey);
                else
                    EditorPrefs.SetString(StartupAutoPreviewKey, value.Trim());
                OnPreviewStateChanged?.Invoke();
            }
        }

        static FestivalEditorPreviewController()
        {
            EditorApplication.playModeStateChanged += HandlePlayModeStateChanged;
            AssemblyReloadEvents.beforeAssemblyReload += HandleBeforeAssemblyReload;
            PrefabStage.prefabSaving += HandlePrefabSaving;
            PrefabStage.prefabStageClosing += HandlePrefabStageClosing;
            PrefabStage.prefabStageOpened += HandlePrefabStageOpened;
            EditorSceneManager.sceneSaving += HandleSceneSaving;
            EditorSceneManager.sceneClosing += HandleSceneClosing;
        }

        public static void RegisterPreviewHook(IFestivalEditorPreviewHook hook)
        {
            if (hook != null && !PreviewHooks.Contains(hook))
                PreviewHooks.Add(hook);
        }

        public static void UnregisterPreviewHook(IFestivalEditorPreviewHook hook)
        {
            if (hook != null)
                PreviewHooks.Remove(hook);
        }

        public static FestivalCatalogAsset GetOrFindCatalog()
        {
            if (Application.isPlaying && FestivalRuntime.Catalog != null)
                return FestivalRuntime.Catalog;

            if (_catalog != null)
                return _catalog;

            string savedGuid = EditorPrefs.GetString(LastCatalogGuidKey, string.Empty);
            if (!string.IsNullOrEmpty(savedGuid))
            {
                string savedPath = AssetDatabase.GUIDToAssetPath(savedGuid);
                if (!string.IsNullOrEmpty(savedPath))
                    _catalog = AssetDatabase.LoadAssetAtPath<FestivalCatalogAsset>(savedPath);
            }

            if (_catalog == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:FestivalCatalogAsset");
                if (guids != null && guids.Length > 0)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guids[0]);
                    _catalog = AssetDatabase.LoadAssetAtPath<FestivalCatalogAsset>(path);
                }
            }

            return _catalog;
        }

        public static void SetCatalog(FestivalCatalogAsset catalog)
        {
            if (_catalog == catalog)
                return;

            bool wasActive = _editPreviewMode != FestivalPreviewMode.None;
            if (wasActive && !Application.isPlaying)
                StopEditPreview();

            _catalog = catalog;
            if (catalog != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(catalog, out string guid, out long _))
                EditorPrefs.SetString(LastCatalogGuidKey, guid);

            OnPreviewStateChanged?.Invoke();
        }

        /// <summary>
        /// Previews a specific festival ID in EditMode (non-destructive) or PlayMode (live hot-switch).
        /// </summary>
        public static void PreviewFestival(string festivalId, FestivalCatalogAsset catalogOverride = null)
        {
            if (string.IsNullOrWhiteSpace(festivalId))
            {
                ClearPreview();
                return;
            }

            if (catalogOverride != null)
                _catalog = catalogOverride;

            if (Application.isPlaying)
            {
                FestivalRuntime.Service.SetDebugFestivalOverride(festivalId.Trim());
                OnPreviewStateChanged?.Invoke();
                return;
            }

            _editPreviewMode = FestivalPreviewMode.FestivalId;
            _editPreviewFestivalId = festivalId.Trim();
            ApplyEditPreviewNow();
        }

        /// <summary>
        /// Previews a specific Gregorian date in EditMode (non-destructive) or PlayMode (live hot-switch).
        /// </summary>
        public static void PreviewDate(DateTime date, FestivalCatalogAsset catalogOverride = null)
        {
            if (catalogOverride != null)
                _catalog = catalogOverride;

            if (Application.isPlaying)
            {
                FestivalRuntime.Service.SetDebugDateOverride(date.Date);
                OnPreviewStateChanged?.Invoke();
                return;
            }

            _editPreviewMode = FestivalPreviewMode.Date;
            _editPreviewDate = date.Date;
            _editPreviewFestivalId = string.Empty;
            ApplyEditPreviewNow();
        }

        /// <summary>
        /// Disables all festivals in PlayMode (debug off) or stops EditMode preview.
        /// </summary>
        public static void PreviewNone()
        {
            if (Application.isPlaying)
            {
                FestivalRuntime.Service.SetDebugDisableAll();
                OnPreviewStateChanged?.Invoke();
                return;
            }

            StopEditPreview();
        }

        /// <summary>
        /// Clears debug overrides in PlayMode or stops EditMode preview, restoring original state.
        /// </summary>
        public static void ClearPreview()
        {
            if (Application.isPlaying)
            {
                FestivalRuntime.Service.ClearDebugOverride();
                OnPreviewStateChanged?.Invoke();
                return;
            }

            StopEditPreview();
        }

        public static void StopEditPreview()
        {
            RestoreTargetsAndHooks();
            _editPreviewMode = FestivalPreviewMode.None;
            _editPreviewFestivalId = string.Empty;
            _editPreviewSnapshot = null;
            _suspendedForSave = false;
            SceneView.RepaintAll();
            OnPreviewStateChanged?.Invoke();
        }

        /// <summary>
        /// Temporarily suspends EditMode preview and restores pristine object state before asset/scene save.
        /// </summary>
        public static void SuspendForSave()
        {
            if (Application.isPlaying || _editPreviewMode == FestivalPreviewMode.None || _suspendedForSave)
                return;

            _suspendedForSave = true;
            RestoreTargetsAndHooks();

            if (!_resumeScheduled)
            {
                _resumeScheduled = true;
                EditorApplication.delayCall += ResumeAfterSave;
            }
        }

        /// <summary>
        /// Collects all <see cref="IFestivalPreviewTarget"/> components in the current PrefabStage or loaded Scenes.
        /// </summary>
        public static void CollectCurrentTargets(List<IFestivalPreviewTarget> results)
        {
            results.Clear();
            PrefabStage prefabStage = PrefabStageUtility.GetCurrentPrefabStage();
            if (prefabStage != null && prefabStage.prefabContentsRoot != null)
            {
                CollectTargetsInHierarchy(prefabStage.prefabContentsRoot, results);
                return;
            }

            int sceneCount = SceneManager.sceneCount;
            for (int i = 0; i < sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded)
                    continue;

                GameObject[] roots = scene.GetRootGameObjects();
                for (int r = 0; r < roots.Length; r++)
                    CollectTargetsInHierarchy(roots[r], results);
            }
        }

        public static List<FestivalValidationIssue> ValidateCurrentStage(FestivalCatalogAsset catalogOverride = null)
        {
            FestivalCatalogAsset catalog = catalogOverride != null ? catalogOverride : GetOrFindCatalog();
            var targets = new List<IFestivalPreviewTarget>();
            var issues = new List<FestivalValidationIssue>();
            CollectCurrentTargets(targets);

            if (catalog == null)
            {
                issues.Add(new FestivalValidationIssue(null, FestivalValidationSeverity.Warning, "未找到 FestivalCatalogAsset，仅执行基础字段检查。"));
            }

            for (int i = 0; i < targets.Count; i++)
                targets[i].ValidateConfiguration(catalog, issues);

            return issues;
        }

        public static FestivalYearReport InspectYear(int year, FestivalCatalogAsset catalogOverride = null)
        {
            FestivalCatalogAsset catalog = catalogOverride != null ? catalogOverride : GetOrFindCatalog();
            var svc = new FestivalService(catalog != null ? catalog.BuildRuleDefinitions() : null);
            return svc.InspectYear(year);
        }

        private static void ApplyEditPreviewNow()
        {
            if (Application.isPlaying || _editPreviewMode == FestivalPreviewMode.None)
                return;

            FestivalCatalogAsset catalog = GetOrFindCatalog();
            var tempService = new FestivalService(catalog != null ? catalog.BuildRuleDefinitions() : null);

            FestivalSnapshot snapshot = _editPreviewMode == FestivalPreviewMode.FestivalId
                ? tempService.BuildForcedSnapshot(DateTime.Today, _editPreviewFestivalId, FestivalPreferenceMode.Force, isDebugOverride: true)
                : tempService.EvaluateDate(_editPreviewDate, FestivalPreferenceMode.Auto, isDebugOverride: true);

            // Re-capture cleanly if target set changed (e.g. opened another PrefabStage).
            RestoreTargetsAndHooks();
            CollectCurrentTargets(ActivePreviewTargets);

            var context = new FestivalApplyContext(
                isEditorPreview: true,
                assetLoader: null,
                editorPrefabResolver: FestivalEditorExtensions.EditorPrefabResolver);

            for (int i = 0; i < ActivePreviewTargets.Count; i++)
            {
                IFestivalPreviewTarget target = ActivePreviewTargets[i];
                if (IsUnityTargetAlive(target))
                {
                    target.BeginEditorPreview();
                    target.ApplySnapshot(snapshot, context);
                }
            }

            if (PreviewHooks.Count > 0)
            {
                _hooksActive = true;
                for (int i = 0; i < PreviewHooks.Count; i++)
                {
                    try
                    {
                        PreviewHooks[i].OnBeginEditorPreview(catalog);
                        PreviewHooks[i].OnApplyEditorPreview(catalog, snapshot);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[FestivalEditorPreview] Hook failed during apply: {ex.Message}");
                    }
                }
            }

            _editPreviewSnapshot = snapshot;
            SceneView.RepaintAll();
            OnPreviewStateChanged?.Invoke();
        }

        private static void RestoreTargetsAndHooks()
        {
            for (int i = ActivePreviewTargets.Count - 1; i >= 0; i--)
            {
                IFestivalPreviewTarget target = ActivePreviewTargets[i];
                if (IsUnityTargetAlive(target))
                {
                    try { target.EndEditorPreview(); }
                    catch (Exception ex) { Debug.LogWarning($"[FestivalEditorPreview] Failed to restore target: {ex.Message}"); }
                }
            }
            ActivePreviewTargets.Clear();

            if (_hooksActive)
            {
                _hooksActive = false;
                for (int i = PreviewHooks.Count - 1; i >= 0; i--)
                {
                    try { PreviewHooks[i].OnEndEditorPreview(); }
                    catch (Exception ex) { Debug.LogWarning($"[FestivalEditorPreview] Hook failed during restore: {ex.Message}"); }
                }
            }
        }

        private static void ResumeAfterSave()
        {
            _resumeScheduled = false;
            if (!_suspendedForSave || Application.isPlaying)
                return;

            _suspendedForSave = false;
            if (_editPreviewMode != FestivalPreviewMode.None)
                ApplyEditPreviewNow();
        }

        private static void HandlePlayModeStateChanged(PlayModeStateChange state)
        {
            switch (state)
            {
                case PlayModeStateChange.ExitingEditMode:
                    // Always strip EditMode DontSave previews before entering PlayMode.
                    RestoreTargetsAndHooks();
                    break;

                case PlayModeStateChange.EnteredPlayMode:
                {
                    string startupFestival = StartupPlayModeFestivalId;
                    if (!string.IsNullOrEmpty(startupFestival))
                    {
                        EditorApplication.delayCall += () =>
                        {
                            if (Application.isPlaying)
                            {
                                FestivalRuntime.Service.SetDebugFestivalOverride(startupFestival);
                                OnPreviewStateChanged?.Invoke();
                            }
                        };
                    }
                    break;
                }

                case PlayModeStateChange.EnteredEditMode:
                    if (_editPreviewMode != FestivalPreviewMode.None)
                        EditorApplication.delayCall += ApplyEditPreviewNow;
                    break;
            }
        }

        private static void HandleBeforeAssemblyReload()
        {
            if (!Application.isPlaying)
                RestoreTargetsAndHooks();
        }

        private static void HandlePrefabSaving(GameObject prefabRoot) => SuspendForSave();
        private static void HandleSceneSaving(Scene scene, string path) => SuspendForSave();

        private static void HandlePrefabStageClosing(PrefabStage stage)
        {
            if (!Application.isPlaying && _editPreviewMode != FestivalPreviewMode.None)
                RestoreTargetsAndHooks();
        }

        private static void HandlePrefabStageOpened(PrefabStage stage)
        {
            if (!Application.isPlaying && _editPreviewMode != FestivalPreviewMode.None)
                EditorApplication.delayCall += ApplyEditPreviewNow;
        }

        private static void HandleSceneClosing(Scene scene, bool removingScene)
        {
            if (!Application.isPlaying && _editPreviewMode != FestivalPreviewMode.None)
                RestoreTargetsAndHooks();
        }

        private static void CollectTargetsInHierarchy(GameObject root, List<IFestivalPreviewTarget> results)
        {
            if (root == null)
                return;

            var components = root.GetComponentsInChildren<MonoBehaviour>(includeInactive: true);
            for (int i = 0; i < components.Length; i++)
            {
                if (components[i] is IFestivalPreviewTarget target)
                    results.Add(target);
            }
        }

        private static bool IsUnityTargetAlive(IFestivalPreviewTarget target)
        {
            if (target == null)
                return false;
            if (target is UnityEngine.Object unityObj)
                return unityObj != null;
            return true;
        }

        public static bool TryParseIsoDate(string text, out DateTime date)
        {
            return DateTime.TryParseExact(
                (text ?? string.Empty).Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date);
        }
    }

    /// <summary>
    /// Ensures AssetDatabase saves never persist temporary EditMode preview state.
    /// </summary>
    internal sealed class FestivalPreviewSaveGuard : AssetModificationProcessor
    {
        private static string[] OnWillSaveAssets(string[] paths)
        {
            FestivalEditorPreviewController.SuspendForSave();
            return paths;
        }
    }
}
