using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.UI
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ConsoleHost))]
    public sealed partial class NativeConsole : MonoBehaviour, IConsoleFrontend
    {
        [SerializeField] private ConsoleHost host;
        [SerializeField] private Font font;
        [SerializeField] private bool releaseViewOnClose;
        [SerializeField, Range(12, 28)] private int fontSize = 16;
        [SerializeField, Tooltip("Preferred panel size in Canvas reference units; fitted to the available screen and keyboard area.")]
        private Vector2 preferredSize = new Vector2(ConsolePreferencesData.DefaultPanelWidth, ConsolePreferencesData.DefaultPanelHeight);
        private GameObject view;
        private ConsoleFontResolver fonts;
        private Font viewFont;
        private UnityEngine.UI.InputField input;
        private UnityEngine.UI.ScrollRect scroll;
        private List<UnityEngine.UI.Text> outputRows;
        private List<ConsoleOutputRowInteractable> outputRowInteractables;
        private ConsoleOutput[] visibleOutput = Array.Empty<ConsoleOutput>();
        private int visibleOutputCount;
        private List<UnityEngine.UI.Button> completionRows;
        private RectTransform outputContent, completions;
        private CancellationTokenSource completionCancellation;
        private Task<ConsoleCompletions> pendingCompletion;
        private Task<ConsoleResult> pendingExecution;
        private ConsoleCompletions currentCompletions;
        private string completionInput;
        private int selectedCompletion, completionOffset, completionCaret;
        private bool completionDirty;
        private int observedCaret = -1;
        private float completionAt;
        private long renderedRevision = -1;
        private long completionRevision = -1;
        private bool wasRunning;
        private ConsoleInteraction interaction;
        private ConsolePrompt shownPrompt;
        private int historyIndex = -1;
        private string draftInput = string.Empty;
        private string retainedInput = string.Empty;
        private int retainedCaret = -1;
        private int restoreCaret = -1;
        private int reopenCaret = -1;
        private Vector2 retainedOutputPosition;
        private IDisposable inputLease;
        private ConsoleEventSystemLease eventSystemLease;
        private CursorLockMode previousLock;
        private bool previousCursor;
        private GameObject previousSelection;
        private BaseInputModule borrowedInputModule;
        private BaseInput previousInputOverride;
        private ConsoleInputOverride inputOverride;
        private IConsolePreferencesStore preferencesStore;
        private bool preferencesLoaded;
        private bool historySeededForSession;
        private ConsoleSession seededSession;
        private bool userModifiedPins;
        private readonly List<string> pinnedCommands = new List<string>();
        private readonly List<string> defaultPinnedCommands = new List<string>();
        private ConsoleOutputLevelFilter outputLevelFilter = ConsoleOutputLevelFilter.All;
        private bool hasCustomPosition;
        private Vector2 customPosition = new Vector2(16f, 16f);
        private bool isMaximized;
        private bool completionNavigated;
        private int totalWarningCount;
        private int totalErrorCount;
        private KeyCode alternateToggleKey = KeyCode.None;
        private bool threeFingerTapEnabled = true;
        private bool threeFingerLatch;
        private float toastHideAt;
        public bool IsOpen { get; private set; }
        public string BackendId => "native";
        public bool KeyboardShortcutEnabled { get; set; } = true;
        public KeyCode AlternateToggleKey { get => alternateToggleKey; set => alternateToggleKey = value; }
        public bool ThreeFingerTapEnabled { get => threeFingerTapEnabled; set => threeFingerTapEnabled = value; }
        public ConsoleHost Host => host;
        public UnityEngine.UI.InputField InputField => input;
        public bool TouchLayoutPreview { get; set; }
        public bool ReleaseViewOnClose { get => releaseViewOnClose; set => releaseViewOnClose = value; }
        public Vector2 PreferredSize
        {
            get => preferredSize;
            set => preferredSize = ClampPreferredSize(value);
        }
        public Vector2 PanelPosition => panel ? panel.anchoredPosition : (hasCustomPosition ? customPosition : new Vector2(16f, 16f));
        public bool IsMaximized => isMaximized;
        public ConsoleOutputLevelFilter OutputLevelFilter
        {
            get => outputLevelFilter;
            set => SetOutputLevelFilter(value);
        }
        public IReadOnlyList<string> PinnedCommands => pinnedCommands;
        public Func<IDisposable> AcquireInputIsolation { get; set; }
        public Func<Font> FontProvider { get; set; }
        public event Action<bool> OpenChanged;

        public void ConfigureFont(Font value)
        {
            font = value;
            if (view) RefreshFont();
        }

        private void RefreshFont()
        {
            var resolved = (fonts ??= new ConsoleFontResolver()).Resolve(font, fontSize);
            if (viewFont == resolved) return;
            viewFont = resolved;
            if (view)
                foreach (var label in view.GetComponentsInChildren<UnityEngine.UI.Text>(true)) label.font = resolved;
        }

        private void OnValidate() => preferredSize = ClampPreferredSize(preferredSize);
        private void Reset() => releaseViewOnClose = true;

        private static Vector2 ClampPreferredSize(Vector2 value) => new Vector2(
            float.IsNaN(value.x) || float.IsInfinity(value.x) ? ConsolePreferencesData.DefaultPanelWidth : Mathf.Max(320, value.x),
            float.IsNaN(value.y) || float.IsInfinity(value.y) ? ConsolePreferencesData.DefaultPanelHeight : Mathf.Max(240, value.y));

        public bool TryInitialize(ConsoleHost owner, out string reason)
        {
            if (owner) host = owner;
            if (!host) host = GetComponent<ConsoleHost>();
            if (host) host.Initialize();
            reason = host && host.Session != null ? string.Empty : "Native Console host is disabled.";
            return string.IsNullOrEmpty(reason);
        }

        public void EnablePersistence(string profileKey = "default", IConsolePreferencesStore store = null)
        {
            preferencesStore = store ?? new UnityConsolePreferencesStore(profileKey);
            preferencesLoaded = false;
            historySeededForSession = false;
            seededSession = null;
            LoadPreferencesIfNeeded();
            if (view)
            {
                ApplyFontSizeToView();
                RefreshMaximizeButton();
                RefreshPinnedBar();
                RefreshFilterButton();
                UpdateViewLayout(true);
                renderedRevision = -1;
            }
        }

        public void SetDefaultPinnedCommands(IEnumerable<string> commands)
        {
            defaultPinnedCommands.Clear();
            if (commands != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string raw in commands)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string trimmed = raw.Trim();
                    if (trimmed.Length > ConsoleLexer.MaximumLineLength) continue;
                    if (seen.Add(trimmed) && defaultPinnedCommands.Count < ConsolePreferencesData.MaxPinnedCommands)
                        defaultPinnedCommands.Add(trimmed);
                }
            }
            if (!userModifiedPins && pinnedCommands.Count == 0 && defaultPinnedCommands.Count > 0)
            {
                pinnedCommands.AddRange(defaultPinnedCommands);
                if (view)
                {
                    RefreshPinnedBar();
                    RefreshPinButton();
                }
            }
        }

        public bool PinCommand(string commandLine)
        {
            string normalized = NormalizePinEntry(commandLine);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (FindPinnedIndex(normalized) >= 0) return false;
            if (pinnedCommands.Count >= ConsolePreferencesData.MaxPinnedCommands)
                pinnedCommands.RemoveAt(0);
            pinnedCommands.Add(normalized);
            userModifiedPins = true;
            SavePreferences();
            if (view)
            {
                RefreshPinnedBar();
                RefreshPinButton();
                ShowToast("已收藏快捷命令");
            }
            return true;
        }

        public bool UnpinCommand(string commandLine)
        {
            string normalized = NormalizePinEntry(commandLine);
            if (string.IsNullOrEmpty(normalized)) return false;
            int index = FindPinnedIndex(normalized);
            if (index < 0) return false;
            pinnedCommands.RemoveAt(index);
            userModifiedPins = true;
            SavePreferences();
            if (view)
            {
                RefreshPinnedBar();
                RefreshPinButton();
                ShowToast("已取消收藏");
            }
            return true;
        }

        public bool TogglePinCommand(string commandLine)
        {
            string normalized = NormalizePinEntry(commandLine);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (FindPinnedIndex(normalized) >= 0)
            {
                UnpinCommand(normalized);
                return false;
            }
            return PinCommand(normalized);
        }

        public void SetOutputLevelFilter(ConsoleOutputLevelFilter filter)
        {
            if (outputLevelFilter == filter) return;
            outputLevelFilter = filter;
            SavePreferences();
            if (view)
            {
                RefreshFilterButton();
                UpdateCopyHintMessage();
                renderedRevision = -1;
            }
        }

        public void SetPanelPosition(Vector2 anchoredPosition)
        {
            if (float.IsNaN(anchoredPosition.x) || float.IsInfinity(anchoredPosition.x) ||
                float.IsNaN(anchoredPosition.y) || float.IsInfinity(anchoredPosition.y))
                return;
            isMaximized = false;
            hasCustomPosition = true;
            customPosition = anchoredPosition;
            if (view)
            {
                RefreshMaximizeButton();
                UpdateViewLayout(true);
            }
            SavePreferences();
        }

        public void ResizePanel(Vector2 newSize)
        {
            isMaximized = false;
            preferredSize = ClampPreferredSize(newSize);
            if (view)
            {
                RefreshMaximizeButton();
                UpdateViewLayout(true);
            }
            SavePreferences();
        }

        public void SetMaximized(bool maximized)
        {
            if (isMaximized == maximized) return;
            isMaximized = maximized;
            if (view)
            {
                RefreshMaximizeButton();
                UpdateViewLayout(true);
                ShowToast(isMaximized ? "已最大化窗口" : "已还原窗口大小");
            }
            SavePreferences();
        }

        public void ToggleMaximized() => SetMaximized(!isMaximized);

        public void ResetPanelLayout()
        {
            isMaximized = false;
            hasCustomPosition = false;
            customPosition = new Vector2(16f, 16f);
            preferredSize = new Vector2(ConsolePreferencesData.DefaultPanelWidth, ConsolePreferencesData.DefaultPanelHeight);
            if (view)
            {
                RefreshMaximizeButton();
                UpdateViewLayout(true);
                ShowToast("已重置窗口布局");
            }
            SavePreferences();
        }

        public bool DismissOrClose()
        {
            if (!IsOpen) return false;
            if (completions && completions.gameObject.activeSelf && shownPrompt == null)
            {
                CancelCompletion(false);
                return false;
            }
            if (searchVisible)
            {
                ToggleLogSearch();
                return false;
            }
            Close();
            return true;
        }

        public void ClickOutputRow(int visibleIndex, bool doubleClick = false)
        {
            if (visibleIndex < 0 || visibleIndex >= visibleOutputCount || visibleIndex >= visibleOutput.Length)
                return;
            string message = visibleOutput[visibleIndex].Message ?? string.Empty;
            if (message.StartsWith("> ", StringComparison.Ordinal))
            {
                string commandLine = message.Substring(2).Trim();
                if (string.IsNullOrEmpty(commandLine)) return;
                if (doubleClick)
                {
                    _ = SubmitAsync(commandLine);
                    return;
                }
                if (input)
                {
                    input.text = commandLine;
                    input.caretPosition = commandLine.Length;
                    observedCaret = commandLine.Length;
                    input.Select();
                    input.ActivateInputField();
                }
                ShowToast("已回填命令 · 双击可直接重跑");
                return;
            }

            GUIUtility.systemCopyBuffer = message;
            ShowToast("已复制本行日志");
        }

        private static string NormalizePinEntry(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string trimmed = raw.Trim();
            return trimmed.Length <= ConsoleLexer.MaximumLineLength ? trimmed : string.Empty;
        }

        private static void SplitPinEntry(string entry, out string label, out string commandLine)
        {
            int sep = entry.IndexOf('|');
            if (sep > 0 && sep < entry.Length - 1)
            {
                label = entry.Substring(0, sep).Trim();
                commandLine = entry.Substring(sep + 1).Trim();
                if (!string.IsNullOrEmpty(label) && !string.IsNullOrEmpty(commandLine)) return;
            }
            commandLine = entry.Trim();
            label = commandLine.Length > 20 ? commandLine.Substring(0, 19) + "…" : commandLine;
        }

        private int FindPinnedIndex(string commandOrEntry)
        {
            SplitPinEntry(commandOrEntry, out _, out string targetCmd);
            for (int i = 0; i < pinnedCommands.Count; i++)
            {
                if (string.Equals(pinnedCommands[i], commandOrEntry, StringComparison.Ordinal)) return i;
                SplitPinEntry(pinnedCommands[i], out _, out string existingCmd);
                if (string.Equals(existingCmd, targetCmd, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        private void LoadPreferencesIfNeeded()
        {
            if (preferencesStore == null) return;
            if (!preferencesLoaded)
            {
                preferencesLoaded = true;
                if (preferencesStore.TryLoad(out var data) && data != null)
                {
                    fontSize = Mathf.Clamp(data.FontSize, 12, 28);
                    preferredSize = ClampPreferredSize(new Vector2(data.PanelWidth, data.PanelHeight));
                    hasCustomPosition = data.HasCustomPosition;
                    customPosition = new Vector2(data.PanelX, data.PanelY);
                    isMaximized = data.IsMaximized;
                    outputLevelFilter = (ConsoleOutputLevelFilter)data.OutputLevelFilter;
                    if (data.PinnedCommands != null && data.PinnedCommands.Count > 0)
                    {
                        pinnedCommands.Clear();
                        pinnedCommands.AddRange(data.PinnedCommands);
                        userModifiedPins = true;
                    }
                    if (data.History != null && data.History.Count > 0 && host && host.Session != null)
                    {
                        host.Session.SeedHistory(data.History);
                        historySeededForSession = true;
                        seededSession = host.Session;
                    }
                }
                if (!userModifiedPins && pinnedCommands.Count == 0 && defaultPinnedCommands.Count > 0)
                    pinnedCommands.AddRange(defaultPinnedCommands);
                return;
            }

            if (host && host.Session != null && (!historySeededForSession || !ReferenceEquals(seededSession, host.Session)))
            {
                if (preferencesStore.TryLoad(out var data) && data?.History != null && data.History.Count > 0)
                    host.Session.SeedHistory(data.History);
                historySeededForSession = true;
                seededSession = host.Session;
            }
        }

        private void SavePreferences()
        {
            if (preferencesStore == null) return;
            var data = new ConsolePreferencesData
            {
                FontSize = fontSize,
                PanelWidth = preferredSize.x,
                PanelHeight = preferredSize.y,
                HasCustomPosition = hasCustomPosition,
                PanelX = customPosition.x,
                PanelY = customPosition.y,
                IsMaximized = isMaximized,
                OutputLevelFilter = (int)outputLevelFilter,
                History = host && host.Session != null
                    ? new List<string>(host.Session.GetHistory())
                    : new List<string>(),
                PinnedCommands = new List<string>(pinnedCommands)
            };
            preferencesStore.Save(data);
        }

        private void OnEnable()
        {
            if (!host) host = GetComponent<ConsoleHost>();
            if (host)
            {
                host.Started -= HandleHostStarted;
                host.Started += HandleHostStarted;
                host.Stopping -= HandleHostStopping;
                host.Stopping += HandleHostStopping;
                if (host.StartupMode == ConsoleStartupMode.OnEnable) host.Initialize();
            }
        }

        private void HandleHostStarted(ConsoleHost _)
        {
            historySeededForSession = false;
            seededSession = null;
            LoadPreferencesIfNeeded();
        }

        private void HandleHostStopping(ConsoleHost _)
        {
            if (IsOpen) Close();
        }

        public void Open()
        {
            if (IsOpen || !host) return;
            host.Initialize();
            if (host.Session == null) return;
            LoadPreferencesIfNeeded();
            if (FontProvider != null)
            {
                try { var supplied = FontProvider(); if (supplied) ConfigureFont(supplied); }
                catch (Exception) { host.Session.Write(new ConsoleOutput("font", ConsoleOutputLevel.Warning, "Console font provider is unavailable; retaining the current font.")); }
            }
            EnsureView();
            previousLock = Cursor.lockState;
            previousCursor = Cursor.visible;
            previousSelection = EventSystem.current ? EventSystem.current.currentSelectedGameObject : null;
            inputLease = AcquireInputIsolation?.Invoke();
            eventSystemLease = ConsoleEventSystemLease.Acquire(transform);
            interaction = host.Session.TryAcquireInteraction();
            IsOpen = true;
            view.SetActive(true);
            RefreshMaximizeButton();
            UpdateViewLayout(true);
            if (ConsoleInputBackend.NeedsInputOverride)
            {
                borrowedInputModule = EventSystem.current ? EventSystem.current.currentInputModule : null;
                if (!borrowedInputModule && EventSystem.current) borrowedInputModule = EventSystem.current.GetComponent<BaseInputModule>();
                if (borrowedInputModule)
                {
                    if (!inputOverride) inputOverride = view.AddComponent<ConsoleInputOverride>();
                    previousInputOverride = borrowedInputModule.inputOverride;
                    borrowedInputModule.inputOverride = inputOverride;
                }
            }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            renderedRevision = -1;
            int restoredEnd = input.text != null ? input.text.Length : 0;
            reopenCaret = restoreCaret < 0 && restoredEnd > 0 ? restoredEnd : -1;
            input.ActivateInputField();
            input.Select();
            input.caretPosition = restoredEnd;
            observedCaret = restoredEnd;
            OpenChanged?.Invoke(true);
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            reopenCaret = -1;
            completionNavigated = false;
            interaction?.Dispose();
            interaction = null;
            RefreshPrompt(null);
            CancelCompletion();
            try
            {
                if (borrowedInputModule && borrowedInputModule.inputOverride == inputOverride)
                    borrowedInputModule.inputOverride = previousInputOverride;
                borrowedInputModule = null; previousInputOverride = null;
                if (view) view.SetActive(false);
            }
            finally
            {
                try { inputLease?.Dispose(); }
                finally
                {
                    inputLease = null;
                    eventSystemLease?.Dispose(); eventSystemLease = null;
                    if (Cursor.lockState == CursorLockMode.None && Cursor.visible)
                    { Cursor.lockState = previousLock; Cursor.visible = previousCursor; }
                    var events = EventSystem.current;
                    if (events && (!events.currentSelectedGameObject || view && events.currentSelectedGameObject.transform.IsChildOf(view.transform)))
                        events.SetSelectedGameObject(previousSelection && previousSelection.activeInHierarchy ? previousSelection : null);
                    previousSelection = null;
                    if (releaseViewOnClose && view)
                    {
                        retainedInput = input.text;
                        retainedCaret = input.caretPosition;
                        retainedOutputPosition = outputContent.anchoredPosition;
                        ReleaseView();
                    }
                    OpenChanged?.Invoke(false);
                }
            }
        }

        public void Toggle() { if (IsOpen) Close(); else Open(); }

        private void Update()
        {
            if (!IsOpen && !KeyboardShortcutEnabled) return;
            bool composing = IsComposing;
            if (KeyboardShortcutEnabled && !composing)
            {
                bool toggled = ConsoleKeyboard.Pressed(KeyCode.BackQuote) ||
                    (alternateToggleKey != KeyCode.None && ConsoleKeyboard.Pressed(alternateToggleKey));
                if (!toggled && threeFingerTapEnabled && Application.isMobilePlatform)
                {
                    int touches = ConsoleKeyboard.ActiveTouchCount;
                    if (touches == 3 && !threeFingerLatch)
                    {
                        threeFingerLatch = true;
                        toggled = true;
                    }
                    else if (touches < 3)
                    {
                        threeFingerLatch = false;
                    }
                }
                if (toggled) Toggle();
            }
            if (IsOpen && (!host || host.Session == null)) { Close(); return; }
            if (!IsOpen || host.Session == null) return;
            UpdateToastVisibility();
            RefreshPrompt(interaction?.PendingPrompt);
            UpdateViewLayout();
            if (restoreCaret >= 0 && input.isFocused)
            {
                input.caretPosition = restoreCaret;
                observedCaret = restoreCaret;
                restoreCaret = -1;
                InputChanged(input.text);
            }
            if (reopenCaret >= 0 && input.isFocused)
            {
                int target = Mathf.Min(reopenCaret, input.text.Length);
                input.caretPosition = target;
                input.selectionAnchorPosition = target;
                input.selectionFocusPosition = target;
                observedCaret = target;
                reopenCaret = -1;
            }
            if (completionRevision != host.Registry.Revision)
            {
                completionRevision = host.Registry.Revision;
                if (!string.IsNullOrWhiteSpace(input.text)) InputChanged(input.text);
            }
            if (input.isFocused && input.caretPosition != observedCaret)
            {
                observedCaret = input.caretPosition;
                if (!completionDirty) InputChanged(input.text);
            }
            if (!composing && ConsoleKeyboard.Pressed(KeyCode.Escape)) { DismissOrClose(); return; }
            if (!composing && ConsoleKeyboard.CtrlOrCommandHeld)
            {
                if (ConsoleKeyboard.Pressed(KeyCode.L))
                {
                    host.Session.ClearOutput();
                    ShowToast("已清空日志");
                    return;
                }
                if (ConsoleKeyboard.Pressed(KeyCode.F))
                {
                    ToggleLogSearch();
                    return;
                }
            }
            if (!composing && input.isFocused)
            {
                if (shownPrompt != null)
                {
                    if (ConsoleKeyboard.Pressed(KeyCode.UpArrow)) NavigateCompletion(-1);
                    else if (ConsoleKeyboard.Pressed(KeyCode.DownArrow)) NavigateCompletion(1);
                }
                else
                {
                    bool hasOpenCompletions = completions && completions.gameObject.activeSelf &&
                        currentCompletions != null && currentCompletions.Items.Count > 0;
                    if (ConsoleKeyboard.Pressed(KeyCode.Tab) && hasOpenCompletions)
                    {
                        if (ConsoleKeyboard.ShiftHeld && currentCompletions.Items.Count > 1)
                        {
                            NavigateCompletion(-1);
                            completionNavigated = true;
                        }
                        else
                        {
                            ApplyCompletion(selectedCompletion);
                        }
                    }
                    else if (ConsoleKeyboard.Pressed(KeyCode.UpArrow))
                    {
                        if (hasOpenCompletions && currentCompletions.Items.Count > 1)
                        {
                            NavigateCompletion(-1);
                            completionNavigated = true;
                        }
                        else NavigateHistory(-1);
                    }
                    else if (ConsoleKeyboard.Pressed(KeyCode.DownArrow))
                    {
                        if (hasOpenCompletions && currentCompletions.Items.Count > 1)
                        {
                            NavigateCompletion(1);
                            completionNavigated = true;
                        }
                        else NavigateHistory(1);
                    }
                }
            }
            if (!composing && completionDirty && Time.unscaledTime >= completionAt)
            {
                completionDirty = false;
                completionInput = input.text;
                completionCaret = input.caretPosition;
                if (ConsoleInputBackend.CompletionDelay(completionInput) != 0)
                    completionCancellation = new CancellationTokenSource();
                pendingCompletion = host.Session.CompleteAsync(completionInput, completionCaret, host.CreateCaller(),
                    completionCancellation?.Token ?? default);
            }
            if (pendingCompletion != null && pendingCompletion.IsCompleted)
            {
                try
                {
                    var result = pendingCompletion.GetAwaiter().GetResult();
                    if (input.text == completionInput && input.caretPosition == completionCaret) ShowCompletions(result);
                }
                catch (OperationCanceledException) { }
                catch (Exception exception) { host.Session.Write(new ConsoleOutput("", ConsoleOutputLevel.Error, exception.Message)); }
                pendingCompletion = null;
            }
            if (pendingExecution != null && pendingExecution.IsCompleted)
            {
                try { pendingExecution.GetAwaiter().GetResult(); }
                catch (Exception exception) { host.Session.Write(new ConsoleOutput("", ConsoleOutputLevel.Error, exception.Message)); }
                pendingExecution = null;
            }
            if (host.Session.OutputRevision != renderedRevision) RenderOutput();
            if (wasRunning != host.Session.IsRunning)
            {
                wasRunning = host.Session.IsRunning;
                RefreshActivityState();
            }
        }

        public Task<ConsoleResult> SubmitAsync(string line)
        {
            if (!host || host.Session == null) return Task.FromResult(ConsoleResult.Failure("host-disabled", "Console host is disabled."));
            if (string.IsNullOrWhiteSpace(line)) return Task.FromResult(ConsoleResult.Success());
            host.Session.Write(new ConsoleOutput("", ConsoleOutputLevel.Info, "> " + line));
            pendingExecution = host.ExecuteAsync(line);
            SavePreferences();
            historyIndex = -1;
            if (input)
            {
                input.SetTextWithoutNotify(string.Empty); input.caretPosition = 0; observedCaret = 0;
                if (IsOpen) { input.Select(); input.ActivateInputField(); }
            }
            RefreshPinButton();
            CancelCompletion();
            return pendingExecution;
        }

        public bool IsComposing => ConsoleKeyboard.IsComposing;
        private void SubmitInput(string line)
        {
            if (IsComposing) return;
            var request = interaction?.PendingPrompt;
            if (request == null)
            {
                if (shownPrompt == null)
                {
                    if (completionNavigated && completions && completions.gameObject.activeSelf &&
                        currentCompletions != null && currentCompletions.Items.Count > 0)
                    {
                        ApplyCompletion(selectedCompletion);
                        return;
                    }
                    _ = SubmitAsync(line);
                }
                return;
            }
            if (ReferenceEquals(request, shownPrompt) && request.TryGetNumberedChoice(line, out string choice))
                RespondToPrompt(choice, true);
        }
        private void InputChanged(string value)
        {
            restoreCaret = -1;
            reopenCaret = -1;
            completionNavigated = false;
            RefreshPinButton();
            if (shownPrompt != null) return;
            bool hasDraft = !string.IsNullOrWhiteSpace(value);
            CancelCompletion(!hasDraft);
            completionDirty = hasDraft;
            completionAt = Time.unscaledTime + ConsoleInputBackend.CompletionDelay(value);
        }

        private void NavigateHistory(int direction)
        {
            string[] values = host.Session.GetHistory();
            if (values.Length == 0) return;
            if (historyIndex == -1) draftInput = input.text;
            historyIndex = Mathf.Clamp(historyIndex - direction, -1, values.Length - 1);
            input.text = historyIndex < 0 ? draftInput : values[values.Length - 1 - historyIndex];
            input.caretPosition = input.text.Length;
        }

        private void ShowCompletions(ConsoleCompletions result)
        {
            currentCompletions = result;
            ShowCommandHint(result.Hint);
            selectedCompletion = 0;
            completionNavigated = false;
            RefreshCompletions();
        }

        private void NavigateCompletion(int direction)
        {
            int count = shownPrompt?.Options.Count ?? currentCompletions?.Items.Count ?? 0;
            if (count == 0 || IsComposing) return;
            selectedCompletion = (selectedCompletion + direction + count) % count;
            RefreshCompletions();
        }

        private void RefreshCompletions()
        {
            bool choosing = shownPrompt != null && shownPrompt.Options.Count > 0;
            var choices = choosing ? shownPrompt.Options : currentCompletions?.Items;
            if (choices == null) return;
            if (choices.Count == 0)
            {
                completions.gameObject.SetActive(false);
                return;
            }
            int rowHeight = fontSize + 10;
            int capacity = Mathf.Clamp(Mathf.FloorToInt((panel.rect.height - 208 - PinnedBarOffset - HintHeight) / rowHeight), 1, MaximumCompletionRows);
            completionOffset = selectedCompletion / capacity * capacity;
            int visibleCount = Mathf.Min(capacity, choices.Count - completionOffset);
            EnsureCompletionRows(visibleCount);
            for (int i = 0; i < completionRows.Count; i++)
            {
                bool visible = i < visibleCount;
                completionRows[i].gameObject.SetActive(visible);
                if (!visible) continue;
                int index = completionOffset + i;
                var choice = choices[index];
                string display = choosing
                    ? (index + 1) + ". " + choice.Label
                    : FormatCompletionRowText(choice, panel ? panel.rect.width - 60f : 820f, fontSize);
                completionRows[i].GetComponentInChildren<UnityEngine.UI.Text>(true).text = display;
                completionRows[i].targetGraphic.color = index == selectedCompletion ? SelectedColor : SurfaceColor;
                completionRows[i].GetComponent<UnityEngine.UI.LayoutElement>().preferredHeight = rowHeight;
            }
            bool showNavigation = choices.Count > 1;
            if (showNavigation)
            {
                EnsureCompletionNavigation();
                completionCaption.text = (selectedCompletion + 1) + " / " + choices.Count +
                    (choosing ? "   ·   输入编号" : usingTouchLayout ? "" : "   ·   Tab");
            }
            if (completionCaption && completionCaption.gameObject.activeSelf != showNavigation)
                completionCaption.gameObject.SetActive(showNavigation);
            completionList.offsetMax = new Vector2(-6, showNavigation ? -32 : -4);
            completions.offsetMax = new Vector2(-12, (showNavigation ? 126 : 98) + HintHeight + visibleCount * rowHeight);
            completions.gameObject.SetActive(visibleCount > 0);
        }

        private void ApplyCompletion(int index)
        {
            if (shownPrompt != null && index >= 0 && index < shownPrompt.Options.Count)
            {
                RespondToPrompt(shownPrompt.Options[index].Id, false);
                return;
            }
            if (currentCompletions == null || index >= currentCompletions.Items.Count) return;
            try
            {
                string updated = currentCompletions.Apply(input.text, index, out int caret);
                input.text = updated;
                input.caretPosition = caret;
                observedCaret = caret;
                input.ActivateInputField();
                ShowCommandHint(host.Session.GetHint(updated, caret, host.CreateCaller()));
            }
            catch (InvalidOperationException) { }
            // The value-changed callback already canceled completion when the text changed.
            if (currentCompletions != null) CancelCompletion(false);
            else completionDirty = false;
        }

        private void CancelCompletion(bool clearHint = true)
        {
            completionDirty = false;
            completionNavigated = false;
            completionCancellation?.Cancel();
            completionCancellation?.Dispose();
            completionCancellation = null;
            var abandoned = pendingCompletion;
            pendingCompletion = null;
            if (abandoned != null)
                _ = abandoned.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            currentCompletions = null;
            if (completions) completions.gameObject.SetActive(false);
            if (clearHint && commandHint != null) ShowCommandHint(null);
        }

        private static string FormatCompletionRowText(ConsoleCompletionItem item, float availablePixels, int size)
        {
            if (item == null) return string.Empty;
            if (string.IsNullOrWhiteSpace(item.Description)) return item.Label;
            string desc = item.Description.Replace('\r', ' ').Replace('\n', ' ').Trim();
            string prefixPlain = item.Label + "  —  ";
            float budget = Mathf.Max(140f, availablePixels);
            float used = EstimateTextPixels(prefixPlain, size);
            string finalDesc;
            if (used + EstimateTextPixels(desc, size) <= budget)
            {
                finalDesc = desc;
            }
            else
            {
                float remaining = budget - used - size * 0.9f;
                if (remaining <= size * 2f) return EscapeRichText(item.Label);
                int fit = 0;
                float acc = 0f;
                while (fit < desc.Length)
                {
                    float chWidth = desc[fit] > 0x7F ? size * 1.02f : size * 0.56f;
                    if (acc + chWidth > remaining) break;
                    acc += chWidth;
                    fit++;
                }
                if (fit <= 0) return EscapeRichText(item.Label);
                finalDesc = desc.Substring(0, fit) + "…";
            }
            return EscapeRichText(item.Label) + "<color=#8FA4C2>  —  " + EscapeRichText(finalDesc) + "</color>";
        }

        private static string EscapeRichText(string value) =>
            string.IsNullOrEmpty(value) ? string.Empty : value.Replace('<', '‹').Replace('>', '›');

        private static float EstimateTextPixels(string text, int size)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            float total = 0f;
            for (int i = 0; i < text.Length; i++)
                total += text[i] > 0x7F ? size * 1.02f : size * 0.56f;
            return total;
        }

        private void RenderOutput()
        {
            int count = host.Session.CopyOutputTo(ref visibleOutput, out long revision);
            int warnings = 0;
            int errors = 0;
            for (int i = 0; i < count; i++)
            {
                if (visibleOutput[i].Level == ConsoleOutputLevel.Warning) warnings++;
                else if (visibleOutput[i].Level == ConsoleOutputLevel.Error) errors++;
            }
            if (warnings != totalWarningCount || errors != totalErrorCount)
            {
                totalWarningCount = warnings;
                totalErrorCount = errors;
                RefreshFilterButton();
            }
            bool hasFilter = !string.IsNullOrEmpty(outputQuery) || outputLevelFilter != ConsoleOutputLevelFilter.All;
            if (hasFilter)
            {
                int matched = 0;
                for (int i = 0; i < count; i++)
                    if (MatchesOutput(visibleOutput[i])) visibleOutput[matched++] = visibleOutput[i];
                count = matched;
            }
            if (count > 256)
            {
                Array.Copy(visibleOutput, count - 256, visibleOutput, 0, 256);
                count = 256;
            }
            visibleOutputCount = count;
            if (count < visibleOutput.Length) Array.Clear(visibleOutput, count, visibleOutput.Length - count);
            if (emptyOutput)
            {
                emptyOutput.text = !hasFilter ? "ze-help" : "没有匹配日志";
                emptyOutput.gameObject.SetActive(count == 0);
            }
            if (count == 0 && outputRows.Count == 0 && outputContent.anchoredPosition == Vector2.zero)
            {
                renderedRevision = revision;
                return;
            }
            while (outputRows.Count < count) AddOutputRow();
            Vector2 readingPosition = outputContent.anchoredPosition;
            for (int i = 0; i < outputRows.Count; i++)
            {
                bool visible = i < count;
                var text = outputRows[i];
                if (text.gameObject.activeSelf != visible) text.gameObject.SetActive(visible);
                if (!visible) { text.text = string.Empty; continue; }
                text.text = visibleOutput[i].Message;
                var rowColor = visibleOutput[i].Level == ConsoleOutputLevel.Error ? new Color(1f, .44f, .44f)
                    : visibleOutput[i].Level == ConsoleOutputLevel.Warning ? new Color(1f, .82f, .40f)
                    : visibleOutput[i].Message.StartsWith("> ", StringComparison.Ordinal) ? new Color(.47f, .74f, 1f)
                    : new Color(.91f, .93f, .97f);
                text.color = rowColor;
                var interactable = outputRowInteractables[i];
                interactable.RowIndex = i;
                interactable.BaseColor = rowColor;
            }
            Canvas.ForceUpdateCanvases();
            if (followOutput) scroll.verticalNormalizedPosition = 0;
            else outputContent.anchoredPosition = new Vector2(readingPosition.x,
                Mathf.Clamp(readingPosition.y, 0, Mathf.Max(0, outputContent.rect.height - scroll.viewport.rect.height)));
            renderedRevision = revision;
        }

        private void OnApplicationFocus(bool focus) { if (!focus && !TouchScreenKeyboard.visible) Close(); }
        private void OnDisable()
        {
            if (host)
            {
                host.Started -= HandleHostStarted;
                host.Stopping -= HandleHostStopping;
            }
            Close();
        }
        private void OnDestroy()
        {
            Close();
            ReleaseView();
        }
    }
}
