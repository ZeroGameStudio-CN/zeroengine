using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using ZeroEngine.Console.Security;

namespace ZeroEngine.Console.Unity
{
    public sealed class ConsoleAccessUnityOptions
    {
        public const string CanonicalCliArgPrefix = "--zgs-qa-ticket=";
        public const string CanonicalAppTicketFileName = "zgs-qa-ticket.txt";
        public const string SharedStudioFolderName = "ZeroGameStudio";
        public const string SharedTicketFileName = "qa-ticket.txt";

        public ConsoleAccessOptions Core { get; }
        public IReadOnlyList<string> CliArgPrefixes { get; }
        public IReadOnlyList<string> AppTicketFileNames { get; }
        public string SharedStudioFolder { get; }
        public string SharedTicketFile { get; }
        public bool EnableDiskDiscovery { get; }

        public ConsoleAccessUnityOptions(
            ConsoleAccessOptions core,
            IEnumerable<string> extraCliArgPrefixes = null,
            IEnumerable<string> extraAppTicketFileNames = null,
            string sharedStudioFolder = SharedStudioFolderName,
            string sharedTicketFile = SharedTicketFileName,
            bool enableDiskDiscovery = true)
        {
            Core = core ?? throw new ArgumentNullException(nameof(core));

            var cli = new List<string> { CanonicalCliArgPrefix };
            if (extraCliArgPrefixes != null)
                foreach (string p in extraCliArgPrefixes)
                    if (!string.IsNullOrWhiteSpace(p) && !cli.Contains(p.Trim())) cli.Add(p.Trim());
            CliArgPrefixes = cli;

            var names = new List<string> { CanonicalAppTicketFileName };
            if (extraAppTicketFileNames != null)
                foreach (string n in extraAppTicketFileNames)
                    if (!string.IsNullOrWhiteSpace(n) && !names.Contains(n.Trim())) names.Add(n.Trim());
            AppTicketFileNames = names;

            SharedStudioFolder = string.IsNullOrWhiteSpace(sharedStudioFolder) ? SharedStudioFolderName : sharedStudioFolder.Trim();
            SharedTicketFile = string.IsNullOrWhiteSpace(sharedTicketFile) ? SharedTicketFileName : sharedTicketFile.Trim();
            EnableDiskDiscovery = enableDiskDiscovery;
        }
    }

    public static class ConsoleAccess
    {
        private static ConsoleAccessSession current;
        public static ConsoleAccessSession Current => current;
        public static event Action<ConsoleAccessSession> CurrentChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            current?.Dispose();
            current = null;
            CurrentChanged = null;
            ConsoleAccessSession.ResetStaticTestHooks();
        }

        public static ConsoleAccessSession Install(ConsoleAccessUnityOptions options, IQaRuntimeEffects effects = null)
        {
            var session = new ConsoleAccessSession(options, effects);
            Replace(session);
            return session;
        }

        public static void Replace(ConsoleAccessSession session)
        {
            if (ReferenceEquals(current, session)) return;
            current?.Dispose();
            current = session;
            CurrentChanged?.Invoke(current);
        }

        public static void Clear()
        {
            if (current == null) return;
            current.Dispose();
            current = null;
            CurrentChanged?.Invoke(null);
        }
    }

    /// <summary>
    /// Application-lifetime Unity wrapper over ConsoleAccessGate providing cross-platform
    /// device fingerprinting, standard ticket discovery, persistentDataPath saving/clearing,
    /// and focus-resume expiry revalidation.
    /// </summary>
    public sealed class ConsoleAccessSession : IConsoleAccessGate, IDisposable
    {
        private readonly ConsoleAccessUnityOptions unityOptions;
        private readonly ConsoleAccessGate gate;
        private readonly RuntimePlatform capturedPlatform;
        private readonly string capturedPersistentDataPath;
        private readonly string capturedDataPath;
        private string[] cachedLocalDeviceIds;
        private bool disposed;

        // Visible internally to ConsoleHost / ConsoleAccessController / tests without leaking into Release.
        internal static bool SimulateReleaseBuildForTests;
        internal static Func<long> UtcNowProviderForTests;
        internal static IReadOnlyCollection<string> DeviceIdsOverrideForTests;
        internal static string SharedTicketPathOverrideForTests;
        internal static string PersistentDataPathOverrideForTests;
        internal static string[] CommandLineArgsOverrideForTests;

        public ConsoleAccessUnityOptions UnityOptions => unityOptions;
        public ConsoleAccessOptions CoreOptions => unityOptions.Core;
        public ConsoleCapabilityMapping CapabilityMapping => gate.CapabilityMapping;
        public ConsoleAccessSnapshot Current => gate.Current;
        public bool IsEditorOrDevelopmentBuild => gate.IsEditorOrDevelopmentBuild;
        public event Action<ConsoleAccessSnapshot> Changed
        {
            add => gate.Changed += value;
            remove => gate.Changed -= value;
        }

        internal static void ResetStaticTestHooks()
        {
            SimulateReleaseBuildForTests = false;
            UtcNowProviderForTests = null;
            DeviceIdsOverrideForTests = null;
            SharedTicketPathOverrideForTests = null;
            PersistentDataPathOverrideForTests = null;
            CommandLineArgsOverrideForTests = null;
        }

        public ConsoleAccessSession(ConsoleAccessUnityOptions options, IQaRuntimeEffects effects = null)
        {
            unityOptions = options ?? throw new ArgumentNullException(nameof(options));
            capturedPlatform = Application.platform;
            try { capturedPersistentDataPath = Application.persistentDataPath ?? string.Empty; } catch { capturedPersistentDataPath = string.Empty; }
            try { capturedDataPath = Application.dataPath ?? string.Empty; } catch { capturedDataPath = string.Empty; }

            bool isEditor = !SimulateReleaseBuildForTests && Application.isEditor;
            bool isDev = !SimulateReleaseBuildForTests && Debug.isDebugBuild;

            gate = new ConsoleAccessGate(
                unityOptions.Core,
                isEditor: isEditor,
                isDevelopmentBuild: isDev,
                effects: effects,
                utcNowProvider: () => UtcNowProviderForTests != null ? UtcNowProviderForTests() : DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                deviceIdsProvider: ResolveDeviceIds);

            // Eagerly capture device IDs on the main thread so Unity SystemInfo.deviceUniqueIdentifier is available later.
            _ = GetLocalDeviceIds();

            Application.focusChanged += HandleApplicationFocusChanged;

            if (!gate.IsEditorOrDevelopmentBuild && unityOptions.EnableDiskDiscovery)
                DiscoverAndIngestFromDisk();
        }

        public void DiscoverAndIngestFromDisk()
        {
            if (disposed || gate.IsEditorOrDevelopmentBuild) return;
            var candidates = CollectDiscoveredCandidates();
            if (candidates.Count > 0)
                gate.IngestDiscoveredCandidates(candidates);
        }

        public ConsoleAccessSnapshot UpdateChannel(RuntimeChannelEvidence evidence) =>
            disposed ? gate.Current : gate.UpdateChannel(evidence);

        public ConsoleAccessSnapshot UpdateIdentity(string steamId64) =>
            disposed ? gate.Current : gate.UpdateIdentity(steamId64);

        public async Task<ConsoleAccessActivationResult> ActivateAsync(
            string token,
            bool persistToAppData,
            CancellationToken cancellation = default)
        {
            if (disposed)
                return new ConsoleAccessActivationResult(ConsoleAccessActivationStatus.Denied, gate.Current, "Access session has been disposed.");

            var result = await gate.ActivateManualAsync(token, cancellation);
            if (result.IsSuccess && persistToAppData && !string.IsNullOrWhiteSpace(token))
            {
                if (!TryPersistAppTicket(token.Trim(), out string persistError))
                {
                    return new ConsoleAccessActivationResult(
                        ConsoleAccessActivationStatus.Activated,
                        result.Snapshot,
                        result.Diagnostic + " (Warning: failed to save ticket to app storage: " + persistError + ")");
                }
            }
            return result;
        }

        public Task<ConsoleAccessActivationResult> TryAuthorizeAutomationRunnerAsync(CancellationToken cancellation = default) =>
            disposed
                ? Task.FromResult(new ConsoleAccessActivationResult(ConsoleAccessActivationStatus.Denied, gate.Current, "Access session has been disposed."))
                : gate.TryAuthorizeAutomationRunnerAsync(cancellation);

        public bool UnlockPrivateChannelWithPasscode(bool taintGameplay = true) =>
            !disposed && gate.UnlockPrivateChannelWithPasscode(taintGameplay);

        public ConsoleAccessSnapshot ClearPlatformSession() =>
            disposed ? gate.Current : gate.ClearPlatformSession();

        public void Lock()
        {
            if (!disposed) gate.Lock();
        }

        /// <summary>
        /// Deletes ONLY tickets persisted under this application's persistentDataPath.
        /// Never removes explicit CLI files or the shared studio user folder ticket.
        /// </summary>
        public Task<bool> ClearSavedAppTicketAsync()
        {
            bool deletedAny = false;
            try
            {
                string persistent = ResolvePersistentDataPath();
                if (!string.IsNullOrEmpty(persistent))
                {
                    for (int i = 0; i < unityOptions.AppTicketFileNames.Count; i++)
                    {
                        string path = Path.Combine(persistent, unityOptions.AppTicketFileNames[i]);
                        if (File.Exists(path))
                        {
                            File.Delete(path);
                            deletedAny = true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[ZeroEngine.Console] Failed to clear saved app QA ticket: " + ex.Message);
            }

            if (!disposed && gate.Current.Source == ConsoleAccessSource.SignedTicketPersistentData)
                gate.ClearPassiveCandidate();

            return Task.FromResult(deletedAny);
        }

        public void Revalidate()
        {
            if (!disposed) gate.Revalidate();
        }

        public ConsoleCaller CreateCaller(ConsoleEnvironment runtimeEnvironment) =>
            gate.CreateCaller(runtimeEnvironment);

        public ConsoleResult Check(ConsoleCommand command, ConsoleCaller caller) =>
            gate.Check(command, caller);

        public Task<ConsoleResult> PrepareExecutionAsync(ConsoleCommand command, ConsoleCaller caller, CancellationToken cancellation) =>
            gate.PrepareExecutionAsync(command, caller, cancellation);

        public IReadOnlyList<string> GetLocalDeviceIds()
        {
            if (DeviceIdsOverrideForTests != null)
            {
                var list = new List<string>(DeviceIdsOverrideForTests);
                return list;
            }
            if (cachedLocalDeviceIds != null)
                return cachedLocalDeviceIds;

            var ids = new List<string>(3);
            AddUniqueFingerprint(ids, "win", TryReadWindowsMachineGuid());
            AddUniqueFingerprint(ids, "linux", TryReadLinuxMachineId());

            try
            {
                string uid = SystemInfo.deviceUniqueIdentifier;
                if (!string.IsNullOrEmpty(uid) && !string.Equals(uid, SystemInfo.unsupportedIdentifier, StringComparison.Ordinal))
                    AddUniqueFingerprint(ids, "unity", uid);
            }
            catch
            {
                // Ignore if unavailable off main thread.
            }

            cachedLocalDeviceIds = ids.ToArray();
            return cachedLocalDeviceIds;
        }

        public string GetPrimaryLocalDeviceId()
        {
            var ids = GetLocalDeviceIds();
            return ids.Count > 0 ? ids[0] : string.Empty;
        }

        public string ResolveSharedUserTicketPath()
        {
            if (!string.IsNullOrEmpty(SharedTicketPathOverrideForTests))
                return SharedTicketPathOverrideForTests;
            try
            {
                if (capturedPlatform is RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor)
                {
                    string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (!string.IsNullOrEmpty(localAppData))
                        return Path.Combine(localAppData, unityOptions.SharedStudioFolder, unityOptions.SharedTicketFile);
                }
                else if (capturedPlatform is RuntimePlatform.OSXPlayer or RuntimePlatform.OSXEditor
                    or RuntimePlatform.LinuxPlayer or RuntimePlatform.LinuxEditor)
                {
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(home))
                        return Path.Combine(home, ".config", unityOptions.SharedStudioFolder, unityOptions.SharedTicketFile);
                }
            }
            catch
            {
                // Ignore restricted environment paths.
            }
            return string.Empty;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Application.focusChanged -= HandleApplicationFocusChanged;
        }

        private void HandleApplicationFocusChanged(bool focused)
        {
            if (focused && !disposed)
                gate.Revalidate();
        }

        private IReadOnlyCollection<string> ResolveDeviceIds() => GetLocalDeviceIds();

        private List<DiscoveredTicketCandidate> CollectDiscoveredCandidates()
        {
            var list = new List<DiscoveredTicketCandidate>(4);

            // 1. Explicit CLI ticket path (short-circuits passive discovery if specified).
            string cliPath = ResolveCliTicketPath();
            if (!string.IsNullOrEmpty(cliPath))
            {
                string raw = TryReadBoundedTicketFile(cliPath);
                list.Add(new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketCli, raw ?? string.Empty, cliPath));
                return list;
            }

            // 2. Desktop application directory
            if (capturedPlatform is RuntimePlatform.WindowsPlayer or RuntimePlatform.OSXPlayer or RuntimePlatform.LinuxPlayer)
            {
                foreach (string candidatePath in EnumerateDesktopAdjacentFiles())
                {
                    string raw = TryReadBoundedTicketFile(candidatePath);
                    if (!string.IsNullOrEmpty(raw))
                        list.Add(new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketAppDir, raw, candidatePath));
                }
            }

            // 3. Per-app persistentDataPath (Desktop + Android/iOS)
            string persistent = ResolvePersistentDataPath();
            if (!string.IsNullOrEmpty(persistent))
            {
                for (int i = 0; i < unityOptions.AppTicketFileNames.Count; i++)
                {
                    string candidatePath = Path.Combine(persistent, unityOptions.AppTicketFileNames[i]);
                    string raw = TryReadBoundedTicketFile(candidatePath);
                    if (!string.IsNullOrEmpty(raw))
                        list.Add(new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketPersistentData, raw, candidatePath));
                }
            }

            // 4. Shared studio user directory
            string sharedPath = ResolveSharedUserTicketPath();
            if (!string.IsNullOrEmpty(sharedPath))
            {
                string raw = TryReadBoundedTicketFile(sharedPath);
                if (!string.IsNullOrEmpty(raw))
                    list.Add(new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketSharedStudio, raw, sharedPath));
            }

            return list;
        }

        private string ResolveCliTicketPath()
        {
            try
            {
                string[] args = CommandLineArgsOverrideForTests ?? Environment.GetCommandLineArgs();
                if (args == null) return string.Empty;
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i];
                    if (string.IsNullOrEmpty(arg)) continue;
                    for (int p = 0; p < unityOptions.CliArgPrefixes.Count; p++)
                    {
                        string prefix = unityOptions.CliArgPrefixes[p];
                        if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            return arg.Substring(prefix.Length).Trim().Trim('"');
                    }
                }
            }
            catch
            {
                // Ignore restricted command-line args.
            }
            return string.Empty;
        }

        private IEnumerable<string> EnumerateDesktopAdjacentFiles()
        {
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string dataParent = null;
            try
            {
                if (!string.IsNullOrEmpty(capturedDataPath))
                    dataParent = Path.GetDirectoryName(capturedDataPath);
            }
            catch { }

            if (!string.IsNullOrEmpty(dataParent) && seenDirs.Add(dataParent))
                for (int i = 0; i < unityOptions.AppTicketFileNames.Count; i++)
                    yield return Path.Combine(dataParent, unityOptions.AppTicketFileNames[i]);

            string baseDir = null;
            try { baseDir = AppContext.BaseDirectory; }
            catch { }

            if (!string.IsNullOrEmpty(baseDir) && seenDirs.Add(baseDir))
                for (int i = 0; i < unityOptions.AppTicketFileNames.Count; i++)
                    yield return Path.Combine(baseDir, unityOptions.AppTicketFileNames[i]);
        }

        private string ResolvePersistentDataPath()
        {
            if (PersistentDataPathOverrideForTests != null)
                return PersistentDataPathOverrideForTests;
            return capturedPersistentDataPath;
        }

        private bool TryPersistAppTicket(string trimmedToken, out string error)
        {
            error = string.Empty;
            try
            {
                string persistent = ResolvePersistentDataPath();
                if (string.IsNullOrEmpty(persistent))
                {
                    error = "persistentDataPath is unavailable.";
                    return false;
                }
                Directory.CreateDirectory(persistent);
                string path = Path.Combine(persistent, unityOptions.AppTicketFileNames[0]);
                File.WriteAllText(path, trimmedToken + "\n", new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string TryReadBoundedTicketFile(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return null;
                var info = new FileInfo(path);
                if (info.Length > SignedQaTicketVerifier.MaxTokenBytes * 2)
                    return string.Empty;
                return File.ReadAllText(path, Encoding.UTF8).Trim();
            }
            catch
            {
                return null;
            }
        }

        private static void AddUniqueFingerprint(List<string> ids, string prefix, string rawId)
        {
            string fp = SignedQaTicketVerifier.ComputeDeviceFingerprint(prefix, rawId);
            if (!string.IsNullOrEmpty(fp) && !ids.Contains(fp))
                ids.Add(fp);
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [System.Runtime.InteropServices.DllImport("advapi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = false)]
        private static extern int RegGetValueW(
            IntPtr hkey,
            string lpSubKey,
            string lpValue,
            uint dwFlags,
            out uint pdwType,
            StringBuilder pvData,
            ref uint pcbData);

        private static string TryReadWindowsMachineGuid()
        {
            try
            {
                const uint RrfRtRegSz = 0x00000002u;
                const uint RrfSubkeyWow6464Key = 0x00010000u;
                IntPtr hkeyLocalMachine = new IntPtr(unchecked((int)0x80000002));
                var buffer = new StringBuilder(256);
                uint byteLength = (uint)(buffer.Capacity * sizeof(char));
                int status = RegGetValueW(
                    hkeyLocalMachine,
                    @"SOFTWARE\Microsoft\Cryptography",
                    "MachineGuid",
                    RrfRtRegSz | RrfSubkeyWow6464Key,
                    out _,
                    buffer,
                    ref byteLength);
                if (status == 0 && buffer.Length > 0)
                    return buffer.ToString().Trim();
            }
            catch
            {
                // Ignore if registry read is unavailable.
            }
            return string.Empty;
        }
#else
        private static string TryReadWindowsMachineGuid() => string.Empty;
#endif

#if UNITY_STANDALONE_LINUX || UNITY_EDITOR_LINUX
        private static string TryReadLinuxMachineId()
        {
            try
            {
                if (File.Exists("/etc/machine-id"))
                    return File.ReadAllText("/etc/machine-id", Encoding.UTF8).Trim();
                if (File.Exists("/var/lib/dbus/machine-id"))
                    return File.ReadAllText("/var/lib/dbus/machine-id", Encoding.UTF8).Trim();
            }
            catch
            {
                // Ignore if machine-id cannot be read.
            }
            return string.Empty;
        }
#else
        private static string TryReadLinuxMachineId() => string.Empty;
#endif
    }
}
