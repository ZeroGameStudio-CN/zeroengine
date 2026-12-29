using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Presentation
{
    public enum MultiplayerNotificationSeverity
    {
        Info,
        Warning,
        Error
    }

    public readonly struct MultiplayerUiNotification
    {
        public MultiplayerUiNotification(
            MultiplayerNotificationSeverity severity,
            string messageKey,
            IReadOnlyList<string> arguments = null)
        {
            Severity = severity;
            MessageKey = messageKey ?? string.Empty;
            Arguments = arguments ?? Array.Empty<string>();
        }

        public MultiplayerNotificationSeverity Severity { get; }
        public string MessageKey { get; }
        public IReadOnlyList<string> Arguments { get; }
    }

    public readonly struct MultiplayerModeOption
    {
        public MultiplayerModeOption(string modeId, string labelKey, bool enabled = true)
        {
            ModeId = modeId ?? string.Empty;
            LabelKey = labelKey ?? string.Empty;
            Enabled = enabled;
        }

        public string ModeId { get; }
        public string LabelKey { get; }
        public bool Enabled { get; }
    }

    public readonly struct MultiplayerPendingInvite
    {
        public MultiplayerPendingInvite(RoomId roomId, PlatformUser sender)
        {
            RoomId = roomId;
            Sender = sender;
        }

        public RoomId RoomId { get; }
        public PlatformUser Sender { get; }
        public bool IsValid => !RoomId.IsEmpty;
    }

    public enum LobbyLeaveDecision
    {
        None,
        RequireHostConfirmation,
        LeaveRoom,
        CloseLobby
    }

    /// <summary>
    /// UI-framework-agnostic, event-driven lobby ViewModel for UGUI, UI Toolkit, or headless tests.
    /// Wraps <see cref="MultiplayerViewState"/> with room directory selection, mode/password drafts,
    /// pending invite state, and two-step host leave confirmation.
    /// </summary>
    public sealed class MultiplayerLobbyViewModel
    {
        private readonly IMultiplayerSessionSettings _settings;
        private readonly List<RoomListing> _rooms = new List<RoomListing>();
        private readonly List<MultiplayerModeOption> _modes = new List<MultiplayerModeOption>();

        private MultiplayerViewState _state;
        private PlatformUser _localUser;
        private bool _canContinueSavedSession;
        private bool _canRematch;
        private bool _isLocalReady;
        private string _selectedModeId = string.Empty;
        private string _createPassword = string.Empty;
        private string _joinPassword = string.Empty;
        private string _roomCodeInput = string.Empty;
        private int _lastAppliedRoomQueryGeneration;
        private RoomId _selectedRoomId;
        private RoomId _hostLeaveConfirmRoomId;
        private MultiplayerPendingInvite _pendingInvite;
        private MultiplayerErrorCode _lastNotifiedError;
        private string _lastNotifiedErrorKey = string.Empty;

        public MultiplayerLobbyViewModel(IMultiplayerSessionSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _state = MultiplayerViewState.Create(
                new MultiplayerSessionSnapshot(
                    SessionPhase.Offline,
                    null,
                    default,
                    false,
                    false,
                    RetryOperationKind.None,
                    OperationResult.Success(),
                    TimeSpan.Zero),
                _settings);
        }

        public event Action Changed;
        public event Action<MultiplayerUiNotification> NotificationRaised;

        public MultiplayerViewState State => _state;
        public SessionPhase Phase => _state.Phase;
        public RoomSnapshot Room => _state.Room;
        public PlatformUser LocalUser => _localUser;
        public IReadOnlyList<RoomListing> Rooms => _rooms;
        public IReadOnlyList<MultiplayerModeOption> Modes => _modes;
        public RoomId SelectedRoomId => _selectedRoomId;
        public string SelectedModeId => _selectedModeId;
        public string CreatePassword => _createPassword;
        public string JoinPassword => _joinPassword;
        public string RoomCodeInput => _roomCodeInput;
        public string RoomCode => _state.RoomCode;
        public MultiplayerPendingInvite PendingInvite => _pendingInvite;
        public bool HasPendingInvite => _pendingInvite.IsValid;
        public bool IsInRoom => _state.Room != null;
        public bool IsHost => _state.Room != null && _state.Room.IsHost(_localUser.Id);
        public bool IsLocalReady => _isLocalReady;
        public bool NeedsHostLeaveConfirmation =>
            IsInRoom && IsHost && !_hostLeaveConfirmRoomId.IsEmpty && _hostLeaveConfirmRoomId == _state.Room.Id;

        public int MemberCount => _state.Room != null ? _state.Room.Members.Count : 0;
        public int MaxMembers => _state.Room != null ? _state.Room.MaxMembers : _settings.MaxPlayers;
        public int HumanMemberCount => _state.HumanMemberCount;
        public int ReadyHumanCount => _state.ReadyHumanCount;
        public int BotCount => _state.BotCount;
        public int EffectiveOpenSlots => _state.EffectiveOpenSlots;
        public SeatCapacitySummary Capacity => _state.Capacity;

        public int ReadyCount
        {
            get
            {
                if (_state.Room == null)
                {
                    return 0;
                }

                int ready = 0;
                IReadOnlyList<RoomMember> members = _state.Room.Members;
                for (int i = 0; i < members.Count; i++)
                {
                    if (members[i].IsBot || members[i].ConnectionPhase == MemberConnectionPhase.Ready)
                    {
                        ready++;
                    }
                }

                return ready;
            }
        }

        public bool CanCreate => _state.CanCreate;
        public bool CanContinue => _state.CanCreate && _canContinueSavedSession;
        public bool CanRefresh => !IsInRoom && _state.Phase == SessionPhase.Idle;
        public bool CanJoinSelected => CanRefresh && !_selectedRoomId.IsEmpty;
        public bool CanJoinByCode => CanRefresh && RoomCodeUtility.IsValid(_roomCodeInput);
        public bool CanQuickJoin => CanRefresh && QuickJoinRoomSelector.SelectBest(_rooms).HasValue;
        public RoomListing? SelectedQuickJoinRoom => QuickJoinRoomSelector.SelectBest(_rooms);
        public bool CanInvite => _state.CanInvite;
        public bool CanReady => IsInRoom && (_state.Phase == SessionPhase.InRoom || _state.Phase == SessionPhase.Ready);
        public bool CanStart => _state.CanStart;
        public bool CanRematch => IsInRoom && _canRematch && _state.Phase == SessionPhase.Ready;
        public bool CanLeave => _state.CanLeave;
        public bool CanRetry => _state.CanRetry;
        public bool CanAddBot =>
            IsInRoom && IsHost && EffectiveOpenSlots > 0 &&
            (_state.Phase == SessionPhase.InRoom || _state.Phase == SessionPhase.Ready);
        public bool CanRemoveBot =>
            IsInRoom && IsHost && BotCount > 0 &&
            (_state.Phase == SessionPhase.InRoom || _state.Phase == SessionPhase.Ready);

        public bool CanKickMember(PlatformUserId memberId)
        {
            if (!IsInRoom || !IsHost || memberId.IsEmpty || memberId == _localUser.Id)
            {
                return false;
            }

            IReadOnlyList<RoomMember> members = _state.Room.Members;
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].User.Id == memberId && !members[i].IsHost)
                {
                    return true;
                }
            }

            return false;
        }

        public string TitleKey => IsInRoom
            ? MultiplayerLocalizationKeys.LobbyTitleRoom
            : MultiplayerLocalizationKeys.LobbyTitleBrowse;

        public string PrimaryStatusKey
        {
            get
            {
                if (!string.IsNullOrEmpty(_state.ErrorMessageKey))
                {
                    return _state.ErrorMessageKey;
                }

                if (!string.IsNullOrEmpty(_state.ProgressMessageKey))
                {
                    return _state.ProgressMessageKey;
                }

                if (NeedsHostLeaveConfirmation)
                {
                    return MultiplayerLocalizationKeys.LobbyStatusHostLeaveConfirm;
                }

                if (HasPendingInvite)
                {
                    return MultiplayerLocalizationKeys.LobbyStatusInvitePending;
                }

                if (_state.Phase == SessionPhase.Offline)
                {
                    return MultiplayerLocalizationKeys.LobbyStatusOffline;
                }

                if (IsInRoom)
                {
                    return ReadyCount >= _settings.MinimumPlayersToStart && ReadyCount == MemberCount
                        ? MultiplayerLocalizationKeys.LobbyStatusReady
                        : MultiplayerLocalizationKeys.LobbyStatusWaitingMembers;
                }

                return _rooms.Count == 0
                    ? MultiplayerLocalizationKeys.LobbyStatusEmptyRooms
                    : MultiplayerLocalizationKeys.LobbyStatusReady;
            }
        }

        public IReadOnlyList<string> PrimaryStatusArguments =>
            !string.IsNullOrEmpty(_state.ErrorMessageKey) ? _state.ErrorArguments : Array.Empty<string>();

        public string LeaveActionKey =>
            !IsInRoom
                ? MultiplayerLocalizationKeys.LobbyActionBack
                : NeedsHostLeaveConfirmation
                    ? MultiplayerLocalizationKeys.LobbyActionLeaveConfirm
                    : MultiplayerLocalizationKeys.LobbyActionLeave;

        public string ReadyActionKey => _isLocalReady
            ? MultiplayerLocalizationKeys.LobbyActionUnready
            : MultiplayerLocalizationKeys.LobbyActionReady;

        public void SetModes(IEnumerable<MultiplayerModeOption> modes, string defaultModeId = null)
        {
            _modes.Clear();
            if (modes != null)
            {
                foreach (MultiplayerModeOption mode in modes)
                {
                    if (!string.IsNullOrEmpty(mode.ModeId))
                    {
                        _modes.Add(mode);
                    }
                }
            }

            if (!string.IsNullOrEmpty(defaultModeId))
            {
                _selectedModeId = defaultModeId;
            }
            else if (_modes.Count > 0 && !HasMode(_selectedModeId))
            {
                _selectedModeId = _modes[0].ModeId;
            }

            RaiseChanged();
        }

        public bool SelectMode(string modeId)
        {
            if (string.IsNullOrEmpty(modeId) || string.Equals(_selectedModeId, modeId, StringComparison.Ordinal))
            {
                return false;
            }

            if (_modes.Count > 0 && !HasMode(modeId))
            {
                return false;
            }

            _selectedModeId = modeId;
            RaiseChanged();
            return true;
        }

        public void SetCreatePassword(string value)
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_createPassword, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _createPassword = normalized;
            RaiseChanged();
        }

        public void SetJoinPassword(string value)
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_joinPassword, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _joinPassword = normalized;
            RaiseChanged();
        }

        public void SetRoomCodeInput(string value)
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_roomCodeInput, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _roomCodeInput = normalized;
            RaiseChanged();
        }

        public void SetCapabilities(bool canContinueSavedSession, bool canRematch)
        {
            if (_canContinueSavedSession == canContinueSavedSession && _canRematch == canRematch)
            {
                return;
            }

            _canContinueSavedSession = canContinueSavedSession;
            _canRematch = canRematch;
            RaiseChanged();
        }

        public void ApplySnapshot(MultiplayerSessionSnapshot snapshot)
        {
            _localUser = snapshot.LocalUser;
            _state = MultiplayerViewState.Create(snapshot, _settings);
            _isLocalReady = ResolveLocalReady(_state.Room, _localUser.Id);

            if (_state.Room == null || _state.Room.Id != _hostLeaveConfirmRoomId)
            {
                _hostLeaveConfirmRoomId = default;
            }

            RaiseChanged();

            if (_state.ErrorCode != MultiplayerErrorCode.None &&
                (_state.ErrorCode != _lastNotifiedError ||
                 !string.Equals(_state.ErrorMessageKey, _lastNotifiedErrorKey, StringComparison.Ordinal)))
            {
                _lastNotifiedError = _state.ErrorCode;
                _lastNotifiedErrorKey = _state.ErrorMessageKey;
                RaiseNotification(new MultiplayerUiNotification(
                    MultiplayerNotificationSeverity.Error,
                    _state.ErrorMessageKey,
                    _state.ErrorArguments));
            }
            else if (_state.ErrorCode == MultiplayerErrorCode.None)
            {
                _lastNotifiedError = MultiplayerErrorCode.None;
                _lastNotifiedErrorKey = string.Empty;
            }
        }

        public bool ApplyRoomListings(IReadOnlyList<RoomListing> rooms, int queryGeneration)
        {
            if (queryGeneration <= 0 || queryGeneration < _lastAppliedRoomQueryGeneration)
            {
                return false;
            }

            _lastAppliedRoomQueryGeneration = queryGeneration;
            ApplyRoomListings(rooms);
            return true;
        }

        public void ApplyRoomListings(IReadOnlyList<RoomListing> rooms)
        {
            _rooms.Clear();
            bool selectedStillPresent = false;
            if (rooms != null)
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    RoomListing listing = rooms[i];
                    _rooms.Add(listing);
                    if (listing.RoomId == _selectedRoomId)
                    {
                        selectedStillPresent = true;
                    }
                }
            }

            if (!selectedStillPresent)
            {
                _selectedRoomId = _rooms.Count > 0 ? _rooms[0].RoomId : default;
            }

            RaiseChanged();
        }

        public bool SelectRoom(RoomId roomId)
        {
            if (_selectedRoomId == roomId)
            {
                return false;
            }

            _selectedRoomId = roomId;
            RaiseChanged();
            return true;
        }

        public void SetPendingInvite(MultiplayerPendingInvite invite)
        {
            bool changed = _pendingInvite.RoomId != invite.RoomId || _pendingInvite.Sender.Id != invite.Sender.Id;
            if (!changed)
            {
                return;
            }

            _pendingInvite = invite;
            RaiseChanged();
            if (invite.IsValid)
            {
                RaiseNotification(new MultiplayerUiNotification(
                    MultiplayerNotificationSeverity.Info,
                    MultiplayerLocalizationKeys.LobbyStatusInvitePending,
                    new[] { invite.Sender.DisplayName }));
            }
        }

        public void ClearPendingInvite()
        {
            if (!_pendingInvite.IsValid)
            {
                return;
            }

            _pendingInvite = default;
            RaiseChanged();
        }

        /// <summary>
        /// Evaluates a leave/back button press with built-in two-step confirmation for a host
        /// who currently has other members inside the room.
        /// </summary>
        public LobbyLeaveDecision RequestLeaveOrBack()
        {
            if (!IsInRoom)
            {
                return LobbyLeaveDecision.CloseLobby;
            }

            if (!CanLeave)
            {
                return LobbyLeaveDecision.None;
            }

            if (IsHost && HumanMemberCount > 1 && !NeedsHostLeaveConfirmation)
            {
                _hostLeaveConfirmRoomId = _state.Room.Id;
                RaiseChanged();
                RaiseNotification(new MultiplayerUiNotification(
                    MultiplayerNotificationSeverity.Warning,
                    MultiplayerLocalizationKeys.LobbyStatusHostLeaveConfirm));
                return LobbyLeaveDecision.RequireHostConfirmation;
            }

            _hostLeaveConfirmRoomId = default;
            RaiseChanged();
            return LobbyLeaveDecision.LeaveRoom;
        }

        public void ResetHostLeaveConfirmation()
        {
            if (_hostLeaveConfirmRoomId.IsEmpty)
            {
                return;
            }

            _hostLeaveConfirmRoomId = default;
            RaiseChanged();
        }

        private bool HasMode(string modeId)
        {
            for (int i = 0; i < _modes.Count; i++)
            {
                if (string.Equals(_modes[i].ModeId, modeId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ResolveLocalReady(RoomSnapshot room, PlatformUserId localUserId)
        {
            if (room == null || localUserId.IsEmpty)
            {
                return false;
            }

            IReadOnlyList<RoomMember> members = room.Members;
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].User.Id == localUserId)
                {
                    return members[i].ConnectionPhase == MemberConnectionPhase.Ready;
                }
            }

            return false;
        }

        private void RaiseChanged() => Changed?.Invoke();
        private void RaiseNotification(MultiplayerUiNotification notification) => NotificationRaised?.Invoke(notification);
    }
}
