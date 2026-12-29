#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using UnityEngine;
using ZeroEngine.Multiplayer.Presence;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.FishNet
{
    public struct PointerPoseIngressWireBroadcast : IBroadcast
    {
        public uint Sequence;
        public ulong OccupancyGeneration;
        public uint GateGeneration;
        public byte CoordinateSpace;
        public byte InputSource;
        public ushort QuantizedX;
        public ushort QuantizedY;
        public ushort QuantizedZ;
        public uint SemanticTargetId;
        public uint MapVersion;
    }

    public struct PointerPoseBatchWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public uint GateGeneration;
        public byte[] PackedPoses;
    }

    public struct PointerStyleWireBroadcast : IBroadcast
    {
        public byte SeatIndex;
        public ulong OccupancyGeneration;
        public uint StyleVersion;
        public string StyleKey;
    }

    public struct PointerBaselineWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public bool IsEnabled;
        public uint GateGeneration;
        public float BoundsMinX;
        public float BoundsMaxX;
        public float BoundsMinY;
        public float BoundsMaxY;
        public float BoundsMinZ;
        public float BoundsMaxZ;
        public uint MapVersion;
        public byte[] PackedEntries;
    }

    public struct PointerActionWireBroadcast : IBroadcast
    {
        public uint ActionSequence;
        public byte SeatIndex;
        public ulong OccupancyGeneration;
        public uint GateGeneration;
        public byte ActionKind;
        public byte CoordinateSpace;
        public byte InputSource;
        public ushort QuantizedX;
        public ushort QuantizedY;
        public ushort QuantizedZ;
        public byte ActionStyleId;
        public uint EffectivePoseSequence;
        public uint SemanticTargetId;
        public uint MapVersion;
    }

    public struct PointerPhaseGateWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public bool IsEnabled;
        public uint GateGeneration;
    }

    public struct ChatSendWireBroadcast : IBroadcast
    {
        public byte ChannelKind;
        public byte MessageKind;
        public string ContentOrKey;
        public string[] Args;
        public int PresetId;
        public byte DeliveryFlags;
        public int TargetSeatIndex;
        public uint ClientRequestId;
    }

    public struct ChatEnvelopeWireBroadcast : IBroadcast
    {
        public ulong MessageId;
        public uint StateEpoch;
        public int SenderSeatIndex;
        public string SenderDisplayName;
        public byte ChannelKind;
        public byte MessageKind;
        public string ContentOrKey;
        public string[] Args;
        public int PresetId;
        public byte DeliveryFlags;
        public long ServerUnixMs;
        public int TargetSeatIndex;
    }

    public struct SeatFocusWireBroadcast : IBroadcast
    {
        public uint StateEpoch;
        public byte ObserverSeatIndex;
        public ulong ObserverOccupancyGeneration;
        public int TargetSeatIndex;
        public ulong TargetOccupancyGeneration;
        public uint Revision;
        public bool IsClearing;
    }

    public struct SeatFocusBaselineWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public uint Revision;
        public byte[] PackedLinks;
    }

    public struct ModerationKickWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public int SeatIndex;
        public string ReasonKey;
    }

    public struct RoomDisbandWireBroadcast : IBroadcast
    {
        public string SessionId;
        public uint StateEpoch;
        public string ReasonKey;
    }

    /// <summary>
    /// Capability gating and compact binary wire codecs for <see cref="FishNetPresenceChannel"/>.
    /// Enforces pre-decode byte/count bounds before allocating or mutating authority/mirror state.
    /// </summary>
    public static class PresenceWireCodec
    {
        public const int PoseEntryWireBytes = 28; // packed binary entry (4+1+8+1+2+2+2+4+4)
        public const int PoseHeaderBaseBytes = 24; // FishNet broadcast header + SessionId len + StateEpoch + GateGen + array len
        public const int FocusLinkWireBytes = 26;
        public const int MaxPointerBaselineBytes = 8192;
        public const int MaxFocusBaselineBytes = 1024;
        public const int MaxInboundTextChars = 2048;
        public const int MaxInboundArgsCount = 32;
        public const int MaxInboundArgChars = 512;
        public const int MaxInboundStyleKeyBytes = 128;

        public static bool ShouldSendToPeer(PresenceCapabilities peerCapabilities, PresenceCapabilities requiredFeature)
        {
            return PresenceCapabilityNegotiator.HasPresenceV1(peerCapabilities) &&
                   PresenceCapabilityNegotiator.Supports(peerCapabilities, requiredFeature);
        }

        public static bool ShouldDeliverChatFeedbackToPeer(PresenceCapabilities peerCapabilities)
        {
            return ShouldSendToPeer(peerCapabilities, PresenceCapabilities.Chat) ||
                   ShouldSendToPeer(peerCapabilities, PresenceCapabilities.Danmaku);
        }

        public static bool TryApplyPointerPhaseGateToMirror(
            PointerPresenceMirror mirror,
            in PointerPhaseGateWireBroadcast msg)
        {
            if (mirror == null || msg.StateEpoch == 0u)
            {
                return false;
            }

            if (!mirror.SessionId.IsEmpty)
            {
                if (string.IsNullOrEmpty(msg.SessionId) ||
                    !string.Equals(mirror.SessionId.Value, msg.SessionId, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (mirror.StateEpoch != 0u && msg.StateEpoch != mirror.StateEpoch)
            {
                return false;
            }

            mirror.ApplyGateState(msg.IsEnabled, msg.GateGeneration);
            return true;
        }

        public static bool ShouldAcceptModerationNotice(RoomSnapshot activeRoom, string noticeSessionId)
        {
            if (activeRoom == null)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(noticeSessionId))
            {
                return false;
            }

            if (!activeRoom.SessionId.IsEmpty &&
                !string.Equals(activeRoom.SessionId.Value, noticeSessionId.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }

        public static bool ShouldRelayPoseBatchToSeat(in PointerPoseBatch batch, int recipientSeatIndex)
        {
            IReadOnlyList<PointerPoseSample> samples = batch.Samples;
            if (samples == null || samples.Count == 0)
            {
                return false;
            }

            if (recipientSeatIndex < 0)
            {
                return true;
            }

            for (int i = 0; i < samples.Count; i++)
            {
                if (samples[i].SeatIndex != recipientSeatIndex)
                {
                    return true;
                }
            }

            return false;
        }

        public static PointerPoseBatchWireBroadcast EncodePoseBatch(in PointerPoseBatch batch)
        {
            IReadOnlyList<PointerPoseSample> samples = batch.Samples;
            int sessionIdBytes = string.IsNullOrEmpty(batch.SessionId.Value)
                ? 0
                : Encoding.UTF8.GetByteCount(batch.SessionId.Value);
            int headerOverhead = PoseHeaderBaseBytes + sessionIdBytes;
            int maxEntriesByMtu = headerOverhead >= PointerPresenceConstants.MaxMtuBatchBytes
                ? 0
                : (PointerPresenceConstants.MaxMtuBatchBytes - headerOverhead) / PoseEntryWireBytes;
            int maxEntries = Math.Min(PointerPresenceConstants.MaxSeats, maxEntriesByMtu);
            int count = samples == null ? 0 : Math.Min(samples.Count, maxEntries);
            byte[] buffer = new byte[count * PoseEntryWireBytes];

            using (var stream = new MemoryStream(buffer, writable: true))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                for (int i = 0; i < count; i++)
                {
                    PointerPoseSample s = samples[i];
                    writer.Write(s.Sequence);
                    writer.Write(s.SeatIndex);
                    writer.Write(s.OccupancyGeneration);
                    byte packedMeta = (byte)((((byte)s.CoordinateSpace & 0x0F) << 4) | ((byte)s.InputSource & 0x0F));
                    writer.Write(packedMeta);
                    writer.Write(s.QuantizedX);
                    writer.Write(s.QuantizedY);
                    writer.Write(s.QuantizedZ);
                    writer.Write(s.SemanticTargetId);
                    writer.Write(s.MapVersion);
                }
            }

            return new PointerPoseBatchWireBroadcast
            {
                SessionId = batch.SessionId.Value,
                StateEpoch = batch.StateEpoch,
                GateGeneration = batch.GateGeneration,
                PackedPoses = buffer
            };
        }

        public static bool TryDecodePoseBatch(
            in PointerPoseBatchWireBroadcast wire,
            out PointerPoseBatch batch)
        {
            batch = default(PointerPoseBatch);
            byte[] data = wire.PackedPoses;
            int sessionIdBytes = string.IsNullOrEmpty(wire.SessionId)
                ? 0
                : Encoding.UTF8.GetByteCount(wire.SessionId);
            int headerOverhead = PoseHeaderBaseBytes + sessionIdBytes;
            if (wire.StateEpoch == 0u || data == null || data.Length == 0 ||
                headerOverhead + data.Length > PointerPresenceConstants.MaxMtuBatchBytes ||
                (data.Length % PoseEntryWireBytes) != 0)
            {
                return false;
            }

            int count = data.Length / PoseEntryWireBytes;
            if (count > PointerPresenceConstants.MaxSeats)
            {
                return false;
            }

            PointerPoseSample[] samples = new PointerPoseSample[count];
            using (var stream = new MemoryStream(data, writable: false))
            using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
            {
                for (int i = 0; i < count; i++)
                {
                    uint sequence = reader.ReadUInt32();
                    byte seatIndex = reader.ReadByte();
                    ulong occGen = reader.ReadUInt64();
                    byte packedMeta = reader.ReadByte();
                    PointerCoordinateSpace space = (PointerCoordinateSpace)((packedMeta >> 4) & 0x0F);
                    PointerInputSourceKind inputSource = (PointerInputSourceKind)(packedMeta & 0x0F);
                    ushort qx = reader.ReadUInt16();
                    ushort qy = reader.ReadUInt16();
                    ushort qz = reader.ReadUInt16();
                    uint semanticTargetId = reader.ReadUInt32();
                    uint mapVersion = reader.ReadUInt32();

                    samples[i] = new PointerPoseSample(
                        sequence,
                        seatIndex,
                        occGen,
                        wire.GateGeneration,
                        space,
                        inputSource,
                        qx,
                        qy,
                        qz,
                        semanticTargetId,
                        mapVersion);
                }
            }

            batch = new PointerPoseBatch(
                new SessionId(wire.SessionId ?? string.Empty),
                wire.StateEpoch,
                wire.GateGeneration,
                headerOverhead + data.Length,
                samples);
            return true;
        }

        public static PointerBaselineWireBroadcast EncodePointerBaseline(in PointerBaselineSnapshot baseline)
        {
            IReadOnlyList<PointerBaselineEntry> entries = baseline.Entries;
            int count = entries == null ? 0 : Math.Min(entries.Count, PointerPresenceConstants.MaxSeats);

            using (var stream = new MemoryStream(count * 64 + 8))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write((byte)count);
                for (int i = 0; i < count; i++)
                {
                    PointerBaselineEntry e = entries[i];
                    writer.Write(e.SeatIndex);
                    writer.Write(e.OccupancyGeneration);
                    writer.Write(e.GateGeneration);
                    writer.Write(e.EffectivePoseSequence);
                    byte flags = (byte)((e.IsHidden ? 1 : 0) | (e.HasPose ? 2 : 0));
                    writer.Write(flags);
                    writer.Write(e.StyleVersion);

                    byte[] keyBytes = string.IsNullOrEmpty(e.StyleKey)
                        ? Array.Empty<byte>()
                        : Encoding.UTF8.GetBytes(e.StyleKey);
                    int keyLen = Math.Min(keyBytes.Length, MaxInboundStyleKeyBytes);
                    writer.Write((ushort)keyLen);
                    if (keyLen > 0)
                    {
                        writer.Write(keyBytes, 0, keyLen);
                    }

                    if (e.HasPose)
                    {
                        PointerPoseSample p = e.LatestPose;
                        writer.Write(p.Sequence);
                        byte packedMeta = (byte)((((byte)p.CoordinateSpace & 0x0F) << 4) | ((byte)p.InputSource & 0x0F));
                        writer.Write(packedMeta);
                        writer.Write(p.QuantizedX);
                        writer.Write(p.QuantizedY);
                        writer.Write(p.QuantizedZ);
                        writer.Write(p.SemanticTargetId);
                        writer.Write(p.MapVersion);
                    }
                }

                return new PointerBaselineWireBroadcast
                {
                    SessionId = baseline.SessionId.Value,
                    StateEpoch = baseline.StateEpoch,
                    IsEnabled = baseline.IsEnabled,
                    GateGeneration = baseline.GateGeneration,
                    BoundsMinX = baseline.WorldBounds.MinX,
                    BoundsMaxX = baseline.WorldBounds.MaxX,
                    BoundsMinY = baseline.WorldBounds.MinY,
                    BoundsMaxY = baseline.WorldBounds.MaxY,
                    BoundsMinZ = baseline.WorldBounds.MinZ,
                    BoundsMaxZ = baseline.WorldBounds.MaxZ,
                    MapVersion = baseline.WorldBounds.MapVersion,
                    PackedEntries = stream.ToArray()
                };
            }
        }

        public static bool TryDecodePointerBaseline(
            in PointerBaselineWireBroadcast wire,
            out PointerBaselineSnapshot baseline)
        {
            baseline = default(PointerBaselineSnapshot);
            byte[] data = wire.PackedEntries;
            if (wire.StateEpoch == 0u || data == null || data.Length < 1 || data.Length > MaxPointerBaselineBytes)
            {
                return false;
            }

            try
            {
                using (var stream = new MemoryStream(data, writable: false))
                using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
                {
                    int count = reader.ReadByte();
                    if (count > PointerPresenceConstants.MaxSeats)
                    {
                        return false;
                    }

                    PointerBaselineEntry[] entries = new PointerBaselineEntry[count];
                    for (int i = 0; i < count; i++)
                    {
                        byte seatIndex = reader.ReadByte();
                        ulong occGen = reader.ReadUInt64();
                        uint gateGen = reader.ReadUInt32();
                        uint effectiveSeq = reader.ReadUInt32();
                        byte flags = reader.ReadByte();
                        bool isHidden = (flags & 1) != 0;
                        bool hasPose = (flags & 2) != 0;
                        uint styleVersion = reader.ReadUInt32();
                        ushort keyLen = reader.ReadUInt16();
                        if (keyLen > MaxInboundStyleKeyBytes || stream.Position + keyLen > stream.Length)
                        {
                            return false;
                        }

                        string styleKey = keyLen > 0
                            ? Encoding.UTF8.GetString(reader.ReadBytes(keyLen))
                            : string.Empty;

                        PointerPoseSample pose = default(PointerPoseSample);
                        if (hasPose)
                        {
                            uint poseSeq = reader.ReadUInt32();
                            byte packedMeta = reader.ReadByte();
                            PointerCoordinateSpace space = (PointerCoordinateSpace)((packedMeta >> 4) & 0x0F);
                            PointerInputSourceKind source = (PointerInputSourceKind)(packedMeta & 0x0F);
                            ushort qx = reader.ReadUInt16();
                            ushort qy = reader.ReadUInt16();
                            ushort qz = reader.ReadUInt16();
                            uint semanticTargetId = reader.ReadUInt32();
                            uint mapVersion = reader.ReadUInt32();
                            pose = new PointerPoseSample(
                                poseSeq,
                                seatIndex,
                                occGen,
                                gateGen,
                                space,
                                source,
                                qx,
                                qy,
                                qz,
                                semanticTargetId,
                                mapVersion);
                        }

                        entries[i] = new PointerBaselineEntry(
                            seatIndex,
                            occGen,
                            gateGen,
                            effectiveSeq,
                            isHidden,
                            hasPose,
                            pose,
                            styleVersion,
                            styleKey);
                    }

                    var bounds = new PointerWorldBounds(
                        wire.BoundsMinX,
                        wire.BoundsMaxX,
                        wire.BoundsMinY,
                        wire.BoundsMaxY,
                        wire.BoundsMinZ,
                        wire.BoundsMaxZ,
                        wire.MapVersion);
                    baseline = new PointerBaselineSnapshot(
                        new SessionId(wire.SessionId ?? string.Empty),
                        wire.StateEpoch,
                        wire.IsEnabled,
                        wire.GateGeneration,
                        bounds,
                        entries);
                    return true;
                }
            }
            catch (EndOfStreamException)
            {
                return false;
            }
        }

        public static SeatFocusBaselineWireBroadcast EncodeFocusBaseline(in SeatFocusBaselineSnapshot baseline)
        {
            IReadOnlyList<SeatFocusLink> links = baseline.Links;
            int count = links == null ? 0 : Math.Min(links.Count, PointerPresenceConstants.MaxSeats);
            byte[] buffer = new byte[count * FocusLinkWireBytes];

            using (var stream = new MemoryStream(buffer, writable: true))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                for (int i = 0; i < count; i++)
                {
                    SeatFocusLink l = links[i];
                    writer.Write(l.ObserverSeatIndex);
                    writer.Write(l.ObserverOccupancyGeneration);
                    writer.Write(l.TargetSeatIndex);
                    writer.Write(l.TargetOccupancyGeneration);
                    writer.Write(l.StateEpoch);
                    writer.Write(l.Revision);
                }
            }

            return new SeatFocusBaselineWireBroadcast
            {
                SessionId = baseline.SessionId.Value,
                StateEpoch = baseline.StateEpoch,
                Revision = baseline.Revision,
                PackedLinks = buffer
            };
        }

        public static bool TryDecodeFocusBaseline(
            in SeatFocusBaselineWireBroadcast wire,
            out SeatFocusBaselineSnapshot baseline)
        {
            baseline = default(SeatFocusBaselineSnapshot);
            byte[] data = wire.PackedLinks;
            if (wire.StateEpoch == 0u || data == null || data.Length > MaxFocusBaselineBytes ||
                (data.Length % FocusLinkWireBytes) != 0)
            {
                return false;
            }

            int count = data.Length / FocusLinkWireBytes;
            if (count > PointerPresenceConstants.MaxSeats)
            {
                return false;
            }

            SeatFocusLink[] links = new SeatFocusLink[count];
            using (var stream = new MemoryStream(data, writable: false))
            using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
            {
                for (int i = 0; i < count; i++)
                {
                    byte obsSeat = reader.ReadByte();
                    ulong obsOcc = reader.ReadUInt64();
                    byte tgtSeat = reader.ReadByte();
                    ulong tgtOcc = reader.ReadUInt64();
                    uint epoch = reader.ReadUInt32();
                    uint rev = reader.ReadUInt32();
                    links[i] = new SeatFocusLink(obsSeat, obsOcc, tgtSeat, tgtOcc, epoch, rev);
                }
            }

            baseline = new SeatFocusBaselineSnapshot(
                new SessionId(wire.SessionId ?? string.Empty),
                wire.StateEpoch,
                wire.Revision,
                links);
            return true;
        }

        public static ChatEnvelopeWireBroadcast EncodeChatEnvelope(in ChatEnvelope envelope)
        {
            return new ChatEnvelopeWireBroadcast
            {
                MessageId = envelope.MessageId,
                StateEpoch = envelope.StateEpoch,
                SenderSeatIndex = envelope.SenderSeatIndex,
                SenderDisplayName = envelope.SenderDisplayName,
                ChannelKind = (byte)envelope.Channel,
                MessageKind = (byte)envelope.MessageKind,
                ContentOrKey = envelope.ContentOrKey,
                Args = envelope.Args,
                PresetId = envelope.PresetId,
                DeliveryFlags = (byte)envelope.DeliveryFlags,
                ServerUnixMs = envelope.ServerUnixMs,
                TargetSeatIndex = envelope.TargetSeatIndex
            };
        }

        public static bool TryDecodeChatEnvelope(in ChatEnvelopeWireBroadcast wire, out ChatEnvelope envelope)
        {
            envelope = default(ChatEnvelope);
            if (wire.StateEpoch == 0u || wire.MessageId == 0ul ||
                wire.ChannelKind > (byte)ChatChannelKind.Danmaku ||
                wire.MessageKind > (byte)ChatMessageKind.CommandFeedback)
            {
                return false;
            }

            if ((wire.ContentOrKey != null && wire.ContentOrKey.Length > MaxInboundTextChars * 2) ||
                (wire.SenderDisplayName != null && wire.SenderDisplayName.Length > 256))
            {
                return false;
            }

            if (wire.Args != null)
            {
                if (wire.Args.Length > MaxInboundArgsCount)
                {
                    return false;
                }

                for (int i = 0; i < wire.Args.Length; i++)
                {
                    if (wire.Args[i] != null && wire.Args[i].Length > MaxInboundArgChars)
                    {
                        return false;
                    }
                }
            }

            envelope = new ChatEnvelope(
                wire.MessageId,
                wire.StateEpoch,
                wire.SenderSeatIndex,
                wire.SenderDisplayName,
                (ChatChannelKind)wire.ChannelKind,
                (ChatMessageKind)wire.MessageKind,
                wire.ContentOrKey,
                wire.Args,
                wire.PresetId,
                (ChatDeliveryFlags)wire.DeliveryFlags,
                wire.ServerUnixMs,
                wire.TargetSeatIndex);
            return true;
        }

        public static bool TryDecodeChatSendRequest(in ChatSendWireBroadcast wire, out ChatSendRequest request)
        {
            request = default(ChatSendRequest);
            if (wire.ChannelKind > (byte)ChatChannelKind.Danmaku ||
                wire.MessageKind > (byte)ChatMessageKind.CommandFeedback)
            {
                return false;
            }

            if (wire.ContentOrKey != null && wire.ContentOrKey.Length > MaxInboundTextChars)
            {
                return false;
            }

            if (wire.Args != null)
            {
                if (wire.Args.Length > MaxInboundArgsCount)
                {
                    return false;
                }

                for (int i = 0; i < wire.Args.Length; i++)
                {
                    if (wire.Args[i] != null && wire.Args[i].Length > MaxInboundArgChars)
                    {
                        return false;
                    }
                }
            }

            request = new ChatSendRequest(
                (ChatChannelKind)wire.ChannelKind,
                (ChatMessageKind)wire.MessageKind,
                wire.ContentOrKey,
                wire.Args,
                wire.PresetId,
                (ChatDeliveryFlags)wire.DeliveryFlags,
                wire.TargetSeatIndex,
                wire.ClientRequestId);
            return true;
        }

        public static void SyncFocusMirrorBoundGenerations(
            in SeatFocusBaselineSnapshot baseline,
            ulong[] boundGenerations)
        {
            if (boundGenerations == null)
            {
                return;
            }

            Array.Clear(boundGenerations, 0, boundGenerations.Length);
            IReadOnlyList<SeatFocusLink> links = baseline.Links;
            if (links == null)
            {
                return;
            }

            for (int i = 0; i < links.Count; i++)
            {
                SeatFocusLink link = links[i];
                if (link.ObserverSeatIndex < boundGenerations.Length &&
                    link.ObserverOccupancyGeneration > boundGenerations[link.ObserverSeatIndex])
                {
                    boundGenerations[link.ObserverSeatIndex] = link.ObserverOccupancyGeneration;
                }

                if (link.TargetSeatIndex < boundGenerations.Length &&
                    link.TargetOccupancyGeneration > boundGenerations[link.TargetSeatIndex])
                {
                    boundGenerations[link.TargetSeatIndex] = link.TargetOccupancyGeneration;
                }
            }
        }

        public static bool ApplyFocusBroadcastToMirror(
            SeatFocusRegistry mirror,
            ulong[] boundGenerations,
            in SeatFocusWireBroadcast msg)
        {
            if (mirror == null || boundGenerations == null || boundGenerations.Length < PointerPresenceConstants.MaxSeats)
            {
                return false;
            }

            if (msg.StateEpoch == 0u ||
                msg.ObserverSeatIndex >= PointerPresenceConstants.MaxSeats ||
                msg.ObserverOccupancyGeneration == 0ul)
            {
                return false;
            }

            if (mirror.StateEpoch != msg.StateEpoch)
            {
                if (!MessageSequenceGate.IsNewer(msg.StateEpoch, mirror.StateEpoch))
                {
                    return false;
                }

                mirror.BeginSession(mirror.SessionId, msg.StateEpoch);
                Array.Clear(boundGenerations, 0, boundGenerations.Length);
            }

            if (msg.Revision != 0u && mirror.Revision != 0u &&
                !MessageSequenceGate.IsNewer(msg.Revision, mirror.Revision))
            {
                return false;
            }

            int obs = msg.ObserverSeatIndex;
            if (msg.IsClearing || msg.TargetSeatIndex < 0)
            {
                if (msg.ObserverOccupancyGeneration < boundGenerations[obs])
                {
                    return false;
                }

                if (msg.ObserverOccupancyGeneration > boundGenerations[obs])
                {
                    mirror.BindSeatForMirror(obs, msg.ObserverOccupancyGeneration);
                    boundGenerations[obs] = msg.ObserverOccupancyGeneration;
                }

                return mirror.TryApplyAuthoritativeClearFocus(
                    obs,
                    msg.ObserverOccupancyGeneration,
                    msg.Revision);
            }

            if (msg.TargetSeatIndex >= PointerPresenceConstants.MaxSeats || msg.TargetOccupancyGeneration == 0ul)
            {
                return false;
            }

            int tgt = msg.TargetSeatIndex;
            if (!mirror.AllowSelfFocus && obs == tgt)
            {
                return false;
            }

            if (msg.ObserverOccupancyGeneration < boundGenerations[obs] ||
                msg.TargetOccupancyGeneration < boundGenerations[tgt])
            {
                return false;
            }

            if (msg.ObserverOccupancyGeneration > boundGenerations[obs])
            {
                mirror.BindSeatForMirror(obs, msg.ObserverOccupancyGeneration);
                boundGenerations[obs] = msg.ObserverOccupancyGeneration;
            }

            if (msg.TargetOccupancyGeneration > boundGenerations[tgt])
            {
                mirror.BindSeatForMirror(tgt, msg.TargetOccupancyGeneration);
                boundGenerations[tgt] = msg.TargetOccupancyGeneration;
            }

            return mirror.TryApplyAuthoritativeSetFocus(
                obs,
                msg.ObserverOccupancyGeneration,
                tgt,
                msg.TargetOccupancyGeneration,
                msg.Revision,
                out _);
        }

        public static IReadOnlyList<int> ComputeFocusSwitchClearRecipients(
            IReadOnlyList<int> priorVisibleRecipients,
            IReadOnlyList<int> nextVisibleRecipients)
        {
            if (priorVisibleRecipients == null || priorVisibleRecipients.Count == 0)
            {
                return Array.Empty<int>();
            }

            if (nextVisibleRecipients == null || nextVisibleRecipients.Count == 0)
            {
                return priorVisibleRecipients;
            }

            List<int> dropped = null;
            for (int i = 0; i < priorVisibleRecipients.Count; i++)
            {
                int seat = priorVisibleRecipients[i];
                bool stillVisible = false;
                for (int j = 0; j < nextVisibleRecipients.Count; j++)
                {
                    if (nextVisibleRecipients[j] == seat)
                    {
                        stillVisible = true;
                        break;
                    }
                }

                if (!stillVisible)
                {
                    if (dropped == null)
                    {
                        dropped = new List<int>(priorVisibleRecipients.Count);
                    }

                    dropped.Add(seat);
                }
            }

            return dropped ?? (IReadOnlyList<int>)Array.Empty<int>();
        }

        public static bool TryApplyServerSeatFocusTransition(
            SeatFocusRegistry focusAuthority,
            int observerSeatIndex,
            ulong observerOccupancyGeneration,
            int targetSeatIndex,
            ulong targetOccupancyGeneration,
            bool isClearing,
            out SeatFocusWireBroadcast updateBroadcast,
            out IReadOnlyList<int> updateRecipients,
            out bool hasClearBroadcast,
            out SeatFocusWireBroadcast clearBroadcast,
            out IReadOnlyList<int> clearRecipients)
        {
            updateBroadcast = default(SeatFocusWireBroadcast);
            updateRecipients = Array.Empty<int>();
            hasClearBroadcast = false;
            clearBroadcast = default(SeatFocusWireBroadcast);
            clearRecipients = Array.Empty<int>();

            if (focusAuthority == null)
            {
                return false;
            }

            bool hadPriorLink = focusAuthority.TryGetTargetOf(observerSeatIndex, out SeatFocusLink priorLink);
            IReadOnlyList<int> priorVisibleRecipients = hadPriorLink
                ? focusAuthority.GetVisibleRecipients(in priorLink)
                : Array.Empty<int>();

            if (isClearing || targetSeatIndex < 0)
            {
                if (!focusAuthority.ClearFocus(observerSeatIndex, observerOccupancyGeneration))
                {
                    return false;
                }

                if (priorVisibleRecipients.Count > 0)
                {
                    hasClearBroadcast = true;
                    clearRecipients = priorVisibleRecipients;
                    clearBroadcast = new SeatFocusWireBroadcast
                    {
                        StateEpoch = focusAuthority.StateEpoch,
                        ObserverSeatIndex = (byte)observerSeatIndex,
                        ObserverOccupancyGeneration = observerOccupancyGeneration,
                        TargetSeatIndex = -1,
                        TargetOccupancyGeneration = 0ul,
                        Revision = focusAuthority.Revision,
                        IsClearing = true
                    };
                }

                return true;
            }

            if (!focusAuthority.TrySetFocus(
                    observerSeatIndex,
                    observerOccupancyGeneration,
                    targetSeatIndex,
                    targetOccupancyGeneration,
                    out SeatFocusLink link))
            {
                return false;
            }

            updateBroadcast = new SeatFocusWireBroadcast
            {
                StateEpoch = link.StateEpoch,
                ObserverSeatIndex = link.ObserverSeatIndex,
                ObserverOccupancyGeneration = link.ObserverOccupancyGeneration,
                TargetSeatIndex = link.TargetSeatIndex,
                TargetOccupancyGeneration = link.TargetOccupancyGeneration,
                Revision = link.Revision,
                IsClearing = false
            };

            updateRecipients = focusAuthority.GetVisibleRecipients(in link);

            if (hadPriorLink &&
                (priorLink.TargetSeatIndex != link.TargetSeatIndex ||
                 priorLink.TargetOccupancyGeneration != link.TargetOccupancyGeneration))
            {
                IReadOnlyList<int> droppedRecipients = ComputeFocusSwitchClearRecipients(
                    priorVisibleRecipients,
                    updateRecipients);
                if (droppedRecipients.Count > 0)
                {
                    hasClearBroadcast = true;
                    clearRecipients = droppedRecipients;
                    clearBroadcast = new SeatFocusWireBroadcast
                    {
                        StateEpoch = link.StateEpoch,
                        ObserverSeatIndex = link.ObserverSeatIndex,
                        ObserverOccupancyGeneration = link.ObserverOccupancyGeneration,
                        TargetSeatIndex = -1,
                        TargetOccupancyGeneration = 0ul,
                        Revision = link.Revision,
                        IsClearing = true
                    };
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Authenticated FishNet broadcast driver bridging <see cref="PointerPresenceAuthority"/>,
    /// <see cref="PointerPresenceMirror"/>, <see cref="ChatAuthorityService"/>,
    /// <see cref="ChatClientStore"/>, <see cref="SeatFocusRegistry"/>, and authoritative
    /// Kick/Disband notices without requiring any scene NetworkBehaviour or Prefab.
    /// Supports both ListenHost (single-delivery loopback) and DedicatedServer (localSeatIndex = -1).
    /// </summary>
    public sealed class FishNetPresenceChannel : IDisposable
    {
        private readonly NetworkManager _manager;
        private readonly AuthenticatedSeatRegistry _seats;
        private readonly PointerPresenceAuthority _pointerAuthority;
        private readonly PointerPresenceMirror _pointerMirror;
        private readonly ChatAuthorityService _chatAuthority;
        private readonly ChatClientStore _chatClientStore;
        private readonly SeatFocusRegistry _focusAuthority;
        private readonly SeatFocusRegistry _focusMirror;
        private readonly MultiplayerSessionCoordinator _coordinator;
        private readonly ProtocolHandshakeAuthenticator _authenticator;
        private readonly Func<double> _monotonicSecondsClock;
        private readonly Dictionary<int, PresenceCapabilities> _peerCapabilities = new Dictionary<int, PresenceCapabilities>();
        private readonly ulong[] _focusMirrorBoundGenerations = new ulong[PointerPresenceConstants.MaxSeats];

        private bool _disposed;
        private bool _isDedicatedServer;

        public FishNetPresenceChannel(
            NetworkManager manager,
            AuthenticatedSeatRegistry seats,
            PointerPresenceAuthority pointerAuthority = null,
            PointerPresenceMirror pointerMirror = null,
            ChatAuthorityService chatAuthority = null,
            ChatClientStore chatClientStore = null,
            SeatFocusRegistry focusAuthority = null,
            SeatFocusRegistry focusMirror = null,
            MultiplayerSessionCoordinator coordinator = null,
            ProtocolHandshakeAuthenticator authenticator = null,
            bool isDedicatedServer = false,
            Func<double> monotonicSecondsClock = null)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _seats = seats ?? throw new ArgumentNullException(nameof(seats));
            _pointerAuthority = pointerAuthority;
            _pointerMirror = pointerMirror;
            _chatAuthority = chatAuthority;
            _chatClientStore = chatClientStore;
            _focusAuthority = focusAuthority;
            _focusMirror = focusMirror;
            _coordinator = coordinator;
            _authenticator = authenticator;
            _isDedicatedServer = isDedicatedServer;
            _monotonicSecondsClock = monotonicSecondsClock ?? DefaultMonotonicSeconds;

            LocalNegotiatedCapabilities = _authenticator != null
                ? _authenticator.LocalNegotiatedPresenceCapabilities
                : PresenceCapabilities.None;

            RegisterAllBroadcasts();

            if (_manager.ServerManager != null)
            {
                _manager.ServerManager.OnRemoteConnectionState += HandleRemoteConnectionState;
            }

            if (_authenticator != null)
            {
                _authenticator.ConnectionPresenceCapabilitiesNegotiated += SetPeerCapabilities;
                _authenticator.LocalPresenceCapabilitiesNegotiated += SetLocalNegotiatedCapabilities;
            }
        }

        public bool IsDedicatedServer => _isDedicatedServer;
        public PresenceCapabilities LocalNegotiatedCapabilities { get; private set; }

        public event Action<ModerationKickWireBroadcast> KickNoticeReceived;
        public event Action<RoomDisbandWireBroadcast> DisbandNoticeReceived;
        public event Action<SeatFocusWireBroadcast> FocusUpdateReceived;

        public void SetPeerCapabilities(int clientId, PresenceCapabilities capabilities)
        {
            if (_disposed || clientId < 0)
            {
                return;
            }

            _peerCapabilities[clientId] = capabilities;
        }

        public PresenceCapabilities GetPeerCapabilities(int clientId)
        {
            if (_peerCapabilities.TryGetValue(clientId, out PresenceCapabilities caps))
            {
                return caps;
            }

            if (_authenticator != null && _authenticator.TryGetNegotiatedPresenceCapabilities(clientId, out PresenceCapabilities authCaps))
            {
                _peerCapabilities[clientId] = authCaps;
                return authCaps;
            }

            return PresenceCapabilities.None;
        }

        public void SetLocalNegotiatedCapabilities(PresenceCapabilities capabilities)
        {
            if (_disposed)
            {
                return;
            }

            LocalNegotiatedCapabilities = capabilities;
        }

        /// <summary>
        /// Pumps dirty server-side pointer pose slots into MTU-safe (&lt;= 1024B) Unreliable batches
        /// strictly to authenticated peers that negotiated <see cref="PresenceCapabilities.Pointer"/>.
        /// Isolated from Reliable control/moderation/snapshot traffic.
        /// </summary>
        public PointerPumpResult PumpPointerPoses(double deltaSeconds)
        {
            if (_disposed || _pointerAuthority == null || !CanServerBroadcast())
            {
                return default(PointerPumpResult);
            }

            return _pointerAuthority.PumpDirtyPoses(deltaSeconds, BroadcastPoseBatchToCapablePeers);
        }

        public void BroadcastPointerPhaseGate(bool isEnabled)
        {
            if (_disposed || _pointerAuthority == null || !CanServerBroadcast())
            {
                return;
            }

            uint gateGen = _pointerAuthority.SetEnabled(isEnabled);
            var msg = new PointerPhaseGateWireBroadcast
            {
                SessionId = _pointerAuthority.SessionId.Value,
                StateEpoch = _pointerAuthority.StateEpoch,
                IsEnabled = isEnabled,
                GateGeneration = gateGen
            };
            BroadcastToCapablePeers(msg, PresenceCapabilities.Pointer, Channel.Reliable);
        }

        public void SendPointerBaselineToConnection(NetworkConnection connection)
        {
            if (_disposed || _pointerAuthority == null || connection == null || !connection.IsAuthenticated || !CanServerBroadcast())
            {
                return;
            }

            if (!PresenceWireCodec.ShouldSendToPeer(GetPeerCapabilities(connection.ClientId), PresenceCapabilities.Pointer))
            {
                return;
            }

            PointerBaselineSnapshot baseline = _pointerAuthority.BuildBaselineSnapshot();
            PointerBaselineWireBroadcast wire = PresenceWireCodec.EncodePointerBaseline(in baseline);
            _manager.ServerManager.Broadcast(connection, wire, requireAuthenticated: true, channel: Channel.Reliable);
        }

        public void SendFocusBaselineToConnection(NetworkConnection connection)
        {
            if (_disposed || _focusAuthority == null || connection == null || !connection.IsAuthenticated || !CanServerBroadcast())
            {
                return;
            }

            if (!PresenceWireCodec.ShouldSendToPeer(GetPeerCapabilities(connection.ClientId), PresenceCapabilities.Focus))
            {
                return;
            }

            int recipientSeat = _seats.TryResolveByConnection(connection.ClientId, out SeatRecord seat) ? seat.SeatIndex : -1;
            SeatFocusBaselineSnapshot baseline = _focusAuthority.BuildBaselineSnapshot(recipientSeat);
            SeatFocusBaselineWireBroadcast wire = PresenceWireCodec.EncodeFocusBaseline(in baseline);
            _manager.ServerManager.Broadcast(connection, wire, requireAuthenticated: true, channel: Channel.Reliable);
        }

        public void BroadcastServerChatDeliveryPlan(in ChatDeliveryPlan plan, int senderConnectionId = -1)
        {
            if (_disposed || !CanServerBroadcast())
            {
                return;
            }

            if (plan.HasEnvelope)
            {
                ChatEnvelopeWireBroadcast wire = PresenceWireCodec.EncodeChatEnvelope(plan.Envelope);
                PresenceCapabilities requiredCap = plan.Envelope.Channel == ChatChannelKind.Danmaku
                    ? PresenceCapabilities.Danmaku
                    : PresenceCapabilities.Chat;
                IReadOnlyList<int> recipients = plan.RecipientSeatIndices;
                for (int i = 0; i < recipients.Count; i++)
                {
                    if (!_seats.TryResolveBySeat(recipients[i], out SeatRecord seat) || seat.ConnectionId < 0)
                    {
                        continue;
                    }

                    if (!_manager.ServerManager.Clients.TryGetValue(seat.ConnectionId, out NetworkConnection conn) ||
                        conn == null || !conn.IsAuthenticated)
                    {
                        continue;
                    }

                    PresenceCapabilities peerCaps = GetPeerCapabilities(conn.ClientId);
                    bool canDeliver = PresenceWireCodec.ShouldSendToPeer(peerCaps, requiredCap) ||
                        (plan.Envelope.ShouldMirrorToDanmaku && PresenceWireCodec.ShouldSendToPeer(peerCaps, PresenceCapabilities.Danmaku));
                    if (!canDeliver)
                    {
                        continue;
                    }

                    // Single delivery via FishNet ServerManager.Broadcast (ListenHost local client receives exactly once).
                    _manager.ServerManager.Broadcast(conn, wire, requireAuthenticated: true, channel: Channel.Reliable);
                }
            }

            if (plan.HasSenderFeedback && senderConnectionId >= 0 &&
                _manager.ServerManager.Clients.TryGetValue(senderConnectionId, out NetworkConnection senderConn) &&
                senderConn != null && senderConn.IsAuthenticated &&
                PresenceWireCodec.ShouldDeliverChatFeedbackToPeer(GetPeerCapabilities(senderConn.ClientId)))
            {
                ChatEnvelopeWireBroadcast feedbackWire = PresenceWireCodec.EncodeChatEnvelope(plan.SenderFeedbackEnvelope);
                _manager.ServerManager.Broadcast(senderConn, feedbackWire, requireAuthenticated: true, channel: Channel.Reliable);
            }
        }

        public async Task SendTargetedKickAndDisconnectAsync(
            int connectionId,
            SessionId sessionId,
            uint stateEpoch,
            int seatIndex,
            string reasonKey,
            int flushWindowMs = 150,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (_disposed || !CanServerBroadcast() || connectionId < 0)
            {
                return;
            }

            if (!_manager.ServerManager.Clients.TryGetValue(connectionId, out NetworkConnection conn) || conn == null || !conn.IsValid)
            {
                return;
            }

            if (conn.IsAuthenticated &&
                PresenceWireCodec.ShouldSendToPeer(GetPeerCapabilities(conn.ClientId), PresenceCapabilities.Moderation))
            {
                _manager.ServerManager.Broadcast(
                    conn,
                    new ModerationKickWireBroadcast
                    {
                        SessionId = sessionId.Value,
                        StateEpoch = stateEpoch,
                        SeatIndex = seatIndex,
                        ReasonKey = reasonKey ?? "multiplayer.error.kicked_by_host"
                    },
                    requireAuthenticated: true,
                    channel: Channel.Reliable);
            }

            int boundedFlush = Math.Clamp(flushWindowMs, 0, 1000);
            if (boundedFlush > 0)
            {
                try
                {
                    await Task.Delay(boundedFlush, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                }
            }

            if (_disposed)
            {
                return;
            }

            if (conn.IsValid && conn.IsActive)
            {
                conn.Disconnect(immediately: false);
            }
        }

        public async Task BroadcastDisbandAndDisconnectAllAsync(
            SessionId sessionId,
            uint stateEpoch,
            string reasonKey,
            int flushWindowMs = 150,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (_disposed || !CanServerBroadcast())
            {
                return;
            }

            var targets = new List<NetworkConnection>(_manager.ServerManager.Clients.Count);
            var msg = new RoomDisbandWireBroadcast
            {
                SessionId = sessionId.Value,
                StateEpoch = stateEpoch,
                ReasonKey = reasonKey ?? "multiplayer.error.room_disbanded"
            };

            foreach (NetworkConnection conn in _manager.ServerManager.Clients.Values)
            {
                if (conn == null || !conn.IsValid || IsLocalHostClientConnection(conn))
                {
                    continue;
                }

                targets.Add(conn);
                if (conn.IsAuthenticated &&
                    PresenceWireCodec.ShouldSendToPeer(GetPeerCapabilities(conn.ClientId), PresenceCapabilities.Moderation))
                {
                    _manager.ServerManager.Broadcast(conn, msg, requireAuthenticated: true, channel: Channel.Reliable);
                }
            }

            int boundedFlush = Math.Clamp(flushWindowMs, 0, 1000);
            if (boundedFlush > 0 && targets.Count > 0)
            {
                try
                {
                    await Task.Delay(boundedFlush, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                }
            }

            if (_disposed)
            {
                return;
            }

            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i].IsValid && targets[i].IsActive)
                {
                    targets[i].Disconnect(immediately: false);
                }
            }
        }

        // --- Client-to-server send helpers (gated on negotiated capabilities) ---

        public bool SendPointerPose(in PointerPoseSample sample)
        {
            if (_disposed || !CanClientBroadcast(PresenceCapabilities.Pointer))
            {
                return false;
            }

            _manager.ClientManager.Broadcast(new PointerPoseIngressWireBroadcast
            {
                Sequence = sample.Sequence,
                OccupancyGeneration = sample.OccupancyGeneration,
                GateGeneration = sample.GateGeneration,
                CoordinateSpace = (byte)sample.CoordinateSpace,
                InputSource = (byte)sample.InputSource,
                QuantizedX = sample.QuantizedX,
                QuantizedY = sample.QuantizedY,
                QuantizedZ = sample.QuantizedZ,
                SemanticTargetId = sample.SemanticTargetId,
                MapVersion = sample.MapVersion
            }, Channel.Unreliable);
            return true;
        }

        public bool SendPointerAction(in PointerActionEvent action)
        {
            if (_disposed || !CanClientBroadcast(PresenceCapabilities.Pointer))
            {
                return false;
            }

            _manager.ClientManager.Broadcast(new PointerActionWireBroadcast
            {
                ActionSequence = action.ActionSequence,
                SeatIndex = action.SeatIndex,
                OccupancyGeneration = action.OccupancyGeneration,
                GateGeneration = action.GateGeneration,
                ActionKind = (byte)action.ActionKind,
                CoordinateSpace = (byte)action.CoordinateSpace,
                InputSource = (byte)action.InputSource,
                QuantizedX = action.QuantizedX,
                QuantizedY = action.QuantizedY,
                QuantizedZ = action.QuantizedZ,
                ActionStyleId = action.ActionStyleId,
                EffectivePoseSequence = action.EffectivePoseSequence,
                SemanticTargetId = action.SemanticTargetId,
                MapVersion = action.MapVersion
            }, Channel.Reliable);
            return true;
        }

        public bool SendPointerStyle(in PointerStyleUpdate style)
        {
            if (_disposed || !CanClientBroadcast(PresenceCapabilities.Pointer))
            {
                return false;
            }

            _manager.ClientManager.Broadcast(new PointerStyleWireBroadcast
            {
                SeatIndex = style.SeatIndex,
                OccupancyGeneration = style.OccupancyGeneration,
                StyleVersion = style.StyleVersion,
                StyleKey = style.StyleKey
            }, Channel.Reliable);
            return true;
        }

        public bool SendChatRequest(in ChatSendRequest request)
        {
            PresenceCapabilities required = request.Channel == ChatChannelKind.Danmaku
                ? PresenceCapabilities.Danmaku
                : PresenceCapabilities.Chat;
            if (_disposed || !CanClientBroadcast(required))
            {
                return false;
            }

            _manager.ClientManager.Broadcast(new ChatSendWireBroadcast
            {
                ChannelKind = (byte)request.Channel,
                MessageKind = (byte)request.MessageKind,
                ContentOrKey = request.ContentOrKey,
                Args = request.Args,
                PresetId = request.PresetId,
                DeliveryFlags = (byte)request.DeliveryFlags,
                TargetSeatIndex = request.TargetSeatIndex,
                ClientRequestId = request.ClientRequestId
            }, Channel.Reliable);
            return true;
        }

        public bool SendSeatFocus(int targetSeatIndex, ulong targetOccupancyGeneration, bool isClearing = false)
        {
            if (_disposed || !CanClientBroadcast(PresenceCapabilities.Focus))
            {
                return false;
            }

            _manager.ClientManager.Broadcast(new SeatFocusWireBroadcast
            {
                StateEpoch = _focusMirror != null ? _focusMirror.StateEpoch : 0u,
                TargetSeatIndex = targetSeatIndex,
                TargetOccupancyGeneration = targetOccupancyGeneration,
                IsClearing = isClearing
            }, Channel.Reliable);
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _peerCapabilities.Clear();
            Array.Clear(_focusMirrorBoundGenerations, 0, _focusMirrorBoundGenerations.Length);

            if (_authenticator != null)
            {
                _authenticator.ConnectionPresenceCapabilitiesNegotiated -= SetPeerCapabilities;
                _authenticator.LocalPresenceCapabilitiesNegotiated -= SetLocalNegotiatedCapabilities;
            }

            if (_manager != null)
            {
                if (_manager.ServerManager != null)
                {
                    _manager.ServerManager.OnRemoteConnectionState -= HandleRemoteConnectionState;
                    _manager.ServerManager.UnregisterBroadcast<PointerPoseIngressWireBroadcast>(HandleServerPointerPose);
                    _manager.ServerManager.UnregisterBroadcast<PointerActionWireBroadcast>(HandleServerPointerAction);
                    _manager.ServerManager.UnregisterBroadcast<PointerStyleWireBroadcast>(HandleServerPointerStyle);
                    _manager.ServerManager.UnregisterBroadcast<ChatSendWireBroadcast>(HandleServerChatSend);
                    _manager.ServerManager.UnregisterBroadcast<SeatFocusWireBroadcast>(HandleServerSeatFocus);
                }

                if (_manager.ClientManager != null)
                {
                    _manager.ClientManager.UnregisterBroadcast<PointerPoseBatchWireBroadcast>(HandleClientPointerBatch);
                    _manager.ClientManager.UnregisterBroadcast<PointerActionWireBroadcast>(HandleClientPointerAction);
                    _manager.ClientManager.UnregisterBroadcast<PointerStyleWireBroadcast>(HandleClientPointerStyle);
                    _manager.ClientManager.UnregisterBroadcast<PointerBaselineWireBroadcast>(HandleClientPointerBaseline);
                    _manager.ClientManager.UnregisterBroadcast<PointerPhaseGateWireBroadcast>(HandleClientPointerPhaseGate);
                    _manager.ClientManager.UnregisterBroadcast<ChatEnvelopeWireBroadcast>(HandleClientChatEnvelope);
                    _manager.ClientManager.UnregisterBroadcast<SeatFocusWireBroadcast>(HandleClientSeatFocus);
                    _manager.ClientManager.UnregisterBroadcast<SeatFocusBaselineWireBroadcast>(HandleClientSeatFocusBaseline);
                    _manager.ClientManager.UnregisterBroadcast<ModerationKickWireBroadcast>(HandleClientKick);
                    _manager.ClientManager.UnregisterBroadcast<RoomDisbandWireBroadcast>(HandleClientDisband);
                }
            }
        }

        private void RegisterAllBroadcasts()
        {
            _manager.ServerManager.RegisterBroadcast<PointerPoseIngressWireBroadcast>(HandleServerPointerPose, requireAuthentication: true);
            _manager.ServerManager.RegisterBroadcast<PointerActionWireBroadcast>(HandleServerPointerAction, requireAuthentication: true);
            _manager.ServerManager.RegisterBroadcast<PointerStyleWireBroadcast>(HandleServerPointerStyle, requireAuthentication: true);
            _manager.ServerManager.RegisterBroadcast<ChatSendWireBroadcast>(HandleServerChatSend, requireAuthentication: true);
            _manager.ServerManager.RegisterBroadcast<SeatFocusWireBroadcast>(HandleServerSeatFocus, requireAuthentication: true);

            _manager.ClientManager.RegisterBroadcast<PointerPoseBatchWireBroadcast>(HandleClientPointerBatch);
            _manager.ClientManager.RegisterBroadcast<PointerActionWireBroadcast>(HandleClientPointerAction);
            _manager.ClientManager.RegisterBroadcast<PointerStyleWireBroadcast>(HandleClientPointerStyle);
            _manager.ClientManager.RegisterBroadcast<PointerBaselineWireBroadcast>(HandleClientPointerBaseline);
            _manager.ClientManager.RegisterBroadcast<PointerPhaseGateWireBroadcast>(HandleClientPointerPhaseGate);
            _manager.ClientManager.RegisterBroadcast<ChatEnvelopeWireBroadcast>(HandleClientChatEnvelope);
            _manager.ClientManager.RegisterBroadcast<SeatFocusWireBroadcast>(HandleClientSeatFocus);
            _manager.ClientManager.RegisterBroadcast<SeatFocusBaselineWireBroadcast>(HandleClientSeatFocusBaseline);
            _manager.ClientManager.RegisterBroadcast<ModerationKickWireBroadcast>(HandleClientKick);
            _manager.ClientManager.RegisterBroadcast<RoomDisbandWireBroadcast>(HandleClientDisband);
        }

        private void HandleRemoteConnectionState(NetworkConnection connection, RemoteConnectionStateArgs args)
        {
            if (args.ConnectionState == RemoteConnectionState.Stopped && connection != null)
            {
                _peerCapabilities.Remove(connection.ClientId);
            }
        }

        // --- Server Ingress Handlers (strict authentication + seat resolution) ---

        private void HandleServerPointerPose(NetworkConnection connection, PointerPoseIngressWireBroadcast msg, Channel channel)
        {
            if (_disposed || _pointerAuthority == null || connection == null || !connection.IsAuthenticated)
            {
                return;
            }

            if (!_seats.TryResolveByConnection(connection.ClientId, out SeatRecord seat))
            {
                return;
            }

            var sample = new PointerPoseSample(
                msg.Sequence,
                (byte)seat.SeatIndex,
                seat.OccupancyGeneration,
                msg.GateGeneration,
                (PointerCoordinateSpace)msg.CoordinateSpace,
                (PointerInputSourceKind)msg.InputSource,
                msg.QuantizedX,
                msg.QuantizedY,
                msg.QuantizedZ,
                msg.SemanticTargetId,
                msg.MapVersion);

            _pointerAuthority.SubmitClientPoseFromConnection(connection.ClientId, in sample, _monotonicSecondsClock(), out _);
        }

        private void HandleServerPointerAction(NetworkConnection connection, PointerActionWireBroadcast msg, Channel channel)
        {
            if (_disposed || _pointerAuthority == null || channel != Channel.Reliable ||
                connection == null || !connection.IsAuthenticated)
            {
                return;
            }

            if (!_seats.TryResolveByConnection(connection.ClientId, out SeatRecord seat))
            {
                return;
            }

            var action = new PointerActionEvent(
                msg.ActionSequence,
                (byte)seat.SeatIndex,
                seat.OccupancyGeneration,
                msg.GateGeneration,
                (PointerActionKind)msg.ActionKind,
                (PointerCoordinateSpace)msg.CoordinateSpace,
                (PointerInputSourceKind)msg.InputSource,
                msg.QuantizedX,
                msg.QuantizedY,
                msg.QuantizedZ,
                msg.ActionStyleId,
                msg.EffectivePoseSequence,
                msg.SemanticTargetId,
                msg.MapVersion);

            if (_pointerAuthority.SubmitClientAction(in action, _monotonicSecondsClock(), out PointerActionEvent authoritative) != PointerIngressResult.Accepted)
            {
                return;
            }

            var outbound = new PointerActionWireBroadcast
            {
                ActionSequence = authoritative.ActionSequence,
                SeatIndex = authoritative.SeatIndex,
                OccupancyGeneration = authoritative.OccupancyGeneration,
                GateGeneration = authoritative.GateGeneration,
                ActionKind = (byte)authoritative.ActionKind,
                CoordinateSpace = (byte)authoritative.CoordinateSpace,
                InputSource = (byte)authoritative.InputSource,
                QuantizedX = authoritative.QuantizedX,
                QuantizedY = authoritative.QuantizedY,
                QuantizedZ = authoritative.QuantizedZ,
                ActionStyleId = authoritative.ActionStyleId,
                EffectivePoseSequence = authoritative.EffectivePoseSequence,
                SemanticTargetId = authoritative.SemanticTargetId,
                MapVersion = authoritative.MapVersion
            };

            BroadcastToCapablePeers(outbound, PresenceCapabilities.Pointer, Channel.Reliable, excludeClientId: connection.ClientId);
        }

        private void HandleServerPointerStyle(NetworkConnection connection, PointerStyleWireBroadcast msg, Channel channel)
        {
            if (_disposed || _pointerAuthority == null || channel != Channel.Reliable ||
                connection == null || !connection.IsAuthenticated)
            {
                return;
            }

            if (msg.StyleKey != null && msg.StyleKey.Length > PresenceWireCodec.MaxInboundStyleKeyBytes)
            {
                return;
            }

            if (!_seats.TryResolveByConnection(connection.ClientId, out SeatRecord seat))
            {
                return;
            }

            var style = new PointerStyleUpdate((byte)seat.SeatIndex, seat.OccupancyGeneration, msg.StyleVersion, msg.StyleKey);
            if (_pointerAuthority.SubmitClientStyle(in style, _monotonicSecondsClock(), out PointerStyleUpdate authoritative) != PointerIngressResult.Accepted)
            {
                return;
            }

            BroadcastToCapablePeers(new PointerStyleWireBroadcast
            {
                SeatIndex = authoritative.SeatIndex,
                OccupancyGeneration = authoritative.OccupancyGeneration,
                StyleVersion = authoritative.StyleVersion,
                StyleKey = authoritative.StyleKey
            }, PresenceCapabilities.Pointer, Channel.Reliable);
        }

        private void HandleServerChatSend(NetworkConnection connection, ChatSendWireBroadcast msg, Channel channel)
        {
            if (_disposed || _chatAuthority == null || channel != Channel.Reliable ||
                connection == null || !connection.IsAuthenticated)
            {
                return;
            }

            if (!PresenceWireCodec.TryDecodeChatSendRequest(in msg, out ChatSendRequest request))
            {
                return;
            }

            if (!_seats.TryResolveByConnection(connection.ClientId, out SeatRecord seat))
            {
                return;
            }

            _ = RouteServerChatAsync(connection.ClientId, seat.SeatIndex, seat.OccupancyGeneration, request);
        }

        private async Task RouteServerChatAsync(
            int senderConnectionId,
            int senderSeatIndex,
            ulong senderOccupancyGeneration,
            ChatSendRequest request)
        {
            try
            {
                ChatDeliveryPlan plan = await _chatAuthority.SubmitMessageAsync(
                    senderSeatIndex,
                    senderOccupancyGeneration,
                    request);
                if (_disposed || !CanServerBroadcast())
                {
                    return;
                }

                BroadcastServerChatDeliveryPlan(in plan, senderConnectionId);
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogException(exception);
            }
        }

        private void HandleServerSeatFocus(NetworkConnection connection, SeatFocusWireBroadcast msg, Channel channel)
        {
            if (_disposed || _focusAuthority == null || channel != Channel.Reliable ||
                connection == null || !connection.IsAuthenticated)
            {
                return;
            }

            if (!_seats.TryResolveByConnection(connection.ClientId, out SeatRecord observerSeat))
            {
                return;
            }

            bool isClearing = msg.IsClearing || msg.TargetSeatIndex < 0;
            int targetSeatIndex = -1;
            ulong expectedTargetOcc = 0ul;
            if (!isClearing)
            {
                if (!_seats.TryResolveBySeat(msg.TargetSeatIndex, out SeatRecord targetSeat))
                {
                    return;
                }

                targetSeatIndex = targetSeat.SeatIndex;
                expectedTargetOcc = msg.TargetOccupancyGeneration != 0ul
                    ? msg.TargetOccupancyGeneration
                    : targetSeat.OccupancyGeneration;
            }

            if (!PresenceWireCodec.TryApplyServerSeatFocusTransition(
                    _focusAuthority,
                    observerSeat.SeatIndex,
                    observerSeat.OccupancyGeneration,
                    targetSeatIndex,
                    expectedTargetOcc,
                    isClearing,
                    out SeatFocusWireBroadcast outbound,
                    out IReadOnlyList<int> visibleRecipients,
                    out bool hasClearBroadcast,
                    out SeatFocusWireBroadcast clearOutbound,
                    out IReadOnlyList<int> clearRecipients))
            {
                return;
            }

            if (hasClearBroadcast)
            {
                BroadcastFocusToSeats(clearRecipients, in clearOutbound);
            }

            if (visibleRecipients.Count > 0)
            {
                BroadcastFocusToSeats(visibleRecipients, in outbound);
            }
        }

        private void BroadcastFocusToSeats(IReadOnlyList<int> recipientSeats, in SeatFocusWireBroadcast outbound)
        {
            if (recipientSeats == null || recipientSeats.Count == 0 || !CanServerBroadcast())
            {
                return;
            }

            for (int i = 0; i < recipientSeats.Count; i++)
            {
                if (!_seats.TryResolveBySeat(recipientSeats[i], out SeatRecord recSeat) || recSeat.ConnectionId < 0)
                {
                    continue;
                }

                if (_manager.ServerManager.Clients.TryGetValue(recSeat.ConnectionId, out NetworkConnection conn) &&
                    conn != null && conn.IsAuthenticated &&
                    PresenceWireCodec.ShouldSendToPeer(GetPeerCapabilities(conn.ClientId), PresenceCapabilities.Focus))
                {
                    _manager.ServerManager.Broadcast(conn, outbound, requireAuthenticated: true, channel: Channel.Reliable);
                }
            }
        }

        // --- Client Inbound Handlers ---

        private void HandleClientPointerBatch(PointerPoseBatchWireBroadcast msg, Channel channel)
        {
            if (_disposed || _pointerMirror == null)
            {
                return;
            }

            if (PresenceWireCodec.TryDecodePoseBatch(in msg, out PointerPoseBatch batch))
            {
                _pointerMirror.ApplyPoseBatch(in batch, _monotonicSecondsClock());
            }
        }

        private void HandleClientPointerAction(PointerActionWireBroadcast msg, Channel channel)
        {
            if (_disposed || _pointerMirror == null || channel != Channel.Reliable)
            {
                return;
            }

            var action = new PointerActionEvent(
                msg.ActionSequence,
                msg.SeatIndex,
                msg.OccupancyGeneration,
                msg.GateGeneration,
                (PointerActionKind)msg.ActionKind,
                (PointerCoordinateSpace)msg.CoordinateSpace,
                (PointerInputSourceKind)msg.InputSource,
                msg.QuantizedX,
                msg.QuantizedY,
                msg.QuantizedZ,
                msg.ActionStyleId,
                msg.EffectivePoseSequence,
                msg.SemanticTargetId,
                msg.MapVersion);
            _pointerMirror.ApplyAction(in action, _monotonicSecondsClock());
        }

        private void HandleClientPointerStyle(PointerStyleWireBroadcast msg, Channel channel)
        {
            if (_disposed || _pointerMirror == null || channel != Channel.Reliable)
            {
                return;
            }

            _pointerMirror.ApplyStyle(new PointerStyleUpdate(msg.SeatIndex, msg.OccupancyGeneration, msg.StyleVersion, msg.StyleKey));
        }

        private void HandleClientPointerBaseline(PointerBaselineWireBroadcast msg, Channel channel)
        {
            if (_disposed || _pointerMirror == null || channel != Channel.Reliable)
            {
                return;
            }

            if (PresenceWireCodec.TryDecodePointerBaseline(in msg, out PointerBaselineSnapshot baseline))
            {
                _pointerMirror.ApplyBaseline(in baseline, _monotonicSecondsClock());
            }
        }

        private void HandleClientPointerPhaseGate(PointerPhaseGateWireBroadcast msg, Channel channel)
        {
            if (_disposed || _pointerMirror == null || channel != Channel.Reliable)
            {
                return;
            }

            PresenceWireCodec.TryApplyPointerPhaseGateToMirror(_pointerMirror, in msg);
        }

        private void HandleClientChatEnvelope(ChatEnvelopeWireBroadcast msg, Channel channel)
        {
            if (_disposed || _chatClientStore == null || channel != Channel.Reliable)
            {
                return;
            }

            if (PresenceWireCodec.TryDecodeChatEnvelope(in msg, out ChatEnvelope envelope))
            {
                _chatClientStore.TryIngest(in envelope, out _, out _);
            }
        }

        private void HandleClientSeatFocus(SeatFocusWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable)
            {
                return;
            }

            if (_focusMirror != null)
            {
                if (!PresenceWireCodec.ApplyFocusBroadcastToMirror(_focusMirror, _focusMirrorBoundGenerations, in msg))
                {
                    return;
                }
            }

            FocusUpdateReceived?.Invoke(msg);
        }

        private void HandleClientSeatFocusBaseline(SeatFocusBaselineWireBroadcast msg, Channel channel)
        {
            if (_disposed || _focusMirror == null || channel != Channel.Reliable)
            {
                return;
            }

            if (PresenceWireCodec.TryDecodeFocusBaseline(in msg, out SeatFocusBaselineSnapshot baseline) &&
                _focusMirror.ApplyBaselineSnapshot(in baseline))
            {
                PresenceWireCodec.SyncFocusMirrorBoundGenerations(in baseline, _focusMirrorBoundGenerations);
            }
        }

        private void HandleClientKick(ModerationKickWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable)
            {
                return;
            }

            if (_coordinator != null && !PresenceWireCodec.ShouldAcceptModerationNotice(_coordinator.CurrentRoom, msg.SessionId))
            {
                return;
            }

            _coordinator?.NotifyAuthoritativeTerminalState(
                SessionEndReason.KickedByHost,
                OperationResult.Failure(
                    MultiplayerErrorCode.KickedByHost,
                    string.IsNullOrWhiteSpace(msg.ReasonKey)
                        ? "multiplayer.error.kicked_by_host"
                        : msg.ReasonKey));
            KickNoticeReceived?.Invoke(msg);
        }

        private void HandleClientDisband(RoomDisbandWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable)
            {
                return;
            }

            if (_coordinator != null && !PresenceWireCodec.ShouldAcceptModerationNotice(_coordinator.CurrentRoom, msg.SessionId))
            {
                return;
            }

            _coordinator?.NotifyAuthoritativeTerminalState(
                SessionEndReason.RoomDisbanded,
                OperationResult.Failure(
                    MultiplayerErrorCode.RoomDisbanded,
                    string.IsNullOrWhiteSpace(msg.ReasonKey)
                        ? "multiplayer.error.room_disbanded"
                        : msg.ReasonKey));
            DisbandNoticeReceived?.Invoke(msg);
        }

        // --- Broadcast helpers ---

        private void BroadcastPoseBatchToCapablePeers(PointerPoseBatch batch)
        {
            if (!CanServerBroadcast())
            {
                return;
            }

            PointerPoseBatchWireBroadcast wire = PresenceWireCodec.EncodePoseBatch(in batch);
            foreach (NetworkConnection conn in _manager.ServerManager.Clients.Values)
            {
                if (conn == null || !conn.IsAuthenticated)
                {
                    continue;
                }

                if (!PresenceWireCodec.ShouldSendToPeer(GetPeerCapabilities(conn.ClientId), PresenceCapabilities.Pointer))
                {
                    continue;
                }

                int recipientSeat = _seats.TryResolveByConnection(conn.ClientId, out SeatRecord rec) ? rec.SeatIndex : -1;
                if (!PresenceWireCodec.ShouldRelayPoseBatchToSeat(in batch, recipientSeat))
                {
                    continue;
                }

                _manager.ServerManager.Broadcast(conn, wire, requireAuthenticated: true, channel: Channel.Unreliable);
            }
        }

        private void BroadcastToCapablePeers<T>(
            T message,
            PresenceCapabilities requiredFeature,
            Channel channel,
            int excludeClientId = -1)
            where T : struct, IBroadcast
        {
            if (!CanServerBroadcast())
            {
                return;
            }

            foreach (NetworkConnection conn in _manager.ServerManager.Clients.Values)
            {
                if (conn == null || !conn.IsAuthenticated || conn.ClientId == excludeClientId)
                {
                    continue;
                }

                if (!PresenceWireCodec.ShouldSendToPeer(GetPeerCapabilities(conn.ClientId), requiredFeature))
                {
                    continue;
                }

                _manager.ServerManager.Broadcast(conn, message, requireAuthenticated: true, channel: channel);
            }
        }

        private bool IsLocalHostClientConnection(NetworkConnection conn)
        {
            if (_isDedicatedServer || conn == null || _manager == null || _manager.ClientManager == null ||
                !_manager.ClientManager.Started || _manager.ClientManager.Connection == null ||
                !_manager.ClientManager.Connection.IsValid)
            {
                return false;
            }

            return _manager.ClientManager.Connection.ClientId == conn.ClientId;
        }

        private bool CanServerBroadcast() =>
            _manager != null && _manager.ServerManager != null && _manager.IsServerStarted;

        private bool CanClientBroadcast(PresenceCapabilities requiredFeature) =>
            !_isDedicatedServer &&
            _manager != null && _manager.ClientManager != null && _manager.IsClientStarted &&
            PresenceWireCodec.ShouldSendToPeer(LocalNegotiatedCapabilities, requiredFeature);

        private static double DefaultMonotonicSeconds() =>
            Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    }
}
#endif
