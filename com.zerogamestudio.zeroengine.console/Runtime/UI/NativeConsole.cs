using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.UI
{
    [DefaultExecutionOrder(100)]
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
        private ConsoleInputField input;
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
        private string activeProfileKey;
        private bool preferencesLoaded;
        private bool historySeededForSession;
        private ConsoleSession seededSession;
        private List<string> pendingPersistedHistory;
        private bool userModifiedPins;
        private readonly List<ConsolePinnedCommand> pinnedEntries = new List<ConsolePinnedCommand>();
        private readonly List<ConsolePinnedCommand> defaultPinnedEntries = new List<ConsolePinnedCommand>();
        private readonly List<string> pinnedCommandsView = new List<string>();
        private ConsoleOutputLevelFilter outputLevelFilter = ConsoleOutputLevelFilter.All;
        private bool hasCustomPosition;
        private Vector2 customPosition = new Vector2(16f, 16f);
        private bool isMaximized;
        private bool completionCycled;
        private bool applyingCompletionCycle;
        private string completionCycleOriginText = string.Empty;
        private bool browsingHistory;
        private bool applyingHistoryDraft;
        private string preClickDraft = string.Empty;
        private int preClickCaret;
        private long preClickSequence = -1L;
        private float preClickTime = -10f;
        private ConsoleSession lastRenderedSession;
        private int totalWarningCount;
        private int totalErrorCount;
        private KeyCode alternateToggleKey = KeyCode.None;
        private bool threeFingerTapEnabled = true;
        private bool threeFingerLatch;
        private float toastHideAt;
        private ConsoleViewMode viewMode = ConsoleViewMode.Terminal;
        private string lastExecutedCommandLine = string.Empty;
        private string lastExecutedSummary = string.Empty;
        private ConsoleResultStatus lastExecutedStatus = ConsoleResultStatus.Succeeded;
        private bool hasLastExecution;
        public bool IsOpen { get; private set; }
        public ConsoleViewMode ViewMode => viewMode;
        public string BackendId => "native";
        public bool KeyboardShortcutEnabled { get; set; } = true;
        public bool SwallowBackQuoteToggle { get; set; } = true;
        public bool CloseOnFocusLost { get; set; }
        public Func<bool> ExternalTaintProvider { get; set; }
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
        public IReadOnlyList<string> PinnedCommands => pinnedCommandsView;
        public IReadOnlyList<ConsolePinnedCommand> PinnedEntries => pinnedEntries;
        public IReadOnlyList<ConsoleQuickTab> QuickTabs => host ? host.QuickPanels.GetTabs() : Array.Empty<ConsoleQuickTab>();
        public bool BackdropBlurEnabled { get; set; } = true;
        public Func<IDisposable> AcquireInputIsolation { get; set; }
        public Func<Font> FontProvider { get; set; }
        public Action<string> CopyToClipboard { get; set; }
        public event Action<bool> OpenChanged;
        public event Action<ConsoleViewMode> ViewModeChanged;

        public IDisposable RegisterQuickTab(string module, ConsoleQuickTab tab)
        {
            if (!host) host = GetComponent<ConsoleHost>();
            if (!host) throw new InvalidOperationException("ConsoleHost component is required.");
            return host.RegisterQuickTab(module, tab);
        }

        public IDisposable RegisterQuickTabs(string module, IEnumerable<ConsoleQuickTab> tabs)
        {
            if (!host) host = GetComponent<ConsoleHost>();
            if (!host) throw new InvalidOperationException("ConsoleHost component is required.");
            return host.RegisterQuickTabs(module, tabs);
        }

        public void SetViewMode(ConsoleViewMode mode)
        {
            if (viewMode == mode)
            {
                if (IsOpen && view) ApplyViewModePresentation(forceRefresh: false);
                return;
            }
            viewMode = mode;
            ClearActionHint();
            if (viewMode != ConsoleViewMode.Terminal)
            {
                CancelCompletion(clearHint: true);
                if (searchVisible && searchRow) searchRow.gameObject.SetActive(false);
            }
            SavePreferences();
            if (IsOpen && view)
            {
                ApplyViewModePresentation(forceRefresh: true);
                UpdateViewLayout(true);
            }
            ViewModeChanged?.Invoke(viewMode);
        }

        public void Open(ConsoleViewMode mode)
        {
            if (IsOpen)
            {
                SetViewMode(mode);
                return;
            }
            viewMode = mode;
            Open();
            if (IsOpen && viewMode != mode)
                SetViewMode(mode);
        }

        public void Toggle(ConsoleViewMode mode)
        {
            if (!IsOpen)
            {
                Open(mode);
                return;
            }
            if (viewMode == mode)
            {
                Close();
                return;
            }
            SetViewMode(mode);
        }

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
            float.IsNaN(value.x) || float.IsInfinity(value.x) ? ConsolePreferencesData.DefaultPanelWidth : Mathf.Max(ConsolePreferencesData.MinPanelWidth, value.x),
            float.IsNaN(value.y) || float.IsInfinity(value.y) ? ConsolePreferencesData.DefaultPanelHeight : Mathf.Max(ConsolePreferencesData.MinPanelHeight, value.y));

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
            string normalizedKey = string.IsNullOrWhiteSpace(profileKey) ? "default" : profileKey.Trim();
            bool sameProfile = preferencesStore != null &&
                string.Equals(activeProfileKey, normalizedKey, StringComparison.Ordinal) &&
                (store == null ? preferencesStore is UnityConsolePreferencesStore : ReferenceEquals(preferencesStore, store));
            activeProfileKey = normalizedKey;

            if (!sameProfile)
            {
                preferencesStore = store ?? new UnityConsolePreferencesStore(normalizedKey);
                historySeededForSession = false;
                seededSession = null;
                pendingPersistedHistory = null;
                historyIndex = -1;
                draftInput = string.Empty;
                browsingHistory = false;
            }

            bool preserveLiveHistory = sameProfile && host && host.Session != null && host.Session.GetHistory().Length > 0;
            preferencesLoaded = false;
            fontSize = 16;
            preferredSize = new Vector2(ConsolePreferencesData.DefaultPanelWidth, ConsolePreferencesData.DefaultPanelHeight);
            hasCustomPosition = false;
            customPosition = new Vector2(16f, 16f);
            isMaximized = false;
            outputLevelFilter = ConsoleOutputLevelFilter.All;
            viewMode = ConsoleViewMode.Terminal;
            userModifiedPins = false;
            pinnedEntries.Clear();
            SyncPinnedCommandsView();
            LoadPreferencesIfNeeded(replaceSessionHistory: !sameProfile, preserveLiveHistory: preserveLiveHistory);
            if (view)
            {
                ApplyFontSizeToView();
                RefreshMaximizeButton();
                RebuildPinnedChips();
                RefreshPinButton();
                RefreshFilterButton();
                UpdateViewLayout(true);
                renderedRevision = -1;
            }
        }

        public void SetDefaultPinnedEntries(IEnumerable<ConsolePinnedCommand> entries)
        {
            defaultPinnedEntries.Clear();
            if (entries != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in entries)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.Command)) continue;
                    string cmd = item.Command.Trim();
                    if (cmd.Length > ConsoleLexer.MaximumLineLength) continue;
                    if (seen.Add(cmd) && defaultPinnedEntries.Count < ConsolePreferencesData.MaxPinnedCommands)
                        defaultPinnedEntries.Add(new ConsolePinnedCommand((item.Label ?? string.Empty).Trim(), cmd));
                }
            }
            ApplyDefaultPinsIfUnmodified();
        }

        public void SetDefaultPinnedCommands(IEnumerable<string> commands)
        {
            defaultPinnedEntries.Clear();
            if (commands != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string raw in commands)
                {
                    if (!ConsolePinnedCommand.TryParseDefaultEntry(raw, out var parsed)) continue;
                    if (seen.Add(parsed.Command) && defaultPinnedEntries.Count < ConsolePreferencesData.MaxPinnedCommands)
                        defaultPinnedEntries.Add(parsed);
                }
            }
            ApplyDefaultPinsIfUnmodified();
        }

        private void ApplyDefaultPinsIfUnmodified()
        {
            if (!userModifiedPins && pinnedEntries.Count == 0 && defaultPinnedEntries.Count > 0)
            {
                for (int i = 0; i < defaultPinnedEntries.Count; i++)
                    pinnedEntries.Add(defaultPinnedEntries[i].Clone());
                SyncPinnedCommandsView();
                if (view)
                {
                    RebuildPinnedChips();
                    RefreshPinButton();
                }
            }
        }

        public bool PinCommand(string commandLine) => PinCommand(string.Empty, commandLine);

        public bool PinCommand(string label, string commandLine)
        {
            string normalizedCmd = NormalizePinCommand(commandLine);
            if (string.IsNullOrEmpty(normalizedCmd)) return false;
            if (FindPinnedIndex(normalizedCmd) >= 0) return false;
            if (pinnedEntries.Count >= ConsolePreferencesData.MaxPinnedCommands)
                pinnedEntries.RemoveAt(0);
            string normalizedLabel = (label ?? string.Empty).Trim();
            if (normalizedLabel.Length > 64) normalizedLabel = normalizedLabel.Substring(0, 64);
            pinnedEntries.Add(new ConsolePinnedCommand(normalizedLabel, normalizedCmd));
            SyncPinnedCommandsView();
            userModifiedPins = true;
            SavePreferences();
            if (view)
            {
                RebuildPinnedChips();
                RefreshPinButton();
                ShowToast("已收藏快捷命令");
            }
            return true;
        }

        public bool UnpinCommand(string commandLine)
        {
            string normalizedCmd = NormalizePinCommand(commandLine);
            if (string.IsNullOrEmpty(normalizedCmd)) return false;
            int index = FindPinnedIndex(normalizedCmd);
            if (index < 0) return false;
            pinnedEntries.RemoveAt(index);
            SyncPinnedCommandsView();
            userModifiedPins = true;
            SavePreferences();
            if (view)
            {
                RebuildPinnedChips();
                RefreshPinButton();
                ShowToast("已取消收藏");
            }
            return true;
        }

        public bool TogglePinCommand(string commandLine)
        {
            string normalizedCmd = NormalizePinCommand(commandLine);
            if (string.IsNullOrEmpty(normalizedCmd)) return false;
            if (FindPinnedIndex(normalizedCmd) >= 0)
            {
                UnpinCommand(normalizedCmd);
                return false;
            }
            return PinCommand(normalizedCmd);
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
            if (viewMode == ConsoleViewMode.Terminal && searchVisible && searchRow && searchRow.gameObject.activeSelf)
            {
                ToggleLogSearch();
                return false;
            }
            if (searchVisible) ApplyLogSearchVisibility(false);
            Close();
            return true;
        }

        public void ClickOutputRow(int visibleIndex, bool doubleClick = false)
        {
            if (visibleIndex < 0 || visibleIndex >= visibleOutputCount || visibleIndex >= visibleOutput.Length)
                return;
            HandleOutputRowClick(visibleIndex, visibleOutput[visibleIndex].Sequence, doubleClick, requirePriorClick: false);
        }

        private bool HandleOutputRowClick(int visibleIndex, long expectedSequence, bool doubleClick, bool requirePriorClick = true)
        {
            if (visibleIndex < 0 || visibleIndex >= visibleOutputCount || visibleIndex >= visibleOutput.Length)
                return false;
            var entry = visibleOutput[visibleIndex];
            if (doubleClick && expectedSequence > 0L && entry.Sequence != expectedSequence)
                return false;
            if (entry.IsCommandEcho)
            {
                string commandLine = entry.ReplayCommand;
                bool blocked = IsComposing || shownPrompt != null || interaction?.PendingPrompt != null ||
                    (host && host.Session != null && host.Session.IsRunning);
                if (blocked)
                {
                    ShowToast("请先完成当前输入/确认或等待命令执行完毕");
                    return false;
                }
                if (doubleClick)
                {
                    bool hasValidPriorClick = preClickSequence == entry.Sequence && Time.unscaledTime - preClickTime <= 0.45f;
                    if (requirePriorClick && !hasValidPriorClick)
                    {
                        doubleClick = false;
                    }
                    else
                    {
                        if (input && hasValidPriorClick)
                        {
                            input.SetTextWithoutNotify(preClickDraft ?? string.Empty);
                            int restoredCaret = Mathf.Clamp(preClickCaret, 0, input.text.Length);
                            input.caretPosition = restoredCaret;
                            observedCaret = restoredCaret;
                            CancelCompletion(clearHint: true);
                            RefreshPinButton();
                        }
                        preClickSequence = -1L;
                        preClickTime = -10f;
                        _ = TryInteractiveSubmit(commandLine, clearDraft: false);
                        return true;
                    }
                }
                if (input)
                {
                    string savedDraft = input.text ?? string.Empty;
                    int savedCaret = input.caretPosition;
                    browsingHistory = false;
                    historyIndex = -1;
                    draftInput = string.Empty;
                    input.text = commandLine;
                    input.caretPosition = commandLine.Length;
                    observedCaret = commandLine.Length;
                    preClickDraft = savedDraft;
                    preClickCaret = savedCaret;
                    preClickSequence = entry.Sequence;
                    preClickTime = Time.unscaledTime;
                    input.Select();
                    input.ActivateInputField();
                }
                ShowToast("已回填命令 · 双击可直接重跑");
                return true;
            }

            CopyText(entry.Message ?? string.Empty);
            ShowToast("已复制本行日志");
            return true;
        }

        private static string NormalizePinCommand(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string trimmed = raw.Trim();
            return trimmed.Length <= ConsoleLexer.MaximumLineLength ? trimmed : string.Empty;
        }

        private int FindPinnedIndex(string commandLine)
        {
            string target = (commandLine ?? string.Empty).Trim();
            for (int i = 0; i < pinnedEntries.Count; i++)
            {
                if (string.Equals(pinnedEntries[i].Command, target, StringComparison.Ordinal)) return i;
            }
            return -1;
        }

        private void SyncPinnedCommandsView()
        {
            pinnedCommandsView.Clear();
            for (int i = 0; i < pinnedEntries.Count; i++)
                pinnedCommandsView.Add(pinnedEntries[i].ToLegacyString());
        }

        private void LoadPreferencesIfNeeded(bool replaceSessionHistory = false, bool preserveLiveHistory = false)
        {
            if (preferencesStore == null) return;
            if (!preferencesLoaded)
            {
                preferencesLoaded = true;
                List<string> loadedHistory = null;
                if (preferencesStore.TryLoad(out var data) && data != null)
                {
                    fontSize = Mathf.Clamp(data.FontSize, 12, 28);
                    preferredSize = ClampPreferredSize(new Vector2(data.PanelWidth, data.PanelHeight));
                    hasCustomPosition = data.HasCustomPosition;
                    customPosition = new Vector2(data.PanelX, data.PanelY);
                    isMaximized = data.IsMaximized;
                    outputLevelFilter = (ConsoleOutputLevelFilter)data.OutputLevelFilter;
                    viewMode = (ConsoleViewMode)Mathf.Clamp(data.ActiveViewMode, 0, (int)ConsoleViewMode.Commands);
                    if (data.HasCustomizedPins)
                    {
                        pinnedEntries.Clear();
                        if (data.PinnedEntries != null)
                        {
                            for (int i = 0; i < data.PinnedEntries.Count; i++)
                                if (data.PinnedEntries[i] != null) pinnedEntries.Add(data.PinnedEntries[i].Clone());
                        }
                        SyncPinnedCommandsView();
                        userModifiedPins = true;
                    }
                    if (data.History != null && data.History.Count > 0)
                        loadedHistory = new List<string>(data.History);
                }
                if (host && host.Session != null)
                {
                    if (replaceSessionHistory)
                        host.Session.ReplaceHistory(loadedHistory);
                    else if (!preserveLiveHistory && loadedHistory != null && loadedHistory.Count > 0)
                        host.Session.SeedHistory(loadedHistory);
                    pendingPersistedHistory = null;
                    historySeededForSession = true;
                    seededSession = host.Session;
                }
                else
                {
                    pendingPersistedHistory = loadedHistory ?? new List<string>();
                }
                ApplyDefaultPinsIfUnmodified();
                return;
            }

            if (host && host.Session != null && (!historySeededForSession || !ReferenceEquals(seededSession, host.Session)))
            {
                if (pendingPersistedHistory != null)
                {
                    if (pendingPersistedHistory.Count > 0)
                        host.Session.SeedHistory(pendingPersistedHistory);
                    pendingPersistedHistory = null;
                }
                else if (preferencesStore.TryLoad(out var data) && data?.History != null && data.History.Count > 0)
                {
                    host.Session.SeedHistory(data.History);
                }
                historySeededForSession = true;
                seededSession = host.Session;
            }
        }

        private void SavePreferences()
        {
            if (preferencesStore == null) return;
            List<string> historyToSave;
            if (host && host.Session != null && historySeededForSession && ReferenceEquals(seededSession, host.Session))
            {
                historyToSave = new List<string>(host.Session.GetHistory());
            }
            else if (pendingPersistedHistory != null)
            {
                historyToSave = new List<string>(pendingPersistedHistory);
            }
            else if (host && host.Session != null)
            {
                historyToSave = new List<string>(host.Session.GetHistory());
            }
            else if (preferencesStore.TryLoad(out var existing) && existing?.History != null)
            {
                historyToSave = new List<string>(existing.History);
            }
            else
            {
                historyToSave = new List<string>();
            }

            var clonedEntries = new List<ConsolePinnedCommand>();
            if (userModifiedPins)
            {
                for (int i = 0; i < pinnedEntries.Count; i++)
                    clonedEntries.Add(pinnedEntries[i].Clone());
            }

            var data = new ConsolePreferencesData
            {
                FontSize = fontSize,
                PanelWidth = preferredSize.x,
                PanelHeight = preferredSize.y,
                HasCustomPosition = hasCustomPosition,
                PanelX = customPosition.x,
                PanelY = customPosition.y,
                IsMaximized = isMaximized,
                HasCustomizedPins = userModifiedPins,
                OutputLevelFilter = (int)outputLevelFilter,
                ActiveViewMode = (int)viewMode,
                History = historyToSave,
                PinnedEntries = clonedEntries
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
            if (preferencesStore != null && host && host.Session != null &&
                historySeededForSession && ReferenceEquals(seededSession, host.Session))
            {
                pendingPersistedHistory = new List<string>(host.Session.GetHistory());
            }
            historySeededForSession = false;
            seededSession = null;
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
            ApplyViewModePresentation(forceRefresh: true);
            RefreshBackdropBlur();
            if (viewMode == ConsoleViewMode.Terminal)
            {
                int restoredEnd = input.text != null ? input.text.Length : 0;
                reopenCaret = restoreCaret < 0 && restoredEnd > 0 ? restoredEnd : -1;
                input.ActivateInputField();
                input.Select();
                input.caretPosition = restoredEnd;
                observedCaret = restoredEnd;
            }
            OpenChanged?.Invoke(true);
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            reopenCaret = -1;
            completionCycled = false;
            applyingCompletionCycle = false;
            completionCycleOriginText = string.Empty;
            browsingHistory = false;
            preClickSequence = -1L;
            preClickTime = -10f;
            if (outputRowInteractables != null)
                for (int i = 0; i < outputRowInteractables.Count; i++)
                    outputRowInteractables[i]?.ResetClickState();
            try
            {
                try { interaction?.Dispose(); } catch (Exception) { }
                interaction = null;
                try { RefreshPrompt(null); } catch (Exception) { }
                try { CancelCompletion(); } catch (Exception) { }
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
                        retainedInput = input ? input.text : string.Empty;
                        retainedCaret = input ? input.caretPosition : 0;
                        retainedOutputPosition = outputContent ? outputContent.anchoredPosition : Vector2.zero;
                        ReleaseView();
                    }
                    else
                    {
                        ReleaseBackdropBlurTextures();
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
            if (ShouldTriggerKeyboardToggle(composing)) Toggle();
            if (IsOpen && (!host || host.Session == null)) { Close(); return; }
            if (!IsOpen || host.Session == null) return;

            UpdateToastVisibility();
            RefreshPrompt(interaction?.PendingPrompt);
            UpdateViewLayout();
            ConsumePendingBackdropRefresh();
            if (!IsOpen || !view || !host || host.Session == null) return;

            if (viewMode == ConsoleViewMode.Terminal)
            {
                if (!UpdateTerminalMode(composing)) return;
            }
            else
            {
                if (!composing && ConsoleKeyboard.Pressed(KeyCode.Escape)) { DismissOrClose(); return; }
                PumpVisualModeState();
            }

            PumpPendingExecution();
            if (!IsOpen || !view || !host || host.Session == null) return;
            if (viewMode == ConsoleViewMode.Terminal && host.Session.OutputRevision != renderedRevision) RenderOutput();
            if (wasRunning != host.Session.IsRunning)
            {
                wasRunning = host.Session.IsRunning;
                RefreshActivityState();
            }
        }

        private bool ShouldTriggerKeyboardToggle(bool composing)
        {
            if (!KeyboardShortcutEnabled || composing) return false;
            if (ConsoleKeyboard.Pressed(KeyCode.BackQuote) ||
                (alternateToggleKey != KeyCode.None && ConsoleKeyboard.Pressed(alternateToggleKey)))
                return true;
            if (!threeFingerTapEnabled || !Application.isMobilePlatform) return false;
            int touches = ConsoleKeyboard.ActiveTouchCount;
            if (touches == 3 && !threeFingerLatch) { threeFingerLatch = true; return true; }
            if (touches < 3) threeFingerLatch = false;
            return false;
        }

        private bool UpdateTerminalMode(bool composing)
        {
            RestorePendingTerminalCarets();
            if (completionRevision != host.Registry.Revision)
            {
                completionRevision = host.Registry.Revision;
                if (!string.IsNullOrWhiteSpace(input.text)) RequestCompletionRefresh(input.text);
            }
            if (!composing && HandleTerminalGlobalHotkeys()) return false;
            if (!composing && input.isFocused) HandleTerminalInputNavigation();
            // Check manual caret moves after Up/Down/Tab/Ctrl+Backspace so Unity InputField's default move never cancels completions first.
            if (input.isFocused && input.caretPosition != observedCaret)
            {
                observedCaret = input.caretPosition;
                if (!completionDirty) RequestCompletionRefresh(input.text);
            }
            PumpTerminalCompletion(composing);
            return true;
        }

        private void RestorePendingTerminalCarets()
        {
            if (restoreCaret >= 0 && input.isFocused)
            {
                input.caretPosition = restoreCaret;
                observedCaret = restoreCaret;
                restoreCaret = -1;
                RequestCompletionRefresh(input.text);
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
        }

        private bool HandleTerminalGlobalHotkeys()
        {
            if (ConsoleKeyboard.Pressed(KeyCode.Escape)) { DismissOrClose(); return true; }
            if (!ConsoleKeyboard.CtrlOrCommandHeld) return false;
            if (ConsoleKeyboard.Pressed(KeyCode.L)) { host.Session.ClearOutput(); ShowToast("已清空日志"); return true; }
            if (ConsoleKeyboard.Pressed(KeyCode.F)) { ToggleLogSearch(); return true; }
            if (input.isFocused && ConsoleKeyboard.Pressed(KeyCode.Backspace)) { HandleDeleteWordBeforeCursor(); return true; }
            return false;
        }

        private void HandleTerminalInputNavigation()
        {
            if (shownPrompt != null)
            {
                if (ConsoleKeyboard.Pressed(KeyCode.UpArrow)) NavigateCompletion(-1);
                else if (ConsoleKeyboard.Pressed(KeyCode.DownArrow)) NavigateCompletion(1);
                return;
            }
            bool hasOpenCompletions = completions && completions.gameObject.activeSelf &&
                currentCompletions != null && currentCompletions.Items.Count > 0;
            if (ConsoleKeyboard.Pressed(KeyCode.Tab) && hasOpenCompletions)
                CycleCompletion(ConsoleKeyboard.ShiftHeld ? -1 : 1);
            else if (ConsoleKeyboard.Pressed(KeyCode.UpArrow))
                { if (!browsingHistory && hasOpenCompletions && currentCompletions.Items.Count > 1) CycleCompletion(-1); else NavigateHistory(-1); }
            else if (ConsoleKeyboard.Pressed(KeyCode.DownArrow))
                { if (!browsingHistory && hasOpenCompletions && currentCompletions.Items.Count > 1) CycleCompletion(1); else NavigateHistory(1); }
        }

        private void PumpTerminalCompletion(bool composing)
        {
            if (!composing && completionDirty && Time.unscaledTime >= completionAt)
                StartPendingTerminalCompletion();
            if (pendingCompletion != null && pendingCompletion.IsCompleted)
                ConsumePendingTerminalCompletion();
        }

        private void StartPendingTerminalCompletion()
        {
            completionDirty = false;
            var session = host ? host.Session : null;
            if (session == null || !input) return;
            completionInput = input.text;
            completionCaret = input.caretPosition;
            var caller = host.CreateCaller();
            if (!IsOpen || !view || !input || !host || !ReferenceEquals(host.Session, session)) return;
            if (ConsoleInputBackend.CompletionDelay(completionInput) != 0)
                completionCancellation = new CancellationTokenSource();
            pendingCompletion = session.CompleteAsync(completionInput, completionCaret, caller,
                completionCancellation?.Token ?? default);
        }

        private void ConsumePendingTerminalCompletion()
        {
            var activeSession = host ? host.Session : null;
            try
            {
                var result = pendingCompletion.GetAwaiter().GetResult();
                if (IsOpen && view && input && activeSession != null && input.text == completionInput && input.caretPosition == completionCaret)
                    ShowCompletions(result);
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { activeSession?.Write(new ConsoleOutput("", ConsoleOutputLevel.Error, exception.Message)); }
            pendingCompletion = null;
        }

        private void PumpPendingExecution()
        {
            if (pendingExecution == null || !pendingExecution.IsCompleted) return;
            var session = host ? host.Session : null;
            ConsoleResult completedResult;
            try { completedResult = pendingExecution.GetAwaiter().GetResult(); }
            catch (Exception exception)
            {
                completedResult = ConsoleResult.Failure("exception", exception.Message);
                session?.Write(new ConsoleOutput("", ConsoleOutputLevel.Error, exception.Message));
            }
            pendingExecution = null;
            OnCommandExecutionCompleted(completedResult);
        }

        private bool ShouldSwallowCommandInputEvent(Event evt)
        {
            if (evt == null || IsComposing) return false;
            bool mod = (evt.modifiers & (EventModifiers.Control | EventModifiers.Command)) != 0 || ConsoleKeyboard.CtrlOrCommandHeld;
            KeyCode code = evt.keyCode;
            char ch = evt.character;

            if (code == KeyCode.Tab || ch == '\t') return true;
            if (code == KeyCode.UpArrow || code == KeyCode.DownArrow) return true;
            if (code == KeyCode.Escape) return true;
            if (mod && (code == KeyCode.Backspace || ch == '\b' || ch == '\x7f')) return true;
            if (mod && (code == KeyCode.F || code == KeyCode.L || ch == 'f' || ch == 'F' || ch == 'l' || ch == 'L' || ch == (char)6 || ch == (char)12)) return true;
            if (ShouldSwallowToggleEvent(code, ch)) return true;
            return false;
        }

        private bool ShouldSwallowSearchInputEvent(Event evt)
        {
            if (evt == null || IsComposing) return false;
            bool mod = (evt.modifiers & (EventModifiers.Control | EventModifiers.Command)) != 0 || ConsoleKeyboard.CtrlOrCommandHeld;
            KeyCode code = evt.keyCode;
            char ch = evt.character;

            if (code == KeyCode.Escape) return true;
            if (mod && (code == KeyCode.F || code == KeyCode.L || ch == 'f' || ch == 'F' || ch == 'l' || ch == 'L' || ch == (char)6 || ch == (char)12)) return true;
            if (ShouldSwallowToggleEvent(code, ch)) return true;
            return false;
        }

        private bool ShouldSwallowToggleEvent(KeyCode code, char ch)
        {
            if ((KeyboardShortcutEnabled || SwallowBackQuoteToggle) && (code == KeyCode.BackQuote || ch == '`'))
                return true;
            if (alternateToggleKey != KeyCode.None && code == alternateToggleKey)
                return true;
            return false;
        }

        public Task<ConsoleResult> SubmitAsync(string line) => SubmitCoreAsync(line, clearDraft: true);

        private Task<ConsoleResult> TryInteractiveSubmit(string line, bool clearDraft)
        {
            if (!IsOpen || !host || host.Session == null)
                return Task.FromResult(ConsoleResult.Failure("host-disabled", "Console host is disabled."));
            if (string.IsNullOrWhiteSpace(line))
                return Task.FromResult(ConsoleResult.Success());
            if (IsComposing || shownPrompt != null || interaction?.PendingPrompt != null || host.Session.IsRunning)
            {
                ShowToast("请先完成当前输入/确认或等待命令执行完毕");
                return Task.FromResult(ConsoleResult.Failure("interactive-busy", "Console is composing, awaiting confirmation, or executing another command."));
            }
            return SubmitCoreAsync(line, clearDraft);
        }

        private Task<ConsoleResult> SubmitCoreAsync(string line, bool clearDraft)
        {
            if (!host || host.Session == null) return Task.FromResult(ConsoleResult.Failure("host-disabled", "Console host is disabled."));
            if (string.IsNullOrWhiteSpace(line)) return Task.FromResult(ConsoleResult.Success());
            lastExecutedCommandLine = line.Trim();
            lastExecutedSummary = "执行中…";
            lastExecutedStatus = ConsoleResultStatus.Started;
            hasLastExecution = true;
            RefreshVisualStatusBar();
            host.Session.Write(ConsoleOutput.CommandEcho(line));
            pendingExecution = host.ExecuteAsync(line);
            SavePreferences();
            historyIndex = -1;
            browsingHistory = false;
            if (clearDraft && input)
            {
                input.SetTextWithoutNotify(string.Empty); input.caretPosition = 0; observedCaret = 0;
                if (IsOpen && viewMode == ConsoleViewMode.Terminal) { input.Select(); input.ActivateInputField(); }
            }
            RefreshPinButton();
            if (clearDraft) CancelCompletion();
            return pendingExecution;
        }

        private void OnCommandExecutionCompleted(ConsoleResult result)
        {
            if (result != null)
            {
                lastExecutedStatus = result.Status;
                if (!string.IsNullOrWhiteSpace(result.Message))
                    lastExecutedSummary = result.Message.Replace('\r', ' ').Replace('\n', ' ').Trim();
                else if (result.Data != null && host?.Session?.ResultFormatter != null)
                {
                    string formatted = host.Session.ResultFormatter.Format(result.Data);
                    lastExecutedSummary = !string.IsNullOrWhiteSpace(formatted)
                        ? formatted.Replace('\r', ' ').Replace('\n', ' ').Trim()
                        : (result.IsSuccess ? "执行成功" : result.Status.ToString());
                }
                else
                    lastExecutedSummary = result.IsSuccess ? "执行成功" : (string.IsNullOrEmpty(result.Code) ? result.Status.ToString() : result.Code);
                hasLastExecution = true;
            }
            RefreshVisualStatusBar();
            if (IsOpen) backdropRefreshPending = true;
            if (IsOpen && viewMode == ConsoleViewMode.Quick)
                RefreshActiveQuickTabDynamicItems();
        }

        public bool IsComposing => ConsoleKeyboard.IsComposing;
        private void SubmitInput(string line)
        {
            if (IsComposing) return;
            var request = interaction?.PendingPrompt;
            if (request == null)
            {
                if (shownPrompt == null)
                    _ = TryInteractiveSubmit(line, clearDraft: true);
                return;
            }
            if (ReferenceEquals(request, shownPrompt))
            {
                if (request.TryGetNumberedChoice(line, out string choice))
                    RespondToPrompt(choice, true);
                else if (string.IsNullOrWhiteSpace(line) && request.Options.Count > 0 &&
                    selectedCompletion >= 0 && selectedCompletion < request.Options.Count)
                    RespondToPrompt(request.Options[selectedCompletion].Id, true);
            }
        }
        private void InputChanged(string value)
        {
            if (applyingCompletionCycle)
                return;
            restoreCaret = -1;
            reopenCaret = -1;
            completionCycled = false;
            preClickSequence = -1L;
            preClickTime = -10f;
            if (!applyingHistoryDraft)
            {
                browsingHistory = false;
                historyIndex = -1;
                draftInput = string.Empty;
            }
            RequestCompletionRefresh(value);
        }

        internal void HandleDeleteWordBeforeCursorForTests() => HandleDeleteWordBeforeCursor();

        private void HandleDeleteWordBeforeCursor()
        {
            if (!input) return;
            string currentText = input.text ?? string.Empty;
            if (input.selectionAnchorPosition != input.selectionFocusPosition)
            {
                int selStart = Mathf.Clamp(Mathf.Min(input.selectionAnchorPosition, input.selectionFocusPosition), 0, currentText.Length);
                int selEnd = Mathf.Clamp(Mathf.Max(input.selectionAnchorPosition, input.selectionFocusPosition), selStart, currentText.Length);
                if (selEnd > selStart)
                    ApplyProgrammaticInputEdit(currentText.Remove(selStart, selEnd - selStart), selStart);
                return;
            }

            if (!TryComputeDeleteWordBeforeCursor(currentText, input.caretPosition, out string updated, out int newCaret))
                return;

            ApplyProgrammaticInputEdit(updated, newCaret);
        }

        private void ApplyProgrammaticInputEdit(string updated, int newCaret)
        {
            browsingHistory = false;
            historyIndex = -1;
            draftInput = string.Empty;
            completionCycled = false;
            input.SetTextWithoutNotify(updated);
            input.caretPosition = newCaret;
            input.selectionAnchorPosition = newCaret;
            input.selectionFocusPosition = newCaret;
            observedCaret = newCaret;
            input.ActivateInputField();
            RequestCompletionRefresh(updated);
        }

        internal static bool TryComputeDeleteWordBeforeCursor(string text, int caret, out string updated, out int newCaret)
        {
            text ??= string.Empty;
            caret = Mathf.Clamp(caret, 0, text.Length);
            if (caret <= 0)
            {
                updated = text;
                newCaret = 0;
                return false;
            }

            int pos = caret;
            while (pos > 0 && char.IsWhiteSpace(text[pos - 1]))
                pos--;
            if (pos > 0)
            {
                bool word = IsWordChar(text[pos - 1]);
                while (pos > 0 && !char.IsWhiteSpace(text[pos - 1]) && IsWordChar(text[pos - 1]) == word)
                    pos--;
            }

            updated = text.Remove(pos, caret - pos);
            newCaret = pos;
            return pos != caret;
        }

        private static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

        private void RequestCompletionRefresh(string value)
        {
            RefreshPinButton();
            if (shownPrompt != null) return;
            bool hasDraft = !string.IsNullOrWhiteSpace(value);
            CancelCompletion(!hasDraft);
            completionDirty = hasDraft;
            completionAt = Time.unscaledTime + ConsoleInputBackend.CompletionDelay(value);
        }

        internal void NavigateHistoryForTests(int direction) => NavigateHistory(direction);

        private void NavigateHistory(int direction)
        {
            string[] raw = host.Session.GetHistory();
            if (raw.Length == 0) return;
            var values = new List<string>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                string item = raw[i];
                if (values.Count == 0 || !string.Equals(values[values.Count - 1], item, StringComparison.Ordinal))
                    values.Add(item);
            }
            if (values.Count == 0) return;
            if (historyIndex == -1) draftInput = input.text;
            historyIndex = Mathf.Clamp(historyIndex - direction, -1, values.Count - 1);
            browsingHistory = historyIndex >= 0;
            applyingHistoryDraft = true;
            try
            {
                input.text = historyIndex < 0 ? draftInput : values[values.Count - 1 - historyIndex];
                input.caretPosition = input.text.Length;
                observedCaret = input.caretPosition;
            }
            finally { applyingHistoryDraft = false; }
        }

        private void ShowCompletions(ConsoleCompletions result)
        {
            currentCompletions = result;
            completionCycleOriginText = completionInput ?? (input ? input.text ?? string.Empty : string.Empty);
            ShowCommandHint(result.Hint);
            selectedCompletion = 0;
            completionCycled = false;
            UpdatePinnedBarVisibility();
            RefreshCompletions();
        }

        internal bool CycleCompletionForTests(int direction) => CycleCompletion(direction);

        private bool CycleCompletion(int direction)
        {
            if (IsComposing || currentCompletions == null || currentCompletions.Items.Count == 0 || !input)
                return false;

            int count = currentCompletions.Items.Count;
            if (count == 1)
            {
                ApplyCompletion(0);
                return true;
            }

            browsingHistory = false;
            string origin = completionCycleOriginText ?? string.Empty;
            int targetIndex;
            if (!completionCycled)
            {
                if (direction >= 0)
                {
                    targetIndex = 0;
                    try
                    {
                        string firstApplied = currentCompletions.Apply(origin, 0, out _);
                        if (string.Equals(firstApplied, input.text, StringComparison.Ordinal))
                            targetIndex = 1 % count;
                    }
                    catch (InvalidOperationException) { }
                }
                else
                {
                    targetIndex = count - 1;
                }
            }
            else
            {
                targetIndex = (selectedCompletion + direction + count) % count;
            }

            string updated;
            int caret;
            try
            {
                updated = currentCompletions.Apply(origin, targetIndex, out caret);
            }
            catch (InvalidOperationException)
            {
                return false;
            }

            selectedCompletion = targetIndex;
            completionCycled = true;
            applyingCompletionCycle = true;
            try
            {
                input.SetTextWithoutNotify(updated);
                input.caretPosition = caret;
                input.selectionAnchorPosition = caret;
                input.selectionFocusPosition = caret;
                observedCaret = caret;
                input.ActivateInputField();
            }
            finally
            {
                applyingCompletionCycle = false;
            }

            RefreshPinButton();
            if (host && host.Session != null)
            {
                var caller = host.CreateCaller();
                if (IsOpen && view && host.Session != null)
                    ShowCommandHint(host.Session.GetHint(updated, caret, caller));
            }
            RefreshCompletions();
            return true;
        }

        private void NavigateCompletionByUser(int direction)
        {
            browsingHistory = false;
            if (shownPrompt == null && currentCompletions != null && currentCompletions.Items.Count > 0)
            {
                CycleCompletion(direction);
                return;
            }
            NavigateCompletion(direction);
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
            if (!completions || !panel) return;
            bool choosing = shownPrompt != null && shownPrompt.Options.Count > 0;
            var choices = choosing ? shownPrompt.Options : currentCompletions?.Items;
            if (choices == null) return;
            if (choices.Count == 0)
            {
                completions.gameObject.SetActive(false);
                return;
            }
            int rowHeight = fontSize + 10;
            bool showNavigation = choices.Count > 1;
            float navChrome = showNavigation ? 32f : 8f;
            float topInset = GetOutputTopInset();
            float availablePopupHeight = panel.sizeDelta.y - topInset - (94f + HintHeight);
            int maxFitRows = Mathf.FloorToInt((availablePopupHeight - navChrome) / rowHeight);
            if (maxFitRows <= 0)
            {
                completions.gameObject.SetActive(false);
                return;
            }
            int capacity = Mathf.Clamp(maxFitRows, 1, MaximumCompletionRows);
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
                    ? (index + 1) + ". " + EscapeRichText(choice.Label)
                    : FormatCompletionRowText(choice, panel ? panel.rect.width - 60f : 820f, fontSize);
                completionRows[i].GetComponentInChildren<UnityEngine.UI.Text>(true).text = display;
                ApplyFlatButtonTint(completionRows[i], index == selectedCompletion ? ActivePillColor : GhostButtonColor,
                    new Color(.17f, .185f, .235f, .95f), new Color(.14f, .15f, .19f, .98f));
                completionRows[i].GetComponent<UnityEngine.UI.LayoutElement>().preferredHeight = rowHeight;
            }
            if (showNavigation)
            {
                EnsureCompletionNavigation();
                completionCaption.text = (selectedCompletion + 1) + " / " + choices.Count +
                    (choosing ? "   ·   输入编号" : usingTouchLayout ? "" : "   ·   Tab/↑↓ 切并填入 · Enter 执行");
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
                browsingHistory = false;
                string origin = !string.IsNullOrEmpty(completionCycleOriginText)
                    ? completionCycleOriginText
                    : (input ? input.text ?? string.Empty : string.Empty);
                string updated = currentCompletions.Apply(origin, index, out int caret);
                input.text = updated;
                input.caretPosition = caret;
                input.selectionAnchorPosition = caret;
                input.selectionFocusPosition = caret;
                observedCaret = caret;
                input.ActivateInputField();
                if (host && host.Session != null)
                {
                    var caller = host.CreateCaller();
                    if (IsOpen && view && host.Session != null)
                        ShowCommandHint(host.Session.GetHint(updated, caret, caller));
                }
            }
            catch (InvalidOperationException) { }
            // The value-changed callback already canceled completion when the text changed.
            if (currentCompletions != null) CancelCompletion(false);
            else completionDirty = false;
        }

        private void CancelCompletion(bool clearHint = true)
        {
            completionDirty = false;
            completionCycled = false;
            completionCycleOriginText = string.Empty;
            var cts = completionCancellation;
            completionCancellation = null;
            if (cts != null)
            {
                try { cts.Cancel(); }
                catch (Exception) { }
                finally { cts.Dispose(); }
            }
            var abandoned = pendingCompletion;
            pendingCompletion = null;
            if (abandoned != null)
                _ = abandoned.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            currentCompletions = null;
            if (completions) completions.gameObject.SetActive(false);
            if (clearHint && commandHint != null) ShowCommandHint(null);
            if (view) UpdatePinnedBarVisibility();
        }

        private static string FormatCompletionRowText(ConsoleCompletionItem item, float availablePixels, int size)
        {
            if (item == null) return string.Empty;
            string safeLabel = EscapeRichText(item.Label);
            if (string.IsNullOrWhiteSpace(item.Description)) return safeLabel;
            string desc = item.Description.Replace('\r', ' ').Replace('\n', ' ').Trim();
            string prefixPlain = (item.Label ?? string.Empty) + "  —  ";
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
                if (remaining <= size * 2f) return safeLabel;
                int fit = 0;
                float acc = 0f;
                while (fit < desc.Length)
                {
                    int charStep = char.IsHighSurrogate(desc[fit]) && fit + 1 < desc.Length && char.IsLowSurrogate(desc[fit + 1]) ? 2 : 1;
                    float chWidth = desc[fit] > 0x7F ? size * 1.02f : size * 0.56f;
                    if (acc + chWidth > remaining) break;
                    acc += chWidth;
                    fit += charStep;
                }
                if (fit > 0 && char.IsHighSurrogate(desc[fit - 1])) fit--;
                if (fit <= 0) return safeLabel;
                finalDesc = desc.Substring(0, fit) + "…";
            }
            return safeLabel + "<color=#7B8294>  —  " + EscapeRichText(finalDesc) + "</color>";
        }

        private static string EscapeRichText(string value) =>
            string.IsNullOrEmpty(value) ? string.Empty : value.Replace('<', '‹').Replace('>', '›');

        private static float EstimateTextPixels(string text, int size)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            float total = 0f;
            for (int i = 0; i < text.Length; i++)
            {
                bool surrogatePair = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
                total += text[i] > 0x7F ? size * 1.02f : size * 0.56f;
                if (surrogatePair) i++;
            }
            return total;
        }

        private void RenderOutput()
        {
            if (!ReferenceEquals(lastRenderedSession, host.Session))
            {
                lastRenderedSession = host.Session;
                preClickSequence = -1L;
                preClickTime = -10f;
                if (outputRowInteractables != null)
                    for (int i = 0; i < outputRowInteractables.Count; i++)
                        outputRowInteractables[i]?.ResetClickState();
            }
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
                string msg = visibleOutput[i].Message ?? string.Empty;
                text.text = msg;
                var rowColor = visibleOutput[i].Level == ConsoleOutputLevel.Error ? new Color(.97f, .47f, .47f)
                    : visibleOutput[i].Level == ConsoleOutputLevel.Warning ? new Color(.98f, .79f, .38f)
                    : visibleOutput[i].IsCommandEcho ? AccentColor
                    : TextColor;
                text.color = rowColor;
                var interactable = outputRowInteractables[i];
                interactable.RowIndex = i;
                interactable.RowSequence = visibleOutput[i].Sequence;
                interactable.BaseColor = rowColor;
            }
            Canvas.ForceUpdateCanvases();
            if (followOutput) scroll.verticalNormalizedPosition = 0;
            else outputContent.anchoredPosition = new Vector2(readingPosition.x,
                Mathf.Clamp(readingPosition.y, 0, Mathf.Max(0, outputContent.rect.height - scroll.viewport.rect.height)));
            renderedRevision = revision;
        }

        private void OnApplicationFocus(bool focus) { if (!focus && CloseOnFocusLost && !TouchScreenKeyboard.visible) Close(); }
        private void OnDisable()
        {
            if (preferencesStore != null && host && host.Session != null &&
                historySeededForSession && ReferenceEquals(seededSession, host.Session))
            {
                pendingPersistedHistory = new List<string>(host.Session.GetHistory());
            }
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
