#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.FishNet
{
    public struct FacilityPreviewRequestWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string FacilityId;
        public string FacilityKind;
        public ulong RequestSeq;
        public byte[] ContextPayload;
    }

    public struct FacilityPreviewOfferWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string FacilityId;
        public string FacilityKind;
        public int SeatIndex;
        public uint OfferGeneration;
        public ulong CostDigest;
        public bool IsAllowed;
        public string RejectReason;
        public byte[] OpaqueOfferPayload;
    }

    public struct FacilityChoiceSubmissionWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string FacilityId;
        public string FacilityKind;
        public uint OfferGeneration;
        public ulong RequestSeq;
        public ulong ExpectedCostDigest;
        public byte[] ChoicePayload;
    }

    public struct FacilitySettlementQueryWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string FacilityId;
        public ulong RequestSeq;
    }

    public struct FacilityTransactionReceiptWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string FacilityId;
        public int SeatIndex;
        public ulong RequestSeq;
        public uint OfferGeneration;
        public byte Status;
        public string Diagnostic;
        public byte[] ResultPayload;
    }

    public struct EncounterStateWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string EncounterId;
        public byte ScopeKind;
        public byte Phase;
        public byte Outcome;
        public ulong EventId;
        public int SubPhase;
        public bool OpensRoomExits;
        public bool GrantsClearRewards;
        public string ReasonCode;
    }

    public struct EncounterTimerWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string TimerId;
        public byte Mode;
        public byte State;
        public ulong Revision;
        public double DurationSeconds;
        public double ElapsedSeconds;
        public double AuthoritativeClockSeconds;
        public float TimeScale;
    }

    public struct RoomPropStateWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string PropId;
        public byte Role;
        public uint Revision;
        public int Phase;
        public int CurrentDurability;
        public int MaxDurability;
        public uint StateFlags;
        public float ScalarA;
        public float ScalarB;
        public float ScalarC;
        public float ScalarD;
        public bool IsTerminal;
        public byte[] CustomPayload;
    }

    public struct RoomCueWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public ulong EventId;
        public string PropId;
        public int Channel;
        public string CueKey;
        public int ParamInt;
        public float ParamFloat;
        public byte[] Payload;
    }

    public struct InteractiveObjectClaimRequestWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string ObjectId;
        public ulong RequestId;
        public uint ExpectedRevision;
        public bool HasExpectedRevision;
        public int ExpectedPrice;
        public bool HasExpectedPrice;
    }

    public struct InteractiveObjectClaimReceiptWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string ObjectId;
        public int SeatIndex;
        public ulong RequestId;
        public byte Decision;
        public uint ResultRevision;
        public int RemainingStock;
        public int SeatClaimCount;
        public string Diagnostic;
        public byte[] ReceiptPayload;
    }

    public struct InteractiveObjectDeltaWireBroadcast : IBroadcast
    {
        public uint RoomEpoch;
        public string ObjectId;
        public string KindId;
        public uint Revision;
        public byte Origin;
        public byte OwnershipPolicy;
        public int RemainingStock;
        public int PerSeatCap;
        public double CooldownSeconds;
        public int Price;
        public bool IsRetired;
        public ulong RestrictedActorNetId;
        public uint RestrictedActorGeneration;
        public int[] SeatClaimSeats;
        public int[] SeatClaimCounts;
        public int[] UnanimousReadySeats;
        public byte[] Metadata;
    }

    /// <summary>
    /// Validation limits and conversion helpers for session-level facility and room replication broadcasts.
    /// Enforces pre-dispatch string/byte caps so malformed client traffic is dropped before handler execution.
    /// </summary>
    public static class RoomChannelWireBounds
    {
        public const int MaxIdChars = 160;
        public const int MaxReasonChars = 256;
        public const int MaxSeatArrayEntries = 32;
        public const int MaxFacilityPayloadBytes = 16 * 1024;
        public const int MaxPropPayloadBytes = RoomPropState.MaxCustomPayloadBytes;
        public const int MaxCuePayloadBytes = RoomCueEvent.MaxPayloadBytes;
        public const byte MaxFacilityStatus = 10;
        public const byte MaxInteractiveDecision = 13;
        public const byte MaxInteractiveOrigin = 1;
        public const byte MaxInteractiveOwnershipPolicy = 3;

        public static bool IsValidId(string value) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= MaxIdChars;

        public static bool IsValidOptionalText(string value, int maxChars = MaxReasonChars) =>
            value == null || value.Length <= maxChars;

        public static bool IsValidPayload(byte[] payload, int maxBytes) =>
            payload == null || payload.Length <= maxBytes;

        public static bool IsValidPreviewOffer(in FacilityPreviewOfferWireBroadcast msg) =>
            msg.RoomEpoch != 0u &&
            msg.SeatIndex >= 0 &&
            IsValidId(msg.FacilityId) &&
            IsValidId(msg.FacilityKind) &&
            IsValidOptionalText(msg.RejectReason) &&
            IsValidPayload(msg.OpaqueOfferPayload, MaxFacilityPayloadBytes);

        public static bool IsValidTransactionReceipt(in FacilityTransactionReceiptWireBroadcast msg) =>
            msg.RoomEpoch != 0u &&
            msg.RequestSeq != 0ul &&
            msg.SeatIndex >= 0 &&
            msg.Status <= MaxFacilityStatus &&
            IsValidId(msg.FacilityId) &&
            IsValidOptionalText(msg.Diagnostic) &&
            IsValidPayload(msg.ResultPayload, MaxFacilityPayloadBytes);

        public static bool IsValidInteractiveReceipt(in InteractiveObjectClaimReceiptWireBroadcast msg) =>
            msg.RoomEpoch != 0u &&
            msg.RequestId != 0ul &&
            msg.SeatIndex >= 0 &&
            msg.Decision <= MaxInteractiveDecision &&
            msg.RemainingStock >= -1 &&
            msg.SeatClaimCount >= 0 &&
            IsValidId(msg.ObjectId) &&
            IsValidOptionalText(msg.Diagnostic) &&
            IsValidPayload(msg.ReceiptPayload, MaxFacilityPayloadBytes);

        public static bool IsValidInteractiveDelta(in InteractiveObjectDeltaWireBroadcast msg)
        {
            return msg.RoomEpoch != 0u &&
                   msg.Revision != 0u &&
                   IsValidId(msg.ObjectId) &&
                   IsValidId(msg.KindId) &&
                   IsValidInteractiveScalarTerms(in msg) &&
                   IsValidPayload(msg.Metadata, MaxPropPayloadBytes) &&
                   AreValidSeatClaims(msg.SeatClaimSeats, msg.SeatClaimCounts) &&
                   AreValidSeatIndices(msg.UnanimousReadySeats);
        }

        private static bool IsValidInteractiveScalarTerms(in InteractiveObjectDeltaWireBroadcast msg) =>
            msg.Origin <= MaxInteractiveOrigin &&
            msg.OwnershipPolicy <= MaxInteractiveOwnershipPolicy &&
            msg.RemainingStock >= -1 &&
            msg.PerSeatCap >= -1 &&
            msg.Price >= 0 &&
            msg.CooldownSeconds >= 0d &&
            !double.IsNaN(msg.CooldownSeconds) &&
            !double.IsInfinity(msg.CooldownSeconds);

        private static bool AreValidSeatClaims(int[] seats, int[] counts)
        {
            int seatLen = seats?.Length ?? 0;
            int countLen = counts?.Length ?? 0;
            if (seatLen != countLen || seatLen > MaxSeatArrayEntries)
                return false;
            for (int i = 0; i < seatLen; i++)
            {
                if (seats[i] < 0 || counts[i] < 0)
                    return false;
            }
            return true;
        }

        private static bool AreValidSeatIndices(int[] seats)
        {
            int len = seats?.Length ?? 0;
            if (len > MaxSeatArrayEntries)
                return false;
            for (int i = 0; i < len; i++)
            {
                if (seats[i] < 0)
                    return false;
            }
            return true;
        }

        public static EncounterStateWireBroadcast EncodeEncounter(EncounterStateSnapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));

            return new EncounterStateWireBroadcast
            {
                RoomEpoch = snapshot.Identity.RoomEpoch,
                EncounterId = snapshot.Identity.EncounterId,
                ScopeKind = (byte)snapshot.Identity.ScopeKind,
                Phase = (byte)snapshot.Phase,
                Outcome = (byte)snapshot.Outcome,
                EventId = snapshot.EventId,
                SubPhase = snapshot.SubPhase,
                OpensRoomExits = snapshot.OpensRoomExits,
                GrantsClearRewards = snapshot.GrantsClearRewards,
                ReasonCode = snapshot.ReasonCode
            };
        }

        public static bool TryDecodeEncounter(in EncounterStateWireBroadcast wire, out EncounterStateSnapshot snapshot)
        {
            snapshot = null;
            if (wire.RoomEpoch == 0u || wire.EventId == 0ul || !IsValidId(wire.EncounterId) ||
                wire.ScopeKind > (byte)EncounterScopeKind.NestedSubEncounter ||
                wire.Phase > (byte)EncounterPhase.Settled ||
                wire.Outcome > (byte)EncounterSettlementOutcome.Skipped ||
                !IsValidOptionalText(wire.ReasonCode))
            {
                return false;
            }

            snapshot = new EncounterStateSnapshot(
                new EncounterIdentity(wire.RoomEpoch, wire.EncounterId, (EncounterScopeKind)wire.ScopeKind),
                (EncounterPhase)wire.Phase,
                (EncounterSettlementOutcome)wire.Outcome,
                wire.EventId,
                wire.SubPhase,
                wire.OpensRoomExits,
                wire.GrantsClearRewards,
                wire.ReasonCode);
            return true;
        }

        public static EncounterTimerWireBroadcast EncodeTimer(in SynchronizedTimerSnapshot snapshot)
        {
            return new EncounterTimerWireBroadcast
            {
                RoomEpoch = snapshot.RoomEpoch,
                TimerId = snapshot.TimerId,
                Mode = (byte)snapshot.Mode,
                State = (byte)snapshot.State,
                Revision = snapshot.Revision,
                DurationSeconds = snapshot.DurationSeconds,
                ElapsedSeconds = snapshot.ElapsedSeconds,
                AuthoritativeClockSeconds = snapshot.AuthoritativeClockSeconds,
                TimeScale = snapshot.TimeScale
            };
        }

        public static bool TryDecodeTimer(in EncounterTimerWireBroadcast wire, out SynchronizedTimerSnapshot snapshot)
        {
            snapshot = default;
            if (wire.RoomEpoch == 0u || wire.Revision == 0ul || !IsValidId(wire.TimerId) ||
                wire.Mode > (byte)EncounterTimerMode.Stopwatch ||
                wire.State > (byte)EncounterTimerState.Cancelled ||
                wire.DurationSeconds < 0d || double.IsNaN(wire.DurationSeconds) || double.IsInfinity(wire.DurationSeconds) ||
                wire.ElapsedSeconds < 0d || double.IsNaN(wire.ElapsedSeconds) || double.IsInfinity(wire.ElapsedSeconds) ||
                double.IsNaN(wire.AuthoritativeClockSeconds) || double.IsInfinity(wire.AuthoritativeClockSeconds) ||
                float.IsNaN(wire.TimeScale) || float.IsInfinity(wire.TimeScale) || wire.TimeScale <= 0f)
            {
                return false;
            }

            snapshot = new SynchronizedTimerSnapshot(
                wire.RoomEpoch,
                wire.TimerId,
                (EncounterTimerMode)wire.Mode,
                (EncounterTimerState)wire.State,
                wire.Revision,
                wire.DurationSeconds,
                wire.ElapsedSeconds,
                wire.AuthoritativeClockSeconds,
                wire.TimeScale);
            return true;
        }

        public static RoomPropStateWireBroadcast EncodeRoomProp(RoomPropState state)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            return new RoomPropStateWireBroadcast
            {
                RoomEpoch = state.RoomEpoch,
                PropId = state.PropId,
                Role = (byte)state.Role,
                Revision = state.Revision,
                Phase = state.Phase,
                CurrentDurability = state.CurrentDurability,
                MaxDurability = state.MaxDurability,
                StateFlags = state.StateFlags,
                ScalarA = state.ScalarA,
                ScalarB = state.ScalarB,
                ScalarC = state.ScalarC,
                ScalarD = state.ScalarD,
                IsTerminal = state.IsTerminal,
                CustomPayload = state.CopyCustomPayload()
            };
        }

        public static bool TryDecodeRoomProp(in RoomPropStateWireBroadcast wire, out RoomPropState state)
        {
            state = null;
            if (wire.RoomEpoch == 0u || wire.Revision == 0u || !IsValidId(wire.PropId) ||
                wire.Role > (byte)RoomPropRole.TimelineClock ||
                float.IsNaN(wire.ScalarA) || float.IsInfinity(wire.ScalarA) ||
                float.IsNaN(wire.ScalarB) || float.IsInfinity(wire.ScalarB) ||
                float.IsNaN(wire.ScalarC) || float.IsInfinity(wire.ScalarC) ||
                float.IsNaN(wire.ScalarD) || float.IsInfinity(wire.ScalarD) ||
                !IsValidPayload(wire.CustomPayload, MaxPropPayloadBytes))
            {
                return false;
            }

            state = new RoomPropState(
                wire.PropId,
                wire.RoomEpoch,
                (RoomPropRole)wire.Role,
                wire.Revision,
                wire.Phase,
                wire.CurrentDurability,
                wire.MaxDurability,
                wire.StateFlags,
                wire.ScalarA,
                wire.ScalarB,
                wire.ScalarC,
                wire.ScalarD,
                wire.IsTerminal,
                wire.CustomPayload);
            return true;
        }

        public static RoomCueWireBroadcast EncodeRoomCue(RoomCueEvent cue)
        {
            if (cue == null)
                throw new ArgumentNullException(nameof(cue));

            return new RoomCueWireBroadcast
            {
                RoomEpoch = cue.RoomEpoch,
                EventId = cue.EventId,
                PropId = cue.PropId,
                Channel = cue.Channel,
                CueKey = cue.CueKey,
                ParamInt = cue.ParamInt,
                ParamFloat = cue.ParamFloat,
                Payload = cue.CopyPayload()
            };
        }

        public static bool TryDecodeRoomCue(in RoomCueWireBroadcast wire, out RoomCueEvent cue)
        {
            cue = null;
            if (wire.RoomEpoch == 0u || wire.EventId == 0ul ||
                !IsValidId(wire.PropId) || !IsValidId(wire.CueKey) ||
                float.IsNaN(wire.ParamFloat) || float.IsInfinity(wire.ParamFloat) ||
                !IsValidPayload(wire.Payload, MaxCuePayloadBytes))
            {
                return false;
            }

            cue = new RoomCueEvent(
                wire.RoomEpoch,
                wire.EventId,
                wire.PropId,
                wire.Channel,
                wire.CueKey,
                wire.ParamInt,
                wire.ParamFloat,
                wire.Payload);
            return true;
        }
    }

    /// <summary>
    /// Session-level FishNet broadcast channel for modal facility transactions and room-scoped
    /// interactive/encounter/prop/timer replication. Moves facility &amp; room-object traffic off
    /// player-owned NetworkBehaviours and resolves every client sender strictly through
    /// <see cref="AuthenticatedSeatRegistry"/>.
    /// </summary>
    public sealed class FishNetFacilityTransactionChannel : IDisposable
    {
        private readonly NetworkManager _manager;
        private readonly AuthenticatedSeatRegistry _seats;
        private bool _disposed;

        public FishNetFacilityTransactionChannel(
            NetworkManager manager,
            AuthenticatedSeatRegistry seats)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _seats = seats ?? throw new ArgumentNullException(nameof(seats));

            _manager.ServerManager.RegisterBroadcast<FacilityPreviewRequestWireBroadcast>(HandleServerPreviewRequest, requireAuthentication: true);
            _manager.ServerManager.RegisterBroadcast<FacilityChoiceSubmissionWireBroadcast>(HandleServerChoiceSubmission, requireAuthentication: true);
            _manager.ServerManager.RegisterBroadcast<FacilitySettlementQueryWireBroadcast>(HandleServerSettlementQuery, requireAuthentication: true);
            _manager.ServerManager.RegisterBroadcast<InteractiveObjectClaimRequestWireBroadcast>(HandleServerInteractiveClaim, requireAuthentication: true);

            _manager.ClientManager.RegisterBroadcast<FacilityPreviewOfferWireBroadcast>(HandleClientPreviewOffer);
            _manager.ClientManager.RegisterBroadcast<FacilityTransactionReceiptWireBroadcast>(HandleClientTransactionReceipt);
            _manager.ClientManager.RegisterBroadcast<InteractiveObjectClaimReceiptWireBroadcast>(HandleClientInteractiveReceipt);
            _manager.ClientManager.RegisterBroadcast<InteractiveObjectDeltaWireBroadcast>(HandleClientInteractiveDelta);
            _manager.ClientManager.RegisterBroadcast<EncounterStateWireBroadcast>(HandleClientEncounterState);
            _manager.ClientManager.RegisterBroadcast<EncounterTimerWireBroadcast>(HandleClientEncounterTimer);
            _manager.ClientManager.RegisterBroadcast<RoomPropStateWireBroadcast>(HandleClientRoomPropState);
            _manager.ClientManager.RegisterBroadcast<RoomCueWireBroadcast>(HandleClientRoomCue);
        }

        public event Action<SeatRecord, FacilityPreviewRequestWireBroadcast> ServerPreviewRequested;
        public event Action<SeatRecord, FacilityChoiceSubmissionWireBroadcast> ServerChoiceSubmitted;
        public event Action<SeatRecord, FacilitySettlementQueryWireBroadcast> ServerSettlementQueried;
        public event Action<SeatRecord, InteractiveObjectClaimRequestWireBroadcast> ServerInteractiveClaimRequested;

        public event Action<FacilityPreviewOfferWireBroadcast> ClientPreviewOfferReceived;
        public event Action<FacilityTransactionReceiptWireBroadcast> ClientTransactionReceiptReceived;
        public event Action<InteractiveObjectClaimReceiptWireBroadcast> ClientInteractiveReceiptReceived;
        public event Action<InteractiveObjectDeltaWireBroadcast> ClientInteractiveDeltaReceived;
        public event Action<EncounterStateSnapshot> ClientEncounterStateReceived;
        public event Action<SynchronizedTimerSnapshot> ClientEncounterTimerReceived;
        public event Action<RoomPropState> ClientRoomPropStateReceived;
        public event Action<RoomCueEvent> ClientRoomCueReceived;

        public void SendPreviewRequest(FacilityPreviewRequestWireBroadcast msg)
        {
            if (!CanClientBroadcast()) return;
            _manager.ClientManager.Broadcast(msg, Channel.Reliable);
        }

        public void SendChoiceSubmission(FacilityChoiceSubmissionWireBroadcast msg)
        {
            if (!CanClientBroadcast()) return;
            _manager.ClientManager.Broadcast(msg, Channel.Reliable);
        }

        public void SendSettlementQuery(FacilitySettlementQueryWireBroadcast msg)
        {
            if (!CanClientBroadcast()) return;
            _manager.ClientManager.Broadcast(msg, Channel.Reliable);
        }

        public void SendInteractiveClaimRequest(InteractiveObjectClaimRequestWireBroadcast msg)
        {
            if (!CanClientBroadcast()) return;
            _manager.ClientManager.Broadcast(msg, Channel.Reliable);
        }

        public bool TrySendPreviewOfferToSeat(int seatIndex, FacilityPreviewOfferWireBroadcast msg)
        {
            if (!TryResolveConnection(seatIndex, out NetworkConnection conn))
                return false;
            _manager.ServerManager.Broadcast(conn, msg, requireAuthenticated: true, channel: Channel.Reliable);
            return true;
        }

        public bool TrySendReceiptToSeat(int seatIndex, FacilityTransactionReceiptWireBroadcast msg)
        {
            if (!TryResolveConnection(seatIndex, out NetworkConnection conn))
                return false;
            _manager.ServerManager.Broadcast(conn, msg, requireAuthenticated: true, channel: Channel.Reliable);
            return true;
        }

        public bool TrySendInteractiveReceiptToSeat(int seatIndex, InteractiveObjectClaimReceiptWireBroadcast msg)
        {
            if (!TryResolveConnection(seatIndex, out NetworkConnection conn))
                return false;
            _manager.ServerManager.Broadcast(conn, msg, requireAuthenticated: true, channel: Channel.Reliable);
            return true;
        }

        public void BroadcastInteractiveDelta(InteractiveObjectDeltaWireBroadcast msg)
        {
            if (!CanServerBroadcast()) return;
            _manager.ServerManager.Broadcast(msg, requireAuthenticated: true, channel: Channel.Reliable);
        }

        public bool TrySendInteractiveDeltaToSeat(int seatIndex, InteractiveObjectDeltaWireBroadcast msg)
        {
            if (!TryResolveConnection(seatIndex, out NetworkConnection conn))
                return false;
            _manager.ServerManager.Broadcast(conn, msg, requireAuthenticated: true, channel: Channel.Reliable);
            return true;
        }

        public void BroadcastEncounterState(EncounterStateSnapshot snapshot)
        {
            if (snapshot == null || !CanServerBroadcast()) return;
            _manager.ServerManager.Broadcast(
                RoomChannelWireBounds.EncodeEncounter(snapshot),
                requireAuthenticated: true,
                channel: Channel.Reliable);
        }

        public bool TrySendEncounterStateToSeat(int seatIndex, EncounterStateSnapshot snapshot)
        {
            if (snapshot == null || !TryResolveConnection(seatIndex, out NetworkConnection conn))
                return false;
            _manager.ServerManager.Broadcast(
                conn,
                RoomChannelWireBounds.EncodeEncounter(snapshot),
                requireAuthenticated: true,
                channel: Channel.Reliable);
            return true;
        }

        public void BroadcastEncounterTimer(in SynchronizedTimerSnapshot snapshot)
        {
            if (!CanServerBroadcast()) return;
            _manager.ServerManager.Broadcast(
                RoomChannelWireBounds.EncodeTimer(snapshot),
                requireAuthenticated: true,
                channel: Channel.Reliable);
        }

        public bool TrySendEncounterTimerToSeat(int seatIndex, in SynchronizedTimerSnapshot snapshot)
        {
            if (!TryResolveConnection(seatIndex, out NetworkConnection conn))
                return false;
            _manager.ServerManager.Broadcast(
                conn,
                RoomChannelWireBounds.EncodeTimer(snapshot),
                requireAuthenticated: true,
                channel: Channel.Reliable);
            return true;
        }

        public void BroadcastRoomPropState(RoomPropState state)
        {
            if (state == null || !CanServerBroadcast()) return;
            _manager.ServerManager.Broadcast(
                RoomChannelWireBounds.EncodeRoomProp(state),
                requireAuthenticated: true,
                channel: Channel.Reliable);
        }

        public bool TrySendRoomPropStateToSeat(int seatIndex, RoomPropState state)
        {
            if (state == null || !TryResolveConnection(seatIndex, out NetworkConnection conn))
                return false;
            _manager.ServerManager.Broadcast(
                conn,
                RoomChannelWireBounds.EncodeRoomProp(state),
                requireAuthenticated: true,
                channel: Channel.Reliable);
            return true;
        }

        public void BroadcastRoomCue(RoomCueEvent cue)
        {
            if (cue == null || !CanServerBroadcast()) return;
            _manager.ServerManager.Broadcast(
                RoomChannelWireBounds.EncodeRoomCue(cue),
                requireAuthenticated: true,
                channel: Channel.Reliable);
        }

        public bool TrySendRoomCueToSeat(int seatIndex, RoomCueEvent cue)
        {
            if (cue == null || !TryResolveConnection(seatIndex, out NetworkConnection conn))
                return false;
            _manager.ServerManager.Broadcast(
                conn,
                RoomChannelWireBounds.EncodeRoomCue(cue),
                requireAuthenticated: true,
                channel: Channel.Reliable);
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_manager == null) return;

            if (_manager.ServerManager != null)
            {
                _manager.ServerManager.UnregisterBroadcast<FacilityPreviewRequestWireBroadcast>(HandleServerPreviewRequest);
                _manager.ServerManager.UnregisterBroadcast<FacilityChoiceSubmissionWireBroadcast>(HandleServerChoiceSubmission);
                _manager.ServerManager.UnregisterBroadcast<FacilitySettlementQueryWireBroadcast>(HandleServerSettlementQuery);
                _manager.ServerManager.UnregisterBroadcast<InteractiveObjectClaimRequestWireBroadcast>(HandleServerInteractiveClaim);
            }

            if (_manager.ClientManager != null)
            {
                _manager.ClientManager.UnregisterBroadcast<FacilityPreviewOfferWireBroadcast>(HandleClientPreviewOffer);
                _manager.ClientManager.UnregisterBroadcast<FacilityTransactionReceiptWireBroadcast>(HandleClientTransactionReceipt);
                _manager.ClientManager.UnregisterBroadcast<InteractiveObjectClaimReceiptWireBroadcast>(HandleClientInteractiveReceipt);
                _manager.ClientManager.UnregisterBroadcast<InteractiveObjectDeltaWireBroadcast>(HandleClientInteractiveDelta);
                _manager.ClientManager.UnregisterBroadcast<EncounterStateWireBroadcast>(HandleClientEncounterState);
                _manager.ClientManager.UnregisterBroadcast<EncounterTimerWireBroadcast>(HandleClientEncounterTimer);
                _manager.ClientManager.UnregisterBroadcast<RoomPropStateWireBroadcast>(HandleClientRoomPropState);
                _manager.ClientManager.UnregisterBroadcast<RoomCueWireBroadcast>(HandleClientRoomCue);
            }
        }

        private void HandleServerPreviewRequest(NetworkConnection connection, FacilityPreviewRequestWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable || !TryResolveSenderSeat(connection, out SeatRecord seat)) return;
            if (msg.RoomEpoch == 0u || msg.RequestSeq == 0ul ||
                !RoomChannelWireBounds.IsValidId(msg.FacilityId) ||
                !RoomChannelWireBounds.IsValidId(msg.FacilityKind) ||
                !RoomChannelWireBounds.IsValidPayload(msg.ContextPayload, RoomChannelWireBounds.MaxFacilityPayloadBytes))
            {
                return;
            }

            ServerPreviewRequested?.Invoke(seat, msg);
        }

        private void HandleServerChoiceSubmission(NetworkConnection connection, FacilityChoiceSubmissionWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable || !TryResolveSenderSeat(connection, out SeatRecord seat)) return;
            if (msg.RoomEpoch == 0u || msg.RequestSeq == 0ul ||
                !RoomChannelWireBounds.IsValidId(msg.FacilityId) ||
                !RoomChannelWireBounds.IsValidId(msg.FacilityKind) ||
                !RoomChannelWireBounds.IsValidPayload(msg.ChoicePayload, RoomChannelWireBounds.MaxFacilityPayloadBytes))
            {
                return;
            }

            ServerChoiceSubmitted?.Invoke(seat, msg);
        }

        private void HandleServerSettlementQuery(NetworkConnection connection, FacilitySettlementQueryWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable || !TryResolveSenderSeat(connection, out SeatRecord seat)) return;
            if (msg.RoomEpoch == 0u || msg.RequestSeq == 0ul || !RoomChannelWireBounds.IsValidId(msg.FacilityId))
                return;

            ServerSettlementQueried?.Invoke(seat, msg);
        }

        private void HandleServerInteractiveClaim(NetworkConnection connection, InteractiveObjectClaimRequestWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable || !TryResolveSenderSeat(connection, out SeatRecord seat)) return;
            if (msg.RoomEpoch == 0u || msg.RequestId == 0ul || !RoomChannelWireBounds.IsValidId(msg.ObjectId))
                return;

            ServerInteractiveClaimRequested?.Invoke(seat, msg);
        }

        private void HandleClientPreviewOffer(FacilityPreviewOfferWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable || !RoomChannelWireBounds.IsValidPreviewOffer(in msg))
                return;

            ClientPreviewOfferReceived?.Invoke(msg);
        }

        private void HandleClientTransactionReceipt(FacilityTransactionReceiptWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable || !RoomChannelWireBounds.IsValidTransactionReceipt(in msg))
                return;

            ClientTransactionReceiptReceived?.Invoke(msg);
        }

        private void HandleClientInteractiveReceipt(InteractiveObjectClaimReceiptWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable || !RoomChannelWireBounds.IsValidInteractiveReceipt(in msg))
                return;

            ClientInteractiveReceiptReceived?.Invoke(msg);
        }

        private void HandleClientInteractiveDelta(InteractiveObjectDeltaWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable || !RoomChannelWireBounds.IsValidInteractiveDelta(in msg))
                return;

            ClientInteractiveDeltaReceived?.Invoke(msg);
        }

        private void HandleClientEncounterState(EncounterStateWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable) return;
            if (RoomChannelWireBounds.TryDecodeEncounter(in msg, out EncounterStateSnapshot snapshot))
                ClientEncounterStateReceived?.Invoke(snapshot);
        }

        private void HandleClientEncounterTimer(EncounterTimerWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable) return;
            if (RoomChannelWireBounds.TryDecodeTimer(in msg, out SynchronizedTimerSnapshot snapshot))
                ClientEncounterTimerReceived?.Invoke(snapshot);
        }

        private void HandleClientRoomPropState(RoomPropStateWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable) return;
            if (RoomChannelWireBounds.TryDecodeRoomProp(in msg, out RoomPropState state))
                ClientRoomPropStateReceived?.Invoke(state);
        }

        private void HandleClientRoomCue(RoomCueWireBroadcast msg, Channel channel)
        {
            if (_disposed || channel != Channel.Reliable) return;
            if (RoomChannelWireBounds.TryDecodeRoomCue(in msg, out RoomCueEvent cue))
                ClientRoomCueReceived?.Invoke(cue);
        }

        private bool TryResolveSenderSeat(NetworkConnection connection, out SeatRecord seat)
        {
            seat = default;
            return connection != null &&
                   connection.IsAuthenticated &&
                   _seats.TryResolveByConnection(connection.ClientId, out seat);
        }

        private bool TryResolveConnection(int seatIndex, out NetworkConnection conn)
        {
            conn = null;
            if (!CanServerBroadcast())
                return false;
            if (!_seats.TryResolveBySeat(seatIndex, out SeatRecord seat) || !seat.IsConnected)
                return false;
            return _manager.ServerManager.Clients.TryGetValue(seat.ConnectionId, out conn) &&
                   conn != null &&
                   conn.IsValid &&
                   conn.IsAuthenticated;
        }

        private bool CanServerBroadcast() => !_disposed && _manager != null && _manager.ServerManager != null && _manager.ServerManager.Started;
        private bool CanClientBroadcast() => !_disposed && _manager != null && _manager.ClientManager != null && _manager.ClientManager.Started;
    }
}
#endif
