#if ZE_MULTIPLAYER_HAS_UI
using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Pool;
using UnityEngine.UI;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.Presence;
using ZeroEngine.UI;
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
using ZeroEngine.UI.Danmaku;
#endif

namespace ZeroEngine.Multiplayer.UI
{
    /// <summary>
    /// Pooled per-row chat message visual keeping untrusted sender display name and message body
    /// structurally isolated on dedicated <c>richText = false</c> <see cref="TMP_Text"/> components.
    /// </summary>
    public sealed class ChatMessageRowView : MonoBehaviour
    {
        [SerializeField] private TMP_Text metaLabel;
        [SerializeField] private TMP_Text senderNameLabel;
        [SerializeField] private TMP_Text bodyLabel;

        public TMP_Text MetaLabel => metaLabel;
        public TMP_Text SenderNameLabel => senderNameLabel;
        public TMP_Text BodyLabel => bodyLabel;
        public ulong BoundMessageId { get; private set; }
        public uint BoundStateEpoch { get; private set; }
        public ChatChannelKind BoundChannel { get; private set; }

        public static ChatMessageRowView CreateDefault(Transform parent)
        {
            GameObject root = new GameObject("ChatMessageRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            root.transform.SetParent(parent, false);

            HorizontalLayoutGroup layout = root.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 6f;
            layout.childControlWidth = false;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            TextMeshProUGUI meta = CreateTextChild(root.transform, "Meta", allowRichText: false, wrap: false);
            TextMeshProUGUI sender = CreateTextChild(root.transform, "SenderName", allowRichText: false, wrap: false);
            TextMeshProUGUI body = CreateTextChild(root.transform, "Body", allowRichText: false, wrap: true);

            ChatMessageRowView view = root.AddComponent<ChatMessageRowView>();
            view.metaLabel = meta;
            view.senderNameLabel = sender;
            view.bodyLabel = body;
            return view;
        }

        public void Configure(TMP_Text meta, TMP_Text senderName, TMP_Text body)
        {
            metaLabel = meta;
            senderNameLabel = senderName;
            bodyLabel = body;
            EnforceSafeTextSettings();
        }

        public void Apply(
            in ChatEnvelope envelope,
            string resolvedBodyText,
            string metaPrefix,
            Color seatColor)
        {
            BoundMessageId = envelope.MessageId;
            BoundStateEpoch = envelope.StateEpoch;
            BoundChannel = envelope.Channel;

            EnforceSafeTextSettings();

            if (metaLabel != null)
            {
                bool hasMeta = !string.IsNullOrEmpty(metaPrefix);
                metaLabel.gameObject.SetActive(hasMeta);
                metaLabel.color = seatColor;
                metaLabel.SetText(hasMeta ? metaPrefix : string.Empty);
            }

            if (senderNameLabel != null)
            {
                bool hasSender = !envelope.IsSystemOriginated && !string.IsNullOrEmpty(envelope.SenderDisplayName);
                senderNameLabel.gameObject.SetActive(hasSender);
                senderNameLabel.color = seatColor;
                senderNameLabel.SetText(hasSender ? envelope.SenderDisplayName : string.Empty);
            }

            if (bodyLabel != null)
            {
                bodyLabel.SetText(resolvedBodyText ?? string.Empty);
            }
        }

        public void ResetForPool()
        {
            BoundMessageId = 0ul;
            BoundStateEpoch = 0u;
            BoundChannel = ChatChannelKind.All;
            EnforceSafeTextSettings();

            if (metaLabel != null) metaLabel.SetText(string.Empty);
            if (senderNameLabel != null) senderNameLabel.SetText(string.Empty);
            if (bodyLabel != null) bodyLabel.SetText(string.Empty);
            gameObject.SetActive(false);
        }

        private void EnforceSafeTextSettings()
        {
            if (senderNameLabel != null)
            {
                senderNameLabel.richText = false;
            }

            if (bodyLabel != null)
            {
                bodyLabel.richText = false;
            }
        }

        private static TextMeshProUGUI CreateTextChild(Transform parent, string name, bool allowRichText, bool wrap)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            TextMeshProUGUI tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.fontSize = 18f;
            tmp.richText = allowRichText;
            tmp.textWrappingMode = wrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
            return tmp;
        }
    }

    /// <summary>
    /// Prefab-driven UGUI binder connecting <see cref="ChatClientStore"/> to pooled per-row chat messages
    /// (<c>richText = false</c> on untrusted sender/body), per-channel scroll persistence, input history,
    /// <see cref="ICommunicationPrivilegePolicy"/> free-text gating (hiding free-text input while keeping
    /// preset quick-chat active), and (when <c>ZeroEngine.UI &gt;= 2.17.0</c>) owner-scoped
    /// <see cref="UITextInputGuard"/>, IME/mobile <see cref="TextInputSubmitGuard"/>, <see cref="DanmakuOverlay"/>,
    /// and <see cref="UnreadBadgeView"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MultiplayerChatAndDanmakuBinder : MonoBehaviour
    {
        [Header("Layout & Views")]
        [SerializeField] private GameObject chatPanelRoot;
        [SerializeField] private ScrollRect messageScrollRect;
        [SerializeField] private RectTransform messageListContent;
        [SerializeField] private ChatMessageRowView rowPrefab;
        [SerializeField] private int maxRenderedRows = 120;
        [SerializeField] private float autoScrollBottomThreshold = 0.05f;

        [Header("Input & Privilege Gating")]
        [SerializeField] private GameObject freeTextInputRoot;
        [SerializeField] private TMP_InputField inputField;
        [SerializeField] private Button sendButton;
        [SerializeField] private GameObject presetQuickBarRoot;
        [SerializeField] private GameObject freeTextRestrictedNotice;
        [SerializeField] private Button jumpToBottomButton;

        [Header("Optional Presence Targets (ZeroEngine.UI >= 2.17.0)")]
        [SerializeField] private MonoBehaviour danmakuOverlayTarget;
        [SerializeField] private MonoBehaviour unreadBadgeTarget;
        [SerializeField] private bool allowOfflineLocalFallback = true;
        [SerializeField] private bool defaultMirrorSubmittedToDanmaku = true;

        private ChatClientStore _store;
        private IMultiplayerTextResolver _textResolver = DelegateMultiplayerTextResolver.Identity;
        private ICommunicationPrivilegePolicy _privilegePolicy;
        private UserIdentityKey _localUser;
        private bool? _canSendFreeTextOverride;
        private EventSystem _boundEventSystem;
        private UIFocusScope _focusScope;

        private ObjectPool<ChatMessageRowView> _rowPool;
        private readonly List<ChatMessageRowView> _activeRows = new List<ChatMessageRowView>(64);
        private readonly List<ChatEnvelope> _scratchMessages = new List<ChatEnvelope>(64);
        private readonly Dictionary<ChatChannelKind, float> _savedScrollPositions =
            new Dictionary<ChatChannelKind, float>(6);

        private ChatChannelKind _activeChannel = ChatChannelKind.All;
        private bool _isPanelOpen;
        private bool _listenersBound;
        private bool _isBound;
        private uint _clientRequestCounter;
        private ulong _offlineMessageIdCounter;
        private string _localOfflineDisplayName = "Local";

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
        private DanmakuOverlay _danmakuOverlay;
        private UnreadBadgeView _unreadBadge;
        private readonly TextInputSubmitGuard _submitGuard = new TextInputSubmitGuard();
        private IDisposable _textInputScopeLease;
#endif

        /// <summary>Outbound send callback invoked when a chat or preset request is submitted.</summary>
        public event Action<ChatSendRequest> SendRequested;

        /// <summary>Optional preset ID -> localized text resolver for displaying PresetEmote messages.</summary>
        public Func<int, string> PresetTextResolver { get; set; }

        public ChatClientStore Store => _store;
        public UIFocusScope FocusScope => _focusScope;
        public ChatChannelKind ActiveChannel => _activeChannel;
        public bool IsPanelOpen => _isPanelOpen;
        public bool IsBound => _isBound;
        public int RenderedRowCount => _activeRows.Count;
        public bool AllowOfflineLocalFallback
        {
            get => allowOfflineLocalFallback;
            set => allowOfflineLocalFallback = value;
        }

        public bool DefaultMirrorSubmittedToDanmaku
        {
            get => defaultMirrorSubmittedToDanmaku;
            set => defaultMirrorSubmittedToDanmaku = value;
        }

        public bool CanSendFreeText
        {
            get
            {
                if (_activeChannel == ChatChannelKind.System)
                {
                    return false;
                }

                if (_canSendFreeTextOverride.HasValue)
                {
                    return _canSendFreeTextOverride.Value;
                }

                if (_privilegePolicy == null)
                {
                    return true;
                }

                return _privilegePolicy.CanSendFreeText(_localUser, _activeChannel.ToCommunicationChannelKind());
            }
        }

        public bool IsFreeTextInputVisible
        {
            get
            {
                if (freeTextInputRoot != null)
                {
                    return freeTextInputRoot.activeSelf;
                }

                return inputField != null && inputField.gameObject.activeSelf;
            }
        }

        public bool IsPresetQuickBarVisible => presetQuickBarRoot != null && presetQuickBarRoot.activeSelf;

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
        public DanmakuOverlay BoundDanmakuOverlay => _danmakuOverlay;
        public UnreadBadgeView BoundUnreadBadge => _unreadBadge;
        public TextInputSubmitGuard SubmitGuard => _submitGuard;
        public bool HasActiveTextInputScope => _textInputScopeLease != null;
#endif

        public void ConfigureControls(
            GameObject panelRoot,
            ScrollRect scrollRect,
            RectTransform listContent,
            TMP_InputField chatInputField,
            Button chatSendButton = null,
            GameObject freeTextRoot = null,
            GameObject presetBarRoot = null,
            GameObject restrictedNotice = null,
            Button jumpBottomButton = null,
            ChatMessageRowView messageRowPrefab = null)
        {
            bool wasBound = _listenersBound;
            if (wasBound)
            {
                UnbindControlListeners();
            }

            chatPanelRoot = panelRoot;
            messageScrollRect = scrollRect;
            messageListContent = listContent;
            inputField = chatInputField;
            sendButton = chatSendButton;
            freeTextInputRoot = freeTextRoot;
            presetQuickBarRoot = presetBarRoot;
            freeTextRestrictedNotice = restrictedNotice;
            jumpToBottomButton = jumpBottomButton;
            rowPrefab = messageRowPrefab;

            if (wasBound)
            {
                BindControlListeners();
                RefreshPrivilegeUi();
            }
        }

        public void Bind(
            ChatClientStore store,
            IMultiplayerTextResolver textResolver = null,
            ICommunicationPrivilegePolicy privilegePolicy = null,
            UserIdentityKey localUser = default(UserIdentityKey),
            EventSystem eventSystem = null,
            string localDisplayName = "Local")
        {
            Unbind();

            _store = store ?? throw new ArgumentNullException(nameof(store));
            _textResolver = textResolver ?? DelegateMultiplayerTextResolver.Identity;
            _privilegePolicy = privilegePolicy;
            _localUser = localUser;
            _localOfflineDisplayName = string.IsNullOrWhiteSpace(localDisplayName) ? "Local" : localDisplayName.Trim();
            _activeChannel = _store.ActiveChannel;
            _isPanelOpen = _store.IsChatPanelOpen;

            EnsureFocusScope(eventSystem);
            EnsureRowPool();
            ResolveOptionalPresenceTargets();
            BindControlListeners();

            _store.ChatMessageAdded += HandleChatMessageAdded;
            _store.DanmakuMessageAdded += HandleDanmakuMessageAdded;
            _store.UnreadCountChanged += HandleUnreadCountChanged;
            _store.ChannelCleared += HandleChannelCleared;

            _isBound = true;
            RefreshPrivilegeUi();
            RebuildActiveChannelRows(restoreScroll: false);
            SyncUnreadBadge();
        }

        public void Unbind()
        {
            if (_store != null)
            {
                _store.ChatMessageAdded -= HandleChatMessageAdded;
                _store.DanmakuMessageAdded -= HandleDanmakuMessageAdded;
                _store.UnreadCountChanged -= HandleUnreadCountChanged;
                _store.ChannelCleared -= HandleChannelCleared;
                _store = null;
            }

            _isBound = false;
            UnbindControlListeners();
            ReleaseAllRows();
            ReleaseTextInputScope();

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            _submitGuard.Reset();
            UITextInputGuard.Release(_boundEventSystem, this);
#else
            UITextInputGuard.Release(_boundEventSystem != null ? _boundEventSystem : EventSystem.current);
#endif
            _boundEventSystem = null;
        }

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
        public void BindDanmakuOverlay(DanmakuOverlay overlay)
        {
            _danmakuOverlay = overlay;
            danmakuOverlayTarget = overlay;
        }

        public void BindUnreadBadge(UnreadBadgeView badge)
        {
            _unreadBadge = badge;
            unreadBadgeTarget = badge;
            SyncUnreadBadge();
        }
#endif

        public void SetCommunicationPrivilege(ICommunicationPrivilegePolicy policy, UserIdentityKey localUser)
        {
            _privilegePolicy = policy;
            _localUser = localUser;
            RefreshPrivilegeUi();
        }

        public void SetCanSendFreeTextOverride(bool? allowed)
        {
            _canSendFreeTextOverride = allowed;
            RefreshPrivilegeUi();
        }

        public void SetPanelOpen(bool isOpen)
        {
            _isPanelOpen = isOpen;
            if (chatPanelRoot != null && !ReferenceEquals(chatPanelRoot, gameObject))
            {
                chatPanelRoot.SetActive(isOpen);
            }

            if (_store != null)
            {
                _store.SetPanelState(isOpen, _activeChannel);
            }

            if (!isOpen)
            {
                ReleaseTextInputScope();
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
                UITextInputGuard.Release(_boundEventSystem, this);
#endif
            }

            SyncUnreadBadge();
        }

        public void SwitchChannel(ChatChannelKind channel)
        {
            if (messageScrollRect != null)
            {
                _savedScrollPositions[_activeChannel] = messageScrollRect.verticalNormalizedPosition;
            }

            _activeChannel = channel;
            if (_store != null)
            {
                _store.SetPanelState(_isPanelOpen, _activeChannel);
            }

            RefreshPrivilegeUi();
            RebuildActiveChannelRows(restoreScroll: true);
            SyncUnreadBadge();
        }

        public void JumpToBottom()
        {
            if (messageScrollRect != null)
            {
                messageScrollRect.verticalNormalizedPosition = 0f;
            }

            _savedScrollPositions[_activeChannel] = 0f;
        }

        public bool NavigateHistoryUp()
        {
            if (_store == null || inputField == null)
            {
                return false;
            }

            if (!_store.TryNavigateInputHistoryUp(out string entry))
            {
                return false;
            }

            ApplyHistoryEntryToInputField(entry);
            return true;
        }

        public bool NavigateHistoryDown()
        {
            if (_store == null || inputField == null)
            {
                return false;
            }

            if (!_store.TryNavigateInputHistoryDown(out string entry))
            {
                return false;
            }

            ApplyHistoryEntryToInputField(entry);
            return true;
        }

        /// <summary>
        /// Submits free-text chat if and only if <see cref="CanSendFreeText"/> is true and text is non-empty.
        /// Returns <c>false</c> when blocked by communication privilege policy.
        /// </summary>
        public bool SubmitFreeText(string rawText, bool? mirrorToDanmaku = null)
        {
            if (!CanSendFreeText || string.IsNullOrWhiteSpace(rawText))
            {
                return false;
            }

            string trimmed = rawText.Trim();
            if (trimmed.Length == 0)
            {
                return false;
            }

            ChatChannelKind sendChannel = ResolveOutboundChannel();
            bool shouldMirror = mirrorToDanmaku ?? defaultMirrorSubmittedToDanmaku;
            ChatDeliveryFlags flags = shouldMirror ? ChatDeliveryFlags.MirrorToDanmaku : ChatDeliveryFlags.None;

            _clientRequestCounter++;
            ChatSendRequest request = new ChatSendRequest(
                sendChannel,
                ChatMessageKind.FreeText,
                trimmed,
                args: null,
                presetId: 0,
                deliveryFlags: flags,
                targetSeatIndex: -1,
                clientRequestId: _clientRequestCounter);

            _store?.RecordSentInput(trimmed);
            DispatchOrFallbackSend(request);

            if (inputField != null)
            {
                inputField.SetTextWithoutNotify(string.Empty);
                inputField.selectionStringAnchorPosition = 0;
                inputField.selectionStringFocusPosition = 0;
            }

            return true;
        }

        /// <summary>
        /// Submits a preset quick-chat / emote message. Remains available even when free-text input is hidden
        /// by console TRC/Lotcheck or parental-control policies.
        /// </summary>
        public bool SubmitPreset(int presetId, string fallbackLabel = "", bool? mirrorToDanmaku = null)
        {
            ChatChannelKind sendChannel = ResolveOutboundChannel();
            if (_privilegePolicy != null)
            {
                CommunicationEvaluation eval = _privilegePolicy.EvaluateSend(
                    _localUser,
                    sendChannel.ToCommunicationChannelKind(),
                    CommunicationMessageKind.PresetPhrase);
                if (!eval.IsAllowed)
                {
                    return false;
                }
            }

            bool shouldMirror = mirrorToDanmaku ?? defaultMirrorSubmittedToDanmaku;
            ChatDeliveryFlags flags = shouldMirror ? ChatDeliveryFlags.MirrorToDanmaku : ChatDeliveryFlags.None;
            _clientRequestCounter++;
            ChatSendRequest request = new ChatSendRequest(
                sendChannel,
                ChatMessageKind.PresetEmote,
                fallbackLabel ?? string.Empty,
                args: null,
                presetId: presetId,
                deliveryFlags: flags,
                targetSeatIndex: -1,
                clientRequestId: _clientRequestCounter);

            DispatchOrFallbackSend(request);
            return true;
        }

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
        /// <summary>Deterministic EditMode/PlayMode hook for feeding IME composition changes.</summary>
        public void ObserveImeComposition(string compositionString, int frameCount)
        {
            _submitGuard.ObserveComposition(compositionString, frameCount);
        }

        /// <summary>
        /// Deterministic submit entry point enforcing IME commit-frame suppression and mobile Done/Canceled/LostFocus
        /// deduplication before invoking <see cref="SubmitFreeText"/>.
        /// </summary>
        public bool TrySubmitFromInput(
            string text,
            TextInputEndReason reason,
            int frameCount,
            double monotonicSeconds,
            string currentComposition = null)
        {
            if (!_submitGuard.TryConsumeSubmit(reason, frameCount, monotonicSeconds, currentComposition))
            {
                return false;
            }

            return SubmitFreeText(text);
        }

        /// <summary>Explicitly acquires this binder's owner-scoped text-input navigation lock (e.g. when chat input gains focus).</summary>
        public void AcquireTextInputFocusLock()
        {
            ReleaseTextInputScope();
            EventSystem es = _boundEventSystem != null ? _boundEventSystem : EventSystem.current;
            _textInputScopeLease = UITextInputGuard.AcquireTextInputScope(es, this);
        }
#endif

        public bool TryGetRenderedRow(int index, out ChatMessageRowView row)
        {
            if (index >= 0 && index < _activeRows.Count)
            {
                row = _activeRows[index];
                return row != null;
            }

            row = null;
            return false;
        }

        public float GetSavedScrollPosition(ChatChannelKind channel)
        {
            return _savedScrollPositions.TryGetValue(channel, out float value) ? value : 0f;
        }

        public void RefreshPrivilegeUi()
        {
            bool allowFreeText = CanSendFreeText;

            if (freeTextInputRoot != null)
            {
                freeTextInputRoot.SetActive(allowFreeText);
            }
            else
            {
                if (inputField != null) inputField.gameObject.SetActive(allowFreeText);
                if (sendButton != null) sendButton.gameObject.SetActive(allowFreeText);
            }

            if (inputField != null)
            {
                inputField.interactable = allowFreeText;
            }

            if (sendButton != null)
            {
                sendButton.interactable = allowFreeText;
            }

            if (freeTextRestrictedNotice != null)
            {
                freeTextRestrictedNotice.SetActive(!allowFreeText);
            }

            if (presetQuickBarRoot != null)
            {
                presetQuickBarRoot.SetActive(true);
            }

            if (!allowFreeText)
            {
                ReleaseTextInputScope();
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
                UITextInputGuard.Release(_boundEventSystem, this);
#else
                UITextInputGuard.Release(_boundEventSystem != null ? _boundEventSystem : EventSystem.current);
#endif
            }
        }

        private void Update()
        {
            if (!_isBound)
            {
                return;
            }

#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            _submitGuard.ObserveComposition(_boundEventSystem);
            if (_textInputScopeLease == null)
            {
                if (_isPanelOpen && CanSendFreeText)
                {
                    UITextInputGuard.SyncEventSystemNavigation(_boundEventSystem, this);
                }
                else
                {
                    UITextInputGuard.Release(_boundEventSystem, this);
                }
            }
#else
            if (_isPanelOpen && CanSendFreeText)
            {
                UITextInputGuard.SyncEventSystemNavigation(_boundEventSystem);
            }
#endif
        }

        private void OnDisable()
        {
            ReleaseTextInputScope();
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            UITextInputGuard.Release(_boundEventSystem, this);
#else
            UITextInputGuard.Release(_boundEventSystem != null ? _boundEventSystem : EventSystem.current);
#endif
        }

        private void OnDestroy()
        {
            Unbind();
            _rowPool?.Clear();
            _rowPool = null;
        }

        private void EnsureFocusScope(EventSystem eventSystem)
        {
            _boundEventSystem = eventSystem != null ? eventSystem : EventSystem.current;
            _focusScope = UIFocusScope.For(transform);
            _focusScope.Configure(_boundEventSystem, wrap: true);
            if (messageScrollRect != null)
            {
                ScrollRect scroll = messageScrollRect;
                _focusScope.FallbackScrollTargetResolver ??= _ => scroll;
            }
        }

        private void ResolveOptionalPresenceTargets()
        {
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            if (_danmakuOverlay == null && danmakuOverlayTarget != null)
            {
                _danmakuOverlay = danmakuOverlayTarget as DanmakuOverlay;
            }

            if (_unreadBadge == null && unreadBadgeTarget != null)
            {
                _unreadBadge = unreadBadgeTarget as UnreadBadgeView;
            }
#endif
        }

        private void BindControlListeners()
        {
            if (_listenersBound)
            {
                return;
            }

            _listenersBound = true;
            if (sendButton != null) sendButton.onClick.AddListener(HandleSendButtonClicked);
            if (jumpToBottomButton != null) jumpToBottomButton.onClick.AddListener(JumpToBottom);
            if (inputField != null)
            {
                inputField.onSelect.AddListener(HandleInputSelected);
                inputField.onDeselect.AddListener(HandleInputDeselected);
                inputField.onSubmit.AddListener(HandleInputSubmitted);
                inputField.onEndEdit.AddListener(HandleInputEndEdit);
            }
        }

        private void UnbindControlListeners()
        {
            if (!_listenersBound)
            {
                return;
            }

            _listenersBound = false;
            if (sendButton != null) sendButton.onClick.RemoveListener(HandleSendButtonClicked);
            if (jumpToBottomButton != null) jumpToBottomButton.onClick.RemoveListener(JumpToBottom);
            if (inputField != null)
            {
                inputField.onSelect.RemoveListener(HandleInputSelected);
                inputField.onDeselect.RemoveListener(HandleInputDeselected);
                inputField.onSubmit.RemoveListener(HandleInputSubmitted);
                inputField.onEndEdit.RemoveListener(HandleInputEndEdit);
            }
        }

        private void HandleSendButtonClicked()
        {
            if (inputField != null)
            {
                SubmitFreeText(inputField.text);
            }
        }

        private void HandleInputSelected(string _)
        {
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            _submitGuard.BeginEditSession();
            AcquireTextInputFocusLock();
#endif
        }

        private void HandleInputDeselected(string _)
        {
            ReleaseTextInputScope();
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            UITextInputGuard.Release(_boundEventSystem, this);
#endif
        }

        private void HandleInputSubmitted(string value)
        {
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            if (!_submitGuard.TryConsumeSubmit(TextInputEndReason.SubmitKey, _boundEventSystem))
            {
                return;
            }
#endif
            SubmitFreeText(value);
        }

        private void HandleInputEndEdit(string value)
        {
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            if (inputField != null && inputField.touchScreenKeyboard != null)
            {
                TextInputEndReason reason =
                    TextInputSubmitGuard.FromTouchScreenKeyboardStatus(inputField.touchScreenKeyboard.status);
                if (_submitGuard.TryConsumeSubmit(reason, _boundEventSystem))
                {
                    SubmitFreeText(value);
                }
            }
#endif
        }

        private void HandleChatMessageAdded(ChatEnvelope envelope)
        {
            if (_activeChannel != ChatChannelKind.All && envelope.Channel != _activeChannel)
            {
                return;
            }

            bool wasAtBottom = messageScrollRect == null ||
                               messageScrollRect.verticalNormalizedPosition <= autoScrollBottomThreshold;

            AppendRow(in envelope);

            if (wasAtBottom && messageScrollRect != null)
            {
                messageScrollRect.verticalNormalizedPosition = 0f;
            }
        }

        private void HandleDanmakuMessageAdded(ChatEnvelope envelope)
        {
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            if (_danmakuOverlay == null)
            {
                return;
            }

            string body = ResolveMessageBody(in envelope);
            if (string.IsNullOrEmpty(body))
            {
                return;
            }

            SeatVisualStyle style = SeatVisualPalette.GetStyle(envelope.SenderSeatIndex);
            Color seatColor = new Color(
                style.PrimaryColor.FloatR,
                style.PrimaryColor.FloatG,
                style.PrimaryColor.FloatB,
                style.PrimaryColor.FloatA);
            string senderPrefix = envelope.IsSystemOriginated
                ? string.Empty
                : (!string.IsNullOrEmpty(envelope.SenderDisplayName)
                    ? envelope.SenderDisplayName + ": "
                    : style.ShortBadge + ": ");

            DanmakuTrackMode mode = envelope.IsSystemOriginated
                ? DanmakuTrackMode.TopFixed
                : DanmakuTrackMode.ScrollRightToLeft;

            DanmakuMessage message = new DanmakuMessage(
                body,
                Color.white,
                mode,
                fontSizeOverride: 0f,
                allowRichText: false,
                durationOverrideSeconds: 0f,
                senderPrefix: senderPrefix,
                senderPrefixColor: seatColor);

            _danmakuOverlay.Enqueue(in message);
#endif
        }

        private void HandleUnreadCountChanged(ChatChannelKind _, int __)
        {
            SyncUnreadBadge();
        }

        private void HandleChannelCleared(ChatChannelKind clearedChannel)
        {
            if (clearedChannel == ChatChannelKind.All ||
                clearedChannel == _activeChannel ||
                _activeChannel == ChatChannelKind.All)
            {
                RebuildActiveChannelRows(restoreScroll: false);
                SyncUnreadBadge();
            }
        }

        private void SyncUnreadBadge()
        {
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            if (_unreadBadge == null)
            {
                return;
            }

            _unreadBadge.SetSuppressed(_isPanelOpen);
            _unreadBadge.SetCount(_store != null ? _store.TotalUnreadCount : 0);
#endif
        }

        private void DispatchOrFallbackSend(ChatSendRequest request)
        {
            Action<ChatSendRequest> handler = SendRequested;
            if (handler != null)
            {
                handler(request);
                return;
            }

            if (!allowOfflineLocalFallback || _store == null)
            {
                return;
            }

            string content = request.ContentOrKey;
            if (request.MessageKind == ChatMessageKind.FreeText)
            {
                content = ChatTextSanitizer.SanitizeBody(content, _store.Policy);
                if (string.IsNullOrEmpty(content))
                {
                    return;
                }
            }

            string displayName = ChatTextSanitizer.SanitizeDisplayName(_localOfflineDisplayName, _store.Policy);
            _offlineMessageIdCounter++;
            int seatIndex = _store.LocalSeatIndex >= 0 ? _store.LocalSeatIndex : 0;
            ChatEnvelope localEnvelope = new ChatEnvelope(
                _offlineMessageIdCounter,
                stateEpoch: 1u,
                senderSeatIndex: seatIndex,
                senderDisplayName: displayName,
                channel: request.Channel,
                messageKind: request.MessageKind,
                contentOrKey: content,
                args: request.Args,
                presetId: request.PresetId,
                deliveryFlags: request.DeliveryFlags,
                serverUnixMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                targetSeatIndex: request.TargetSeatIndex);

            _store.TryIngest(in localEnvelope, out _, out _);
        }

        private void RebuildActiveChannelRows(bool restoreScroll)
        {
            ReleaseAllRows();
            if (_store == null || messageListContent == null)
            {
                return;
            }

            _scratchMessages.Clear();
            _store.GetChannelMessages(_activeChannel, _scratchMessages);

            int maxRows = Mathf.Max(1, maxRenderedRows);
            int startIndex = _scratchMessages.Count > maxRows ? _scratchMessages.Count - maxRows : 0;
            for (int i = startIndex; i < _scratchMessages.Count; i++)
            {
                ChatEnvelope env = _scratchMessages[i];
                AppendRow(in env);
            }

            if (messageScrollRect != null)
            {
                if (restoreScroll && _savedScrollPositions.TryGetValue(_activeChannel, out float saved))
                {
                    messageScrollRect.verticalNormalizedPosition = Mathf.Clamp01(saved);
                }
                else
                {
                    messageScrollRect.verticalNormalizedPosition = 0f;
                }
            }
        }

        private void AppendRow(in ChatEnvelope envelope)
        {
            if (messageListContent == null)
            {
                return;
            }

            EnsureRowPool();
            int maxRows = Mathf.Max(1, maxRenderedRows);
            while (_activeRows.Count >= maxRows)
            {
                ChatMessageRowView oldest = _activeRows[0];
                _activeRows.RemoveAt(0);
                if (oldest != null)
                {
                    _rowPool.Release(oldest);
                }
            }

            ChatMessageRowView row = _rowPool.Get();
            row.transform.SetParent(messageListContent, false);
            row.transform.SetAsLastSibling();
            row.gameObject.SetActive(true);

            SeatVisualStyle style = SeatVisualPalette.GetStyle(envelope.SenderSeatIndex);
            Color seatColor = envelope.IsSystemOriginated
                ? new Color(0.85f, 0.85f, 0.90f, 1f)
                : new Color(style.PrimaryColor.FloatR, style.PrimaryColor.FloatG, style.PrimaryColor.FloatB, style.PrimaryColor.FloatA);
            string metaPrefix = envelope.IsSystemOriginated
                ? "[SYS]"
                : string.Format(CultureInfo.InvariantCulture, "[{0}]", style.ShortBadge);
            string resolvedBody = ResolveMessageBody(in envelope);

            row.Apply(in envelope, resolvedBody, metaPrefix, seatColor);
            _activeRows.Add(row);
        }

        private string ResolveMessageBody(in ChatEnvelope envelope)
        {
            switch (envelope.MessageKind)
            {
                case ChatMessageKind.LocalizedKey:
                case ChatMessageKind.CommandFeedback:
                    return _textResolver != null
                        ? _textResolver.Resolve(envelope.ContentOrKey, envelope.Args)
                        : envelope.ContentOrKey;

                case ChatMessageKind.PresetEmote:
                    if (PresetTextResolver != null)
                    {
                        string resolved = PresetTextResolver(envelope.PresetId);
                        if (!string.IsNullOrEmpty(resolved))
                        {
                            return resolved;
                        }
                    }

                    if (!string.IsNullOrEmpty(envelope.ContentOrKey))
                    {
                        return _textResolver != null
                            ? _textResolver.Resolve(envelope.ContentOrKey, envelope.Args)
                            : envelope.ContentOrKey;
                    }

                    return string.Format(CultureInfo.InvariantCulture, "#{0}", envelope.PresetId);

                default:
                    return envelope.ContentOrKey;
            }
        }

        private ChatChannelKind ResolveOutboundChannel()
        {
            return _activeChannel == ChatChannelKind.All || _activeChannel == ChatChannelKind.System
                ? ChatChannelKind.Room
                : _activeChannel;
        }

        private void ApplyHistoryEntryToInputField(string entry)
        {
            string safe = entry ?? string.Empty;
            inputField.SetTextWithoutNotify(safe);
            int end = safe.Length;
            inputField.selectionStringAnchorPosition = end;
            inputField.selectionStringFocusPosition = end;
        }

        private void ReleaseTextInputScope()
        {
#if ZE_MULTIPLAYER_HAS_UI_PRESENCE
            if (_textInputScopeLease != null)
            {
                _textInputScopeLease.Dispose();
                _textInputScopeLease = null;
            }
#endif
        }

        private void EnsureRowPool()
        {
            if (_rowPool != null)
            {
                return;
            }

            _rowPool = new ObjectPool<ChatMessageRowView>(
                createFunc: CreateRow,
                actionOnGet: null,
                actionOnRelease: OnReleaseRow,
                actionOnDestroy: OnDestroyRow,
                collectionCheck: false,
                defaultCapacity: 16,
                maxSize: Mathf.Max(16, maxRenderedRows));
        }

        private ChatMessageRowView CreateRow()
        {
            Transform parent = messageListContent != null ? messageListContent : transform;
            ChatMessageRowView instance = rowPrefab != null
                ? Instantiate(rowPrefab, parent, false)
                : ChatMessageRowView.CreateDefault(parent);
            instance.ResetForPool();
            return instance;
        }

        private static void OnReleaseRow(ChatMessageRowView row)
        {
            row?.ResetForPool();
        }

        private static void OnDestroyRow(ChatMessageRowView row)
        {
            if (row == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(row.gameObject);
            }
            else
            {
                DestroyImmediate(row.gameObject);
            }
        }

        private void ReleaseAllRows()
        {
            if (_activeRows.Count == 0)
            {
                return;
            }

            for (int i = 0; i < _activeRows.Count; i++)
            {
                ChatMessageRowView row = _activeRows[i];
                if (row != null && _rowPool != null)
                {
                    _rowPool.Release(row);
                }
            }

            _activeRows.Clear();
        }
    }
}
#endif
