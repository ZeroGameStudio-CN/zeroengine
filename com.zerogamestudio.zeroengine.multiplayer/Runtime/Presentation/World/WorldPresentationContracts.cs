using System;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Presentation
{
    /// <summary>
    /// Selects how a visual or audio presentation effect is synchronized across peers.
    /// Precedence: prefer <see cref="StateDerived"/> when existing authoritative state reproduces it,
    /// <see cref="Cue"/> for fire-and-forget bursts, and <see cref="Lease"/> only for continuous or dynamic lifetimes.
    /// </summary>
    public enum WorldPresentationReplicationMode : byte
    {
        StateDerived = 0,
        Cue = 1,
        Lease = 2
    }

    /// <summary>
    /// Declares who should receive and play a presentation request before any local object is spawned.
    /// </summary>
    public enum WorldPresentationDeliveryMode : byte
    {
        Shared = 0,
        Local = 1,
        OwnerScreen = 2
    }

    /// <summary>
    /// Per-effect network delivery guarantee for fire-and-forget cues and lease updates.
    /// </summary>
    public enum WorldPresentationReliability : byte
    {
        Unreliable = 0,
        Reliable = 1
    }

    /// <summary>
    /// Admission priority under event or particle system budgets.
    /// Higher-priority cues (e.g., ultimate bursts or combat telegraphs) are never starved by cosmetic hit bursts.
    /// </summary>
    public enum WorldPresentationPriority : byte
    {
        Cosmetic = 0,
        Combat = 1,
        Critical = 2
    }

    [Flags]
    public enum WorldPresentationFlags : ushort
    {
        None = 0,
        IgnoreVfxIntensity = 1 << 0,
        UsesCardOpacity = 1 << 1,
        HostReplica = 1 << 2,
        Hidden = 1 << 3
    }

    public enum WorldPresentationAnchorKind : byte
    {
        None = 0,
        Actor = 1,
        Entity = 2
    }

    /// <summary>
    /// Transport-neutral world attachment anchor referencing either a replicated actor or network entity plus optional socket path.
    /// </summary>
    public readonly struct WorldPresentationAnchor : IEquatable<WorldPresentationAnchor>
    {
        public const int MaximumSocketPathLength = 128;

        public WorldPresentationAnchor(
            WorldPresentationAnchorKind kind,
            int actorId,
            NetworkEntityKey entityKey,
            string socketPath = "")
        {
            Kind = kind;
            ActorId = actorId;
            EntityKey = entityKey;
            SocketPath = socketPath ?? string.Empty;
        }

        public WorldPresentationAnchorKind Kind { get; }
        public int ActorId { get; }
        public NetworkEntityKey EntityKey { get; }
        public string SocketPath { get; }

        public bool IsAttached => Kind != WorldPresentationAnchorKind.None;

        public bool IsValid
        {
            get
            {
                if (SocketPath != null && SocketPath.Length > MaximumSocketPathLength)
                {
                    return false;
                }

                switch (Kind)
                {
                    case WorldPresentationAnchorKind.None:
                        return ActorId == -1 && !EntityKey.IsValid && string.IsNullOrEmpty(SocketPath);
                    case WorldPresentationAnchorKind.Actor:
                        return ActorId >= 0 && !EntityKey.IsValid;
                    case WorldPresentationAnchorKind.Entity:
                        return ActorId == -1 && EntityKey.IsValid;
                    default:
                        return false;
                }
            }
        }

        public static WorldPresentationAnchor None =>
            new WorldPresentationAnchor(WorldPresentationAnchorKind.None, -1, default, string.Empty);

        public static WorldPresentationAnchor ForActor(int actorId, string socketPath = "") =>
            new WorldPresentationAnchor(WorldPresentationAnchorKind.Actor, actorId, default, socketPath);

        public static WorldPresentationAnchor ForEntity(NetworkEntityKey entityKey, string socketPath = "") =>
            new WorldPresentationAnchor(WorldPresentationAnchorKind.Entity, -1, entityKey, socketPath);

        public bool Equals(WorldPresentationAnchor other) =>
            Kind == other.Kind &&
            ActorId == other.ActorId &&
            EntityKey == other.EntityKey &&
            string.Equals(SocketPath, other.SocketPath, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is WorldPresentationAnchor other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)Kind;
                hash = (hash * 397) ^ ActorId;
                hash = (hash * 397) ^ EntityKey.GetHashCode();
                hash = (hash * 397) ^ (SocketPath != null ? StringComparer.Ordinal.GetHashCode(SocketPath) : 0);
                return hash;
            }
        }

        public static bool operator ==(WorldPresentationAnchor left, WorldPresentationAnchor right) => left.Equals(right);
        public static bool operator !=(WorldPresentationAnchor left, WorldPresentationAnchor right) => !left.Equals(right);
    }

    /// <summary>
    /// Links a presentation cue or lease to the player input that anticipated it locally, enabling
    /// reversible prediction adoption without swallowing distinct authoritative occurrences.
    /// </summary>
    public readonly struct WorldPresentationCause : IEquatable<WorldPresentationCause>
    {
        public WorldPresentationCause(int actorId, uint inputSequence, byte slot, ushort cue)
        {
            ActorId = actorId;
            InputSequence = inputSequence;
            Slot = slot;
            Cue = cue;
        }

        public int ActorId { get; }
        public uint InputSequence { get; }
        public byte Slot { get; }
        public ushort Cue { get; }

        public bool IsValid => ActorId >= 0 && InputSequence != 0u && Cue != 0;

        public uint DeriveSeed(uint salt = 0u) =>
            DeriveDeterministicSeed(InputSequence ^ ((uint)Slot << 24) ^ ((uint)ActorId << 16), unchecked(Cue + salt));

        public static uint DeriveDeterministicSeed(uint baseSeed, uint index)
        {
            uint value = unchecked(baseSeed + 0x9e3779b9u * (index + 1u));
            value = unchecked((value ^ (value >> 16)) * 0x85ebca6bu);
            value = unchecked((value ^ (value >> 13)) * 0xc2b2ae35u);
            return (value ^ (value >> 16)) | 1u;
        }

        public bool Equals(WorldPresentationCause other) =>
            ActorId == other.ActorId &&
            InputSequence == other.InputSequence &&
            Slot == other.Slot &&
            Cue == other.Cue;

        public override bool Equals(object obj) => obj is WorldPresentationCause other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = ActorId;
                hash = (hash * 397) ^ (int)InputSequence;
                hash = (hash * 397) ^ Slot;
                hash = (hash * 397) ^ Cue;
                return hash;
            }
        }

        public static bool operator ==(WorldPresentationCause left, WorldPresentationCause right) => left.Equals(right);
        public static bool operator !=(WorldPresentationCause left, WorldPresentationCause right) => !left.Equals(right);
    }

    /// <summary>
    /// Pure C# spatial transform snapshot (position, unit quaternion rotation, scale) with strict wire validation.
    /// </summary>
    public readonly struct WorldPresentationPose : IEquatable<WorldPresentationPose>
    {
        public const float MaximumPositionMagnitude = 100000f;
        public const float MaximumScaleMagnitude = 1000f;

        public WorldPresentationPose(
            float posX, float posY, float posZ,
            float rotX, float rotY, float rotZ, float rotW,
            float scaleX, float scaleY, float scaleZ)
        {
            PosX = posX;
            PosY = posY;
            PosZ = posZ;
            RotX = rotX;
            RotY = rotY;
            RotZ = rotZ;
            RotW = rotW;
            ScaleX = scaleX;
            ScaleY = scaleY;
            ScaleZ = scaleZ;
        }

        public float PosX { get; }
        public float PosY { get; }
        public float PosZ { get; }
        public float RotX { get; }
        public float RotY { get; }
        public float RotZ { get; }
        public float RotW { get; }
        public float ScaleX { get; }
        public float ScaleY { get; }
        public float ScaleZ { get; }

        public static WorldPresentationPose Identity =>
            new WorldPresentationPose(0f, 0f, 0f, 0f, 0f, 0f, 1f, 1f, 1f, 1f);

        public bool IsValid
        {
            get
            {
                if (!IsBoundedFinite(PosX, MaximumPositionMagnitude) ||
                    !IsBoundedFinite(PosY, MaximumPositionMagnitude) ||
                    !IsBoundedFinite(PosZ, MaximumPositionMagnitude) ||
                    !IsBoundedFinite(ScaleX, MaximumScaleMagnitude) ||
                    !IsBoundedFinite(ScaleY, MaximumScaleMagnitude) ||
                    !IsBoundedFinite(ScaleZ, MaximumScaleMagnitude) ||
                    !IsFinite(RotX) || !IsFinite(RotY) || !IsFinite(RotZ) || !IsFinite(RotW))
                {
                    return false;
                }

                float dot = RotX * RotX + RotY * RotY + RotZ * RotZ + RotW * RotW;
                return IsFinite(dot) && Math.Abs(dot - 1f) <= 0.01f;
            }
        }

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private static bool IsBoundedFinite(float v, float limit) =>
            IsFinite(v) && Math.Abs(v) <= limit;

        public bool Equals(WorldPresentationPose other) =>
            PosX.Equals(other.PosX) && PosY.Equals(other.PosY) && PosZ.Equals(other.PosZ) &&
            RotX.Equals(other.RotX) && RotY.Equals(other.RotY) && RotZ.Equals(other.RotZ) && RotW.Equals(other.RotW) &&
            ScaleX.Equals(other.ScaleX) && ScaleY.Equals(other.ScaleY) && ScaleZ.Equals(other.ScaleZ);

        public override bool Equals(object obj) => obj is WorldPresentationPose other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = PosX.GetHashCode();
                hash = (hash * 397) ^ PosY.GetHashCode();
                hash = (hash * 397) ^ PosZ.GetHashCode();
                hash = (hash * 397) ^ RotW.GetHashCode();
                hash = (hash * 397) ^ ScaleX.GetHashCode();
                return hash;
            }
        }

        public static bool operator ==(WorldPresentationPose left, WorldPresentationPose right) => left.Equals(right);
        public static bool operator !=(WorldPresentationPose left, WorldPresentationPose right) => !left.Equals(right);
    }

    /// <summary>
    /// Fire-and-forget world presentation cue (hit blood, crits, dodge/slide dust, ultimate bursts, death bursts).
    /// Never enters persistent lease tracking, 50ms sampling, or late-join baseline replay.
    /// </summary>
    public readonly struct WorldPresentationCue
    {
        public const int MaximumRecipeLength = 512;
        public const int MaximumMetadataBytes = 256;
        public const float MaximumPlaybackSpeed = 100f;

        public WorldPresentationCue(
            uint epoch,
            uint eventId,
            uint authorityTick,
            string recipeId,
            uint seed,
            WorldPresentationPose pose,
            WorldPresentationAnchor anchor,
            WorldPresentationCause cause = default,
            WorldPresentationPriority priority = WorldPresentationPriority.Cosmetic,
            WorldPresentationReliability reliability = WorldPresentationReliability.Unreliable,
            float playbackSpeed = 1f,
            WorldPresentationFlags flags = WorldPresentationFlags.None,
            byte[] metadata = null)
        {
            Epoch = epoch;
            EventId = eventId;
            AuthorityTick = authorityTick;
            RecipeId = recipeId ?? string.Empty;
            Seed = seed;
            Pose = pose;
            Anchor = anchor;
            Cause = cause;
            Priority = priority;
            Reliability = reliability;
            PlaybackSpeed = playbackSpeed;
            Flags = flags;
            Metadata = metadata;
        }

        public uint Epoch { get; }
        public uint EventId { get; }
        public uint AuthorityTick { get; }
        public string RecipeId { get; }
        public uint Seed { get; }
        public WorldPresentationPose Pose { get; }
        public WorldPresentationAnchor Anchor { get; }
        public WorldPresentationCause Cause { get; }
        public WorldPresentationPriority Priority { get; }
        public WorldPresentationReliability Reliability { get; }
        public float PlaybackSpeed { get; }
        public WorldPresentationFlags Flags { get; }
        public byte[] Metadata { get; }

        public bool IsValid =>
            Epoch != 0u &&
            EventId != 0u &&
            !string.IsNullOrWhiteSpace(RecipeId) &&
            RecipeId.Length <= MaximumRecipeLength &&
            Pose.IsValid &&
            Anchor.IsValid &&
            !float.IsNaN(PlaybackSpeed) &&
            !float.IsInfinity(PlaybackSpeed) &&
            PlaybackSpeed >= 0f &&
            PlaybackSpeed <= MaximumPlaybackSpeed &&
            (Metadata == null || Metadata.Length <= MaximumMetadataBytes);

        public int EstimateWireBytes() =>
            48 + (RecipeId != null ? RecipeId.Length : 0) +
            (Anchor.SocketPath != null ? Anchor.SocketPath.Length : 0) +
            (Metadata != null ? Metadata.Length : 0);
    }

    /// <summary>
    /// Persistent or dynamic world presentation lease snapshot supporting Begin/Change/End and late-join baseline recovery.
    /// </summary>
    public readonly struct WorldPresentationLeaseSnapshot
    {
        public const int MaximumVisualPayloadBytes = 32768;
        public const int MaximumClockPayloadBytes = 4096;
        public const float MaximumAgeSeconds = 86400f;

        public WorldPresentationLeaseSnapshot(
            uint epoch,
            uint instanceId,
            uint revision,
            ReplicatedLeaseOperation operation,
            uint authorityTick,
            string recipeId,
            uint seed,
            WorldPresentationPose pose,
            WorldPresentationAnchor anchor,
            WorldPresentationCause cause = default,
            WorldPresentationPriority priority = WorldPresentationPriority.Combat,
            float ageSeconds = 0f,
            float playbackSpeed = 1f,
            WorldPresentationFlags flags = WorldPresentationFlags.None,
            byte[] visualPayload = null,
            byte[] clockPayload = null)
        {
            Epoch = epoch;
            InstanceId = instanceId;
            Revision = revision;
            Operation = operation;
            AuthorityTick = authorityTick;
            RecipeId = recipeId ?? string.Empty;
            Seed = seed;
            Pose = pose;
            Anchor = anchor;
            Cause = cause;
            Priority = priority;
            AgeSeconds = ageSeconds;
            PlaybackSpeed = playbackSpeed;
            Flags = flags;
            VisualPayload = visualPayload;
            ClockPayload = clockPayload;
        }

        public uint Epoch { get; }
        public uint InstanceId { get; }
        public uint Revision { get; }
        public ReplicatedLeaseOperation Operation { get; }
        public uint AuthorityTick { get; }
        public string RecipeId { get; }
        public uint Seed { get; }
        public WorldPresentationPose Pose { get; }
        public WorldPresentationAnchor Anchor { get; }
        public WorldPresentationCause Cause { get; }
        public WorldPresentationPriority Priority { get; }
        public float AgeSeconds { get; }
        public float PlaybackSpeed { get; }
        public WorldPresentationFlags Flags { get; }
        public byte[] VisualPayload { get; }
        public byte[] ClockPayload { get; }

        public bool IsHidden => (Flags & WorldPresentationFlags.Hidden) != 0;

        public ReplicatedLeaseUpdate ToLeaseUpdate() =>
            new ReplicatedLeaseUpdate(Epoch, InstanceId, Revision, Operation);

        public bool IsValid =>
            Epoch != 0u &&
            InstanceId != 0u &&
            Revision != 0u &&
            (Operation == ReplicatedLeaseOperation.Begin ||
             Operation == ReplicatedLeaseOperation.Change ||
             Operation == ReplicatedLeaseOperation.End) &&
            (Operation == ReplicatedLeaseOperation.End ||
             (!string.IsNullOrWhiteSpace(RecipeId) &&
              RecipeId.Length <= WorldPresentationCue.MaximumRecipeLength &&
              Pose.IsValid &&
              Anchor.IsValid)) &&
            !float.IsNaN(AgeSeconds) && !float.IsInfinity(AgeSeconds) && AgeSeconds >= 0f && AgeSeconds <= MaximumAgeSeconds &&
            !float.IsNaN(PlaybackSpeed) && !float.IsInfinity(PlaybackSpeed) && PlaybackSpeed >= 0f && PlaybackSpeed <= WorldPresentationCue.MaximumPlaybackSpeed &&
            (VisualPayload == null || VisualPayload.Length <= MaximumVisualPayloadBytes) &&
            (ClockPayload == null || ClockPayload.Length <= MaximumClockPayloadBytes);

        public int EstimateWireBytes() =>
            64 + (RecipeId != null ? RecipeId.Length : 0) +
            (Anchor.SocketPath != null ? Anchor.SocketPath.Length : 0) +
            (VisualPayload != null ? VisualPayload.Length : 0) +
            (ClockPayload != null ? ClockPayload.Length : 0);
    }

    /// <summary>
    /// Wire batch delivered over a transport channel (separated by reliability so cosmetic cues never congest reliable streams).
    /// </summary>
    public readonly struct WorldPresentationBatch
    {
        public const int MaximumCuesPerBatch = 64;
        public const int MaximumLeasesPerBatch = 64;

        public WorldPresentationBatch(
            uint epoch,
            uint sequence,
            uint authorityTick,
            bool enabled,
            bool isBaseline,
            WorldPresentationCue[] cues,
            WorldPresentationLeaseSnapshot[] leases,
            WorldPresentationReliability reliability)
        {
            Epoch = epoch;
            Sequence = sequence;
            AuthorityTick = authorityTick;
            Enabled = enabled;
            IsBaseline = isBaseline;
            Cues = cues ?? Array.Empty<WorldPresentationCue>();
            Leases = leases ?? Array.Empty<WorldPresentationLeaseSnapshot>();
            Reliability = reliability;
        }

        public uint Epoch { get; }
        public uint Sequence { get; }
        public uint AuthorityTick { get; }
        public bool Enabled { get; }
        public bool IsBaseline { get; }
        public WorldPresentationCue[] Cues { get; }
        public WorldPresentationLeaseSnapshot[] Leases { get; }
        public WorldPresentationReliability Reliability { get; }

        public bool IsValid
        {
            get
            {
                if (Epoch == 0u || Sequence == 0u)
                {
                    return false;
                }

                if (Cues == null || Leases == null ||
                    Cues.Length > MaximumCuesPerBatch ||
                    Leases.Length > MaximumLeasesPerBatch)
                {
                    return false;
                }

                if (IsBaseline && Cues.Length > 0)
                {
                    return false;
                }

                for (int i = 0; i < Cues.Length; i++)
                {
                    if (!Cues[i].IsValid || Cues[i].Epoch != Epoch)
                    {
                        return false;
                    }
                }

                for (int i = 0; i < Leases.Length; i++)
                {
                    if (!Leases[i].IsValid || Leases[i].Epoch != Epoch)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        public int EstimateWireBytes()
        {
            int bytes = 24;
            if (Cues != null)
            {
                for (int i = 0; i < Cues.Length; i++) bytes += Cues[i].EstimateWireBytes();
            }

            if (Leases != null)
            {
                for (int i = 0; i < Leases.Length; i++) bytes += Leases[i].EstimateWireBytes();
            }

            return bytes;
        }
    }
}
