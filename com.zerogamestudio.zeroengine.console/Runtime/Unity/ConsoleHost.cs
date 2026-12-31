using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ZeroEngine.Console.Security;

namespace ZeroEngine.Console.Unity
{
    public enum ConsoleStartupMode { OnEnable, OnDemand }

    [DisallowMultipleComponent]
    public sealed class ConsoleHost : MonoBehaviour
    {
        private static readonly object ActiveHostsSync = new object();
        private static readonly List<ConsoleHost> ActiveHosts = new List<ConsoleHost>();

        [SerializeField] private ConsoleStartupMode startupMode;
        [SerializeField, HideInInspector] private bool allowInRelease;
        [SerializeField] private bool captureUnityLogs;
        [SerializeField] private string[] capabilities = Array.Empty<string>();
        private UnityConsoleDispatcher dispatcher;
        private IDisposable common;
        private bool capturingUnityLogs;
        private bool sessionReleaseAccess;
        private IConsoleAccessGate boundAccessGate;
        private IConsoleAccessGate subscribedAccessGate;
        private int enabledThread;
        public ConsoleRegistry Registry { get; private set; }
        public ConsoleSession Session { get; private set; }
        public ConsoleQuickPanelRegistry QuickPanels { get; } = new ConsoleQuickPanelRegistry();
        public ConsoleStartupMode StartupMode { get => startupMode; set => startupMode = value; }
        public Func<ConsoleCaller> CallerFactory { get; set; }
        public IConsoleAccessGate AccessGate => boundAccessGate ?? ConsoleAccess.Current;
        public event Action<ConsoleHost> Started;
        public event Action<ConsoleHost> Stopping;

        /// <summary>
        /// The most recently enabled active host (preferring one with an initialized session),
        /// or null when no ConsoleHost is active. Never performs a scene scan.
        /// </summary>
        public static ConsoleHost Active => TryGetActive(out var host) ? host : null;

        public static bool TryGetActive(out ConsoleHost host)
        {
            lock (ActiveHostsSync)
            {
                host = null;
                ConsoleHost fallback = null;
                for (int i = ActiveHosts.Count - 1; i >= 0; i--)
                {
                    var candidate = ActiveHosts[i];
                    if (candidate == null)
                    {
                        ActiveHosts.RemoveAt(i);
                        continue;
                    }
                    if (!candidate.isActiveAndEnabled) continue;
                    if (candidate.Session != null)
                    {
                        host = candidate;
                        return true;
                    }
                    if (fallback == null) fallback = candidate;
                }
                host = fallback;
                return host != null;
            }
        }

        public static ConsoleHost[] GetActiveHosts()
        {
            lock (ActiveHostsSync)
            {
                var results = new List<ConsoleHost>(ActiveHosts.Count);
                for (int i = ActiveHosts.Count - 1; i >= 0; i--)
                {
                    if (ActiveHosts[i] == null) ActiveHosts.RemoveAt(i);
                }
                for (int i = 0; i < ActiveHosts.Count; i++)
                {
                    if (ActiveHosts[i].isActiveAndEnabled) results.Add(ActiveHosts[i]);
                }
                return results.ToArray();
            }
        }
        public bool CaptureUnityLogs
        {
            get => captureUnityLogs;
            set
            {
                captureUnityLogs = value;
                if (value) InitializeOnOwnerThread();
                UpdateLogCapture();
            }
        }

        public bool IsReleaseAccessAuthorized
        {
            get
            {
                if (IsEditorOrDevelopmentEnvironment()) return true;
                var gate = AccessGate;
                return gate != null && gate.Current.CanOpenConsole;
            }
        }

        // Keep zero as the serialized legacy mode. New Inspector components start on demand.
        private void Reset() => startupMode = ConsoleStartupMode.OnDemand;

        private void OnEnable()
        {
            enabledThread = Thread.CurrentThread.ManagedThreadId;
            RegisterActiveHost(this);
            ConsoleAccess.CurrentChanged -= HandleGlobalAccessSessionChanged;
            ConsoleAccess.CurrentChanged += HandleGlobalAccessSessionChanged;
            SyncAccessGateSubscription(recreateIfChanged: false);
            InitializeIfEager();
        }

        private void InitializeIfEager()
        {
            if (startupMode == ConsoleStartupMode.OnEnable || captureUnityLogs) Initialize();
        }

        private void InitializeOnOwnerThread()
        {
            if (Session == null && Thread.CurrentThread.ManagedThreadId == enabledThread) Initialize();
        }

        public void BindAccess(IConsoleAccessGate gate)
        {
            if (ReferenceEquals(boundAccessGate, gate))
                return;

            boundAccessGate = gate;
            SyncAccessGateSubscription(recreateIfChanged: true);
        }

        private void HandleGlobalAccessSessionChanged(ConsoleAccessSession _)
        {
            if (boundAccessGate != null) return;
            SyncAccessGateSubscription(recreateIfChanged: true);
        }

        private void SyncAccessGateSubscription(bool recreateIfChanged)
        {
            var target = AccessGate;
            bool changed = !ReferenceEquals(subscribedAccessGate, target);
            if (changed)
            {
                if (subscribedAccessGate != null)
                    subscribedAccessGate.Changed -= HandleAccessChanged;
                subscribedAccessGate = target;
                if (subscribedAccessGate != null && isActiveAndEnabled)
                    subscribedAccessGate.Changed += HandleAccessChanged;
            }
            else if (subscribedAccessGate != null && isActiveAndEnabled)
            {
                subscribedAccessGate.Changed -= HandleAccessChanged;
                subscribedAccessGate.Changed += HandleAccessChanged;
            }

            if (changed && recreateIfChanged && Session != null)
            {
                Session.CancelCurrent();
                Shutdown();
                if (isActiveAndEnabled)
                    InitializeIfEager();
            }
        }

        public void Initialize()
        {
            if (Session != null || !isActiveAndEnabled) return;
            SyncAccessGateSubscription(recreateIfChanged: false);
            if (!IsReleaseAccessAuthorized) return;

            var gate = AccessGate;
            IConsolePolicy sessionPolicy = gate != null ? new ConsoleAccessExecutionPolicy(gate) : null;

            dispatcher = new UnityConsoleDispatcher();
            Registry = new ConsoleRegistry();
            Session = new ConsoleSession(
                Registry,
                new ConsoleValues(UnityConsoleValues.TryConvert),
                policy: sessionPolicy,
                dispatcher: dispatcher);
            Session.ResultFormatter = new UnityConsoleValueFormatter();
            common = ConsoleCommonCommands.Register(Session);
            UpdateLogCapture();
            Started?.Invoke(this);
        }

        public IDisposable RegisterSnapshot(string section, Func<ConsoleCaller, object> capture, string description = "") =>
            RegisterSnapshot(section, capture, description, canAccess: null);

        public IDisposable RegisterSnapshot(string section, Func<ConsoleCaller, object> capture, string description, Func<ConsoleCaller, bool> canAccess)
        {
            InitializeOnOwnerThread();
            if (Session == null) throw new InvalidOperationException("Unity Console host is disabled.");
            return Session.Snapshots.Register(section, capture, description, canAccess);
        }

        public IDisposable RegisterSnapshot(IConsoleSnapshotProvider provider) =>
            RegisterSnapshot(provider, canAccess: null);

        public IDisposable RegisterSnapshot(IConsoleSnapshotProvider provider, Func<ConsoleCaller, bool> canAccess)
        {
            InitializeOnOwnerThread();
            if (Session == null) throw new InvalidOperationException("Unity Console host is disabled.");
            return Session.Snapshots.Register(provider, canAccess);
        }

        public IDisposable RegisterQuickTab(string module, ConsoleQuickTab tab) =>
            QuickPanels.RegisterTab(module, tab);

        public IDisposable RegisterQuickTabs(string module, IEnumerable<ConsoleQuickTab> tabs) =>
            QuickPanels.RegisterTabs(module, tabs);

        /// <summary>
        /// Compatibility entry point. In Release builds, cannot independently grant access;
        /// Release authorization is governed strictly by the bound IConsoleAccessGate.
        /// Setting false revokes/shuts down the session in Release.
        /// </summary>
        public void SetReleaseAccessForSession(bool allowed)
        {
            if (!allowed)
            {
                sessionReleaseAccess = false;
                if (!IsEditorOrDevelopmentEnvironment()) Shutdown();
                return;
            }

            if (IsEditorOrDevelopmentEnvironment())
            {
                sessionReleaseAccess = true;
                InitializeIfEager();
                return;
            }

            // Fail-closed in Release: only initialize if a trusted IConsoleAccessGate authorizes it.
            sessionReleaseAccess = IsReleaseAccessAuthorized;
            if (sessionReleaseAccess) InitializeIfEager();
            else Shutdown();
        }

        public ConsoleCaller CreateCaller()
        {
            var environment = ResolveRuntimeEnvironment();
            var gate = AccessGate;
            if (gate != null)
            {
                ConsoleCaller gateCaller = gate.CreateCaller(environment);
                if (CallerFactory == null) return gateCaller;
                ConsoleCaller custom = CallerFactory();
                if (custom == null) return gateCaller;

                // CallerFactory can only narrow capabilities in Release, never widen beyond the trusted gate.
                if (environment == ConsoleEnvironment.Player)
                {
                    var narrowed = new List<string>();
                    string[] gateCaps = gate.CapabilityMapping.BuildCallerCapabilities(gate.Current);
                    for (int i = 0; i < gateCaps.Length; i++)
                        if (custom.HasCapability(gateCaps[i]))
                            narrowed.Add(gateCaps[i]);
                    return new ConsoleCaller(ConsoleEnvironment.Player, gateCaller.Identity, narrowed);
                }
                return custom;
            }

            if (CallerFactory != null) return CallerFactory();
            if (environment == ConsoleEnvironment.Player)
                return new ConsoleCaller(ConsoleEnvironment.Player, "release:locked", Array.Empty<string>());
            return new ConsoleCaller(environment, capabilities: capabilities);
        }

        public Task<ConsoleResult> ExecuteAsync(string line, CancellationToken cancellation = default, TimeSpan? timeout = null) =>
            ExecuteLineInternalAsync(line, readOnlyOnly: false, cancellation, timeout);

        public Task<ConsoleResult> ExecuteReadOnlyAsync(string line, CancellationToken cancellation = default, TimeSpan? timeout = null) =>
            ExecuteLineInternalAsync(line, readOnlyOnly: true, cancellation, timeout);

        private Task<ConsoleResult> ExecuteLineInternalAsync(string line, bool readOnlyOnly, CancellationToken cancellation, TimeSpan? timeout)
        {
            if (!IsReleaseAccessAuthorized) return Task.FromResult(ConsoleResult.Failure("access-denied", "Console access is locked in Release."));
            if (!cancellation.IsCancellationRequested) InitializeOnOwnerThread();
            var session = Session;
            var target = dispatcher;
            return session == null || target == null ? Unavailable(cancellation)
                : DispatchExecutionAsync(target, () => readOnlyOnly
                    ? session.ExecuteLineReadOnlyAsync(line, CreateCaller(), cancellation, timeout)
                    : session.ExecuteLineAsync(line, CreateCaller(), cancellation, timeout), cancellation);
        }

        public Task<ConsoleResult> ExecuteAsync(string idOrName, object[] arguments, CancellationToken cancellation = default, TimeSpan? timeout = null)
        {
            if (!IsReleaseAccessAuthorized) return Task.FromResult(ConsoleResult.Failure("access-denied", "Console access is locked in Release."));
            if (!cancellation.IsCancellationRequested) InitializeOnOwnerThread();
            var session = Session;
            var target = dispatcher;
            return session == null || target == null ? Unavailable(cancellation)
                : DispatchExecutionAsync(target, () => session.ExecuteAsync(idOrName, arguments, CreateCaller(), cancellation, timeout), cancellation);
        }

        public async Task<ConsoleCompletions> CompleteAsync(string line, int? caret = null, CancellationToken cancellation = default, int limit = 32)
        {
            string source = line ?? string.Empty;
            int position = caret.HasValue ? Math.Max(0, Math.Min(caret.Value, source.Length)) : source.Length;
            if (!IsReleaseAccessAuthorized) return ConsoleCompletions.Empty(source, position);
            if (!cancellation.IsCancellationRequested) InitializeOnOwnerThread();
            var session = Session;
            if (session == null) return ConsoleCompletions.Empty(source, position);
            return await session.CompleteAsync(source, position, CreateCaller(), cancellation, limit);
        }

        public Task<ConsoleBatchResult> ExecuteBatchAsync(
            IReadOnlyList<string> lines,
            bool stopOnError = true,
            CancellationToken cancellation = default,
            TimeSpan? perStepTimeout = null,
            bool strictSuccess = false) =>
            ExecuteBatchInternalAsync(lines, stopOnError, readOnlyOnly: false, strictSuccess, cancellation, perStepTimeout);

        public Task<ConsoleBatchResult> ExecuteBatchReadOnlyAsync(
            IReadOnlyList<string> lines,
            bool stopOnError = true,
            CancellationToken cancellation = default,
            TimeSpan? perStepTimeout = null,
            bool strictSuccess = false) =>
            ExecuteBatchInternalAsync(lines, stopOnError, readOnlyOnly: true, strictSuccess, cancellation, perStepTimeout);

        private async Task<ConsoleBatchResult> ExecuteBatchInternalAsync(
            IReadOnlyList<string> lines,
            bool stopOnError,
            bool readOnlyOnly,
            bool strictSuccess,
            CancellationToken cancellation,
            TimeSpan? perStepTimeout)
        {
            if (lines == null || lines.Count == 0)
            {
                return new ConsoleBatchResult(true, 0, 0, Array.Empty<ConsoleBatchStepResult>());
            }

            if (!IsReleaseAccessAuthorized)
            {
                var denied = new[]
                {
                    new ConsoleBatchStepResult(0, lines[0] ?? string.Empty,
                        ConsoleResult.Failure("access-denied", "Console access is locked in Release."),
                        Array.Empty<ConsoleOutput>())
                };
                return new ConsoleBatchResult(false, 1, lines.Count, denied);
            }

            if (!cancellation.IsCancellationRequested) InitializeOnOwnerThread();
            var session = Session;
            var target = dispatcher;
            if (session == null || target == null)
            {
                var unavailable = new[]
                {
                    new ConsoleBatchStepResult(0, lines[0] ?? string.Empty,
                        ConsoleResult.Failure("host-disabled", "Unity Console host is disabled."),
                        Array.Empty<ConsoleOutput>())
                };
                return new ConsoleBatchResult(false, 1, lines.Count, unavailable);
            }

            var steps = new List<ConsoleBatchStepResult>(lines.Count);
            bool allSucceeded = true;
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i] ?? string.Empty;
                if (cancellation.IsCancellationRequested)
                {
                    allSucceeded = false;
                    steps.Add(new ConsoleBatchStepResult(i, line, ConsoleResult.Cancelled(), Array.Empty<ConsoleOutput>()));
                    break;
                }

                var activeSession = Session;
                var activeDispatcher = dispatcher;
                if (activeSession == null || activeDispatcher == null)
                {
                    allSucceeded = false;
                    steps.Add(new ConsoleBatchStepResult(i, line,
                        ConsoleResult.Failure("host-disabled", "Unity Console host is disabled."),
                        Array.Empty<ConsoleOutput>()));
                    break;
                }

                var prior = activeSession.GetOutputSnapshot();
                var result = await DispatchExecutionAsync(
                    activeDispatcher,
                    () => readOnlyOnly
                        ? activeSession.ExecuteLineReadOnlyAsync(line, CreateCaller(), cancellation, perStepTimeout)
                        : activeSession.ExecuteLineAsync(line, CreateCaller(), cancellation, perStepTimeout),
                    cancellation);
                var postSession = Session;
                var emitted = postSession != null
                    ? ConsoleBatch.SliceDeltaOutputs(prior, postSession.GetOutputSnapshot())
                    : Array.Empty<ConsoleOutput>();
                steps.Add(new ConsoleBatchStepResult(i, line, result, emitted));

                bool stepFailed = strictSuccess ? !result.IsSuccess : result.IsFailure;
                if (stepFailed)
                {
                    allSucceeded = false;
                    if (stopOnError) break;
                }
            }

            return new ConsoleBatchResult(allSucceeded, steps.Count, lines.Count, steps.AsReadOnly());
        }

        private void HandleAccessChanged(ConsoleAccessSnapshot snapshot)
        {
            if (IsEditorOrDevelopmentEnvironment()) return;
            if (snapshot == null || !snapshot.CanOpenConsole)
            {
                Session?.CancelCurrent();
                Shutdown();
            }
        }

        private static bool IsEditorOrDevelopmentEnvironment()
        {
            if (ConsoleAccessSession.SimulateReleaseBuildForTests)
                return false;
            return Application.isEditor || Debug.isDebugBuild;
        }

        private static ConsoleEnvironment ResolveRuntimeEnvironment()
        {
            if (ConsoleAccessSession.SimulateReleaseBuildForTests)
                return ConsoleEnvironment.Player;
            return Application.isEditor ? ConsoleEnvironment.Editor :
                Debug.isDebugBuild ? ConsoleEnvironment.DevelopmentPlayer : ConsoleEnvironment.Player;
        }

        private Task<ConsoleResult> Unavailable(CancellationToken cancellation) =>
            Task.FromResult(startupMode == ConsoleStartupMode.OnDemand && cancellation.IsCancellationRequested
                ? ConsoleResult.Cancelled() : ConsoleResult.Failure("host-disabled", "Unity Console host is disabled."));

        private static async Task<ConsoleResult> DispatchExecutionAsync(UnityConsoleDispatcher target,
            Func<Task<ConsoleResult>> execution, CancellationToken cancellation)
        {
            try { return await target.DispatchAsync(execution, cancellation); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            { return ConsoleResult.Cancelled(); }
        }

        private void UpdateLogCapture()
        {
            bool wanted = captureUnityLogs && Session != null;
            if (wanted == capturingUnityLogs) return;
            if (wanted) Application.logMessageReceivedThreaded += ReceiveUnityLog;
            else Application.logMessageReceivedThreaded -= ReceiveUnityLog;
            capturingUnityLogs = wanted;
        }

        private void ReceiveUnityLog(string message, string stackTrace, LogType type)
        {
            var session = Session;
            if (session == null) return;
            var level = type == LogType.Warning ? ConsoleOutputLevel.Warning :
                type == LogType.Error || type == LogType.Assert || type == LogType.Exception ? ConsoleOutputLevel.Error : ConsoleOutputLevel.Info;
            string formatted = FormatUnityLogMessage(message, stackTrace, type);
            session.Write(new ConsoleOutput("unity", level, formatted));
        }

        internal static string FormatUnityLogMessage(string message, string stackTrace, LogType type)
        {
            string baseMessage = message ?? string.Empty;
            if ((type != LogType.Exception && type != LogType.Error && type != LogType.Assert) ||
                string.IsNullOrWhiteSpace(stackTrace))
            {
                return baseMessage;
            }

            string topFrame = ExtractTopStackFrame(stackTrace);
            if (string.IsNullOrEmpty(topFrame) || baseMessage.IndexOf(topFrame, StringComparison.Ordinal) >= 0)
            {
                return baseMessage;
            }

            return string.IsNullOrEmpty(baseMessage)
                ? topFrame
                : baseMessage + "\n  at " + topFrame;
        }

        private static string ExtractTopStackFrame(string stackTrace)
        {
            if (string.IsNullOrWhiteSpace(stackTrace)) return string.Empty;
            int start = 0;
            while (start < stackTrace.Length)
            {
                int nl = stackTrace.IndexOf('\n', start);
                int end = nl < 0 ? stackTrace.Length : nl;
                string line = stackTrace.Substring(start, end - start).Trim();
                start = nl < 0 ? stackTrace.Length : nl + 1;
                if (line.Length == 0) continue;
                if (line.StartsWith("UnityEngine.Debug:", StringComparison.Ordinal) ||
                    line.StartsWith("UnityEngine.DebugLogHandler:", StringComparison.Ordinal) ||
                    line.StartsWith("UnityEngine.Logger:", StringComparison.Ordinal))
                {
                    continue;
                }
                return line.Length > 200 ? line.Substring(0, 200) + "…" : line;
            }
            return string.Empty;
        }

        private void OnDisable()
        {
            UnregisterActiveHost(this);
            ConsoleAccess.CurrentChanged -= HandleGlobalAccessSessionChanged;
            if (subscribedAccessGate != null)
            {
                subscribedAccessGate.Changed -= HandleAccessChanged;
                subscribedAccessGate = null;
            }
            Shutdown();
        }

        private void OnDestroy()
        {
            UnregisterActiveHost(this);
        }

        private static void RegisterActiveHost(ConsoleHost host)
        {
            lock (ActiveHostsSync)
            {
                ActiveHosts.Remove(host);
                ActiveHosts.Add(host);
            }
        }

        private static void UnregisterActiveHost(ConsoleHost host)
        {
            lock (ActiveHostsSync)
            {
                ActiveHosts.Remove(host);
            }
        }

        private void Shutdown()
        {
            sessionReleaseAccess = false;
            if (capturingUnityLogs)
            {
                Application.logMessageReceivedThreaded -= ReceiveUnityLog;
                capturingUnityLogs = false;
            }
            if (Session == null) return;
            try { Stopping?.Invoke(this); }
            finally
            {
                try { Session.Dispose(); }
                finally
                {
                    try { common?.Dispose(); Registry.Dispose(); }
                    finally
                    {
                        dispatcher.Dispose();
                        common = null; Session = null; Registry = null; dispatcher = null;
                    }
                }
            }
        }
    }
}
