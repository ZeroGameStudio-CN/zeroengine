#if ZE_MULTIPLAYER_HAS_PERSISTENCE
using System;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Persistence
{
    public enum MultiplayerSaveSlotOperation : byte
    {
        Save = 0,
        Load = 1,
        Delete = 2,
        AutoSave = 3
    }

    public readonly struct MultiplayerSaveSlotGateDecision : IEquatable<MultiplayerSaveSlotGateDecision>
    {
        private MultiplayerSaveSlotGateDecision(bool allowed, string reason)
        {
            Allowed = allowed;
            Reason = reason ?? string.Empty;
        }

        public bool Allowed { get; }
        public string Reason { get; }

        public static MultiplayerSaveSlotGateDecision Allow() =>
            new MultiplayerSaveSlotGateDecision(true, string.Empty);

        public static MultiplayerSaveSlotGateDecision Block(string reason) =>
            new MultiplayerSaveSlotGateDecision(false, string.IsNullOrWhiteSpace(reason) ? "multiplayer.save_slot_blocked" : reason);

        public bool Equals(MultiplayerSaveSlotGateDecision other) =>
            Allowed == other.Allowed && string.Equals(Reason, other.Reason, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is MultiplayerSaveSlotGateDecision other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (Allowed.GetHashCode() * 397) ^ StringComparer.Ordinal.GetHashCode(Reason ?? string.Empty);
            }
        }

        public static bool operator ==(MultiplayerSaveSlotGateDecision left, MultiplayerSaveSlotGateDecision right) => left.Equals(right);
        public static bool operator !=(MultiplayerSaveSlotGateDecision left, MultiplayerSaveSlotGateDecision right) => !left.Equals(right);
    }

    /// <summary>
    /// Orthogonal session-scoped save slot isolation gate. Prevents accidental writes or deletes
    /// against solo save slots while a multiplayer session is active (HostAuthoritative, GuestPending,
    /// or GuestReadOnly), while permitting explicitly allowlisted multiplayer-owned slots (such as
    /// checkpoint stores or receipt inboxes) and optional read-only loads.
    /// </summary>
    public sealed class MultiplayerSaveSlotIsolationGate
    {
        private readonly SessionAuthorityScope _scope;
        private readonly Func<string, bool> _isAllowedMultiplayerSlot;
        private readonly bool _allowReadOnlyLoadsInMultiplayer;

        public MultiplayerSaveSlotIsolationGate(
            SessionAuthorityScope scope,
            Func<string, bool> isAllowedMultiplayerSlot = null,
            bool allowReadOnlyLoadsInMultiplayer = true)
        {
            _scope = scope ?? throw new ArgumentNullException(nameof(scope));
            _isAllowedMultiplayerSlot = isAllowedMultiplayerSlot;
            _allowReadOnlyLoadsInMultiplayer = allowReadOnlyLoadsInMultiplayer;
        }

        public SessionAuthorityScope Scope => _scope;

        public MultiplayerSaveSlotGateDecision Evaluate(string slotId, MultiplayerSaveSlotOperation operation)
        {
            if (!_scope.IsMultiplayerActive)
                return MultiplayerSaveSlotGateDecision.Allow();

            if (operation == MultiplayerSaveSlotOperation.Load && _allowReadOnlyLoadsInMultiplayer)
                return MultiplayerSaveSlotGateDecision.Allow();

            if (!string.IsNullOrWhiteSpace(slotId) &&
                _isAllowedMultiplayerSlot != null &&
                _isAllowedMultiplayerSlot(slotId.Trim()))
            {
                return MultiplayerSaveSlotGateDecision.Allow();
            }

            return MultiplayerSaveSlotGateDecision.Block(
                $"multiplayer.save_slot_isolated:{_scope.Mode}:{operation}");
        }

        public bool CanWrite(string slotId) =>
            Evaluate(slotId, MultiplayerSaveSlotOperation.Save).Allowed;

        public bool CanDelete(string slotId) =>
            Evaluate(slotId, MultiplayerSaveSlotOperation.Delete).Allowed;
    }
}
#endif
