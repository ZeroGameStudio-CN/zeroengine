using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.FloatingText.Editor
{
    /// <summary>Style Inspector with module management and a live preview that uses the runtime implementation.</summary>
    [CustomEditor(typeof(FloatingTextStyle))]
    public sealed class FloatingTextStyleEditor : UnityEditor.Editor
    {
        private static readonly string[] ScenarioNames = { "普通数字", "暴击", "累计涨数", "中文提示", "六条爆发", "高频弹飞", "屏幕右缘" };
        private static readonly string[] LayoutModeNames = { "错落喷泉", "竖排清单", "自由弹飞" };
        private static Type[] moduleTypes;

        private PreviewRenderUtility preview;
        private FloatingTextPreviewSession session;
        private PreviewDrawTarget drawTarget;
        private bool playing = true;
        private double time;
        private double lastRealtime;
        private FloatingTextPreviewSession.Scenario scenario = FloatingTextPreviewSession.Scenario.RapidStream;
        private ZeroEngine.GameFeel.FloatingTextLayoutMode previewLayoutMode = ZeroEngine.GameFeel.FloatingTextLayoutMode.Scatter;

        private void OnEnable()
        {
            lastRealtime = EditorApplication.timeSinceStartup;
            EditorApplication.update += Tick;
            Undo.undoRedoPerformed += Repaint;
        }

        private void OnDisable()
        {
            EditorApplication.update -= Tick;
            Undo.undoRedoPerformed -= Repaint;
            session?.Dispose(); session = null;
            drawTarget?.Dispose(); drawTarget = null;
            preview?.Cleanup(); preview = null;
        }

        private void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            double dt = now - lastRealtime;
            lastRealtime = now;
            if (!playing || session == null) return;
            time += dt;
            if (time > session.Duration) time = 0d;
            Repaint();
        }

        public override void OnInspectorGUI()
        {
            DrawPresetBar();
            serializedObject.Update();
            DrawPropertiesExcluding(serializedObject, "m_Script",
                nameof(FloatingTextStyle.SortingLayerId), nameof(FloatingTextStyle.SortingOrder),
                nameof(FloatingTextStyle.Layer), nameof(FloatingTextStyle.Modules));
            DrawSortingAndLayer();
            EditorGUILayout.Space();
            DrawModules();
            if (serializedObject.ApplyModifiedProperties()) ((FloatingTextStyle)target).MarkChanged();
            EditorGUILayout.Space();
            DrawPreview();
        }

        private void DrawSortingAndLayer()
        {
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("渲染排序", EditorStyles.boldLabel);
            var sortingLayerProp = serializedObject.FindProperty(nameof(FloatingTextStyle.SortingLayerId));
            var sortingOrderProp = serializedObject.FindProperty(nameof(FloatingTextStyle.SortingOrder));
            var layerProp = serializedObject.FindProperty(nameof(FloatingTextStyle.Layer));

            var layers = SortingLayer.layers;
            var names = new string[layers.Length];
            int currentIdx = 0;
            for (int i = 0; i < layers.Length; i++)
            {
                names[i] = layers[i].name;
                if (layers[i].id == sortingLayerProp.intValue) currentIdx = i;
            }
            int nextIdx = EditorGUILayout.Popup("Sorting Layer", currentIdx, names);
            if (layers.Length > 0 && nextIdx >= 0 && nextIdx < layers.Length)
                sortingLayerProp.intValue = layers[nextIdx].id;
            EditorGUILayout.PropertyField(sortingOrderProp, new GUIContent("Order in Layer"));
            layerProp.intValue = EditorGUILayout.LayerField(new GUIContent("GameObject Layer", "合批网格所在的 GameObject 层。"), layerProp.intValue);
        }

        private void DrawPresetBar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("风格预设", EditorStyles.boldLabel, GUILayout.Width(64));
                if (GUILayout.Button("套用内置预设 ▾", EditorStyles.popup))
                {
                    var menu = new GenericMenu();
                    var style = (FloatingTextStyle)target;
                    for (int i = 0; i < FloatingTextStylePresets.DisplayNames.Length; i++)
                    {
                        var preset = (FloatingTextStylePresets.Preset)i;
                        menu.AddItem(new GUIContent(FloatingTextStylePresets.DisplayNames[i]), false, () =>
                        {
                            Undo.RecordObject(style, "Apply Floating Text Preset");
                            FloatingTextStylePresets.Apply(style, preset);
                            EditorUtility.SetDirty(style);
                            session?.Select(scenario, style);
                            time = 0d;
                            Repaint();
                        });
                    }
                    menu.ShowAsContext();
                }
            }
        }

        private void DrawModules()
        {
            var modules = serializedObject.FindProperty(nameof(FloatingTextStyle.Modules));
            EditorGUILayout.LabelField("模块", EditorStyles.boldLabel);
            int remove = -1, moveUp = -1;
            for (int i = 0; i < modules.arraySize; i++)
            {
                var element = modules.GetArrayElementAtIndex(i);
                var module = element.managedReferenceValue as FloatingTextModule;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string name = module != null ? module.DisplayName : "（缺失模块）";
                        element.isExpanded = EditorGUILayout.Foldout(element.isExpanded, name, true);
                        GUILayout.FlexibleSpace();
                        using (new EditorGUI.DisabledScope(i == 0)) if (GUILayout.Button("↑", GUILayout.Width(24))) moveUp = i;
                        if (GUILayout.Button("移除", GUILayout.Width(44))) remove = i;
                    }
                    if (element.isExpanded && module != null)
                    {
                        var child = element.Copy();
                        var end = element.GetEndProperty();
                        if (child.NextVisible(true))
                            while (!SerializedProperty.EqualContents(child, end))
                            {
                                EditorGUILayout.PropertyField(child, true);
                                if (!child.NextVisible(false)) break;
                            }
                    }
                }
            }
            if (remove >= 0) modules.DeleteArrayElementAtIndex(remove);
            if (moveUp > 0) modules.MoveArrayElement(moveUp, moveUp - 1);
            if (GUILayout.Button("添加模块"))
            {
                moduleTypes ??= TypeCache.GetTypesDerivedFrom<FloatingTextModule>()
                    .Where(t => !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null).OrderBy(t => t.Name).ToArray();
                var menu = new GenericMenu();
                foreach (var type in moduleTypes)
                {
                    var instance = (FloatingTextModule)Activator.CreateInstance(type);
                    menu.AddItem(new GUIContent(instance.DisplayName), false, () =>
                    {
                        serializedObject.Update();
                        var list = serializedObject.FindProperty(nameof(FloatingTextStyle.Modules));
                        list.arraySize++;
                        list.GetArrayElementAtIndex(list.arraySize - 1).managedReferenceValue = Activator.CreateInstance(type);
                        serializedObject.ApplyModifiedProperties();
                        ((FloatingTextStyle)target).MarkChanged();
                    });
                }
                menu.ShowAsContext();
            }
        }

        private void DrawPreview()
        {
            var style = (FloatingTextStyle)target;
            EditorGUILayout.LabelField("实时预览", EditorStyles.boldLabel);
            if (!style.Font)
            {
                EditorGUILayout.HelpBox("指定字体后可预览。", MessageType.Info);
                return;
            }
            session ??= new FloatingTextPreviewSession();
            drawTarget ??= new PreviewDrawTarget();
            if (preview == null)
            {
                preview = new PreviewRenderUtility();
                var cam = preview.camera;
                cam.orthographic = true;
                cam.orthographicSize = 3f;
                cam.transform.position = new Vector3(0f, 1.2f, -10f);
                cam.transform.rotation = Quaternion.identity;
                cam.nearClipPlane = .1f; cam.farClipPlane = 100f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(.12f, .12f, .14f, 1f);
                session.Select(scenario, style);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                var next = (FloatingTextPreviewSession.Scenario)EditorGUILayout.Popup((int)scenario, ScenarioNames);
                if (next != scenario) { scenario = next; session.Select(scenario, style); time = 0d; }
                var nextMode = (ZeroEngine.GameFeel.FloatingTextLayoutMode)EditorGUILayout.Popup(
                    (int)previewLayoutMode, LayoutModeNames, GUILayout.Width(82));
                if (nextMode != previewLayoutMode) { previewLayoutMode = nextMode; session.LayoutMode = nextMode; time = 0d; }
                if (GUILayout.Button(playing ? "暂停" : "播放", GUILayout.Width(48))) playing = !playing;
                if (GUILayout.Button("重播", GUILayout.Width(48))) { session.Select(scenario, style); time = 0d; playing = true; }
            }
            EditorGUI.BeginChangeCheck();
            float scrub = EditorGUILayout.Slider("时间", (float)time, 0f, (float)session.Duration);
            if (EditorGUI.EndChangeCheck()) { time = scrub; playing = false; }

            var rect = GUILayoutUtility.GetRect(10f, 260f, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            preview.BeginPreview(rect, GUIStyle.none);
            session.SimulateTo(time, style, preview.camera);
            drawTarget.Begin();
            session.Renderer.Draw(drawTarget);
            drawTarget.Flush(preview);
            preview.camera.Render();
            preview.EndAndDrawPreview(rect);
        }

        /// <summary>Draws preview geometry with per-call meshes; never touches the scene or DynamicMeshBatch.</summary>
        private sealed class PreviewDrawTarget : IFloatingTextDrawTarget, IDisposable
        {
            private readonly List<Mesh> meshes = new();
            private readonly List<(Mesh mesh, Material material, Matrix4x4 matrix)> calls = new();
            private readonly List<Color32> colors = new();
            private readonly List<Vector3> vertices = new();
            private readonly List<Vector4> uv0 = new();
            private readonly List<Vector2> uv1 = new();
            private readonly List<int> indices = new();

            public void Begin() => calls.Clear();

            public bool Draw(FloatingTextStyle style, FloatingTextGeometry.SubMesh sub, in Matrix4x4 localToWorld,
                float alpha, float uv1YScale = 1f)
            {
                if (calls.Count >= meshes.Count) meshes.Add(new Mesh { hideFlags = HideFlags.HideAndDontSave });
                var mesh = meshes[calls.Count];
                mesh.Clear();
                vertices.Clear(); uv0.Clear(); uv1.Clear(); colors.Clear(); indices.Clear();
                for (int i = 0; i < sub.VertexCount; i++)
                {
                    vertices.Add(sub.Vertices[i]); uv0.Add(sub.Uv0[i]);
                    var u1 = sub.Uv1[i]; u1.y *= uv1YScale; uv1.Add(u1);
                    var c = sub.Colors[i]; c.a = (byte)Mathf.Clamp(Mathf.RoundToInt(c.a * alpha), 0, 255); colors.Add(c);
                }
                for (int i = 0; i < sub.IndexCount; i++) indices.Add(sub.Triangles[i]);
                mesh.SetVertices(vertices); mesh.SetUVs(0, uv0); mesh.SetUVs(1, uv1); mesh.SetColors(colors);
                mesh.SetTriangles(indices, 0);
                calls.Add((mesh, sub.Material, localToWorld));
                return true;
            }

            public void Flush(PreviewRenderUtility utility)
            {
                foreach (var call in calls) utility.DrawMesh(call.mesh, call.matrix, call.material, 0);
            }

            public void Dispose()
            {
                foreach (var mesh in meshes) if (mesh) UnityEngine.Object.DestroyImmediate(mesh);
                meshes.Clear();
            }
        }
    }
}
