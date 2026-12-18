namespace ZeroEngine.BuffSystem.Runtime
{
    /// <summary>
    /// Declares how a Buff behaves across cycle boundaries, snapshot restores, and source removal.
    /// </summary>
    public enum BuffLifecycleMode
    {
        /// <summary>
        /// Ordinary cycle-scoped Buff: cleared on <see cref="BuffBoundary.NewCycle"/> and
        /// <see cref="BuffBoundary.HardReset"/>, and restored normally on <see cref="BuffBoundary.Restore"/>.
        /// </summary>
        Default = 0,

        /// <summary>
        /// Bound strictly to live grant owners (e.g. equipped class, weapon, or talent passive):
        /// survives <see cref="BuffBoundary.NewCycle"/> and <see cref="BuffBoundary.Restore"/> in place,
        /// is not serialized as an ordinary cycle Buff, and is revoked only when its owning lease(s)
        /// are released or on <see cref="BuffBoundary.HardReset"/>.
        /// </summary>
        SourcePersistent = 1,

        /// <summary>
        /// Finite per-cycle charge Buff (e.g. once-per-run revival or barrier): issued once per cycle,
        /// retains its exhausted 0-stack fact across <see cref="BuffBoundary.Restore"/> and source
        /// detach/reattach, and refills automatically on <see cref="BuffBoundary.NewCycle"/> for
        /// surviving live grant owners.
        /// </summary>
        ConsumableCharge = 2,
    }

    /// <summary>
    /// Lifecycle boundary signaled by a host to coordinate Buff retention, lease generations,
    /// and consumable-charge refills without per-ability workarounds.
    /// </summary>
    public enum BuffBoundary
    {
        /// <summary>
        /// Soft cycle/run start: clears ordinary Buffs, retains <see cref="BuffLifecycleMode.SourcePersistent"/>
        /// grants, drops seeded recovery charge owners, and refills surviving live
        /// <see cref="BuffLifecycleMode.ConsumableCharge"/> grants.
        /// </summary>
        NewCycle = 0,

        /// <summary>
        /// Snapshot restore (e.g. mid-run save load): retains <see cref="BuffLifecycleMode.SourcePersistent"/>
        /// grants and live persistent leases, clears transient ordinary grants and prior seeded owners,
        /// and prepares charge states for snapshot restoration.
        /// </summary>
        Restore = 1,

        /// <summary>
        /// Full teardown (slot switch, character unload, or entity pool recycle): clears all Buff
        /// ownership and charge states and advances both cycle and persistent lease generations.
        /// </summary>
        HardReset = 2,
    }

    /// <summary>
    /// Deterministic capacity rule used when multiple surviving live owners grant the same
    /// <see cref="BuffLifecycleMode.ConsumableCharge"/> Buff at a <see cref="BuffBoundary.NewCycle"/> boundary.
    /// </summary>
    public enum BuffRefillPolicy
    {
        /// <summary>Refill to the highest requested stack count among surviving live grants (tie-broken by earliest acquisition).</summary>
        MaxRequestedStacks = 0,

        /// <summary>Refill to the sum of requested stack counts across all surviving live grants (using the earliest grant's source/grantor).</summary>
        SumRequestedStacks = 1,

        /// <summary>Refill using the earliest surviving live grant's source, grantor, and requested stack count.</summary>
        FirstLiveGrant = 2,
    }
}
