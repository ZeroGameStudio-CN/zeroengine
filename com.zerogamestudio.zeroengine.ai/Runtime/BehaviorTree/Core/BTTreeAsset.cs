using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.BehaviorTree
{
    /// <summary>
    /// Node type enumeration for serialization.
    /// </summary>
    public enum BTNodeType
    {
        // Composites
        Sequence,
        Selector,
        Parallel,

        // Decorators
        Repeater,
        Inverter,
        AlwaysSucceed,
        AlwaysFail,
        Conditional,

        // Leaves
        Action,
        Wait,
        Log,

        // Integration
        RunFSM,
        Subtree,
        PriorityWeightedSelector,
        Timeout
    }

    /// <summary>
    /// Serializable node data for BTTreeAsset.
    /// </summary>
    [Serializable]
    public class BTNodeData
    {
        [Tooltip("Unique ID")]
        public string Id;

        [Tooltip("Display name")]
        public string Name;

        [Tooltip("Node type")]
        public BTNodeType Type;

        [Tooltip("Position in editor")]
        public Vector2 EditorPosition;

        [Tooltip("Parent node ID (null for root)")]
        public string ParentId;

        [Tooltip("Child node IDs (for composites)")]
        public List<string> ChildIds = new();

        // Type-specific data
        [Tooltip("Repeat count (Repeater: -1 for infinite)")]
        public int RepeatCount = -1;
        [Tooltip("Propagate a failed child immediately.")]
        public bool StopRepeatOnFailure;
        [Tooltip("Return the last child result and allow a running child to finish and restart once in the same tick.")]
        public bool PreserveRepeatCompletion;

        [Tooltip("Wait duration (WaitNode)")]
        public float WaitDuration = 1f;

        [Tooltip("Log message (LogNode)")]
        public string LogMessage;

        [Tooltip("Abort mode (Conditional)")]
        public AbortMode AbortMode = AbortMode.None;
        [Tooltip("Host binding key for a condition, action or legacy FSM child")]
        public string BindingKey;
        [Tooltip("Reusable tree definition for a Subtree node")]
        public BTTreeAsset Subtree;
        [Tooltip("Timeout measured in host simulation seconds")]
        public float TimeoutDuration = 1f;
        public List<BTWeightedChildSettings> WeightedChildren = new();
        public ZeroWeightBehavior ZeroWeightBehavior;

        [Tooltip("Parallel success policy")]
        public ParallelSuccessPolicy SuccessPolicy = ParallelSuccessPolicy.RequireAll;

        [Tooltip("Parallel failure policy")]
        public ParallelFailurePolicy FailurePolicy = ParallelFailurePolicy.RequireOne;

        [Tooltip("Keep active branch order and forward a previously-running parallel result on the next tick.")]
        public bool DeferParallelCompletion;

        [Tooltip("Comment/notes")]
        public string Comment;
    }

    [Serializable]
    public sealed class BTWeightedChildSettings
    {
        public string ChildId;
        public string ConditionKey;
        public int Priority;
        public float Weight = 1f;
    }

    /// <summary>
    /// Parallel node success policy.
    /// </summary>
    public enum ParallelSuccessPolicy
    {
        RequireOne,
        RequireAll
    }

    /// <summary>
    /// Parallel node failure policy.
    /// </summary>
    public enum ParallelFailurePolicy
    {
        RequireOne,
        RequireAll
    }

    /// <summary>
    /// ScriptableObject for serializable behavior tree asset.
    /// </summary>
    [CreateAssetMenu(fileName = "NewBTTree", menuName = "ZeroEngine/AI and Behavior/Behavior Trees/Behavior Tree Asset")]
    public class BTTreeAsset : ScriptableObject
    {
        [Tooltip("Tree display name")]
        public string DisplayName;

        [Tooltip("Description/notes")]
        [TextArea(2, 4)]
        public string Description;

        [Tooltip("Root node ID")]
        public string RootNodeId;

        [Tooltip("All nodes in tree")]
        public List<BTNodeData> Nodes = new();

        // Cached lookup
        private Dictionary<string, BTNodeData> _nodeCache;
        private bool _cacheValid;

        #region Public API

        /// <summary>
        /// Get the root node.
        /// </summary>
        public BTNodeData GetRootNode()
        {
            return GetNode(RootNodeId);
        }

        /// <summary>
        /// Get a node by ID.
        /// </summary>
        public BTNodeData GetNode(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            EnsureCache();
            return _nodeCache.TryGetValue(id, out var node) ? node : null;
        }

        /// <summary>
        /// Get all nodes of a type.
        /// </summary>
        public List<BTNodeData> GetNodes(BTNodeType type)
        {
            var result = new List<BTNodeData>();
            foreach (var node in Nodes)
            {
                if (node.Type == type)
                {
                    result.Add(node);
                }
            }
            return result;
        }

        /// <summary>
        /// Add a node to the tree.
        /// </summary>
        public void AddNode(BTNodeData node)
        {
            if (node == null) return;

            if (string.IsNullOrEmpty(node.Id))
            {
                node.Id = GenerateUniqueId(node.Type.ToString());
            }

            Nodes.Add(node);
            InvalidateCache();
        }

        /// <summary>
        /// Remove a node from the tree.
        /// </summary>
        public bool RemoveNode(string id)
        {
            for (int i = Nodes.Count - 1; i >= 0; i--)
            {
                if (Nodes[i].Id == id)
                {
                    Nodes.RemoveAt(i);
                    InvalidateCache();
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Generate unique node ID.
        /// </summary>
        public string GenerateUniqueId(string prefix)
        {
            EnsureCache();
            int counter = 1;
            string id;
            do
            {
                id = $"{prefix}_{counter}";
                counter++;
            } while (_nodeCache.ContainsKey(id));
            return id;
        }

        /// <summary>Build supported legacy nodes for existing callers.</summary>
        public BehaviorTree BuildRuntimeTree(GameObject owner)
        {
            var tree = new BehaviorTree(owner);
            try { return tree.SetRoot(new RuntimeBuilder(null).Build(this, GetRootNode(), 0)); }
            catch (TreeBuildException) { return tree; }
        }

        /// <summary>Build a complete isolated runtime tree. An invalid asset never yields a partial tree.</summary>
        public bool TryBuildRuntimeTree(object owner, BTAssetBindings bindings, out BehaviorTree tree,
            out List<string> errors, IBlackboard blackboard = null)
        {
            tree = null;
            errors = Validate();
            if (errors.Count != 0) return false;
            try
            {
                var root = new RuntimeBuilder(bindings ?? new BTAssetBindings()).Build(this, GetRootNode(), 0);
                tree = new BehaviorTree(owner, blackboard).SetRoot(root);
                return true;
            }
            catch (TreeBuildException error)
            {
                errors.Add(error.Message);
                return false;
            }
        }

        private const int MaxTreeDepth = 256;

        private sealed class TreeBuildException : Exception
        {
            public TreeBuildException(BTTreeAsset asset, BTNodeData node, string message)
                : base($"Tree '{asset.DisplayName}', node '{node?.Id}': {message}") { }
        }

        private sealed class RuntimeBuilder
        {
            private readonly BTAssetBindings _bindings;
            private readonly HashSet<(BTTreeAsset Asset, BTNodeData Node)> _active = new();

            public RuntimeBuilder(BTAssetBindings bindings) => _bindings = bindings;

            public IBTNode Build(BTTreeAsset asset, BTNodeData data, int depth)
            {
                if (data == null) return null;
                var key = (asset, data);
                if (depth > MaxTreeDepth || !_active.Add(key))
                    throw new TreeBuildException(asset, data, "Cycle or excessive tree depth.");
                try
                {
                    if (data.Type == BTNodeType.PriorityWeightedSelector && _bindings != null)
                        return BuildWeighted(asset, data, depth);
                    var node = Create(asset, data, depth);
                    if (node == null) return null;
                    if (node is BTNode named) named.Name = data.Name;
                    if (node is BTComposite composite && data.ChildIds != null)
                    {
                        foreach (var id in data.ChildIds)
                        {
                            var child = Build(asset, asset.GetNode(id), depth + 1);
                            if (child != null) composite.AddChild(child);
                        }
                    }
                    else if (node is BTDecorator decorator && data.Type != BTNodeType.Subtree && data.ChildIds?.Count > 0)
                    {
                        var child = Build(asset, asset.GetNode(data.ChildIds[0]), depth + 1);
                        if (child != null) decorator.SetChild(child);
                    }
                    return node;
                }
                finally { _active.Remove(key); }
            }

            private IBTNode Create(BTTreeAsset asset, BTNodeData data, int depth)
            {
                switch (data.Type)
                {
                    case BTNodeType.Sequence: return new Sequence();
                    case BTNodeType.Selector: return new Selector();
                    case BTNodeType.Parallel:
                        var success = data.SuccessPolicy == ParallelSuccessPolicy.RequireAll ? ParallelPolicy.RequireAll : ParallelPolicy.RequireOne;
                        var failure = data.FailurePolicy == ParallelFailurePolicy.RequireAll ? ParallelPolicy.RequireAll : ParallelPolicy.RequireOne;
                        return data.DeferParallelCompletion ? new DeferredParallel(success, failure) : new Parallel(success, failure);
                    case BTNodeType.Repeater: return new Repeater(data.RepeatCount, data.StopRepeatOnFailure, data.PreserveRepeatCompletion);
                    case BTNodeType.Inverter: return new Inverter();
                    case BTNodeType.AlwaysSucceed: return new AlwaysSucceed();
                    case BTNodeType.AlwaysFail: return new AlwaysFail();
                    case BTNodeType.Wait: return new WaitNode(data.WaitDuration);
                    case BTNodeType.Log: return new LogNode(data.LogMessage ?? "");
                }
                if (_bindings == null) return null;
                return data.Type switch
                {
                    BTNodeType.Conditional => new BoundConditional(Condition(asset, data, data.BindingKey), data.AbortMode),
                    BTNodeType.Action => _bindings.CreateAction?.Invoke(data.BindingKey)
                        ?? throw new TreeBuildException(asset, data, $"Unbound action '{data.BindingKey}'."),
                    BTNodeType.RunFSM => _bindings.CreateLegacyFSM?.Invoke(data.BindingKey)
                        ?? throw new TreeBuildException(asset, data, $"Unbound legacy state machine '{data.BindingKey}'."),
                    BTNodeType.Subtree => new SubtreeNode().SetChild(Build(data.Subtree, data.Subtree.GetRootNode(), depth + 1)),
                    BTNodeType.Timeout => new TimeoutNode(data.TimeoutDuration),
                    _ => throw new TreeBuildException(asset, data, $"Unsupported node type {data.Type}.")
                };
            }

            private Func<BTContext, bool> Condition(BTTreeAsset asset, BTNodeData data, string key) =>
                _bindings.ResolveCondition?.Invoke(key) ?? throw new TreeBuildException(asset, data, $"Unbound condition '{key}'.");

            private IBTNode BuildWeighted(BTTreeAsset asset, BTNodeData data, int depth)
            {
                if (_bindings.DrawWeight == null) throw new TreeBuildException(asset, data, "A host random draw is required.");
                var options = new Dictionary<string, BTWeightedChildSettings>(StringComparer.Ordinal);
                foreach (var entry in data.WeightedChildren) options.Add(entry.ChildId, entry);
                var branches = new List<WeightedBranch>(data.ChildIds.Count);
                foreach (var id in data.ChildIds)
                {
                    var entry = options[id];
                    branches.Add(new WeightedBranch(Build(asset, asset.GetNode(id), depth + 1), entry.Priority, entry.Weight,
                        string.IsNullOrEmpty(entry.ConditionKey) ? null : Condition(asset, data, entry.ConditionKey)));
                }
                return new PriorityWeightedSelector(branches, _bindings.DrawWeight, data.ZeroWeightBehavior) { Name = data.Name };
            }
        }

        private sealed class BoundConditional : Conditional
        {
            public BoundConditional(Func<BTContext, bool> condition, AbortMode abortMode) : base(condition, abortMode) { }

            protected override NodeState OnExecute(BTContext context)
            {
                if (Child == null) return NodeState.Failure;
                if (Child.CurrentState == NodeState.Running && (AbortMode & AbortMode.Self) == 0)
                    return Child.Execute(context);
                if (CheckCondition(context)) return Child.Execute(context);
                Child.Abort();
                return NodeState.Failure;
            }
        }

        private sealed class SubtreeNode : BTDecorator
        {
            protected override NodeState OnExecute(BTContext context) => Child.Execute(context);
        }

        /// <summary>
        /// Create a default tree with root sequence.
        /// </summary>
        public void CreateDefaultTree()
        {
            Nodes.Clear();

            var rootNode = new BTNodeData
            {
                Id = "Root",
                Name = "Root",
                Type = BTNodeType.Sequence,
                EditorPosition = new Vector2(300, 100)
            };

            var logNode = new BTNodeData
            {
                Id = "Log_1",
                Name = "Log Hello",
                Type = BTNodeType.Log,
                LogMessage = "Hello from BehaviorTree!",
                ParentId = "Root",
                EditorPosition = new Vector2(300, 250)
            };

            rootNode.ChildIds.Add(logNode.Id);

            Nodes.Add(rootNode);
            Nodes.Add(logNode);
            RootNodeId = rootNode.Id;

            InvalidateCache();
        }

        /// <summary>Validate IDs, child references, and cycles within and across assets.</summary>
        public List<string> Validate()
        {
            var errors = new List<string>();
            ValidateAsset(this, new HashSet<BTTreeAsset>(), new HashSet<BTTreeAsset>(), errors, 0);
            return errors;
        }

        private static void ValidateAsset(BTTreeAsset asset, HashSet<BTTreeAsset> activeAssets,
            HashSet<BTTreeAsset> checkedAssets, List<string> errors, int depth)
        {
            if (depth > MaxTreeDepth || activeAssets.Contains(asset))
            {
                errors.Add($"Subtree cycle or excessive depth at '{asset.DisplayName}'.");
                return;
            }
            if (!checkedAssets.Add(asset)) return;
            activeAssets.Add(asset);
            asset.InvalidateCache();
            var reachable = new HashSet<string>(StringComparer.Ordinal);
            var activeNodes = new HashSet<string>(StringComparer.Ordinal);
            if (asset.GetRootNode() == null) errors.Add($"Tree '{asset.DisplayName}' has no valid root node.");
            else asset.CollectReachable(asset.RootNodeId, reachable, activeNodes, errors, depth);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (asset.Nodes != null)
            {
                foreach (var node in asset.Nodes)
                {
                    if (node == null || string.IsNullOrWhiteSpace(node.Id))
                    {
                        errors.Add($"Tree '{asset.DisplayName}' contains a node with no ID.");
                        continue;
                    }
                    if (!ids.Add(node.Id)) errors.Add($"Duplicate node ID: '{node.Id}'.");
                    if (!reachable.Contains(node.Id)) errors.Add($"Node '{node.Id}' is not reachable from root.");
                    asset.ValidateNode(node, errors);
                    if (node.Type == BTNodeType.Subtree && node.Subtree)
                        ValidateAsset(node.Subtree, activeAssets, checkedAssets, errors, depth + 1);
                }
            }
            activeAssets.Remove(asset);
        }

        private void CollectReachable(string id, HashSet<string> reachable, HashSet<string> active,
            List<string> errors, int depth)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (depth > MaxTreeDepth || active.Contains(id))
            {
                errors.Add($"Cycle or excessive tree depth at node '{id}'.");
                return;
            }
            if (!reachable.Add(id)) return;
            var node = GetNode(id);
            if (node?.ChildIds == null) return;
            active.Add(id);
            foreach (var child in node.ChildIds) CollectReachable(child, reachable, active, errors, depth + 1);
            active.Remove(id);
        }

        private void ValidateNode(BTNodeData node, List<string> errors)
        {
            if (node.ChildIds == null)
            {
                errors.Add($"Node '{node.Id}' has no child list.");
                return;
            }
            foreach (var child in node.ChildIds)
                if (GetNode(child) == null) errors.Add($"Node '{node.Id}' references non-existent child '{child}'.");
            switch (node.Type)
            {
                case BTNodeType.Conditional:
                case BTNodeType.Action:
                case BTNodeType.RunFSM:
                    int expected = node.Type == BTNodeType.Conditional ? 1 : 0;
                    if (node.ChildIds.Count != expected || string.IsNullOrWhiteSpace(node.BindingKey))
                        errors.Add($"Node '{node.Id}' requires a host binding and {expected} local children.");
                    break;
                case BTNodeType.Subtree:
                    if (!node.Subtree || node.ChildIds.Count != 0)
                        errors.Add($"Node '{node.Id}' requires one subtree asset and no local children.");
                    break;
                case BTNodeType.Timeout:
                    if (node.ChildIds.Count != 1 || node.TimeoutDuration <= 0f ||
                        float.IsNaN(node.TimeoutDuration) || float.IsInfinity(node.TimeoutDuration))
                        errors.Add($"Node '{node.Id}' requires one child and a finite positive timeout.");
                    break;
                case BTNodeType.PriorityWeightedSelector:
                    ValidateWeighted(node, errors);
                    break;
            }
        }

        private static void ValidateWeighted(BTNodeData data, List<string> errors)
        {
            var remaining = new HashSet<string>(data.ChildIds, StringComparer.Ordinal);
            if (data.WeightedChildren == null || remaining.Count == 0 || remaining.Count != data.ChildIds.Count)
            {
                errors.Add($"Node '{data.Id}' requires unique children with explicit weights.");
                return;
            }
            foreach (var row in data.WeightedChildren)
            {
                if (row == null || !remaining.Remove(row.ChildId) || row.Weight < 0f ||
                    float.IsNaN(row.Weight) || float.IsInfinity(row.Weight))
                    errors.Add($"Node '{data.Id}' has an invalid or duplicate weighted child.");
            }
            if (remaining.Count != 0) errors.Add($"Node '{data.Id}' has children without weights.");
        }

        #endregion

        #region Internal

        private void EnsureCache()
        {
            if (_cacheValid && _nodeCache != null) return;

            _nodeCache = new Dictionary<string, BTNodeData>(Nodes?.Count ?? 0, StringComparer.Ordinal);
            if (Nodes == null)
            {
                _cacheValid = true;
                return;
            }
            foreach (var node in Nodes)
            {
                if (!string.IsNullOrEmpty(node?.Id))
                {
                    _nodeCache[node.Id] = node;
                }
            }
            _cacheValid = true;
        }

        private void InvalidateCache()
        {
            _cacheValid = false;
        }

        private void OnValidate()
        {
            InvalidateCache();
        }

        #endregion

        #region Factory

        /// <summary>
        /// Create a node of specified type.
        /// </summary>
        public static BTNodeData CreateNodeData(BTNodeType type)
        {
            return new BTNodeData
            {
                Type = type,
                Name = type.ToString()
            };
        }

        #endregion
    }
}
