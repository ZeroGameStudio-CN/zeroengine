#if ZE_MULTIPLAYER_HAS_RENDER
using System;
using UnityEngine;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Render;

namespace ZeroEngine.Multiplayer.Render
{
    /// <summary>
    /// Inspected playback metadata for a particle prefab used to choose between
    /// batched one-shot <see cref="SharedParticleBurstPool"/> cues and persistent pooled playback.
    /// </summary>
    public readonly struct ReplicatedParticlePrefabMeta
    {
        public ReplicatedParticlePrefabMeta(
            int systemCount,
            bool anyLooping,
            bool anyCustomSimulationSpace,
            bool allPlayOnAwake,
            float estimatedLifetimeSeconds)
        {
            SystemCount = systemCount;
            AnyLooping = anyLooping;
            AnyCustomSimulationSpace = anyCustomSimulationSpace;
            AllPlayOnAwake = allPlayOnAwake;
            EstimatedLifetimeSeconds = estimatedLifetimeSeconds;
        }

        public int SystemCount { get; }
        public bool AnyLooping { get; }
        public bool AnyCustomSimulationSpace { get; }
        public bool AllPlayOnAwake { get; }
        public float EstimatedLifetimeSeconds { get; }

        public bool EligibleForOneShotCue =>
            SystemCount > 0 && !AnyLooping && !AnyCustomSimulationSpace;
    }

    /// <summary>
    /// Optional bridge connecting transport-neutral <see cref="WorldPresentationCue"/> packets
    /// directly to <see cref="SharedParticleBurstPool"/> with deterministic seed helpers and
    /// transparent fallback for non-batchable prefabs.
    /// </summary>
    public static class ReplicatedParticleBurstPlayer
    {
        public static ReplicatedParticlePrefabMeta InspectPrefab(GameObject prefab)
        {
            if (!prefab)
            {
                return default;
            }

            ParticleSystem[] systems = prefab.GetComponentsInChildren<ParticleSystem>(true);
            if (systems == null || systems.Length == 0)
            {
                return default;
            }

            bool anyLooping = false;
            bool anyCustomSpace = false;
            bool allPlayOnAwake = true;
            float maxLifetime = 0.5f;

            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem.MainModule main = systems[i].main;
                if (main.loop) anyLooping = true;
                if (main.simulationSpace == ParticleSystemSimulationSpace.Custom) anyCustomSpace = true;
                if (!main.playOnAwake) allPlayOnAwake = false;

                float speed = main.simulationSpeed > 0.01f ? main.simulationSpeed : 1f;
                float duration = main.duration + main.startDelay.constantMax + main.startLifetime.constantMax;
                float scaled = duration / speed;
                if (float.IsFinite(scaled) && scaled > maxLifetime)
                {
                    maxLifetime = scaled;
                }
            }

            return new ReplicatedParticlePrefabMeta(
                systems.Length,
                anyLooping,
                anyCustomSpace,
                allPlayOnAwake,
                Mathf.Clamp(maxLifetime, 0.25f, 30f));
        }

        public static void ApplyDeterministicSeeds(GameObject instance, uint baseSeed)
        {
            if (!instance || baseSeed == 0u)
            {
                return;
            }

            ParticleSystem[] systems = instance.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem ps = systems[i];
                if (!ps) continue;
                bool wasPlaying = ps.isPlaying;
                if (wasPlaying) ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                ps.useAutoRandomSeed = false;
                ps.randomSeed = WorldPresentationCause.DeriveDeterministicSeed(baseSeed, (uint)i);
                if (wasPlaying) ps.Play(false);
            }
        }

        public static Vector3 ToPosition(WorldPresentationPose pose) =>
            new Vector3(pose.PosX, pose.PosY, pose.PosZ);

        public static Quaternion ToRotation(WorldPresentationPose pose) =>
            new Quaternion(pose.RotX, pose.RotY, pose.RotZ, pose.RotW);

        public static Vector3 ToScale(WorldPresentationPose pose) =>
            new Vector3(pose.ScaleX, pose.ScaleY, pose.ScaleZ);

        public static WorldPresentationPose ToPose(Vector3 position, Quaternion rotation, Vector3 scale) =>
            new WorldPresentationPose(
                position.x, position.y, position.z,
                rotation.x, rotation.y, rotation.z, rotation.w,
                scale.x, scale.y, scale.z);

        /// <summary>
        /// Attempts to play an unattached one-shot <see cref="WorldPresentationCue"/> directly on
        /// <see cref="SharedParticleBurstPool"/> without allocating a standalone GameObject.
        /// Returns false so callers transparently fall back to pooled GameObject spawning when ineligible.
        /// </summary>
        public static bool TryEmitPooledBurst(
            GameObject prefab,
            in WorldPresentationCue cue,
            int timeGroupId,
            Func<MonoBehaviour, bool> isAllowedBehaviour = null,
            Action<GameObject, GameObject> onHostCreated = null)
        {
            if (!prefab || cue.Anchor.IsAttached || !cue.IsValid)
            {
                return false;
            }

            return SharedParticleBurstPool.TryEmit(
                prefab,
                timeGroupId,
                ToPosition(cue.Pose),
                ToRotation(cue.Pose),
                ToScale(cue.Pose),
                cue.PlaybackSpeed,
                isAllowedBehaviour,
                onHostCreated);
        }
    }
}
#endif
