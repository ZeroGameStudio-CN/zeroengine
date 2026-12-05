using System;
using System.Collections.Generic;

namespace ZeroEngine.FSM
{
    /// <summary>Keep authoritative terminal receipts once per registered execution, including across prediction replays.</summary>
    public sealed class StateTerminalLedger
    {
        private struct Entry
        {
            public long Id;
            public StateExecutionResult Result;
        }

        private readonly Entry[] _entries;
        private readonly Dictionary<long, int> _slotByExecution;
        private int _nextSlot;
        private int _activation;
        private long _latest;
        private bool _hasActivation;

        public StateTerminalLedger(int capacity)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _entries = new Entry[capacity];
            _slotByExecution = new Dictionary<long, int>(capacity);
        }

        /// <summary>Open a new activation. The host supplies a generation that has not been reused.</summary>
        public void BeginActivation(int generation)
        {
            if (_hasActivation && generation <= _activation)
                throw new InvalidOperationException("Activation generations must advance.");
            _activation = generation;
            _hasActivation = true;
            _latest = 0;
            _nextSlot = 0;
            _slotByExecution.Clear();
            Array.Clear(_entries, 0, _entries.Length);
        }

        public bool RegisterEntry(int activation, long executionId)
        {
            if (!_hasActivation || activation != _activation || executionId <= _latest) return false;
            for (int offset = 0; offset < _entries.Length; offset++)
            {
                int index = (_nextSlot + offset) % _entries.Length;
                ref Entry entry = ref _entries[index];
                if (entry.Id != 0 && entry.Result == StateExecutionResult.Running) continue;

                if (entry.Id != 0) _slotByExecution.Remove(entry.Id);
                entry = new Entry { Id = executionId };
                _slotByExecution.Add(executionId, index);
                _nextSlot = (index + 1) % _entries.Length;
                _latest = executionId;
                return true;
            }
            return false;
        }

        public bool TryConfirm(int activation, long executionId, StateExecutionResult result)
        {
            if (!_hasActivation || activation != _activation || executionId <= 0 ||
                result < StateExecutionResult.Success || result > StateExecutionResult.Cancelled) return false;
            if (!_slotByExecution.TryGetValue(executionId, out int index)) return false;
            ref Entry entry = ref _entries[index];
            if (entry.Result != StateExecutionResult.Running) return false;
            entry.Result = result;
            return true;
        }

        public bool TryGetResult(int activation, long executionId, out StateExecutionResult result)
        {
            result = StateExecutionResult.Running;
            if (!_hasActivation || activation != _activation || executionId <= 0) return false;
            if (!_slotByExecution.TryGetValue(executionId, out int index)) return false;
            result = _entries[index].Result;
            return true;
        }
    }
}
