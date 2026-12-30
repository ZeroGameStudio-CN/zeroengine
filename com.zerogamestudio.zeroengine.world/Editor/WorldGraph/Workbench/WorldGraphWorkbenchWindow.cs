using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public sealed class WorldGraphWorkbenchWindow : EditorWindow
    {
        private WorldGraphWorkbenchSession _session;
        private ScrollView _scrollView;

        public static WorldGraphWorkbenchWindow Open(string title, WorldGraphGraduationProfile profile, IEnumerable<WorldGraphWorkbenchAction> actions = null) =>
            OpenSession(title, new WorldGraphWorkbenchSession(title, profile, actions));

        public static WorldGraphWorkbenchWindow Open(string title, IReadOnlyList<WorldGraphGraduationProfile> profiles,
            Func<WorldGraphGraduationProfile, IEnumerable<WorldGraphWorkbenchAction>> actionsProvider = null,
            WorldGraphConnectionNetworkSO connectionNetwork = null) =>
            OpenSession(title, new WorldGraphWorkbenchSession(title, profiles, actionsProvider, connectionNetwork));

        private static WorldGraphWorkbenchWindow OpenSession(string title, WorldGraphWorkbenchSession session)
        {
            var window = GetWindow<WorldGraphWorkbenchWindow>();
            window.titleContent = new GUIContent(string.IsNullOrWhiteSpace(title) ? "WorldGraph Workbench" : title);
            window._session = session;
            window.BuildRoot();
            window.Render();
            window.Show();
            return window;
        }

        private void OnEnable() { BuildRoot(); Render(); }

        private void BuildRoot()
        {
            rootVisualElement.Clear();
            rootVisualElement.style.flexDirection = FlexDirection.Column;
            rootVisualElement.style.paddingLeft = rootVisualElement.style.paddingRight = rootVisualElement.style.paddingTop = rootVisualElement.style.paddingBottom = 8;

            var toolbar = new VisualElement { style = { flexDirection = FlexDirection.Row, marginBottom = 8 } };
            toolbar.Add(Btn("Run Validation", () => Execute(WorldGraphWorkbenchModel.RunValidationActionId)));
            toolbar.Add(Btn("Run Graduation", () => Execute(WorldGraphWorkbenchModel.RunGraduationActionId)));
            toolbar.Add(Btn("Validate All Maps", () => Execute(WorldGraphWorkbenchModel.RunAllMapsValidationActionId)));
            rootVisualElement.Add(toolbar);

            _scrollView = new ScrollView { style = { flexGrow = 1 } };
            rootVisualElement.Add(_scrollView);
        }

        private static Button Btn(string text, Action onClick) => new(onClick) { text = text, style = { marginRight = 6 } };

        private void Render()
        {
            if (_scrollView == null) return;
            _scrollView.Clear();
            if (_session == null) { _scrollView.Add(new Label("No WorldGraph profile is loaded.")); return; }

            if (_session.Profiles.Count > 1)
            {
                var mapsSection = Section($"Maps ({_session.Profiles.Count})");
                var bar = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
                for (int i = 0; i < _session.Profiles.Count; i++)
                {
                    int idx = i;
                    var p = _session.Profiles[i];
                    string label = (i == _session.SelectedProfileIndex ? "[Active] " : "") + Empty(p.ExpectedWorldGraphId ?? p.Graph?.WorldGraphId);
                    bar.Add(Btn(label, () => { _session.SelectProfile(idx); Render(); }));
                }
                mapsSection.Add(bar);
                _scrollView.Add(mapsSection);
            }

            var s = _session.Refresh();
            var g = Section("Graph");
            g.Add(new Label($"WorldGraph: {Empty(s.WorldGraphId)}  |  Expected: {Empty(s.ExpectedWorldGraphId)}"));
            g.Add(new Label($"Asset: {Empty(s.GraphAssetPath)}  |  Start: {Empty(s.StartCellId)} / {Empty(s.StartAnchorId)}"));
            g.Add(new Label($"Cells: {s.Cells.Count}  Links: {s.Links.Count}  Issues: {s.Issues.Count}"));
            _scrollView.Add(g);

            var cells = Section("Cells");
            if (s.Cells.Count == 0) cells.Add(new Label("No cells are available."));
            foreach (var c in s.Cells)
            {
                cells.Add(new Label($"{c.Status} | {c.CellId} | {c.CellKind} | {c.Layers} | budget {c.BudgetWeight} | anchors {c.AnchorCount} | boundaries {c.StreamingBoundaryCount}"));
                cells.Add(new Label($"  Scene: {Empty(c.ScenePath)}  Nav: {Empty(c.NavigationAssetPath)}"));
            }
            _scrollView.Add(cells);

            var links = Section("Links");
            if (s.Links.Count == 0) links.Add(new Label("No travel links are available."));
            foreach (var l in s.Links) links.Add(new Label($"{l.LinkId} | {l.TravelMode} | {l.FromAnchorId} -> {l.ToAnchorId}{(l.Bidirectional ? " | bidirectional" : "")}"));
            _scrollView.Add(links);

            if (_session.ConnectionNetwork != null)
            {
                var conns = Section($"Cross-Graph Connections ({_session.ConnectionNetwork.Connections.Count})");
                if (_session.ConnectionNetwork.Connections.Count == 0) conns.Add(new Label("No cross-graph connections configured."));
                foreach (var c in _session.ConnectionNetwork.Connections)
                    if (c != null) conns.Add(new Label($"{c.ConnectionId} | {c.TravelMode} | {c.SourceWorldGraphId}:{c.SourceCellId} -> {c.TargetWorldGraphId}:{c.TargetCellId}"));
                _scrollView.Add(conns);
            }

            var issues = Section("Validation Issues");
            if (s.Issues.Count == 0) issues.Add(new Label("No validation issues in the current snapshot."));
            foreach (var i in s.Issues) issues.Add(new Label($"{i.Severity} | {i.Code} | {i.Message} | {Empty(i.AssetPath)} | {Empty(i.ContextId)}"));
            _scrollView.Add(issues);

            var actions = Section("Actions");
            foreach (var a in s.Actions)
            {
                actions.Add(new Button(() => Execute(a.ActionId)) { text = a.Label, tooltip = a.Description });
                if (!string.IsNullOrWhiteSpace(a.TargetPath)) actions.Add(new Label($"  {a.Kind} | {a.TargetPath}"));
            }
            _scrollView.Add(actions);

            var hist = Section("Run History");
            if (s.History.Count == 0) hist.Add(new Label("No runs recorded in this session."));
            foreach (var r in s.History) hist.Add(new Label($"{r.CompletedAtUtc:u} | {r.Mode} | issues {r.IssueCount} | blocking {r.BlockingIssueCount} | {(r.Passed ? "passed" : "blocked")}"));
            _scrollView.Add(hist);
        }

        private static VisualElement Section(string title)
        {
            var el = new VisualElement { style = { marginBottom = 10, paddingBottom = 6, borderBottomWidth = 1, borderBottomColor = new Color(0.25f, 0.25f, 0.25f) } };
            el.Add(new Label(title) { style = { unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 4 } });
            return el;
        }

        private void Execute(string actionId)
        {
            if (_session == null) return;
            var d = FindAction(actionId);
            if (d.RequiresConfirmation && !EditorUtility.DisplayDialog("Confirm Workbench Action", d.Description, "Run", "Cancel")) return;
            if (!_session.TryExecuteAction(actionId, out var error)) EditorUtility.DisplayDialog("Workbench Action Failed", error, "OK");
            Render();
        }

        private WorldGraphWorkbenchActionDescriptor FindAction(string actionId)
        {
            var s = _session?.CurrentSnapshot;
            if (s != null) foreach (var a in s.Actions) if (a.ActionId == actionId) return a;
            return new(actionId, actionId, string.Empty, WorldGraphWorkbenchActionKind.ProjectCommand, WorldGraphWorkbenchActionRisk.None, string.Empty, false);
        }

        private static string Empty(string v) => string.IsNullOrWhiteSpace(v) ? "<empty>" : v;
    }
}
