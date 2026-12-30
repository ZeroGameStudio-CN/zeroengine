using UnityEngine;

namespace ZeroEngine.Pool
{
    /// <summary>
    /// Internal lease owner contract decoupling <see cref="PoolSpawnLease"/> from <see cref="PoolManager"/>
    /// so both <see cref="ManagedObjectPool"/> and <see cref="PoolManager"/> can issue identical leases.
    /// </summary>
    internal interface IPoolLeaseOwner
    {
        bool IsSpawnCurrent(GameObject instance, ulong version);
        bool TryDespawnLease(GameObject instance, ulong version);
    }
}
