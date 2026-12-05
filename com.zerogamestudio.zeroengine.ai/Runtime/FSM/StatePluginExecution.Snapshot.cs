using System;

namespace ZeroEngine.FSM
{
    public interface IStatePluginSnapshot : IStatePlugin
    {
        /// <summary>Capture an owned, immutable representation of this execution's local progress.</summary>
        object CaptureProgress();
        /// <summary>Restore local progress without calling Enter or re-emitting gameplay effects.</summary>
        void RestoreProgress(StatePluginExecution execution, object progress);
    }

    public sealed partial class StatePluginExecution
    {
        /// <summary>An in-memory copy for one owning simulation and activation.</summary>
        public sealed class Snapshot
        {
            internal readonly object Owner;
            internal readonly long ExecutionId;
            internal readonly StateCompletionRule Completion;
            internal readonly SavedSlot[] Slots;
            internal readonly int Entered;
            internal readonly int RemainingRequired;
            internal readonly StateExecutionResult Current;
            internal readonly StateExecutionResult Proposed;
            internal readonly string CurrentReason;
            internal readonly string ProposedReason;

            internal Snapshot(StatePluginExecution source, SavedSlot[] slots)
            {
                Owner = source.Owner;
                ExecutionId = source.ExecutionId;
                Completion = source._completionRule;
                Slots = slots;
                Entered = source._entered;
                RemainingRequired = source._remainingRequired;
                Current = source.Result;
                Proposed = source._proposed;
                CurrentReason = source.EndReason;
                ProposedReason = source._proposedReason;
            }
        }

        internal readonly struct SavedSlot
        {
            public SavedSlot(StatePluginDefinition definition, Type pluginType, object progress, bool taskEnded)
            {
                Definition = definition;
                PluginType = pluginType;
                Progress = progress;
                TaskEnded = taskEnded;
            }

            public StatePluginDefinition Definition { get; }
            public Type PluginType { get; }
            public object Progress { get; }
            public bool TaskEnded { get; }
        }

        public Snapshot CaptureSnapshot()
        {
            EnsureOutsideCallback();
            if (!_started || _exited) throw new InvalidOperationException("Only an entered state can be captured.");
            var saved = new SavedSlot[_slots.Length];
            _dispatching = true;
            try
            {
                for (int i = 0; i < _slots.Length; i++)
                {
                    var slot = _slots[i];
                    object progress = null;
                    if (slot.Plugin != null)
                    {
                        if (slot.Plugin is not IStatePluginSnapshot snapshot)
                            throw new InvalidOperationException($"Plugin '{slot.Definition.Id}' cannot restore its progress.");
                        progress = snapshot.CaptureProgress();
                    }
                    saved[i] = new SavedSlot(slot.Definition, slot.Plugin?.GetType(), progress, slot.TaskEnded);
                }
                return new Snapshot(this, saved);
            }
            finally { _dispatching = false; }
        }

        /// <summary>Prepare a new runtime instance for correction. Existing execution stays intact on failure.</summary>
        public static StatePluginExecution RestoreSnapshot(Snapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var definitions = new StatePluginDefinition[snapshot.Slots.Length];
            for (int i = 0; i < definitions.Length; i++) definitions[i] = snapshot.Slots[i].Definition;
            var run = new StatePluginExecution(snapshot.Owner, snapshot.ExecutionId, snapshot.Completion, definitions)
            {
                Result = snapshot.Current,
                EndReason = snapshot.CurrentReason,
                _proposed = snapshot.Proposed,
                _proposedReason = snapshot.ProposedReason,
                _entered = snapshot.Entered,
                _remainingRequired = snapshot.RemainingRequired,
                _dispatching = true,
                IsReplaying = true
            };
            for (int i = 0; i < snapshot.Entered; i++)
            {
                var slot = snapshot.Slots[i];
                if (slot.PluginType == null) continue;
                if (slot.Definition.Create() is not IStatePluginSnapshot plugin || plugin.GetType() != slot.PluginType)
                    throw new InvalidOperationException($"Plugin '{slot.Definition.Id}' changed since the snapshot.");
                plugin.RestoreProgress(run, slot.Progress);
                run._slots[i].Plugin = plugin;
                run._slots[i].TaskEnded = slot.TaskEnded;
            }
            run._started = true;
            run._dispatching = false;
            return run;
        }
    }
}
