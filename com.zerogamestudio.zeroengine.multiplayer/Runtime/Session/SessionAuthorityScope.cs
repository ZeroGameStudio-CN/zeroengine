using System;

namespace ZeroEngine.Multiplayer.Session
{
    public enum SessionAuthorityMode : byte
    {
        LocalOwned = 0,
        HostAuthoritative = 1,
        GuestPending = 2,
        GuestReadOnly = 3
    }

    public enum SideEffectCategory : byte
    {
        WorldSimulation = 0,
        LocalSaveWrite = 1,
        NarrativeStateMutation = 2,
        LocalPresentationOnly = 3,
        MetaProgressionWrite = 4,
        RoomTransition = 5,
        CombatAuthority = 6
    }

    public readonly struct SideEffectDecision : IEquatable<SideEffectDecision>
    {
        public SideEffectDecision(bool allowed, SessionAuthorityMode mode, string reason)
        {
            Allowed = allowed;
            Mode = mode;
            Reason = reason ?? string.Empty;
        }

        public bool Allowed { get; }
        public SessionAuthorityMode Mode { get; }
        public string Reason { get; }

        public static SideEffectDecision Allow(SessionAuthorityMode mode) =>
            new SideEffectDecision(true, mode, string.Empty);

        public static SideEffectDecision Block(SessionAuthorityMode mode, string reason) =>
            new SideEffectDecision(false, mode, string.IsNullOrWhiteSpace(reason) ? "blocked" : reason);

        public bool Equals(SideEffectDecision other) =>
            Allowed == other.Allowed &&
            Mode == other.Mode &&
            string.Equals(Reason, other.Reason, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is SideEffectDecision other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Allowed.GetHashCode();
                hash = (hash * 397) ^ (int)Mode;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Reason ?? string.Empty);
                return hash;
            }
        }

        public static bool operator ==(SideEffectDecision left, SideEffectDecision right) => left.Equals(right);
        public static bool operator !=(SideEffectDecision left, SideEffectDecision right) => !left.Equals(right);
    }

    /// <summary>
    /// Generalizes fail-closed local-vs-multiplayer authority isolation across an entire session.
    /// Joining a remote host immediately transitions into <see cref="SessionAuthorityMode.GuestPending"/>
    /// before the first authoritative snapshot arrives, preventing accidental local world or save writes.
    /// </summary>
    public sealed class SessionAuthorityScope
    {
        private SessionAuthorityMode _mode = SessionAuthorityMode.LocalOwned;
        private SessionId _sessionId;
        private uint _stateEpoch;

        public SessionAuthorityMode Mode => _mode;
        public SessionId SessionId => _sessionId;
        public uint StateEpoch => _stateEpoch;

        public bool IsLocalOwned => _mode == SessionAuthorityMode.LocalOwned;
        public bool IsMultiplayerActive => _mode != SessionAuthorityMode.LocalOwned;
        public bool IsHostAuthoritative => _mode == SessionAuthorityMode.HostAuthoritative;
        public bool IsGuest => _mode == SessionAuthorityMode.GuestPending || _mode == SessionAuthorityMode.GuestReadOnly;
        public bool IsGuestPending => _mode == SessionAuthorityMode.GuestPending;
        public bool IsAuthority => _mode == SessionAuthorityMode.LocalOwned || _mode == SessionAuthorityMode.HostAuthoritative;
        public bool CanMutateWorld => IsAuthority;
        public bool IsLocalSaveWriteAllowed => _mode == SessionAuthorityMode.LocalOwned;

        public event Action<SessionAuthorityMode, SessionId, uint> ScopeChanged;

        public bool EnterHostAuthoritative(SessionId sessionId, uint stateEpoch)
        {
            if (sessionId.IsEmpty || stateEpoch == 0u)
                return false;

            if (_mode == SessionAuthorityMode.HostAuthoritative &&
                _sessionId == sessionId &&
                stateEpoch < _stateEpoch)
            {
                return false;
            }

            if (_mode == SessionAuthorityMode.HostAuthoritative &&
                _sessionId == sessionId &&
                _stateEpoch == stateEpoch)
            {
                return true;
            }

            _mode = SessionAuthorityMode.HostAuthoritative;
            _sessionId = sessionId;
            _stateEpoch = stateEpoch;
            ScopeChanged?.Invoke(_mode, _sessionId, _stateEpoch);
            return true;
        }

        public bool EnterGuestPending(SessionId sessionId, uint stateEpoch)
        {
            if (sessionId.IsEmpty || stateEpoch == 0u)
                return false;

            if (IsGuest && _sessionId == sessionId)
            {
                if (stateEpoch < _stateEpoch)
                    return false;
                if (_mode == SessionAuthorityMode.GuestPending && stateEpoch == _stateEpoch)
                    return true;
            }

            _mode = SessionAuthorityMode.GuestPending;
            _sessionId = sessionId;
            _stateEpoch = stateEpoch;
            ScopeChanged?.Invoke(_mode, _sessionId, _stateEpoch);
            return true;
        }

        public bool PromoteGuestReadOnly(SessionId sessionId, uint stateEpoch)
        {
            if (sessionId.IsEmpty || stateEpoch == 0u)
                return false;

            if (_mode == SessionAuthorityMode.GuestPending)
            {
                if (_sessionId != sessionId || stateEpoch != _stateEpoch)
                    return false;
            }
            else if (_mode == SessionAuthorityMode.GuestReadOnly)
            {
                if (_sessionId == sessionId && stateEpoch < _stateEpoch)
                    return false;
                if (_sessionId == sessionId && stateEpoch == _stateEpoch)
                    return true;
            }
            else if (_mode == SessionAuthorityMode.HostAuthoritative)
            {
                return false;
            }

            _mode = SessionAuthorityMode.GuestReadOnly;
            _sessionId = sessionId;
            _stateEpoch = stateEpoch;
            ScopeChanged?.Invoke(_mode, _sessionId, _stateEpoch);
            return true;
        }

        public bool ExitToLocalOwned()
        {
            if (_mode == SessionAuthorityMode.LocalOwned && _sessionId.IsEmpty && _stateEpoch == 0u)
                return false;

            _mode = SessionAuthorityMode.LocalOwned;
            _sessionId = default;
            _stateEpoch = 0u;
            ScopeChanged?.Invoke(_mode, _sessionId, _stateEpoch);
            return true;
        }
    }

    /// <summary>
    /// Central fail-closed policy evaluator replacing scattered session-active checks.
    /// </summary>
    public static class MultiplayerSideEffectGuard
    {
        public static SideEffectDecision Evaluate(
            SessionAuthorityScope scope,
            SideEffectCategory category,
            bool isLocalActorOwned = true)
        {
            SessionAuthorityMode mode = scope == null ? SessionAuthorityMode.LocalOwned : scope.Mode;

            if (category == SideEffectCategory.LocalPresentationOnly)
            {
                return isLocalActorOwned
                    ? SideEffectDecision.Allow(mode)
                    : SideEffectDecision.Block(mode, "presentation.remote_actor_filtered");
            }

            switch (mode)
            {
                case SessionAuthorityMode.LocalOwned:
                    return SideEffectDecision.Allow(mode);

                case SessionAuthorityMode.HostAuthoritative:
                    switch (category)
                    {
                        case SideEffectCategory.WorldSimulation:
                        case SideEffectCategory.RoomTransition:
                        case SideEffectCategory.CombatAuthority:
                            return SideEffectDecision.Allow(mode);
                        case SideEffectCategory.LocalSaveWrite:
                            return SideEffectDecision.Block(mode, "save.isolated_in_multiplayer");
                        case SideEffectCategory.NarrativeStateMutation:
                            return SideEffectDecision.Block(mode, "narrative.isolated_in_multiplayer");
                        case SideEffectCategory.MetaProgressionWrite:
                            return SideEffectDecision.Block(mode, "meta.requires_authoritative_settlement");
                        default:
                            return SideEffectDecision.Block(mode, "side_effect.unsupported");
                    }

                case SessionAuthorityMode.GuestPending:
                    return SideEffectDecision.Block(mode, "guest.pending_baseline");

                case SessionAuthorityMode.GuestReadOnly:
                    return SideEffectDecision.Block(mode, "guest.read_only");

                default:
                    return SideEffectDecision.Block(mode, "authority.unknown_mode");
            }
        }
    }
}
