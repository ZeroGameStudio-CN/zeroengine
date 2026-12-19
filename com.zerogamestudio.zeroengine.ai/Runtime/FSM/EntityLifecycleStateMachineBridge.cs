using System;
using System.Runtime.ExceptionServices;
using ZeroEngine.Entity;

namespace ZeroEngine.FSM
{
    /// <summary>
    /// Bridges an <see cref="IEntityLifecycleHost"/> to a state machine host with deterministic
    /// execution epochs, optional component-enabled gating, late-bind recovery across aborted deaths,
    /// and two-phase life-reset handoff protected by bind/operation epochs.
    /// </summary>
    public sealed class EntityLifecycleStateMachineBridge : IEntityLifecycleListener, IDisposable
    {
        private readonly bool _componentGated;
        private IEntityLifecycleHost _host;
        private bool _bound;
        private bool _componentEnabled;
        private bool _executionLive;
        private bool _disposed;
        private EntityLifecycleIdentity _activeIdentity;
        private uint _executionEpoch;
        private uint _bindEpoch;
        private uint _operationEpoch;
        private uint _lifeResetExitingOp;

        public EntityLifecycleStateMachineBridge(bool componentGated = true)
        {
            _componentGated = componentGated;
        }

        public event Action<EntityLifecycleIdentity> OnExecutionActivated;
        public event Action<EntityLifecycleIdentity> OnExecutionDeactivated;
        public event Action<EntityLifecycleIdentity> OnExecutionLifeResetExiting;
        public event Action<EntityLifecycleIdentity> OnExecutionLifeResetEntered;
        public event Action<EntityLifecycleIdentity, DeathLifecycleOutcome> OnExecutionLifeTerminated;

        public bool IsBound => _bound;
        public bool ComponentGated => _componentGated;
        public bool IsComponentEnabled => _componentEnabled;
        public uint ExecutionEpoch => _executionEpoch;
        public EntityLifecycleIdentity ActiveIdentity => _activeIdentity;

        public bool IsExecutionActive =>
            _bound &&
            (!_componentGated || _componentEnabled) &&
            _executionLive &&
            _host != null &&
            _host.IsActive &&
            _activeIdentity.IsValid &&
            _host.IsCurrentLife(_activeIdentity);

        public void Bind(IEntityLifecycleHost host)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(EntityLifecycleStateMachineBridge));

            if (ReferenceEquals(_host, host) && _bound)
            {
                unchecked { _operationEpoch++; }
                _lifeResetExitingOp = 0u;
                ReevaluateExecutionState();
                return;
            }

            if (_bound || _host != null)
            {
                uint preUnbindBindEpoch = _bindEpoch;
                Unbind();
                // If OnExecutionDeactivated inside Unbind re-entrantly called Dispose(), Bind(other),
                // or another Unbind(), abort so the newer operation retains sole ownership.
                if (_disposed || _bindEpoch != unchecked(preUnbindBindEpoch + 1u))
                    return;
            }

            if (host == null)
            {
                unchecked
                {
                    _bindEpoch++;
                    _operationEpoch++;
                }
                _lifeResetExitingOp = 0u;
                return;
            }

            unchecked
            {
                _bindEpoch++;
                _operationEpoch++;
            }
            _lifeResetExitingOp = 0u;
            _host = host;
            _bound = true;
            host.AddLifecycleListener(this);

            ReevaluateExecutionState();
        }

        public void Unbind()
        {
            unchecked
            {
                _bindEpoch++;
                _operationEpoch++;
            }
            _lifeResetExitingOp = 0u;

            if (!_bound && _host == null)
            {
                _executionLive = false;
                _activeIdentity = default;
                return;
            }

            var oldHost = _host;
            var prevId = _activeIdentity;
            bool wasLive = _executionLive;

            _host = null;
            _bound = false;
            _executionLive = false;
            _activeIdentity = default;

            oldHost?.RemoveLifecycleListener(this);

            if (wasLive)
            {
                BumpExecutionEpoch();
                OnExecutionDeactivated?.Invoke(prevId);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Unbind();
        }

        public void NotifyComponentEnabled()
        {
            _componentEnabled = true;
            ReevaluateExecutionState();
        }

        public void NotifyComponentDisabled()
        {
            _componentEnabled = false;
            ReevaluateExecutionState();
        }

        public void ReevaluateExecutionState()
        {
            if (_lifeResetExitingOp != 0u && _lifeResetExitingOp == _operationEpoch)
                return;

            bool gateOpen = _bound && (!_componentGated || _componentEnabled) && _host != null;
            if (!gateOpen)
            {
                if (_executionLive)
                {
                    var closingId = _activeIdentity;
                    unchecked { _operationEpoch++; }
                    _executionLive = false;
                    _activeIdentity = default;
                    BumpExecutionEpoch();
                    OnExecutionDeactivated?.Invoke(closingId);
                }
                else
                {
                    _activeIdentity = default;
                }
                return;
            }

            var snapshot = _host.CaptureSnapshot();
            if (_executionLive)
            {
                if (_host.IsActive && _activeIdentity.IsValid && _host.IsCurrentLife(_activeIdentity))
                    return;

                // Still live on an earlier LifeEpoch of the SAME ActivationGeneration:
                // Host.DispatchLifeReset will still reach Bridge.OnEntityLifeReset while the new life
                // is Active, or is temporarily Dying and may still abort back to Active (Prevented /
                // RecoveredBeforeDeath / Cancelled / ExceptionRollback). Only once the new life enters
                // a committed terminal/inactive phase (ConfirmedDead / SilentTerminated / Deactivating /
                // Inactive) is DispatchLifeReset permanently aborted and Bridge must revoke stale execution.
                if ((snapshot.Phase == EntityLifecyclePhase.Active || snapshot.Phase == EntityLifecyclePhase.Dying) &&
                    _activeIdentity.IsValid &&
                    snapshot.Identity.IsValid &&
                    _activeIdentity.ActivationGeneration == snapshot.Identity.ActivationGeneration)
                {
                    return;
                }

                var closingId = _activeIdentity;
                uint deactivateOp = unchecked(++_operationEpoch);
                _executionLive = false;
                _activeIdentity = default;
                BumpExecutionEpoch();
                OnExecutionDeactivated?.Invoke(closingId);

                if (_disposed || !_bound || _host == null || (_componentGated && !_componentEnabled) || _operationEpoch != deactivateOp)
                    return;
                if (_lifeResetExitingOp != 0u && _lifeResetExitingOp == _operationEpoch)
                    return;

                snapshot = _host.CaptureSnapshot();
            }

            if (snapshot.Phase == EntityLifecyclePhase.Active && snapshot.Identity.IsValid && _host.IsCurrentLife(snapshot.Identity))
            {
                unchecked { _operationEpoch++; }
                _activeIdentity = snapshot.Identity;
                _executionLive = true;
                BumpExecutionEpoch();
                OnExecutionActivated?.Invoke(snapshot.Identity);
            }
        }

        void IEntityLifecycleListener.OnEntityActivated(EntityLifecycleIdentity identity)
        {
            unchecked { _operationEpoch++; }
            _lifeResetExitingOp = 0u;

            if (!_bound || _host == null || !identity.IsValid || !_host.IsCurrentLife(identity) || _host.Phase != EntityLifecyclePhase.Active)
                return;

            if (_componentGated && !_componentEnabled)
            {
                _executionLive = false;
                _activeIdentity = default;
                return;
            }

            // Already activated on this exact life (e.g., via an earlier listener's aborted death
            // during the same TryActivate broadcast): avoid duplicate OnExecutionActivated / epoch bump.
            if (_executionLive && _activeIdentity == identity)
                return;

            _activeIdentity = identity;
            _executionLive = true;
            BumpExecutionEpoch();
            OnExecutionActivated?.Invoke(identity);
        }

        void IEntityLifecycleListener.OnEntityDeathAborted(EntityLifecycleIdentity identity, DeathAbortReason reason)
        {
            if (_host == null || !identity.IsValid)
                return;

            if (_executionLive && _activeIdentity.IsValid)
            {
                // Already live on this exact life -> no-op.
                if (_activeIdentity == identity && _host.IsCurrentLife(identity))
                    return;

                // Still live on an earlier life epoch of the SAME activation generation while the new life
                // is still Active: a LifeReset broadcast is in flight ahead of Bridge.OnEntityLifeReset;
                // do not preempt its two-phase ResetExiting -> ResetEntered handoff with Deactivated -> Activated.
                if (_host.Phase == EntityLifecyclePhase.Active &&
                    _host.IsCurrentLife(identity) &&
                    _activeIdentity.ActivationGeneration == identity.ActivationGeneration)
                    return;
            }

            ReevaluateExecutionState();
        }

        void IEntityLifecycleListener.OnEntityLifeReset(EntityLifecycleIdentity newIdentity)
        {
            var origHost = _host;
            uint origBind = _bindEpoch;
            uint resetOp = unchecked(++_operationEpoch);
            _lifeResetExitingOp = resetOp;

            // If an earlier callback in the same LifeReset broadcast already transitioned execution
            // onto newIdentity cleanly (e.g., gate opened mid-broadcast), avoid resetting it redundantly.
            if (_executionLive && _activeIdentity == newIdentity && _host != null && _host.IsCurrentLife(newIdentity))
            {
                _lifeResetExitingOp = 0u;
                return;
            }

            var exitingId = _activeIdentity.IsValid ? _activeIdentity : newIdentity;
            _executionLive = false;
            _activeIdentity = default;
            BumpExecutionEpoch();

            Exception exitError = null;
            try
            {
                OnExecutionLifeResetExiting?.Invoke(exitingId);
            }
            catch (Exception ex)
            {
                exitError = ex;
            }
            finally
            {
                if (_lifeResetExitingOp == resetOp)
                    _lifeResetExitingOp = 0u;

                // Only the owning reset operation may write back state; a newer activation (e.g. G3)
                // or rebind during Exit has already superseded this operation and must remain untouched.
                if (ReferenceEquals(_host, origHost) && _bindEpoch == origBind && _operationEpoch == resetOp)
                {
                    if (_bound &&
                        (!_componentGated || _componentEnabled) &&
                        _host != null &&
                        newIdentity.IsValid &&
                        _host.IsCurrentLife(newIdentity) &&
                        _host.Phase == EntityLifecyclePhase.Active)
                    {
                        _activeIdentity = newIdentity;
                        _executionLive = true;
                        BumpExecutionEpoch();
                        try
                        {
                            OnExecutionLifeResetEntered?.Invoke(newIdentity);
                        }
                        catch (Exception enterError)
                        {
                            if (exitError != null)
                                throw new AggregateException(exitError, enterError);
                            throw;
                        }
                    }
                    else
                    {
                        _activeIdentity = default;
                    }
                }
            }

            if (exitError != null)
                ExceptionDispatchInfo.Capture(exitError).Throw();
        }

        void IEntityLifecycleListener.OnEntityConfirmedDeath(EntityLifecycleIdentity identity)
        {
            if (!_bound || _host == null || !identity.IsValid || !_host.IsCurrentLife(identity))
                return;

            // Normal path (_activeIdentity == identity): intentionally keep execution active so state
            // machines (e.g. Player DeathState) can finish death presentation until termination/deactivation.
            // Stale-life path (_executionLive && _activeIdentity != identity): an earlier OnEntityLifeReset
            // listener killed the new life before Bridge received OnEntityLifeReset, aborting DispatchLifeReset.
            // Revoke the superseded old life execution immediately before any later callbacks observe stale state.
            if (_executionLive && _activeIdentity != identity)
                RevokeCurrentExecution();
        }

        void IEntityLifecycleListener.OnEntityLifeTerminated(EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome)
        {
            if (!_bound || _host == null || !identity.IsValid || !_host.IsCurrentLife(identity))
                return;

            // If Bridge still holds execution for a superseded life (e.g., silent death of the new life inside
            // an earlier OnEntityLifeReset listener, which bypasses OnEntityConfirmedDeath and aborts
            // DispatchLifeReset), revoke the stale execution once and do not forward termination for an unentered life.
            if (_executionLive && _activeIdentity != identity)
            {
                RevokeCurrentExecution();
                return;
            }

            if (_componentGated && !_componentEnabled)
                return;

            if (!_executionLive || _activeIdentity != identity)
                return;

            OnExecutionLifeTerminated?.Invoke(identity, outcome);
        }

        void IEntityLifecycleListener.OnEntityDeactivating(EntityLifecycleIdentity closingIdentity)
        {
            unchecked { _operationEpoch++; }
            _lifeResetExitingOp = 0u;

            bool wasLive = _executionLive;
            var prevActiveId = _activeIdentity.IsValid ? _activeIdentity : closingIdentity;
            _executionLive = false;
            _activeIdentity = default;

            if (wasLive)
            {
                BumpExecutionEpoch();
                OnExecutionDeactivated?.Invoke(prevActiveId);
            }
        }

        private void RevokeCurrentExecution()
        {
            if (!_executionLive)
            {
                _activeIdentity = default;
                return;
            }

            var closingId = _activeIdentity;
            unchecked { _operationEpoch++; }
            _lifeResetExitingOp = 0u;
            _executionLive = false;
            _activeIdentity = default;
            BumpExecutionEpoch();
            OnExecutionDeactivated?.Invoke(closingId);
        }

        private void BumpExecutionEpoch()
        {
            uint next = unchecked(_executionEpoch + 1u);
            if (next == 0u) next = 1u;
            _executionEpoch = next;
        }
    }
}
