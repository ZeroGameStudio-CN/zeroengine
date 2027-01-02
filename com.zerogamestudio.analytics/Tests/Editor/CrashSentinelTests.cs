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
                $"\"nativeCrashSummarySource\":\"AliceSource\",\"nativeCrashParseStatus\":\"AliceStatus\"," +
                $"\"nativeCrashAccessKind\":\"AliceAccess\",\"nativeCrashModuleVersion\":\"AliceVer\"," +
                $"\"nativeCrashModuleRva\":\"0xAliceRva\"," +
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
            Assert.That(sanitized.Data["native_crash_summary_source"], Is.EqualTo("unknown"));
            Assert.That(sanitized.Data["native_crash_parse_status"], Is.EqualTo("unknown"));
            Assert.That(sanitized.Data["native_crash_access_kind"], Is.EqualTo(string.Empty));
            Assert.That(sanitized.Data["native_crash_module_version"], Is.EqualTo(string.Empty));
            Assert.That(sanitized.Data["native_crash_module_rva"], Is.EqualTo(string.Empty));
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

        [Test]
        public void MinidumpSummaryParser_ExtractsCodeModuleAccessVersionRvaAndProtectsPrivacy()
        {
            string driverDump = Path.Combine(tempDir, "driver-x64.dmp");
            WriteSyntheticMinidump(
                driverDump,
                architecture: 9,
                exceptionCode: 0xC0000005u,
                exceptionAddress: 0x00007FF812352AB4UL,
                numberParameters: 2,
                info0: 0UL,
                modules: new[]
                {
                    new SyntheticModule(0x00007FF812340000UL, 0x00100000u,
                        @"C:\Windows\System32\DriverStore\FileRepository\u0375580.inf_amd64_abcd\atidxx64.dll",
                        27, 20, 1034, 6),
                    new SyntheticModule(0x00007FF820000000UL, 0x00200000u,
                        @"D:\SteamLibrary\steamapps\common\POB\UnityPlayer.dll",
                        6000, 7, 0, 1)
                });

            Assert.That(
                CrashSentinel.TryParseWindowsMinidumpSummary(driverDump, @"D:\SteamLibrary\steamapps\common\POB", out CrashSentinelMinidumpSummary driver),
                Is.True);
            Assert.That(driver.Parsed, Is.True);
            Assert.That(driver.ParseStatus, Is.EqualTo("ok"));
            Assert.That(driver.Architecture, Is.EqualTo("x64"));
            Assert.That(driver.ExceptionCode, Is.EqualTo("0xc0000005"));
            Assert.That(driver.CrashReason, Is.EqualTo("access-violation"));
            Assert.That(driver.AccessKind, Is.EqualTo("read"));
            Assert.That(driver.ModuleName, Is.EqualTo("atidxx64.dll"));
            Assert.That(driver.ModuleOrigin, Is.EqualTo("windows-driver"));
            Assert.That(driver.ModuleHash, Does.Match("^[0-9a-f]{8}$"));
            Assert.That(driver.ModuleVersion, Is.EqualTo("27.20.1034.6"));
            Assert.That(driver.ModuleRva, Is.EqualTo("0x12ab4"));

            // 32-bit write AV in user directory must redact module name and never leak username or path.
            string userDump = Path.Combine(tempDir, "user-x86.dmp");
            WriteSyntheticMinidump(
                userDump,
                architecture: 0,
                exceptionCode: 0xC0000005u,
                exceptionAddress: 0x10004321UL,
                numberParameters: 2,
                info0: 1UL,
                modules: new[]
                {
                    new SyntheticModule(0x10000000UL, 0x00020000u,
                        @"C:\Users\Alice\AppData\Local\InjectedHook.dll",
                        1, 2, 3, 4)
                });

            Assert.That(
                CrashSentinel.TryParseWindowsMinidumpSummary(userDump, @"D:\Games\POB", out CrashSentinelMinidumpSummary userMod),
                Is.True);
            Assert.That(userMod.ParseStatus, Is.EqualTo("ok"));
            Assert.That(userMod.Architecture, Is.EqualTo("x86"));
            Assert.That(userMod.AccessKind, Is.EqualTo("write"));
            Assert.That(userMod.ModuleName, Is.EqualTo("other-module"));
            Assert.That(userMod.ModuleOrigin, Is.EqualTo("user-dir"));
            Assert.That(userMod.ModuleHash, Does.Match("^[0-9a-f]{8}$"));
            Assert.That(userMod.ModuleRva, Is.EqualTo("0x4321"));
            AssertNoLeak(userMod.ModuleName, "Alice");
            AssertNoLeak(userMod.ModuleOrigin, "Alice");
            AssertNoLeak(userMod.ModuleHash, "Alice");

            // Execute AV with PC outside any module -> partial summary preserving exception code & access kind.
            string execDump = Path.Combine(tempDir, "exec-unmatched.dmp");
            WriteSyntheticMinidump(
                execDump,
                architecture: 9,
                exceptionCode: 0xC0000005u,
                exceptionAddress: 0x0000000000000000UL,
                numberParameters: 2,
                info0: 8UL,
                modules: new[]
                {
                    new SyntheticModule(0x00007FF812340000UL, 0x00100000u, @"C:\Windows\System32\ntdll.dll", 10, 0, 19041, 1)
                });

            Assert.That(
                CrashSentinel.TryParseWindowsMinidumpSummary(execDump, string.Empty, out CrashSentinelMinidumpSummary execSummary),
                Is.True);
            Assert.That(execSummary.ParseStatus, Is.EqualTo("partial"));
            Assert.That(execSummary.ExceptionCode, Is.EqualTo("0xc0000005"));
            Assert.That(execSummary.AccessKind, Is.EqualTo("execute"));
            Assert.That(execSummary.ModuleName, Is.EqualTo("unknown"));
            Assert.That(execSummary.ModuleRva, Is.EqualTo(string.Empty));

            // Overlapping modules fail closed to partial without guessing module or RVA.
            string overlapDump = Path.Combine(tempDir, "overlap.dmp");
            WriteSyntheticMinidump(
                overlapDump,
                architecture: 9,
                exceptionCode: 0xC00000FDu,
                exceptionAddress: 0x00007FF812345000UL,
                numberParameters: 0,
                info0: 0UL,
                modules: new[]
                {
                    new SyntheticModule(0x00007FF812340000UL, 0x00100000u, @"C:\Windows\System32\ntdll.dll", 10, 0, 19041, 1),
                    new SyntheticModule(0x00007FF812344000UL, 0x00010000u, @"C:\Windows\System32\kernelbase.dll", 10, 0, 19041, 1)
                });

            Assert.That(
                CrashSentinel.TryParseWindowsMinidumpSummary(overlapDump, string.Empty, out CrashSentinelMinidumpSummary overlap),
                Is.True);
            Assert.That(overlap.ParseStatus, Is.EqualTo("partial"));
            Assert.That(overlap.CrashReason, Is.EqualTo("stack-overflow"));
            Assert.That(overlap.AccessKind, Is.EqualTo(string.Empty));
            Assert.That(overlap.ModuleName, Is.EqualTo("unknown"));
            Assert.That(overlap.ModuleRva, Is.EqualTo(string.Empty));
        }

        [Test]
        public void MinidumpSummaryParser_FailsClosedOnInvalidCorruptTruncatedAndMissingExceptionStream()
        {
            string badHeader = Path.Combine(tempDir, "bad-header.dmp");
            File.WriteAllText(badHeader, "NOT_A_MINIDUMP_HEADER_AT_ALL_0123456789");
            Assert.That(CrashSentinel.TryParseWindowsMinidumpSummary(badHeader, string.Empty, out var badRes), Is.False);
            Assert.That(badRes.ParseStatus, Is.EqualTo("invalid_header"));

            string noException = Path.Combine(tempDir, "no-exception.dmp");
            WriteSyntheticMinidump(
                noException,
                architecture: 9,
                includeExceptionStream: false,
                modules: new[]
                {
                    new SyntheticModule(0x00007FF812340000UL, 0x00100000u, @"C:\Windows\System32\ntdll.dll", 10, 0, 19041, 1)
                });
            Assert.That(CrashSentinel.TryParseWindowsMinidumpSummary(noException, string.Empty, out var noExcRes), Is.False);
            Assert.That(noExcRes.ParseStatus, Is.EqualTo("no_exception_stream"));
            Assert.That(noExcRes.Architecture, Is.EqualTo("x64"));

            string truncated = Path.Combine(tempDir, "truncated.dmp");
            WriteSyntheticMinidump(
                truncated,
                architecture: 9,
                exceptionCode: 0xC0000005u,
                exceptionAddress: 0x00007FF812341000UL,
                modules: new[]
                {
                    new SyntheticModule(0x00007FF812340000UL, 0x00100000u, @"C:\Windows\System32\ntdll.dll", 10, 0, 19041, 1)
                });
            byte[] fullBytes = File.ReadAllBytes(truncated);
            File.WriteAllBytes(truncated, fullBytes.Take(64).ToArray());
            Assert.That(CrashSentinel.TryParseWindowsMinidumpSummary(truncated, string.Empty, out var truncRes), Is.False);
            Assert.That(truncRes.ParseStatus, Is.EqualTo("corrupt"));

            Assert.That(
                CrashSentinel.TryParseWindowsMinidumpSummary(Path.Combine(tempDir, "missing.dmp"), string.Empty, out var missingRes),
                Is.False);
            Assert.That(missingRes.ParseStatus, Is.EqualTo("unavailable"));
        }

        [Test]
        public void NativeCrashAttribution_FallsBackToMinidumpWithoutErrorLogAndPreservesErrorLogPriority()
        {
            string diagRoot = Path.Combine(tempDir, "diag-minidump");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes-minidump")).FullName;
            CrashSentinel.SetGameInstallDirForTests(@"D:\Games\POB");
            DateTime t1 = new DateTime(2025, 7, 1, 12, 0, 0, DateTimeKind.Utc);

            // 1. Dump-only crash folder (no error.log) -> attributes via minidump.
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1, new CrashSentinelContext("POBGameScene", "startup"),
                "session-dmp-1", DefaultBuild(), (8001, 8001L), ExitedProbe, out _);

            string dmpOnlyDir = Directory.CreateDirectory(Path.Combine(crashRoot, "Crash_dump_only")).FullName;
            string dmpOnlyPath = Path.Combine(dmpOnlyDir, "crash.dmp");
            WriteSyntheticMinidump(
                dmpOnlyPath,
                architecture: 9,
                exceptionCode: 0xC0000005u,
                exceptionAddress: 0x00007FF850012340UL,
                numberParameters: 2,
                info0: 0UL,
                modules: new[]
                {
                    new SyntheticModule(0x00007FF850000000UL, 0x00080000u,
                        @"D:\Games\POB\UnityPlayer.dll", 6000, 7, 0, 1)
                });
            File.SetLastWriteTimeUtc(dmpOnlyPath, t1.AddMinutes(2));

            bool emittedDumpOnly = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(5), new CrashSentinelContext("Start", "startup"),
                "session-dmp-2", DefaultBuild(), (8002, 8002L), ExitedProbe, out _);

            Assert.That(emittedDumpOnly, Is.True);
            CapturedEvent evDumpOnly = capture.Events.Single();
            Assert.That(evDumpOnly.Data["crash_kind"], Is.EqualTo("native_crash"));
            Assert.That(evDumpOnly.Data["native_crash_has_dump"], Is.EqualTo(true));
            Assert.That(evDumpOnly.Data["native_crash_has_error_log"], Is.EqualTo(false));
            Assert.That(evDumpOnly.Data["native_crash_summary_source"], Is.EqualTo("minidump"));
            Assert.That(evDumpOnly.Data["native_crash_parse_status"], Is.EqualTo("ok"));
            Assert.That(evDumpOnly.Data["native_crash_code"], Is.EqualTo("0xc0000005"));
            Assert.That(evDumpOnly.Data["native_crash_reason"], Is.EqualTo("access-violation"));
            Assert.That(evDumpOnly.Data["native_crash_access_kind"], Is.EqualTo("read"));
            Assert.That(evDumpOnly.Data["native_crash_module"], Is.EqualTo("UnityPlayer.dll"));
            Assert.That(evDumpOnly.Data["native_crash_module_origin"], Is.EqualTo("game-dir"));
            Assert.That(evDumpOnly.Data["native_crash_module_version"], Is.EqualTo("6000.7.0.1"));
            Assert.That(evDumpOnly.Data["native_crash_module_rva"], Is.EqualTo("0x12340"));

            // 2. Both error.log and crash.dmp -> error.log keeps priority while minidump complements access/version/RVA.
            capture.Events.Clear();
            string bothDir = Directory.CreateDirectory(Path.Combine(crashRoot, "Crash_both")).FullName;
            string bothDumpPath = Path.Combine(bothDir, "crash.dmp");
            string bothLogPath = Path.Combine(bothDir, "error.log");
            WriteSyntheticMinidump(
                bothDumpPath,
                architecture: 9,
                exceptionCode: 0xC0000005u,
                exceptionAddress: 0x00007FF860000500UL,
                numberParameters: 2,
                info0: 1UL,
                modules: new[]
                {
                    new SyntheticModule(0x00007FF860000000UL, 0x00040000u,
                        @"C:\Windows\System32\d3d11.dll", 10, 0, 19041, 4355)
                });
            File.WriteAllText(bothLogPath,
                @"C:\Windows\System32\d3d11.dll caused an Access Violation (0xc0000005)" + "\n");
            File.SetLastWriteTimeUtc(bothDumpPath, t1.AddMinutes(6));
            File.SetLastWriteTimeUtc(bothLogPath, t1.AddMinutes(6));

            bool emittedBoth = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(10), new CrashSentinelContext("Start", "startup"),
                "session-dmp-3", DefaultBuild(), (8003, 8003L), ExitedProbe, out _);

            Assert.That(emittedBoth, Is.True);
            CapturedEvent evBoth = capture.Events.Single();
            Assert.That(evBoth.Data["native_crash_summary_source"], Is.EqualTo("error_log+minidump"));
            Assert.That(evBoth.Data["native_crash_parse_status"], Is.EqualTo("ok"));
            Assert.That(evBoth.Data["native_crash_module"], Is.EqualTo("d3d11.dll"));
            Assert.That(evBoth.Data["native_crash_access_kind"], Is.EqualTo("write"));
            Assert.That(evBoth.Data["native_crash_module_version"], Is.EqualTo("10.0.19041.4355"));
            Assert.That(evBoth.Data["native_crash_module_rva"], Is.EqualTo("0x500"));
        }

        [Test]
        public void TryParseWindowsMinidumpSummary_RejectsZeroBaseModuleAndHeaderOverlappingExceptionStream()
        {
            // 1. Zero BaseOfImage must never leak raw absolute ExceptionAddress as ModuleRva.
            string zeroBaseDump = Path.Combine(tempDir, "zero_base.dmp");
            WriteSyntheticMinidump(
                zeroBaseDump,
                exceptionCode: 0xC0000005u,
                exceptionAddress: 0x00401234UL,
                modules: new[]
                {
                    new SyntheticModule(0UL, 0x00500000u, @"C:\Windows\System32\d3d11.dll", 10, 0, 19041, 1)
                });
            Assert.That(CrashSentinel.TryParseWindowsMinidumpSummary(zeroBaseDump, string.Empty, out CrashSentinelMinidumpSummary zeroSummary), Is.True);
            Assert.That(zeroSummary.ParseStatus, Is.EqualTo("partial"));
            Assert.That(zeroSummary.ModuleName, Is.EqualTo("unknown"));
            Assert.That(zeroSummary.ModuleRva, Is.EqualTo(string.Empty));

            // 2. Corrupted 168-byte file with ExceptionStream Rva=0 overlapping header/directory must fail closed.
            string overlapDump = Path.Combine(tempDir, "overlap_exc.dmp");
            var crafted = new byte[168];
            BitConverter.GetBytes(0x504D444Du).CopyTo(crafted, 0); // MDMP
            BitConverter.GetBytes(0x0000A793u).CopyTo(crafted, 4); // Version
            BitConverter.GetBytes(1u).CopyTo(crafted, 8);          // NumberOfStreams = 1
            BitConverter.GetBytes(32u).CopyTo(crafted, 12);        // StreamDirectoryRva = 32
            // Single directory entry at offset 32: ExceptionStream (6), DataSize=168, Rva=0
            BitConverter.GetBytes(6u).CopyTo(crafted, 32);
            BitConverter.GetBytes(168u).CopyTo(crafted, 36);
            BitConverter.GetBytes(0u).CopyTo(crafted, 40);
            File.WriteAllBytes(overlapDump, crafted);

            Assert.That(CrashSentinel.TryParseWindowsMinidumpSummary(overlapDump, string.Empty, out CrashSentinelMinidumpSummary overlapSummary), Is.False);
            Assert.That(overlapSummary.Parsed, Is.False);
            Assert.That(overlapSummary.ParseStatus, Is.EqualTo("corrupt"));
            Assert.That(overlapSummary.ExceptionCode, Is.EqualTo("unknown"));
        }

        [Test]
        public void ResolveFaultModule_CanonicalizesTraversalAndMatchesExtensionsInvariantOfLocale()
        {
            // Dot-dot traversal out of gameInstallDir must not classify as game-dir or expose filename.
            CrashSentinel.ResolveFaultModule(
                @"C:\Game\..\Users\Alice\Alice.dll",
                @"C:\Game",
                out string modName,
                out string modOrigin,
                out string modHash);
            Assert.That(modOrigin, Is.EqualTo("user-dir"));
            Assert.That(modName, Is.EqualTo("other-module"));
            Assert.That(modHash, Has.Length.EqualTo(8));
            AssertNoLeak(modName, "Alice");

            // UNC traversal and drive-relative paths must fail closed and redact untrusted DLL names.
            CrashSentinel.ResolveFaultModule(
                @"\\server\share\..\..\Windows\System32\Private.dll",
                @"C:\Game",
                out string uncName,
                out string uncOrigin,
                out _);
            Assert.That(uncOrigin, Is.EqualTo("unknown"));
            Assert.That(uncName, Is.EqualTo("other-module"));
            AssertNoLeak(uncName, "Private");

            CrashSentinel.ResolveFaultModule(
                @"C:Games\POB\Private.dll",
                @"C:\Games\POB",
                out string driveRelName,
                out string driveRelOrigin,
                out _);
            Assert.That(driveRelOrigin, Is.EqualTo("unknown"));
            Assert.That(driveRelName, Is.EqualTo("other-module"));
            AssertNoLeak(driveRelName, "Private");

            CrashSentinel.ResolveFaultModule(
                @"\\?\UNC\server\share\..\..\Windows\System32\Private.dll",
                @"C:\Games\POB",
                out string extUncName,
                out string extUncOrigin,
                out _);
            Assert.That(extUncOrigin, Is.EqualTo("unknown"));
            Assert.That(extUncName, Is.EqualTo("other-module"));
            AssertNoLeak(extUncName, "Private");

            CrashSentinel.ResolveFaultModule(
                @"\\?\C:\Games\POB\GameNative.dll",
                @"C:\Games\POB",
                out string extLocalName,
                out string extLocalOrigin,
                out _);
            Assert.That(extLocalOrigin, Is.EqualTo("game-dir"));
            Assert.That(extLocalName, Is.EqualTo("GameNative.dll"));

            // Turkish locale (tr-TR) must not break ASCII extension matching (.IME).
            var previousCulture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
                CrashSentinel.ResolveFaultModule(
                    @"C:\Windows\System32\sample.IME",
                    @"C:\Game",
                    out string imeName,
                    out string imeOrigin,
                    out _);
                Assert.That(imeOrigin, Is.EqualTo("windows-system"));
                Assert.That(imeName, Is.EqualTo("sample.IME"));
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = previousCulture;
            }
        }

        [Test]
        public void ProcessStartup_DoesNotMergeDifferentRedactedModulesOrMismatchedExceptionReasons()
        {
            string diagRoot = Path.Combine(tempDir, "diag-mismatch");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes-mismatch")).FullName;
            DateTime t1 = new DateTime(2025, 7, 2, 12, 0, 0, DateTimeKind.Utc);
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1, new CrashSentinelContext("Start", "startup"),
                "session-mis-1", DefaultBuild(), (8101, 8101L), ExitedProbe, out _);

            string crashDir = Directory.CreateDirectory(Path.Combine(crashRoot, "Crash_Mismatch")).FullName;
            string logPath = Path.Combine(crashDir, "error.log");
            string dumpPath = Path.Combine(crashDir, "crash.dmp");
            // error.log reports code (0xe0434352) with no parsed reason text (-> crashReason == "unknown")
            // and module AliceAlpha.dll (-> redacted "other-module", hash A).
            File.WriteAllText(
                logPath,
                "Exception (0xe0434352)\n" +
                @"in module C:\Users\Alice\AliceAlpha.dll at 0033:00007ff800001000" + "\n");
            // crash.dmp reports 0xc0000005 (access-violation) in BobBeta.dll (also "other-module", hash B).
            WriteSyntheticMinidump(
                dumpPath,
                exceptionCode: 0xC0000005u,
                exceptionAddress: 0x00007FF800000500UL,
                numberParameters: 2u,
                info0: 1UL,
                modules: new[]
                {
                    new SyntheticModule(0x00007FF800000000UL, 0x00100000u, @"C:\Users\Bob\BobBeta.dll", 1, 2, 3, 4)
                });
            File.SetLastWriteTimeUtc(logPath, t1.AddMinutes(2));
            File.SetLastWriteTimeUtc(dumpPath, t1.AddMinutes(2));

            bool emitted = CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddMinutes(5), new CrashSentinelContext("Start", "startup"),
                "session-mis-2", DefaultBuild(), (8102, 8102L), ExitedProbe, out _);

            Assert.That(emitted, Is.True);
            CapturedEvent ev = capture.Events.Single();
            Assert.That(ev.Data["native_crash_code"], Is.EqualTo("0xe0434352"));
            Assert.That(ev.Data["native_crash_reason"], Is.EqualTo("unknown"), "Mismatched dump code must not backfill access-violation");
            Assert.That(ev.Data["native_crash_access_kind"], Is.EqualTo(string.Empty));
            Assert.That(ev.Data["native_crash_module"], Is.EqualTo("other-module"));
            Assert.That(ev.Data["native_crash_module_version"], Is.EqualTo(string.Empty), "Different redacted DLLs must not merge version");
            Assert.That(ev.Data["native_crash_module_rva"], Is.EqualTo(string.Empty), "Different redacted DLLs must not merge RVA");
        }

        [Test]
        public void ClassifyPosixKillZeroResult_MapsLiveExitedAndRestrictedErrnos()
        {
            Assert.That(CrashSentinel.ClassifyPosixKillZeroResult(0, 0), Is.EqualTo(CrashSentinelProcessLiveness.Live));
            Assert.That(CrashSentinel.ClassifyPosixKillZeroResult(-1, 3), Is.EqualTo(CrashSentinelProcessLiveness.ConfirmedExited));
            Assert.That(CrashSentinel.ClassifyPosixKillZeroResult(-1, 1), Is.EqualTo(CrashSentinelProcessLiveness.Unknown));
            Assert.That(CrashSentinel.ClassifyPosixKillZeroResult(-1, 22), Is.EqualTo(CrashSentinelProcessLiveness.Unknown));
        }

        [Test]
        public void ProbeProcessLiveness_SourceGuardsAllNonWindowsIl2CppTargets()
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(CrashSentinel).Assembly);
            string harvestPath = pkg != null
                ? Path.Combine(pkg.resolvedPath, "Runtime", "Crash", "CrashSentinel.Harvest.cs")
                : Path.GetFullPath("Packages/com.zerogamestudio.analytics/Runtime/Crash/CrashSentinel.Harvest.cs");
            string source = File.ReadAllText(harvestPath);

            int probeIdx = source.IndexOf("public static CrashSentinelProcessLiveness ProbeProcessLiveness(", StringComparison.Ordinal);
            Assert.That(probeIdx, Is.GreaterThanOrEqualTo(0));
            string probeSection = source.Substring(probeIdx);

            int il2cppGuardIdx = probeSection.IndexOf("#if ENABLE_IL2CPP && !UNITY_EDITOR && !UNITY_STANDALONE_WIN", StringComparison.Ordinal);
            int posixProbeIdx = probeSection.IndexOf("ProbePosixProcessLiveness(previousPid, previousStartFileTimeUtc)", StringComparison.Ordinal);
            int managedFallbackIdx = probeSection.IndexOf("Process.GetProcessById(previousPid)", StringComparison.Ordinal);

            Assert.That(il2cppGuardIdx, Is.GreaterThan(0), "ProbeProcessLiveness must guard all non-Windows IL2CPP targets.");
            Assert.That(posixProbeIdx, Is.GreaterThan(il2cppGuardIdx), "POSIX IL2CPP must probe via libc kill(pid, 0).");
            Assert.That(managedFallbackIdx, Is.GreaterThan(posixProbeIdx), "Process.GetProcessById must only sit in the #else branch.");
            StringAssert.Contains("/usr/lib/libSystem.dylib", source, "macOS IL2CPP P/Invoke should target libSystem.dylib directly.");
            StringAssert.Contains("proc_pidinfo", source, "macOS IL2CPP should read process start time via proc_pidinfo.");
        }

        [Test]
        public void ParseDarwinProcBsdInfoStartFileTimeUtc_DecodesValidLayoutAndRejectsInvalidBuffers()
        {
            byte[] buf = new byte[136];
            ulong sec = 1735689600UL; // 2025-01-01T00:00:00Z
            ulong usec = 123456UL;
            Buffer.BlockCopy(BitConverter.GetBytes(sec), 0, buf, 120, 8);
            Buffer.BlockCopy(BitConverter.GetBytes(usec), 0, buf, 128, 8);

            long expected = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(123456L * 10L).ToFileTimeUtc();
            Assert.That(CrashSentinel.ParseDarwinProcBsdInfoStartFileTimeUtc(buf, 136), Is.EqualTo(expected));
            Assert.That(CrashSentinel.ParseDarwinProcBsdInfoStartFileTimeUtc(buf, 135), Is.EqualTo(0L));
            Assert.That(CrashSentinel.ParseDarwinProcBsdInfoStartFileTimeUtc(null, 136), Is.EqualTo(0L));

            Buffer.BlockCopy(BitConverter.GetBytes(1_000_000UL), 0, buf, 128, 8);
            Assert.That(CrashSentinel.ParseDarwinProcBsdInfoStartFileTimeUtc(buf, 136), Is.EqualTo(0L));
        }

        [Test]
        public void Harvest_CleansUpAncientOrphanSentinelWhenStartTimeUnavailableAndPidRecycled()
        {
            string diagRoot = Path.Combine(tempDir, "diag-recycled");
            string crashRoot = Directory.CreateDirectory(Path.Combine(tempDir, "crashes-recycled")).FullName;
            DateTime t1 = new DateTime(2025, 6, 1, 10, 0, 0, DateTimeKind.Utc);

            // Simulate a POSIX IL2CPP sentinel (processStartFileTimeUtc = 0) whose PID was later recycled by a live daemon.
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1, new CrashSentinelContext("Battle", "gameplay"),
                "session-recycled-1", DefaultBuild(), (7001, 0L), LiveProbe, out _);
            string oldSentinelPath = Path.Combine(diagRoot, "sentinels", "session-session-recycled-1.v1.json");
            Assert.That(File.Exists(oldSentinelPath), Is.True);

            // Within 1 day, a live PID probe keeps the sentinel untouched (fail-closed).
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddDays(1), new CrashSentinelContext("Start", "startup"),
                "session-recycled-2", DefaultBuild(), (7002, 0L), LiveProbe, out _);
            Assert.That(File.Exists(oldSentinelPath), Is.True);

            // After >7 days without a heartbeat and without start-time identity, prune the orphaned sentinel cleanly.
            CrashSentinel.ProcessStartup(
                diagRoot, crashRoot, t1.AddDays(8), new CrashSentinelContext("Start", "startup"),
                "session-recycled-3", DefaultBuild(), (7003, 0L), LiveProbe, out _);
            Assert.That(File.Exists(oldSentinelPath), Is.False);
            Assert.That(capture.Events, Is.Empty);
        }

        private readonly struct SyntheticModule
        {
            public readonly ulong BaseAddress;
            public readonly uint SizeOfImage;
            public readonly string Name;
            public readonly ushort Major;
            public readonly ushort Minor;
            public readonly ushort Build;
            public readonly ushort Revision;

            public SyntheticModule(
                ulong baseAddress,
                uint sizeOfImage,
                string name,
                ushort major,
                ushort minor,
                ushort build,
                ushort revision)
            {
                BaseAddress = baseAddress;
                SizeOfImage = sizeOfImage;
                Name = name;
                Major = major;
                Minor = minor;
                Build = build;
                Revision = revision;
            }
        }

        private static void WriteSyntheticMinidump(
            string path,
            ushort architecture = 9,
            uint exceptionCode = 0xC0000005u,
            ulong exceptionAddress = 0x00007FF800001000UL,
            uint numberParameters = 2u,
            ulong info0 = 0UL,
            bool includeExceptionStream = true,
            SyntheticModule[] modules = null)
        {
            modules ??= Array.Empty<SyntheticModule>();
            var streams = new List<(uint streamType, byte[] payload)>();

            var sysInfo = new byte[56];
            BitConverter.GetBytes(architecture).CopyTo(sysInfo, 0);
            streams.Add((7u, sysInfo));

            if (includeExceptionStream)
            {
                var exc = new byte[168];
                BitConverter.GetBytes(1234u).CopyTo(exc, 0); // ThreadId
                BitConverter.GetBytes(exceptionCode).CopyTo(exc, 8);
                BitConverter.GetBytes(exceptionAddress).CopyTo(exc, 24);
                BitConverter.GetBytes(numberParameters).CopyTo(exc, 32);
                BitConverter.GetBytes(info0).CopyTo(exc, 40);
                BitConverter.GetBytes(0xDEADBEEFCAFEBABEUL).CopyTo(exc, 48); // fault address must never leak
                streams.Add((6u, exc));
            }

            // Build strings blob placed after all stream payloads.
            int headerSize = 32;
            int dirSize = (streams.Count + 1) * 12;
            int moduleListSize = 4 + modules.Length * 108;
            int payloadStart = headerSize + dirSize;
            int cursor = payloadStart;

            var dirEntries = new List<(uint type, uint size, uint rva)>();
            foreach (var s in streams)
            {
                dirEntries.Add((s.streamType, (uint)s.payload.Length, (uint)cursor));
                cursor += s.payload.Length;
            }

            int moduleListRva = cursor;
            dirEntries.Add((4u, (uint)moduleListSize, (uint)moduleListRva));
            cursor += moduleListSize;

            var stringOffsets = new uint[modules.Length];
            var stringBlobs = new List<byte[]>();
            for (int i = 0; i < modules.Length; i++)
            {
                byte[] utf16 = System.Text.Encoding.Unicode.GetBytes(modules[i].Name);
                var blob = new byte[4 + utf16.Length + 2]; // uint32 byteLen + UTF16 + trailing NUL
                BitConverter.GetBytes((uint)utf16.Length).CopyTo(blob, 0);
                utf16.CopyTo(blob, 4);
                stringOffsets[i] = (uint)cursor;
                stringBlobs.Add(blob);
                cursor += blob.Length;
            }

            var moduleList = new byte[moduleListSize];
            BitConverter.GetBytes((uint)modules.Length).CopyTo(moduleList, 0);
            for (int i = 0; i < modules.Length; i++)
            {
                int off = 4 + i * 108;
                SyntheticModule m = modules[i];
                BitConverter.GetBytes(m.BaseAddress).CopyTo(moduleList, off + 0);
                BitConverter.GetBytes(m.SizeOfImage).CopyTo(moduleList, off + 8);
                BitConverter.GetBytes(stringOffsets[i]).CopyTo(moduleList, off + 20);
                BitConverter.GetBytes(0xFEEF04BDu).CopyTo(moduleList, off + 24); // dwSignature
                uint verMs = ((uint)m.Major << 16) | m.Minor;
                uint verLs = ((uint)m.Build << 16) | m.Revision;
                BitConverter.GetBytes(verMs).CopyTo(moduleList, off + 32);
                BitConverter.GetBytes(verLs).CopyTo(moduleList, off + 36);
            }

            using var ms = new MemoryStream(cursor);
            using var bw = new BinaryWriter(ms);
            // MINIDUMP_HEADER (32 bytes)
            bw.Write(0x504D444Du); // Signature "MDMP"
            bw.Write(0x0000A793u); // Version
            bw.Write((uint)dirEntries.Count);
            bw.Write((uint)headerSize);
            bw.Write(0u); // CheckSum
            bw.Write(1751371200u); // TimeDateStamp
            bw.Write(0UL); // Flags

            foreach (var d in dirEntries)
            {
                bw.Write(d.type);
                bw.Write(d.size);
                bw.Write(d.rva);
            }

            foreach (var s in streams)
                bw.Write(s.payload);

            bw.Write(moduleList);
            foreach (byte[] blob in stringBlobs)
                bw.Write(blob);

            File.WriteAllBytes(path, ms.ToArray());
        }

        [Test]
        public void MobileBackgroundPause_DoesNotEmitFalseUncleanExit_WhileForegroundCrashAndResumeStillHarvest()
        {
            string diagRoot = Path.Combine(tempDir, "diag-mobile-bg");
            DateTime t1 = new DateTime(2025, 6, 2, 10, 0, 0, DateTimeKind.Utc);
            long t1Ms = new DateTimeOffset(t1).ToUnixTimeMilliseconds();

            // 1) Session pauses to mobile background and is then killed by OS/swipe-away (no clean shutdown).
            CrashSentinel.ProcessStartup(
                diagRoot, null, t1, new CrashSentinelContext("Game", "gameplay"),
                "session-mobile-bg-1", DefaultBuild(), (3101, 0L), ExitedProbe, out _);
            string bgSentinelPath = Path.Combine(diagRoot, "sentinels", "session-session-mobile-bg-1.v1.json");
            Assert.That(File.Exists(bgSentinelPath), Is.True);

            // Desktop pause must NOT mark backgrounded.
            CrashSentinel.HandleApplicationPause(true, isMobilePlatform: false, nowUtcMsOverride: t1Ms + 1000);
            StringAssert.Contains("\"isBackgrounded\":false", File.ReadAllText(bgSentinelPath));

            // Mobile pause marks isBackgrounded=true on disk.
            CrashSentinel.HandleApplicationPause(true, isMobilePlatform: true, nowUtcMsOverride: t1Ms + 2000);
            StringAssert.Contains("\"isBackgrounded\":true", File.ReadAllText(bgSentinelPath));

            // Next launch harvests and deletes the backgrounded sentinel without emitting a false crash.
            bool emittedAfterBg = CrashSentinel.ProcessStartup(
                diagRoot, null, t1.AddMinutes(2), new CrashSentinelContext("Start", "startup"),
                "session-mobile-bg-2", DefaultBuild(), (3102, 0L), ExitedProbe, out _);
            Assert.That(emittedAfterBg, Is.False);
            Assert.That(capture.Events, Is.Empty);
            Assert.That(File.Exists(bgSentinelPath), Is.False);

            // 2) Session pauses to mobile background, then resumes to foreground, then crashes in foreground.
            CrashSentinel.HandleApplicationPause(true, isMobilePlatform: true, nowUtcMsOverride: t1Ms + 130_000);
            CrashSentinel.HandleApplicationPause(false, isMobilePlatform: true, nowUtcMsOverride: t1Ms + 140_000);
            string resumedPath = Path.Combine(diagRoot, "sentinels", "session-session-mobile-bg-2.v1.json");
            StringAssert.Contains("\"isBackgrounded\":false", File.ReadAllText(resumedPath));

            bool emittedAfterForegroundCrash = CrashSentinel.ProcessStartup(
                diagRoot, null, t1.AddMinutes(5), new CrashSentinelContext("Start", "startup"),
                "session-mobile-bg-3", DefaultBuild(), (3103, 0L), ExitedProbe, out _);
            Assert.That(emittedAfterForegroundCrash, Is.True);
            Assert.That(capture.Events, Has.Count.EqualTo(1));
            Assert.That(capture.Events[0].Name, Is.EqualTo("crash"));
            Assert.That(capture.Events[0].Data["crash_kind"], Is.EqualTo("unclean_exit"));
            Assert.That(capture.Events[0].Data["previous_session_id"], Is.EqualTo("session-mobile-bg-2"));
        }

        [Test]
        public void ClassifyIosSingleProcessLiveness_TreatsPriorSessionsAsConfirmedExitedAndCurrentStartIdentityAsLive()
        {
            Assert.That(
                CrashSentinel.ClassifyIosSingleProcessLiveness(previousPid: 4001, previousStartFileTimeUtc: 0L, currentPid: 4002, currentStartFileTimeUtc: 0L),
                Is.EqualTo(CrashSentinelProcessLiveness.ConfirmedExited));
            Assert.That(
                CrashSentinel.ClassifyIosSingleProcessLiveness(previousPid: 4002, previousStartFileTimeUtc: 0L, currentPid: 4002, currentStartFileTimeUtc: 0L),
                Is.EqualTo(CrashSentinelProcessLiveness.ConfirmedExited));
            Assert.That(
                CrashSentinel.ClassifyIosSingleProcessLiveness(previousPid: 0, previousStartFileTimeUtc: 0L, currentPid: 4002, currentStartFileTimeUtc: 0L),
                Is.EqualTo(CrashSentinelProcessLiveness.ConfirmedExited));
            Assert.That(
                CrashSentinel.ClassifyIosSingleProcessLiveness(previousPid: 4002, previousStartFileTimeUtc: 100L, currentPid: 4002, currentStartFileTimeUtc: 200L),
                Is.EqualTo(CrashSentinelProcessLiveness.ConfirmedExited));
            Assert.That(
                CrashSentinel.ClassifyIosSingleProcessLiveness(previousPid: 4002, previousStartFileTimeUtc: 200L, currentPid: 4002, currentStartFileTimeUtc: 200L),
                Is.EqualTo(CrashSentinelProcessLiveness.Live));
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
