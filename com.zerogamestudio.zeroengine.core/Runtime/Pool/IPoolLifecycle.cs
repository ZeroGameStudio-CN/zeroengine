using UnityEngine;

namespace ZeroEngine.Pool
{
    /// <summary>
    /// Module-owned reset hooks executed while a pooled instance is inactive:
    /// after spawn initialization (before activation), or after deactivation (before pool re-insertion).
    /// Hooks must be idempotent and must not activate or return the instance.
    /// </summary>
    public interface IPoolLifecycle
    {
        void PrepareSpawn(GameObject instance);
        void PrepareReturn(GameObject instance);
    }
}
