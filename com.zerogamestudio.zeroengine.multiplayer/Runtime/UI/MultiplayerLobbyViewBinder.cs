#if ZE_MULTIPLAYER_HAS_UI
using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Multiplayer.Presentation;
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

        private MultiplayerLobbyViewModel _viewModel;
        private IMultiplayerLobbyCommandHandler _commands;
        private IMultiplayerTextResolver _textResolver = DelegateMultiplayerTextResolver.Identity;
        private UIFocusScope _focusScope;
        private bool _listenersBound;

        public MultiplayerLobbyViewModel ViewModel => _viewModel;
        public UIFocusScope FocusScope => _focusScope;

        public void Bind(
            MultiplayerLobbyViewModel viewModel,
            IMultiplayerLobbyCommandHandler commands,
            IMultiplayerTextResolver textResolver = null,
            EventSystem eventSystem = null)
        {
            Unbind();

            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _commands = commands;
            _textResolver = textResolver ?? DelegateMultiplayerTextResolver.Identity;

            EnsureFocusScope(eventSystem);
            BindControlListeners();

            _viewModel.Changed += HandleViewModelChanged;
            _viewModel.NotificationRaised += HandleNotification;
            HandleViewModelChanged();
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
            UnbindControlListeners();
            UITextInputGuard.Release(EventSystem.current);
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
                UITextInputGuard.SyncEventSystemNavigation();
            }
        }

        private void OnDestroy()
        {
            Unbind();
        }

        private void EnsureFocusScope(EventSystem eventSystem)
        {
            _focusScope = UIFocusScope.For(transform);
            _focusScope.Configure(eventSystem != null ? eventSystem : EventSystem.current, wrap: true);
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
