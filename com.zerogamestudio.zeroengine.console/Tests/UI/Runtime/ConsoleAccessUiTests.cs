using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using ZeroEngine.Console.Security;
using ZeroEngine.Console.Unity;
using Object = UnityEngine.Object;

namespace ZeroEngine.Console.UI.Tests
{
    public sealed class ConsoleAccessUiTests
    {
        private const long TestNow = 1798171800L;
        private const string UnitKeyId = "unit-k1";
        private const string UnitPublicKeyHex = "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a";
        private const string SampleDeviceFingerprint = "win:72bbc4e846180d73a38eeac2f7736904";

        private const string CanonicalZgsReadonlyToken =
            "ZGSQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoicG9iIiwiaWQiOiJ6Z3Mtcm8tMSIsImlhdCI6MTc5ODE3MTIwMCwiZXhwIjoxNzk4MTc0ODAwLCJzY29wZXMiOlsiY29uc29sZS5yZWFkb25seSJdLCJpc29sYXRlX3NhdmUiOnRydWV9.V1Eg7j6udh27JQQyBO3vFMcQR3rhGLNK932GVptkN_hVF5VQEEtxB0JRxHfxA2V60XO-UmFXAUPc6YpcbqRFCw";

        private const string CanonicalZgsDevicePermanentToken =
            "ZGSQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoiKiIsImlkIjoiemdzLWRldi1mb3JldmVyIiwiaWF0IjoxNzAwMDAwMDAwLCJleHAiOjAsInNjb3BlcyI6WyJjb25zb2xlLnJlYWRvbmx5IiwiY29uc29sZS5nYW1lcGxheSJdLCJpc29sYXRlX3NhdmUiOnRydWUsImRldmljZSI6Indpbjo3MmJiYzRlODQ2MTgwZDczYTM4ZWVhYzJmNzczNjkwNCJ9.BdsynIlHHNrN_AYxyazbJhxJNamCB6isE3pvlBflw2exhyOv1amjklqHWeiOoRx9SlZn52DwtZoyeCGIkYsFCQ";

        private sealed class FakeEffects : IQaRuntimeEffects
        {
            public int IsolateCalls;
            public int TaintCalls;

            public Task<QaSaveIsolationResult> PrepareIsolatedSaveAsync(QaSessionDescriptor descriptor, CancellationToken cancellation)
            {
                IsolateCalls++;
                return Task.FromResult(QaSaveIsolationResult.Ready("sandbox/" + descriptor.DirectorySlug));
            }

            public void MarkGameplayUse() => TaintCalls++;
        }

        private static ConsoleAccessUnityOptions CreateOptions(bool enableDiskDiscovery = false)
        {
            var core = new ConsoleAccessOptions(
                expectedApp: "pob",
                keyring: QaTicketKeyring.Single(UnitKeyId, UnitPublicKeyHex),
                privateChannels: new[] { "pobtest", "pobtest2", "pobsmoke" },
                requirePrivateBuildMarker: false,
                enforceReleaseSaveIsolation: true);
            return new ConsoleAccessUnityOptions(core, enableDiskDiscovery: enableDiskDiscovery);
        }

        [UnityTest]
        public IEnumerator ReleaseSimulation_BlocksAllUnauthenticatedUnlockPaths_AndOpensMaskedDialog()
        {
            var root = new GameObject("Release security contract");
            root.SetActive(false);
            try
            {
                ConsoleAccessSession.SimulateReleaseBuildForTests = true;
                ConsoleAccessSession.UtcNowProviderForTests = () => TestNow;
                ConsoleAccessSession.DeviceIdsOverrideForTests = new[] { SampleDeviceFingerprint };

                var session = ConsoleAccess.Install(CreateOptions());
                var host = root.AddComponent<ConsoleHost>();
                var view = root.AddComponent<NativeConsole>();
                var access = root.AddComponent<ConsoleAccessController>();
                access.ConfigureHiddenPath("secret", 7);
                root.SetActive(true);
                yield return null;

                Assert.That(host.IsReleaseAccessAuthorized, Is.False);
                Assert.That(host.Session, Is.Null, "Locked Release host must stay uninitialized.");
                Assert.That(access.CanOpen, Is.False);
                Assert.That(access.IsReleaseUnlocked, Is.False);

                // Direct host bypass, plaintext sequence, and Unlock() MUST NOT grant Release access.
                host.SetReleaseAccessForSession(true);
                Assert.That(host.Session, Is.Null);
                view.Open();
                Assert.That(view.IsOpen, Is.False);
                Assert.That(access.TryUnlock("secret"), Is.False);
                Assert.That(access.FeedHiddenInput("secret"), Is.False);
                Assert.That(access.CanOpen, Is.False);

                // Calling Unlock() or TriggerHiddenAccess() opens the masked ticket activation dialog instead.
                access.TriggerHiddenAccess();
                yield return null;

                var dialog = root.GetComponent<ConsoleTicketActivationDialog>();
                Assert.That(dialog, Is.Not.Null);
                Assert.That(dialog.IsOpen, Is.True);
                Assert.That(view.IsOpen, Is.False);
                Assert.That(access.CanOpen, Is.False);

                var tokenInput = root.GetComponentsInChildren<InputField>(true).Single(f => f.name == "TokenInput");
                Assert.That(tokenInput.contentType, Is.EqualTo(InputField.ContentType.Password),
                    "Ticket activation field must be masked.");

                dialog.Close();
                Assert.That(dialog.IsOpen, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(root);
                ConsoleAccess.Clear();
                ConsoleAccessSession.ResetStaticTestHooks();
            }
        }

        [UnityTest]
        public IEnumerator TicketDialog_ActivatesSignedTicket_NeverLeaksToken_AndRevokesCleanly()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-console-ui-test-" + Guid.NewGuid().ToString("N"));
            string sharedDir = Path.Combine(tempDir, "shared");
            string appDir = Path.Combine(tempDir, "app");
            Directory.CreateDirectory(sharedDir);
            Directory.CreateDirectory(appDir);
            string sharedTicketPath = Path.Combine(sharedDir, "qa-ticket.txt");
            File.WriteAllText(sharedTicketPath, "KEEP-SHARED-FILE\n");

            var root = new GameObject("Ticket dialog integration");
            root.SetActive(false);
            try
            {
                ConsoleAccessSession.SimulateReleaseBuildForTests = true;
                ConsoleAccessSession.UtcNowProviderForTests = () => TestNow;
                ConsoleAccessSession.DeviceIdsOverrideForTests = new[] { SampleDeviceFingerprint };
                ConsoleAccessSession.PersistentDataPathOverrideForTests = appDir;
                ConsoleAccessSession.SharedTicketPathOverrideForTests = sharedTicketPath;

                var session = ConsoleAccess.Install(CreateOptions(enableDiskDiscovery: false));
                var host = root.AddComponent<ConsoleHost>();
                var view = root.AddComponent<NativeConsole>();
                var access = root.AddComponent<ConsoleAccessController>();
                root.SetActive(true);
                yield return null;

                access.ShowActivationDialog();
                yield return null;

                var dialog = root.GetComponent<ConsoleTicketActivationDialog>();
                var tokenInput = root.GetComponentsInChildren<InputField>(true).Single(f => f.name == "TokenInput");
                var activateBtn = root.GetComponentsInChildren<Button>(true).Single(b => b.name == "ActivateTyped");
                var openConsoleBtn = root.GetComponentsInChildren<Button>(true).Single(b => b.name == "OpenConsole");

                tokenInput.text = CanonicalZgsReadonlyToken;
                activateBtn.onClick.Invoke();

                double deadline = Time.realtimeSinceStartupAsDouble + 5.0;
                while (!session.Current.CanOpenConsole && Time.realtimeSinceStartupAsDouble < deadline)
                    yield return null;

                Assert.That(session.Current.CanOpenConsole, Is.True);
                Assert.That(session.Current.TicketId, Is.EqualTo("zgs-ro-1"));
                Assert.That(tokenInput.text, Is.Empty, "Token input must be wiped immediately after submission.");
                Assert.That(access.CanOpen, Is.True);
                Assert.That(access.IsReleaseUnlocked, Is.True);

                // Remember toggle defaults ON: ticket should be persisted in app persistentDataPath.
                string savedAppPath = Path.Combine(appDir, ConsoleAccessUnityOptions.CanonicalAppTicketFileName);
                Assert.That(File.Exists(savedAppPath), Is.True);

                // Open Console from modal and run built-in command.
                openConsoleBtn.onClick.Invoke();
                yield return null;
                Assert.That(dialog.IsOpen, Is.False);
                Assert.That(view.IsOpen, Is.True);
                Assert.That(host.Session, Is.Not.Null);

                var exec = view.SubmitAsync("ze-session");
                yield return Wait(exec);
                Assert.That(exec.Result.IsSuccess, Is.True, exec.Result.Message);

                // Token MUST NEVER appear in console output or command history.
                Assert.That(host.Session.GetHistory().Any(h => h.Contains("ZGSQA1", StringComparison.Ordinal)), Is.False);
                Assert.That(host.Session.GetOutput().Any(o => o.Message != null && o.Message.Contains("ZGSQA1", StringComparison.Ordinal)), Is.False);
                Assert.That(view.GetFilteredOutputText().Contains("ZGSQA1", StringComparison.Ordinal), Is.False);

                // ClearSavedAppTicketAsync deletes ONLY app persistentDataPath ticket, NEVER shared studio file.
                var clearTask = session.ClearSavedAppTicketAsync();
                yield return Wait(clearTask);
                Assert.That(clearTask.Result, Is.True);
                Assert.That(File.Exists(savedAppPath), Is.False);
                Assert.That(File.Exists(sharedTicketPath), Is.True, "Shared studio ticket must never be deleted by ClearSavedAppTicketAsync.");

                // Locking immediately closes NativeConsole and shuts down ConsoleHost session.
                access.Lock();
                yield return null;
                Assert.That(view.IsOpen, Is.False);
                Assert.That(host.Session, Is.Null);
                Assert.That(access.CanOpen, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(root);
                ConsoleAccess.Clear();
                ConsoleAccessSession.ResetStaticTestHooks();
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [UnityTest]
        public IEnumerator SharedDiscovery_WindowsFingerprint_AndWatermarkBehavior()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ze-console-shared-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string sharedTicketPath = Path.Combine(tempDir, "qa-ticket.txt");
            File.WriteAllText(sharedTicketPath, CanonicalZgsDevicePermanentToken + "\n");

            var root = new GameObject("Shared discovery and watermark");
            IDisposable mod = null;
            try
            {
                // First verify real local device ID format on Windows Editor without override.
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
                var probeSession = new ConsoleAccessSession(CreateOptions(enableDiskDiscovery: false));
                string realId = probeSession.GetPrimaryLocalDeviceId();
                probeSession.Dispose();
                Assert.That(realId, Does.StartWith("win:").And.Length.EqualTo(4 + 32));
#endif

                ConsoleAccessSession.SimulateReleaseBuildForTests = true;
                ConsoleAccessSession.UtcNowProviderForTests = () => TestNow;
                ConsoleAccessSession.DeviceIdsOverrideForTests = new[] { SampleDeviceFingerprint };
                ConsoleAccessSession.SharedTicketPathOverrideForTests = sharedTicketPath;
                ConsoleAccessSession.PersistentDataPathOverrideForTests = Path.Combine(tempDir, "empty-app");

                var effects = new FakeEffects();
                var session = ConsoleAccess.Install(CreateOptions(enableDiskDiscovery: true), effects);
                var watermark = root.AddComponent<ConsoleQaStatusWatermark>();
                var host = root.AddComponent<ConsoleHost>();
                yield return null;

                // Shared permanent device-bound ticket activates automatically without pre-tainting.
                Assert.That(session.Current.Source, Is.EqualTo(ConsoleAccessSource.SignedTicketSharedStudio));
                Assert.That(session.Current.CanOpenConsole, Is.True);
                Assert.That(session.Current.IsTainted, Is.False);

                // Entering trusted private channel upgrades to clean Tier 2 and shows watermark.
                session.UpdateChannel(new RuntimeChannelEvidence("pobtest2", true, true, true));
                yield return null;
                Assert.That(session.Current.Source, Is.EqualTo(ConsoleAccessSource.TrustedPrivateChannel));
                var wmLabel = root.GetComponentsInChildren<Text>(true).FirstOrDefault(t => t.text.Contains("pobtest2"));
                Assert.That(wmLabel, Is.Not.Null, "Watermark should display active private QA channel.");

                // Executing a gameplay command isolates save + taints BEFORE handler runs and updates watermark.
                host.Initialize();
                mod = host.Registry.Register("pob", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("pob.cheat", "pob-cheat", "pob", "Mutate state.",
                            environments: ConsoleEnvironment.All, capabilities: new[] { ConsoleAccessScopes.Gameplay }),
                        (inv, args, ct) => Task.FromResult(ConsoleResult.Success("ok")))
                });
                var res = host.ExecuteAsync("pob-cheat");
                yield return Wait(res);
                Assert.That(res.Result.IsSuccess, Is.True, res.Result.Message);
                Assert.That(effects.IsolateCalls, Is.EqualTo(1));
                Assert.That(effects.TaintCalls, Is.EqualTo(1));
                Assert.That(session.Current.IsTainted, Is.True);
                Assert.That(wmLabel.text, Does.Contain("Leaderboards & Achievements Disabled"));
            }
            finally
            {
                mod?.Dispose();
                Object.DestroyImmediate(root);
                ConsoleAccess.Clear();
                ConsoleAccessSession.ResetStaticTestHooks();
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [UnityTest]
        public IEnumerator PrivateChannelPasscode_RequiresVerifiedPrivateChannel_AndRetailRemainsFailClosed()
        {
            var root = new GameObject("Private channel passcode UI test");
            root.SetActive(false);
            try
            {
                ConsoleAccessSession.SimulateReleaseBuildForTests = true;
                ConsoleAccessSession.UtcNowProviderForTests = () => TestNow;

                var effects = new FakeEffects();
                var core = new ConsoleAccessOptions(
                    expectedApp: "pob",
                    keyring: QaTicketKeyring.Single(UnitKeyId, UnitPublicKeyHex),
                    privateChannels: new[] { "pobtest", "pobtest2", "pobsmoke" },
                    requirePrivateBuildMarker: false,
                    enforceReleaseSaveIsolation: true,
                    requirePasscodeOnPrivateChannel: true);
                var session = ConsoleAccess.Install(new ConsoleAccessUnityOptions(core, enableDiskDiscovery: false), effects);
                var host = root.AddComponent<ConsoleHost>();
                var view = root.AddComponent<NativeConsole>();
                var access = root.AddComponent<ConsoleAccessController>();
                var watermark = root.AddComponent<ConsoleQaStatusWatermark>();

                bool inMenuUi = false;
                int unlockCallbacks = 0;
                access.ConfigurePrivateChannelKeyPasscode(
                    new[] { KeyCode.UpArrow, KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.B },
                    canListen: () => inMenuUi,
                    onUnlocked: () => unlockCallbacks++,
                    taintOnUnlock: true,
                    openConsoleOnUnlock: false);

                root.SetActive(true);
                yield return null;

                // 1. Retail public branch MUST reject passcode even when UI predicate is true.
                inMenuUi = true;
                session.UpdateChannel(new RuntimeChannelEvidence("public", true, true, true));
                yield return null;
                Assert.That(session.Current.IsPrivateChannelPasscodeRequired, Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.UpArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.UpArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.DownArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.B), Is.False);
                Assert.That(access.CanOpen, Is.False);
                Assert.That(unlockCallbacks, Is.Zero);
                Assert.That(effects.TaintCalls, Is.Zero);

                // 2. Verified private branch stays locked & clean before passcode; respects canListen predicate.
                inMenuUi = false;
                session.UpdateChannel(new RuntimeChannelEvidence("pobtest", true, true, true));
                yield return null;
                Assert.That(session.Current.IsPrivateChannelPasscodeRequired, Is.True);
                Assert.That(access.CanOpen, Is.False);
                Assert.That(host.Session, Is.Null);
                Assert.That(root.GetComponentsInChildren<Text>(true).Any(t => t.gameObject.activeInHierarchy && t.text.Contains("pobtest")), Is.False);

                // Ignored while canListen() == false.
                Assert.That(access.FeedPrivateChannelKey(KeyCode.UpArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.UpArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.DownArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.B), Is.False);
                Assert.That(access.CanOpen, Is.False);

                // 3. Matching key sequence when canListen() == true unlocks, taints, and invokes callback without forcing panel open.
                inMenuUi = true;
                Assert.That(access.FeedPrivateChannelKey(KeyCode.UpArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.UpArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.UpArrow), Is.False); // overlap recovery
                Assert.That(access.FeedPrivateChannelKey(KeyCode.DownArrow), Is.False);
                Assert.That(access.FeedPrivateChannelKey(KeyCode.B), Is.True);
                yield return null;

                Assert.That(access.CanOpen, Is.True);
                Assert.That(session.Current.IsPrivateChannelPasscodeRequired, Is.False);
                Assert.That(session.Current.IsTainted, Is.True);
                Assert.That(effects.TaintCalls, Is.EqualTo(1));
                Assert.That(unlockCallbacks, Is.EqualTo(1));
                Assert.That(view.IsOpen, Is.False, "openConsoleOnUnlock=false should leave panel closed until hotkey toggle.");

                // 4. Ending Steam channel session immediately revokes access and requires passcode again.
                session.ClearPlatformSession();
                yield return null;
                Assert.That(access.CanOpen, Is.False);
                Assert.That(host.Session, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(root);
                ConsoleAccess.Clear();
                ConsoleAccessSession.ResetStaticTestHooks();
            }
        }

        [UnityTest]
        public IEnumerator PrivateChannelPasscode_DiscardsBufferedTextWhileCanListenFalse_AndDrainsMultiKeySameFrame()
        {
            var root = new GameObject("Private channel input isolation & multi-key test");
            root.SetActive(false);
            string pendingText = string.Empty;
            int clearCalls = 0;
            KeyCode[] nextKeys = Array.Empty<KeyCode>();
            try
            {
                ConsoleAccessSession.SimulateReleaseBuildForTests = true;
                ConsoleAccessSession.UtcNowProviderForTests = () => TestNow;

                ConsoleInputBackend.ConfigureActivationInput(
                    () => { string t = pendingText; pendingText = string.Empty; return t; },
                    () => null,
                    () => { clearCalls++; pendingText = string.Empty; });
                ConsoleInputBackend.ConfigureActivationKeysInput(dst =>
                {
                    for (int i = 0; i < nextKeys.Length; i++) dst.Add(nextKeys[i]);
                    nextKeys = Array.Empty<KeyCode>();
                });

                var effects = new FakeEffects();
                var core = new ConsoleAccessOptions(
                    expectedApp: "pob",
                    keyring: QaTicketKeyring.Single(UnitKeyId, UnitPublicKeyHex),
                    privateChannels: new[] { "pobtest" },
                    requirePasscodeOnPrivateChannel: true);
                var session = ConsoleAccess.Install(new ConsoleAccessUnityOptions(core, enableDiskDiscovery: false), effects);
                session.UpdateChannel(new RuntimeChannelEvidence("pobtest", true, true, true));

                var host = root.AddComponent<ConsoleHost>();
                var view = root.AddComponent<NativeConsole>();
                var access = root.AddComponent<ConsoleAccessController>();

                bool inMenu = true;
                access.ConfigurePrivateChannelPasscode("open", canListen: () => inMenu, taintOnUnlock: true);
                root.SetActive(true);
                yield return null; // Enters listening state

                // Leave menu -> type full passcode during gameplay -> return to menu: MUST NOT unlock or taint.
                inMenu = false;
                yield return null;
                pendingText = "open";
                inMenu = true;
                yield return null;
                Assert.That(access.CanOpen, Is.False, "Buffered text from canListen()==false must be discarded on re-entry.");
                Assert.That(effects.TaintCalls, Is.Zero);
                Assert.That(clearCalls, Is.GreaterThanOrEqualTo(2));

                // Multi-key same-frame drain: switch to key sequence [UpArrow, DownArrow, B, A] and emit B+A in one frame.
                access.ConfigurePrivateChannelKeyPasscode(
                    new[] { KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.B, KeyCode.A },
                    canListen: () => inMenu,
                    taintOnUnlock: true);
                nextKeys = new[] { KeyCode.UpArrow, KeyCode.DownArrow };
                yield return null;
                Assert.That(access.CanOpen, Is.False);
                nextKeys = new[] { KeyCode.B, KeyCode.A };
                yield return null;
                Assert.That(access.CanOpen, Is.True, "Multiple keys pressed in the same frame must all be drained into matcher.");
                Assert.That(effects.TaintCalls, Is.EqualTo(1));
            }
            finally
            {
                ConsoleInputBackend.ConfigureActivationInput(null, null, null);
                ConsoleInputBackend.ConfigureActivationKeysInput(null);
                Object.DestroyImmediate(root);
                ConsoleAccess.Clear();
                ConsoleAccessSession.ResetStaticTestHooks();
            }
        }

        private static IEnumerator Wait(Task task)
        {
            double end = Time.realtimeSinceStartupAsDouble + 10;
            while (!task.IsCompleted && Time.realtimeSinceStartupAsDouble < end) yield return null;
            Assert.That(task.IsCompleted, Is.True, "Test exceeded bounded wait.");
            if (task.IsFaulted) throw task.Exception;
        }
    }
}
