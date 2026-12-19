using System;
using System.Collections.Generic;
using System.Threading;

namespace ZeroEngine.Entity
{
    internal static class EntityHostIdAllocator
    {
        private static int s_nextId;

        internal static uint Allocate()
        {
            while (true)
            {
                uint candidate = unchecked((uint)Interlocked.Increment(ref s_nextId));
                if (candidate != 0u)
                    return candidate;
            }
        }
    }

    /// <summary>
    /// Pure C# authoritative composition root for an entity's component registry,
    /// activation/teardown lifecycle, death/revival pipeline, and lifecycle observer dispatch.
    /// Owns sole write authority over activation, life-epoch, phase, and death state transitions.
    /// </summary>
    public sealed class EntityHost<TComponent, TDeathContext> : IEntityLifecycleHost
        where TComponent : class
    {
        private readonly struct DeathDispatchFrame
        {
            public readonly EntityLifecycleIdentity StartId;
            public readonly bool TriggerEvents;
            public readonly IEntityDeathCallbacks<TDeathContext> Callbacks;

            public DeathDispatchFrame(
                EntityLifecycleIdentity startId,
                bool triggerEvents,
                IEntityDeathCallbacks<TDeathContext> callbacks)
            {
                StartId = startId;
                TriggerEvents = triggerEvents;
                Callbacks = callbacks;
            }
        }

        private readonly EntityComponentRegistry<TComponent> _components = new EntityComponentRegistry<TComponent>();
        private readonly EntityActivationLifecycle _activation = new EntityActivationLifecycle();
        private readonly DeathLifecyclePipeline<TDeathContext> _death = new DeathLifecyclePipeline<TDeathContext>();
        private readonly List<IEntityLifecycleListener> _listeners = new List<IEntityLifecycleListener>();
        private readonly Action<Exception> _onListenerException;

        private readonly Action _beforeTeardownsDelegate;
        private readonly Action<Exception> _safeErrorSink;
        private readonly Func<bool> _logicTickContinueDelegate;
        private readonly Func<bool> _physicsTickContinueDelegate;
        private readonly Action<TDeathContext> _onConfirmedDeathDelegate;
        private readonly Action<TDeathContext> _onPostDeathCleanupDelegate;

        private uint _lifeEpoch;
        private EntityLifecycleIdentity _pendingClosingIdentity;
        private DeathLifecycleOutcome? _lastTerminationOutcome;
        private DeathDispatchFrame _activeDeathFrame;

        private int _listenerDispatchDepth;
        private bool _hasListenerTombstones;
        private int _activationBroadcastDepth;
        private int _lifeResetDepth;

        private bool _isTickingLogic;
        private EntityLifecycleIdentity _logicTickStartId;
        private bool _logicTickStopOnTerminated;

        private bool _isTickingPhysics;
        private EntityLifecycleIdentity _physicsTickStartId;
        private bool _physicsTickStopOnTerminated;

        public EntityHost(Action<Exception> onListenerException = null)
        {
            HostInstanceId = EntityHostIdAllocator.Allocate();
            _onListenerException = onListenerException;

            _beforeTeardownsDelegate = HandleBeforeTeardowns;
            _safeErrorSink = ReportListenerException;
            _logicTickContinueDelegate = ShouldContinueLogicTick;
            _physicsTickContinueDelegate = ShouldContinuePhysicsTick;
            _onConfirmedDeathDelegate = HandlePipelineConfirmedDeath;
            _onPostDeathCleanupDelegate = HandlePipelinePostDeathCleanup;
        }

        public uint HostInstanceId { get; }
        public EntityLifecyclePhase Phase { get; private set; }
        public uint ActivationGeneration => IsActive ? _activation.Generation : 0u;
        public uint LifeEpoch => IsActive ? _lifeEpoch : 0u;
        public EntityLifecycleIdentity CurrentIdentity =>
            IsActive ? new EntityLifecycleIdentity(_activation.Generation, _lifeEpoch) : default;

        public bool IsActive =>
            _activation.IsActive &&
            Phase != EntityLifecyclePhase.Inactive &&
            Phase != EntityLifecyclePhase.Deactivating;

        public bool IsDying => IsActive && Phase == EntityLifecyclePhase.Dying && _death.IsDying;
        public bool HasTerminatedCurrentLife => IsActive && _death.HasTerminatedCurrentLife;
        public bool HasConfirmedDeathInCurrentLife => IsActive && _death.HasConfirmedDeathInCurrentLife;
        public int ConfirmedDeathCountInActivation => IsActive ? _death.ConfirmedDeathCountInActivation : 0;
        public bool IsRecoveryWindowOpen => IsActive && _death.IsRecoveryWindowOpen;
        public bool IsReviveFrozenBlocked => IsActive && _death.IsReviveFrozenBlocked;

        public bool AllowRevive
        {
            get => _death.AllowRevive;
            set => _death.AllowRevive = value;
        }

        public int ComponentCount => _components.Count;
        public IReadOnlyList<TComponent> Components => _components.All;
        public IReadOnlyDictionary<Type, TComponent> ReadOnlyComponents => _components.ByType;
        public int RegisteredTeardownCount => _activation.RegisteredTeardownCount;

        public EntityHostSnapshot CaptureSnapshot()
        {
            return new EntityHostSnapshot(
                HostInstanceId,
                Phase,
                CurrentIdentity,
                HasConfirmedDeathInCurrentLife,
                _lastTerminationOutcome);
        }

        public bool IsCurrentActivation(EntityLifecycleIdentity identity)
        {
            return IsActive &&
                   identity.ActivationGeneration != 0u &&
                   _activation.IsCurrent(identity.ActivationGeneration);
        }

        public bool IsCurrentLife(EntityLifecycleIdentity identity)
        {
            return IsActive &&
                   identity.IsValid &&
                   _activation.IsCurrent(identity.ActivationGeneration) &&
                   _lifeEpoch == identity.LifeEpoch;
        }

        public bool AddLifecycleListener(IEntityLifecycleListener listener)
        {
            if (listener == null) return false;
            if (IndexOfListener(listener) >= 0) return false;
            _listeners.Add(listener);
            return true;
        }

        public bool RemoveLifecycleListener(IEntityLifecycleListener listener)
        {
            if (listener == null) return false;
            int index = IndexOfListener(listener);
            if (index < 0) return false;

            if (_listenerDispatchDepth > 0)
            {
                _listeners[index] = null;
                _hasListenerTombstones = true;
            }
            else
            {
                _listeners.RemoveAt(index);
            }
            return true;
        }

        public void RegisterTeardown(Action callback) => _activation.RegisterTeardown(callback);
        public void RegisterTeardown(IDisposable resource) => _activation.RegisterTeardown(resource);

        public bool TryActivate(out EntityLifecycleIdentity identity)
        {
            if (Phase == EntityLifecyclePhase.Deactivating)
            {
                identity = default;
                return false;
            }

            if (Phase != EntityLifecyclePhase.Inactive)
            {
                if (Phase == EntityLifecyclePhase.Active && IsActive)
                {
                    identity = CurrentIdentity;
                    return true;
                }

                identity = default;
                return false;
            }

            uint gen = _activation.Activate();
            _lifeEpoch = 1u;
            _lastTerminationOutcome = null;
            var createdId = new EntityLifecycleIdentity(gen, 1u);
            _death.ResetForActivation(gen);
            Phase = EntityLifecyclePhase.Active;

            _activationBroadcastDepth++;
            try
            {
                DispatchActivated(createdId);
            }
            finally
            {
                _activationBroadcastDepth--;
            }

            if (Phase == EntityLifecyclePhase.Active && IsCurrentLife(createdId))
            {
                identity = createdId;
                return true;
            }

            identity = default;
            return false;
        }

        public bool TryEnsureActivated(out EntityLifecycleIdentity identity)
        {
            if (Phase == EntityLifecyclePhase.Deactivating)
            {
                identity = default;
                return false;
            }

            if (Phase == EntityLifecyclePhase.Inactive)
                return TryActivate(out identity);

            if (IsActive)
            {
                identity = CurrentIdentity;
                return true;
            }

            identity = default;
            return false;
        }

        public DeathLifecycleOutcome ExecuteDeath(
            TDeathContext context,
            object recoveryTarget,
            bool triggerEvents,
            bool allowRevive,
            IEntityDeathCallbacks<TDeathContext> callbacks)
        {
            if (callbacks == null) throw new ArgumentNullException(nameof(callbacks));

            if (Phase == EntityLifecyclePhase.Inactive || Phase == EntityLifecyclePhase.Deactivating)
                return DeathLifecycleOutcome.SupersededByReactivation;

            if (Phase != EntityLifecyclePhase.Active || !IsActive)
                return DeathLifecycleOutcome.AlreadyDying;

            var startId = CurrentIdentity;
            _death.AllowRevive = allowRevive;
            Phase = EntityLifecyclePhase.Dying;

            var prevFrame = _activeDeathFrame;
            _activeDeathFrame = new DeathDispatchFrame(startId, triggerEvents, callbacks);
            try
            {
                var outcome = _death.ExecuteWithCallbacks(
                    context,
                    recoveryTarget,
                    triggerEvents,
                    callbacks,
                    _onConfirmedDeathDelegate,
                    _onPostDeathCleanupDelegate);

                if ((outcome == DeathLifecycleOutcome.Prevented ||
                     outcome == DeathLifecycleOutcome.RecoveredBeforeDeath ||
                     outcome == DeathLifecycleOutcome.Cancelled) &&
                    Phase == EntityLifecyclePhase.Dying &&
                    IsCurrentLife(startId))
                {
                    Phase = EntityLifecyclePhase.Active;
                    var reason = outcome == DeathLifecycleOutcome.Prevented
                        ? DeathAbortReason.Prevented
                        : outcome == DeathLifecycleOutcome.RecoveredBeforeDeath
                            ? DeathAbortReason.RecoveredBeforeDeath
                            : DeathAbortReason.Cancelled;
                    DispatchDeathAborted(startId, reason);
                }

                return outcome;
            }
            catch
            {
                if (!_death.HasTerminatedCurrentLife &&
                    Phase == EntityLifecyclePhase.Dying &&
                    IsCurrentLife(startId))
                {
                    Phase = EntityLifecyclePhase.Active;
                    DispatchDeathAborted(startId, DeathAbortReason.ExceptionRollback);
                }
                throw;
            }
            finally
            {
                _activeDeathFrame = prevFrame;
            }
        }

        public bool TryResetForNextLife(EntityLifecycleIdentity expectedIdentity, out EntityLifecycleIdentity newIdentity)
        {
            if (IsReviveFrozenBlocked || !AllowRevive)
            {
                newIdentity = default;
                return false;
            }

            return ResetLifeCore(expectedIdentity, out newIdentity);
        }

        public bool TryForceResetLife(EntityLifecycleIdentity expectedIdentity, out EntityLifecycleIdentity newIdentity)
        {
            return ResetLifeCore(expectedIdentity, out newIdentity);
        }

        private bool ResetLifeCore(EntityLifecycleIdentity expectedIdentity, out EntityLifecycleIdentity newIdentity)
        {
            if (!IsActive ||
                !IsCurrentLife(expectedIdentity) ||
                Phase == EntityLifecyclePhase.Dying ||
                _activationBroadcastDepth != 0 ||
                _lifeResetDepth != 0)
            {
                newIdentity = default;
                return false;
            }

            _death.ResetForNextLife();
            uint nextEpoch = unchecked(_lifeEpoch + 1u);
            if (nextEpoch == 0u) nextEpoch = 1u;
            _lifeEpoch = nextEpoch;
            _lastTerminationOutcome = null;
            var createdId = new EntityLifecycleIdentity(_activation.Generation, nextEpoch);
            Phase = EntityLifecyclePhase.Active;

            _lifeResetDepth++;
            try
            {
                DispatchLifeReset(createdId);
            }
            finally
            {
                _lifeResetDepth--;
            }

            if (Phase == EntityLifecyclePhase.Active && IsCurrentLife(createdId))
            {
                newIdentity = createdId;
                return true;
            }

            newIdentity = default;
            return false;
        }

        public bool Deactivate()
        {
            return DeactivateCore(null);
        }

        public bool Deactivate(uint expectedGeneration)
        {
            if (expectedGeneration == 0u)
                return false;
            return DeactivateCore(expectedGeneration);
        }

        private bool DeactivateCore(uint? expectedGeneration)
        {
            if (Phase == EntityLifecyclePhase.Inactive || Phase == EntityLifecyclePhase.Deactivating)
                return false;

            if (expectedGeneration.HasValue && !_activation.IsCurrent(expectedGeneration.Value))
                return false;

            _pendingClosingIdentity = CurrentIdentity;
            Phase = EntityLifecyclePhase.Deactivating;
            try
            {
                return _activation.DeactivateWithHook(expectedGeneration, _beforeTeardownsDelegate, _safeErrorSink);
            }
            finally
            {
                _pendingClosingIdentity = default;
                _lifeEpoch = 0u;
                _lastTerminationOutcome = null;
                Phase = EntityLifecyclePhase.Inactive;
            }
        }

        public DeathRecoveryToken CaptureRecoveryToken(object target) => _death.CaptureRecoveryToken(target);
        public bool CanRestore(DeathRecoveryToken token, object target) => _death.CanRestore(token, target);

        public bool AddComponent(TComponent component) => _components.Add(component);
        public bool RemoveComponent(TComponent component) => _components.Remove(component);
        public bool ContainsComponent<T>() where T : class, TComponent => _components.Contains<T>();
        public T GetComponent<T>() where T : class, TComponent => _components.Get<T>();
        public bool TryGetComponent<T>(out T component) where T : class, TComponent => _components.TryGet(out component);
        public bool TryGetOrResolveComponent<T>(Func<T> resolver, out T component) where T : class, TComponent =>
            _components.TryGetOrResolve(resolver, out component);
        public bool TryGetCapability<TCapability>(out TCapability capability) where TCapability : class =>
            _components.TryGetCapability(out capability);
        public void ForEachComponent(Action<TComponent> action) => _components.ForEach(action);
        public void ClearComponents() => _components.Clear();

        public void TickLogic(Action<TComponent> updateAction, bool stopOnLifeTerminated = false, Func<TComponent, bool> isAliveFilter = null)
        {
            if (updateAction == null) throw new ArgumentNullException(nameof(updateAction));
            if (_isTickingLogic || !IsActive)
                return;
            if (stopOnLifeTerminated && Phase != EntityLifecyclePhase.Active)
                return;

            _logicTickStartId = CurrentIdentity;
            _logicTickStopOnTerminated = stopOnLifeTerminated;
            _isTickingLogic = true;
            try
            {
                _components.UpdateFiltered(updateAction, _logicTickContinueDelegate, isAliveFilter);
            }
            finally
            {
                _isTickingLogic = false;
                _logicTickStartId = default;
            }
        }

        public void TickPhysics(Action<TComponent> updateAction, bool stopOnLifeTerminated = false, Func<TComponent, bool> isAliveFilter = null)
        {
            if (updateAction == null) throw new ArgumentNullException(nameof(updateAction));
            if (_isTickingPhysics || !IsActive)
                return;
            if (stopOnLifeTerminated && Phase != EntityLifecyclePhase.Active)
                return;

            _physicsTickStartId = CurrentIdentity;
            _physicsTickStopOnTerminated = stopOnLifeTerminated;
            _isTickingPhysics = true;
            try
            {
                _components.UpdateFiltered(updateAction, _physicsTickContinueDelegate, isAliveFilter);
            }
            finally
            {
                _isTickingPhysics = false;
                _physicsTickStartId = default;
            }
        }

        public void TickLogic(bool stopOnLifeTerminated = false, Func<TComponent, bool> isAliveFilter = null)
        {
            if (_isTickingLogic || !IsActive)
                return;
            if (stopOnLifeTerminated && Phase != EntityLifecyclePhase.Active)
                return;

            _logicTickStartId = CurrentIdentity;
            _logicTickStopOnTerminated = stopOnLifeTerminated;
            _isTickingLogic = true;
            try
            {
                _components.LogicUpdateFiltered(_logicTickContinueDelegate, isAliveFilter);
            }
            finally
            {
                _isTickingLogic = false;
                _logicTickStartId = default;
            }
        }

        public void TickPhysics(bool stopOnLifeTerminated = false, Func<TComponent, bool> isAliveFilter = null)
        {
            if (_isTickingPhysics || !IsActive)
                return;
            if (stopOnLifeTerminated && Phase != EntityLifecyclePhase.Active)
                return;

            _physicsTickStartId = CurrentIdentity;
            _physicsTickStopOnTerminated = stopOnLifeTerminated;
            _isTickingPhysics = true;
            try
            {
                _components.PhysicUpdateFiltered(_physicsTickContinueDelegate, isAliveFilter);
            }
            finally
            {
                _isTickingPhysics = false;
                _physicsTickStartId = default;
            }
        }

        private bool ShouldContinueLogicTick()
        {
            if (!IsCurrentLife(_logicTickStartId))
                return false;
            return !_logicTickStopOnTerminated || Phase == EntityLifecyclePhase.Active;
        }

        private bool ShouldContinuePhysicsTick()
        {
            if (!IsCurrentLife(_physicsTickStartId))
                return false;
            return !_physicsTickStopOnTerminated || Phase == EntityLifecyclePhase.Active;
        }

        private void HandleBeforeTeardowns()
        {
            _death.ResetForActivation(_activation.Generation);
            DispatchDeactivatingLifo(_pendingClosingIdentity);
        }

        private void HandlePipelineConfirmedDeath(TDeathContext context)
        {
            var frame = _activeDeathFrame;
            if (!IsCurrentLife(frame.StartId))
                return;

            _listenerDispatchDepth++;
            int confirmedUpperBound = _listeners.Count;
            try
            {
                Phase = EntityLifecyclePhase.ConfirmedDead;
                _lastTerminationOutcome = DeathLifecycleOutcome.ConfirmedDeath;

                try
                {
                    frame.Callbacks.OnConfirmedDeathLocal(context, frame.StartId);
                }
                finally
                {
                    for (int i = 0; i < confirmedUpperBound; i++)
                    {
                        if (!IsTerminatedCurrentLife(frame.StartId))
                            break;

                        var listener = _listeners[i];
                        if (listener == null) continue;
                        try
                        {
                            listener.OnEntityConfirmedDeath(frame.StartId);
                        }
                        catch (Exception ex)
                        {
                            ReportListenerException(ex);
                        }
                    }
                }

                if (IsTerminatedCurrentLife(frame.StartId))
                    frame.Callbacks.OnConfirmedDeathGlobal(context, frame.StartId);
            }
            finally
            {
                EndListenerDispatch();
            }
        }

        private void HandlePipelinePostDeathCleanup(TDeathContext context)
        {
            var frame = _activeDeathFrame;
            if (!IsCurrentLife(frame.StartId))
                return;

            if (!frame.TriggerEvents && Phase == EntityLifecyclePhase.Dying)
            {
                Phase = EntityLifecyclePhase.SilentTerminated;
                _lastTerminationOutcome = DeathLifecycleOutcome.ForcedSilentDeath;
            }

            if (!IsTerminatedCurrentLife(frame.StartId))
                return;

            var outcome = frame.TriggerEvents
                ? DeathLifecycleOutcome.ConfirmedDeath
                : DeathLifecycleOutcome.ForcedSilentDeath;

            try
            {
                frame.Callbacks.OnBeforeLifeTerminated(context, frame.StartId, outcome);
            }
            finally
            {
                try
                {
                    if (IsTerminatedCurrentLife(frame.StartId))
                        DispatchLifeTerminated(frame.StartId, outcome);
                }
                finally
                {
                    if (IsTerminatedCurrentLife(frame.StartId))
                        frame.Callbacks.OnPostDeathCleanup(context, frame.StartId, outcome);
                }
            }
        }

        private bool IsTerminatedCurrentLife(EntityLifecycleIdentity identity)
        {
            return IsCurrentLife(identity) &&
                   (Phase == EntityLifecyclePhase.ConfirmedDead || Phase == EntityLifecyclePhase.SilentTerminated);
        }

        private void DispatchActivated(EntityLifecycleIdentity createdId)
        {
            int upperBound = _listeners.Count;
            _listenerDispatchDepth++;
            try
            {
                for (int i = 0; i < upperBound; i++)
                {
                    if (Phase != EntityLifecyclePhase.Active || !IsCurrentLife(createdId))
                        break;

                    var listener = _listeners[i];
                    if (listener == null) continue;
                    try
                    {
                        listener.OnEntityActivated(createdId);
                    }
                    catch (Exception ex)
                    {
                        ReportListenerException(ex);
                    }
                }
            }
            finally
            {
                EndListenerDispatch();
            }
        }

        private void DispatchDeathAborted(EntityLifecycleIdentity identity, DeathAbortReason reason)
        {
            int upperBound = _listeners.Count;
            _listenerDispatchDepth++;
            try
            {
                for (int i = 0; i < upperBound; i++)
                {
                    if (Phase != EntityLifecyclePhase.Active || !IsCurrentLife(identity))
                        break;

                    var listener = _listeners[i];
                    if (listener == null) continue;
                    try
                    {
                        listener.OnEntityDeathAborted(identity, reason);
                    }
                    catch (Exception ex)
                    {
                        ReportListenerException(ex);
                    }
                }
            }
            finally
            {
                EndListenerDispatch();
            }
        }

        private void DispatchLifeReset(EntityLifecycleIdentity newIdentity)
        {
            int upperBound = _listeners.Count;
            _listenerDispatchDepth++;
            try
            {
                for (int i = 0; i < upperBound; i++)
                {
                    if (Phase != EntityLifecyclePhase.Active || !IsCurrentLife(newIdentity))
                        break;

                    var listener = _listeners[i];
                    if (listener == null) continue;
                    try
                    {
                        listener.OnEntityLifeReset(newIdentity);
                    }
                    catch (Exception ex)
                    {
                        ReportListenerException(ex);
                    }
                }
            }
            finally
            {
                EndListenerDispatch();
            }
        }

        private void DispatchLifeTerminated(EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome)
        {
            int upperBound = _listeners.Count;
            _listenerDispatchDepth++;
            try
            {
                for (int i = 0; i < upperBound; i++)
                {
                    if (!IsTerminatedCurrentLife(identity))
                        break;

                    var listener = _listeners[i];
                    if (listener == null) continue;
                    try
                    {
                        listener.OnEntityLifeTerminated(identity, outcome);
                    }
                    catch (Exception ex)
                    {
                        ReportListenerException(ex);
                    }
                }
            }
            finally
            {
                EndListenerDispatch();
            }
        }

        private void DispatchDeactivatingLifo(EntityLifecycleIdentity closingIdentity)
        {
            int upperBound = _listeners.Count;
            _listenerDispatchDepth++;
            try
            {
                for (int i = upperBound - 1; i >= 0; i--)
                {
                    var listener = _listeners[i];
                    if (listener == null) continue;
                    try
                    {
                        listener.OnEntityDeactivating(closingIdentity);
                    }
                    catch (Exception ex)
                    {
                        ReportListenerException(ex);
                    }
                }
            }
            finally
            {
                EndListenerDispatch();
            }
        }

        private int IndexOfListener(IEntityLifecycleListener listener)
        {
            for (int i = 0; i < _listeners.Count; i++)
            {
                if (ReferenceEquals(_listeners[i], listener))
                    return i;
            }
            return -1;
        }

        private void EndListenerDispatch()
        {
            _listenerDispatchDepth--;
            if (_listenerDispatchDepth == 0 && _hasListenerTombstones)
            {
                int write = 0;
                for (int read = 0; read < _listeners.Count; read++)
                {
                    var item = _listeners[read];
                    if (item != null)
                        _listeners[write++] = item;
                }
                if (write < _listeners.Count)
                    _listeners.RemoveRange(write, _listeners.Count - write);
                _hasListenerTombstones = false;
            }
        }

        private void ReportListenerException(Exception ex)
        {
            if (_onListenerException == null)
                return;
            try
            {
                _onListenerException(ex);
            }
            catch
            {
                // Exception sink itself must never break lifecycle isolation.
            }
        }
    }
}
