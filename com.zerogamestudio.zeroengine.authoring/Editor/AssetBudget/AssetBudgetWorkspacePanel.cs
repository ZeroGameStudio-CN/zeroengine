using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZeroEngine.AssetBudget
{
    [EditorWorkspacePanelProvider("zeroengine.asset-budget")]
    public sealed class AssetBudgetWorkspacePanelProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId)
        {
            return string.Equals(panelId, "asset-budget", StringComparison.Ordinal)
                ? new AssetBudgetWorkspacePanel()
                : null;
        }
    }

    internal sealed class AssetBudgetWorkspacePanel : IEditorWorkspacePanel
    {
        private AssetBudgetProfile _profile;
        private AssetBudgetReport _report;
        private Vector2 _scroll;
        private int _categoryFilter = -1;
        private string _statusMessage = "请选择或创建 AssetBudgetProfile，然后执行只读扫描。";

        public float RefreshInterval => 0f;

        public void Activate(EditorWorkspacePanelContext context)
        {
            if (_profile == null)
            {
                string guid = AssetDatabase.FindAssets("t:AssetBudgetProfile").FirstOrDefault();
                if (!string.IsNullOrEmpty(guid))
                    _profile = AssetDatabase.LoadAssetAtPath<AssetBudgetProfile>(AssetDatabase.GUIDToAssetPath(guid));
            }
        }

        public void Deactivate() { }
        public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
        public void Dispose() { }

        public void OnGUI(EditorWorkspacePanelContext context)
        {
            EditorGUILayout.LabelField("ZeroEngine 资源与内存预算审计", EditorStyles.boldLabel);
            EditorGUILayout.Space(4);

            using (new EditorGUILayout.HorizontalScope())
            {
                _profile = (AssetBudgetProfile)EditorGUILayout.ObjectField("预算配置档", _profile, typeof(AssetBudgetProfile), false);
                if (_profile == null && GUILayout.Button("新建配置档", GUILayout.Width(90)))
                {
                    string assetPath = EditorUtility.SaveFilePanelInProject(
                        "创建 AssetBudgetProfile",
                        "AssetBudgetProfile",
                        "asset",
                        "选择资源预算配置档保存路径");
                    if (!string.IsNullOrEmpty(assetPath))
                    {
                        var created = ScriptableObject.CreateInstance<AssetBudgetProfile>();
                        AssetDatabase.CreateAsset(created, assetPath);
                        AssetDatabase.SaveAssets();
                        _profile = created;
                        _statusMessage = "已创建默认配置档：" + assetPath;
                    }
                }
                GUI.enabled = _profile != null;
                if (GUILayout.Button("扫描（只读）", GUILayout.Width(100)) && _profile != null)
                {
                    _report = AssetBudgetScanner.Scan(_profile);
                    _statusMessage = $"扫描完成：发现 {_report.findings.Count} 项，预计可省显存 {_report.totalEstVramSavedBytes / 1048576.0:F2} MiB / CPU 内存 {_report.totalEstCpuRamSavedBytes / 1048576.0:F2} MiB / 磁盘 {_report.totalEstDiskSavedBytes / 1048576.0:F2} MiB。";
                }
                GUI.enabled = true;
            }

            EditorGUILayout.HelpBox(_statusMessage, MessageType.Info);
            if (_report == null)
                return;

            using (new EditorGUILayout.HorizontalScope())
            {
                int safeCount = _report.findings.Count(f => f.autoFixSafe);
                GUI.enabled = safeCount > 0;
                if (GUILayout.Button($"应用安全项自动修复 ({safeCount})", GUILayout.Width(210)))
                {
                    if (EditorUtility.DisplayDialog(
                        "确认批量安全修复",
                        $"即将修改 {safeCount} 个标记为自动安全的资源导入设置（仅改 BC7/2D Mipmap/长音效 CompressedInMemory/网格压缩，不改法线贴图、像素 Point 贴图与 m_IsReadable）。是否继续？",
                        "确认修复",
                        "取消"))
                    {
                        int applied = AssetBudgetFixer.ApplySafeFixes(_report.findings);
                        _report = AssetBudgetScanner.Scan(_profile);
                        _statusMessage = $"已安全修复 {applied} 项并重新扫描，剩余 {_report.findings.Count} 项。";
                    }
                }
                GUI.enabled = true;

                if (GUILayout.Button("导出 JSON 报告", GUILayout.Width(130)))
                {
                    string path = EditorUtility.SaveFilePanel("导出资源预算报告", "", "asset-budget-report.json", "json");
                    if (!string.IsNullOrEmpty(path))
                    {
                        File.WriteAllText(path, JsonUtility.ToJson(_report, true));
                        _statusMessage = "已导出报告：" + path;
                    }
                }
            }

            EditorGUILayout.Space(6);
            string[] tabs = { "全部", "RGBA32", "Readable贴图", "2D Mip", "网格", "长音效", "大字体", "死自发光", "URP变体", "DX12", "IL2CPP", "动态TMP", "NPOT", "Lightmap", "Mono爆音", "相位损失", "PBR色域" };
            _categoryFilter = GUILayout.SelectionGrid(_categoryFilter + 1, tabs, 6) - 1;

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var f in _report.findings)
            {
                if (_categoryFilter >= 0 && (int)f.category != _categoryFilter)
                    continue;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField($"[{f.category}] {f.assetPath}", EditorStyles.boldLabel);
                        if (GUILayout.Button("定位", GUILayout.Width(48)))
                        {
                            var obj = AssetDatabase.LoadMainAssetAtPath(f.assetPath);
                            if (obj) EditorGUIUtility.PingObject(obj);
                        }
                    }
                    EditorGUILayout.LabelField($"{f.detail} | 建议：{f.recommendedAction}", EditorStyles.miniLabel);
                }
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
