using System;
using System.Collections.Generic;

namespace ZeroEngine.BehaviorTree
{
    public enum ZeroWeightBehavior
    {
        Fail,
        FirstEligible
    }

    public readonly struct WeightedBranch
    {
        public IBTNode Child { get; }
        public int Priority { get; }
        public float Weight { get; }
        public Func<BTContext, bool> IsEligible { get; }

        public WeightedBranch(IBTNode child, int priority, float weight, Func<BTContext, bool> isEligible = null)
        {
            Child = child ?? throw new ArgumentNullException(nameof(child));
            if (weight < 0f || float.IsNaN(weight) || float.IsInfinity(weight))
                throw new ArgumentOutOfRangeException(nameof(weight));
            Priority = priority;
            Weight = weight;
            IsEligible = isEligible;
        }
    }

    /// <summary>
    /// Evaluate every guard in authored order, then choose within the best priority group.
    /// A running choice is retained until it finishes or is cancelled by its parent.
    /// </summary>
    public sealed class PriorityWeightedSelector : BTNode
    {
        private readonly WeightedBranch[] _branches;
        private readonly int[] _eligible;
        private readonly Func<BTContext, float, float> _draw;
        private readonly ZeroWeightBehavior _zeroWeight;
        private int _selected = -1;

        public PriorityWeightedSelector(IReadOnlyList<WeightedBranch> branches,
            Func<BTContext, float, float> draw, ZeroWeightBehavior zeroWeight)
        {
            if (branches == null) throw new ArgumentNullException(nameof(branches));
            _draw = draw ?? throw new ArgumentNullException(nameof(draw));
            _zeroWeight = zeroWeight;
            _branches = new WeightedBranch[branches.Count];
            _eligible = new int[branches.Count];
            for (int i = 0; i < _branches.Length; i++)
            {
                if (branches[i].Child == null) throw new ArgumentException("Each branch requires a child.", nameof(branches));
                _branches[i] = branches[i];
            }
        }

        public IBTNode SelectedChild => _selected < 0 ? null : _branches[_selected].Child;

        protected override void OnStart(BTContext context) => _selected = Select(context);
        protected override NodeState OnExecute(BTContext context) => SelectedChild?.Execute(context) ?? NodeState.Failure;
        protected override void OnStop(BTContext context) => _selected = -1;

        protected override void OnAbort()
        {
            try { SelectedChild?.Abort(); }
            finally { _selected = -1; }
        }

        public override void Reset()
        {
            Abort();
            base.Reset();
            _selected = -1;
            foreach (var branch in _branches) branch.Child.Reset();
        }

        private int Select(BTContext context)
        {
            int count = 0;
            int bestPriority = int.MaxValue;
            for (int i = 0; i < _branches.Length; i++)
            {
                var branch = _branches[i];
                if (branch.IsEligible != null && !branch.IsEligible(context)) continue;
                if (branch.Priority > bestPriority) continue;
                if (branch.Priority < bestPriority)
                {
                    bestPriority = branch.Priority;
                    count = 0;
                }
                _eligible[count++] = i;
            }
            if (count == 0) return -1;

            float total = 0f;
            int firstPositive = -1;
            int lastPositive = -1;
            for (int i = 0; i < count; i++)
            {
                var index = _eligible[i];
                float weight = _branches[index].Weight;
                if (weight <= 0f) continue;
                total += weight;
                if (firstPositive < 0) firstPositive = index;
                lastPositive = index;
            }
            if (firstPositive < 0) return _zeroWeight == ZeroWeightBehavior.FirstEligible ? _eligible[0] : -1;
            if (firstPositive == lastPositive) return firstPositive;
            if (float.IsInfinity(total)) return -1;

            // The host supplies a draw in [0, total]. The inclusive upper endpoint selects the last positive branch.
            float draw = _draw(context, total);
            if (float.IsNaN(draw) || draw < 0f || draw > total) return -1;
            float cumulative = 0f;
            for (int i = 0; i < count; i++)
            {
                int index = _eligible[i];
                cumulative += _branches[index].Weight;
                if (draw < cumulative) return index;
            }
            return lastPositive;
        }
    }
}
