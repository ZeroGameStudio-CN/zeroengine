using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Console.Security;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.UI
{
    /// <summary>
    /// Standalone, masked uGUI activation dialog for offline Signed QA Tickets.
    /// Completely decoupled from NativeConsole input, output log, and command history so ticket
    /// tokens never leak into logs, output buffers, or history across PC, Steam Deck, Android, and iOS.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ConsoleTicketActivationDialog : MonoBehaviour
    {
        private GameObject root;
        private ConsoleFontResolver fontResolver;
        private Font resolvedFont;
        private Text deviceIdText;
        private Text statusText;
        private Text feedbackText;
        private InputField tokenInput;
        private Toggle rememberToggle;
        private Button copyDeviceButton;
        private Button pasteActivateButton;
        private Button activateTypedButton;
        private Button openConsoleButton;
        private Button lockButton;
        private Button clearSavedButton;
        private Button closeButton;

        private ConsoleAccessSession session;
        private Action onAuthorizedOpenRequested;
        private ConsoleEventSystemLease eventSystemLease;
        private CursorLockMode previousLock;
        private bool previousCursor;
        private GameObject previousSelection;
        private BaseInputModule borrowedInputModule;
        private BaseInput previousInputOverride;
        private ConsoleInputOverride inputOverride;
        private bool activating;

        public bool IsOpen { get; private set; }
        public Func<IDisposable> AcquireInputIsolation { get; set; }
        private IDisposable inputLease;

        public void Open(ConsoleAccessSession accessSession = null, Action onOpenConsole = null)
        {
            session = accessSession ?? ConsoleAccess.Current;
            onAuthorizedOpenRequested = onOpenConsole;
            if (IsOpen)
            {
                RefreshState();
                return;
            }

            EnsureView();
            previousLock = Cursor.lockState;
            previousCursor = Cursor.visible;
            previousSelection = EventSystem.current ? EventSystem.current.currentSelectedGameObject : null;
            inputLease = AcquireInputIsolation?.Invoke();
            eventSystemLease = ConsoleEventSystemLease.Acquire(transform);

            IsOpen = true;
            root.SetActive(true);

            if (ConsoleInputBackend.NeedsInputOverride)
            {
                borrowedInputModule = EventSystem.current ? EventSystem.current.currentInputModule : null;
                if (!borrowedInputModule && EventSystem.current) borrowedInputModule = EventSystem.current.GetComponent<BaseInputModule>();
                if (borrowedInputModule)
                {
                    if (!inputOverride) inputOverride = root.AddComponent<ConsoleInputOverride>();
                    previousInputOverride = borrowedInputModule.inputOverride;
                    borrowedInputModule.inputOverride = inputOverride;
                }
            }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (tokenInput) tokenInput.text = string.Empty;
            if (feedbackText) feedbackText.text = string.Empty;
            RefreshState();

            if (EventSystem.current)
            {
                var target = pasteActivateButton && pasteActivateButton.interactable
                    ? pasteActivateButton.gameObject
                    : closeButton ? closeButton.gameObject : null;
                if (target) EventSystem.current.SetSelectedGameObject(target);
            }
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            if (tokenInput) tokenInput.text = string.Empty;
            try
            {
                if (borrowedInputModule && borrowedInputModule.inputOverride == inputOverride)
                    borrowedInputModule.inputOverride = previousInputOverride;
                borrowedInputModule = null;
                previousInputOverride = null;
                if (root) root.SetActive(false);
            }
            finally
            {
                try { inputLease?.Dispose(); }
                finally
                {
                    inputLease = null;
                    eventSystemLease?.Dispose();
                    eventSystemLease = null;
                    if (Cursor.lockState == CursorLockMode.None && Cursor.visible)
                    {
                        Cursor.lockState = previousLock;
                        Cursor.visible = previousCursor;
                    }
                    var events = EventSystem.current;
                    if (events && (!events.currentSelectedGameObject || (root && events.currentSelectedGameObject.transform.IsChildOf(root.transform))))
                        events.SetSelectedGameObject(previousSelection && previousSelection.activeInHierarchy ? previousSelection : null);
                    previousSelection = null;
                }
            }
        }

        private void Update()
        {
            if (!IsOpen) return;
            if (ConsoleKeyboard.Pressed(KeyCode.Escape))
                Close();
        }

        private void OnDisable()
        {
            Close();
        }

        private void OnDestroy()
        {
            Close();
            if (root) Destroy(root);
            fontResolver?.Dispose();
            fontResolver = null;
            root = null;
        }

        private void RefreshState()
        {
            var activeSession = session ?? ConsoleAccess.Current;
            if (activeSession == null)
            {
                if (deviceIdText) deviceIdText.text = "Device ID: (QA access not configured in this build)";
                if (statusText) statusText.text = "Status: Locked (QA access service not configured)";
                SetActionInteractable(false, false);
                return;
            }

            string deviceId = activeSession.GetPrimaryLocalDeviceId();
            if (deviceIdText)
                deviceIdText.text = string.IsNullOrEmpty(deviceId) ? "Device ID: (unavailable)" : "Device ID: " + deviceId;

            var snap = activeSession.Current;
            string expiry = snap.IsPermanent ? "Permanent" : (snap.ExpiresAtUnixSeconds > 0
                ? DateTimeOffset.FromUnixTimeSeconds(snap.ExpiresAtUnixSeconds).UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'")
                : "-");
            string sourceLabel = snap.Source == ConsoleAccessSource.TrustedPrivateChannel
                ? (snap.IsPrivateChannelPasscodeRequired
                    ? $"Private Channel ({snap.ChannelName}, Passcode Required)"
                    : $"Private Channel ({snap.ChannelName})")
                : (!string.IsNullOrEmpty(snap.TicketId) ? $"{snap.Source} ({snap.TicketId})" : snap.Source.ToString());

            if (statusText)
            {
                statusText.text =
                    $"State: {snap.State} | Source: {sourceLabel}\n" +
                    $"Scopes: {snap.GrantedScopes} | Expiry: {expiry}\n" +
                    $"Save Isolated: {snap.IsSaveIsolated} | Tainted (No Achievements/Leaderboard): {snap.IsTainted}";
            }

            SetActionInteractable(true, snap.CanOpenConsole);
        }

        private void SetActionInteractable(bool hasSession, bool canOpenConsole)
        {
            if (copyDeviceButton) copyDeviceButton.interactable = hasSession;
            if (pasteActivateButton) pasteActivateButton.interactable = hasSession && !activating;
            if (activateTypedButton) activateTypedButton.interactable = hasSession && !activating;
            if (openConsoleButton) openConsoleButton.interactable = hasSession && canOpenConsole;
            if (lockButton) lockButton.interactable = hasSession && canOpenConsole;
            if (clearSavedButton) clearSavedButton.interactable = hasSession;
        }

        private void HandleCopyDeviceId()
        {
            var activeSession = session ?? ConsoleAccess.Current;
            if (activeSession == null) return;
            string id = activeSession.GetPrimaryLocalDeviceId();
            if (string.IsNullOrEmpty(id))
            {
                SetFeedback("Device ID is unavailable on this platform.", isError: true);
                return;
            }
            GUIUtility.systemCopyBuffer = id;
            SetFeedback("Copied Device ID to clipboard.", isError: false);
        }

        private void HandlePasteAndActivate()
        {
            string clip = GUIUtility.systemCopyBuffer;
            if (string.IsNullOrWhiteSpace(clip))
            {
                SetFeedback("Clipboard is empty.", isError: true);
                return;
            }
            ActivateTokenAsync(clip);
        }

        private void HandleActivateTyped()
        {
            string raw = tokenInput ? tokenInput.text : string.Empty;
            if (tokenInput) tokenInput.text = string.Empty;
            if (string.IsNullOrWhiteSpace(raw))
            {
                SetFeedback("Please paste or enter a signed QA ticket.", isError: true);
                return;
            }
            ActivateTokenAsync(raw);
        }

        private async void ActivateTokenAsync(string rawToken)
        {
            var activeSession = session ?? ConsoleAccess.Current;
            if (activeSession == null || activating) return;
            activating = true;
            SetActionInteractable(true, activeSession.Current.CanOpenConsole);
            try
            {
                bool persist = rememberToggle && rememberToggle.isOn;
                var result = await activeSession.ActivateAsync(rawToken, persist);
                if (tokenInput) tokenInput.text = string.Empty;
                RefreshState();
                if (result.IsSuccess)
                {
                    SetFeedback("Activated: " + result.Snapshot.TicketId + " (" + result.Snapshot.GrantedScopes + ")", isError: false);
                }
                else
                {
                    SetFeedback(result.Status + ": " + result.Diagnostic, isError: true);
                }
            }
            catch (Exception ex)
            {
                SetFeedback("Activation failed: " + ex.Message, isError: true);
            }
            finally
            {
                activating = false;
                if (this && IsOpen) RefreshState();
            }
        }

        private void HandleOpenConsole()
        {
            Close();
            onAuthorizedOpenRequested?.Invoke();
        }

        private void HandleLock()
        {
            var activeSession = session ?? ConsoleAccess.Current;
            activeSession?.Lock();
            RefreshState();
            SetFeedback("QA console access locked for this session.", isError: false);
        }

        private async void HandleClearSaved()
        {
            var activeSession = session ?? ConsoleAccess.Current;
            if (activeSession == null) return;
            bool removed = await activeSession.ClearSavedAppTicketAsync();
            RefreshState();
            SetFeedback(removed ? "Cleared saved app ticket." : "No saved app ticket found.", isError: false);
        }

        private void SetFeedback(string message, bool isError)
        {
            if (!feedbackText) return;
            feedbackText.text = message ?? string.Empty;
            feedbackText.color = isError ? new Color(1f, 0.48f, 0.48f, 1f) : new Color(0.55f, 0.95f, 0.65f, 1f);
        }

        private void EnsureView()
        {
            if (root) return;
            resolvedFont = (fontResolver ??= new ConsoleFontResolver()).Resolve(null, 15);

            root = new GameObject("ZE QA Access Dialog", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            root.transform.SetParent(transform, false);
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32761;
            var scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = 0.5f;

            // Dimmed backdrop
            var backdrop = CreateChild("Backdrop", root.transform);
            Stretch(backdrop);
            var backdropImg = backdrop.AddComponent<Image>();
            backdropImg.color = new Color(0.03f, 0.04f, 0.06f, 0.72f);

            // Centered modal card
            var card = CreateChild("Card", root.transform);
            var cardRect = card.GetComponent<RectTransform>();
            cardRect.anchorMin = cardRect.anchorMax = new Vector2(0.5f, 0.5f);
            cardRect.sizeDelta = new Vector2(640, 390);
            var cardSurface = card.AddComponent<ConsoleSurface>();
            cardSurface.color = new Color(0.10f, 0.12f, 0.16f, 0.98f);
            cardSurface.Radius = 10f;

            var layout = card.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(22, 22, 18, 18);
            layout.spacing = 10;
            layout.childControlWidth = true;
            layout.childControlHeight = false;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            CreateText("Title", card.transform, "QA Access / Signed Ticket Activation", 19, FontStyle.Bold, new Color(0.95f, 0.97f, 1f, 1f), 28);

            // Device ID row
            var devRow = CreateHorizontalRow("DeviceRow", card.transform, 32, 8);
            deviceIdText = CreateText("DeviceId", devRow.transform, "Device ID: ...", 13, FontStyle.Normal, new Color(0.76f, 0.85f, 0.95f, 1f), 30, flexibleWidth: 1f);
            copyDeviceButton = CreateButton("CopyDeviceId", devRow.transform, "Copy ID", 110, 30, new Color(0.20f, 0.30f, 0.44f, 1f), HandleCopyDeviceId);

            // Status box
            statusText = CreateText("Status", card.transform, "Status: Locked", 13, FontStyle.Normal, new Color(0.84f, 0.87f, 0.92f, 1f), 58);

            // Masked input row
            tokenInput = CreateMaskedInputField("TokenInput", card.transform, "Paste signed QA ticket (masked)...", 36);

            // Remember toggle
            rememberToggle = CreateCheckbox("RememberToggle", card.transform, "Remember ticket on this device (app storage)", true, 24);

            // Primary action buttons
            var primaryRow = CreateHorizontalRow("PrimaryActions", card.transform, 36, 10);
            pasteActivateButton = CreateButton("PasteActivate", primaryRow.transform, "Paste & Activate", 170, 34, new Color(0.18f, 0.52f, 0.34f, 1f), HandlePasteAndActivate);
            activateTypedButton = CreateButton("ActivateTyped", primaryRow.transform, "Activate Input", 145, 34, new Color(0.22f, 0.40f, 0.62f, 1f), HandleActivateTyped);
            openConsoleButton = CreateButton("OpenConsole", primaryRow.transform, "Open Console", 145, 34, new Color(0.32f, 0.46f, 0.24f, 1f), HandleOpenConsole);

            // Secondary action buttons
            var secondaryRow = CreateHorizontalRow("SecondaryActions", card.transform, 34, 10);
            lockButton = CreateButton("LockAccess", secondaryRow.transform, "Lock Session", 140, 32, new Color(0.45f, 0.28f, 0.20f, 1f), HandleLock);
            clearSavedButton = CreateButton("ClearSaved", secondaryRow.transform, "Clear Saved Ticket", 170, 32, new Color(0.35f, 0.22f, 0.24f, 1f), HandleClearSaved);
            closeButton = CreateButton("CloseDialog", secondaryRow.transform, "Close (Esc)", 130, 32, new Color(0.25f, 0.27f, 0.32f, 1f), Close);

            // Feedback text
            feedbackText = CreateText("Feedback", card.transform, "", 13, FontStyle.Normal, new Color(0.7f, 0.9f, 0.7f, 1f), 36);

            root.SetActive(false);
        }

        private static GameObject CreateChild(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        private static void Stretch(GameObject go)
        {
            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static GameObject CreateHorizontalRow(string name, Transform parent, float height, float spacing)
        {
            var row = CreateChild(name, parent);
            var le = row.AddComponent<LayoutElement>();
            le.preferredHeight = height;
            var h = row.AddComponent<HorizontalLayoutGroup>();
            h.spacing = spacing;
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = true;
            h.childControlHeight = false;
            h.childForceExpandWidth = false;
            h.childForceExpandHeight = false;
            return row;
        }

        private Text CreateText(string name, Transform parent, string content, int size, FontStyle style, Color color, float height, float flexibleWidth = -1f)
        {
            var go = CreateChild(name, parent);
            var le = go.AddComponent<LayoutElement>();
            le.preferredHeight = height;
            if (flexibleWidth > 0f) le.flexibleWidth = flexibleWidth;
            var txt = go.AddComponent<Text>();
            txt.font = resolvedFont;
            txt.fontSize = size;
            txt.fontStyle = style;
            txt.color = color;
            txt.text = content;
            txt.alignment = TextAnchor.MiddleLeft;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Truncate;
            return txt;
        }

        private Button CreateButton(string name, Transform parent, string label, float width, float height, Color bgColor, Action onClick)
        {
            var go = CreateChild(name, parent);
            var le = go.AddComponent<LayoutElement>();
            le.preferredWidth = width;
            le.preferredHeight = height;
            var bg = go.AddComponent<ConsoleSurface>();
            bg.color = bgColor;
            bg.Radius = 6f;
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            btn.onClick.AddListener(() => onClick?.Invoke());

            var txtGo = CreateChild("Label", go.transform);
            Stretch(txtGo);
            var txt = txtGo.AddComponent<Text>();
            txt.font = resolvedFont;
            txt.fontSize = 13;
            txt.fontStyle = FontStyle.Bold;
            txt.color = Color.white;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.text = label;
            return btn;
        }

        private InputField CreateMaskedInputField(string name, Transform parent, string placeholderText, float height)
        {
            var go = CreateChild(name, parent);
            var le = go.AddComponent<LayoutElement>();
            le.preferredHeight = height;
            var bg = go.AddComponent<ConsoleSurface>();
            bg.color = new Color(0.06f, 0.07f, 0.10f, 1f);
            bg.Radius = 6f;

            var input = go.AddComponent<InputField>();
            input.targetGraphic = bg;
            input.contentType = InputField.ContentType.Password;
            input.characterLimit = SignedQaTicketVerifier.MaxTokenBytes;
            input.navigation = new Navigation { mode = Navigation.Mode.Automatic };

            var textGo = CreateChild("Text", go.transform);
            var textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = new Vector2(10, 4);
            textRt.offsetMax = new Vector2(-10, -4);
            var txt = textGo.AddComponent<Text>();
            txt.font = resolvedFont;
            txt.fontSize = 14;
            txt.color = Color.white;
            txt.supportRichText = false;
            txt.alignment = TextAnchor.MiddleLeft;

            var phGo = CreateChild("Placeholder", go.transform);
            var phRt = phGo.GetComponent<RectTransform>();
            phRt.anchorMin = Vector2.zero;
            phRt.anchorMax = Vector2.one;
            phRt.offsetMin = new Vector2(10, 4);
            phRt.offsetMax = new Vector2(-10, -4);
            var ph = phGo.AddComponent<Text>();
            ph.font = resolvedFont;
            ph.fontSize = 13;
            ph.color = new Color(0.55f, 0.60f, 0.68f, 1f);
            ph.alignment = TextAnchor.MiddleLeft;
            ph.text = placeholderText;

            input.textComponent = txt;
            input.placeholder = ph;
            return input;
        }

        private Toggle CreateCheckbox(string name, Transform parent, string labelText, bool defaultValue, float height)
        {
            var row = CreateHorizontalRow(name, parent, height, 8);
            var toggle = row.AddComponent<Toggle>();
            toggle.isOn = defaultValue;
            toggle.navigation = new Navigation { mode = Navigation.Mode.Automatic };

            var box = CreateChild("Box", row.transform);
            var boxLe = box.AddComponent<LayoutElement>();
            boxLe.preferredWidth = 18;
            boxLe.preferredHeight = 18;
            var boxBg = box.AddComponent<ConsoleSurface>();
            boxBg.color = new Color(0.22f, 0.26f, 0.34f, 1f);
            boxBg.Radius = 4f;

            var check = CreateChild("Checkmark", box.transform);
            var checkRt = check.GetComponent<RectTransform>();
            checkRt.anchorMin = new Vector2(0.2f, 0.2f);
            checkRt.anchorMax = new Vector2(0.8f, 0.8f);
            checkRt.offsetMin = Vector2.zero;
            checkRt.offsetMax = Vector2.zero;
            var checkImg = check.AddComponent<Image>();
            checkImg.color = new Color(0.40f, 0.86f, 0.56f, 1f);

            toggle.targetGraphic = boxBg;
            toggle.graphic = checkImg;

            CreateText("Label", row.transform, labelText, 13, FontStyle.Normal, new Color(0.84f, 0.87f, 0.92f, 1f), height, flexibleWidth: 1f);
            return toggle;
        }
    }
}
