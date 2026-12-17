#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using FishNet.Object.Synchronizing;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.FishNet
{
    public interface IEpochVersionedState
    {
        uint StateEpoch { get; }
        uint EventId { get; }
        uint Revision { get; }
        MirrorStateChange ChangeKind { get; }
    }

    /// <summary>
    /// FishNet ILPostProcessor-safe helper pairing a <see cref="NetworkBehaviour"/>-owned
    /// <see cref="SyncVar{T}"/> with <see cref="EpochVersionedMirror{TState}"/>.
    /// Holds no <see cref="SyncVar{T}"/> field (nor closure capturing one) because FishNet 4.7 ILPP
    /// forbids <c>SyncBase</c> fields on non-<see cref="FishNet.Object.NetworkBehaviour"/> types.
    /// Owning <see cref="FishNet.Object.NetworkBehaviour"/> subscribes <see cref="HandleSyncVarChanged"/>
    /// in <c>Awake()</c> and unsubscribes in <c>OnDestroy()</c>.
    /// </summary>
    public sealed class EpochSyncVarBinder<TState> where TState : IEpochVersionedState
    {
        private readonly EpochVersionedMirror<TState> _mirror;
        private readonly Action<TState> _onAccepted;
        private readonly Action<TState, EpochMirrorRejection> _onRejected;

        public EpochSyncVarBinder(
            Func<TState, TState, bool> sameInstance,
            Action<TState> onAccepted,
            Action<TState, EpochMirrorRejection> onRejected = null,
            MirrorInstancePolicy policy = MirrorInstancePolicy.ReplaceFromSnapshot)
        {
            _mirror = new EpochVersionedMirror<TState>(sameInstance, policy);
            _onAccepted = onAccepted ?? throw new ArgumentNullException(nameof(onAccepted));
            _onRejected = onRejected;
        }

        public uint StateEpoch => _mirror.StateEpoch;
        public uint LastEventId => _mirror.LastEventId;
        public bool HasActiveState => _mirror.HasActiveState;
        public TState Current => _mirror.Current;

        public void PublishServerState(SyncVar<TState> syncVar, TState nextState)
        {
            if (syncVar == null)
                throw new ArgumentNullException(nameof(syncVar));

            syncVar.Value = nextState;
        }

        public void ApplyInitialClientState(SyncVar<TState> syncVar)
        {
            if (syncVar == null)
                throw new ArgumentNullException(nameof(syncVar));

            TState value = syncVar.Value;
            if (value != null && value.StateEpoch != 0u && value.EventId != 0u && value.Revision != 0u)
                TryAcceptClientState(value);
        }

        public void HandleSyncVarChanged(TState previous, TState next, bool asServer)
        {
            if (asServer || next == null)
                return;

            TryAcceptClientState(next);
        }

        public bool TryAcceptClientState(TState next)
        {
            if (next == null)
                return false;

            if (_mirror.TryApply(
                next,
                next.StateEpoch,
                next.EventId,
                next.Revision,
                next.ChangeKind,
                out EpochMirrorRejection rejection))
            {
                _onAccepted(next);
                return true;
            }

            _onRejected?.Invoke(next, rejection);
            return false;
        }

        public void Reset() => _mirror.Reset();
    }
}
#endif
