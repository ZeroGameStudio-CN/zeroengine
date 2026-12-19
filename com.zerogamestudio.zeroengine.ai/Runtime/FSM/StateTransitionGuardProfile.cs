using System;
using System.Collections.Generic;

namespace ZeroEngine.FSM
{
    public enum StateTransitionRuleKind : byte
    {
        Normal = 0,
        Cancel = 1,
        Recovery = 2,
        Interrupt = 3
    }

    public readonly struct StateGuardNode<TKey>
    {
        public StateGuardNode(TKey key, string displayName, bool enabled = true, float minDuration = 0f, bool isForced = false)
        {
            Key = key;
            DisplayName = displayName ?? string.Empty;
            Enabled = enabled;
            MinDuration = float.IsFinite(minDuration) && minDuration > 0f ? minDuration : 0f;
            IsForced = isForced;
        }

        public TKey Key { get; }
        public string DisplayName { get; }
        public bool Enabled { get; }
        public float MinDuration { get; }
        public bool IsForced { get; }
    }

    public readonly struct StateTransitionGuardRule<TKey>
    {
        public StateTransitionGuardRule(
            TKey from,
            TKey to,
            StateTransitionRuleKind kind = StateTransitionRuleKind.Normal,
            bool enabled = true,
            float minElapsedSeconds = 0f,
            string label = null)
        {
            From = from;
            To = to;
            Kind = kind;
            Enabled = enabled;
            MinElapsedSeconds = float.IsFinite(minElapsedSeconds) && minElapsedSeconds > 0f ? minElapsedSeconds : 0f;
            Label = label ?? string.Empty;
        }

        public TKey From { get; }
        public TKey To { get; }
        public StateTransitionRuleKind Kind { get; }
        public bool Enabled { get; }
        public float MinElapsedSeconds { get; }
        public string Label { get; }
    }

    /// <summary>
    /// Reusable pure C# transition guard evaluator shared by code-driven Player FSMs and data-driven AI FSMs.
    /// Supports permissive (block only disabled/early edges) and strict whitelist modes, per-state minimum dwell time,
    /// forced interrupt bypass, and per-edge cancel windows with zero Odin or Unity ScriptableObject coupling.
    /// </summary>
    public sealed class StateTransitionGuardProfile<TKey> where TKey : IEquatable<TKey>
    {
        private readonly Dictionary<TKey, StateGuardNode<TKey>> nodes;
        private readonly Dictionary<(TKey From, TKey To), List<StateTransitionGuardRule<TKey>>> rules;
        private readonly Func<TKey, bool> forcedStatePredicate;

        public StateTransitionGuardProfile(
            bool strictMode = false,
            Func<TKey, bool> forcedStatePredicate = null,
            IEqualityComparer<TKey> comparer = null)
        {
            StrictTransitionMode = strictMode;
            this.forcedStatePredicate = forcedStatePredicate;
            nodes = new Dictionary<TKey, StateGuardNode<TKey>>(comparer ?? EqualityComparer<TKey>.Default);
            rules = new Dictionary<(TKey, TKey), List<StateTransitionGuardRule<TKey>>>();
        }

        public bool StrictTransitionMode { get; set; }
        public int NodeCount => nodes.Count;
        public int EdgeBucketCount => rules.Count;

        public void Clear()
        {
            nodes.Clear();
            rules.Clear();
        }

        public void SetNode(in StateGuardNode<TKey> node) => nodes[node.Key] = node;

        public void AddRule(in StateTransitionGuardRule<TKey> rule)
        {
            var key = (rule.From, rule.To);
            if (!rules.TryGetValue(key, out var list))
            {
                list = new List<StateTransitionGuardRule<TKey>>(2);
                rules[key] = list;
            }
            list.Add(rule);
        }

        public bool TryGetNode(TKey key, out StateGuardNode<TKey> node) => nodes.TryGetValue(key, out node);

        public bool IsForcedState(TKey key)
        {
            if (forcedStatePredicate != null && forcedStatePredicate(key)) return true;
            return nodes.TryGetValue(key, out var node) && node.IsForced;
        }

        /// <summary>
        /// Evaluates whether transitioning from <paramref name="from"/> to <paramref name="to"/> is permitted
        /// after <paramref name="elapsedSeconds"/> in <paramref name="from"/>.
        /// </summary>
        public bool EvaluateTransition(TKey from, TKey to, float elapsedSeconds, out string blockReason) =>
            EvaluateTransition(from, to, elapsedSeconds, out blockReason, out _, out _);

        public bool EvaluateTransition(
            TKey from,
            TKey to,
            float elapsedSeconds,
            out string blockReason,
            out StateTransitionRuleKind matchedKind,
            out float effectiveMinElapsed)
        {
            blockReason = null;
            matchedKind = StateTransitionRuleKind.Normal;
            effectiveMinElapsed = 0f;
            if (IsForcedState(to))
            {
                matchedKind = StateTransitionRuleKind.Interrupt;
                return true;
            }

            float elapsed = float.IsFinite(elapsedSeconds) && elapsedSeconds > 0f ? elapsedSeconds : 0f;

            if (nodes.TryGetValue(to, out var targetNode) && !targetNode.Enabled)
            {
                blockReason = $"Target state '{FormatName(to, targetNode)}' is disabled.";
                return false;
            }

            float sourceMinDuration = nodes.TryGetValue(from, out var sourceNode) ? sourceNode.MinDuration : 0f;

            if (rules.TryGetValue((from, to), out var bucket) && bucket.Count > 0)
            {
                bool hasEnabledRule = false;
                float smallestRequired = float.PositiveInfinity;
                StateTransitionRuleKind bestKind = StateTransitionRuleKind.Normal;

                for (int i = 0; i < bucket.Count; i++)
                {
                    var r = bucket[i];
                    if (!r.Enabled) continue;
                    hasEnabledRule = true;
                    float required = r.Kind == StateTransitionRuleKind.Interrupt
                        ? r.MinElapsedSeconds
                        : Math.Max(sourceMinDuration, r.MinElapsedSeconds);
                    if (required < smallestRequired)
                    {
                        smallestRequired = required;
                        bestKind = r.Kind;
                    }
                    if (required <= 0f || elapsed + 0.0001f >= required)
                    {
                        matchedKind = r.Kind;
                        effectiveMinElapsed = required;
                        return true;
                    }
                }

                if (!hasEnabledRule)
                {
                    blockReason = $"Transition '{from}' -> '{to}' is disabled by profile rule.";
                    return false;
                }

                matchedKind = bestKind;
                effectiveMinElapsed = smallestRequired;
                blockReason = $"Transition '{from}' -> '{to}' requires >= {smallestRequired:0.##}s elapsed.";
                return false;
            }

            if (sourceMinDuration > 0f && elapsed + 0.0001f < sourceMinDuration)
            {
                effectiveMinElapsed = sourceMinDuration;
                blockReason = $"Source state '{FormatName(from, sourceNode)}' minimum dwell ({sourceMinDuration:0.##}s) not met.";
                return false;
            }

            if (StrictTransitionMode)
            {
                blockReason = $"Strict mode: transition '{from}' -> '{to}' is not whitelisted.";
                return false;
            }

            effectiveMinElapsed = sourceMinDuration;
            return true;
        }

        private static string FormatName(TKey key, in StateGuardNode<TKey> node) =>
            string.IsNullOrWhiteSpace(node.DisplayName) ? key.ToString() : node.DisplayName;
    }
}
