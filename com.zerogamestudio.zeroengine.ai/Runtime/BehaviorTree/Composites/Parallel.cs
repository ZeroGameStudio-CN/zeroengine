using System.Collections.Generic;

namespace ZeroEngine.BehaviorTree
{
    /// <summary>
    /// 并行执行策略
    /// </summary>
    public enum ParallelPolicy
    {
        /// <summary>任一子节点满足条件即可</summary>
        RequireOne,
        /// <summary>所有子节点必须满足条件</summary>
        RequireAll
    }

    /// <summary>
    /// 并行节点：同时执行所有子节点
    /// </summary>
    public class Parallel : BTComposite
    {
        private readonly ParallelPolicy _successPolicy;
        private readonly ParallelPolicy _failurePolicy;
        private protected readonly List<NodeState> _childStates = new List<NodeState>();

        /// <summary>
        /// 创建并行节点
        /// </summary>
        /// <param name="successPolicy">成功策略，默认需要全部成功</param>
        /// <param name="failurePolicy">失败策略，默认任一失败即失败</param>
        public Parallel(
            ParallelPolicy successPolicy = ParallelPolicy.RequireAll,
            ParallelPolicy failurePolicy = ParallelPolicy.RequireOne)
        {
            _successPolicy = successPolicy;
            _failurePolicy = failurePolicy;
            Name = "Parallel";
        }

        /// <summary>
        /// 添加子节点（同步扩容状态列表，避免 GC）
        /// </summary>
        public new BTComposite AddChild(IBTNode child)
        {
            base.AddChild(child);
            _childStates.Add(NodeState.Running);
            return this;
        }

        /// <summary>
        /// 添加多个子节点
        /// </summary>
        public new BTComposite AddChildren(params IBTNode[] children)
        {
            foreach (var child in children)
            {
                AddChild(child);
            }
            return this;
        }

        /// <inheritdoc/>
        protected override void OnStart(BTContext context)
        {
            base.OnStart(context);
            // 确保 _childStates 与 _children 大小同步
            // 修复：当通过基类 AddChild 添加子节点时，_childStates 可能未同步扩容
            while (_childStates.Count < _children.Count)
            {
                _childStates.Add(NodeState.Running);
            }
            // 重置所有状态
            for (int i = 0; i < _childStates.Count; i++)
            {
                _childStates[i] = NodeState.Running;
            }
        }

        /// <inheritdoc/>
        protected override NodeState OnExecute(BTContext context) =>
            Complete(EvaluateChildren(context, advance: true));

        /// <summary>Creates a parallel node that advances active branches at tree scope.</summary>
        public static Parallel CreateDeferred(ParallelPolicy success = ParallelPolicy.RequireAll,
            ParallelPolicy failure = ParallelPolicy.RequireOne) => new DeferredParallel(success, failure);

        private protected NodeState EvaluateChildren(BTContext context, bool advance = false)
        {
            int successCount = 0;
            int failureCount = 0;
            int runningCount = 0;
            for (int index = 0; index < _children.Count; index++)
            {
                var state = _childStates[index];
                if (advance && state == NodeState.Running)
                    state = AdvanceChild(context, index);

                switch (state)
                {
                    case NodeState.Success:
                        successCount++;
                        break;
                    case NodeState.Failure:
                        failureCount++;
                        break;
                    case NodeState.Running:
                        runningCount++;
                        break;
                }
            }

            if ((_failurePolicy == ParallelPolicy.RequireOne && failureCount > 0) ||
                (_failurePolicy == ParallelPolicy.RequireAll && failureCount == _children.Count))
                return NodeState.Failure;

            if ((_successPolicy == ParallelPolicy.RequireOne && successCount > 0) ||
                (_successPolicy == ParallelPolicy.RequireAll && successCount == _children.Count))
                return NodeState.Success;

            return runningCount > 0 ? NodeState.Running : NodeState.Failure;
        }

        private protected NodeState AdvanceChild(BTContext context, int index)
        {
            // A parallel child owns its cancellation; siblings retain their current execution.
            var state = _children[index].Execute(context);
            context?.ResetBranchCancellation();
            return _childStates[index] = state;
        }

        private protected NodeState Complete(NodeState result)
        {
            if (result != NodeState.Running) AbortRunningChildren();
            return result;
        }

        private void AbortRunningChildren()
        {
            for (int i = 0; i < _children.Count; i++)
            {
                if (_childStates[i] == NodeState.Running)
                {
                    _children[i].Abort();
                }
            }
        }

        /// <inheritdoc/>
        public override void Abort()
        {
            AbortRunningChildren();
            base.Abort();
        }

        /// <inheritdoc/>
        public override void Reset()
        {
            base.Reset();
            _childStates.Clear();
        }
    }

    /// <summary>Compatibility for authored trees with queued parallel branches.</summary>
    internal sealed class DeferredParallel : Parallel
    {
        private ParallelBranchQueue queue;
        private bool started;

        internal DeferredParallel(ParallelPolicy successPolicy, ParallelPolicy failurePolicy)
            : base(successPolicy, failurePolicy) { }

        protected override void OnStart(BTContext context)
        {
            base.OnStart(context);
            queue = context.GetParallelBranches();
            started = false;
        }

        protected override NodeState OnExecute(BTContext context)
        {
            if (!started)
            {
                started = true;
                for (int index = 0; index < _children.Count; index++)
                {
                    queue.Register(this, index);
                    AdvanceBranch(context, index);
                }
            }

            return Complete(EvaluateChildren(context));
        }

        internal void AdvanceBranch(BTContext context, int index)
        {
            if (AdvanceChild(context, index) != NodeState.Running) queue.Remove(this, index);
        }

        protected override void OnStop(BTContext context) => queue.Remove(this);

        public override void Abort()
        {
            queue?.Remove(this);
            base.Abort();
        }
    }

    internal sealed class ParallelBranchQueue
    {
        private readonly List<Branch> active = new();
        private ulong frame;
        private int activeAtFrameStart;

        internal void BeginFrame()
        {
            frame++;
            activeAtFrameStart = active.Count;
        }

        internal void Register(DeferredParallel owner, int index) => active.Add(new Branch(owner, index, frame));

        internal void Advance(BTContext context)
        {
            for (int index = 0; index < activeAtFrameStart && index < active.Count; index++)
            {
                var branch = active[index];
                if (branch.CreatedOnFrame == frame) continue;
                // Completion removes a slot. The original traversal advanced past the branch shifted into it.
                branch.Owner.AdvanceBranch(context, branch.Index);
            }
        }

        internal void Remove(DeferredParallel owner, int childIndex)
        {
            for (int index = 0; index < active.Count; index++)
            {
                var branch = active[index];
                if (branch.Owner != owner || branch.Index != childIndex) continue;
                active.RemoveAt(index);
                return;
            }
        }

        internal void Remove(DeferredParallel owner)
        {
            for (int index = active.Count - 1; index >= 0; index--)
                if (active[index].Owner == owner) active.RemoveAt(index);
        }

        internal void Clear() => active.Clear();

        private readonly struct Branch
        {
            internal readonly DeferredParallel Owner;
            internal readonly int Index;
            internal readonly ulong CreatedOnFrame;

            internal Branch(DeferredParallel owner, int index, ulong createdOnFrame)
            {
                Owner = owner;
                Index = index;
                CreatedOnFrame = createdOnFrame;
            }
        }
    }
}
