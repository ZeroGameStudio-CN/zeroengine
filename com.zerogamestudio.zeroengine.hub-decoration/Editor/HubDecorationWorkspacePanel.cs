using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using ZeroEngine.EditorUI;
using ZeroEngine.HubDecoration;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.Editor
{
    /// <summary>
    /// Non-destructive EditMode preview guard that automatically clears temporary preview instances
    /// before scenes or prefabs are saved or PlayMode starts.
    /// </summary>
    [InitializeOnLoad]
    public static class HubDecorationEditorPreviewGuard
    {
        private static readonly List<HubDecorationSession> ActivePreviewSessions = new List<HubDecorationSession>();

        static HubDecorationEditorPreviewGuard()
        {
            EditorSceneManager.sceneSaving += (_, _) => ClearAllPreviews();
            PrefabStage.prefabSaving += _ => ClearAllPreviews();
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode)
                    ClearAllPreviews();
            };
        }

        public static void RegisterPreviewSession(HubDecorationSession session)
        {
            if (session != null && !ActivePreviewSessions.Contains(session))
                ActivePreviewSessions.Add(session);
        }

        public static void ClearAllPreviews()
        {
            for (int i = ActivePreviewSessions.Count - 1; i >= 0; i--)
                ActivePreviewSessions[i]?.Dispose();
            ActivePreviewSessions.Clear();
        }
    }

    [EditorWorkspacePanelProvider("zeroengine.hub-decoration")]
    public sealed class HubDecorationWorkspacePanelProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId)
        {
            return string.Equals(panelId, "hub-decoration-studio", StringComparison.Ordinal)
                ? new HubDecorationWorkspacePanel()
                : null;
        }
    }

    internal sealed class HubDecorationWorkspacePanel : IEditorWorkspacePanel
    {
        private HubDecorationCatalogAsset _catalog;
        private readonly List<HubValidationIssue> _issues = new List<HubValidationIssue>();
        private Vector2 _scroll;
        private string _statusMessage;

        public float RefreshInterval => 1.0f;

        public void Activate(EditorWorkspacePanelContext context)
        {
            if (_catalog == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:HubDecorationCatalogAsset");
                if (guids != null && guids.Length > 0)
                    _catalog = AssetDatabase.LoadAssetAtPath<HubDecorationCatalogAsset>(AssetDatabase.GUIDToAssetPath(guids[0]));
            }
            RunValidation();
        }

        public void Deactivate() => HubDecorationEditorPreviewGuard.ClearAllPreviews();
        public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
        public void Dispose() => HubDecorationEditorPreviewGuard.ClearAllPreviews();

        public void OnGUI(EditorWorkspacePanelContext context)
        {
            EditorGUILayout.LabelField("ZeroEngine 基地个人装饰 · 巡检与无损预览", EditorStyles.boldLabel);
            EditorGUILayout.Space(4f);

            using (new EditorGUILayout.HorizontalScope())
            {
                _catalog = (HubDecorationCatalogAsset)EditorGUILayout.ObjectField("装饰目录", _catalog, typeof(HubDecorationCatalogAsset), false);
                if (GUILayout.Button("重新巡检", GUILayout.Width(84f)))
                    RunValidation();
                if (GUILayout.Button("清空预览", GUILayout.Width(84f)))
                {
                    HubDecorationEditorPreviewGuard.ClearAllPreviews();
                    _statusMessage = "已清空所有 EditMode 预览实例。";
                }
            }

            if (!string.IsNullOrEmpty(_statusMessage))
                EditorGUILayout.HelpBox(_statusMessage, MessageType.Info);

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField($"巡检结果（{_issues.Count} 项）", EditorStyles.boldLabel);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (_issues.Count == 0)
            {
                EditorGUILayout.HelpBox("当前装饰目录与已打开场景/Prefab 的房间绑定均无错误或警告。", MessageType.None);
            }
            else
            {
                for (int i = 0; i < _issues.Count; i++)
                {
                    var issue = _issues[i];
                    MessageType msgType = issue.Severity switch
                    {
                        HubValidationSeverity.Error => MessageType.Error,
                        HubValidationSeverity.Warning => MessageType.Warning,
                        _ => MessageType.Info
                    };
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.HelpBox(issue.Message, msgType);
                        if (issue.Context != null && GUILayout.Button("定位", GUILayout.Width(48f)))
                            EditorGUIUtility.PingObject(issue.Context);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void RunValidation()
        {
            _issues.Clear();
            HubDecorationValidator.ValidateCatalog(_catalog, _issues);

            var allBehaviours = UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include);
            int roomCount = 0;
            for (int i = 0; i < allBehaviours.Length; i++)
            {
                if (allBehaviours[i] is IHubRoomBinding)
                {
                    roomCount++;
                    HubDecorationValidator.ValidateRoomBinding(allBehaviours[i], _catalog, _issues);
                }
            }

            int defCount = _catalog != null && _catalog.Definitions != null ? _catalog.Definitions.Count : 0;
            _statusMessage = $"已扫描目录装饰 {defCount} 项，当前场景/Prefab 房间绑定 {roomCount} 个。";
        }
    }
}
