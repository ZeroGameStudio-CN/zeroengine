using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace ZeroEngine.Persistence.Core
{
    /// <summary>
    /// Reentrant in-process gates optionally paired with advisory lock files in the save directory.
    /// Keep a single registry per store. Dispose each lease on its owning thread.
    /// </summary>
    public sealed class IndexedSlotLocks
    {
        private readonly string _filePrefix;
        private readonly object _gatesLock = new object();
        private readonly Dictionary<int, SlotGateState> _slotGates = new Dictionary<int, SlotGateState>();

        public IndexedSlotLocks(string filePrefix)
        {
            if (string.IsNullOrWhiteSpace(filePrefix) || filePrefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                filePrefix.Contains("/") || filePrefix.Contains("\\") || filePrefix.Contains(":"))
                throw new ArgumentException("A filename prefix is required.", nameof(filePrefix));
            _filePrefix = filePrefix;
        }

        internal sealed class SlotGateState
        {
            internal readonly object Gate = new object();
            internal int HoldDepth, OwnerThreadId;
            internal string CanonicalLivePath;
            internal FileStream CrossProcessLockStream;

            internal void ReleaseOne()
            {
                if (HoldDepth > 0) HoldDepth--;
                if (HoldDepth != 0) return;
                try { CrossProcessLockStream?.Dispose(); } catch { }
                CrossProcessLockStream = null; CanonicalLivePath = null; OwnerThreadId = 0;
            }
        }

        public sealed class SlotExclusionScope : IDisposable
        {
            private readonly SlotGateState _state;
            private bool _disposed;

            internal SlotExclusionScope(SlotGateState state, bool hasCrossProcessExclusiveLock, bool busyByOtherProcess)
            { _state = state; HasCrossProcessExclusiveLock = hasCrossProcessExclusiveLock; BusyByOtherProcess = busyByOtherProcess; }

            public bool HasCrossProcessExclusiveLock { get; }
            public bool BusyByOtherProcess { get; }

            public void Dispose()
            {
                if (_disposed) return;
                if (!Monitor.IsEntered(_state.Gate)) throw new SynchronizationLockException("Slot lock disposed by a non-owner thread.");
                _disposed = true;
                try { _state.ReleaseOne(); } finally { Monitor.Exit(_state.Gate); }
            }
        }

        public bool TryAcquireSlotExclusiveLock(int slotIndex, string livePath, bool nonBlocking, out SlotExclusionScope scope) =>
            TryAcquireSlotExclusiveLock(slotIndex, livePath, nonBlocking, acquireCrossProcessFileLock: true, out scope);

        public bool TryAcquireSlotExclusiveLock(int slotIndex, string livePath, bool nonBlocking, bool acquireCrossProcessFileLock, out SlotExclusionScope scope)
        {
            SlotGateState state = GetGateState(slotIndex);
            if (nonBlocking) { if (!Monitor.TryEnter(state.Gate)) { scope = null; return false; } }
            else Monitor.Enter(state.Gate);

            bool hasCrossProcessLock = false, busyByOtherProcess = false;
            try
            {
                state.HoldDepth++;
                state.OwnerThreadId = Thread.CurrentThread.ManagedThreadId;
                if (acquireCrossProcessFileLock)
                {
                    string canonical = NormalizeCanonicalLockTarget(livePath);
                    if (!string.IsNullOrEmpty(canonical))
                    {
                        if (state.CrossProcessLockStream != null)
                            hasCrossProcessLock = HandleBoundFileOps.AreSameCanonicalFile(state.CanonicalLivePath, canonical);
                        else if (TryOpenCrossProcessLock(slotIndex, canonical, out FileStream stream, out busyByOtherProcess))
                        { state.CrossProcessLockStream = stream; state.CanonicalLivePath = canonical; hasCrossProcessLock = true; }
                    }
                }
                scope = new SlotExclusionScope(state, hasCrossProcessLock, busyByOtherProcess);
                return true;
            }
            catch { state.ReleaseOne(); Monitor.Exit(state.Gate); throw; }
        }

        public bool IsCurrentThreadHoldingCrossProcessLock(int slotIndex, string livePath)
        {
            SlotGateState state = GetGateState(slotIndex);
            if (!Monitor.IsEntered(state.Gate) || state.OwnerThreadId != Thread.CurrentThread.ManagedThreadId || state.CrossProcessLockStream == null)
                return false;
            string canonical = NormalizeCanonicalLockTarget(livePath);
            return !string.IsNullOrEmpty(canonical) && HandleBoundFileOps.AreSameCanonicalFile(state.CanonicalLivePath, canonical);
        }

        public object GetSlotGate(int slotIndex) => GetGateState(slotIndex).Gate;

        private static string NormalizeCanonicalLockTarget(string livePath)
        {
            if (string.IsNullOrEmpty(livePath)) return null;
            try { return Path.GetFullPath(livePath); } catch { return null; }
        }

        private bool TryOpenCrossProcessLock(int slotIndex, string canonicalLivePath, out FileStream stream, out bool busyByOtherProcess)
        {
            stream = null; busyByOtherProcess = false;
            try
            {
                string parentDir = Path.GetDirectoryName(canonicalLivePath);
                if (string.IsNullOrEmpty(parentDir)) return false;
                Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(parentDir));
                string lockPath = Path.Combine(parentDir, _filePrefix + slotIndex.ToString(CultureInfo.InvariantCulture) + ".lock");
                stream = new FileStream(VerifiedFileIO.ToFileAccessPath(lockPath), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (IOException ex)
            {
                int hr = ex.HResult & 0xFFFF;
                busyByOtherProcess = hr == 32 || hr == 33 || ex.HResult == 11 || ex.HResult == 35 || ex.HResult == 13;
                return false;
            }
            catch { return false; }
        }

        private SlotGateState GetGateState(int slotIndex)
        {
            lock (_gatesLock)
            {
                if (!_slotGates.TryGetValue(slotIndex, out SlotGateState state))
                    _slotGates[slotIndex] = state = new SlotGateState();
                return state;
            }
        }
    }
}
