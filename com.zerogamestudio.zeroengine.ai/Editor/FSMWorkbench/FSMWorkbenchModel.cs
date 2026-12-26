using System;
using System.Collections.Generic;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Editor
{
    public enum WorkbenchDiagnosticSeverity : byte
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    public readonly struct WorkbenchDiagnostic
    {
        public WorkbenchDiagnostic(WorkbenchDiagnosticSeverity severity, string nodeId, string message)
        {
            Severity = severity;
            NodeId = nodeId ?? string.Empty;
            Message = message ?? string.Empty;
        }

        public WorkbenchDiagnosticSeverity Severity { get; }
        public string NodeId { get; }
        public string Message { get; }
    }

    public sealed class WorkbenchNodeModel
    {
        public string Id = string.Empty;
        public string DisplayName = string.Empty;
        public string Category = "Default";
        public bool Enabled = true;
        public bool IsInitial;
        public bool IsForced;
        public float MinDuration;
        public object Payload;
    }

    public sealed class WorkbenchEdgeModel
    {
        public string FromId = string.Empty;
        public string ToId = string.Empty;
        public StateTransitionRuleKind Kind = StateTransitionRuleKind.Normal;
        public bool Enabled = true;
        public float MinElapsedSeconds;
        public string Label = string.Empty;
    }

    public readonly struct MergedWorkbenchEdge
    {
        public MergedWorkbenchEdge(string nodeA, string nodeB, bool hasForward, bool hasBackward, int activeRuleCount)
        {
            NodeA = nodeA;
            NodeB = nodeB;
            HasForward = hasForward;
            HasBackward = hasBackward;
            ActiveRuleCount = activeRuleCount;
        }

        public string NodeA { get; }
        public string NodeB { get; }
        public bool HasForward { get; }
        public bool HasBackward { get; }
        public bool IsBidirectional => HasForward && HasBackward;
        public int ActiveRuleCount { get; }
    }

    /// <summary>
    /// Pure UI-independent FSM Workbench model supporting DataDriven & GuardProfile modes,
    /// bidirectional edge merging, reachability diagnostics, step simulation, and fingerprint no-fake-dirty checks.
    /// </summary>
    public sealed class FSMWorkbenchModel
    {
        public FSMWorkbenchMode Mode { get; set; } = FSMWorkbenchMode.DataDriven;
        public bool StrictTransitionMode { get; set; }
        public List<WorkbenchNodeModel> Nodes { get; } = new();
        public List<WorkbenchEdgeModel> Edges { get; } = new();

        public string SimulatedStateId { get; private set; } = string.Empty;
        public float SimulatedElapsedSeconds { get; private set; }
        public int LastCommittedFingerprint { get; private set; }
        public bool HasCommittedFingerprint { get; private set; }
        public bool HasUnsavedChanges => !HasCommittedFingerprint || ComputeFingerprint() != LastCommittedFingerprint;

        public void MarkCommitted()
        {
            LastCommittedFingerprint = ComputeFingerprint();
            HasCommittedFingerprint = true;
        }

        public bool TryCommitIfChanged(out int currentFingerprint)
        {
            currentFingerprint = ComputeFingerprint();
            if (HasCommittedFingerprint && currentFingerprint == LastCommittedFingerprint)
                return false;
            LastCommittedFingerprint = currentFingerprint;
            HasCommittedFingerprint = true;
            return true;
        }

        public void Clear()
        {
            Nodes.Clear();
            Edges.Clear();
            SimulatedStateId = string.Empty;
            SimulatedElapsedSeconds = 0f;
            LastCommittedFingerprint = 0;
            HasCommittedFingerprint = false;
        }

        public StateTransitionGuardProfile<string> BuildGuardProfile()
        {
            var profile = new StateTransitionGuardProfile<string>(StrictTransitionMode, comparer: StringComparer.Ordinal);
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                if (n == null || string.IsNullOrEmpty(n.Id)) continue;
                profile.SetNode(new StateGuardNode<string>(n.Id, n.DisplayName, n.Enabled, n.MinDuration, n.IsForced));
            }
            for (int i = 0; i < Edges.Count; i++)
            {
                var e = Edges[i];
                if (e == null || string.IsNullOrEmpty(e.FromId) || string.IsNullOrEmpty(e.ToId)) continue;
                profile.AddRule(new StateTransitionGuardRule<string>(e.FromId, e.ToId, e.Kind, e.Enabled, e.MinElapsedSeconds, e.Label));
            }
            return profile;
        }

        public List<MergedWorkbenchEdge> BuildMergedEdges()
        {
            var map = new Dictionary<(string, string), (bool fwd, bool bwd, int count)>();
            for (int i = 0; i < Edges.Count; i++)
            {
                var e = Edges[i];
                if (e == null || string.IsNullOrEmpty(e.FromId) || string.IsNullOrEmpty(e.ToId)) continue;
                bool forward = string.CompareOrdinal(e.FromId, e.ToId) <= 0;
                var key = forward ? (e.FromId, e.ToId) : (e.ToId, e.FromId);
                map.TryGetValue(key, out var cur);
                if (forward) cur.fwd = true;
                else cur.bwd = true;
                if (e.Enabled) cur.count++;
                map[key] = cur;
            }

            var result = new List<MergedWorkbenchEdge>(map.Count);
            foreach (var kv in map)
                result.Add(new MergedWorkbenchEdge(kv.Key.Item1, kv.Key.Item2, kv.Value.fwd, kv.Value.bwd, kv.Value.count));
            return result;
        }

        public List<WorkbenchDiagnostic> Validate()
        {
            var diagnostics = new List<WorkbenchDiagnostic>();
            var nodeIds = new HashSet<string>(StringComparer.Ordinal);
            string initialId = null;

            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                if (n == null || string.IsNullOrEmpty(n.Id))
                {
                    diagnostics.Add(new WorkbenchDiagnostic(WorkbenchDiagnosticSeverity.Error, string.Empty, "Node has empty Id."));
                    continue;
                }
                if (!nodeIds.Add(n.Id))
                    diagnostics.Add(new WorkbenchDiagnostic(WorkbenchDiagnosticSeverity.Error, n.Id, $"Duplicate node Id '{n.Id}'."));
                if (n.IsInitial)
                {
                    if (initialId != null)
                        diagnostics.Add(new WorkbenchDiagnostic(WorkbenchDiagnosticSeverity.Warning, n.Id, "Multiple initial states marked."));
                    initialId ??= n.Id;
                }
            }

            var outgoing = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            for (int i = 0; i < Edges.Count; i++)
            {
                var e = Edges[i];
                if (e == null) continue;
                if (!nodeIds.Contains(e.FromId) || !nodeIds.Contains(e.ToId))
                {
                    diagnostics.Add(new WorkbenchDiagnostic(WorkbenchDiagnosticSeverity.Error, e.FromId, $"Edge '{e.FromId}' -> '{e.ToId}' references missing node."));
                    continue;
                }
                if (!e.Enabled) continue;
                if (!outgoing.TryGetValue(e.FromId, out var list))
                {
                    list = new List<string>(2);
                    outgoing[e.FromId] = list;
                }
                list.Add(e.ToId);
            }

            if (initialId != null)
            {
                var reachable = new HashSet<string>(StringComparer.Ordinal) { initialId };
                var queue = new Queue<string>();
                queue.Enqueue(initialId);
                while (queue.Count > 0)
                {
                    string cur = queue.Dequeue();
                    if (!outgoing.TryGetValue(cur, out var nexts)) continue;
                    for (int i = 0; i < nexts.Count; i++)
                        if (reachable.Add(nexts[i]))
                            queue.Enqueue(nexts[i]);
                }

                for (int i = 0; i < Nodes.Count; i++)
                {
                    var n = Nodes[i];
                    if (n != null && n.Enabled && !n.IsForced && !string.IsNullOrEmpty(n.Id) && !reachable.Contains(n.Id))
                        diagnostics.Add(new WorkbenchDiagnostic(WorkbenchDiagnosticSeverity.Warning, n.Id, $"State '{n.DisplayName}' is unreachable from initial state."));
                }
            }

            return diagnostics;
        }

        public void ResetSimulation(string startNodeId = null)
        {
            SimulatedElapsedSeconds = 0f;
            if (!string.IsNullOrEmpty(startNodeId))
            {
                SimulatedStateId = startNodeId;
                return;
            }
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (Nodes[i] != null && Nodes[i].IsInitial)
                {
                    SimulatedStateId = Nodes[i].Id;
                    return;
                }
            }
            SimulatedStateId = Nodes.Count > 0 && Nodes[0] != null ? Nodes[0].Id : string.Empty;
        }

        public void AdvanceSimulationTime(float deltaSeconds)
        {
            if (float.IsFinite(deltaSeconds) && deltaSeconds > 0f)
                SimulatedElapsedSeconds += deltaSeconds;
        }

        public bool TrySimulateTransition(string targetNodeId, out string blockReason)
        {
            var profile = BuildGuardProfile();
            if (!profile.EvaluateTransition(SimulatedStateId, targetNodeId, SimulatedElapsedSeconds, out blockReason))
                return false;
            SimulatedStateId = targetNodeId;
            SimulatedElapsedSeconds = 0f;
            return true;
        }

        /// <summary>
        /// Deterministic structural fingerprint used for no-fake-dirty comparison before marking assets dirty.
        /// </summary>
        public int ComputeFingerprint()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + (int)Mode;
                hash = hash * 31 + (StrictTransitionMode ? 1 : 0);
                for (int i = 0; i < Nodes.Count; i++)
                {
                    var n = Nodes[i];
                    if (n == null) continue;
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(n.Id ?? string.Empty);
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(n.DisplayName ?? string.Empty);
                    hash = hash * 31 + (n.Enabled ? 1 : 0);
                    hash = hash * 31 + (n.IsInitial ? 2 : 0);
                    hash = hash * 31 + (n.IsForced ? 4 : 0);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(n.MinDuration);
                }
                for (int i = 0; i < Edges.Count; i++)
                {
                    var e = Edges[i];
                    if (e == null) continue;
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(e.FromId ?? string.Empty);
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(e.ToId ?? string.Empty);
                    hash = hash * 31 + (int)e.Kind;
                    hash = hash * 31 + (e.Enabled ? 1 : 0);
                    hash = hash * 31 + BitConverter.SingleToInt32Bits(e.MinElapsedSeconds);
                }
                return hash;
            }
        }
    }
}
