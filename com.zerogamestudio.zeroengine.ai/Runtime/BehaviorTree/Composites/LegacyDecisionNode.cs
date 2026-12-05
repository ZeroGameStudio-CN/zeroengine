using System;
using System.Collections.Generic;

namespace ZeroEngine.BehaviorTree
{
    public readonly struct LegacyDecisionBranch<TRule>
    {
        public LegacyDecisionBranch(TRule rule, int priority, IBTNode eligibility)
        {
            Rule = rule;
            Priority = priority;
            Eligibility = eligibility ?? throw new ArgumentNullException(nameof(eligibility));
        }

        public TRule Rule { get; }
        public int Priority { get; }
        public IBTNode Eligibility { get; }
    }

    /// <summary>
    /// A decision tree group with a child tree for each authored eligibility test.
    /// Every eligibility child completes on the same simulation step before a rule can be selected.
    /// </summary>
    public sealed class LegacyDecisionNode<TRule> : BTNode
    {
        private readonly LegacyDecisionBranch<TRule>[] _branches;
        private readonly LegacyWeightedSelection<LegacyDecisionBranch<TRule>> _selection = new();
        private readonly Func<BTContext, TRule, int> _weight;
        private readonly Func<BTContext, int, int, int> _random;
        private readonly Func<BTContext, TRule, bool> _suppress;
        private readonly Action<BTContext, TRule> _request;
        private readonly Func<LegacyDecisionBranch<TRule>, bool> _runEligibility;
        private readonly Func<LegacyDecisionBranch<TRule>, int> _readWeight;
        private readonly Func<int, int, int> _readRandom;
        private readonly Func<LegacyDecisionBranch<TRule>, bool> _isSuppressed;
        private BTContext _context;

        public LegacyDecisionNode(IReadOnlyList<LegacyDecisionBranch<TRule>> branches,
            Func<BTContext, TRule, int> effectiveWeight, Func<BTContext, int, int, int> random,
            Func<BTContext, TRule, bool> suppress, Action<BTContext, TRule> request)
        {
            if (branches == null) throw new ArgumentNullException(nameof(branches));
            _branches = new LegacyDecisionBranch<TRule>[branches.Count];
            for (int i = 0; i < _branches.Length; i++)
            {
                if (branches[i].Eligibility == null) throw new ArgumentException("Each branch requires an eligibility tree.", nameof(branches));
                _branches[i] = branches[i];
            }
            _weight = effectiveWeight ?? throw new ArgumentNullException(nameof(effectiveWeight));
            _random = random ?? throw new ArgumentNullException(nameof(random));
            _suppress = suppress ?? throw new ArgumentNullException(nameof(suppress));
            _request = request ?? throw new ArgumentNullException(nameof(request));
            _runEligibility = CheckEligibility;
            _readWeight = branch => _weight(_context, branch.Rule);
            _readRandom = (minimum, maximum) => _random(_context, minimum, maximum);
            _isSuppressed = branch => _suppress(_context, branch.Rule);
            Name = "Legacy decision";
        }

        public int SelectedOrdinal { get; private set; } = -1;
        public IReadOnlyList<LegacyDecisionBranch<TRule>> Branches => _branches;

        protected override NodeState OnExecute(BTContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (_context != null) throw new InvalidOperationException("A decision group cannot re-enter its own evaluation.");
            _context = context;
            SelectedOrdinal = -1;
            try
            {
                if (!_selection.TrySelect(_branches, _runEligibility, branch => branch.Priority, _readWeight, _readRandom,
                        _isSuppressed, out int selected)) return NodeState.Failure;
                SelectedOrdinal = selected;
                _request(context, _branches[selected].Rule);
                return NodeState.Success;
            }
            finally { _context = null; }
        }

        public override void Reset()
        {
            base.Reset();
            SelectedOrdinal = -1;
            foreach (var branch in _branches) branch.Eligibility.Reset();
        }

        private bool CheckEligibility(LegacyDecisionBranch<TRule> branch)
        {
            var result = branch.Eligibility.Execute(_context);
            if (result != NodeState.Running) return result == NodeState.Success;
            branch.Eligibility.Abort();
            throw new InvalidOperationException("Legacy eligibility children must complete within the decision step.");
        }
    }
}
