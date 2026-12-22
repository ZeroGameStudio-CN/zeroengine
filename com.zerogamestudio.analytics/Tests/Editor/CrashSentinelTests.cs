using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace ZGS.Analytics.Tests.Editor
{
    public sealed class CrashSentinelTests
    {
        private const BindingFlags StaticNonPublic = BindingFlags.Static | BindingFlags.NonPublic;
        private IList providers;
        private object[] originalProviders;
        private CaptureProvider capture;
        private string tempDir;

        [SetUp]
        public void SetUp()
        {
            providers = (IList)typeof(AnalyticsService).GetField("_providers", StaticNonPublic).GetValue(null);
            originalProviders = new object[providers.Count];
            providers.CopyTo(originalProviders, 0);
            capture = new CaptureProvider();
            providers.Clear();
            providers.Add(capture);

            CrashSentinel.ResetForTests();
            tempDir = Path.Combine(Application.temporaryCachePath, "zgs-crash-sentinel-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            CrashSentinel.ResetForTests();
            providers.Clear();
            foreach (object provider in originalProviders)
                providers.Add(provider);

            try
            {
                if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
            catch
            {
                // Ignore temp cleanup failure.
            }
        }

        [Test]
        public void CleanShutdown_ClockIndependentAndToctouExit_EmitsNoCrash()
        {
            string diagRoot = Path.Combine(tempDir, "diag");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes")).FullName;
            DateTime t1 = new DateTime(2025, 6, 1, 10, 0, 0, DateTimeKind.Utc);
            long t1Ms = new DateTimeOffset(t1).ToUnixTimeMilliseconds();

            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1, new CrashSentinelContext("Start", "startup"),
                "session-clean-1", DefaultBuild(), (1001, 1001L), ExitedProbe, out _);

            string sentinelPath = Path.Combine(diagRoot, "sentinels", "session-session-clean-1.v1.json");
            Assert.That(File.Exists(sentinelPath), Is.True);
            Assert.That(CrashSentinel.HasActiveSentinel, Is.True);

            CrashSentinel.MarkCleanShutdown(sentinelPath, "session-clean-1", t1Ms + 5000);
            Assert.That(File.Exists(sentinelPath), Is.False);
            Assert.That(CrashSentinel.HasActiveSentinel, Is.False);

            // TOCTOU race: sibling exits cleanly during liveness check.
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(1), new CrashSentinelContext("Start", "startup"),
                "session-toctou", DefaultBuild(), (1002, 1002L), ExitedProbe, out _);
            string toctouPath = Path.Combine(diagRoot, "sentinels", "session-session-toctou.v1.json");

            bool emitted = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(5), new CrashSentinelContext("Start", "startup"),
                "session-clean-3", DefaultBuild(), (1003, 1003L),
                (_, _, _, _) =>
                {
                    CrashSentinel.MarkCleanShutdown(toctouPath, "session-toctou", t1Ms + 90000);
                    return CrashSentinelProcessLiveness.ConfirmedExited;
                },
                out _);

            Assert.That(emitted, Is.False);
            Assert.That(capture.Events, Is.Empty);
        }

        [Test]
        public void GenericErrorLogAttribution_CoversWindowsDriversGameDirAndThirdPartyHashes()
        {
            (string code, string module, string origin, string hash, string reason) Parse(
                string content,
                string gameDir = "")
            {
                string logPath = Path.Combine(tempDir, $"error-{Guid.NewGuid():N}.log");
                File.WriteAllText(logPath, content);
                CrashSentinel.TryParseErrorLogSummary(
                    logPath, gameDir,
                    out string c, out string m, out string o, out string h, out string r);
                return (c, m, o, h, r);
            }

            var winIme = Parse(
                "Unity Player [version: Unity 6000.6.9f1]\n" +
                @"C:\Windows\System32\TextInputFramework.dll caused an Access Violation (0xc0000005)" + "\n" +
                "  in module TextInputFramework.dll at 0033:00007ff812345678.\n");
            Assert.That(winIme.code, Is.EqualTo("0xc0000005"));
            Assert.That(winIme.module, Is.EqualTo("TextInputFramework.dll"));
            Assert.That(winIme.origin, Is.EqualTo("windows-system"));
            Assert.That(winIme.hash, Does.Match("^[0-9a-f]{8}$"));
            Assert.That(winIme.reason, Is.EqualTo("access-violation"));

            var driver = Parse(
                @"C:\Windows\System32\DriverStore\FileRepository\nv_dispi.inf_amd64_abcd\nvgpucomp64.dll caused a Stack Overflow (0xc00000fd)" + "\n");
            Assert.That(driver.module, Is.EqualTo("nvgpucomp64.dll"));
            Assert.That(driver.origin, Is.EqualTo("windows-driver"));
            Assert.That(driver.reason, Is.EqualTo("stack-overflow"));

            var gamePlugin = Parse(
                @"D:\SteamLibrary\steamapps\common\MyGame\MyGame_Data\Plugins\x86_64\CustomPlugin.dll caused an In Page Error (0xc0000006)" + "\n",
                gameDir: @"D:\SteamLibrary\steamapps\common\MyGame");
            Assert.That(gamePlugin.module, Is.EqualTo("CustomPlugin.dll"));
            Assert.That(gamePlugin.origin, Is.EqualTo("game-dir"));
            Assert.That(gamePlugin.reason, Is.EqualTo("in-page-error"));

            var thirdPartyA = Parse(
                @"C:\Program Files (x86)\SogouInput\12.1\SogouTSF.ime caused an Access Violation (0xc0000005)" + "\n");
            var thirdPartyB = Parse(
                @"D:\Program Files\SogouInput\13.0\sogoutsf.ime caused an Access Violation (0xc0000005)" + "\n");
            Assert.That(thirdPartyA.module, Is.EqualTo("other-module"));
            Assert.That(thirdPartyA.origin, Is.EqualTo("program-files"));
            Assert.That(thirdPartyA.hash, Does.Match("^[0-9a-f]{8}$"));
            Assert.That(thirdPartyB.hash, Is.EqualTo(thirdPartyA.hash));

            var spoofedUser = Parse(
                @"C:\Users\Alice\Windows\System32\AliceFake.dll caused a Microsoft C++ Exception (0xe06d7363)" + "\n");
            Assert.That(spoofedUser.module, Is.EqualTo("other-module"));
            Assert.That(spoofedUser.origin, Is.EqualTo("user-dir"));
            Assert.That(spoofedUser.reason, Is.EqualTo("cpp-exception"));
            AssertNoLeak(spoofedUser.module, "Alice");
            AssertNoLeak(spoofedUser.origin, "Alice");
            AssertNoLeak(spoofedUser.hash, "Alice");

            var windowsTemp = Parse(
                @"C:\Windows\Temp\AliceTemp.dll caused an Access Violation (0xc0000005)" + "\n");
            Assert.That(windowsTemp.module, Is.EqualTo("other-module"));
            Assert.That(windowsTemp.origin, Is.EqualTo("unknown"));

            var inModulePath = Parse(
                "TextInputFramework.dll caused an Access Violation (0xc0000005)\n" +
                @"  in module C:\Windows\System32\TextInputFramework.dll at 0033:00007ff812345678." + "\n");
            Assert.That(inModulePath.module, Is.EqualTo("TextInputFramework.dll"));
            Assert.That(inModulePath.origin, Is.EqualTo("windows-system"));

            var hexFallback = Parse(@"C:\Windows\System32\ntdll.dll caused (0xc0000409)" + "\n");
            Assert.That(hexFallback.reason, Is.EqualTo("stack-buffer-overrun"));
            var dxgiFallback = Parse(@"C:\Windows\System32\d3d11.dll caused (0x887a0005)" + "\n");
            Assert.That(dxgiFallback.reason, Is.EqualTo("dxgi-device-removed"));
        }

        [Test]
        public void CustomContextFieldsAndPhases_PersistAcrossUncleanExitAndFailClosedOnTamperedPending()
        {
            string currentRoom = "BaseShip";
            int currentRoomIndex = 3;
            CrashSentinel.Configure(new CrashSentinelOptions
            {
                EventIdPrefix = "game1.crash.",
                PhaseNormalizer = raw => raw == "ui:SaveSlotPanel" ? raw : null,
                ContextProvider = () => new CrashSentinelContext(
                    "Game",
                    "ui:SaveSlotPanel",
                    new[]
                    {
                        CrashSentinelCustomField.String("previous_room", currentRoom),
                        CrashSentinelCustomField.Int("room_index", currentRoomIndex),
                        CrashSentinelCustomField.Bool("run_active", true),
                        // Reserved key must be ignored.
                        CrashSentinelCustomField.String("crash_kind", "tampered")
                    })
            });

            string diagRoot = Path.Combine(tempDir, "diag-custom");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes-custom")).FullName;
            DateTime t1 = new DateTime(2025, 6, 1, 14, 0, 0, DateTimeKind.Utc);
            long t1Ms = new DateTimeOffset(t1).ToUnixTimeMilliseconds();

            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1,
                new CrashSentinelContext("Start", "ui:SaveSlotPanel"),
                "session-c-1", DefaultBuild(), (2001, 2001L), ExitedProbe, out _);

            currentRoom = "BossRoom";
            currentRoomIndex = 9;
            CrashSentinel.EnterTransientPhase("feedback-submit", persistImmediately: true);

            bool emitted = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(2),
                new CrashSentinelContext("Start", "startup"),
                "session-c-2", DefaultBuild(), (2002, 2002L), ExitedProbe, out _);

            Assert.That(emitted, Is.True);
            Assert.That(capture.Events, Has.Count.EqualTo(1));
            CapturedEvent ev = capture.Events[0];
            Assert.That(ev.Name, Is.EqualTo("crash"));
            Assert.That(ev.Options.Durable, Is.True);
            Assert.That(ev.Options.EventId, Does.Match(@"^game1\.crash\.[0-9a-f]{32}$"));
            Assert.That(ev.Data["crash_kind"], Is.EqualTo("unclean_exit"));
            Assert.That(ev.Data["previous_phase"], Is.EqualTo("feedback-submit"));
            Assert.That(ev.Data["previous_room"], Is.EqualTo("BossRoom"));
            Assert.That(ev.Data["room_index"], Is.EqualTo(9));
            Assert.That(ev.Data["run_active"], Is.EqualTo(true));

            // Cleanly close launch 2 and drop tampered pending crash file.
            string s2Path = Path.Combine(diagRoot, "sentinels", "session-session-c-2.v1.json");
            CrashSentinel.MarkCleanShutdown(s2Path, "session-c-2", t1Ms + 130000);
            capture.Events.Clear();

            string pendingDir = Directory.CreateDirectory(Path.Combine(diagRoot, "pending-crashes")).FullName;
            string tamperedId = CrashSentinel.BuildDeterministicCrashEventId("session-tampered", t1Ms, "game1.crash.");
            string tamperedHex = tamperedId.Substring("game1.crash.".Length);
            string validUtc = t1.AddSeconds(30).ToString("O", CultureInfo.InvariantCulture);
            File.WriteAllText(
                Path.Combine(pendingDir, $"crash-{tamperedHex}.v1.json"),
                $"{{\"schema\":1,\"eventId\":\"{tamperedId}\",\"occurredAtUtcMs\":{t1Ms},\"crashKind\":\"native_crash\"," +
                $"\"previousSessionId\":\"session-tampered\",\"previousStartedAtUtcMs\":{t1Ms}," +
                $"\"previousPhase\":\"AliceCustomPhase\",\"nativeCrashHasErrorLog\":true,\"nativeCrashUtc\":\"{validUtc}\"," +
                $"\"nativeCrashCode\":\"AliceCode\",\"nativeCrashModule\":\"C:\\\\Windows\\\\System32\\\\Alice.dll\"," +
                $"\"nativeCrashModuleOrigin\":\"AliceOrigin\",\"nativeCrashModuleHash\":\"AliceHash\"," +
                $"\"nativeCrashReason\":\"AliceReason\"," +
                $"\"customFields\":[{{\"key\":\"previous_room\",\"type\":\"string\",\"stringValue\":\"C:\\\\Users\\\\Alice\\\\Room\"}}," +
                $"{{\"key\":\"crash_kind\",\"type\":\"string\",\"stringValue\":\"spoofed\"}}]}}");

            bool emittedTampered = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(4),
                new CrashSentinelContext("Start", "startup"),
                "session-c-3", DefaultBuild(), (2003, 2003L), ExitedProbe, out _);

            Assert.That(emittedTampered, Is.True);
            CapturedEvent sanitized = capture.Events.Single(e => e.Options.EventId == tamperedId);
            Assert.That(sanitized.Data["crash_kind"], Is.EqualTo("native_crash"));
            Assert.That(sanitized.Data["previous_phase"], Is.EqualTo("unknown"));
            Assert.That(sanitized.Data["previous_room"], Is.EqualTo(string.Empty));
            Assert.That(sanitized.Data["native_crash_code"], Is.EqualTo("unknown"));
            Assert.That(sanitized.Data["native_crash_module"], Is.EqualTo("other-module"));
            Assert.That(sanitized.Data["native_crash_module_origin"], Is.EqualTo("unknown"));
            Assert.That(sanitized.Data["native_crash_module_hash"], Is.EqualTo(string.Empty));
            Assert.That(sanitized.Data["native_crash_reason"], Is.EqualTo("unknown"));
            foreach (var kv in sanitized.Data)
                AssertNoLeak(kv.Value?.ToString(), "Alice");
        }

        [Test]
        public void NativeCrashAttribution_CorrelatesSingleSessionAndFailsClosedOnAmbiguityAndCorruptLedger()
        {
            string diagRoot = Path.Combine(tempDir, "diag-native");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes-native")).FullName;
            DateTime t1 = new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc);

            // 1. Unambiguous single-session native crash.
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1, new CrashSentinelContext("Battle", "gameplay"),
                "session-n-1", DefaultBuild(), (3001, 3001L), ExitedProbe, out _);

            string crashDir = Directory.CreateDirectory(Path.Combine(crashRoot, "Crash_2025-06-01_120200")).FullName;
            string dumpPath = Path.Combine(crashDir, "crash.dmp");
            string errorLogPath = Path.Combine(crashDir, "error.log");
            File.WriteAllText(dumpPath, "MINIDUMP");
            File.WriteAllText(errorLogPath,
                @"C:\Windows\System32\TextInputFramework.dll caused an Access Violation (0xc0000005)" + "\n");
            File.SetLastWriteTimeUtc(dumpPath, t1.AddMinutes(2));
            File.SetLastWriteTimeUtc(errorLogPath, t1.AddMinutes(2));

            bool emitted = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(5), new CrashSentinelContext("Start", "startup"),
                "session-n-2", DefaultBuild(), (3002, 3002L), ExitedProbe, out _);

            Assert.That(emitted, Is.True);
            CapturedEvent ev = capture.Events.Single();
            Assert.That(ev.Data["crash_kind"], Is.EqualTo("native_crash"));
            Assert.That(ev.Data["native_crash_module"], Is.EqualTo("TextInputFramework.dll"));
            Assert.That(ev.Data["native_crash_module_origin"], Is.EqualTo("windows-system"));
            Assert.That(ev.Data["native_crash_reason"], Is.EqualTo("access-violation"));
            Assert.That(ev.Data["native_crash_code"], Is.EqualTo("0xc0000005"));
            Assert.That(ev.Data["previous_phase"], Is.EqualTo("gameplay"));
            Assert.That(File.Exists(dumpPath), Is.True, "Native crash files must never be modified or deleted");

            // 2. Two overlapping sessions + one new crash folder -> fail closed as unclean_exit.
            capture.Events.Clear();
            string s2Path = Path.Combine(diagRoot, "sentinels", "session-session-n-2.v1.json");
            CrashSentinel.MarkCleanShutdown(s2Path, "session-n-2");

            DateTime t2 = t1.AddMinutes(10);
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t2, new CrashSentinelContext("Battle", "gameplay"),
                "session-overlap-a", DefaultBuild(), (4001, 4001L), LiveProbe, out _);
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t2.AddMinutes(1), new CrashSentinelContext("Battle", "gameplay"),
                "session-overlap-b", DefaultBuild(), (4002, 4002L), LiveProbe, out _);

            string sharedDir = Directory.CreateDirectory(Path.Combine(crashRoot, "Crash_ambiguous")).FullName;
            string sharedDump = Path.Combine(sharedDir, "crash.dmp");
            File.WriteAllText(sharedDump, "AMBIGUOUS");
            File.SetLastWriteTimeUtc(sharedDump, t2.AddMinutes(3));

            // Corrupt ledger must defer retiring overlapping contenders.
            string ledgerPath = Path.Combine(diagRoot, "native-crash-ledger.v1.json");
            File.WriteAllText(ledgerPath, "{corrupt");
            bool emittedCorrupt = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t2.AddMinutes(5), new CrashSentinelContext("Start", "startup"),
                "session-overlap-c", DefaultBuild(), (4003, 4003L), ExitedProbe, out _);
            Assert.That(emittedCorrupt, Is.False);
            Assert.That(capture.Events, Is.Empty);

            // Delete corrupt ledger -> both overlapping sessions downgrade to unclean_exit.
            File.Delete(ledgerPath);
            string sCPath = Path.Combine(diagRoot, "sentinels", "session-session-overlap-c.v1.json");
            CrashSentinel.MarkCleanShutdown(sCPath, "session-overlap-c");
            bool emittedResolved = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t2.AddMinutes(6), new CrashSentinelContext("Start", "startup"),
                "session-overlap-d", DefaultBuild(), (4004, 4004L), ExitedProbe, out _);
            Assert.That(emittedResolved, Is.True);
            Assert.That(capture.Events, Has.Count.EqualTo(2));
            Assert.That(capture.Events.All(e => (string)e.Data["crash_kind"] == "unclean_exit"), Is.True);
        }

        [Test]
        public void LockContentionAndProviderRejection_PreservePendingForRetry()
        {
            string diagRoot = Path.Combine(tempDir, "diag-retry");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes-retry")).FullName;
            DateTime t1 = new DateTime(2025, 6, 1, 16, 0, 0, DateTimeKind.Utc);

            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1, new CrashSentinelContext("Battle", "gameplay"),
                "session-r-1", DefaultBuild(), (5001, 5001L), ExitedProbe, out _);

            using (var peerLock = new FileStream(
                Path.Combine(diagRoot, "crash-sentinel.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                bool contended = CrashSentinel.ProcessStartup(
                    diagRoot, crashRoot, t1.AddMinutes(1), new CrashSentinelContext("Start", "startup"),
                    "session-r-contended", DefaultBuild(), (5002, 5002L), ExitedProbe, out bool deferred);
                Assert.That(contended, Is.False);
                Assert.That(deferred, Is.True);
                Assert.That(capture.Events, Is.Empty);
            }
            CrashSentinel.MarkCleanShutdown(
                Path.Combine(diagRoot, "sentinels", "session-session-r-contended.v1.json"),
                "session-r-contended");

            capture.AcceptEvents = false;
            bool rejected = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(2), new CrashSentinelContext("Start", "startup"),
                "session-r-2", DefaultBuild(), (5003, 5003L), ExitedProbe, out bool deferredAfterReject);
            Assert.That(rejected, Is.False);
            Assert.That(deferredAfterReject, Is.True);
            string pendingDir = Path.Combine(diagRoot, "pending-crashes");
            Assert.That(Directory.GetFiles(pendingDir, "crash-*.v1.json"), Has.Length.EqualTo(1));

            CrashSentinel.MarkCleanShutdown(
                Path.Combine(diagRoot, "sentinels", "session-session-r-2.v1.json"),
                "session-r-2");
            capture.AcceptEvents = true;
            bool retried = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(3), new CrashSentinelContext("Start", "startup"),
                "session-r-3", DefaultBuild(), (5004, 5004L), ExitedProbe, out _);
            Assert.That(retried, Is.True);
            Assert.That(capture.Events, Has.Count.EqualTo(1));
            Assert.That(Directory.GetFiles(pendingDir, "crash-*.v1.json"), Is.Empty);
        }

        [Test]
        public void FeedbackSubmissionService_EntersAndExitsFeedbackSubmitPhaseAutomatically()
        {
            string diagRoot = Path.Combine(tempDir, "diag-feedback");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes-feedback")).FullName;
            DateTime t1 = new DateTime(2025, 6, 1, 17, 0, 0, DateTimeKind.Utc);

            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1, new CrashSentinelContext("Start", "gameplay"),
                "session-fb-1", DefaultBuild(), (6001, 6001L), ExitedProbe, out _);

            string sentinelPath = Path.Combine(diagRoot, "sentinels", "session-session-fb-1.v1.json");
            string phaseDuringCollect = null;
            string originalUrl = AnalyticsConfig.ServerUrl;
            string originalSecret = AnalyticsConfig.Secret;
            string originalUploadSecret = AnalyticsConfig.UploadSecret;
            string originalAppId = AnalyticsConfig.AppId;
            string queueKey = "zgs_crash_sentinel_fb_" + Guid.NewGuid().ToString("N");
            string isolatedFeedbackDir = Path.Combine(tempDir, "feedback-queue");
            FieldInfo dirField = typeof(FeedbackUploadQueue).GetField("_feedbackDirectoryOverride", StaticNonPublic);
            FieldInfo keyField = typeof(FeedbackUploadQueue).GetField("_queueKeyOverride", StaticNonPublic);
            FieldInfo pendingField = typeof(FeedbackUploadQueue).GetField("_pendingUploads", StaticNonPublic);
            FieldInfo bgField = typeof(FeedbackUploadQueue).GetField("_backgroundRunning", StaticNonPublic);
            try
            {
                dirField?.SetValue(null, isolatedFeedbackDir);
                keyField?.SetValue(null, queueKey);
                pendingField?.SetValue(null, null);
                bgField?.SetValue(null, true);
                FeedbackUploadQueue.Initialize();

                AnalyticsConfig.ServerUrl = "https://example.invalid";
                AnalyticsConfig.Secret = "test-secret";
                AnalyticsConfig.UploadSecret = "test-upload-secret";
                AnalyticsConfig.AppId = "TEST";

                var request = new FeedbackSubmissionRequest
                {
                    UserMessage = "Freeze on send",
                    Contributors = new IFeedbackPackageContributor[]
                    {
                        new PhaseInspectingContributor(() =>
                        {
                            var onDisk = JsonUtility.FromJson<CrashSentinel.SessionSentinelRecord>(
                                File.ReadAllText(sentinelPath));
                            phaseDuringCollect = onDisk.lastPhase;
                        })
                    }
                };

                IEnumerator routine = FeedbackSubmissionService.Submit(request, _ => { });
                while (routine.MoveNext()) { }
            }
            finally
            {
                FeedbackUploadQueue.ClearQueue();
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.Save();
                dirField?.SetValue(null, null);
                keyField?.SetValue(null, null);
                pendingField?.SetValue(null, null);
                bgField?.SetValue(null, false);
                AnalyticsConfig.ServerUrl = originalUrl;
                AnalyticsConfig.Secret = originalSecret;
                AnalyticsConfig.UploadSecret = originalUploadSecret;
                AnalyticsConfig.AppId = originalAppId;
            }

            Assert.That(phaseDuringCollect, Is.EqualTo("feedback-submit"),
                "FeedbackSubmissionService must flush feedback-submit before contributors/zip run");
            var afterDisk = JsonUtility.FromJson<CrashSentinel.SessionSentinelRecord>(
                File.ReadAllText(sentinelPath));
            Assert.That(afterDisk.lastPhase, Is.Not.EqualTo("feedback-submit"),
                "FeedbackSubmissionService finally block must clear feedback-submit phase");
        }

        [Test]
        public void Tick_ThrottlesPassiveContextPollingToOneHzWhileHonoringDirtyAndHeartbeat()
        {
            int providerCalls = 0;
            string currentRoom = "Hub";
            CrashSentinel.Configure(new CrashSentinelOptions
            {
                HeartbeatSeconds = 5,
                ContextProvider = () =>
                {
                    providerCalls++;
                    return new CrashSentinelContext(
                        "Game",
                        "gameplay",
                        new[] { CrashSentinelCustomField.String("previous_room", currentRoom) });
                }
            });

            string diagRoot = Path.Combine(tempDir, "diag-tick");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes-tick")).FullName;
            DateTime t1 = new DateTime(2025, 6, 1, 18, 0, 0, DateTimeKind.Utc);

            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1, new CrashSentinelContext("Game", "gameplay"),
                "session-tick-1", DefaultBuild(), (7001, 7001L), ExitedProbe, out _);

            string sentinelPath = Path.Combine(diagRoot, "sentinels", "session-session-tick-1.v1.json");
            Assert.That(providerCalls, Is.EqualTo(0));

            // First tick initializes poll and heartbeat windows.
            CrashSentinel.Tick(10.0d);
            Assert.That(providerCalls, Is.EqualTo(1));

            // Non-finite values must be ignored without poisoning subsequent ticks.
            CrashSentinel.Tick(double.NaN);
            CrashSentinel.Tick(double.PositiveInfinity);
            CrashSentinel.Tick(double.NegativeInfinity);
            Assert.That(providerCalls, Is.EqualTo(1));

            // 120 rapid frames within < 1.0s skip passive ContextProvider polling completely.
            for (int i = 1; i <= 120; i++)
                CrashSentinel.Tick(10.0d + (i * 0.008d));
            Assert.That(providerCalls, Is.EqualTo(1));

            // NotifyContextChanged(persistImmediately: false) flushes on the very next sub-second tick.
            currentRoom = "Room_Dirty";
            CrashSentinel.NotifyContextChanged(persistImmediately: false);
            CrashSentinel.Tick(10.97d);
            Assert.That(providerCalls, Is.EqualTo(2));
            var afterDirty = JsonUtility.FromJson<CrashSentinel.SessionSentinelRecord>(File.ReadAllText(sentinelPath));
            Assert.That(afterDirty.customFields.Single(f => f.key == "previous_room").stringValue, Is.EqualTo("Room_Dirty"));

            // Sub-second ticks after dirty flush stay throttled.
            CrashSentinel.Tick(11.50d);
            Assert.That(providerCalls, Is.EqualTo(2));

            // Passive change without NotifyContextChanged is picked up once >= 1.0s elapses.
            currentRoom = "Room_Passive";
            CrashSentinel.Tick(11.98d);
            Assert.That(providerCalls, Is.EqualTo(3));
            var afterPassive = JsonUtility.FromJson<CrashSentinel.SessionSentinelRecord>(File.ReadAllText(sentinelPath));
            Assert.That(afterPassive.customFields.Single(f => f.key == "previous_room").stringValue, Is.EqualTo("Room_Passive"));

            // Non-monotonic clock reset polls cleanly and clamps nextHeartbeat so heartbeats do not starve.
            CrashSentinel.Tick(5.0d);
            Assert.That(providerCalls, Is.EqualTo(4));
            // Clamped nextHeartbeat is 5.0 + 5 = 10.0 (not stale 16.98); sub-second tick at 10.1 after 9.7 must fire heartbeat.
            CrashSentinel.Tick(9.7d);
            Assert.That(providerCalls, Is.EqualTo(5));
            CrashSentinel.Tick(10.1d);
            Assert.That(providerCalls, Is.EqualTo(6));

            // EnterTransientPhase(persistImmediately: false) also wakes on the next sub-second tick.
            CrashSentinel.EnterTransientPhase("feedback-submit", persistImmediately: false);
            CrashSentinel.Tick(10.2d);
            Assert.That(providerCalls, Is.EqualTo(7));
            var afterTransient = JsonUtility.FromJson<CrashSentinel.SessionSentinelRecord>(File.ReadAllText(sentinelPath));
            Assert.That(afterTransient.lastPhase, Is.EqualTo("feedback-submit"));

            // Heartbeat expiry (10.2 + 5 = 15.2) bypasses the 1 Hz poll gate even < 1.0s after a poll at 14.8s.
            CrashSentinel.Tick(14.8d);
            Assert.That(providerCalls, Is.EqualTo(8));
            CrashSentinel.Tick(15.3d);
            Assert.That(providerCalls, Is.EqualTo(9));
        }

        private sealed class PhaseInspectingContributor : IFeedbackPackageContributor
        {
            private readonly Action onCollect;
            public PhaseInspectingContributor(Action onCollect) => this.onCollect = onCollect;
            public void Collect(FeedbackPackageContext context, FeedbackPackageCollector collector) => onCollect();
        }

        private static CrashSentinelBuildInfo DefaultBuild() =>
            new("1.0.0", "rev-1", "2025-06-01T00:00:00Z", "WindowsPlayer", "Direct3D11");

        private static CrashSentinelProcessLiveness ExitedProbe(int _, long __, int ___, long ____) =>
            CrashSentinelProcessLiveness.ConfirmedExited;

        private static CrashSentinelProcessLiveness LiveProbe(int _, long __, int ___, long ____) =>
            CrashSentinelProcessLiveness.Live;

        private static void AssertNoLeak(string value, string secret)
        {
            if (string.IsNullOrEmpty(value))
                return;
            StringAssert.DoesNotContain("C:\\", value);
            StringAssert.DoesNotContain("C:_", value);
            Assert.That(value, Does.Not.Contain(secret).IgnoreCase);
        }

        private sealed class CapturedEvent
        {
            public string Name;
            public Dictionary<string, object> Data;
            public AnalyticsEventOptions Options;
        }

        private sealed class CaptureProvider : IAnalyticsEnqueueProvider, IAnalyticsFlushProvider
        {
            public bool AcceptEvents = true;
            public readonly List<CapturedEvent> Events = new();

            public bool TryLogEvent(string name, Dictionary<string, object> data, AnalyticsEventOptions options)
            {
                if (!AcceptEvents)
                    return false;
                Events.Add(new CapturedEvent
                {
                    Name = name,
                    Data = data != null ? new Dictionary<string, object>(data) : new Dictionary<string, object>(),
                    Options = options
                });
                return true;
            }

            public void Initialize(string id) { }
            public void LogEvent(string name, Dictionary<string, object> data = null) { }
            public void SetUserProperty(string key, object value) { }
            public void TrackScreen(string name) { }
            public void LogError(string error, string stack) { }
            public void Flush() { }
        }
    }
}
