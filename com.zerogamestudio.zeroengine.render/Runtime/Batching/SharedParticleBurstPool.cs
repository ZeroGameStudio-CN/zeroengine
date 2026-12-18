using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Aggregates eligible one-shot burst particle prefabs onto a single persistent world-space
    /// ParticleSystem host per (prefab, groupId), collapsing repeated GameObject activations and
    /// duplicate ParticleSystemRenderer draw calls without dropping particles or altering visuals.
    /// Ineligible prefabs fail closed and return false so callers fall back transparently to normal pooling.
    /// </summary>
    public static class SharedParticleBurstPool
    {
        private const int DefaultMinMaxParticles = 512;
        private const int DefaultCapacityMultiplier = 24;
        private const int HardMaxParticlesCap = 16384;
        private const int MaxScheduledEmitsGlobal = 16384;
        private const int MaxScaleBucketsPerPrefabGroup = 16;
        private const float UniformScaleEpsilon = 0.0005f;
        private const float FixedRotationAngleEpsilon = 0.1f;
        private const float MinEmissionCountScale = 0.25f;
        private static readonly Quaternion FixedRotZ180 = Quaternion.Euler(0f, 0f, 180f);
        private static readonly Quaternion FixedRotY180 = Quaternion.Euler(0f, 180f, 0f);

        private readonly struct HostKey : IEquatable<HostKey>
        {
            public readonly ulong PrefabKey;
            public readonly int GroupId;
            public readonly int ScaleCentis;
            public readonly byte RotationBucket;
            public readonly short SpeedTwentieths;

            public HostKey(ulong prefabKey, int groupId, int scaleCentis, byte rotationBucket, short speedTwentieths)
            {
                PrefabKey = prefabKey;
                GroupId = groupId;
                ScaleCentis = scaleCentis;
                RotationBucket = rotationBucket;
                SpeedTwentieths = speedTwentieths;
            }

            public bool Equals(HostKey other) =>
                PrefabKey == other.PrefabKey && GroupId == other.GroupId && ScaleCentis == other.ScaleCentis &&
                RotationBucket == other.RotationBucket && SpeedTwentieths == other.SpeedTwentieths;

            public override bool Equals(object obj) => obj is HostKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = (PrefabKey.GetHashCode() * 397) ^ GroupId;
                    h = (h * 397) ^ ScaleCentis;
                    h = (h * 397) ^ RotationBucket;
                    return (h * 397) ^ SpeedTwentieths;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong GetObjectKey(UnityEngine.Object obj)
        {
#if UNITY_6000_4_OR_NEWER
            return UnityEngine.EntityId.ToULong(obj.GetEntityId());
#else
            return unchecked((ulong)(uint)obj.GetInstanceID());
#endif
        }

        private readonly struct BurstSpec
        {
            public readonly float Time;
            public readonly short MinCount;
            public readonly short MaxCount;
            public readonly int CycleCount;
            public readonly float RepeatInterval;
            public readonly float Probability;

            public BurstSpec(float time, short minCount, short maxCount, int cycleCount, float repeatInterval, float probability)
            {
                Time = time;
                MinCount = minCount;
                MaxCount = maxCount;
                CycleCount = cycleCount;
                RepeatInterval = repeatInterval;
                Probability = probability;
            }
        }

        private sealed class ChildSystemPlan
        {
            public int HierarchyIndex;
            public bool IsRoot;
            public Vector3 BaselineOffsetFromRoot;
            public Quaternion LocalRotationFromRoot;
            public Vector3 BaselineScaleFromRoot;
            public Vector3 OwnLocalScale;
            public ParticleSystemScalingMode ScalingMode;
            public float OriginalSimulationSpeed;
            public float StartDelay;
            public float Duration;
            public bool UseBakedConstantVelocity;
            public Vector3 LocalConstantVelocity;
            public bool DisableZeroForceOnHost;
            public bool DisableNullLightsOnHost;
            public bool ForceTrailsWorldSpace;
            public bool ScaleLocalSimModulesToWorld;
            public int WorstCaseTotalParticles;
            public BurstSpec[] Bursts;
            public float ConstantRateOverTime;
        }

        private sealed class PrefabPlan
        {
            public readonly bool Eligible;
            public readonly string RejectReason;
            public readonly ChildSystemPlan[] Children;
            public readonly int TotalScheduledEntriesNeeded;
            public readonly bool RequiresFixedHostRotation;

            private PrefabPlan(bool eligible, string rejectReason, ChildSystemPlan[] children, int totalScheduledEntriesNeeded, bool requiresFixedHostRotation)
            {
                Eligible = eligible;
                RejectReason = rejectReason;
                Children = children;
                TotalScheduledEntriesNeeded = totalScheduledEntriesNeeded;
                RequiresFixedHostRotation = requiresFixedHostRotation;
            }

            public static PrefabPlan Rejected(string reason) => new PrefabPlan(false, reason, Array.Empty<ChildSystemPlan>(), 0, false);
            public static PrefabPlan Accepted(ChildSystemPlan[] children, int totalScheduledEntriesNeeded, bool requiresFixedHostRotation) =>
                new PrefabPlan(true, null, children, totalScheduledEntriesNeeded, requiresFixedHostRotation);
        }

        private sealed class SharedHost
        {
            public readonly HostKey Key;
            public readonly PrefabPlan Plan;
            public readonly GameObject RootObject;
            public readonly ParticleSystem[] Systems;
            public readonly int[] PendingReservedParticles;
            public readonly float PlaybackSpeed;
            public readonly Quaternion FixedRootRotation;
            public float AppliedTimeScale = 1f;
            public bool Paused;

            public SharedHost(HostKey key, PrefabPlan plan, GameObject rootObject, ParticleSystem[] systems, float playbackSpeed, Quaternion fixedRootRotation)
            {
                Key = key;
                Plan = plan;
                RootObject = rootObject;
                Systems = systems;
                PendingReservedParticles = new int[systems.Length];
                PlaybackSpeed = playbackSpeed;
                FixedRootRotation = fixedRootRotation;
            }
        }

        private struct ScheduledEmit
        {
            public SharedHost Host;
            public int ChildIndex;
            public float RemainingDelay;
            public Vector3 WorldPosition;
            public Quaternion WorldRotation;
            public float ScaleMultiplier;
            public short MinCount;
            public short MaxCount;
            public int RemainingCycles;
            public float RepeatInterval;
            public float Probability;
            public int ReservedParticles;
        }

        private static readonly Dictionary<ulong, PrefabPlan> planCache = new Dictionary<ulong, PrefabPlan>(64);
        private static readonly Dictionary<HostKey, SharedHost> hosts = new Dictionary<HostKey, SharedHost>(64);
        private static readonly List<SharedHost> hostList = new List<SharedHost>(64);
        private static readonly Dictionary<int, float> groupTimeScales = new Dictionary<int, float>(8);
        private static readonly List<ScheduledEmit> scheduledEmits = new List<ScheduledEmit>(128);
        private static readonly List<MonoBehaviour> scratchBehaviours = new List<MonoBehaviour>(16);
        private static readonly List<Component> scratchComponents = new List<Component>(32);
        private static readonly System.Random internalRng = new System.Random(0x5A65726F);
        private static Transform poolRoot;
        private static SharedParticleBurstDriver driver;
        private static float emissionCountScale = 1f;

        /// <summary>Number of currently allocated shared particle host instances.</summary>
        public static int ActiveHostCount => hostList.Count;

        /// <summary>Number of pending delayed/rate-over-time emission steps queued.</summary>
        public static int PendingScheduledEmitCount => scheduledEmits.Count;

        /// <summary>
        /// Optional quality-tier burst count scale in [0.25, 1.0]. Defaults to 1.0 (lossless).
        /// Single-particle bursts always emit at least 1 particle so no effect is ever dropped.
        /// </summary>
        public static float EmissionCountScale
        {
            get => emissionCountScale;
            set => emissionCountScale = float.IsFinite(value) ? Mathf.Clamp(value, MinEmissionCountScale, 1f) : 1f;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            emissionCountScale = 1f;
            Shutdown(destroyRoot: true);
        }

        /// <summary>
        /// Inspects a prefab and returns whether it satisfies all strict visual/simulation invariants
        /// required for shared world-space burst emission. Result is cached per prefab instance ID.
        /// </summary>
        public static bool IsEligible(GameObject prefab, Func<MonoBehaviour, bool> isAllowedComponent, out string rejectReason)
        {
            if (!prefab)
            {
                rejectReason = "null_prefab";
                return false;
            }

            var plan = GetOrAnalyzePlan(prefab, isAllowedComponent);
            rejectReason = plan.RejectReason;
            return plan.Eligible;
        }

        /// <summary>
        /// Sets the effective time scale for a logical time-domain group (e.g. enemy/player/VFX domain).
        /// Applies immediately to all existing hosts in that group and pauses them when scale &lt;= 0.
        /// </summary>
        public static void SetGroupTimeScale(int groupId, float scale)
        {
            float clamped = float.IsFinite(scale) && scale > 0f ? scale : 0f;
            if (groupTimeScales.TryGetValue(groupId, out float existing) && Mathf.Approximately(existing, clamped))
                return;

            groupTimeScales[groupId] = clamped;
            for (int i = 0; i < hostList.Count; i++)
            {
                var host = hostList[i];
                if (host.Key.GroupId == groupId)
                    ApplyHostTimeScale(host, clamped);
            }
        }

        /// <summary>
        /// Emits a one-shot burst of <paramref name="prefab"/> at the requested world pose using a shared
        /// persistent host for <paramref name="groupId"/>. Returns false (with zero side effects) when
        /// the prefab or requested transform cannot be guaranteed visually identical.
        /// </summary>
        public static bool TryEmit(
            GameObject prefab,
            int groupId,
            Vector3 worldPosition,
            Quaternion worldRotation,
            Vector3 scaleMultiplier,
            Func<MonoBehaviour, bool> isAllowedComponent = null,
            Action<GameObject, GameObject> onHostCreated = null)
        {
            return TryEmit(prefab, groupId, worldPosition, worldRotation, scaleMultiplier, 1f, isAllowedComponent, onHostCreated);
        }

        /// <summary>
        /// Emits a one-shot burst of <paramref name="prefab"/> at the requested world pose and playback speed
        /// using a shared persistent host. Returns false (with zero side effects) when the prefab, rotation,
        /// scale, or speed cannot be guaranteed visually identical.
        /// </summary>
        public static bool TryEmit(
            GameObject prefab,
            int groupId,
            Vector3 worldPosition,
            Quaternion worldRotation,
            Vector3 scaleMultiplier,
            float playbackSpeed,
            Func<MonoBehaviour, bool> isAllowedComponent = null,
            Action<GameObject, GameObject> onHostCreated = null)
        {
            if (!prefab)
                return false;

            if (!float.IsFinite(playbackSpeed) || playbackSpeed <= 0f || playbackSpeed > 100f)
                return false;

            // Reject negative (mirrored) or non-uniform runtime scale multipliers to preserve exact ParticleSystem scaling semantics.
            if (!float.IsFinite(scaleMultiplier.x) || !float.IsFinite(scaleMultiplier.y) || !float.IsFinite(scaleMultiplier.z) ||
                scaleMultiplier.x <= 0f || scaleMultiplier.y <= 0f || scaleMultiplier.z <= 0f ||
                Mathf.Abs(scaleMultiplier.x - scaleMultiplier.y) > UniformScaleEpsilon ||
                Mathf.Abs(scaleMultiplier.x - scaleMultiplier.z) > UniformScaleEpsilon)
            {
                return false;
            }

            float uniformScale = scaleMultiplier.x;
            int scaleCentis = Mathf.Max(1, Mathf.RoundToInt(uniformScale * 100f));
            float bucketScale = scaleCentis * 0.01f;
            short speedTwentieths = (short)Mathf.Clamp(Mathf.RoundToInt(playbackSpeed * 20f), 1, 2000);
            float bucketSpeed = speedTwentieths * 0.05f;

            var plan = GetOrAnalyzePlan(prefab, isAllowedComponent);
            if (!plan.Eligible)
                return false;

            byte rotBucket = 0;
            Quaternion fixedRootRot = Quaternion.identity;
            if (plan.RequiresFixedHostRotation)
            {
                if (!TryResolveFixedRotationBucket(worldRotation, out rotBucket, out fixedRootRot))
                    return false;
                worldRotation = fixedRootRot;
            }

            var host = GetOrCreateHost(prefab, groupId, scaleCentis, bucketScale, rotBucket, fixedRootRot, speedTwentieths, bucketSpeed, plan, onHostCreated);
            if (host == null)
                return false;

            // Preflight capacity check before any emission (including already-scheduled pending particles)
            // so a full emit either succeeds completely or falls back cleanly without dropping particles.
            if (scheduledEmits.Count + plan.TotalScheduledEntriesNeeded > MaxScheduledEmitsGlobal)
                return false;

            for (int i = 0; i < plan.Children.Length; i++)
            {
                var ps = host.Systems[i];
                if (!ps) continue;
                long projected = (long)ps.particleCount + host.PendingReservedParticles[i] + plan.Children[i].WorstCaseTotalParticles;
                if (projected > HardMaxParticlesCap)
                    return false;
            }

            for (int i = 0; i < plan.Children.Length; i++)
            {
                var child = plan.Children[i];
                var ps = host.Systems[i];
                if (!ps) continue;

                // Schedule or immediately fire discrete bursts using consistent bucketScale for both pose and size.
                if (child.Bursts != null)
                {
                    for (int b = 0; b < child.Bursts.Length; b++)
                    {
                        var burst = child.Bursts[b];
                        float firstDelay = child.StartDelay + burst.Time;
                        if (firstDelay <= 0f)
                        {
                            EmitOnce(ps, child, plan.RequiresFixedHostRotation, host.Paused, worldPosition, worldRotation, bucketScale, burst.MinCount, burst.MaxCount, burst.Probability);
                            if (burst.CycleCount > 1 && burst.RepeatInterval > 0f)
                            {
                                int remainingCycles = burst.CycleCount - 1;
                                int reserved = burst.MaxCount * remainingCycles;
                                host.PendingReservedParticles[i] += reserved;
                                scheduledEmits.Add(new ScheduledEmit
                                {
                                    Host = host,
                                    ChildIndex = i,
                                    RemainingDelay = burst.RepeatInterval,
                                    WorldPosition = worldPosition,
                                    WorldRotation = worldRotation,
                                    ScaleMultiplier = bucketScale,
                                    MinCount = burst.MinCount,
                                    MaxCount = burst.MaxCount,
                                    RemainingCycles = remainingCycles,
                                    RepeatInterval = burst.RepeatInterval,
                                    Probability = burst.Probability,
                                    ReservedParticles = reserved,
                                });
                            }
                        }
                        else
                        {
                            int reserved = burst.MaxCount * burst.CycleCount;
                            host.PendingReservedParticles[i] += reserved;
                            scheduledEmits.Add(new ScheduledEmit
                            {
                                Host = host,
                                ChildIndex = i,
                                RemainingDelay = firstDelay,
                                WorldPosition = worldPosition,
                                WorldRotation = worldRotation,
                                ScaleMultiplier = bucketScale,
                                MinCount = burst.MinCount,
                                MaxCount = burst.MaxCount,
                                RemainingCycles = burst.CycleCount,
                                RepeatInterval = burst.RepeatInterval,
                                Probability = burst.Probability,
                                ReservedParticles = reserved,
                            });
                        }
                    }
                }

                // Schedule constant rateOverTime emissions across the child's authored duration.
                if (child.ConstantRateOverTime > 0f && child.Duration > 0f)
                {
                    int totalParticles = Mathf.FloorToInt(child.ConstantRateOverTime * child.Duration + 0.0001f);
                    if (totalParticles > 0)
                    {
                        float interval = 1f / child.ConstantRateOverTime;
                        float firstDelay = child.StartDelay + interval * 0.5f;
                        host.PendingReservedParticles[i] += totalParticles;
                        scheduledEmits.Add(new ScheduledEmit
                        {
                            Host = host,
                            ChildIndex = i,
                            RemainingDelay = firstDelay,
                            WorldPosition = worldPosition,
                            WorldRotation = worldRotation,
                            ScaleMultiplier = bucketScale,
                            MinCount = 1,
                            MaxCount = 1,
                            RemainingCycles = totalParticles,
                            RepeatInterval = interval,
                            Probability = 1f,
                            ReservedParticles = totalParticles,
                        });
                    }
                }
            }

            return true;
        }

        private static bool TryResolveFixedRotationBucket(Quaternion worldRotation, out byte bucket, out Quaternion canonicalRotation)
        {
            if (Quaternion.Angle(worldRotation, Quaternion.identity) <= FixedRotationAngleEpsilon)
            {
                bucket = 1;
                canonicalRotation = Quaternion.identity;
                return true;
            }
            if (Quaternion.Angle(worldRotation, FixedRotZ180) <= FixedRotationAngleEpsilon)
            {
                bucket = 2;
                canonicalRotation = FixedRotZ180;
                return true;
            }
            if (Quaternion.Angle(worldRotation, FixedRotY180) <= FixedRotationAngleEpsilon)
            {
                bucket = 3;
                canonicalRotation = FixedRotY180;
                return true;
            }
            bucket = 0;
            canonicalRotation = Quaternion.identity;
            return false;
        }

        /// <summary>
        /// Clears all active particles and pending delayed bursts across all shared hosts (e.g. on room exit),
        /// while retaining pre-warmed host objects for immediate zero-allocation reuse in the next room.
        /// </summary>
        public static void ClearActiveParticles()
        {
            scheduledEmits.Clear();
            for (int i = 0; i < hostList.Count; i++)
            {
                var host = hostList[i];
                Array.Clear(host.PendingReservedParticles, 0, host.PendingReservedParticles.Length);
                if (!host.RootObject) continue;
                for (int c = 0; c < host.Systems.Length; c++)
                {
                    var ps = host.Systems[c];
                    if (ps) ps.Clear(false);
                }
            }
        }

        /// <summary>
        /// Destroys all instantiated host GameObjects and cancels scheduled emissions while retaining
        /// registered group time scales. Call on room/scene transitions to release prefab and Addressable references.
        /// </summary>
        public static void ReleaseHosts()
        {
            scheduledEmits.Clear();
            for (int i = 0; i < hostList.Count; i++)
            {
                var root = hostList[i].RootObject;
                if (!root) continue;
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(root);
                else
                    UnityEngine.Object.DestroyImmediate(root);
            }
            hosts.Clear();
            hostList.Clear();
            planCache.Clear();
        }

        /// <summary>
        /// Destroys all shared hosts and clears cached analysis plans.
        /// </summary>
        public static void Shutdown(bool destroyRoot = true)
        {
            emissionCountScale = 1f;
            scheduledEmits.Clear();
            planCache.Clear();
            hosts.Clear();
            hostList.Clear();
            groupTimeScales.Clear();

            if (destroyRoot && poolRoot != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(poolRoot.gameObject);
                else
                    UnityEngine.Object.DestroyImmediate(poolRoot.gameObject);
                poolRoot = null;
                driver = null;
            }
        }

        /// <summary>
        /// Advances scheduled delayed bursts and rate-over-time emissions. Exposed publicly for EditMode tests.
        /// </summary>
        public static void TickScheduled(float deltaTime)
        {
            if (scheduledEmits.Count == 0 || !float.IsFinite(deltaTime) || deltaTime <= 0f)
                return;

            int write = 0;
            int count = scheduledEmits.Count;
            for (int read = 0; read < count; read++)
            {
                var item = scheduledEmits[read];
                var host = item.Host;
                if (host == null || !host.RootObject)
                    continue;

                var ps = item.ChildIndex >= 0 && item.ChildIndex < host.Systems.Length ? host.Systems[item.ChildIndex] : null;
                if (!ps)
                {
                    ReleasePendingReservation(host, item.ChildIndex, item.ReservedParticles);
                    continue;
                }

                var childPlan = host.Plan.Children[item.ChildIndex];
                float groupScale = groupTimeScales.TryGetValue(host.Key.GroupId, out float s) ? s : 1f;
                float effectiveScale = groupScale * childPlan.OriginalSimulationSpeed * host.PlaybackSpeed;
                if (effectiveScale <= 0f)
                {
                    scheduledEmits[write++] = item;
                    continue;
                }

                item.RemainingDelay -= deltaTime * effectiveScale;
                if (item.RemainingDelay > 0f)
                {
                    // Always write back mutated struct copy even when write == read.
                    scheduledEmits[write++] = item;
                    continue;
                }

                while (item.RemainingDelay <= 0f && item.RemainingCycles > 0)
                {
                    EmitOnce(ps, childPlan, host.Plan.RequiresFixedHostRotation, host.Paused, item.WorldPosition, item.WorldRotation, item.ScaleMultiplier,
                        item.MinCount, item.MaxCount, item.Probability);
                    int released = Math.Min(item.ReservedParticles, (int)item.MaxCount);
                    item.ReservedParticles -= released;
                    ReleasePendingReservation(host, item.ChildIndex, released);
                    item.RemainingCycles--;
                    if (item.RemainingCycles <= 0 || item.RepeatInterval <= 0f)
                        break;
                    item.RemainingDelay += item.RepeatInterval;
                }

                if (item.RemainingCycles > 0 && item.RepeatInterval > 0f)
                {
                    scheduledEmits[write++] = item;
                }
                else if (item.ReservedParticles > 0)
                {
                    ReleasePendingReservation(host, item.ChildIndex, item.ReservedParticles);
                }
            }

            if (write < count)
                scheduledEmits.RemoveRange(write, count - write);
        }

        private static void ReleasePendingReservation(SharedHost host, int childIndex, int amount)
        {
            if (host == null || amount <= 0 || childIndex < 0 || childIndex >= host.PendingReservedParticles.Length)
                return;
            host.PendingReservedParticles[childIndex] = Math.Max(0, host.PendingReservedParticles[childIndex] - amount);
        }

        internal static int GetTotalLiveParticleCount(GameObject prefab, int groupId)
        {
            if (!prefab) return 0;
            ulong prefabKey = GetObjectKey(prefab);
            int total = 0;
            for (int h = 0; h < hostList.Count; h++)
            {
                var host = hostList[h];
                if (host.Key.PrefabKey != prefabKey || host.Key.GroupId != groupId || !host.RootObject)
                    continue;
                for (int i = 0; i < host.Systems.Length; i++)
                {
                    if (host.Systems[i]) total += host.Systems[i].particleCount;
                }
            }
            return total;
        }

        internal static int CopyLiveParticles(GameObject prefab, int groupId, int childIndex, ParticleSystem.Particle[] buffer, float scaleMultiplier = 1f)
        {
            if (!prefab || buffer == null) return 0;
            var host = FindHostForTests(prefab, groupId, scaleMultiplier);
            if (host == null || !host.RootObject)
                return 0;
            if (childIndex < 0 || childIndex >= host.Systems.Length || !host.Systems[childIndex])
                return 0;
            return host.Systems[childIndex].GetParticles(buffer);
        }

        internal static Vector3 GetHostChildLossyScale(GameObject prefab, int groupId, int childIndex, float scaleMultiplier = 1f)
        {
            if (!prefab) return Vector3.zero;
            var host = FindHostForTests(prefab, groupId, scaleMultiplier);
            if (host == null || !host.RootObject)
                return Vector3.zero;
            if (childIndex < 0 || childIndex >= host.Systems.Length || !host.Systems[childIndex])
                return Vector3.zero;
            return host.Systems[childIndex].transform.lossyScale;
        }

        internal static Quaternion GetHostChildRotation(GameObject prefab, int groupId, int childIndex, float scaleMultiplier = 1f)
        {
            if (!prefab) return Quaternion.identity;
            var host = FindHostForTests(prefab, groupId, scaleMultiplier);
            if (host == null || !host.RootObject)
                return Quaternion.identity;
            if (childIndex < 0 || childIndex >= host.Systems.Length || !host.Systems[childIndex])
                return Quaternion.identity;
            return host.Systems[childIndex].transform.rotation;
        }

        internal static bool GetHostChildTrailsWorldSpace(GameObject prefab, int groupId, int childIndex, float scaleMultiplier = 1f)
        {
            if (!prefab) return false;
            var host = FindHostForTests(prefab, groupId, scaleMultiplier);
            if (host == null || !host.RootObject)
                return false;
            if (childIndex < 0 || childIndex >= host.Systems.Length || !host.Systems[childIndex])
                return false;
            return host.Systems[childIndex].trails.worldSpace;
        }

        internal static ParticleSystem GetHostChildSystemForTests(GameObject prefab, int groupId, int childIndex, float scaleMultiplier = 1f)
        {
            if (!prefab) return null;
            var host = FindHostForTests(prefab, groupId, scaleMultiplier);
            if (host == null || !host.RootObject)
                return null;
            if (childIndex < 0 || childIndex >= host.Systems.Length)
                return null;
            return host.Systems[childIndex];
        }

        private static SharedHost FindHostForTests(GameObject prefab, int groupId, float scaleMultiplier)
        {
            ulong prefabKey = GetObjectKey(prefab);
            int scaleCentis = Mathf.Max(1, Mathf.RoundToInt(scaleMultiplier * 100f));
            if (hosts.TryGetValue(new HostKey(prefabKey, groupId, scaleCentis, 0, 20), out var exact) && exact.RootObject)
                return exact;
            for (int i = 0; i < hostList.Count; i++)
            {
                var h = hostList[i];
                if (h.Key.PrefabKey == prefabKey && h.Key.GroupId == groupId && h.Key.ScaleCentis == scaleCentis && h.RootObject)
                    return h;
            }
            return null;
        }

        private static void EmitOnce(
            ParticleSystem ps,
            ChildSystemPlan child,
            bool requiresFixedHostRotation,
            bool hostPaused,
            Vector3 rootPos,
            Quaternion rootRot,
            float uniformScale,
            short minCount,
            short maxCount,
            float probability)
        {
            if (probability < 1f && internalRng.NextDouble() > probability)
                return;

            int emitCount = minCount == maxCount
                ? minCount
                : internalRng.Next(minCount, maxCount + 1);
            if (emitCount <= 0)
                return;

            if (emitCount > 1 && emissionCountScale < 0.999f)
                emitCount = Mathf.Max(1, Mathf.RoundToInt(emitCount * emissionCountScale));

            // Expand capacity before emitting so live particles are never silently dropped or overwritten.
            var main = ps.main;
            int needed = ps.particleCount + emitCount;
            if (needed > main.maxParticles && main.maxParticles < HardMaxParticlesCap)
            {
                main.maxParticles = Mathf.Min(HardMaxParticlesCap, Mathf.Max(main.maxParticles * 2, needed));
            }

            Vector3 childWorldPos = rootPos + rootRot * (child.BaselineOffsetFromRoot * uniformScale);
            Quaternion childWorldRot = rootRot * child.LocalRotationFromRoot;

            // Scale is fixed at host creation per scale bucket so live particles are never retroactively resized.
            // When fixed host rotation is required (e.g. Local alignment/velocity/force), rotation is fixed once
            // at host creation and EmitOnce only moves position so already-live particles never rotate or shift axes.
            if (requiresFixedHostRotation)
                ps.transform.position = childWorldPos;
            else
                ps.transform.SetPositionAndRotation(childWorldPos, childWorldRot);

            if (child.UseBakedConstantVelocity)
            {
                var emitParams = new ParticleSystem.EmitParams
                {
                    velocity = childWorldRot * child.LocalConstantVelocity,
                    applyShapeToPosition = true
                };
                ps.Emit(emitParams, emitCount);
            }
            else
            {
                ps.Emit(emitCount);
            }

            if (hostPaused)
            {
                if (!ps.isPaused)
                    ps.Pause(false);
            }
            else if (!ps.isPlaying && !ps.isPaused)
            {
                ps.Play(false);
            }
        }

        private static ParticleSystem.MinMaxCurve ScaleMinMaxCurve(ParticleSystem.MinMaxCurve curve, float scale)
        {
            switch (curve.mode)
            {
                case ParticleSystemCurveMode.Constant:
                    curve.constant *= scale;
                    break;
                case ParticleSystemCurveMode.TwoConstants:
                    curve.constantMin *= scale;
                    curve.constantMax *= scale;
                    break;
                default:
                    curve.curveMultiplier *= scale;
                    break;
            }
            return curve;
        }

        private static void EnsureRoot()
        {
            if (poolRoot != null) return;
            var go = new GameObject("ZeroEngine_SharedParticleBurstPool")
            {
                hideFlags = Application.isPlaying
                    ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                    : HideFlags.HideAndDontSave
            };
            if (Application.isPlaying)
                UnityEngine.Object.DontDestroyOnLoad(go);
            poolRoot = go.transform;
            driver = go.AddComponent<SharedParticleBurstDriver>();
        }

        private static SharedHost GetOrCreateHost(
            GameObject prefab,
            int groupId,
            int scaleCentis,
            float bucketScale,
            byte rotBucket,
            Quaternion fixedRootRot,
            short speedTwentieths,
            float bucketSpeed,
            PrefabPlan plan,
            Action<GameObject, GameObject> onHostCreated)
        {
            ulong prefabKey = GetObjectKey(prefab);
            var key = new HostKey(prefabKey, groupId, scaleCentis, rotBucket, speedTwentieths);
            if (hosts.TryGetValue(key, out var existing) && existing.RootObject)
                return existing;

            // Guard against unbounded host proliferation if a caller passes arbitrary continuous scales/speeds.
            int existingBuckets = 0;
            for (int i = 0; i < hostList.Count; i++)
            {
                if (hostList[i].Key.PrefabKey == prefabKey && hostList[i].Key.GroupId == groupId)
                    existingBuckets++;
            }
            if (existingBuckets >= MaxScaleBucketsPerPrefabGroup)
                return null;

            EnsureRoot();

            var hostRoot = new GameObject($"SharedBurst_{prefab.name}_G{groupId}_S{scaleCentis}_R{rotBucket}_V{speedTwentieths}")
            {
                hideFlags = Application.isPlaying
                    ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                    : HideFlags.HideAndDontSave
            };
            hostRoot.transform.SetParent(poolRoot, false);
            hostRoot.transform.localPosition = Vector3.zero;
            hostRoot.transform.localRotation = Quaternion.identity;
            hostRoot.transform.localScale = Vector3.one;
            hostRoot.SetActive(false);

            var clonedGo = UnityEngine.Object.Instantiate(prefab, hostRoot.transform);
            clonedGo.name = $"Clone_{prefab.name}";
            clonedGo.SetActive(false);

            // Disable MonoBehaviours while the cloned hierarchy is still inactive so per-instance
            // pool-return/time scripts never run OnEnable/Start/Update when hostRoot activates.
            // Use deferred Destroy in PlayMode so TryEmit stays legal inside physics trigger/contact
            // and animation event callbacks where Unity forbids DestroyImmediate on components.
            scratchBehaviours.Clear();
            clonedGo.GetComponentsInChildren(true, scratchBehaviours);
            for (int i = scratchBehaviours.Count - 1; i >= 0; i--)
            {
                var mb = scratchBehaviours[i];
                if (!mb) continue;
                mb.enabled = false;
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(mb);
                else
                    UnityEngine.Object.DestroyImmediate(mb);
            }
            scratchBehaviours.Clear();

            var allHostPs = clonedGo.GetComponentsInChildren<ParticleSystem>(true);
            var activeSystems = new ParticleSystem[plan.Children.Length];
            bool rootCloneUsed = false;

            for (int i = 0; i < plan.Children.Length; i++)
            {
                var childPlan = plan.Children[i];
                if (childPlan.HierarchyIndex < 0 || childPlan.HierarchyIndex >= allHostPs.Length)
                    continue;

                var ps = allHostPs[childPlan.HierarchyIndex];
                if (!ps) continue;

                // Reparent every emitted child directly under the identity hostRoot so setting one
                // ParticleSystem's world pose/scale never cascades onto siblings or squares prefab root scale.
                if (ps.transform == clonedGo.transform)
                {
                    rootCloneUsed = true;
                }
                else
                {
                    ps.transform.SetParent(hostRoot.transform, false);
                }

                // Fix constant world scale for this scale bucket once so Unity's native Hierarchy/Local/Shape
                // scaling mode matches the standalone prefab identically without mutating live particles later.
                ps.transform.localScale = (!childPlan.IsRoot && childPlan.ScalingMode == ParticleSystemScalingMode.Local)
                    ? childPlan.OwnLocalScale
                    : childPlan.BaselineScaleFromRoot * bucketScale;
                if (plan.RequiresFixedHostRotation)
                    ps.transform.rotation = fixedRootRot * childPlan.LocalRotationFromRoot;

                var main = ps.main;
                main.playOnAwake = false;
                // Keep looping enabled on the emission-disabled shared host so ps.time keeps advancing
                // for NoiseModule.scrollSpeed and PerParticle trails after main.duration elapses.
                main.loop = true;
                main.stopAction = ParticleSystemStopAction.None;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
                main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                int origMax = Math.Max(1, main.maxParticles);
                main.maxParticles = Mathf.Clamp(Mathf.Max(origMax * DefaultCapacityMultiplier, DefaultMinMaxParticles), origMax, HardMaxParticlesCap);

                var emission = ps.emission;
                emission.enabled = false;

                float localSimWorldScale = childPlan.ScalingMode == ParticleSystemScalingMode.Shape
                    ? 1f
                    : ps.transform.localScale.x;
                bool needsSimScaleComp = localSimWorldScale > UniformScaleEpsilon &&
                                         Mathf.Abs(localSimWorldScale - 1f) > UniformScaleEpsilon;
                if (childPlan.ScaleLocalSimModulesToWorld && needsSimScaleComp)
                {
                    var lim = ps.limitVelocityOverLifetime;
                    if (lim.enabled)
                    {
                        if (lim.separateAxes)
                        {
                            lim.limitX = ScaleMinMaxCurve(lim.limitX, localSimWorldScale);
                            lim.limitY = ScaleMinMaxCurve(lim.limitY, localSimWorldScale);
                            lim.limitZ = ScaleMinMaxCurve(lim.limitZ, localSimWorldScale);
                        }
                        else
                        {
                            lim.limit = ScaleMinMaxCurve(lim.limit, localSimWorldScale);
                        }
                    }

                    var noise = ps.noise;
                    if (noise.enabled)
                    {
                        if (noise.separateAxes)
                        {
                            noise.strengthX = ScaleMinMaxCurve(noise.strengthX, localSimWorldScale);
                            noise.strengthY = ScaleMinMaxCurve(noise.strengthY, localSimWorldScale);
                            noise.strengthZ = ScaleMinMaxCurve(noise.strengthZ, localSimWorldScale);
                        }
                        else
                        {
                            noise.strength = ScaleMinMaxCurve(noise.strength, localSimWorldScale);
                        }
                        noise.frequency /= localSimWorldScale;
                    }
                }

                if (childPlan.UseBakedConstantVelocity)
                {
                    var vel = ps.velocityOverLifetime;
                    vel.enabled = false;
                }
                if (childPlan.DisableZeroForceOnHost)
                {
                    var frc = ps.forceOverLifetime;
                    frc.enabled = false;
                }
                if (childPlan.DisableNullLightsOnHost)
                {
                    var lights = ps.lights;
                    lights.enabled = false;
                }
                if (childPlan.ForceTrailsWorldSpace)
                {
                    var trails = ps.trails;
                    trails.worldSpace = true;
                    if (needsSimScaleComp)
                        trails.minVertexDistance *= localSimWorldScale;
                }

                activeSystems[i] = ps;
            }

            // Disable any non-participating ParticleSystems on the cloned host.
            for (int i = 0; i < allHostPs.Length; i++)
            {
                var ps = allHostPs[i];
                if (!ps) continue;
                bool used = false;
                for (int j = 0; j < activeSystems.Length; j++)
                {
                    if (ReferenceEquals(activeSystems[j], ps)) { used = true; break; }
                }
                if (!used)
                {
                    var unusedMain = ps.main;
                    unusedMain.playOnAwake = false;
                    unusedMain.loop = false;
                    unusedMain.stopAction = ParticleSystemStopAction.None;
                    var em = ps.emission;
                    em.enabled = false;
                    ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
            }

            if (rootCloneUsed)
            {
                clonedGo.SetActive(true);
            }
            else
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(clonedGo);
                else
                    UnityEngine.Object.DestroyImmediate(clonedGo);
            }

            if (onHostCreated != null)
            {
                try
                {
                    onHostCreated(prefab, hostRoot);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }

            hostRoot.SetActive(true);
            var host = new SharedHost(key, plan, hostRoot, activeSystems, bucketSpeed, fixedRootRot);
            float groupScale = groupTimeScales.TryGetValue(groupId, out float s) ? s : 1f;
            ApplyHostTimeScale(host, groupScale);
            for (int i = 0; i < activeSystems.Length; i++)
            {
                if (activeSystems[i] && !host.Paused)
                    activeSystems[i].Play(false);
            }

            hosts[key] = host;
            hostList.Add(host);
            return host;
        }

        private static void ApplyHostTimeScale(SharedHost host, float scale)
        {
            host.AppliedTimeScale = scale;
            bool shouldPause = scale <= 0f;
            for (int i = 0; i < host.Systems.Length; i++)
            {
                var ps = host.Systems[i];
                if (!ps) continue;
                var main = ps.main;
                main.simulationSpeed = host.Plan.Children[i].OriginalSimulationSpeed * host.PlaybackSpeed * scale;
                if (shouldPause && !host.Paused)
                    ps.Pause(false);
                else if (!shouldPause && host.Paused)
                    ps.Play(false);
            }
            host.Paused = shouldPause;
        }

        private static PrefabPlan GetOrAnalyzePlan(GameObject prefab, Func<MonoBehaviour, bool> isAllowedComponent)
        {
            ulong id = GetObjectKey(prefab);
            if (planCache.TryGetValue(id, out var cached))
                return cached;

            var plan = AnalyzePrefab(prefab, isAllowedComponent);
            planCache[id] = plan;
            return plan;
        }

        private static PrefabPlan AnalyzePrefab(GameObject prefab, Func<MonoBehaviour, bool> isAllowedComponent)
        {
            // Reject non-particle visual, physics, audio, animation, or sorting-group components.
            scratchComponents.Clear();
            prefab.GetComponentsInChildren(true, scratchComponents);
            for (int i = 0; i < scratchComponents.Count; i++)
            {
                var comp = scratchComponents[i];
                if (!comp) continue;
                if (comp is Transform || comp is ParticleSystem || comp is ParticleSystemRenderer)
                    continue;
                if (comp is MonoBehaviour mb)
                {
                    if (isAllowedComponent != null && isAllowedComponent(mb))
                        continue;
                    scratchComponents.Clear();
                    return PrefabPlan.Rejected($"disallowed_monobehaviour:{mb.GetType().Name}");
                }
                scratchComponents.Clear();
                return PrefabPlan.Rejected($"disallowed_component:{comp.GetType().Name}");
            }
            scratchComponents.Clear();

            var allPs = prefab.GetComponentsInChildren<ParticleSystem>(true);
            if (allPs == null || allPs.Length == 0)
                return PrefabPlan.Rejected("no_particle_systems");

            var rootTransform = prefab.transform;
            var rootWorldRotInv = Quaternion.Inverse(rootTransform.rotation);
            var plans = new List<ChildSystemPlan>(allPs.Length);
            int totalScheduledEntriesNeeded = 0;
            bool requiresFixedHostRotation = false;

            for (int i = 0; i < allPs.Length; i++)
            {
                var ps = allPs[i];
                if (!ps || !IsActiveUnderRoot(ps.transform, rootTransform))
                    continue;

                var emission = ps.emission;
                if (!emission.enabled && !ps.subEmitters.enabled && !ps.trails.enabled)
                    continue;

                var main = ps.main;
                if (main.loop) return PrefabPlan.Rejected("looping");
                if (main.prewarm) return PrefabPlan.Rejected("prewarm");
                if (!main.playOnAwake) return PrefabPlan.Rejected("not_play_on_awake");
                if (main.useUnscaledTime) return PrefabPlan.Rejected("unscaled_time");
                if (main.simulationSpace == ParticleSystemSimulationSpace.Custom) return PrefabPlan.Rejected("custom_simulation_space");
                if (main.stopAction != ParticleSystemStopAction.None && main.stopAction != ParticleSystemStopAction.Callback)
                    return PrefabPlan.Rejected($"stop_action:{main.stopAction}");
                if (main.startDelay.mode != ParticleSystemCurveMode.Constant)
                    return PrefabPlan.Rejected("non_constant_start_delay");

                bool forceTrailsWorldSpace = false;
                var trails = ps.trails;
                if (trails.enabled)
                {
                    if (trails.mode != ParticleSystemTrailMode.PerParticle)
                        return PrefabPlan.Rejected("trails_ribbon_mode");
                    if (!trails.worldSpace && !trails.sizeAffectsWidth)
                        return PrefabPlan.Rejected("trails_local_unscaled_width");
                    if (!trails.dieWithParticles)
                        return PrefabPlan.Rejected("trails_outlive_particles");
                    // Shared hosts reposition between world-space burst emissions; world-space per-particle
                    // trails match stationary prefab instances identically without shifting live trail vertices.
                    forceTrailsWorldSpace = !trails.worldSpace;
                }
                if (ps.subEmitters.enabled) return PrefabPlan.Rejected("sub_emitters_enabled");
                bool disableNullLights = false;
                var lights = ps.lights;
                if (lights.enabled)
                {
                    if (lights.light != null && lights.ratio > 0f)
                        return PrefabPlan.Rejected("lights_enabled");
                    disableNullLights = true;
                }
                var collision = ps.collision;
                if (collision.enabled)
                {
                    if (collision.type != ParticleSystemCollisionType.World)
                        return PrefabPlan.Rejected("collision_planes_mode");
                    if (collision.sendCollisionMessages)
                        return PrefabPlan.Rejected("collision_messages_enabled");
                    if (collision.quality != ParticleSystemCollisionQuality.High)
                        return PrefabPlan.Rejected("collision_non_high_quality");
                }
                if (ps.trigger.enabled) return PrefabPlan.Rejected("trigger_enabled");
                if (ps.externalForces.enabled) return PrefabPlan.Rejected("external_forces_enabled");
                if (ps.inheritVelocity.enabled) return PrefabPlan.Rejected("inherit_velocity_enabled");

                var shape = ps.shape;
                if (shape.enabled && (shape.shapeType == ParticleSystemShapeType.MeshRenderer ||
                                      shape.shapeType == ParticleSystemShapeType.SkinnedMeshRenderer ||
                                      shape.shapeType == ParticleSystemShapeType.SpriteRenderer))
                {
                    return PrefabPlan.Rejected($"external_shape_renderer:{shape.shapeType}");
                }

                if (!emission.enabled)
                    continue;

                if (emission.rateOverDistanceMultiplier > 0f && !IsZeroCurve(emission.rateOverDistance))
                    return PrefabPlan.Rejected("rate_over_distance");

                float constantRate = 0f;
                if (emission.rateOverTimeMultiplier > 0f && !IsZeroCurve(emission.rateOverTime))
                {
                    if (emission.rateOverTime.mode != ParticleSystemCurveMode.Constant || main.duration <= 0f || main.duration > 2.0f)
                        return PrefabPlan.Rejected("non_constant_or_long_rate_over_time");
                    // In Unity, rateOverTimeMultiplier is an alias for rateOverTime.constant in Constant mode.
                    constantRate = emission.rateOverTime.constant;
                    if (constantRate * main.duration > 64f)
                        return PrefabPlan.Rejected("excessive_rate_over_time_count");
                }

                BurstSpec[] burstSpecs = null;
                int burstCount = emission.burstCount;
                if (burstCount > 0)
                {
                    var rawBursts = new ParticleSystem.Burst[burstCount];
                    emission.GetBursts(rawBursts);
                    var validBursts = new List<BurstSpec>(burstCount);
                    for (int b = 0; b < burstCount; b++)
                    {
                        var rb = rawBursts[b];
                        if (rb.cycleCount <= 0)
                            return PrefabPlan.Rejected("infinite_burst_cycles");
                        if (rb.count.mode != ParticleSystemCurveMode.Constant &&
                            rb.count.mode != ParticleSystemCurveMode.TwoConstants)
                            return PrefabPlan.Rejected("curve_burst_count");
                        short minC = (short)Mathf.Max(0, Mathf.RoundToInt(rb.count.mode == ParticleSystemCurveMode.TwoConstants ? rb.count.constantMin : rb.count.constant));
                        short maxC = (short)Mathf.Max(minC, Mathf.RoundToInt(rb.count.mode == ParticleSystemCurveMode.TwoConstants ? rb.count.constantMax : rb.count.constant));
                        if (maxC > main.maxParticles)
                            return PrefabPlan.Rejected("burst_exceeds_max_particles");

                        float burstTime = Mathf.Max(0f, rb.time);
                        if (main.duration > 0f && burstTime > main.duration + 0.0001f)
                            continue;

                        float repeatInterval = Mathf.Max(0f, rb.repeatInterval);
                        int effectiveCycles = rb.cycleCount;
                        if (effectiveCycles > 1 && repeatInterval > 0f && main.duration > 0f)
                        {
                            int maxFitting = 1 + Mathf.FloorToInt((main.duration - burstTime + 0.0001f) / repeatInterval);
                            effectiveCycles = Math.Min(effectiveCycles, Math.Max(1, maxFitting));
                        }
                        validBursts.Add(new BurstSpec(burstTime, minC, maxC, effectiveCycles, repeatInterval, Mathf.Clamp01(rb.probability)));
                    }
                    if (validBursts.Count > 0)
                        burstSpecs = validBursts.ToArray();
                }

                if (burstSpecs == null && constantRate <= 0f)
                    continue;

                // Validate ForceOverLifetime.
                bool disableZeroForce = false;
                var frc = ps.forceOverLifetime;
                if (frc.enabled && frc.space == ParticleSystemSimulationSpace.Local)
                {
                    if (IsZeroCurve(frc.x) && IsZeroCurve(frc.y) && IsZeroCurve(frc.z))
                        disableZeroForce = true;
                    else
                        requiresFixedHostRotation = true;
                }

                // Validate LimitVelocityOverLifetime.
                var lim = ps.limitVelocityOverLifetime;
                if (lim.enabled && lim.separateAxes && lim.space == ParticleSystemSimulationSpace.Local)
                    requiresFixedHostRotation = true;

                // Validate VelocityOverLifetime (reject orbital/radial; allow World, speedModifier-only, baked constant local vector, or fixed-rotation local linear velocity).
                bool useBakedConstantVelocity = false;
                Vector3 localConstantVelocity = Vector3.zero;
                var vel = ps.velocityOverLifetime;
                if (vel.enabled)
                {
                    if (!IsZeroCurve(vel.orbitalX) || !IsZeroCurve(vel.orbitalY) || !IsZeroCurve(vel.orbitalZ) ||
                        !IsZeroCurve(vel.radial))
                        return PrefabPlan.Rejected("orbital_or_radial_velocity");

                    if (vel.space == ParticleSystemSimulationSpace.Local)
                    {
                        bool zeroLinear = IsZeroCurve(vel.x) && IsZeroCurve(vel.y) && IsZeroCurve(vel.z);
                        if (!zeroLinear)
                        {
                            bool canBakeConstant =
                                vel.x.mode == ParticleSystemCurveMode.Constant &&
                                vel.y.mode == ParticleSystemCurveMode.Constant &&
                                vel.z.mode == ParticleSystemCurveMode.Constant &&
                                IsUnitCurve(vel.speedModifier) &&
                                IsZeroCurve(main.startSpeed) &&
                                IsZeroCurve(main.gravityModifier) &&
                                !lim.enabled &&
                                (!frc.enabled || disableZeroForce);
                            if (canBakeConstant)
                            {
                                useBakedConstantVelocity = true;
                                // In Constant mode, xMultiplier/yMultiplier/zMultiplier equal x.constant/y.constant/z.constant.
                                localConstantVelocity = new Vector3(
                                    vel.x.constant,
                                    vel.y.constant,
                                    vel.z.constant);
                            }
                            else
                            {
                                requiresFixedHostRotation = true;
                            }
                        }
                    }
                }

                // Local renderer alignment on enabled Billboard/Mesh renderers stays exact when host rotation is fixed per discrete bucket.
                var psr = ps.GetComponent<ParticleSystemRenderer>();
                if (psr && psr.enabled && psr.alignment == ParticleSystemRenderSpace.Local &&
                    (psr.renderMode == ParticleSystemRenderMode.Billboard || psr.renderMode == ParticleSystemRenderMode.Mesh))
                {
                    requiresFixedHostRotation = true;
                }

                // Compute child transform relative to prefab root so hierarchy transforms (including root localScale) are preserved identically.
                Vector3 baselineOffset = rootWorldRotInv * (ps.transform.position - rootTransform.position);
                Quaternion relRot = rootWorldRotInv * ps.transform.rotation;
                Vector3 baselineScale = ComputeRelativeScale(ps.transform, rootTransform, out bool hasSkewedNonUniformAncestor);
                if (hasSkewedNonUniformAncestor)
                    return PrefabPlan.Rejected("non_uniform_ancestor_with_rotation");
                if (baselineScale.x < 0f || baselineScale.y < 0f || baselineScale.z < 0f)
                    return PrefabPlan.Rejected("negative_prefab_scale");

                bool isRoot = ps.transform == rootTransform;
                bool scaleLocalSimModules = main.simulationSpace == ParticleSystemSimulationSpace.Local &&
                                            main.scalingMode != ParticleSystemScalingMode.Shape &&
                                            (lim.enabled || ps.noise.enabled);
                bool needsUniformSimScale = scaleLocalSimModules ||
                                            (forceTrailsWorldSpace && main.scalingMode != ParticleSystemScalingMode.Shape);
                if (needsUniformSimScale)
                {
                    Vector3 effectiveSimScale = (!isRoot && main.scalingMode == ParticleSystemScalingMode.Local)
                        ? ps.transform.localScale
                        : baselineScale;
                    if (effectiveSimScale.x <= UniformScaleEpsilon ||
                        effectiveSimScale.y <= UniformScaleEpsilon ||
                        effectiveSimScale.z <= UniformScaleEpsilon)
                    {
                        return PrefabPlan.Rejected("zero_scale_for_world_conversion");
                    }
                    if (Mathf.Abs(effectiveSimScale.x - effectiveSimScale.y) > UniformScaleEpsilon ||
                        Mathf.Abs(effectiveSimScale.x - effectiveSimScale.z) > UniformScaleEpsilon)
                    {
                        return PrefabPlan.Rejected("non_uniform_scale_for_world_conversion");
                    }
                }

                float startDelay = Mathf.Max(0f, main.startDelay.constant);
                int childWorstCaseParticles = 0;
                if (burstSpecs != null)
                {
                    for (int b = 0; b < burstSpecs.Length; b++)
                    {
                        var bs = burstSpecs[b];
                        childWorstCaseParticles += bs.MaxCount * bs.CycleCount;
                        float firstDelay = startDelay + bs.Time;
                        if (firstDelay <= 0f)
                        {
                            if (bs.CycleCount > 1 && bs.RepeatInterval > 0f)
                                totalScheduledEntriesNeeded++;
                        }
                        else
                        {
                            totalScheduledEntriesNeeded++;
                        }
                    }
                }
                if (constantRate > 0f && main.duration > 0f)
                {
                    int totalRateParticles = Mathf.FloorToInt(constantRate * main.duration + 0.0001f);
                    if (totalRateParticles > 0)
                    {
                        childWorstCaseParticles += totalRateParticles;
                        totalScheduledEntriesNeeded++;
                    }
                }

                plans.Add(new ChildSystemPlan
                {
                    HierarchyIndex = i,
                    IsRoot = ps.transform == rootTransform,
                    BaselineOffsetFromRoot = baselineOffset,
                    LocalRotationFromRoot = relRot,
                    BaselineScaleFromRoot = baselineScale,
                    OwnLocalScale = ps.transform.localScale,
                    ScalingMode = main.scalingMode,
                    OriginalSimulationSpeed = main.simulationSpeed,
                    StartDelay = startDelay,
                    Duration = main.duration,
                    UseBakedConstantVelocity = useBakedConstantVelocity,
                    LocalConstantVelocity = localConstantVelocity,
                    DisableZeroForceOnHost = disableZeroForce,
                    DisableNullLightsOnHost = disableNullLights,
                    ForceTrailsWorldSpace = forceTrailsWorldSpace,
                    ScaleLocalSimModulesToWorld = scaleLocalSimModules,
                    WorstCaseTotalParticles = childWorstCaseParticles,
                    Bursts = burstSpecs,
                    ConstantRateOverTime = constantRate,
                });
            }

            if (plans.Count == 0)
                return PrefabPlan.Rejected("no_emitting_particle_systems");

            return PrefabPlan.Accepted(plans.ToArray(), totalScheduledEntriesNeeded, requiresFixedHostRotation);
        }

        private static bool IsActiveUnderRoot(Transform child, Transform root)
        {
            var cur = child;
            while (cur != null)
            {
                // Spawned roots are always activated by callers, so only non-root descendants require activeSelf.
                if (cur == root) return true;
                if (!cur.gameObject.activeSelf) return false;
                cur = cur.parent;
            }
            return false;
        }

        private static Vector3 ComputeRelativeScale(Transform child, Transform root, out bool hasSkewedNonUniformAncestor)
        {
            hasSkewedNonUniformAncestor = false;
            Vector3 scale = Vector3.one;
            bool descendantHasRotation = false;
            var cur = child;
            while (cur != null)
            {
                Vector3 ls = cur.localScale;
                if (descendantHasRotation &&
                    (Mathf.Abs(ls.x - ls.y) > UniformScaleEpsilon || Mathf.Abs(ls.x - ls.z) > UniformScaleEpsilon))
                {
                    hasSkewedNonUniformAncestor = true;
                }
                scale = Vector3.Scale(scale, ls);
                if (cur == root) break;
                if (Quaternion.Angle(cur.localRotation, Quaternion.identity) > 0.01f)
                    descendantHasRotation = true;
                cur = cur.parent;
            }
            return scale;
        }

        private static bool IsZeroCurve(ParticleSystem.MinMaxCurve curve)
        {
            switch (curve.mode)
            {
                case ParticleSystemCurveMode.Constant:
                    return Mathf.Approximately(curve.constant, 0f);
                case ParticleSystemCurveMode.TwoConstants:
                    return Mathf.Approximately(curve.constantMin, 0f) && Mathf.Approximately(curve.constantMax, 0f);
                default:
                    return false;
            }
        }

        private static bool IsUnitCurve(ParticleSystem.MinMaxCurve curve)
        {
            switch (curve.mode)
            {
                case ParticleSystemCurveMode.Constant:
                    return Mathf.Approximately(curve.constant, 1f);
                case ParticleSystemCurveMode.TwoConstants:
                    return Mathf.Approximately(curve.constantMin, 1f) && Mathf.Approximately(curve.constantMax, 1f);
                default:
                    return false;
            }
        }

        private sealed class SharedParticleBurstDriver : MonoBehaviour
        {
            private void Update()
            {
                TickScheduled(Time.deltaTime);
            }

            private void OnDestroy()
            {
                if (ReferenceEquals(driver, this))
                {
                    driver = null;
                    poolRoot = null;
                }
            }
        }
    }
}
