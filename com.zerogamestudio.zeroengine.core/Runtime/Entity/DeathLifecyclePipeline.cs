using System;

namespace ZeroEngine.Entity
{
    /// <summary>
    /// Outcome of a single execution of <see cref="DeathLifecyclePipeline{TContext}"/>.
    /// </summary>
    public enum DeathLifecycleOutcome
    {
        AlreadyDying = 0,
        Prevented = 1,
        RecoveredBeforeDeath = 2,
        ConfirmedDeath = 3,
        ForcedSilentDeath = 4,
        SupersededByReactivation = 5,
        Cancelled = 6
    }

    /// <summary>
    /// Scoped synchronous recovery capability issued only during a revivable entity's
    /// pre-death window and permanently invalidated upon exiting that window.
    /// </summary>
    public sealed class DeathRecoveryToken
    {
        private readonly object _ownerPipeline;
        private readonly object _target;
        private readonly uint _recoveryEpoch;
        private readonly Func<DeathRecoveryToken, uint, bool> _isActiveCheck;
        private bool _invalidated;

        internal DeathRecoveryToken(
            object ownerPipeline,
            object target,
            uint recoveryEpoch,
            Func<DeathRecoveryToken, uint, bool> isActiveCheck)
        {
            _ownerPipeline = ownerPipeline;
            _target = target;
            _recoveryEpoch = recoveryEpoch;
            _isActiveCheck = isActiveCheck;
        }

        public bool IsValid => !_invalidated && _isActiveCheck != null && _isActiveCheck(this, _recoveryEpoch);

        internal bool BelongsTo(object pipeline) => ReferenceEquals(_ownerPipeline, pipeline);

        public bool CanRestore(object target)
        {
            return IsValid && target != null && ReferenceEquals(_target, target);
        }

        internal void Invalidate()
        {
            _invalidated = true;
        }
    }

    /// <summary>
    /// Reusable, re-entry-guarded entity death/revival state machine:
    /// 1. Re-entry guard (<see cref="IsDying"/>, <see cref="HasTerminatedCurrentLife"/>, and life-scoped execution guard)
    /// 2. Hard death prevention (<c>tryPreventDeath</c>) — gated by the execution's frozen <see cref="AllowRevive"/>
    /// 3. Synchronous pre-death window (<c>invokeBeforeDeath</c>) with scoped <see cref="DeathRecoveryToken"/>
    ///    issued only when <c>triggerDeathEvents</c> and frozen <see cref="AllowRevive"/> are true
    /// 4. Revival check — aborts death only when frozen <see cref="AllowRevive"/> is true and target recovered
    /// 5. Single-shot life termination (confirmed or silent) + guaranteed post-death cleanup for the same life.
    /// </summary>
    public sealed class DeathLifecyclePipeline<TContext>
    {
        private readonly Func<DeathRecoveryToken, uint, bool> _tokenCheckDelegate;
        private bool _allowRevive = true;
        private bool _hasActivationGeneration;
        private bool _hasExecutingLife;
        private uint _executingLifeEpoch;
        private bool _frozenDisallowReviveInFlight;
        private bool _mayRecoverBeforeDeath;
        private uint _activationEpoch;
        private uint _lifeEpoch;
        private uint _recoveryEpoch;
        private object _activeRecoveryTarget;
        private DeathRecoveryToken _currentRecoveryToken;

        public DeathLifecyclePipeline()
        {
            _tokenCheckDelegate = IsRecoveryTokenActive;
        }

        public bool IsDying { get; private set; }
        public bool HasTerminatedCurrentLife { get; private set; }
        public bool HasConfirmedDeathInCurrentLife { get; private set; }
        public int ConfirmedDeathCountInActivation { get; private set; }
        public bool HasConfirmedDeathInCurrentActivation => ConfirmedDeathCountInActivation > 0;
        public uint ActivationGeneration { get; private set; }

        /// <summary>
        /// True while an in-flight death execution for the current life has frozen
        /// <see cref="AllowRevive"/> as <c>false</c> prior to confirmation, preventing
        /// callbacks from toggling <see cref="AllowRevive"/> and calling revive mid-death.
        /// </summary>
        public bool IsReviveFrozenBlocked =>
            _hasExecutingLife && _frozenDisallowReviveInFlight && _executingLifeEpoch == _lifeEpoch;

        /// <summary>
        /// Controls whether hard death prevention and pre-death recovery/revival are permitted.
        /// Frozen at the start of each <see cref="Execute"/> call so callbacks cannot relax it mid-death.
        /// </summary>
        public bool AllowRevive
        {
            get => _allowRevive;
            set => _allowRevive = value;
        }

        public bool IsRecoveryWindowOpen =>
            _mayRecoverBeforeDeath && _currentRecoveryToken != null && _currentRecoveryToken.IsValid;

        /// <summary>
        /// Resets all activation-scoped death state for a new entity activation.
        /// When a non-zero <paramref name="activationGeneration"/> equals the already-active generation,
        /// the call is idempotent and does not clear death confirmation state.
        /// Passing <c>0u</c> always begins a new activation epoch for callers without an external generation counter.
        /// </summary>
        public void ResetForActivation(uint activationGeneration = 0u)
        {
            if (activationGeneration != 0u && _hasActivationGeneration && ActivationGeneration == activationGeneration)
                return;

            ActivationGeneration = activationGeneration;
            _hasActivationGeneration = activationGeneration != 0u;
            unchecked
            {
                _activationEpoch++;
                _lifeEpoch++;
            }
            IsDying = false;
            HasTerminatedCurrentLife = false;
            HasConfirmedDeathInCurrentLife = false;
            ConfirmedDeathCountInActivation = 0;
            CloseRecoveryWindow();
        }

        /// <summary>
        /// Begins a new life within the same activation (e.g., after an explicit revival or room transition reset).
        /// Clears <see cref="IsDying"/>, <see cref="HasTerminatedCurrentLife"/>, and
        /// <see cref="HasConfirmedDeathInCurrentLife"/> while preserving <see cref="ConfirmedDeathCountInActivation"/>.
        /// </summary>
        public void ResetForNextLife()
        {
            unchecked { _lifeEpoch++; }
            IsDying = false;
            HasTerminatedCurrentLife = false;
            HasConfirmedDeathInCurrentLife = false;
            CloseRecoveryWindow();
        }

        /// <summary>
        /// Clears only the transient <see cref="IsDying"/> flag and closes any open recovery window
        /// without starting a new life or clearing <see cref="HasTerminatedCurrentLife"/>.
        /// Use <see cref="ResetForNextLife"/> when an entity genuinely resumes a new life.
        /// </summary>
        public void ResetDyingState()
        {
            IsDying = false;
            CloseRecoveryWindow();
        }

        public DeathRecoveryToken CaptureRecoveryToken(object target)
        {
            if (!_mayRecoverBeforeDeath || target == null || !ReferenceEquals(_activeRecoveryTarget, target))
                return null;

            return _currentRecoveryToken;
        }

        public bool CanRestore(DeathRecoveryToken token, object target)
        {
            return token != null &&
                   token.BelongsTo(this) &&
                   ReferenceEquals(_currentRecoveryToken, token) &&
                   token.CanRestore(target);
        }

        public DeathLifecycleOutcome Execute(
            TContext context,
            object recoveryTarget,
            bool triggerDeathEvents,
            Func<TContext, bool> tryPreventDeath = null,
            Action<TContext, DeathRecoveryToken> invokeBeforeDeath = null,
            Func<TContext, bool> isAliveAfterBeforeDeath = null,
            Action<TContext> onPresentationBeforeConfirmation = null,
            Action<TContext> onConfirmedDeath = null,
            Action<TContext> onPostDeathCleanup = null,
            Func<TContext, bool> canOpenRecoveryWindow = null)
        {
            return ExecuteCore(
                context,
                recoveryTarget,
                triggerDeathEvents,
                tryPreventDeath,
                invokeBeforeDeath,
                isAliveAfterBeforeDeath,
                onPresentationBeforeConfirmation,
                onConfirmedDeath,
                onPostDeathCleanup,
                canOpenRecoveryWindow,
                null,
                null);
        }

        public DeathLifecycleOutcome Execute(
            TContext context,
            object recoveryTarget,
            bool triggerDeathEvents,
            Func<TContext, bool> tryPreventDeath,
            Action<TContext, DeathRecoveryToken> invokeBeforeDeath,
            Func<TContext, bool> isAliveAfterBeforeDeath,
            Action<TContext> onPresentationBeforeConfirmation,
            Action<TContext> onConfirmedDeath,
            Action<TContext> onPostDeathCleanup,
            Func<TContext, bool> canOpenRecoveryWindow,
            Func<TContext, bool> isExecutionValid)
        {
            return ExecuteCore(
                context,
                recoveryTarget,
                triggerDeathEvents,
                tryPreventDeath,
                invokeBeforeDeath,
                isAliveAfterBeforeDeath,
                onPresentationBeforeConfirmation,
                onConfirmedDeath,
                onPostDeathCleanup,
                canOpenRecoveryWindow,
                isExecutionValid,
                null);
        }

        internal DeathLifecycleOutcome ExecuteWithCallbacks(
            TContext context,
            object recoveryTarget,
            bool triggerDeathEvents,
            IEntityDeathCallbacks<TContext> callbacks,
            Action<TContext> onConfirmedDeath,
            Action<TContext> onPostDeathCleanup)
        {
            return ExecuteCore(
                context,
                recoveryTarget,
                triggerDeathEvents,
                null,
                null,
                null,
                null,
                onConfirmedDeath,
                onPostDeathCleanup,
                null,
                null,
                callbacks);
        }

        private DeathLifecycleOutcome ExecuteCore(
            TContext context,
            object recoveryTarget,
            bool triggerDeathEvents,
            Func<TContext, bool> tryPreventDeath,
            Action<TContext, DeathRecoveryToken> invokeBeforeDeath,
            Func<TContext, bool> isAliveAfterBeforeDeath,
            Action<TContext> onPresentationBeforeConfirmation,
            Action<TContext> onConfirmedDeath,
            Action<TContext> onPostDeathCleanup,
            Func<TContext, bool> canOpenRecoveryWindow,
            Func<TContext, bool> isExecutionValid,
            IEntityDeathCallbacks<TContext> callbacks)
        {
            if (IsDying || HasTerminatedCurrentLife || (_hasExecutingLife && _executingLifeEpoch == _lifeEpoch))
                return DeathLifecycleOutcome.AlreadyDying;

            uint startActivationEpoch = _activationEpoch;
            uint startLifeEpoch = _lifeEpoch;
            bool effectiveAllowRevive = _allowRevive;

            bool prevHasExecuting = _hasExecutingLife;
            uint prevExecutingLifeEpoch = _executingLifeEpoch;
            bool prevFrozenDisallow = _frozenDisallowReviveInFlight;

            IsDying = true;
            _hasExecutingLife = true;
            _executingLifeEpoch = startLifeEpoch;
            _frozenDisallowReviveInFlight = !effectiveAllowRevive;
            bool lifeTerminated = false;

            try
            {
                if (!TryValidateExecution(context, startActivationEpoch, startLifeEpoch, isExecutionValid, callbacks, out var abortOutcome))
                    return abortOutcome;

                if (triggerDeathEvents && effectiveAllowRevive && (callbacks != null || tryPreventDeath != null))
                {
                    bool prevented = callbacks != null ? callbacks.TryPreventDeath(context) : tryPreventDeath(context);
                    if (!TryValidateExecution(context, startActivationEpoch, startLifeEpoch, isExecutionValid, callbacks, out abortOutcome))
                        return abortOutcome;
                    if (prevented)
                    {
                        IsDying = false;
                        return DeathLifecycleOutcome.Prevented;
                    }
                }

                if (callbacks != null || invokeBeforeDeath != null)
                {
                    bool canRecover = false;
                    if (triggerDeathEvents && effectiveAllowRevive)
                    {
                        if (callbacks != null)
                        {
                            canRecover = callbacks.CanOpenRecoveryWindow(context);
                            if (!TryValidateExecution(context, startActivationEpoch, startLifeEpoch, isExecutionValid, callbacks, out abortOutcome))
                                return abortOutcome;
                        }
                        else if (canOpenRecoveryWindow != null)
                        {
                            canRecover = canOpenRecoveryWindow(context);
                            if (!TryValidateExecution(context, startActivationEpoch, startLifeEpoch, isExecutionValid, callbacks, out abortOutcome))
                                return abortOutcome;
                        }
                        else
                        {
                            canRecover = true;
                        }
                    }

                    DeathRecoveryToken token = null;
                    if (canRecover && recoveryTarget != null)
                    {
                        unchecked { _recoveryEpoch++; }
                        uint capturedEpoch = _recoveryEpoch;
                        _mayRecoverBeforeDeath = true;
                        _activeRecoveryTarget = recoveryTarget;
                        token = new DeathRecoveryToken(
                            this,
                            recoveryTarget,
                            capturedEpoch,
                            _tokenCheckDelegate);
                        _currentRecoveryToken = token;
                    }

                    try
                    {
                        if (callbacks != null)
                            callbacks.InvokeBeforeDeath(context, token);
                        else
                            invokeBeforeDeath(context, token);
                    }
                    finally
                    {
                        CloseRecoveryWindow();
                    }

                    if (!TryValidateExecution(context, startActivationEpoch, startLifeEpoch, isExecutionValid, callbacks, out abortOutcome))
                        return abortOutcome;
                }

                if (callbacks != null)
                {
                    callbacks.OnPresentationBeforeConfirmation(context);
                    if (!TryValidateExecution(context, startActivationEpoch, startLifeEpoch, isExecutionValid, callbacks, out abortOutcome))
                        return abortOutcome;
                }
                else if (onPresentationBeforeConfirmation != null)
                {
                    onPresentationBeforeConfirmation(context);
                    if (!TryValidateExecution(context, startActivationEpoch, startLifeEpoch, isExecutionValid, callbacks, out abortOutcome))
                        return abortOutcome;
                }

                if (triggerDeathEvents)
                {
                    if (effectiveAllowRevive && (callbacks != null || isAliveAfterBeforeDeath != null))
                    {
                        bool alive = callbacks != null ? callbacks.IsAliveAfterBeforeDeath(context) : isAliveAfterBeforeDeath(context);
                        if (!TryValidateExecution(context, startActivationEpoch, startLifeEpoch, isExecutionValid, callbacks, out abortOutcome))
                            return abortOutcome;
                        if (alive)
                        {
                            IsDying = false;
                            return DeathLifecycleOutcome.RecoveredBeforeDeath;
                        }
                    }

                    // No external calls between the last epoch/validity check above and committing terminal state.
                    lifeTerminated = true;
                    HasTerminatedCurrentLife = true;
                    HasConfirmedDeathInCurrentLife = true;
                    ConfirmedDeathCountInActivation++;

                    try
                    {
                        onConfirmedDeath?.Invoke(context);
                    }
                    finally
                    {
                        if (_activationEpoch == startActivationEpoch && _lifeEpoch == startLifeEpoch)
                            onPostDeathCleanup?.Invoke(context);
                    }

                    // Once confirmed death has been dispatched, always report ConfirmedDeath even if a subscriber
                    // synchronously revived/started a new life inside onConfirmedDeath.
                    return DeathLifecycleOutcome.ConfirmedDeath;
                }

                // No external calls between the last epoch/validity check above and committing silent terminal state.
                lifeTerminated = true;
                HasTerminatedCurrentLife = true;
                onPostDeathCleanup?.Invoke(context);
                return DeathLifecycleOutcome.ForcedSilentDeath;
            }
            catch
            {
                CloseRecoveryWindow();
                if (!lifeTerminated && _activationEpoch == startActivationEpoch && _lifeEpoch == startLifeEpoch)
                    IsDying = false;
                throw;
            }
            finally
            {
                _hasExecutingLife = prevHasExecuting;
                _executingLifeEpoch = prevExecutingLifeEpoch;
                _frozenDisallowReviveInFlight = prevFrozenDisallow;
            }
        }

        private bool TryValidateExecution(
            TContext context,
            uint startActivationEpoch,
            uint startLifeEpoch,
            Func<TContext, bool> isExecutionValid,
            IEntityDeathCallbacks<TContext> callbacks,
            out DeathLifecycleOutcome abortOutcome)
        {
            if (_activationEpoch != startActivationEpoch || _lifeEpoch != startLifeEpoch)
            {
                abortOutcome = DeathLifecycleOutcome.SupersededByReactivation;
                return false;
            }

            bool valid = true;
            if (callbacks != null)
                valid = callbacks.IsExecutionStillValid(context);
            else if (isExecutionValid != null)
                valid = isExecutionValid(context);

            // Re-verify epochs immediately after invoking the external predicate so reactivation inside
            // the predicate always supersedes cleanly and never touches the new generation's IsDying.
            if (_activationEpoch != startActivationEpoch || _lifeEpoch != startLifeEpoch)
            {
                abortOutcome = DeathLifecycleOutcome.SupersededByReactivation;
                return false;
            }

            if (!valid)
            {
                CloseRecoveryWindow();
                IsDying = false;
                abortOutcome = DeathLifecycleOutcome.Cancelled;
                return false;
            }

            abortOutcome = default;
            return true;
        }

        private bool IsRecoveryTokenActive(DeathRecoveryToken candidate, uint epoch)
        {
            return _mayRecoverBeforeDeath &&
                   epoch == _recoveryEpoch &&
                   ReferenceEquals(_currentRecoveryToken, candidate);
        }

        private void CloseRecoveryWindow()
        {
            _mayRecoverBeforeDeath = false;
            _activeRecoveryTarget = null;
            if (_currentRecoveryToken != null)
            {
                _currentRecoveryToken.Invalidate();
                _currentRecoveryToken = null;
            }
            unchecked { _recoveryEpoch++; }
        }
    }
}
