using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using ZeroEngine.World.Authoring;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public sealed class WorldGraphWorkbenchSession
    {
        private readonly IReadOnlyList<WorldGraphGraduationProfile> _profiles;
        private readonly Func<WorldGraphGraduationProfile, IEnumerable<WorldGraphWorkbenchAction>> _actionsProvider;
        private readonly WorldGraphConnectionNetworkSO _connectionNetwork;
        private readonly List<WorldGraphWorkbenchRunRecord> _history = new();
        private IReadOnlyList<AreaAuthoringIssue> _currentIssues = Array.Empty<AreaAuthoringIssue>();
        private List<WorldGraphWorkbenchAction> _customActions;

        public WorldGraphWorkbenchSession(string title, WorldGraphGraduationProfile profile, IEnumerable<WorldGraphWorkbenchAction> customActions = null)
            : this(title, profile == null ? Array.Empty<WorldGraphGraduationProfile>() : new[] { profile },
                _ => customActions ?? Array.Empty<WorldGraphWorkbenchAction>(), profile?.ConnectionNetwork) { }

        public WorldGraphWorkbenchSession(string title, IReadOnlyList<WorldGraphGraduationProfile> profiles,
            Func<WorldGraphGraduationProfile, IEnumerable<WorldGraphWorkbenchAction>> actionsProvider = null,
            WorldGraphConnectionNetworkSO connectionNetwork = null)
        {
            Title = string.IsNullOrWhiteSpace(title) ? "WorldGraph Workbench" : title.Trim();
            _profiles = (profiles ?? Array.Empty<WorldGraphGraduationProfile>()).Where(p => p != null).ToArray();
            _actionsProvider = actionsProvider;
            _connectionNetwork = connectionNetwork ?? _profiles.FirstOrDefault()?.ConnectionNetwork;
            SelectedProfileIndex = _profiles.Count > 0 ? 0 : -1;
            _customActions = ResolveActions(Profile);
            Refresh();
        }

        public string Title { get; }
        public IReadOnlyList<WorldGraphGraduationProfile> Profiles => _profiles;
        public int SelectedProfileIndex { get; private set; }
        public WorldGraphGraduationProfile Profile => SelectedProfileIndex >= 0 && SelectedProfileIndex < _profiles.Count ? _profiles[SelectedProfileIndex] : null;
        public WorldGraphConnectionNetworkSO ConnectionNetwork => _connectionNetwork;
        public WorldGraphWorkbenchSnapshot CurrentSnapshot { get; private set; }

        public WorldGraphWorkbenchSnapshot SelectProfile(int index)
        {
            if (index < 0 || index >= _profiles.Count) return CurrentSnapshot;
            SelectedProfileIndex = index;
            _currentIssues = Array.Empty<AreaAuthoringIssue>();
            _customActions = ResolveActions(Profile);
            return Refresh();
        }

        public WorldGraphWorkbenchSnapshot Refresh() =>
            CurrentSnapshot = WorldGraphWorkbenchModel.CreateSnapshot(Title, Profile, _currentIssues, _customActions, _history);

        public WorldGraphWorkbenchSnapshot RunValidation() => Run(WorldGraphWorkbenchRunMode.Validation, () => WorldGraphGraduationRunner.Validate(Profile));
        public WorldGraphWorkbenchSnapshot RunGraduation() => Run(WorldGraphWorkbenchRunMode.Graduation, () => WorldGraphGraduationRunner.Validate(Profile));
        public WorldGraphWorkbenchSnapshot RunAllMapsValidation() => Run(WorldGraphWorkbenchRunMode.AllMapsValidation, () => WorldGraphGraduationRunner.ValidateAll(_profiles, _connectionNetwork));

        public bool TryExecuteAction(string actionId, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(actionId)) { error = "Action id is missing."; return false; }
            if (actionId == WorldGraphWorkbenchModel.RunValidationActionId) { RunValidation(); return true; }
            if (actionId == WorldGraphWorkbenchModel.RunGraduationActionId) { RunGraduation(); return true; }
            if (actionId == WorldGraphWorkbenchModel.RunAllMapsValidationActionId) { RunAllMapsValidation(); return true; }
            if (actionId == WorldGraphWorkbenchModel.OpenGraphActionId) return TryOpenAsset(Profile?.GraphAssetPath, out error);
            if (actionId.StartsWith(WorldGraphWorkbenchModel.OpenSceneActionPrefix, StringComparison.Ordinal)) return TryOpenScene(FindTargetPath(actionId), out error);
            if (actionId.StartsWith(WorldGraphWorkbenchModel.OpenNavigationActionPrefix, StringComparison.Ordinal)) return TryOpenAsset(FindTargetPath(actionId), out error);

            var custom = _customActions.FirstOrDefault(a => a.ActionId == actionId);
            if (custom == null) { error = "Unknown Workbench action: " + actionId; return false; }
            bool ok = custom.Execute(out error);
            Refresh();
            return ok;
        }

        private List<WorldGraphWorkbenchAction> ResolveActions(WorldGraphGraduationProfile profile) =>
            _actionsProvider?.Invoke(profile)?.Where(a => a != null).ToList() ?? new List<WorldGraphWorkbenchAction>();

        private WorldGraphWorkbenchSnapshot Run(WorldGraphWorkbenchRunMode mode, Func<IReadOnlyList<AreaAuthoringIssue>> validator)
        {
            _currentIssues = validator();
            _history.Insert(0, new WorldGraphWorkbenchRunRecord(mode, DateTime.UtcNow, _currentIssues.Count, _currentIssues.Count(i => i.IsError)));
            return Refresh();
        }

        private string FindTargetPath(string actionId) =>
            CurrentSnapshot.Actions.FirstOrDefault(d => d.ActionId == actionId).TargetPath;

        private static bool TryOpenAsset(string assetPath, out string error)
        {
            if (string.IsNullOrWhiteSpace(assetPath)) { error = "Asset path is missing."; return false; }
            var asset = AssetDatabase.LoadMainAssetAtPath(assetPath);
            if (asset == null) { error = "Asset not found: " + assetPath; return false; }
            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
            error = string.Empty;
            return true;
        }

        private static bool TryOpenScene(string scenePath, out string error)
        {
            if (string.IsNullOrWhiteSpace(scenePath)) { error = "Scene path is missing."; return false; }
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) == null) { error = "Scene not found: " + scenePath; return false; }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) { error = "Open scene was cancelled."; return false; }
            EditorSceneManager.OpenScene(scenePath);
            error = string.Empty;
            return true;
        }
    }
}
