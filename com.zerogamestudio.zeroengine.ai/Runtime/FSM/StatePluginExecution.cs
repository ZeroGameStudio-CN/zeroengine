using System;
using System.Collections.Generic;

namespace ZeroEngine.FSM
{
    public enum StateTaskResult { Running, Success, Failure }
    public enum StateExecutionResult { Running, Success, Failure, Cancelled }
    public enum StateCompletionRule { Signal, RequiredTasks, Hold }
    public enum StateTaskEndReason { Completed, Failed, Degraded, StateCompleted, StateFailed, StateCancelled }

    public readonly struct StatePluginStep
    {
        public StatePluginStep(float time, float deltaTime, int phase, bool isReplay = false)
        {
            Time = time;
            DeltaTime = deltaTime;
            Phase = phase;
            IsReplay = isReplay;
        }

        public float Time { get; }
        public float DeltaTime { get; }
        public int Phase { get; }
        public bool IsReplay { get; }
    }

    public interface IStatePlugin
    {
        StateTaskResult Enter(StatePluginExecution execution, in StatePluginStep step);
        StateTaskResult Advance(StatePluginExecution execution, in StatePluginStep step);
        void EndTask(StatePluginExecution execution, StateTaskEndReason reason);
        void Exit(StatePluginExecution execution);
    }

    /// <summary>Immutable configuration for one plugin occurrence. The factory creates activation-local state.</summary>
    public sealed class StatePluginDefinition
    {
        public StatePluginDefinition(string id, Func<IStatePlugin> create, bool required = true,
            bool allowsDegrade = false, IReadOnlyList<string> exclusiveChannels = null)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An instance ID is required.", nameof(id));
            if (required && allowsDegrade) throw new ArgumentException("Required tasks cannot degrade.", nameof(allowsDegrade));
            Id = id;
            Create = create ?? throw new ArgumentNullException(nameof(create));
            Required = required;
            AllowsDegrade = allowsDegrade;
            ExclusiveChannels = exclusiveChannels == null ? Array.Empty<string>() : new List<string>(exclusiveChannels).AsReadOnly();
        }

        public string Id { get; }
        public Func<IStatePlugin> Create { get; }
        public bool Required { get; }
        public bool AllowsDegrade { get; }
        public IReadOnlyList<string> ExclusiveChannels { get; }
    }

    public readonly struct StatePluginFault
    {
        public StatePluginFault(string pluginId, Exception error)
        {
            PluginId = pluginId;
            Error = error;
        }

        public string PluginId { get; }
        public Exception Error { get; }
    }

    /// <summary>
    /// Execute one activation of a composed state. The host processes terminal proposals at its decision boundary
    /// and separately calls Exit when a transition or teardown actually removes the state.
    /// </summary>
    public sealed partial class StatePluginExecution
    {
        private struct Slot
        {
            public StatePluginDefinition Definition;
            public IStatePlugin Plugin;
            public bool TaskEnded;
        }

        private readonly Slot[] _slots;
        private readonly StateCompletionRule _completionRule;
        private int _remainingRequired;
        private int _entered;
        private bool _started;
        private bool _dispatching;
        private bool _exited;
        private StateExecutionResult _proposed;
        private string _proposedReason;
        private List<StatePluginFault> _faults;

        public StatePluginExecution(object owner, long executionId, StateCompletionRule completionRule,
            IReadOnlyList<StatePluginDefinition> definitions)
        {
            if (executionId <= 0) throw new ArgumentOutOfRangeException(nameof(executionId));
            if (definitions == null) throw new ArgumentNullException(nameof(definitions));
            Owner = owner;
            ExecutionId = executionId;
            _completionRule = completionRule;
            _slots = new Slot[definitions.Count];
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var channels = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < definitions.Count; i++)
            {
                var definition = definitions[i];
                if (definition == null || !ids.Add(definition.Id))
                    throw new ArgumentException("Each plugin occurrence requires a unique ID.", nameof(definitions));
                foreach (var channel in definition.ExclusiveChannels)
                    if (string.IsNullOrWhiteSpace(channel) || !channels.Add(channel))
                        throw new ArgumentException($"Invalid or conflicting capability channel '{channel}'.", nameof(definitions));
                _slots[i].Definition = definition;
                if (definition.Required) _remainingRequired++;
            }
            if (completionRule == StateCompletionRule.RequiredTasks && _remainingRequired == 0)
                throw new ArgumentException("A required-task completion rule needs at least one required task.", nameof(definitions));
        }

        public object Owner { get; }
        public long ExecutionId { get; }
        public StateExecutionResult Result { get; private set; }
        public string EndReason { get; private set; }
        public bool HasExited => _exited;
        public bool IsReplaying { get; private set; }
        public IReadOnlyList<StatePluginFault> Faults => (IReadOnlyList<StatePluginFault>)_faults ?? Array.Empty<StatePluginFault>();

        public void Enter(in StatePluginStep step)
        {
            if (_started || _exited) throw new InvalidOperationException("The execution has already started or exited.");
            _started = true;
            IsReplaying = step.IsReplay;
            _dispatching = true;
            try
            {
                for (int i = 0; i < _slots.Length && _proposed < StateExecutionResult.Failure; i++)
                {
                    var definition = _slots[i].Definition;
                    try
                    {
                        _slots[i].Plugin = definition.Create() ?? throw new InvalidOperationException("Plugin factory returned null.");
                        _entered = i + 1;
                        HandleResult(i, _slots[i].Plugin.Enter(this, step));
                    }
                    catch (Exception error)
                    {
                        Fault(i, error);
                        HandleResult(i, StateTaskResult.Failure);
                    }
                }
                ProposeRequiredCompletion();
            }
            finally { _dispatching = false; }
        }

        public void Advance(in StatePluginStep step)
        {
            if (!_started || _exited || Result != StateExecutionResult.Running || _proposed != StateExecutionResult.Running) return;
            EnsureOutsideCallback();
            IsReplaying = step.IsReplay;
            _dispatching = true;
            try
            {
                // A success proposal stays provisional until the other plugins for this step can report.
                for (int i = 0; i < _entered && (_proposed == StateExecutionResult.Running ||
                    _proposed == StateExecutionResult.Success); i++)
                {
                    var plugin = _slots[i].Plugin;
                    if (plugin == null || _slots[i].TaskEnded) continue;
                    try { HandleResult(i, plugin.Advance(this, step)); }
                    catch (Exception error)
                    {
                        Fault(i, error);
                        HandleResult(i, StateTaskResult.Failure);
                    }
                    ProposeRequiredCompletion();
                }
            }
            finally { _dispatching = false; }
        }

        public bool SignalCompletion(long executionId, string reason) =>
            _completionRule == StateCompletionRule.Signal && Propose(executionId, StateExecutionResult.Success, reason);

        public bool Cancel(long executionId, string reason) => Propose(executionId, StateExecutionResult.Cancelled, reason);

        public StateExecutionResult ConfirmTerminal()
        {
            EnsureOutsideCallback();
            if (Result != StateExecutionResult.Running || _proposed == StateExecutionResult.Running) return Result;
            Result = _proposed;
            EndReason = _proposedReason;
            var reason = Result switch
            {
                StateExecutionResult.Success => StateTaskEndReason.StateCompleted,
                StateExecutionResult.Failure => StateTaskEndReason.StateFailed,
                _ => StateTaskEndReason.StateCancelled
            };
            _dispatching = true;
            try
            {
                for (int i = _entered - 1; i >= 0; i--) EndTask(i, reason);
            }
            finally { _dispatching = false; }
            return Result;
        }

        public void Exit(string reason)
        {
            EnsureOutsideCallback();
            if (_exited) return;
            if (_started && Result == StateExecutionResult.Running)
            {
                Cancel(ExecutionId, reason);
                ConfirmTerminal();
            }
            _exited = true;
            _dispatching = true;
            try
            {
                for (int i = _entered - 1; i >= 0; i--)
                {
                    try { _slots[i].Plugin?.Exit(this); }
                    catch (Exception error) { Fault(i, error); }
                }
            }
            finally { _dispatching = false; }
        }

        private void HandleResult(int index, StateTaskResult result)
        {
            if (result == StateTaskResult.Running) return;
            var definition = _slots[index].Definition;
            if (result == StateTaskResult.Success)
            {
                if (definition.Required) _remainingRequired--;
                EndTask(index, StateTaskEndReason.Completed);
                return;
            }
            if (definition.AllowsDegrade)
            {
                EndTask(index, StateTaskEndReason.Degraded);
                return;
            }
            Propose(ExecutionId, StateExecutionResult.Failure, definition.Id);
            EndTask(index, StateTaskEndReason.Failed);
        }

        private void EndTask(int index, StateTaskEndReason reason)
        {
            if (_slots[index].Plugin == null || _slots[index].TaskEnded) return;
            _slots[index].TaskEnded = true;
            try { _slots[index].Plugin.EndTask(this, reason); }
            catch (Exception error) { Fault(index, error); }
        }

        private bool Propose(long id, StateExecutionResult result, string reason)
        {
            if (!_started || _exited || id != ExecutionId || Result != StateExecutionResult.Running || result <= _proposed)
                return false;
            _proposed = result;
            _proposedReason = reason;
            return true;
        }

        private void ProposeRequiredCompletion()
        {
            if (_completionRule == StateCompletionRule.RequiredTasks && _remainingRequired == 0)
                Propose(ExecutionId, StateExecutionResult.Success, null);
        }

        private void Fault(int index, Exception error) =>
            (_faults ??= new List<StatePluginFault>()).Add(new StatePluginFault(_slots[index].Definition.Id, error));

        private void EnsureOutsideCallback()
        {
            if (_dispatching) throw new InvalidOperationException("Resolve or exit at the host decision boundary.");
        }
    }
}
