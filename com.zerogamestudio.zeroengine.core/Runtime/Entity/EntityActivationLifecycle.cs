using System;
using System.Collections.Generic;

namespace ZeroEngine.Entity
{
    /// <summary>
    /// Tracks an entity's activation state and monotonic activation generation.
    /// On deactivation, invalidates the active generation FIRST before invoking registered
    /// teardown callbacks in LIFO order so late callbacks and re-entrant cancellations
    /// observe the invalidated generation deterministically.
    /// </summary>
    public sealed class EntityActivationLifecycle
    {
        private struct TeardownEntry
        {
            public Action Callback;
            public IDisposable Resource;

            public void Invoke()
            {
                if (Callback != null)
                    Callback();
                else
                    Resource?.Dispose();
            }
        }

        private readonly List<TeardownEntry> _teardowns = new List<TeardownEntry>();
        private readonly List<TeardownEntry> _teardownScratch = new List<TeardownEntry>();
        private bool _isDeactivating;

        public bool IsActive { get; private set; }
        public uint Generation { get; private set; }
        public int RegisteredTeardownCount => _teardowns.Count;

        public bool IsCurrent(uint generation) => IsActive && generation != 0u && Generation == generation;

        public uint Activate()
        {
            if (IsActive) return Generation;
            Generation = unchecked(Generation + 1u);
            if (Generation == 0u) Generation = 1u;
            IsActive = true;
            return Generation;
        }

        /// <summary>
        /// Deactivates only if the lifecycle is still active on <paramref name="expectedGeneration"/>.
        /// Prevents stale callbacks from tearing down a newer activation generation.
        /// </summary>
        public bool Deactivate(uint expectedGeneration)
        {
            if (expectedGeneration == 0u || !IsCurrent(expectedGeneration))
                return false;
            return Deactivate();
        }

        /// <summary>
        /// Invalidates the current activation generation immediately, then runs all registered
        /// teardown callbacks in reverse (LIFO) order exactly once. Re-entrant calls during an
        /// active teardown are ignored so stale teardown callbacks cannot destroy a newly activated generation.
        /// </summary>
        public bool Deactivate()
        {
            return DeactivateCore(null, null, null);
        }

        internal bool DeactivateWithHook(uint? expectedGeneration, Action beforeTeardowns, Action<Exception> onError)
        {
            return DeactivateCore(expectedGeneration, beforeTeardowns, onError);
        }

        private bool DeactivateCore(uint? expectedGeneration, Action beforeTeardowns, Action<Exception> onError)
        {
            if (_isDeactivating)
                return false;
            if (expectedGeneration.HasValue && (expectedGeneration.Value == 0u || !IsCurrent(expectedGeneration.Value)))
                return false;
            if (!IsActive && _teardowns.Count == 0)
                return false;

            // Invalidate generation FIRST before teardown callbacks execute.
            IsActive = false;
            Generation = unchecked(Generation + 1u);
            if (Generation == 0u) Generation = 1u;

            int count = _teardowns.Count;
            if (count == 0 && beforeTeardowns == null)
                return true;

            _teardownScratch.Clear();
            if (count > 0)
            {
                for (int i = 0; i < count; i++)
                    _teardownScratch.Add(_teardowns[i]);
                _teardowns.Clear();
            }

            _isDeactivating = true;
            List<Exception> errors = null;
            try
            {
                if (beforeTeardowns != null)
                {
                    try
                    {
                        beforeTeardowns();
                    }
                    catch (Exception ex)
                    {
                        if (onError != null)
                            SafeReportError(onError, ex);
                        else
                            (errors ??= new List<Exception>()).Add(ex);
                    }
                }

                for (int i = _teardownScratch.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        _teardownScratch[i].Invoke();
                    }
                    catch (Exception ex)
                    {
                        if (onError != null)
                            SafeReportError(onError, ex);
                        else
                            (errors ??= new List<Exception>()).Add(ex);
                    }
                }
            }
            finally
            {
                _teardownScratch.Clear();
                _isDeactivating = false;
            }

            if (errors != null)
            {
                if (errors.Count == 1) throw errors[0];
                throw new AggregateException(errors);
            }

            return true;
        }

        /// <summary>
        /// Registers a teardown action bound to the current activation. If the entity is currently
        /// inactive, the callback runs immediately so resources cannot leak.
        /// </summary>
        public void RegisterTeardown(Action callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            if (!IsActive)
            {
                callback();
                return;
            }
            _teardowns.Add(new TeardownEntry { Callback = callback });
        }

        public void RegisterTeardown(IDisposable resource)
        {
            if (resource == null) throw new ArgumentNullException(nameof(resource));
            if (!IsActive)
            {
                resource.Dispose();
                return;
            }
            _teardowns.Add(new TeardownEntry { Resource = resource });
        }

        private static void SafeReportError(Action<Exception> onError, Exception ex)
        {
            try
            {
                onError(ex);
            }
            catch
            {
                // Error sink must never destabilize lifecycle teardown.
            }
        }
    }
}
