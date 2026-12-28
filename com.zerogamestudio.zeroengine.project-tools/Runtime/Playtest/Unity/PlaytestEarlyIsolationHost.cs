using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Playtest.Unity
{
    /// <summary>
    /// Parsed command-line arguments for ZeroEngine Playtest Protocol v1.0 / v1.1 runs.
    /// </summary>
    public sealed class PlaytestCliArgs
    {
        public bool IsActive => !string.IsNullOrWhiteSpace(ManifestPath);
        public string ManifestPath { get; set; }
        public string OutputRoot { get; set; }
        public string RunId { get; set; }
        public string ParticipantId { get; set; } = PlaytestProtocolConstants.DefaultParticipantId;
        public int Attempt { get; set; } = 1;
        public string PhaseId { get; set; }
        public int? PhaseIndex { get; set; }
        public string HandoffInPath { get; set; }
        public string HandoffInExpectedSha256 { get; set; }
        public string HandoffOutPath { get; set; }
        public string SaveRoot { get; set; }
        public string SaveCorpusManifestPath { get; set; }
        public string TrafficClass { get; set; }
        public string ValidationRunId { get; set; }
        public string BuildDigest { get; set; }
        public string Changeset { get; set; }
        public string BuildType { get; set; }
        public bool KeepAlive { get; set; }

        public static PlaytestCliArgs Parse(string[] args)
        {
            var result = new PlaytestCliArgs();
            if (args == null || args.Length == 0)
                return result;

            for (int i = 0; i < args.Length; i++)
            {
                string raw = args[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;

                string flag = raw;
                string inlineValue = null;
                int eq = raw.IndexOf('=');
                if (eq > 0 && raw.StartsWith("--", StringComparison.Ordinal))
                {
                    flag = raw.Substring(0, eq);
                    inlineValue = raw.Substring(eq + 1);
                }

                string NextValue()
                {
                    if (inlineValue != null) return inlineValue;
                    if (i + 1 < args.Length) return args[++i];
                    return null;
                }

                switch (flag)
                {
                    case "--playtest-manifest":
                        result.ManifestPath = NextValue();
                        break;
                    case "--playtest-output":
                        result.OutputRoot = NextValue();
                        break;
                    case "--playtest-run-id":
                        result.RunId = NextValue();
                        break;
                    case "--playtest-participant":
                        result.ParticipantId = NextValue() ?? PlaytestProtocolConstants.DefaultParticipantId;
                        break;
                    case "--playtest-attempt":
                        if (int.TryParse(NextValue(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int att) && att > 0)
                            result.Attempt = att;
                        break;
                    case "--playtest-phase":
                        result.PhaseId = NextValue();
                        break;
                    case "--playtest-phase-index":
                        if (int.TryParse(NextValue(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pi) && pi >= 0)
                            result.PhaseIndex = pi;
                        break;
                    case "--playtest-handoff-in":
                        result.HandoffInPath = NextValue();
                        break;
                    case "--playtest-handoff-in-sha256":
                        result.HandoffInExpectedSha256 = NextValue();
                        break;
                    case "--playtest-handoff-out":
                        result.HandoffOutPath = NextValue();
                        break;
                    case "--playtest-save-root":
                        result.SaveRoot = NextValue();
                        break;
                    case "--playtest-corpus-manifest":
                        result.SaveCorpusManifestPath = NextValue();
                        break;
                    case "--playtest-traffic-class":
                        result.TrafficClass = NextValue();
                        break;
                    case "--playtest-validation-run-id":
                        result.ValidationRunId = NextValue();
                        break;
                    case "--playtest-build-digest":
                        result.BuildDigest = NextValue();
                        break;
                    case "--playtest-changeset":
                        result.Changeset = NextValue();
                        break;
                    case "--playtest-build-type":
                        result.BuildType = NextValue();
                        break;
                    case "--playtest-keep-alive":
                        result.KeepAlive = true;
                        break;
                }
            }

            if (result.IsActive && string.IsNullOrWhiteSpace(result.RunId))
                result.RunId = "run-" + Guid.NewGuid().ToString("N").Substring(0, 12);

            return result;
        }

        public PlaytestSessionOptions ToSessionOptions(IReadOnlyList<IStateWitnessProvider> witnessProviders = null)
        {
            return new PlaytestSessionOptions
            {
                PhaseId = PhaseId,
                PhaseIndex = PhaseIndex,
                HandoffInPath = HandoffInPath,
                HandoffInExpectedSha256 = HandoffInExpectedSha256,
                HandoffOutPath = HandoffOutPath,
                IsolatedSaveRoot = SaveRoot,
                TrafficClass = TrafficClass,
                ValidationRunId = ValidationRunId,
                WitnessProviders = witnessProviders
            };
        }
    }

    /// <summary>
    /// Two-phase fail-closed early isolation host for Unity Player playtest sessions.
    /// Captures CLI configuration, attaches a thread-safe <see cref="PlaytestRuntimeErrorJournal"/>
    /// to <see cref="Application.logMessageReceivedThreaded"/>, and manages deterministic quit cleanup.
    /// </summary>
    public static class PlaytestEarlyIsolationHost
    {
        private static readonly object Sync = new();
        private static readonly List<Action> QuitCleanups = new();
        private static bool quitHooked;
        private static bool logHooked;
        private static PlaytestCliArgs activeCli;
        private static PlaytestRuntimeErrorJournal activeJournal;
        private static Func<string, string, LogType, bool> errorFilter;

        public static PlaytestCliArgs ActiveCli => activeCli;
        public static PlaytestRuntimeErrorJournal ActiveJournal => activeJournal;
        public static bool IsPlaytestSessionActive => activeCli != null && activeCli.IsActive;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Detach();
            PlaytestControls.Clear();
        }

        public static PlaytestCliArgs InitializeFromCommandLine(
            string[] commandLineArgs = null,
            Func<string, string, LogType, bool> ignoreErrorPredicate = null)
        {
            string[] args = commandLineArgs ?? Environment.GetCommandLineArgs();
            PlaytestCliArgs parsed = PlaytestCliArgs.Parse(args);
            lock (Sync)
            {
                activeCli = parsed;
                errorFilter = ignoreErrorPredicate;
            }

            if (parsed.IsActive)
            {
                string outputRoot = ResolveOutputRoot(parsed);
                AttachRuntimeErrorJournal(outputRoot);
                EnsureQuitHook();
            }

            return parsed;
        }

        public static PlaytestRuntimeErrorJournal AttachRuntimeErrorJournal(string outputRoot)
        {
            lock (Sync)
            {
                if (activeJournal != null && string.Equals(
                        Path.GetDirectoryName(activeJournal.ErrorLogPath ?? string.Empty),
                        outputRoot,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return activeJournal;
                }

                activeJournal = new PlaytestRuntimeErrorJournal(outputRoot);
                if (!logHooked)
                {
                    Application.logMessageReceivedThreaded += HandleUnityLogThreaded;
                    logHooked = true;
                }
                return activeJournal;
            }
        }

        public static void RegisterQuitCleanup(Action cleanup)
        {
            if (cleanup == null) return;
            lock (Sync)
            {
                QuitCleanups.Add(cleanup);
            }
            EnsureQuitHook();
        }

        public static void ExecuteQuitCleanups()
        {
            Action[] snapshot;
            lock (Sync)
            {
                snapshot = QuitCleanups.ToArray();
                QuitCleanups.Clear();
            }

            for (int i = snapshot.Length - 1; i >= 0; i--)
            {
                try { snapshot[i]?.Invoke(); }
                catch { }
            }
        }

        public static void Detach()
        {
            lock (Sync)
            {
                if (logHooked)
                {
                    Application.logMessageReceivedThreaded -= HandleUnityLogThreaded;
                    logHooked = false;
                }
                if (quitHooked)
                {
                    Application.quitting -= HandleApplicationQuitting;
                    quitHooked = false;
                }
                QuitCleanups.Clear();
                activeJournal = null;
                activeCli = null;
                errorFilter = null;
            }
        }

        private static string ResolveOutputRoot(PlaytestCliArgs parsed)
        {
            if (!string.IsNullOrWhiteSpace(parsed.OutputRoot))
                return parsed.OutputRoot;
            return Path.Combine(Application.temporaryCachePath, "ze-playtest", parsed.RunId ?? "run");
        }

        private static void EnsureQuitHook()
        {
            lock (Sync)
            {
                if (quitHooked) return;
                Application.quitting += HandleApplicationQuitting;
                quitHooked = true;
            }
        }

        private static void HandleApplicationQuitting()
        {
            ExecuteQuitCleanups();
        }

        private static void HandleUnityLogThreaded(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                return;

            PlaytestRuntimeErrorJournal journal;
            Func<string, string, LogType, bool> filter;
            lock (Sync)
            {
                journal = activeJournal;
                filter = errorFilter;
            }

            if (journal == null) return;
            if (filter != null)
            {
                try
                {
                    if (filter(condition, stackTrace, type))
                        return;
                }
                catch { }
            }

            journal.Record(type.ToString(), condition, stackTrace, source: "unity");
        }
    }

    /// <summary>
    /// Unity UI convenience helpers for registering buttons, toggles, and TMP inputs into
    /// <see cref="PlaytestControls"/> without reflection.
    /// </summary>
    public static class PlaytestControlUnityExtensions
    {
        public static IDisposable RegisterButton(string controlId, Button button)
        {
            if (button == null) return NoOpDisposable.Instance;
            return PlaytestControls.RegisterAction(
                controlId,
                isAvailable: () => button != null && button.isActiveAndEnabled && button.interactable,
                tryInvoke: () =>
                {
                    if (button == null || !button.isActiveAndEnabled || !button.interactable)
                        return false;
                    button.onClick.Invoke();
                    return true;
                },
                getTarget: () => button,
                role: "button");
        }

        public static IDisposable RegisterInputField(string controlId, TMP_InputField input)
        {
            if (input == null) return NoOpDisposable.Instance;
            return PlaytestControls.RegisterTextInput(
                controlId,
                isAvailable: () => input != null && input.isActiveAndEnabled && input.interactable,
                readText: () => input != null ? input.text : string.Empty,
                trySetText: text =>
                {
                    if (input == null || !input.isActiveAndEnabled || !input.interactable)
                        return false;
                    input.text = text ?? string.Empty;
                    input.onValueChanged?.Invoke(input.text);
                    return true;
                },
                getTarget: () => input,
                role: "input");
        }

        public static IDisposable RegisterToggle(string controlId, Toggle toggle)
        {
            if (toggle == null) return NoOpDisposable.Instance;
            return PlaytestControls.Register(new PlaytestControlHandle(
                controlId,
                role: "toggle",
                isAvailable: () => toggle != null && toggle.isActiveAndEnabled && toggle.interactable,
                tryInvoke: () =>
                {
                    if (toggle == null || !toggle.isActiveAndEnabled || !toggle.interactable)
                        return false;
                    toggle.isOn = !toggle.isOn;
                    return true;
                },
                readText: () => toggle != null && toggle.isOn ? "true" : "false",
                trySetText: val =>
                {
                    if (toggle == null || !toggle.isActiveAndEnabled || !toggle.interactable)
                        return false;
                    if (!bool.TryParse(val, out bool b)) return false;
                    toggle.isOn = b;
                    return true;
                },
                getTarget: () => toggle));
        }

        private sealed class NoOpDisposable : IDisposable
        {
            public static readonly NoOpDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
