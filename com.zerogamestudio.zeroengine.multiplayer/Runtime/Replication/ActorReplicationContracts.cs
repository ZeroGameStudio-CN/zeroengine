using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Replication
{
    [Flags]
    public enum ActorAnimationTrackFlags : byte
    {
        None = 0,
        Visible = 1 << 0,
        Loop = 1 << 1,
        SkipReconcileReplay = 1 << 2
    }

    /// <summary>
    /// Compact 2D/3D animation track descriptor synced by state/clip hash and normalized phase (no bone transforms).
    /// </summary>
    [Serializable]
    public struct ActorAnimationTrack : IEquatable<ActorAnimationTrack>
    {
        public int StateOrClipHash;
        public float NormalizedTime;
        public float PlaybackSpeed;
        public float CrossFadeSeconds;
        public ActorAnimationTrackFlags Flags;

        public bool IsVisible => (Flags & ActorAnimationTrackFlags.Visible) != 0;
        public bool IsLoop => (Flags & ActorAnimationTrackFlags.Loop) != 0;
        public bool SkipReconcileReplay => (Flags & ActorAnimationTrackFlags.SkipReconcileReplay) != 0;

        public bool IsValid =>
            float.IsFinite(NormalizedTime) && NormalizedTime >= 0f &&
            float.IsFinite(PlaybackSpeed) && PlaybackSpeed >= 0f &&
            float.IsFinite(CrossFadeSeconds) && CrossFadeSeconds >= 0f;

        public bool Equals(ActorAnimationTrack other) =>
            StateOrClipHash == other.StateOrClipHash &&
            NormalizedTime.Equals(other.NormalizedTime) &&
            PlaybackSpeed.Equals(other.PlaybackSpeed) &&
            CrossFadeSeconds.Equals(other.CrossFadeSeconds) &&
            Flags == other.Flags;

        public override bool Equals(object obj) => obj is ActorAnimationTrack other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(StateOrClipHash, NormalizedTime, PlaybackSpeed, Flags);
    }

    /// <summary>
    /// Dimension-agnostic 2D/3D actor animation snapshot covering Unity Animator (2D/3D BlendTrees),
    /// deterministic 2D Sprite frames, and optional Spine tracks.
    /// </summary>
    [Serializable]
    public struct ActorAnimationSnapshot : IEquatable<ActorAnimationSnapshot>
    {
        public uint StateRevision;
        public uint Epoch;
        public uint ActionTriggerSeq;
        public ActorAnimationTrack PrimaryTrack;
        public ActorAnimationTrack OverrideTrack;
        public float MoveX;
        public float MoveY;
        public float Speed;
        public float FacingOrYaw;
        public float AimPitch;
        public string OverrideFrameKey;

        public bool IsValid =>
            StateRevision != 0u &&
            PrimaryTrack.IsValid &&
            OverrideTrack.IsValid &&
            float.IsFinite(MoveX) && float.IsFinite(MoveY) && float.IsFinite(Speed) &&
            float.IsFinite(FacingOrYaw) && float.IsFinite(AimPitch);

        public bool Equals(ActorAnimationSnapshot other) =>
            StateRevision == other.StateRevision &&
            Epoch == other.Epoch &&
            ActionTriggerSeq == other.ActionTriggerSeq &&
            PrimaryTrack.Equals(other.PrimaryTrack) &&
            OverrideTrack.Equals(other.OverrideTrack) &&
            MoveX.Equals(other.MoveX) &&
            MoveY.Equals(other.MoveY) &&
            Speed.Equals(other.Speed) &&
            FacingOrYaw.Equals(other.FacingOrYaw) &&
            AimPitch.Equals(other.AimPitch) &&
            string.Equals(OverrideFrameKey, other.OverrideFrameKey, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is ActorAnimationSnapshot other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(StateRevision, Epoch, ActionTriggerSeq, PrimaryTrack);
    }

    public enum AnimationSyncAction : byte
    {
        IgnoreStale = 0,
        KeepPlaying = 1,
        SpeedCatchup = 2,
        CrossFadeOrSnap = 3
    }

    public readonly struct AnimationSyncDecision
    {
        public AnimationSyncDecision(AnimationSyncAction action, float adjustedPlaybackSpeed, float targetNormalizedTime, bool triggerOneShotAction)
        {
            Action = action;
            AdjustedPlaybackSpeed = adjustedPlaybackSpeed;
            TargetNormalizedTime = targetNormalizedTime;
            TriggerOneShotAction = triggerOneShotAction;
        }

        public AnimationSyncAction Action { get; }
        public float AdjustedPlaybackSpeed { get; }
        public float TargetNormalizedTime { get; }
        public bool TriggerOneShotAction { get; }
    }

    /// <summary>
    /// Pure C# animation phase-sync & reconcile anti-replay controller.
    /// Prevents animation snapping and duplicate action replays across jitter and prediction reconciles.
    /// </summary>
    public sealed class ActorAnimationPhaseController
    {
        public float PhaseDeadzone { get; set; } = 0.08f;
        public float HardResyncThreshold { get; set; } = 0.35f;
        public float MinCatchupSpeedMultiplier { get; set; } = 0.9f;
        public float MaxCatchupSpeedMultiplier { get; set; } = 1.15f;

        private uint lastEpoch;
        private uint lastStateRevision;
        private uint lastActionTriggerSeq;
        private int lastStateHash;

        public uint LastEpoch => lastEpoch;
        public uint LastStateRevision => lastStateRevision;
        public uint LastActionTriggerSeq => lastActionTriggerSeq;

        public void Reset()
        {
            lastEpoch = 0u;
            lastStateRevision = 0u;
            lastActionTriggerSeq = 0u;
            lastStateHash = 0;
        }

        public AnimationSyncDecision Evaluate(
            in ActorAnimationSnapshot incoming,
            int currentLocalStateHash,
            float currentLocalNormalizedTime,
            bool isReconcileReplay = false)
        {
            if (!incoming.IsValid)
                return new AnimationSyncDecision(AnimationSyncAction.IgnoreStale, 1f, currentLocalNormalizedTime, false);

            if (lastEpoch != 0u && incoming.Epoch < lastEpoch)
                return new AnimationSyncDecision(AnimationSyncAction.IgnoreStale, 1f, currentLocalNormalizedTime, false);

            bool epochChanged = incoming.Epoch > lastEpoch;
            if (!epochChanged && incoming.StateRevision < lastStateRevision)
                return new AnimationSyncDecision(AnimationSyncAction.IgnoreStale, 1f, currentLocalNormalizedTime, false);

            bool triggerAction = incoming.ActionTriggerSeq != 0u &&
                (epochChanged || incoming.ActionTriggerSeq > lastActionTriggerSeq);

            // During owner reconcile, never replay an already-triggered action from frame 0.
            if (isReconcileReplay && incoming.PrimaryTrack.SkipReconcileReplay &&
                !epochChanged && incoming.StateRevision == lastStateRevision &&
                incoming.PrimaryTrack.StateOrClipHash == lastStateHash)
            {
                return new AnimationSyncDecision(AnimationSyncAction.KeepPlaying, incoming.PrimaryTrack.PlaybackSpeed, currentLocalNormalizedTime, false);
            }

            lastEpoch = incoming.Epoch;
            lastStateRevision = incoming.StateRevision;
            if (epochChanged) lastActionTriggerSeq = incoming.ActionTriggerSeq;
            else if (triggerAction) lastActionTriggerSeq = incoming.ActionTriggerSeq;

            int targetHash = incoming.PrimaryTrack.StateOrClipHash;
            float baseSpeed = incoming.PrimaryTrack.PlaybackSpeed;
            bool stateChanged = epochChanged || targetHash != currentLocalStateHash || targetHash != lastStateHash;
            lastStateHash = targetHash;

            if (stateChanged)
            {
                return new AnimationSyncDecision(
                    AnimationSyncAction.CrossFadeOrSnap,
                    baseSpeed,
                    incoming.PrimaryTrack.NormalizedTime,
                    triggerAction);
            }

            float targetTime = incoming.PrimaryTrack.NormalizedTime;
            float delta = ComputePhaseDelta(currentLocalNormalizedTime, targetTime, incoming.PrimaryTrack.IsLoop);
            float absDelta = Math.Abs(delta);

            if (absDelta <= PhaseDeadzone)
                return new AnimationSyncDecision(AnimationSyncAction.KeepPlaying, baseSpeed, currentLocalNormalizedTime, triggerAction);

            if (absDelta >= HardResyncThreshold)
                return new AnimationSyncDecision(AnimationSyncAction.CrossFadeOrSnap, baseSpeed, targetTime, triggerAction);

            float mult = delta > 0f ? MaxCatchupSpeedMultiplier : MinCatchupSpeedMultiplier;
            return new AnimationSyncDecision(AnimationSyncAction.SpeedCatchup, baseSpeed * mult, targetTime, triggerAction);
        }

        private static float ComputePhaseDelta(float localTime, float remoteTime, bool isLoop)
        {
            if (!isLoop) return remoteTime - localTime;
            float a = localTime - (float)Math.Floor(localTime);
            float b = remoteTime - (float)Math.Floor(remoteTime);
            float diff = b - a;
            if (diff > 0.5f) diff -= 1f;
            else if (diff < -0.5f) diff += 1f;
            return diff;
        }
    }

    /// <summary>
    /// Pluggable animation visual driver implemented for Unity Animator (2D/3D), 2D SpriteFrame, or Spine.
    /// </summary>
    public interface IActorAnimationDriver
    {
        void ApplySnapshot(in ActorAnimationSnapshot snapshot, bool isProxy, bool isReconcileReplay = false);
        void ResetPresentation();
    }

    [Flags]
    public enum ReplicatedCombatFlags : byte
    {
        None = 0,
        IsDead = 1 << 0,
        IsDying = 1 << 1,
        IsDamageImmune = 1 << 2,
        HasVisibleDamageImmunity = 1 << 3,
        IsDodging = 1 << 4,
        IsKnockedBack = 1 << 5,
        IsPoiseBroken = 1 << 6
    }

    /// <summary>
    /// Compact authoritative actor state + combat + animation snapshot shared across 2D/3D hosts and observers.
    /// </summary>
    [Serializable]
    public struct ActorReplicationSnapshot
    {
        public uint Tick;
        public uint Epoch;
        public int StateIdHash;
        public float StateElapsedSeconds;
        public float Health;
        public float MaxHealth;
        public float Shield;
        public float Poise;
        public byte SuperArmorTier;
        public ReplicatedCombatFlags CombatFlags;
        public ActorAnimationSnapshot Animation;

        public bool IsValid =>
            Epoch != 0u &&
            float.IsFinite(StateElapsedSeconds) && StateElapsedSeconds >= 0f &&
            float.IsFinite(Health) && float.IsFinite(MaxHealth) &&
            float.IsFinite(Shield) && float.IsFinite(Poise);
    }

    /// <summary>
    /// Bounded idempotent receipt ledger guaranteeing each authoritative combat/parry/death receipt
    /// executes local VFX/SFX/UI presentation at most once across observers and reconnect replays.
    /// </summary>
    public sealed class CombatReceiptLedger
    {
        private readonly HashSet<ulong> seen = new();
        private readonly Queue<ulong> order = new();
        private readonly int capacity;
        private uint currentEpoch;

        public CombatReceiptLedger(int capacity = 256)
        {
            if (capacity < 8) throw new ArgumentOutOfRangeException(nameof(capacity));
            this.capacity = capacity;
        }

        public int Count => seen.Count;
        public uint CurrentEpoch => currentEpoch;

        public void Clear()
        {
            seen.Clear();
            order.Clear();
            currentEpoch = 0u;
        }

        /// <summary>
        /// Attempts to admit receipt (<paramref name="epoch"/>, <paramref name="sequence"/>).
        /// Returns false for stale epochs or already-processed receipts.
        /// </summary>
        public bool TryAdmit(uint epoch, uint sequence)
        {
            if (sequence == 0u) return false;
            if (currentEpoch != 0u && epoch < currentEpoch) return false;

            if (epoch > currentEpoch)
            {
                seen.Clear();
                order.Clear();
                currentEpoch = epoch;
            }

            ulong key = ((ulong)epoch << 32) | sequence;
            if (!seen.Add(key)) return false;

            order.Enqueue(key);
            while (order.Count > capacity)
                seen.Remove(order.Dequeue());
            return true;
        }
    }
}
