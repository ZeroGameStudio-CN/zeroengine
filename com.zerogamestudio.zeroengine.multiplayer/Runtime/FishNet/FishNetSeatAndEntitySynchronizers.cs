#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using FishNet.Object;
using FishNet.Object.Synchronizing;
using FishNet.Transporting;
using UnityEngine;
using ZeroEngine.Multiplayer.Replication;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.FishNet
{
    public struct SeatSyncSnapshot : IEquatable<SeatSyncSnapshot>
    {
        public int SeatIndex;
        public string PlayerKey;
        public bool IsHost;
        public bool IsReady;
        public byte LifecycleStatus;
        public uint StateEpoch;
        public ulong Revision;

        public SeatLifecycleStatus Status => (SeatLifecycleStatus)LifecycleStatus;

        public static SeatSyncSnapshot FromRecord(SeatRecord record) => new()
        {
            SeatIndex = record.SeatIndex,
            PlayerKey = record.PlayerKey ?? string.Empty,
            IsHost = record.IsHost,
            IsReady = record.IsReady,
            LifecycleStatus = (byte)record.Status,
            StateEpoch = record.StateEpoch,
            Revision = record.Revision
        };

        public bool Equals(SeatSyncSnapshot other) =>
            SeatIndex == other.SeatIndex &&
            string.Equals(PlayerKey, other.PlayerKey, StringComparison.Ordinal) &&
            IsHost == other.IsHost &&
            IsReady == other.IsReady &&
            LifecycleStatus == other.LifecycleStatus &&
            StateEpoch == other.StateEpoch &&
            Revision == other.Revision;

        public override bool Equals(object obj) => obj is SeatSyncSnapshot other && Equals(other);

        public override int GetHashCode() =>
            unchecked((SeatIndex * 397) ^ StringComparer.Ordinal.GetHashCode(PlayerKey ?? string.Empty) ^ (int)Revision);
    }

    public struct EntityStatusSyncState : IEpochVersionedState, IEquatable<EntityStatusSyncState>
    {
        public uint StateEpoch;
        public uint EventId;
        public uint Revision;
        public byte ChangeKindValue;
        public int CurrentHealth;
        public int MaxHealth;
        public int Shield;
        public int Poise;
        public byte LifeState;
        public uint StatusFlags;

        uint IEpochVersionedState.StateEpoch => StateEpoch;
        uint IEpochVersionedState.EventId => EventId;
        uint IEpochVersionedState.Revision => Revision;
        MirrorStateChange IEpochVersionedState.ChangeKind => (MirrorStateChange)ChangeKindValue;

        public bool Equals(EntityStatusSyncState other) =>
            StateEpoch == other.StateEpoch &&
            EventId == other.EventId &&
            Revision == other.Revision &&
            ChangeKindValue == other.ChangeKindValue &&
            CurrentHealth == other.CurrentHealth &&
            MaxHealth == other.MaxHealth &&
            Shield == other.Shield &&
            Poise == other.Poise &&
            LifeState == other.LifeState &&
            StatusFlags == other.StatusFlags;

        public override bool Equals(object obj) => obj is EntityStatusSyncState other && Equals(other);
        public override int GetHashCode() => unchecked(((int)StateEpoch * 397) ^ (int)EventId ^ (int)Revision);
    }

    public struct EntityTerminalEvent
    {
        public uint StateEpoch;
        public uint EventId;
        public byte TerminalKind;
        public int InstigatorSeatIndex;
        public int FinalValue;
    }

    /// <summary>
    /// Concrete, IL-Weaver-safe composition component replicating <see cref="AuthenticatedSeatRegistry"/>
    /// over FishNet 4.7 <see cref="SyncList{T}"/> with minimal server diffs and automatic late-join sync.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkObject))]
    public sealed class FishNetSeatRosterSynchronizer : NetworkBehaviour
    {
        private readonly SyncVar<uint> _sessionEpoch =
            new(new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers, 0f, Channel.Reliable));
        private readonly SyncList<SeatSyncSnapshot> _seats =
            new(new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers, 0f, Channel.Reliable));

        public uint SessionEpoch => _sessionEpoch.Value;
        public IReadOnlyList<SeatSyncSnapshot> Seats => _seats;

        public event Action<uint> ClientEpochChanged;
        public event Action<IReadOnlyList<SeatSyncSnapshot>> ClientRosterChanged;

        private void Awake()
        {
            _sessionEpoch.OnChange += HandleEpochChanged;
            _seats.OnChange += HandleSeatsChanged;
        }

        private void OnDestroy()
        {
            _sessionEpoch.OnChange -= HandleEpochChanged;
            _seats.OnChange -= HandleSeatsChanged;
        }

        public override void OnStartClient()
        {
            base.OnStartClient();
            if (_sessionEpoch.Value != 0u)
                ClientEpochChanged?.Invoke(_sessionEpoch.Value);
            ClientRosterChanged?.Invoke(_seats);
        }

        public void SyncFromRegistry(AuthenticatedSeatRegistry registry)
        {
            if (registry == null || !IsServerInitialized)
                return;

            if (_sessionEpoch.Value != registry.StateEpoch)
                _sessionEpoch.Value = registry.StateEpoch;

            SeatRecord[] occupied = registry.CopyOccupiedSeats();
            int targetCount = occupied.Length;

            while (_seats.Count > targetCount)
                _seats.RemoveAt(_seats.Count - 1);

            for (int i = 0; i < targetCount; i++)
            {
                SeatSyncSnapshot next = SeatSyncSnapshot.FromRecord(occupied[i]);
                if (i < _seats.Count)
                {
                    if (!_seats[i].Equals(next))
                        _seats[i] = next;
                }
                else
                {
                    _seats.Add(next);
                }
            }
        }

        private void HandleEpochChanged(uint previous, uint next, bool asServer)
        {
            if (asServer) return;
            ClientEpochChanged?.Invoke(next);
        }

        private void HandleSeatsChanged(SyncListOperation op, int index, SeatSyncSnapshot oldItem, SeatSyncSnapshot newItem, bool asServer)
        {
            if (asServer) return;
            ClientRosterChanged?.Invoke(_seats);
        }
    }

    /// <summary>
    /// Concrete, IL-Weaver-safe composition component pairing <see cref="EpochSyncVarBinder{TState}"/>
    /// for live entity status sync with an unbuffered terminal <c>[ObserversRpc]</c> for same-frame despawn.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkObject))]
    public sealed class FishNetEntityStatusSynchronizer : NetworkBehaviour
    {
        private readonly SyncVar<EntityStatusSyncState> _status =
            new(new SyncTypeSettings(WritePermission.ServerOnly, ReadPermission.Observers, 0f, Channel.Reliable));

        private EpochSyncVarBinder<EntityStatusSyncState> _binder;
        private uint _lastTerminalEpoch;
        private uint _lastTerminalEventId;

        public EntityStatusSyncState CurrentStatus => _binder != null && _binder.HasActiveState ? _binder.Current : _status.Value;
        public bool HasActiveStatus => _binder != null && _binder.HasActiveState;

        public event Action<EntityStatusSyncState> ClientStatusAccepted;
        public event Action<EntityStatusSyncState, EpochMirrorRejection> ClientStatusRejected;
        public event Action<EntityTerminalEvent> ClientTerminalEventReceived;

        private void Awake()
        {
            _binder = new EpochSyncVarBinder<EntityStatusSyncState>(
                sameInstance: (a, b) => a.StateEpoch == b.StateEpoch,
                onAccepted: state => ClientStatusAccepted?.Invoke(state),
                onRejected: (state, reason) => ClientStatusRejected?.Invoke(state, reason));
            _status.OnChange += _binder.HandleSyncVarChanged;
        }

        private void OnDestroy()
        {
            if (_binder != null)
            {
                _status.OnChange -= _binder.HandleSyncVarChanged;
                _binder = null;
            }
        }

        public override void OnStartClient()
        {
            base.OnStartClient();
            _binder?.ApplyInitialClientState(_status);
        }

        public void PublishServerStatus(EntityStatusSyncState nextState)
        {
            if (!IsServerInitialized)
                return;

            _binder?.PublishServerState(_status, nextState);
        }

        public void PublishTerminalEvent(EntityTerminalEvent terminalEvent, bool despawnImmediately = false)
        {
            if (!IsServerInitialized)
                return;

            ApplyTerminalEventObserversRpc(terminalEvent);
            if (despawnImmediately && NetworkObject != null && NetworkObject.IsSpawned)
                ServerManager.Despawn(NetworkObject);
        }

        public void ResetClientState()
        {
            _binder?.Reset();
            _lastTerminalEpoch = 0u;
            _lastTerminalEventId = 0u;
        }

        [ObserversRpc(BufferLast = false)]
        private void ApplyTerminalEventObserversRpc(EntityTerminalEvent terminalEvent)
        {
            if (terminalEvent.StateEpoch == 0u || terminalEvent.EventId == 0u)
                return;
            if (terminalEvent.StateEpoch < _lastTerminalEpoch)
                return;
            if (terminalEvent.StateEpoch == _lastTerminalEpoch && terminalEvent.EventId <= _lastTerminalEventId)
                return;

            _lastTerminalEpoch = terminalEvent.StateEpoch;
            _lastTerminalEventId = terminalEvent.EventId;
            ClientTerminalEventReceived?.Invoke(terminalEvent);
        }
    }
}
#endif
