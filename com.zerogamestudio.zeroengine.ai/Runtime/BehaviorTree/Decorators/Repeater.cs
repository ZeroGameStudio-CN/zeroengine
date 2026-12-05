namespace ZeroEngine.BehaviorTree
{
    /// <summary>
    /// 重复节点：重复执行子节点指定次数或无限次
    /// </summary>
    public class Repeater : BTDecorator
    {
        private readonly int _repeatCount;
        private readonly bool _infinite;
        private readonly bool _stopOnFailure;
        private readonly bool _preserveCompletion;
        private int _currentCount;

        /// <summary>
        /// 创建重复节点
        /// </summary>
        /// <param name="count">重复次数，-1 表示无限重复</param>
        public Repeater(int count = -1) : this(count, false, false) { }

        /// <summary>Creates a repeater with explicit failure and completed-iteration behavior.</summary>
        public Repeater(int count, bool stopOnFailure, bool preserveCompletion)
        {
            _repeatCount = count;
            _infinite = count < 0;
            _stopOnFailure = stopOnFailure;
            _preserveCompletion = preserveCompletion;
            Name = _infinite ? "Repeater(∞)" : $"Repeater({count})";
        }

        /// <inheritdoc/>
        protected override void OnStart(BTContext context)
        {
            _currentCount = 0;
        }

        /// <inheritdoc/>
        protected override NodeState OnExecute(BTContext context)
        {
            if (_child == null || (_preserveCompletion && _repeatCount == 0))
                return NodeState.Failure;

            // A previously running child may finish and start one more iteration in this tick.
            // An iteration that starts and completes immediately always yields before restarting.
            int executions = _preserveCompletion && _child.CurrentState == NodeState.Running ? 2 : 1;
            for (int i = 0; i < executions; i++)
            {
                var result = _child.Execute(context);
                if (result == NodeState.Running || (_stopOnFailure && result == NodeState.Failure))
                    return result;

                if (!_infinite && ++_currentCount >= _repeatCount)
                    return _preserveCompletion ? result : NodeState.Success;

                if (!_preserveCompletion) _child.Reset();
            }

            return NodeState.Running;
        }

        /// <inheritdoc/>
        public override void Reset()
        {
            base.Reset();
            _currentCount = 0;
        }
    }
}
