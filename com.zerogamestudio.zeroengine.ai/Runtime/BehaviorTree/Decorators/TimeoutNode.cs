using System;

namespace ZeroEngine.BehaviorTree
{
    /// <summary>End a running child when the host-supplied simulation time reaches the deadline.</summary>
    public sealed class TimeoutNode : BTDecorator
    {
        private readonly float _duration;
        private float _elapsed;
        private bool _started;

        public TimeoutNode(float duration)
        {
            if (duration <= 0f || float.IsNaN(duration) || float.IsInfinity(duration))
                throw new ArgumentOutOfRangeException(nameof(duration));
            _duration = duration;
            Name = "Timeout";
        }

        protected override void OnStart(BTContext context)
        {
            _elapsed = 0f;
            _started = false;
        }

        protected override NodeState OnExecute(BTContext context)
        {
            if (Child == null) return NodeState.Failure;
            if (_started)
            {
                _elapsed += Math.Max(0f, context.DeltaTime);
                if (float.IsNaN(_elapsed) || _elapsed >= _duration)
                {
                    Child.Abort();
                    return NodeState.Failure;
                }
            }
            _started = true;
            return Child.Execute(context);
        }
    }
}
