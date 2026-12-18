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
        private readonly List<Action> _teardowns = new List<Action>();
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
            if (_isDeactivating)
                return false;
            if (!IsActive && _teardowns.Count == 0)
                return false;

            // Invalidate generation FIRST before teardown callbacks execute.
            IsActive = false;
            Generation = unchecked(Generation + 1u);
            if (Generation == 0u) Generation = 1u;

            int count = _teardowns.Count;
            if (count == 0) return true;

            var snapshot = _teardowns.ToArray();
            _teardowns.Clear();

            _isDeactivating = true;
            List<Exception> errors = null;
            try
            {
                for (int i = snapshot.Length - 1; i >= 0; i--)
                {
                    try
                    {
                        snapshot[i]?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        (errors ??= new List<Exception>()).Add(ex);
                    }
                }
            }
            finally
            {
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
            _teardowns.Add(callback);
        }

        public void RegisterTeardown(IDisposable resource)
        {
            if (resource == null) throw new ArgumentNullException(nameof(resource));
            RegisterTeardown(resource.Dispose);
        }
    }
}
