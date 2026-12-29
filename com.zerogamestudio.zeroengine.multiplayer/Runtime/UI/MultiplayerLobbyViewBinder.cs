#if ZE_MULTIPLAYER_HAS_UI
using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.Presence;
using ZeroEngine.UI;
using ZeroEngine.UI.Toast;

namespace ZeroEngine.Multiplayer.UI
{
    public interface IMultiplayerLobbyCommandHandler
    {
        void OnCreateRoom(string password);
        void OnContinueRoom(string password);
        void OnRefreshRooms();
        void OnJoinRoom(RoomId roomId, string password);
        void OnOpenInviteOverlay();
        void OnToggleReady(bool targetReady);
        void OnStartSession();
        void OnRequestRematch();
        void OnAcceptInvite(RoomId roomId);
        void OnDeclineInvite(RoomId roomId);
        void OnLeaveRoom();
        void OnCloseLobby();
    }

    /// <summary>
    /// Opt-in additive lobby command handler for RoomCode join, QuickJoin, host moderation,
    /// Bot seats, and seat focus inspection. Existing <see cref="IMultiplayerLobbyCommandHandler"/>
    /// implementations remain 100% source- and binary-compatible without changes.
    /// </summary>
    public interface IMultiplayerLobbyPresenceCommandHandler
    {
        void OnJoinByRoomCode(string roomCode, string password);
        void OnQuickJoin(RoomId bestRoomId, string password);
        void OnKickSeat(KickTargetDescriptor target);
        void OnAddBotSeat(string botProfileId);
        void OnRemoveBotSeat(int seatIndex, ulong expectedOccupancyGeneration);
        void OnSetFocusTarget(int targetSeatIndex);
    }

    /// <summary>
    /// Prefab-driven UGUI binder for <see cref="MultiplayerLobbyViewModel"/>.
    /// Automatically wires ZE.UI 2.10 <see cref="UIFocusScope"/>, <see cref="ScrollFocus"/>,
    /// <see cref="UITextInputGuard"/>, and <see cref="Toast"/> without procedural layout code.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MultiplayerLobbyViewBinder : MonoBehaviour
    {
        [Header("Navigation & Views")]
        [SerializeField] private GameObject browseSection;
        [SerializeField] private GameObject roomSection;
        [SerializeField] private GameObject pendingInviteSection;
        [SerializeField] private ScrollRect roomListScrollRect;
        [SerializeField] private bool publishNotificationsToToast = true;

        [Header("Labels")]
        [SerializeField] private TMP_Text titleText;
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private TMP_Text memberCountText;
        [SerializeField] private TMP_Text readyButtonLabel;
        [SerializeField] private TMP_Text leaveButtonLabel;

        [Header("Inputs")]
        [SerializeField] private TMP_InputField createPasswordInput;
        [SerializeField] private TMP_InputField joinPasswordInput;

        [Header("Actions")]
        [SerializeField] private Button createButton;
        [SerializeField] private Button continueButton;
        [SerializeField] private Button refreshButton;
        [SerializeField] private Button joinSelectedButton;
        [SerializeField] private Button inviteButton;
        [SerializeField] private Button readyButton;
        [SerializeField] private Button startButton;
        [SerializeField] private Button rematchButton;
        [SerializeField] private Button leaveOrBackButton;
        [SerializeField] private Button acceptInviteButton;
        [SerializeField] private Button declineInviteButton;

        [Header("Presence & Discovery (Optional)")]
        [SerializeField] private TMP_Text roomCodeDisplayText;
        [SerializeField] private Button copyRoomCodeButton;
        [SerializeField] private TMP_InputField roomCodeInput;
        [SerializeField] private Button joinByCodeButton;
        [SerializeField] private Button quickJoinButton;
        [SerializeField] private TMP_Text selectedRoomLatencyText;
        [SerializeField] private TMP_Dropdown emptySlotDropdown;
        [SerializeField] private GameObject localWatchingIndicator;
        [SerializeField] private GameObject remoteWatchingIndicator;

        private MultiplayerLobbyViewModel _viewModel;
        private IMultiplayerLobbyCommandHandler _commands;
        private IMultiplayerLobbyPresenceCommandHandler _presenceCommands;
        private IMultiplayerTextResolver _textResolver = DelegateMultiplayerTextResolver.Identity;
        private UIFocusScope _focusScope;
        private EventSystem _boundEventSystem;
        private bool _listenersBound;
        private bool _suppressEmptySlotDropdownCallback;

        private readonly List<string> _emptySlotBotProfiles = new List<string> { "bot_default" };
        private readonly List<EmptySlotActionEntry> _emptySlotActions = new List<EmptySlotActionEntry>(8);

        private readonly struct EmptySlotActionEntry
        {
            public readonly bool IsPlaceholder;
            public readonly bool IsInvite;
            public readonly string BotProfileId;

            public EmptySlotActionEntry(bool isPlaceholder, bool isInvite, string botProfileId)
            {
                IsPlaceholder = isPlaceholder;
                IsInvite = isInvite;
                BotProfileId = botProfileId ?? string.Empty;
            }
        }

        /// <summary>Optional test/platform clipboard hook for copying the active room code.</summary>
        public Action<string> ClipboardCopyAction { get; set; }

        public MultiplayerLobbyViewModel ViewModel => _viewModel;
        public UIFocusScope FocusScope => _focusScope;
        public IMultiplayerLobbyPresenceCommandHandler PresenceCommands => _presenceCommands;

        public void Bind(
            MultiplayerLobbyViewModel viewModel,
            IMultiplayerLobbyCommandHandler commands,
            IMultiplayerTextResolver textResolver = null,
            EventSystem eventSystem = null)
        {
            Unbind();

            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _commands = commands;
            _presenceCommands = commands as IMultiplayerLobbyPresenceCommandHandler;
            _textResolver = textResolver ?? DelegateMultiplayerTextResolver.Identity;

            EnsureFocusScope(eventSystem);
            BindControlListeners();

            _viewModel.Changed += HandleViewModelChanged;
            _viewModel.NotificationRaised += HandleNotification;
            HandleViewModelChanged();
        }

        public void BindPresenceCommands(IMultiplayerLobbyPresenceCommandHandler presenceCommands)
        {
            _presenceCommands = presenceCommands;
            HandleViewModelChanged();
        }

        public void ConfigurePresenceControls(
            TMP_Text targetRoomCodeDisplayText = null,
            Button targetCopyRoomCodeButton = null,
            TMP_InputField targetRoomCodeInput = null,
            Button targetJoinByCodeButton = null,
            Button targetQuickJoinButton = null,
            TMP_Text targetSelectedRoomLatencyText = null,
            TMP_Dropdown targetEmptySlotDropdown = null,
            GameObject targetLocalWatchingIndicator = null,
            GameObject targetRemoteWatchingIndicator = null)
        {
            bool wasBound = _listenersBound;
            if (wasBound)
            {
                UnbindControlListeners();
            }

            if (targetRoomCodeDisplayText != null) roomCodeDisplayText = targetRoomCodeDisplayText;
            if (targetCopyRoomCodeButton != null) copyRoomCodeButton = targetCopyRoomCodeButton;
            if (targetRoomCodeInput != null) roomCodeInput = targetRoomCodeInput;
            if (targetJoinByCodeButton != null) joinByCodeButton = targetJoinByCodeButton;
            if (targetQuickJoinButton != null) quickJoinButton = targetQuickJoinButton;
            if (targetSelectedRoomLatencyText != null) selectedRoomLatencyText = targetSelectedRoomLatencyText;
            if (targetEmptySlotDropdown != null) emptySlotDropdown = targetEmptySlotDropdown;
            if (targetLocalWatchingIndicator != null) localWatchingIndicator = targetLocalWatchingIndicator;
            if (targetRemoteWatchingIndicator != null) remoteWatchingIndicator = targetRemoteWatchingIndicator;

            if (wasBound)
            {
                BindControlListeners();
                HandleViewModelChanged();
            }
        }

        public void SetEmptySlotBotProfiles(IReadOnlyList<string> botProfileIds)
        {
            _emptySlotBotProfiles.Clear();
            if (botProfileIds != null)
            {
                for (int i = 0; i < botProfileIds.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(botProfileIds[i]))
                    {
                        _emptySlotBotProfiles.Add(botProfileIds[i].Trim());
                    }
                }
            }

            if (_viewModel != null)
            {
                RefreshEmptySlotDropdown();
            }
        }

        public bool RequestKickSeat(KickTargetDescriptor target)
        {
            if (_viewModel == null || !target.IsValid || !_viewModel.CanKickMember(target.TargetUserId))
            {
                return false;
            }

            _presenceCommands?.OnKickSeat(target);
            return _presenceCommands != null;
        }

        public bool RequestRemoveBotSeat(int seatIndex, ulong expectedOccupancyGeneration)
        {
            if (_viewModel == null || !_viewModel.CanRemoveBot || seatIndex < 0 || expectedOccupancyGeneration == 0ul)
            {
                return false;
            }

            _presenceCommands?.OnRemoveBotSeat(seatIndex, expectedOccupancyGeneration);
            return _presenceCommands != null;
        }

        public void RequestSetFocusTarget(int targetSeatIndex)
        {
            _presenceCommands?.OnSetFocusTarget(targetSeatIndex);
        }

        public void UpdateFocusIndicators(SeatFocusRegistry focusRegistry, int localSeatIndex, int inspectedSeatIndex)
        {
            ApplyFocusIndicators(
                focusRegistry,
                localSeatIndex,
                inspectedSeatIndex,
                localWatchingIndicator,
                remoteWatchingIndicator);
        }

        /// <summary>
        /// Distinguishes "local player is currently watching inspectedSeat" (<see cref="SeatFocusRegistry.IsWatching"/>)
        /// from "one or more peers are watching inspectedSeat" (<see cref="SeatFocusRegistry.GetWatcherCount"/>).
        /// </summary>
        public static void ApplyFocusIndicators(
            SeatFocusRegistry focusRegistry,
            int localSeatIndex,
            int inspectedSeatIndex,
            GameObject localWatchingObject,
            GameObject remoteWatchingObject)
        {
            bool localIsWatching = focusRegistry != null &&
                                   localSeatIndex >= 0 &&
                                   inspectedSeatIndex >= 0 &&
                                   focusRegistry.IsWatching(localSeatIndex, inspectedSeatIndex);
            int totalWatchers = focusRegistry != null && inspectedSeatIndex >= 0
                ? focusRegistry.GetWatcherCount(inspectedSeatIndex)
                : 0;
            int remoteWatchers = totalWatchers - (localIsWatching ? 1 : 0);
            bool anyRemoteWatching = remoteWatchers > 0;

            if (localWatchingObject != null)
            {
                localWatchingObject.SetActive(localIsWatching);
            }

            if (remoteWatchingObject != null)
            {
                remoteWatchingObject.SetActive(anyRemoteWatching);
            }
        }

        public static string FormatLatencyBadge(RoomLatencyEstimate estimate)
        {
            if (!estimate.HasValidRtt)
            {
                return "--";
            }

            if (estimate.QualityBand == LatencyQualityBand.Local)
            {
                return "Local";
            }

            return string.Format(CultureInfo.InvariantCulture, "{0} ms", estimate.RttMs.Value);
        }

        public void Unbind()
        {
            if (_viewModel != null)
            {
                _viewModel.Changed -= HandleViewModelChanged;
                _viewModel.NotificationRaised -= HandleNotification;
                _viewModel = null;
            }

            _commands = null;
            _presenceCommands = null;
            UnbindControlListeners();
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            UITextInputGuard.Release(_boundEventSystem, this);
#else
            UITextInputGuard.Release(_boundEventSystem != null ? _boundEventSystem : EventSystem.current);
#endif
            _boundEventSystem = null;
        }

        public void RevealSelectedControl(Selectable control, bool immediate = false)
        {
            if (control != null)
            {
                ScrollFocus.RevealSelection(control, transform, immediate);
            }
        }

        private void Update()
        {
            if (_viewModel != null)
            {
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
                UITextInputGuard.SyncEventSystemNavigation(_boundEventSystem, this);
#else
                UITextInputGuard.SyncEventSystemNavigation(_boundEventSystem);
#endif
            }
        }

        private void OnDestroy()
        {
            Unbind();
        }

        private void EnsureFocusScope(EventSystem eventSystem)
        {
            _boundEventSystem = eventSystem != null ? eventSystem : EventSystem.current;
            _focusScope = UIFocusScope.For(transform);
            _focusScope.Configure(_boundEventSystem, wrap: true);
            if (roomListScrollRect != null)
            {
                ScrollRect scroll = roomListScrollRect;
                _focusScope.FallbackScrollTargetResolver ??= _ => scroll;
            }
        }

        private void BindControlListeners()
        {
            if (_listenersBound)
            {
                return;
            }

            _listenersBound = true;
            if (createButton != null) createButton.onClick.AddListener(HandleCreateClicked);
            if (continueButton != null) continueButton.onClick.AddListener(HandleContinueClicked);
            if (refreshButton != null) refreshButton.onClick.AddListener(HandleRefreshClicked);
            if (joinSelectedButton != null) joinSelectedButton.onClick.AddListener(HandleJoinSelectedClicked);
            if (inviteButton != null) inviteButton.onClick.AddListener(HandleInviteClicked);
            if (readyButton != null) readyButton.onClick.AddListener(HandleReadyClicked);
            if (startButton != null) startButton.onClick.AddListener(HandleStartClicked);
            if (rematchButton != null) rematchButton.onClick.AddListener(HandleRematchClicked);
            if (leaveOrBackButton != null) leaveOrBackButton.onClick.AddListener(HandleLeaveOrBackClicked);
            if (acceptInviteButton != null) acceptInviteButton.onClick.AddListener(HandleAcceptInviteClicked);
            if (declineInviteButton != null) declineInviteButton.onClick.AddListener(HandleDeclineInviteClicked);
            if (createPasswordInput != null) createPasswordInput.onValueChanged.AddListener(HandleCreatePasswordChanged);
            if (joinPasswordInput != null) joinPasswordInput.onValueChanged.AddListener(HandleJoinPasswordChanged);
            if (copyRoomCodeButton != null) copyRoomCodeButton.onClick.AddListener(HandleCopyRoomCodeClicked);
            if (roomCodeInput != null) roomCodeInput.onValueChanged.AddListener(HandleRoomCodeInputChanged);
            if (joinByCodeButton != null) joinByCodeButton.onClick.AddListener(HandleJoinByCodeClicked);
            if (quickJoinButton != null) quickJoinButton.onClick.AddListener(HandleQuickJoinClicked);
            if (emptySlotDropdown != null) emptySlotDropdown.onValueChanged.AddListener(HandleEmptySlotDropdownChanged);
        }

        private void UnbindControlListeners()
        {
            if (!_listenersBound)
            {
                return;
            }

            _listenersBound = false;
            if (createButton != null) createButton.onClick.RemoveListener(HandleCreateClicked);
            if (continueButton != null) continueButton.onClick.RemoveListener(HandleContinueClicked);
            if (refreshButton != null) refreshButton.onClick.RemoveListener(HandleRefreshClicked);
            if (joinSelectedButton != null) joinSelectedButton.onClick.RemoveListener(HandleJoinSelectedClicked);
            if (inviteButton != null) inviteButton.onClick.RemoveListener(HandleInviteClicked);
            if (readyButton != null) readyButton.onClick.RemoveListener(HandleReadyClicked);
            if (startButton != null) startButton.onClick.RemoveListener(HandleStartClicked);
            if (rematchButton != null) rematchButton.onClick.RemoveListener(HandleRematchClicked);
            if (leaveOrBackButton != null) leaveOrBackButton.onClick.RemoveListener(HandleLeaveOrBackClicked);
            if (acceptInviteButton != null) acceptInviteButton.onClick.RemoveListener(HandleAcceptInviteClicked);
            if (declineInviteButton != null) declineInviteButton.onClick.RemoveListener(HandleDeclineInviteClicked);
            if (createPasswordInput != null) createPasswordInput.onValueChanged.RemoveListener(HandleCreatePasswordChanged);
            if (joinPasswordInput != null) joinPasswordInput.onValueChanged.RemoveListener(HandleJoinPasswordChanged);
            if (copyRoomCodeButton != null) copyRoomCodeButton.onClick.RemoveListener(HandleCopyRoomCodeClicked);
            if (roomCodeInput != null) roomCodeInput.onValueChanged.RemoveListener(HandleRoomCodeInputChanged);
            if (joinByCodeButton != null) joinByCodeButton.onClick.RemoveListener(HandleJoinByCodeClicked);
            if (quickJoinButton != null) quickJoinButton.onClick.RemoveListener(HandleQuickJoinClicked);
            if (emptySlotDropdown != null) emptySlotDropdown.onValueChanged.RemoveListener(HandleEmptySlotDropdownChanged);
        }

        private void HandleViewModelChanged()
        {
            if (_viewModel == null)
            {
                return;
            }

            if (browseSection != null) browseSection.SetActive(!_viewModel.IsInRoom);
            if (roomSection != null) roomSection.SetActive(_viewModel.IsInRoom);
            if (pendingInviteSection != null) pendingInviteSection.SetActive(_viewModel.HasPendingInvite);

            SetText(titleText, _textResolver.Resolve(_viewModel.TitleKey));
            SetText(statusText, _textResolver.Resolve(_viewModel.PrimaryStatusKey, _viewModel.PrimaryStatusArguments));
            SetText(readyButtonLabel, _textResolver.Resolve(_viewModel.ReadyActionKey));
            SetText(leaveButtonLabel, _textResolver.Resolve(_viewModel.LeaveActionKey));
            if (memberCountText != null)
            {
                memberCountText.text = _viewModel.IsInRoom
                    ? string.Format(CultureInfo.InvariantCulture, "{0}/{1}", _viewModel.MemberCount, _viewModel.MaxMembers)
                    : _viewModel.Rooms.Count.ToString(CultureInfo.InvariantCulture);
            }

            SetInteractable(createButton, _viewModel.CanCreate);
            SetInteractable(continueButton, _viewModel.CanContinue);
            SetInteractable(refreshButton, _viewModel.CanRefresh);
            SetInteractable(joinSelectedButton, _viewModel.CanJoinSelected);
            SetInteractable(inviteButton, _viewModel.CanInvite);
            SetInteractable(readyButton, _viewModel.CanReady);
            SetInteractable(startButton, _viewModel.CanStart);
            SetInteractable(rematchButton, _viewModel.CanRematch);
            SetInteractable(leaveOrBackButton, !_viewModel.IsInRoom || _viewModel.CanLeave);
            SetInteractable(acceptInviteButton, _viewModel.HasPendingInvite);
            SetInteractable(declineInviteButton, _viewModel.HasPendingInvite);

            SyncInput(createPasswordInput, _viewModel.CreatePassword);
            SyncInput(joinPasswordInput, _viewModel.JoinPassword);
            SyncInput(roomCodeInput, _viewModel.RoomCodeInput);

            if (roomCodeDisplayText != null)
            {
                roomCodeDisplayText.richText = false;
                SetText(roomCodeDisplayText, _viewModel.RoomCode);
            }

            SetInteractable(copyRoomCodeButton, !string.IsNullOrEmpty(_viewModel.RoomCode));
            SetInteractable(joinByCodeButton, _viewModel.CanJoinByCode);
            SetInteractable(quickJoinButton, _viewModel.CanQuickJoin);

            RefreshSelectedRoomLatency();
            RefreshEmptySlotDropdown();
        }

        private void HandleNotification(MultiplayerUiNotification notification)
        {
            if (!publishNotificationsToToast || string.IsNullOrEmpty(notification.MessageKey))
            {
                return;
            }

            string text = _textResolver.Resolve(notification.MessageKey, notification.Arguments);
            switch (notification.Severity)
            {
                case MultiplayerNotificationSeverity.Error:
                    Toast.Error(text);
                    break;
                case MultiplayerNotificationSeverity.Warning:
                    Toast.Warning(text);
                    break;
                default:
                    Toast.Show(text);
                    break;
            }
        }

        private void HandleCreateClicked() => _commands?.OnCreateRoom(_viewModel?.CreatePassword ?? string.Empty);
        private void HandleContinueClicked() => _commands?.OnContinueRoom(_viewModel?.CreatePassword ?? string.Empty);
        private void HandleRefreshClicked() => _commands?.OnRefreshRooms();
        private void HandleJoinSelectedClicked()
        {
            if (_viewModel != null && !_viewModel.SelectedRoomId.IsEmpty)
            {
                _commands?.OnJoinRoom(_viewModel.SelectedRoomId, _viewModel.JoinPassword);
            }
        }

        private void HandleInviteClicked() => _commands?.OnOpenInviteOverlay();
        private void HandleReadyClicked()
        {
            if (_viewModel != null)
            {
                _commands?.OnToggleReady(!_viewModel.IsLocalReady);
            }
        }

        private void HandleStartClicked() => _commands?.OnStartSession();
        private void HandleRematchClicked() => _commands?.OnRequestRematch();
        private void HandleAcceptInviteClicked()
        {
            if (_viewModel != null && _viewModel.HasPendingInvite)
            {
                _commands?.OnAcceptInvite(_viewModel.PendingInvite.RoomId);
            }
        }

        private void HandleDeclineInviteClicked()
        {
            if (_viewModel != null && _viewModel.HasPendingInvite)
            {
                _commands?.OnDeclineInvite(_viewModel.PendingInvite.RoomId);
            }
        }

        private void HandleLeaveOrBackClicked()
        {
            if (_viewModel == null)
            {
                return;
            }

            LobbyLeaveDecision decision = _viewModel.RequestLeaveOrBack();
            if (decision == LobbyLeaveDecision.LeaveRoom)
            {
                _commands?.OnLeaveRoom();
            }
            else if (decision == LobbyLeaveDecision.CloseLobby)
            {
                _commands?.OnCloseLobby();
            }
        }

        private void HandleCreatePasswordChanged(string value) => _viewModel?.SetCreatePassword(value);
        private void HandleJoinPasswordChanged(string value) => _viewModel?.SetJoinPassword(value);
        private void HandleRoomCodeInputChanged(string value) => _viewModel?.SetRoomCodeInput(value);

        private void HandleCopyRoomCodeClicked()
        {
            string code = _viewModel?.RoomCode;
            if (string.IsNullOrEmpty(code))
            {
                return;
            }

            if (ClipboardCopyAction != null)
            {
                ClipboardCopyAction(code);
            }
            else
            {
                GUIUtility.systemCopyBuffer = code;
            }
        }

        private void HandleJoinByCodeClicked()
        {
            if (_viewModel != null && _viewModel.CanJoinByCode)
            {
                _presenceCommands?.OnJoinByRoomCode(_viewModel.RoomCodeInput, _viewModel.JoinPassword);
            }
        }

        private void HandleQuickJoinClicked()
        {
            if (_viewModel == null || !_viewModel.CanQuickJoin)
            {
                return;
            }

            RoomListing? best = _viewModel.SelectedQuickJoinRoom;
            if (best.HasValue)
            {
                _presenceCommands?.OnQuickJoin(best.Value.RoomId, _viewModel.JoinPassword);
            }
        }

        private void HandleEmptySlotDropdownChanged(int selectedIndex)
        {
            if (_suppressEmptySlotDropdownCallback || emptySlotDropdown == null)
            {
                return;
            }

            try
            {
                if (selectedIndex >= 0 && selectedIndex < _emptySlotActions.Count)
                {
                    EmptySlotActionEntry action = _emptySlotActions[selectedIndex];
                    if (!action.IsPlaceholder)
                    {
                        if (action.IsInvite)
                        {
                            _commands?.OnOpenInviteOverlay();
                        }
                        else if (_viewModel != null && _viewModel.CanAddBot)
                        {
                            _presenceCommands?.OnAddBotSeat(action.BotProfileId);
                        }
                    }
                }
            }
            finally
            {
                _suppressEmptySlotDropdownCallback = true;
                int resetValue = emptySlotDropdown.placeholder != null ? -1 : 0;
                emptySlotDropdown.SetValueWithoutNotify(resetValue);
                _suppressEmptySlotDropdownCallback = false;
            }
        }

        private void RefreshSelectedRoomLatency()
        {
            if (selectedRoomLatencyText == null || _viewModel == null)
            {
                return;
            }

            RoomLatencyEstimate estimate = RoomLatencyEstimate.Unknown(_viewModel.SelectedRoomId);
            IReadOnlyList<RoomListing> rooms = _viewModel.Rooms;
            for (int i = 0; i < rooms.Count; i++)
            {
                if (rooms[i].RoomId == _viewModel.SelectedRoomId)
                {
                    estimate = rooms[i].Latency;
                    break;
                }
            }

            SetText(selectedRoomLatencyText, FormatLatencyBadge(estimate));
        }

        private void RefreshEmptySlotDropdown()
        {
            if (emptySlotDropdown == null || _viewModel == null)
            {
                return;
            }

            _emptySlotActions.Clear();
            List<TMP_Dropdown.OptionData> options = new List<TMP_Dropdown.OptionData>(5);
            bool hasPlaceholder = emptySlotDropdown.placeholder != null;
            int actionOptionCount = 0;

            if (!hasPlaceholder)
            {
                // Unity's TMP_Dropdown clamps SetValueWithoutNotify(-1) to 0 when placeholder is null;
                // prepend a no-op sentinel at index 0 so real options (1..N) always re-trigger onValueChanged.
                _emptySlotActions.Add(new EmptySlotActionEntry(isPlaceholder: true, isInvite: false, botProfileId: string.Empty));
                options.Add(new TMP_Dropdown.OptionData("+"));
            }

            if (_viewModel.CanInvite)
            {
                _emptySlotActions.Add(new EmptySlotActionEntry(isPlaceholder: false, isInvite: true, botProfileId: string.Empty));
                options.Add(new TMP_Dropdown.OptionData(_textResolver.Resolve(MultiplayerLocalizationKeys.LobbyActionInvite)));
                actionOptionCount++;
            }

            if (_viewModel.CanAddBot)
            {
                string addBotPrefix = _textResolver.Resolve(MultiplayerLocalizationKeys.LobbyActionAddBot);
                for (int i = 0; i < _emptySlotBotProfiles.Count; i++)
                {
                    string profileId = _emptySlotBotProfiles[i];
                    _emptySlotActions.Add(new EmptySlotActionEntry(isPlaceholder: false, isInvite: false, botProfileId: profileId));
                    string label = _emptySlotBotProfiles.Count == 1
                        ? addBotPrefix
                        : string.Format(CultureInfo.InvariantCulture, "{0}: {1}", addBotPrefix, profileId);
                    options.Add(new TMP_Dropdown.OptionData(label));
                    actionOptionCount++;
                }
            }

            _suppressEmptySlotDropdownCallback = true;
            try
            {
                emptySlotDropdown.ClearOptions();
                if (actionOptionCount > 0)
                {
                    emptySlotDropdown.AddOptions(options);
                }

                int resetValue = hasPlaceholder ? -1 : 0;
                emptySlotDropdown.SetValueWithoutNotify(resetValue);
                emptySlotDropdown.interactable = _viewModel.IsInRoom && _viewModel.EffectiveOpenSlots > 0 && actionOptionCount > 0;
            }
            finally
            {
                _suppressEmptySlotDropdownCallback = false;
            }
        }

        private static void SetText(TMP_Text target, string value)
        {
            if (target != null && !string.Equals(target.text, value, StringComparison.Ordinal))
            {
                target.text = value ?? string.Empty;
            }
        }

        private static void SetInteractable(Button button, bool interactable)
        {
            if (button != null)
            {
                button.interactable = interactable;
            }
        }

        private static void SyncInput(TMP_InputField input, string value)
        {
            if (input != null && !string.Equals(input.text, value, StringComparison.Ordinal))
            {
                input.SetTextWithoutNotify(value ?? string.Empty);
            }
        }
    }
}
#endif
