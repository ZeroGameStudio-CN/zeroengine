using System;

namespace ZeroEngine.Entity
{
    /// <summary>
    /// Authoritative lifecycle phase of an <see cref="EntityHost{TComponent, TDeathContext}"/>.
    /// </summary>
    public enum EntityLifecyclePhase
    {
        Inactive = 0,
        Active = 1,
        Dying = 2,
        ConfirmedDead = 3,
        SilentTerminated = 4,
        Deactivating = 5
    }

    /// <summary>
    /// Reason why a <see cref="EntityLifecyclePhase.Dying"/> execution returned to
    /// <see cref="EntityLifecyclePhase.Active"/> without terminating the current life.
    /// </summary>
    public enum DeathAbortReason
    {
        Prevented = 0,
        RecoveredBeforeDeath = 1,
        ExceptionRollback = 2,
        Cancelled = 3
    }

    /// <summary>
    /// Compact 8-byte value identity for one life within one activation generation of an entity host.
    /// </summary>
    public readonly struct EntityLifecycleIdentity : IEquatable<EntityLifecycleIdentity>
    {
        public EntityLifecycleIdentity(uint activationGeneration, uint lifeEpoch)
        {
            ActivationGeneration = activationGeneration;
            LifeEpoch = lifeEpoch;
        }

        public uint ActivationGeneration { get; }
        public uint LifeEpoch { get; }
        public bool IsValid => ActivationGeneration != 0u && LifeEpoch != 0u;

        public bool Equals(EntityLifecycleIdentity other)
        {
            return ActivationGeneration == other.ActivationGeneration && LifeEpoch == other.LifeEpoch;
        }

        public override bool Equals(object obj) => obj is EntityLifecycleIdentity other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((int)ActivationGeneration * 397) ^ (int)LifeEpoch;
            }
        }

        public static bool operator ==(EntityLifecycleIdentity left, EntityLifecycleIdentity right) => left.Equals(right);
        public static bool operator !=(EntityLifecycleIdentity left, EntityLifecycleIdentity right) => !left.Equals(right);

        public override string ToString() => IsValid ? $"({ActivationGeneration},{LifeEpoch})" : "(Invalid)";
    }

    /// <summary>
    /// Immutable point-in-time snapshot of an <see cref="IEntityLifecycleHost"/>.
    /// </summary>
    public readonly struct EntityHostSnapshot
    {
        public EntityHostSnapshot(
            uint hostInstanceId,
            EntityLifecyclePhase phase,
            EntityLifecycleIdentity identity,
            bool hasConfirmedDeathInCurrentLife,
            DeathLifecycleOutcome? lastTerminationOutcome)
        {
            HostInstanceId = hostInstanceId;
            Phase = phase;
            Identity = identity;
            HasConfirmedDeathInCurrentLife = hasConfirmedDeathInCurrentLife;
            LastTerminationOutcome = lastTerminationOutcome;
        }

        public uint HostInstanceId { get; }
        public EntityLifecyclePhase Phase { get; }
        public EntityLifecycleIdentity Identity { get; }
        public bool HasConfirmedDeathInCurrentLife { get; }
        public DeathLifecycleOutcome? LastTerminationOutcome { get; }
    }

    /// <summary>
    /// Lifecycle observer subscribed to an <see cref="IEntityLifecycleHost"/>.
    /// </summary>
    public interface IEntityLifecycleListener
    {
        void OnEntityActivated(EntityLifecycleIdentity identity);
        void OnEntityDeathAborted(EntityLifecycleIdentity identity, DeathAbortReason reason);
        void OnEntityLifeReset(EntityLifecycleIdentity identity);
        void OnEntityConfirmedDeath(EntityLifecycleIdentity identity);
        void OnEntityLifeTerminated(EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome);
        void OnEntityDeactivating(EntityLifecycleIdentity closingIdentity);
    }

    /// <summary>
    /// Zero-allocation callback surface supplied to <see cref="EntityHost{TComponent, TDeathContext}.ExecuteDeath"/>.
    /// </summary>
    public interface IEntityDeathCallbacks<TContext>
    {
        bool IsExecutionStillValid(TContext context);
        bool TryPreventDeath(TContext context);
        bool CanOpenRecoveryWindow(TContext context);
        void InvokeBeforeDeath(TContext context, DeathRecoveryToken recoveryToken);
        void OnPresentationBeforeConfirmation(TContext context);
        bool IsAliveAfterBeforeDeath(TContext context);
        void OnConfirmedDeathLocal(TContext context, EntityLifecycleIdentity identity);
        void OnConfirmedDeathGlobal(TContext context, EntityLifecycleIdentity identity);
        void OnBeforeLifeTerminated(TContext context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome);
        void OnPostDeathCleanup(TContext context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome);
    }

    /// <summary>
    /// Non-generic read-only and subscription facade for an entity lifecycle host.
    /// </summary>
    public interface IEntityLifecycleHost
    {
        uint HostInstanceId { get; }
        EntityLifecyclePhase Phase { get; }
        EntityLifecycleIdentity CurrentIdentity { get; }
        uint ActivationGeneration { get; }
        uint LifeEpoch { get; }
        bool IsActive { get; }
        bool IsDying { get; }
        bool HasTerminatedCurrentLife { get; }
        bool HasConfirmedDeathInCurrentLife { get; }
        int ConfirmedDeathCountInActivation { get; }
        bool IsRecoveryWindowOpen { get; }
        bool IsReviveFrozenBlocked { get; }

        EntityHostSnapshot CaptureSnapshot();
        bool IsCurrentActivation(EntityLifecycleIdentity identity);
        bool IsCurrentLife(EntityLifecycleIdentity identity);
        bool AddLifecycleListener(IEntityLifecycleListener listener);
        bool RemoveLifecycleListener(IEntityLifecycleListener listener);
        void RegisterTeardown(Action callback);
        void RegisterTeardown(IDisposable resource);
    }
}
