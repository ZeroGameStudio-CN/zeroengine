using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.AI.Editor
{
    /// <summary>
    /// Zero-Odin UIElements FSM Workbench supporting both DataDriven and GuardProfile authoring modes,
    /// merged-edge topology view, transition matrix view, interactive simulator, and pluggable detail drawers.
    /// </summary>
    public class FSMWorkbenchWindow : EditorWindow
    {
        private enum CenterViewTab : byte
        {
            Topology = 0,
            Matrix = 1
        }

        private readonly FSMWorkbenchModel model = new();
        private CenterViewTab activeTab = CenterViewTab.Topology;
        private string selectedNodeId = string.Empty;
        private object boundTargetAsset;

        private VisualElement stateListContainer;
        private VisualElement centerContainer;
        private VisualElement detailContainer;
        private Label diagnosticsLabel;
        private Label simulatorStatusLabel;

        public static void OpenWindow()
        {
            var window = GetWindow<FSMWorkbenchWindow>();
            window.titleContent = new GUIContent("ZE FSM Workbench");
            window.minSize = new Vector2(820f, 520f);
            window.Show();
        }

        public FSMWorkbenchModel Model => model;

        public static bool ApplyAuthoringMutation(
            FSMWorkbenchModel targetModel,
            UnityEngine.Object targetAsset,
            string undoLabel,
            Action mutate)
        {
            if (targetModel == null) throw new ArgumentNullException(nameof(targetModel));
            if (mutate == null) throw new ArgumentNullException(nameof(mutate));

            int beforeFingerprint = targetModel.ComputeFingerprint();
            if (targetAsset != null)
                Undo.RecordObject(targetAsset, string.IsNullOrWhiteSpace(undoLabel) ? "Edit FSM Workbench" : undoLabel);

            mutate();

            int afterFingerprint = targetModel.ComputeFingerprint();
            if (afterFingerprint == beforeFingerprint)
                return false;

            if (targetAsset != null)
                EditorUtility.SetDirty(targetAsset);
            return true;
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed += HandleUndoRedoPerformed;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= HandleUndoRedoPerformed;
        }

        private void HandleUndoRedoPerformed()
        {
            if (rootVisualElement != null && rootVisualElement.childCount > 0)
                RebuildUI();
        }

        public void BindModel(FSMWorkbenchModel source, object targetAsset = null)
        {
            boundTargetAsset = targetAsset;
            model.Clear();
            if (source != null)
            {
                model.Mode = source.Mode;
                model.StrictTransitionMode = source.StrictTransitionMode;
                model.Nodes.AddRange(source.Nodes);
                model.Edges.AddRange(source.Edges);
            }
            model.MarkCommitted();
            model.ResetSimulation();
            selectedNodeId = model.Nodes.Count > 0 ? model.Nodes[0].Id : string.Empty;
            RebuildUI();
        }

        private void CreateGUI()
        {
            if (model.Nodes.Count == 0)
                SeedDefaultSample();
            RebuildUI();
        }

        private void RebuildUI()
        {
            rootVisualElement.Clear();
            rootVisualElement.style.flexDirection = FlexDirection.Column;

            // Top Toolbar
            var toolbar = new Toolbar();
            var modeField = new EnumField("Mode", model.Mode);
            modeField.RegisterValueChangedCallback(evt =>
            {
                model.Mode = (FSMWorkbenchMode)evt.newValue;
                RebuildUI();
            });
            toolbar.Add(modeField);

            var strictToggle = new ToolbarToggle { text = "Strict", value = model.StrictTransitionMode };
            strictToggle.RegisterValueChangedCallback(evt =>
            {
                model.StrictTransitionMode = evt.newValue;
                RefreshDiagnostics();
            });
            toolbar.Add(strictToggle);

            toolbar.Add(new ToolbarButton(() => { activeTab = CenterViewTab.Topology; RefreshCenter(); }) { text = "Topology" });
            toolbar.Add(new ToolbarButton(() => { activeTab = CenterViewTab.Matrix; RefreshCenter(); }) { text = "Matrix" });
            toolbar.Add(new ToolbarButton(() => { model.AdvanceSimulationTime(0.25f); RefreshSimulatorBar(); }) { text = "+0.25s" });
            toolbar.Add(new ToolbarButton(() => { model.ResetSimulation(); RefreshSimulatorBar(); }) { text = "Reset Sim" });

            var ctx = BuildContext();
            foreach (var actionPlugin in FSMWorkbenchPluginRegistry.RegisteredActionPlugins)
            {
                if (!actionPlugin.IsVisible(in ctx)) continue;
                var captured = actionPlugin;
                toolbar.Add(new ToolbarButton(() =>
                {
                    var currentCtx = BuildContext();
                    captured.Execute(in currentCtx);
                    RebuildUI();
                }) { text = captured.Label });
            }

            diagnosticsLabel = new Label();
            diagnosticsLabel.style.marginLeft = 8f;
            diagnosticsLabel.style.unityTextAlign = TextAnchor.MiddleLeft;
            toolbar.Add(diagnosticsLabel);
            rootVisualElement.Add(toolbar);

            // Body 3-column split
            var body = new VisualElement();
            body.style.flexGrow = 1f;
            body.style.flexDirection = FlexDirection.Row;

            stateListContainer = new ScrollView();
            stateListContainer.style.width = 200f;
            stateListContainer.style.borderRightWidth = 1f;
            stateListContainer.style.borderRightColor = new Color(0.2f, 0.2f, 0.2f, 1f);
            stateListContainer.style.paddingLeft = 4f;
            stateListContainer.style.paddingRight = 4f;
            body.Add(stateListContainer);

            centerContainer = new ScrollView();
            centerContainer.style.flexGrow = 1f;
            centerContainer.style.paddingLeft = 8f;
            centerContainer.style.paddingRight = 8f;
            centerContainer.style.paddingTop = 6f;
            body.Add(centerContainer);

            detailContainer = new ScrollView();
            detailContainer.style.width = 280f;
            detailContainer.style.borderLeftWidth = 1f;
            detailContainer.style.borderLeftColor = new Color(0.2f, 0.2f, 0.2f, 1f);
            detailContainer.style.paddingLeft = 8f;
            detailContainer.style.paddingRight = 8f;
            detailContainer.style.paddingTop = 6f;
            body.Add(detailContainer);

            rootVisualElement.Add(body);

            // Bottom Simulator Status Bar
            simulatorStatusLabel = new Label();
            simulatorStatusLabel.style.paddingLeft = 8f;
            simulatorStatusLabel.style.paddingTop = 4f;
            simulatorStatusLabel.style.paddingBottom = 4f;
            simulatorStatusLabel.style.borderTopWidth = 1f;
            simulatorStatusLabel.style.borderTopColor = new Color(0.2f, 0.2f, 0.2f, 1f);
            rootVisualElement.Add(simulatorStatusLabel);

            RefreshStateList();
            RefreshCenter();
            RefreshDetail();
            RefreshDiagnostics();
            RefreshSimulatorBar();
        }

        private void RefreshStateList()
        {
            stateListContainer.Clear();
            foreach (var node in model.Nodes)
            {
                if (node == null) continue;
                var captured = node;
                string prefix = node.IsInitial ? "[Init] " : node.IsForced ? "[Forced] " : string.Empty;
                var btn = new Button(() =>
                {
                    selectedNodeId = captured.Id;
                    RefreshDetail();
                })
                {
                    text = $"{prefix}{node.DisplayName}"
                };
                btn.style.unityTextAlign = TextAnchor.MiddleLeft;
                stateListContainer.Add(btn);
            }
        }

        private void RefreshCenter()
        {
            centerContainer.Clear();
            if (activeTab == CenterViewTab.Topology)
            {
                centerContainer.Add(new Label("Topology (Merged Bidirectional Edges)") { style = { unityFontStyleAndWeight = FontStyle.Bold } });
                foreach (var edge in model.BuildMergedEdges())
                {
                    string arrow = edge.IsBidirectional ? " <-> " : edge.HasForward ? " -> " : " <- ";
                    centerContainer.Add(new Label($"{edge.NodeA}{arrow}{edge.NodeB} (active rules: {edge.ActiveRuleCount})"));
                }
            }
            else
            {
                centerContainer.Add(new Label("Transition Matrix (Click to test simulated transition)") { style = { unityFontStyleAndWeight = FontStyle.Bold } });
                foreach (var target in model.Nodes)
                {
                    if (target == null) continue;
                    var captured = target;
                    var rowBtn = new Button(() =>
                    {
                        if (model.TrySimulateTransition(captured.Id, out string block))
                            simulatorStatusLabel.text = $"Transitioned -> {captured.DisplayName} (t=0.00s)";
                        else
                            simulatorStatusLabel.text = $"Blocked -> {captured.DisplayName}: {block}";
                    })
                    {
                        text = $"Step to: {target.DisplayName} ({target.Id})"
                    };
                    centerContainer.Add(rowBtn);
                }
            }
        }

        private void RefreshDetail()
        {
            detailContainer.Clear();
            var node = model.Nodes.Find(n => n != null && string.Equals(n.Id, selectedNodeId, StringComparison.Ordinal));
            if (node == null)
            {
                detailContainer.Add(new Label("Select a state node."));
                return;
            }

            var target = node.Payload ?? boundTargetAsset ?? node;
            var plugin = FSMWorkbenchPluginRegistry.ResolveDetailDrawer(target, model.Mode);
            if (plugin != null)
            {
                detailContainer.Add(plugin.CreateDetailElement(target, BuildContext()));
                return;
            }

            // Built-in zero-Odin native UIElements inspector
            var unityTarget = boundTargetAsset as UnityEngine.Object;
            detailContainer.Add(new Label($"State Detail ({model.Mode})") { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            var nameField = new TextField("Name") { value = node.DisplayName };
            nameField.RegisterValueChangedCallback(evt =>
            {
                ApplyAuthoringMutation(model, unityTarget, "Rename FSM State", () => node.DisplayName = evt.newValue);
                RefreshStateList();
            });
            detailContainer.Add(nameField);

            var enabledToggle = new Toggle("Enabled") { value = node.Enabled };
            enabledToggle.RegisterValueChangedCallback(evt =>
            {
                ApplyAuthoringMutation(model, unityTarget, "Toggle FSM State", () => node.Enabled = evt.newValue);
                RefreshDiagnostics();
            });
            detailContainer.Add(enabledToggle);

            var minDurField = new FloatField("Min Duration (s)") { value = node.MinDuration };
            minDurField.RegisterValueChangedCallback(evt =>
            {
                ApplyAuthoringMutation(model, unityTarget, "Edit FSM State Min Duration", () => node.MinDuration = Mathf.Max(0f, evt.newValue));
                RefreshDiagnostics();
            });
            detailContainer.Add(minDurField);
        }

        private void RefreshDiagnostics()
        {
            var list = model.Validate();
            diagnosticsLabel.text = list.Count == 0 ? "Health: OK" : $"Health: {list.Count} issue(s)";
        }

        private void RefreshSimulatorBar()
        {
            simulatorStatusLabel.text = $"Sim Current: {model.SimulatedStateId} | Elapsed: {model.SimulatedElapsedSeconds:0.00}s";
        }

        private FSMWorkbenchContext BuildContext() =>
            new(model.Mode, model, selectedNodeId, boundTargetAsset);

        private void SeedDefaultSample()
        {
            model.Nodes.Add(new WorkbenchNodeModel { Id = "Idle", DisplayName = "Idle", IsInitial = true });
            model.Nodes.Add(new WorkbenchNodeModel { Id = "Move", DisplayName = "Move" });
            model.Edges.Add(new WorkbenchEdgeModel { FromId = "Idle", ToId = "Move" });
            model.Edges.Add(new WorkbenchEdgeModel { FromId = "Move", ToId = "Idle" });
            model.ResetSimulation("Idle");
            selectedNodeId = "Idle";
        }
    }
}
