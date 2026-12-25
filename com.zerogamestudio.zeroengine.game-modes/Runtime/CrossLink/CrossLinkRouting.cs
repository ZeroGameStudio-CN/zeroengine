using System;
using System.Collections.Generic;
using UnityEngine;

#nullable enable

namespace ZeroEngine.CrossLink
{
    [Serializable]
    public sealed class CrossLinkReactionRule
    {
        public string RuleId = string.Empty;
        public string SourceGameFilter = string.Empty;
        public string EventTypeFilter = string.Empty;
        public string RequiredTag = string.Empty;
        public string PayloadMatchKey = string.Empty;
        public string PayloadMatchValue = string.Empty;
        public bool HasPayloadMin;
        public double PayloadMinValue;
        public bool HasPayloadMax;
        public double PayloadMaxValue;
        public float CooldownSeconds;
        public int Priority;
        public bool StopMatchingOnHit = true;
        public string ActionId = string.Empty;
        public string ActionArgument = string.Empty;

        public bool Matches(CrossLinkEvent ev)
        {
            if (ev == null || string.IsNullOrWhiteSpace(ActionId)) return false;
            if (!MatchFilter(SourceGameFilter, ev.SourceGame)) return false;
            if (!MatchFilter(EventTypeFilter, ev.EventType)) return false;
            if (!string.IsNullOrWhiteSpace(RequiredTag) && !ev.HasTag(RequiredTag)) return false;
            if (!string.IsNullOrWhiteSpace(PayloadMatchKey))
            {
                if (!string.IsNullOrEmpty(PayloadMatchValue))
                {
                    if (!ev.TryGetString(PayloadMatchKey, out var actual) ||
                        !string.Equals(actual, PayloadMatchValue, StringComparison.Ordinal))
                        return false;
                }
                if (HasPayloadMin || HasPayloadMax)
                {
                    if (!ev.TryGetDouble(PayloadMatchKey, out var num)) return false;
                    if (HasPayloadMin && num < PayloadMinValue) return false;
                    if (HasPayloadMax && num > PayloadMaxValue) return false;
                }
            }
            return true;
        }

        private static bool MatchFilter(string filter, string actual)
        {
            if (string.IsNullOrWhiteSpace(filter) || filter == "*") return true;
            if (filter.EndsWith("*", StringComparison.Ordinal))
                return actual.StartsWith(filter.Substring(0, filter.Length - 1), StringComparison.Ordinal);
            return string.Equals(filter, actual, StringComparison.Ordinal);
        }
    }

    public readonly struct CrossLinkDispatchedAction
    {
        public CrossLinkDispatchedAction(string ruleId, string actionId, string actionArgument, CrossLinkEvent sourceEvent)
        {
            RuleId = ruleId;
            ActionId = actionId;
            ActionArgument = actionArgument;
            SourceEvent = sourceEvent;
        }

        public string RuleId { get; }
        public string ActionId { get; }
        public string ActionArgument { get; }
        public CrossLinkEvent SourceEvent { get; }
    }

    [CreateAssetMenu(menuName = "ZeroEngine/CrossLink/Rule Catalog", fileName = "CrossLinkRuleCatalog")]
    public sealed class CrossLinkRuleCatalog : ScriptableObject
    {
        [SerializeField] private List<CrossLinkReactionRule> _rules = new();
        public IReadOnlyList<CrossLinkReactionRule> Rules => _rules;

        public static CrossLinkRuleCatalog CreateInMemory(IEnumerable<CrossLinkReactionRule>? rules)
        {
            var cat = CreateInstance<CrossLinkRuleCatalog>();
            if (rules != null) cat._rules.AddRange(rules);
            return cat;
        }
    }

    [Serializable]
    public sealed class CrossLinkOutboundEntry
    {
        public string LocalEventKey = string.Empty;
        public string CommonEventType = CrossLinkEventTypes.MilestoneReached;
        public string[] Tags = Array.Empty<string>();
    }

    [CreateAssetMenu(menuName = "ZeroEngine/CrossLink/Outbound Map", fileName = "CrossLinkOutboundMap")]
    public sealed class CrossLinkOutboundMap : ScriptableObject
    {
        [SerializeField] private List<CrossLinkOutboundEntry> _entries = new();
        public IReadOnlyList<CrossLinkOutboundEntry> Entries => _entries;

        public bool TryResolve(string localEventKey, out CrossLinkOutboundEntry? entry)
        {
            for (var i = 0; i < _entries.Count; i++)
            {
                if (string.Equals(_entries[i].LocalEventKey, localEventKey, StringComparison.Ordinal))
                {
                    entry = _entries[i];
                    return true;
                }
            }
            entry = null;
            return false;
        }
    }

    public sealed class CrossLinkEventRouter
    {
        private readonly List<CrossLinkReactionRule> _rules = new();
        private readonly Dictionary<string, long> _lastFiredMs = new(StringComparer.Ordinal);
        private readonly Func<long> _utcNowMs;

        public CrossLinkEventRouter(IEnumerable<CrossLinkReactionRule>? rules = null, Func<long>? utcNowMs = null)
        {
            _utcNowMs = utcNowMs ?? CrossLinkProtocol.UtcNowUnixMillis;
            if (rules != null) AddRules(rules);
        }

        public CrossLinkEventRouter(CrossLinkRuleCatalog? catalog, Func<long>? utcNowMs = null)
            : this(catalog?.Rules, utcNowMs)
        {
        }

        public void AddRules(IEnumerable<CrossLinkReactionRule> rules)
        {
            foreach (var r in rules) if (r != null) _rules.Add(r);
            _rules.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        }

        public IReadOnlyList<CrossLinkDispatchedAction> Route(CrossLinkEvent? ev)
        {
            var results = new List<CrossLinkDispatchedAction>();
            if (ev == null) return results;
            var now = _utcNowMs();
            for (var i = 0; i < _rules.Count; i++)
            {
                var rule = _rules[i];
                if (!rule.Matches(ev)) continue;
                var key = string.IsNullOrEmpty(rule.RuleId) ? $"{rule.ActionId}:{i}" : rule.RuleId;
                if (rule.CooldownSeconds > 0f && _lastFiredMs.TryGetValue(key, out var lastMs) &&
                    now - lastMs < (long)(rule.CooldownSeconds * 1000.0))
                    continue;
                _lastFiredMs[key] = now;
                results.Add(new CrossLinkDispatchedAction(rule.RuleId, rule.ActionId, rule.ActionArgument, ev));
                if (rule.StopMatchingOnHit) break;
            }
            return results;
        }
    }
}
