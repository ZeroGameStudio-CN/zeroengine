#if ZEROENGINE_MULTIPLAYER_FISHNET
using FishNet.Broadcast;

namespace ZeroEngine.Multiplayer.FishNet
{
    /// <summary>
    /// Transport-only FishNet broadcast carrying a compact-encoded batch of
    /// <c>ReplicatedBloodWorldCue</c> entries (20Hz, &lt;= 2 cues/batch, Unreliable).
    /// Zero dependency on <c>ZeroEngine.Render</c>.
    /// </summary>
    public struct VisualBloodWorldBatchBroadcast : IBroadcast
    {
        public uint Epoch;
        public uint RoomGeneration;
        public float RoomOriginX;
        public float RoomOriginY;
        public float RoomOriginZ;
        public byte[] Payload;
    }

    /// <summary>
    /// Transport-only FishNet broadcast carrying the bounded (&lt;= 8) room persistent floor blood puddle
    /// reconnect baseline (Reliable, sent on room entry or peer restore).
    /// </summary>
    public struct VisualFloorResidueBaselineBroadcast : IBroadcast
    {
        public uint Epoch;
        public uint RoomGeneration;
        public float RoomOriginX;
        public float RoomOriginY;
        public float RoomOriginZ;
        public byte[] Payload;
    }

    /// <summary>
    /// Transport-only FishNet broadcast carrying a compact 4-byte afterimage cue targeting a specific
    /// replicated entity (Unreliable).
    /// </summary>
    public struct VisualAfterImageCueBroadcast : IBroadcast
    {
        public uint Epoch;
        public uint RoomGeneration;
        public ulong EntityId;
        public uint EntityGeneration;
        public byte PresetId;
        public byte SourceMask;
        public ushort DurationTicks;
    }
}
#endif
