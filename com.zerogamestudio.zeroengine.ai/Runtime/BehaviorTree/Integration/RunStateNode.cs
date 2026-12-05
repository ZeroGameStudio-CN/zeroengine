using System;
using ZeroEngine.FSM;

namespace ZeroEngine.BehaviorTree.Integration
{
    /// <summary>Request a state on the existing actor, then follow that exact request's authoritative execution.</summary>
    public sealed class RunStateNode<TStateId> : BTLeaf
    {
        private readonly IStateRequestEndpoint<TStateId> _endpoint;
        private readonly TStateId _target;
        private StateRequestHandle _request;
        private StateRequestObservation _submission;
        private bool _useSubmission;
        private long _executionId;

        public RunStateNode(TStateId target, IStateRequestEndpoint<TStateId> endpoint)
        {
            _target = target;
            _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
            Name = "Run State";
        }

        public StateRequestObservation LastObservation { get; private set; }

        protected override void OnStart(BTContext context)
        {
            _submission = _endpoint.Submit(_target, this);
            _request = _submission.Request;
            _executionId = 0;
            _useSubmission = true;
        }

        protected override NodeState OnExecute(BTContext context)
        {
            var receipt = _useSubmission ? _submission : _endpoint.Observe(_request);
            _useSubmission = false;
            if (!receipt.Request.Equals(_request)) return NodeState.Running;
            if (_executionId > 0 &&
                (receipt.ExecutionId != _executionId || receipt.Status == StateRequestStatus.Waiting))
                return NodeState.Running;
            LastObservation = receipt;
            switch (receipt.Status)
            {
                case StateRequestStatus.Waiting:
                    return _request.IsValid ? NodeState.Running : NodeState.Failure;
                case StateRequestStatus.Entered:
                    if (!_request.IsValid || receipt.ExecutionId <= 0) return NodeState.Failure;
                    _executionId = receipt.ExecutionId;
                    return NodeState.Running;
                case StateRequestStatus.Succeeded:
                    return _request.IsValid && receipt.ExecutionId > 0 ? NodeState.Success : NodeState.Failure;
                case StateRequestStatus.Cancelled:
                    if (!_request.IsValid) return NodeState.Failure;
                    _request = default;
                    if (context != null) context.CancelBranch();
                    else
                    {
                        CurrentState = NodeState.Running;
                        Abort();
                    }
                    return NodeState.Running;
                default:
                    return NodeState.Failure;
            }
        }

        protected override void OnStop(BTContext context) => _request = default;

        protected override void OnAbort()
        {
            var request = _request;
            _request = default;
            if (request.IsValid) _endpoint.Cancel(request, this);
        }

        public override void Reset()
        {
            Abort();
            base.Reset();
            _request = default;
            LastObservation = default;
        }
    }
}
