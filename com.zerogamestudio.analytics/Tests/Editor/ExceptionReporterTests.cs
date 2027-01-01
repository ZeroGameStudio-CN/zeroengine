using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZGS.Analytics.Tests.Editor
{
    [TestFixture]
    public sealed class ExceptionReporterTests
    {
        private readonly List<(string EventName, Dictionary<string, object> Props, AnalyticsEventOptions Options)> _captured = new();
        private Func<string, bool> _acceptPredicate = _ => true;
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _captured.Clear();
            _acceptPredicate = _ => true;
            _tempDir = Path.Combine(Path.GetTempPath(), "zgs_exc_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            ExceptionPolicyStore.Reset();
            ExceptionReporter.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            ExceptionReporter.ResetForTests();
            ExceptionPolicyStore.Reset();
            AnalyticsBootstrap.ConfigureEventProperties(null);
            AnalyticsConfig.CodeRevision = null;
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        private ExceptionReportingOptions CreateOptions(
            string[] ownedPrefixes = null,
            string eventIdPrefix = "zgs.fatal.",
            string[] acceptedReplayPrefixes = null,
            bool enableLegacyUnpartitionedReplay = false)
        {
            return new ExceptionReportingOptions
            {
                OwnedFramePrefixes = ownedPrefixes ?? new[] { "POB.", "ZeroEngine.", "ZGS." },
                EventIdPrefix = eventIdPrefix,
                AcceptedReplayEventIdPrefixes = acceptedReplayPrefixes ?? new[] { "zgs.fatal." },
                EnableLegacyUnpartitionedReplay = enableLegacyUnpartitionedReplay,
                EventSink = (name, props, opts) =>
                {
                    bool accepted = _acceptPredicate(name);
                    if (accepted)
                        _captured.Add((name, new Dictionary<string, object>(props), opts));
                    return accepted;
                },
                FlushAction = () => { }
            };
        }

        [Test]
        public void VersionNormalizer_CanonicalizesSemverMatchingZeroOsCanonicalVersion()
        {
            // Exact parity vectors shared with Zero OS canonical_version.py (positive AND negative)
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("0.8.2", "EA 0.8.2"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("EA_0.8.2.0", "v0.8.2"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("0.8.1", "EA 0.8.1+steam"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("0.8.2", "EA 0.8.2+cs20818"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("0.8.2", "EA 0.8.2 cs:20818"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("0.7.9.8-a", "0.7.9.8_A"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("EA 0.8.2-hotfix1", "0.8.2-hf.1"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("1.2-rev2", "1.2-hotfix.2"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("1.2-fix1", "1.2-hotfix.1"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("1.2-sp2", "1.2-hotfix.2"));
            Assert.IsTrue(ExceptionVersionNormalizer.VersionsMatch("0.8.2-rc1", "EA 0.8.2-rc.1"));
            Assert.IsFalse(ExceptionVersionNormalizer.VersionsMatch("0.8.1", "0.8.2"));
            // R2-6 (F10): single-letter hotfix != prerelease; preview != pre; rev2 != base release!
            Assert.IsFalse(ExceptionVersionNormalizer.VersionsMatch("1.2-a", "1.2-alpha"));
            Assert.IsFalse(ExceptionVersionNormalizer.VersionsMatch("1.2-preview", "1.2-pre"));
            Assert.IsFalse(ExceptionVersionNormalizer.VersionsMatch("1.2-rev2", "1.2"));
            // R3-M4: Long 10-digit date core parts & >Int32 numeric suffix align 1:1 with Python canonical_version.py
            Assert.IsTrue(ExceptionVersionNormalizer.TryCanonicalizeSemver("1.2026122701.0", out string longDateCanon));
            Assert.AreEqual("1.2026122701", longDateCanon);
            Assert.IsTrue(ExceptionVersionNormalizer.TryCanonicalizeSemver("1.2-rc002147483648", out string bigRcCanon));
            Assert.AreEqual("1.2-rc.2147483648", bigRcCanon);
            // Bare unseparated letter suffix & dev/debug/non-ASCII labels rejected identically to Python
            Assert.IsFalse(ExceptionVersionNormalizer.TryCanonicalizeSemver("EA 0.7.9.8a", out _));
            Assert.IsFalse(ExceptionVersionNormalizer.TryCanonicalizeSemver("dev 0.8.2", out _));
            Assert.IsFalse(ExceptionVersionNormalizer.TryCanonicalizeSemver("EA 0.8.2-debug", out _));
            Assert.IsFalse(ExceptionVersionNormalizer.TryCanonicalizeSemver("v生产验收-D", out _));

            Assert.AreEqual("20818", ExceptionVersionNormalizer.NormalizeCodeRevision("cs:20818"));
            Assert.AreEqual("20818", ExceptionVersionNormalizer.NormalizeCodeRevision(" 20818 "));
            Assert.AreEqual("g:abc1234", ExceptionVersionNormalizer.NormalizeCodeRevision("g:abc1234"));
            Assert.AreEqual(string.Empty, ExceptionVersionNormalizer.NormalizeCodeRevision("unknown"));
            Assert.AreEqual(string.Empty, ExceptionVersionNormalizer.NormalizeCodeRevision("0"));
        }

        [Test]
        public void Reporter_SanitizesDeduplicatesEscalatesAndAttachesCodeRevision()
        {
            ExceptionReporter.Enable(CreateOptions());
            ExceptionReporter.ConfigureCodeRevision("cs:20818");
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId,
                _tempDir,
                isEditor: false,
                appVersion: "EA 0.8.2",
                codeRevision: "20818");

            const string stack =
                "System.Threading.CancellationTokenSource.ThrowObjectDisposedException ()\n" +
                "UnityEngine.Events.UnityEvent.Invoke ()\n" +
                "UnityEngine.UI.Button.Press ()\n" +
                "UnityEngine.EventSystems.ExecuteEvents.Execute ()\n" +
                "UnityEngine.InputSystem.InputAction.Perform ()\n" +
                "at POB.Portal.HoldControl () in C:\\Users\\player1\\POB\\Portal.cs:line 42";

            var first = ExceptionReporter.ReportForTests(
                "System.InvalidOperationException: failed in C:\\Users\\player1\\save.dat",
                stack,
                fatal: false,
                "CombatRoom");
            Assert.AreEqual(ExceptionSubmissionOutcome.Enqueued, first);

            for (int i = 2; i <= ExceptionReporter.DefaultRecurringReportThreshold; i++)
            {
                ExceptionReporter.ReportForTests("System.InvalidOperationException: dup", stack, fatal: false, "CombatRoom");
            }

            Assert.AreEqual(2, _captured.Count);
            Assert.AreEqual("20818", _captured[0].Props["code_revision"]);
            Assert.AreEqual(false, _captured[0].Props["recurring"]);
            StringAssert.Contains("POB.Portal.HoldControl", (string)_captured[0].Props["stack_top"]);
            StringAssert.DoesNotContain("C:\\Users\\player1", (string)_captured[0].Props["message"]);
            Assert.AreEqual(true, _captured[1].Props["recurring"]);
            Assert.AreEqual(ExceptionReporter.DefaultRecurringReportThreshold, _captured[1].Props["occurrence_count"]);
            Assert.IsTrue(_captured[1].Options.Durable);
        }

        [Test]
        public void WorkerFatalReplay_PreservesOriginalIdentityEnforcesAppOwnershipAndClamps64KiB()
        {
            var opts = CreateOptions(
                eventIdPrefix: "pob2.fatal.",
                acceptedReplayPrefixes: new[] { "zgs.fatal.", "pob2.fatal." },
                enableLegacyUnpartitionedReplay: true);
            // F21: oversized WorkerContextProvider fields must be clamped so written record stays <= 64 KiB.
            opts.WorkerContextProvider = () => new WorkerExceptionContextSnapshot(
                hasScene: true,
                scene: "BossRoom",
                runActive: true,
                runId: new string('R', 80 * 1024),
                runMode: "normal",
                elapsedRunSeconds: 12f,
                roomIndex: 3,
                isModded: false,
                activeModCount: 0,
                activeModSetFingerprint: string.Empty);

            ExceptionReporter.Enable(opts);
            ExceptionReporter.ConfigureCodeRevision("20635");
            ExceptionReporter.ConfigureMainThreadForTests(
                threadId: -1,
                persistentDataPath: _tempDir,
                isEditor: false,
                scene: "BossRoom",
                spoolEnabled: true,
                snapshotOnly: true,
                codeRevision: "20635",
                appVersion: "EA 0.8.1",
                appId: "POB");

            ExceptionReporter.InvokeUnhandledExceptionForTests(new InvalidOperationException("worker crash"));
            Assert.AreEqual(0, _captured.Count);

            // Simulate upgrade to EA 0.8.2 / cs:20990 before replay.
            ExceptionReporter.ConfigureCodeRevision("20990");
            ExceptionReporter.ConfigureMainThreadForTests(
                threadId: Thread.CurrentThread.ManagedThreadId,
                persistentDataPath: _tempDir,
                isEditor: false,
                scene: "BaseScene",
                spoolEnabled: true,
                snapshotOnly: true,
                codeRevision: "20990",
                appVersion: "EA 0.8.2",
                appId: "POB");

            Assert.IsTrue(ExceptionReporter.ReplayPendingWorkerFatalForTests(_tempDir));
            Assert.AreEqual(1, _captured.Count);
            Assert.AreEqual(true, _captured[0].Props["worker_thread_replay"]);
            Assert.AreEqual("EA 0.8.1", _captured[0].Props["app_version"]);
            Assert.AreEqual("20635", _captured[0].Props["code_revision"]);

            // Legacy spooled file without appVersion/codeRevision maps app_version to "unknown" and omits code_revision.
            string legacyDir = Path.Combine(_tempDir, "Diagnostics", "pending-fatals");
            Directory.CreateDirectory(legacyDir);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            File.WriteAllText(
                Path.Combine(legacyDir, "fatal-slot-2.v1.json"),
                $"{{\"schema\":1,\"eventId\":\"pob2.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"legacy\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"POB.Legacy.Crash()\",\"scene\":\"Old\",\"runActive\":false,\"runId\":\"\",\"runMode\":\"\",\"elapsedRunSeconds\":0,\"roomIndex\":0,\"isEditor\":false,\"isDebugRun\":false,\"isModded\":false,\"activeModCount\":0,\"activeModSetFingerprint\":\"\"}}");

            // F13 (R2-9): Cross-app pending fatal (appId=OTHER) with custom prefix OTHER.fatal. MUST NOT be attributed to POB or deleted!
            string otherAppFile = Path.Combine(legacyDir, "fatal-slot-3.v1.json");
            File.WriteAllText(
                otherAppFile,
                $"{{\"schema\":1,\"eventId\":\"other.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"other app\",\"stackHash\":\"1123456789abcdef\",\"stackTop\":\"Other.Crash()\",\"scene\":\"Old\",\"runActive\":false,\"runId\":\"\",\"runMode\":\"\",\"elapsedRunSeconds\":0,\"roomIndex\":0,\"isEditor\":false,\"isDebugRun\":false,\"isModded\":false,\"activeModCount\":0,\"activeModSetFingerprint\":\"\",\"appId\":\"OTHER\",\"appVersion\":\"1.0.0\"}}");

            Assert.IsFalse(ExceptionReporter.ReplayPendingWorkerFatalForTests(_tempDir));
            Assert.AreEqual(2, _captured.Count);
            Assert.AreEqual("unknown", _captured[1].Props["app_version"]);
            Assert.IsFalse(_captured[1].Props.ContainsKey("code_revision"));
            Assert.IsTrue(File.Exists(otherAppFile), "Cross-app pending fatal must remain untouched for owning app");
        }

        [Test]
        public void ExceptionPolicyStore_EnforcesMonotonicGenerationAcrossTtlStrictTypesAndEnvironments()
        {
            var oldBuild = new ExceptionBuildIdentity("POB", "EA 0.8.1", "18500", "", "WindowsPlayer", "pc", "steam", false);
            var newBuild = new ExceptionBuildIdentity("POB", "EA 0.8.2", "20818", "", "WindowsPlayer", "pc", "steam", false);

            // Wildcard app_version mute fails closed.
            string wildcardMute = "{\"schema\":1,\"generation\":1,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"*\",\"code_revision\":\"\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsFalse(ExceptionPolicyStore.ApplyHeader(wildcardMute, oldBuild, nowSeconds: 100.0));

            // F9: Unknown environment (pobtest/staging) fails closed.
            string badEnv = "{\"schema\":1,\"generation\":2,\"app_id\":\"POB\",\"environment\":\"pobtest\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"0.8.1\",\"code_revision\":\"18500\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsFalse(ExceptionPolicyStore.ApplyHeader(badEnv, oldBuild, nowSeconds: 100.0));

            // F15: Non-string code_revision (JSON number 18500) fails closed instead of widening to wildcard.
            string badRevType = "{\"schema\":1,\"generation\":3,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"0.8.1\",\"code_revision\":18500,\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsFalse(ExceptionPolicyStore.ApplyHeader(badRevType, oldBuild, nowSeconds: 100.0));

            // Exact retired build mute applies to oldBuild, NOT newBuild.
            string muteOld = "{\"schema\":1,\"generation\":10,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"steam_pc\",\"store_channel\":\"steam\",\"app_version\":\"0.8.1\",\"code_revision\":\"18500\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(muteOld, oldBuild, nowSeconds: 100.0));
            Assert.IsTrue(ExceptionPolicyStore.IsMuted(oldBuild, nowSeconds: 200.0));
            Assert.IsFalse(ExceptionPolicyStore.IsMuted(newBuild, nowSeconds: 200.0));

            // Equal/higher generation "allow" immediately unmutes.
            string rollbackAllow = "{\"schema\":1,\"generation\":11,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"0.8.1\",\"code_revision\":\"18500\",\"action\":\"allow\",\"ttl_seconds\":120}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(rollbackAllow, oldBuild, nowSeconds: 220.0));
            Assert.IsFalse(ExceptionPolicyStore.IsMuted(oldBuild, nowSeconds: 220.0));

            // F4: Even AFTER allow TTL expires and IsMuted() is polled, stale gen 10 AND same-gen 11 mute MUST still be rejected!
            Assert.IsFalse(ExceptionPolicyStore.IsMuted(oldBuild, nowSeconds: 500.0));
            Assert.IsFalse(ExceptionPolicyStore.ApplyHeader(muteOld, oldBuild, nowSeconds: 501.0));
            string sameGenMute = "{\"schema\":1,\"generation\":11,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"0.8.1\",\"code_revision\":\"18500\",\"action\":\"mute_app_exception\",\"ttl_seconds\":120}";
            Assert.IsFalse(ExceptionPolicyStore.ApplyHeader(sameGenMute, oldBuild, nowSeconds: 502.0));
            Assert.IsFalse(ExceptionPolicyStore.IsMuted(oldBuild, nowSeconds: 502.0));

            // Newer generation 12 mute applies and expires cleanly at TTL.
            string muteGen12 = "{\"schema\":1,\"generation\":12,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"0.8.1\",\"code_revision\":\"18500\",\"action\":\"mute_app_exception\",\"ttl_seconds\":120}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(muteGen12, oldBuild, nowSeconds: 600.0));
            Assert.IsTrue(ExceptionPolicyStore.IsMuted(oldBuild, nowSeconds: 719.0));
            Assert.IsFalse(ExceptionPolicyStore.IsMuted(oldBuild, nowSeconds: 721.0));
        }

        [Test]
        public void Reporter_BroadMuteNeverDeletesDifferentConcreteRevisionReplayAndRollsBackQuotaOnSinkFailure()
        {
            // F23: Leading underscore prefix falls back to valid zgs.fatal. accepted by AnalyticsEventOptions.
            ExceptionReporter.Enable(CreateOptions(eventIdPrefix: "_bad."));
            var build20635 = new ExceptionBuildIdentity("POB", "EA 0.8.1", "20635", "", "WindowsPlayer", "pc", "steam", false);
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId,
                _tempDir,
                isEditor: false,
                scene: "Combat",
                spoolEnabled: true,
                snapshotOnly: true,
                codeRevision: "20635",
                appVersion: "EA 0.8.1");

            // F20: Transient sink failure on main thread rolls back quota & fatal dedup so retry succeeds.
            int attempts = 0;
            _acceptPredicate = _ => ++attempts > 1;
            var fail1 = ExceptionReporter.ReportForTests("System.Exception: transient", "at POB.Retry.Run()", true, "Combat");
            Assert.AreEqual(ExceptionSubmissionOutcome.TransientFailure, fail1);
            var ok2 = ExceptionReporter.ReportForTests("System.Exception: transient", "at POB.Retry.Run()", true, "Combat");
            Assert.AreEqual(ExceptionSubmissionOutcome.Enqueued, ok2);
            Assert.AreEqual(1, _captured.Count);
            _acceptPredicate = _ => true;

            // Write two spooled fatals into partitioned dir: one matching exact mute (20635) and one different revision (19900).
            string partDir = ExceptionReporter.GetPartitionedPendingWorkerFatalsDir(_tempDir, "POB", AnalyticsBuildPurpose.Release);
            Directory.CreateDirectory(partDir);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string file19900 = Path.Combine(partDir, "fatal-slot-0.v1.json");
            File.WriteAllText(
                file19900,
                $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.InvalidOperationException\",\"message\":\"allowed rev\",\"stackHash\":\"abcdef0123456789\",\"stackTop\":\"POB.Old.Crash()\",\"scene\":\"Old\",\"runActive\":false,\"runId\":\"\",\"runMode\":\"\",\"elapsedRunSeconds\":0,\"roomIndex\":0,\"isEditor\":false,\"isDebugRun\":false,\"isModded\":false,\"activeModCount\":0,\"activeModSetFingerprint\":\"\",\"codeRevision\":\"19900\",\"appVersion\":\"EA 0.8.1\",\"appId\":\"POB\",\"platform\":\"WindowsPlayer\",\"platformFamily\":\"pc\",\"storeChannel\":\"steam\"}}");

            // F8: Broad (revision-less) mute for 0.8.1 MUST NOT locally delete concrete revision 19900 replay!
            string broadMute = "{\"schema\":1,\"generation\":5,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"0.8.1\",\"code_revision\":\"\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(broadMute, build20635));
            Assert.IsTrue(ExceptionReporter.ReplayPendingWorkerFatalForTests(_tempDir));
            Assert.AreEqual(2, _captured.Count, "Replay with concrete rev 19900 must be forwarded to Edge for allow_override evaluation");
            Assert.AreEqual("19900", _captured[1].Props["code_revision"]);

            // Exact-revision mute for 20635 DOES delete matching 20635 replay without forwarding.
            string file20635 = Path.Combine(partDir, "fatal-slot-1.v1.json");
            File.WriteAllText(
                file20635,
                $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.InvalidOperationException\",\"message\":\"retired rev\",\"stackHash\":\"bbcdef0123456789\",\"stackTop\":\"POB.Old2.Crash()\",\"scene\":\"Old\",\"runActive\":false,\"runId\":\"\",\"runMode\":\"\",\"elapsedRunSeconds\":0,\"roomIndex\":0,\"isEditor\":false,\"isDebugRun\":false,\"isModded\":false,\"activeModCount\":0,\"activeModSetFingerprint\":\"\",\"codeRevision\":\"20635\",\"appVersion\":\"EA 0.8.1\",\"appId\":\"POB\",\"platform\":\"WindowsPlayer\",\"platformFamily\":\"pc\",\"storeChannel\":\"steam\"}}");
            string exactMute = "{\"schema\":1,\"generation\":6,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"0.8.1\",\"code_revision\":\"20635\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(exactMute, build20635));
            Assert.IsTrue(ExceptionReporter.ReplayPendingWorkerFatalForTests(_tempDir));
            Assert.IsFalse(File.Exists(file20635));
            Assert.AreEqual(2, _captured.Count);
        }

        [Test]
        public void ZGSServerProvider_EnforcesMuteOnDirectAppExceptionAndProtectsReplayFromPropertyBackfill()
        {
            string qDir = Path.Combine(_tempDir, "provider_q");
            using var store = new FileEventQueueStore(qDir, maxEvents: 100, minFreeDiskBytes: 0);
            AnalyticsConfig.CodeRevision = "20635";
            // F14: Configure a global property provider that tries to inject current code_revision on all events.
            AnalyticsBootstrap.ConfigureEventProperties(_ => new Dictionary<string, object>
            {
                ["code_revision"] = "20635",
                ["app_version"] = "EA 0.9.9",
                ["custom_tag"] = "kept"
            });

            using var provider = new ZGSServerProvider(
                "https://upload.zerogamestudio.com",
                "secret-test-value",
                "POB",
                eventStore: store,
                diagnosticStore: store,
                httpClient: new SingleResponseHttpClient(new BatchHttpResult(false, 200, "", null, false)),
                storeChannel: "steam",
                ownsStores: false);

            // F14: Legacy worker replay lacking code_revision MUST NOT get current 20635 or EA 0.9.9 backfilled.
            Assert.IsTrue(provider.TryLogEvent(
                "app_exception",
                new Dictionary<string, object>
                {
                    ["worker_thread_replay"] = true,
                    ["app_version"] = "unknown",
                    ["exception_type"] = "System.Exception",
                    ["message"] = "old"
                },
                new AnalyticsEventOptions(durable: true)));
            Assert.AreEqual(1, store.Count);
            string serializedReplay = store.PeekBatch(1, 64 * 1024)[0].EventJson;
            StringAssert.DoesNotContain("\"code_revision\"", serializedReplay);
            StringAssert.Contains("\"app_version\":\"unknown\"", serializedReplay);
            StringAssert.Contains("\"custom_tag\":\"kept\"", serializedReplay);

            // F11 (R2-7): Direct TryLogEvent("app_exception") AND legacy TryLogEvent("error") BOTH attach code_revision & honor active mute!
            ExceptionBuildIdentity liveBuild = ZGSServerProvider.CaptureBuildIdentity("POB", "steam");
            string muteLive = $"{{\"schema\":1,\"generation\":20,\"app_id\":\"POB\",\"environment\":\"*\",\"platform_group\":\"*\",\"store_channel\":\"steam\",\"app_version\":\"{liveBuild.AppVersion}\",\"code_revision\":\"20635\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(muteLive, liveBuild));
            Assert.IsTrue(provider.TryLogEvent(
                "app_exception",
                new Dictionary<string, object> { ["exception_type"] = "System.Exception", ["message"] = "muted live" },
                new AnalyticsEventOptions(durable: true)));
            Assert.AreEqual(1, store.Count, "Muted direct app_exception must not be enqueued");

            AnalyticsBootstrap.ConfigureEventProperties(null);
            Assert.IsTrue(provider.TryLogEvent(
                "error",
                new Dictionary<string, object> { ["message"] = "muted legacy error" },
                new AnalyticsEventOptions(durable: true)));
            Assert.AreEqual(1, store.Count, "Muted legacy error event must attach code_revision and not be enqueued");

            // R2-5 (F8/F14): Worker replay from 'direct' channel on a 'steam'-muted client MUST NOT be muted by steam rule and MUST keep store_channel="direct"!
            Assert.IsTrue(provider.TryLogEvent(
                "app_exception",
                new Dictionary<string, object>
                {
                    ["worker_thread_replay"] = true,
                    ["app_id"] = "POB",
                    ["app_version"] = liveBuild.AppVersion,
                    ["code_revision"] = "20635",
                    ["store_channel"] = "direct",
                    ["platform"] = "WindowsPlayer",
                    ["platform_family"] = "pc",
                    ["exception_type"] = "System.Exception",
                    ["message"] = "direct channel replay"
                },
                new AnalyticsEventOptions(durable: true)));
            Assert.AreEqual(2, store.Count, "Direct-channel replay must NOT be swallowed by steam-only mute policy");
            // R3-M3: Verify envelope fields are written at root AND stripped from props on worker replay!
            string directReplayJson = store.PeekBatch(2, 64 * 1024)[1].EventJson;
            Assert.IsTrue(AnalyticsJsonWriter.TryParseJsonObject(directReplayJson, out Dictionary<string, object> parsedReplay));
            Assert.AreEqual("direct", parsedReplay["store_channel"]);
            Assert.AreEqual("WindowsPlayer", parsedReplay["platform"]);
            var replayProps = (Dictionary<string, object>)parsedReplay["props"];
            Assert.IsFalse(replayProps.ContainsKey("store_channel"), "Envelope key store_channel must not duplicate into props");
            Assert.IsFalse(replayProps.ContainsKey("platform"), "Envelope key platform must not duplicate into props");
            Assert.IsFalse(replayProps.ContainsKey("platform_family"), "Envelope key platform_family must not duplicate into props");
            Assert.IsFalse(replayProps.ContainsKey("app_version"), "Envelope key app_version must not duplicate into props");

            // R2-10 (F13): Multi-provider worker replay targeting POB MUST be rejected by OTHER provider!
            string otherDir = Path.Combine(_tempDir, "other_provider_q");
            using var otherStore = new FileEventQueueStore(otherDir, maxEvents: 100, minFreeDiskBytes: 0);
            using var otherProvider = new ZGSServerProvider(
                "https://upload.zerogamestudio.com",
                "secret-test-value",
                "OTHER",
                eventStore: otherStore,
                diagnosticStore: otherStore,
                httpClient: new SingleResponseHttpClient(new BatchHttpResult(false, 200, "", null, false)),
                storeChannel: "steam",
                ownsStores: false);
            Assert.IsFalse(otherProvider.TryLogEvent(
                "app_exception",
                new Dictionary<string, object>
                {
                    ["worker_thread_replay"] = true,
                    ["app_id"] = "POB",
                    ["app_version"] = "EA 0.8.1",
                    ["exception_type"] = "System.Exception",
                    ["message"] = "pob crash"
                },
                new AnalyticsEventOptions(durable: true)));
            Assert.AreEqual(0, otherStore.Count, "Foreign app provider must never accept another app's worker replay");
        }

        [Test]
        public void PublicEnable_StaysDisabledWhenDefaultDeliveryInactiveAndHandlesDeepNested422()
        {
            // R2-8 (F12): Direct public ExceptionReporter.Enable() without custom EventSink stays disabled when default delivery is inactive.
            ExceptionReporter.ResetForTests();
            ExceptionReporter.Enable(null);
            Assert.IsFalse(ExceptionReporter.IsEnabled, "Public Enable() without EventSink must fail closed when normal delivery is inactive");

            // R2-11 (F6): Deeply nested app_exception (depth 20, legal for SDK writer depth 32 and Edge depth 64) passes 422 validation!
            string qDir = Path.Combine(_tempDir, "q_deep");
            using var store = new FileEventQueueStore(qDir, maxEvents: 100, minFreeDiskBytes: 0);
            string idKeep = "POB:" + new string('1', 32);
            string idDeep = "POB:" + new string('2', 32);
            string nested = "1";
            for (int d = 0; d < 20; d++)
                nested = $"{{\"n\":{nested}}}";
            Assert.IsTrue(store.Enqueue(idKeep, $"{{\"event_id\":\"{idKeep}\",\"event\":\"session_start\"}}", true));
            Assert.IsTrue(store.Enqueue(idDeep, $"{{\"event_id\":\"{idDeep}\",\"event\":\"app_exception\",\"props\":{{\"deep\":{nested}}}}}", true));

            string deepResp =
                $"{{\"schema_version\":2,\"ok\":false,\"accepted\":1,\"duplicates\":0,\"rejected\":1,\"total\":2,\"results\":[" +
                $"{{\"index\":0,\"event_id\":\"{idKeep}\",\"status\":\"accepted\",\"http_status\":200}}," +
                $"{{\"index\":1,\"event_id\":\"{idDeep}\",\"status\":\"rejected\",\"http_status\":422,\"reason\":\"obsolete_exception_build\"}}]}}";
            using var transport = new BatchEventTransport(
                "https://upload.zerogamestudio.com", "secret-test-value", "POB", store,
                new SingleResponseHttpClient(new BatchHttpResult(false, 200, deepResp, null, false)),
                nowSeconds: () => 90.0, nextRandomUnit: () => 0.0,
                clientChannelProvider: () => "steam",
                clientPlatformProvider: () => "WindowsPlayer",
                clientPlatformFamilyProvider: () => "pc");
            Assert.AreEqual(1, transport.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.AreEqual(0, store.Count, "Deeply nested 422 obsolete_exception_build must not stall queue");
            Assert.AreEqual(string.Empty, store.GetQuarantineSnapshot());
        }

        [Test]
        public void Round3Regressions_CrossPlatformReplayForeignSchemaRoundRobinAndExceptionRollback()
        {
            // R3-I2: steam_pc / pc mute cached on WindowsPlayer MUST NOT suppress LinuxPlayer replay!
            var winBuild = new ExceptionBuildIdentity("POB", "EA 0.8.1", "20635", "", "WindowsPlayer", "pc", "steam", false);
            var linuxReplay = new ExceptionBuildIdentity("POB", "EA 0.8.1", "20635", "", "LinuxPlayer", "pc", "steam", false);
            string groupMute = "{\"schema\":1,\"generation\":30,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"steam_pc\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"20635\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(groupMute, winBuild));
            Assert.IsTrue(ExceptionPolicyStore.IsMutedForEvent(winBuild, winBuild, isReplay: false));
            Assert.IsFalse(ExceptionPolicyStore.IsMutedForEvent(linuxReplay, winBuild, isReplay: true), "Group mute steam_pc must never locally delete LinuxPlayer replay");

            // R3-M5 & M01 & M02: Foreign-app schema=0 AND oversized (>64 KiB) AND unparseable files in
            // legacy shared dir MUST be preserved untouched, AND >8 foreign stray files do NOT starve
            // own-app replay even on the very first boot pass!
            var opts = CreateOptions(enableLegacyUnpartitionedReplay: true);
            ExceptionReporter.Enable(opts);
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, _tempDir, isEditor: false,
                codeRevision: "20990", appVersion: "EA 0.8.2", appId: "POB");

            string legacyDir = Path.Combine(_tempDir, "Diagnostics", "pending-fatals");
            Directory.CreateDirectory(legacyDir);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string foreignSchema0 = Path.Combine(legacyDir, "fatal-a00.v1.json");
            File.WriteAllText(foreignSchema0, "{\"schema\":0,\"eventId\":\"other.fatal.11111111111111111111111111111111\",\"appId\":\"OTHER\"}");
            string foreignOversized = Path.Combine(legacyDir, "fatal-a00b.v1.json");
            File.WriteAllText(foreignOversized, "{\"schema\":1,\"appId\":\"OTHER\",\"message\":\"" + new string('X', 70 * 1024) + "\"}");
            for (int i = 1; i <= 9; i++)
            {
                File.WriteAllText(
                    Path.Combine(legacyDir, $"fatal-a{i:D2}.v1.json"),
                    $"{{\"schema\":1,\"eventId\":\"other.fatal.{i:D32}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"other\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"Other.X()\",\"appId\":\"OTHER\"}}");
            }
            string ownStray = Path.Combine(legacyDir, "fatal-z99.v1.json");
            File.WriteAllText(
                ownStray,
                $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"pob stray\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"POB.Own.Crash()\",\"appId\":\"POB\",\"appVersion\":\"EA 0.8.1\",\"codeRevision\":\"18500\",\"platform\":\"WindowsPlayer\",\"platformFamily\":\"pc\",\"storeChannel\":\"steam\"}}");

            // Pass 1 skips foreign files on separate budget and drains POB's own stray file immediately!
            Assert.IsFalse(ExceptionReporter.ReplayPendingWorkerFatalForTests(_tempDir));
            Assert.IsTrue(File.Exists(foreignSchema0), "Foreign-app schema=0 record must NOT be deleted as corrupt");
            Assert.IsTrue(File.Exists(foreignOversized), "Oversized record in shared legacy dir must NOT be deleted before ownership proof");
            Assert.IsFalse(File.Exists(ownStray), "Own-app stray file behind 9 foreign files must drain on first boot pass");
            Assert.AreEqual(1, _captured.Count);

            // R3-M8: Exception thrown while enumerating ExtraProperties MUST roll back reservation so retry succeeds!
            var throwingDict = new ThrowingExtraProperties();
            var failedEx = ExceptionReporter.ReportCustomException(
                "FaultType", "bad props", "at POB.PropFault.Run()", fatal: true, extraProperties: throwingDict);
            Assert.AreEqual(ExceptionSubmissionOutcome.TransientFailure, failedEx);
            var retriedOk = ExceptionReporter.ReportCustomException(
                "FaultType", "good props", "at POB.PropFault.Run()", fatal: true, extraProperties: null);
            Assert.AreEqual(ExceptionSubmissionOutcome.Enqueued, retriedOk);
        }

        private sealed class ThrowingExtraProperties : IReadOnlyDictionary<string, object>
        {
            public object this[string key] => throw new InvalidOperationException("modified");
            public IEnumerable<string> Keys => Array.Empty<string>();
            public IEnumerable<object> Values => Array.Empty<object>();
            public int Count => 1;
            public bool ContainsKey(string key) => false;
            public IEnumerator<KeyValuePair<string, object>> GetEnumerator() => throw new InvalidOperationException("modified");
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            public bool TryGetValue(string key, out object value) { value = null; return false; }
        }

        [Test]
        public void BatchEventTransport_ValidatesObsolete422StrictlyVerifiesRealQuarantineAndHandlesFull422()
        {
            // Case 1 (F25): Valid 200 mixed batch + real GetQuarantineSnapshot() zero check + positive control for real 400 quarantine.
            string qDir = Path.Combine(_tempDir, "q1");
            using var store = new FileEventQueueStore(qDir, maxEvents: 100, minFreeDiskBytes: 0);
            string idKeep = "POB:" + new string('a', 32);
            string idObsolete = "POB:" + new string('b', 32);
            Assert.IsTrue(store.Enqueue(idKeep, $"{{\"event_id\":\"{idKeep}\",\"event\":\"session_start\"}}", true));
            Assert.IsTrue(store.Enqueue(idObsolete, $"{{\"event_id\":\"{idObsolete}\",\"event\":\"app_exception\"}}", true));

            string receivedPolicy = null;
            string responseBody =
                $"{{\"schema_version\":2,\"ok\":false,\"accepted\":1,\"duplicates\":0,\"rejected\":1,\"total\":2,\"results\":[" +
                $"{{\"index\":0,\"event_id\":\"{idKeep}\",\"status\":\"accepted\",\"http_status\":200}}," +
                $"{{\"index\":1,\"event_id\":\"{idObsolete}\",\"status\":\"rejected\",\"http_status\":422,\"reason\":\"obsolete_exception_build\"}}" +
                $"]}}";
            string policyHeader =
                "{\"schema\":1,\"generation\":7,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"*\",\"app_version\":\"0.8.1\",\"code_revision\":\"18500\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";

            var http = new SingleResponseHttpClient(new BatchHttpResult(false, 200, responseBody, null, false, policyHeader));
            using var transport = new BatchEventTransport(
                "https://upload.zerogamestudio.com",
                "secret-test-value",
                "POB",
                store,
                http,
                nowSeconds: () => 50.0,
                nextRandomUnit: () => 0.0,
                onExceptionPolicyHeader: h => receivedPolicy = h,
                clientRevisionProvider: () => "cs:18500",
                clientVersionProvider: () => "EA 0.8.1");

            Assert.AreEqual(1, transport.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.AreEqual("18500", http.LastRequest.ClientRevision);
            Assert.AreEqual("EA 0.8.1", http.LastRequest.ClientVersion);
            Assert.AreEqual(policyHeader, receivedPolicy);
            Assert.AreEqual(0, store.Count);
            Assert.AreEqual(string.Empty, store.GetQuarantineSnapshot(), "422 obsolete_exception_build must never write quarantine.jsonl");
            Assert.AreEqual(1, transport.ObsoleteExceptionDroppedCount);

            // Positive control (F25): ordinary 400 rejection DOES write to GetQuarantineSnapshot().
            string idBad = "POB:" + new string('c', 32);
            Assert.IsTrue(store.Enqueue(idBad, $"{{\"event_id\":\"{idBad}\",\"event\":\"session_start\"}}", true));
            string badResp =
                $"{{\"schema_version\":2,\"ok\":false,\"accepted\":0,\"duplicates\":0,\"rejected\":1,\"total\":1,\"results\":[" +
                $"{{\"index\":0,\"event_id\":\"{idBad}\",\"status\":\"rejected\",\"http_status\":400,\"reason\":\"bad_props\"}}]}}";
            using var transportBad = new BatchEventTransport(
                "https://upload.zerogamestudio.com", "secret-test-value", "POB", store,
                new SingleResponseHttpClient(new BatchHttpResult(false, 400, badResp, null, false)),
                nowSeconds: () => 60.0, nextRandomUnit: () => 0.0);
            Assert.AreEqual(1, transportBad.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            StringAssert.Contains(idBad, store.GetQuarantineSnapshot());

            // Case 2 (F6): Missing event_id OR non-exception session_start marked 422 obsolete_exception_build MUST reject envelope BEFORE policy header!
            string qDir2 = Path.Combine(_tempDir, "q2");
            using var store2 = new FileEventQueueStore(qDir2, maxEvents: 100, minFreeDiskBytes: 0);
            string idSess = "POB:" + new string('d', 32);
            Assert.IsTrue(store2.Enqueue(idSess, $"{{\"event_id\":\"{idSess}\",\"event\":\"session_start\"}}", true));
            bool spoofPolicyCalled = false;
            string spoofedSession422 =
                $"{{\"schema_version\":2,\"ok\":false,\"accepted\":0,\"duplicates\":0,\"rejected\":1,\"total\":1,\"results\":[" +
                $"{{\"index\":0,\"event_id\":\"{idSess}\",\"status\":\"rejected\",\"http_status\":422,\"reason\":\"obsolete_exception_build\"}}]}}";
            using var tSpoof = new BatchEventTransport(
                "https://upload.zerogamestudio.com", "secret-test-value", "POB", store2,
                new SingleResponseHttpClient(new BatchHttpResult(false, 422, spoofedSession422, null, false, policyHeader)),
                nowSeconds: () => 70.0, nextRandomUnit: () => 0.0,
                onExceptionPolicyHeader: _ => spoofPolicyCalled = true);
            Assert.AreEqual(1, tSpoof.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.IsFalse(spoofPolicyCalled, "Mismatched obsolete_exception_build on session_start must reject before applying policy header");
            Assert.AreEqual(1, store2.Count, "session_start must be retained, not deleted");

            // Case 3 (F6): Valid full-HTTP-422 batch of app_exception ACKs cleanly with zero quarantine and applies policy header!
            string qDir3 = Path.Combine(_tempDir, "q3");
            using var store3 = new FileEventQueueStore(qDir3, maxEvents: 100, minFreeDiskBytes: 0);
            string idEx = "POB:" + new string('e', 32);
            Assert.IsTrue(store3.Enqueue(idEx, $"{{\"event_id\":\"{idEx}\",\"event\":\"app_exception\"}}", true));
            string appliedFull422Policy = null;
            string full422Body =
                $"{{\"schema_version\":2,\"ok\":false,\"accepted\":0,\"duplicates\":0,\"rejected\":1,\"total\":1,\"results\":[" +
                $"{{\"index\":0,\"event_id\":\"{idEx}\",\"status\":\"rejected\",\"http_status\":422,\"reason\":\"obsolete_exception_build\"}}]}}";
            using var tFull422 = new BatchEventTransport(
                "https://upload.zerogamestudio.com", "secret-test-value", "POB", store3,
                new SingleResponseHttpClient(new BatchHttpResult(false, 422, full422Body, null, false, policyHeader)),
                nowSeconds: () => 80.0, nextRandomUnit: () => 0.0,
                onExceptionPolicyHeader: h => appliedFull422Policy = h);
            Assert.AreEqual(1, tFull422.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.AreEqual(policyHeader, appliedFull422Policy);
            Assert.AreEqual(0, store3.Count);
            Assert.AreEqual(string.Empty, store3.GetQuarantineSnapshot());
        }

        [Test]
        public void HolisticAuditRegressions_OwnershipMemoryOnlyBusinessPropsIncompleteReplayAndStale422()
        {
            // I01: Multi-provider worker_thread_replay missing app_id MUST fail closed (neither provider receives it).
            AnalyticsService.ResetForTests();
            try
            {
                var storePob = new MemoryOnlyEventStore(16, 1024 * 1024);
                var storeOther = new MemoryOnlyEventStore(16, 1024 * 1024);
                using var provPob = new ZGSServerProvider("https://upload.zerogamestudio.com", "secret-test-value", "POB", storePob, storeChannel: "steam");
                using var provOther = new ZGSServerProvider("https://upload.zerogamestudio.com", "secret-test-value", "OTHER", storeOther, storeChannel: "steam");
                AnalyticsService.AddProvider(provPob);
                AnalyticsService.AddProvider(provOther);
                AnalyticsService.Initialize();

                var unattributedReplay = new Dictionary<string, object>
                {
                    ["worker_thread_replay"] = true,
                    ["app_version"] = "EA 0.8.1",
                    ["code_revision"] = "18500",
                    ["stack_hash"] = "0123456789abcdef",
                };
                Assert.IsFalse(AnalyticsService.TryLogEvent("app_exception", unattributedReplay, new AnalyticsEventOptions(durable: true)));
                Assert.AreEqual(1, storePob.Count, "Only session_start should exist in POB store");
                Assert.AreEqual(1, storeOther.Count, "Only session_start should exist in OTHER store");

                // With explicit app_id="POB", ONLY POB receives it.
                unattributedReplay["app_id"] = "POB";
                Assert.IsTrue(AnalyticsService.TryLogEvent("app_exception", unattributedReplay, new AnalyticsEventOptions(durable: true)));
                Assert.AreEqual(2, storePob.Count);
                Assert.AreEqual(1, storeOther.Count);

                // I02: MemoryOnly stores report HasDurableDefaultEventStore == false!
                Assert.IsFalse(AnalyticsService.HasDurableDefaultEventStore);

                // I03: Ordinary business event with props["store_channel"]="in_game" and props["platform_family"]="desktop"
                // MUST preserve canonical top-level envelope ("steam", platformFamily) and keep business props intact!
                Assert.IsTrue(provPob.TryLogEvent(
                    "store_view",
                    new Dictionary<string, object>
                    {
                        ["store_channel"] = "in_game",
                        ["platform_family"] = "desktop",
                        ["app_id"] = "custom_tag",
                    },
                    default));
                string[] pending = storePob.GetPendingJsonSnapshot();
                string storeViewJson = pending[pending.Length - 1];
                Assert.IsTrue(AnalyticsJsonWriter.TryReadRootStringField(storeViewJson, "store_channel", out string topChan));
                Assert.AreEqual("steam", topChan);
                Assert.IsTrue(AnalyticsJsonWriter.TryReadRootStringField(storeViewJson, "platform_family", out string topFam));
                Assert.AreNotEqual("desktop", topFam);
                StringAssert.Contains("\"store_channel\":\"in_game\"", storeViewJson);
                StringAssert.Contains("\"platform_family\":\"desktop\"", storeViewJson);
                StringAssert.Contains("\"app_id\":\"custom_tag\"", storeViewJson);

                // M03: Shutdown disables default ExceptionReporter and resets session state on fresh Enable.
                AnalyticsService.Shutdown();
                Assert.IsFalse(ExceptionReporter.IsEnabled);
            }
            finally
            {
                AnalyticsService.ResetForTests();
            }

            // I08: Legacy worker fatal lacking platform/storeChannel MUST NOT be locally deleted by current-channel mute,
            // MUST mark worker_thread_replay_incomplete_identity=true, and MUST preserve original buildGuid -> build_id!
            ExceptionPolicyStore.Reset();
            ExceptionReporter.ResetForTests();
            _captured.Clear();
            var winSteamBuild = new ExceptionBuildIdentity("POB", "EA 0.8.1", "18500", "new-guid", "WindowsPlayer", "pc", "steam", false);
            string muteSteam = "{\"schema\":1,\"generation\":20,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"windowsplayer\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"18500\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(muteSteam, winSteamBuild));

            ExceptionReporter.Enable(CreateOptions(enableLegacyUnpartitionedReplay: true));
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, _tempDir, isEditor: false,
                codeRevision: "18500", appVersion: "EA 0.8.1", appId: "POB",
                platform: "WindowsPlayer", platformFamily: "pc", storeChannel: "steam");
            string legacyDir = Path.Combine(_tempDir, "Diagnostics", "pending-fatals");
            Directory.CreateDirectory(legacyDir);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            File.WriteAllText(
                Path.Combine(legacyDir, "fatal-slot-0.v1.json"),
                $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"legacy direct\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"POB.Legacy.Run()\",\"appId\":\"POB\",\"appVersion\":\"EA 0.8.1\",\"codeRevision\":\"18500\",\"buildGuid\":\"old-build-guid-123\"}}");
            Assert.IsTrue(ExceptionReporter.ReplayPendingWorkerFatalForTests(_tempDir));
            Assert.AreEqual(1, _captured.Count, "Incomplete-identity legacy crash must NOT be locally deleted by steam mute");
            Assert.AreEqual(true, _captured[0].Props["worker_thread_replay_incomplete_identity"]);
            Assert.AreEqual("old-build-guid-123", _captured[0].Props["build_id"]);
            Assert.IsFalse(_captured[0].Props.ContainsKey("store_channel"));

            // M05: Same-generation Allow on rev=18500 MUST NOT block legitimate same-generation Mute on rev=18501!
            ExceptionPolicyStore.Reset();
            var buildA = new ExceptionBuildIdentity("POB", "EA 0.8.1", "18500", "", "WindowsPlayer", "pc", "steam", false);
            var buildB = new ExceptionBuildIdentity("POB", "EA 0.8.1", "18501", "", "WindowsPlayer", "pc", "steam", false);
            string allowA16 = "{\"schema\":1,\"generation\":16,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"windowsplayer\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"18500\",\"action\":\"allow\",\"ttl_seconds\":900}";
            string muteB16 = "{\"schema\":1,\"generation\":16,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"windowsplayer\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"18501\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(allowA16, buildA));
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(muteB16, buildB), "Same-gen allow for rev 18500 must not block rev 18501 mute");
            Assert.IsTrue(ExceptionPolicyStore.IsMuted(buildB));

            // I10: Stale Edge gen=15 422 MUST NOT delete queued exception when client already holds gen=16 Allow!
            ExceptionPolicyStore.Reset();
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(allowA16, buildA));
            string qDir = Path.Combine(_tempDir, "q_stale422");
            using var storeStale = new FileEventQueueStore(qDir, maxEvents: 100, minFreeDiskBytes: 0);
            string idProtected = "POB:" + new string('9', 32);
            string protectedJson =
                $"{{\"event_id\":\"{idProtected}\",\"schema_version\":2,\"app_id\":\"POB\",\"event\":\"app_exception\",\"app_version\":\"EA 0.8.1\",\"platform\":\"WindowsPlayer\",\"platform_family\":\"pc\",\"store_channel\":\"steam\",\"is_editor\":false,\"props\":{{\"code_revision\":\"18500\"}}}}";
            Assert.IsTrue(storeStale.Enqueue(idProtected, protectedJson, true));
            string staleMute15 = "{\"schema\":1,\"generation\":15,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"windowsplayer\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"18500\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            string stale422Resp =
                $"{{\"schema_version\":2,\"ok\":false,\"accepted\":0,\"duplicates\":0,\"rejected\":1,\"total\":1,\"results\":[" +
                $"{{\"index\":0,\"event_id\":\"{idProtected}\",\"status\":\"rejected\",\"http_status\":422,\"reason\":\"obsolete_exception_build\",\"policy_generation\":15}}]}}";
            using var tStale = new BatchEventTransport(
                "https://upload.zerogamestudio.com", "secret-test-value", "POB", storeStale,
                new SingleResponseHttpClient(new BatchHttpResult(false, 422, stale422Resp, null, false, staleMute15)),
                nowSeconds: () => 100.0, nextRandomUnit: () => 0.0,
                onExceptionPolicyHeader: h => ExceptionPolicyStore.ApplyHeader(h, buildA));
            Assert.AreEqual(1, tStale.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.AreEqual(1, storeStale.Count, "Stale gen=15 422 must retain event when client holds gen=16 Allow");
            Assert.AreEqual(0, tStale.ObsoleteExceptionDroppedCount);

            // I09: Recurring escalation failure sets per-stack backoff so repeated storm hits do not stall repeatedly!
            ExceptionReporter.ResetForTests();
            int sinkCalls = 0;
            var stormOpts = new ExceptionReportingOptions
            {
                EventSink = (name, props, o) =>
                {
                    sinkCalls++;
                    // First initial report succeeds; recurring escalation fails transiently.
                    return sinkCalls == 1;
                },
                FlushAction = () => { }
            };
            ExceptionReporter.Enable(stormOpts);
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, _tempDir, isEditor: false,
                codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
            for (int i = 1; i <= 15; i++)
                ExceptionReporter.ReportForTests("storm", "at POB.Storm.Tick()", fatal: false, "Battle");
            Assert.AreEqual(2, sinkCalls, "Storm occurrences 11..15 must be suppressed during recurring failure backoff");
        }

        [Test]
        public void Round2AuditResiduals_MultiProviderMixedDurabilityNumeric422WatermarkAndOverflowAllow()
        {
            // R2-I02: Durable OTHER provider MUST NOT satisfy durability check for memory-only POB provider!
            AnalyticsService.ResetForTests();
            try
            {
                var memPob = new MemoryOnlyEventStore(16, 1024 * 1024);
                string otherDir = Path.Combine(_tempDir, "other_durable_q");
                using var durableOther = new FileEventQueueStore(otherDir, maxEvents: 16, minFreeDiskBytes: 0);
                using var provPob = new ZGSServerProvider("https://upload.zerogamestudio.com", "secret-test-value", "POB", memPob, storeChannel: "steam");
                using var provOther = new ZGSServerProvider("https://upload.zerogamestudio.com", "secret-test-value", "OTHER", durableOther, storeChannel: "steam");
                AnalyticsService.AddProvider(provPob);
                AnalyticsService.AddProvider(provOther);
                AnalyticsService.Initialize();

                Assert.IsFalse(AnalyticsService.HasDurableEventStoreForApp("POB"), "Memory-only POB must report non-durable despite durable OTHER");
                Assert.IsTrue(AnalyticsService.HasDurableEventStoreForApp("OTHER"));
                Assert.AreEqual(2, AnalyticsService.RegisteredServerProviderCount);

                // R2-I08: Direct Provider replay missing platform/channel OR with unrecognized "legacy" channel
                // MUST NOT be locally muted by current WindowsPlayer/steam mute, AND must set incomplete flag!
                ExceptionPolicyStore.Reset();
                var winSteamBuild = new ExceptionBuildIdentity("POB", "EA 0.8.1", "18500", "", "WindowsPlayer", "pc", "steam", false);
                string muteSteam = "{\"schema\":1,\"generation\":20,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"windowsplayer\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"18500\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
                Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(muteSteam, winSteamBuild));

                Assert.IsTrue(provPob.TryLogEvent(
                    "app_exception",
                    new Dictionary<string, object>
                    {
                        ["worker_thread_replay"] = true,
                        ["app_id"] = "POB",
                        ["app_version"] = "EA 0.8.1",
                        ["code_revision"] = "18500",
                        ["build_id"] = "old-guid-direct",
                    },
                    new AnalyticsEventOptions(durable: true)));
                string[] pobEvents = memPob.GetPendingJsonSnapshot();
                Assert.AreEqual(2, pobEvents.Length, "Direct replay lacking platform/channel must enqueue instead of muting");
                StringAssert.Contains("\"worker_thread_replay_incomplete_identity\":true", pobEvents[1]);
                StringAssert.Contains("\"build_id\":\"old-guid-direct\"", pobEvents[1]);

                Assert.IsTrue(provPob.TryLogEvent(
                    "app_exception",
                    new Dictionary<string, object>
                    {
                        ["worker_thread_replay"] = true,
                        ["app_id"] = "POB",
                        ["app_version"] = "EA 0.8.1",
                        ["code_revision"] = "18500",
                        ["platform"] = "WindowsPlayer",
                        ["store_channel"] = "legacy",
                    },
                    new AnalyticsEventOptions(durable: true)));
                Assert.AreEqual(3, memPob.GetPendingJsonSnapshot().Length, "Invalid legacy store_channel must mark incomplete instead of muting under steam");
                StringAssert.Contains("\"worker_thread_replay_incomplete_identity\":true", memPob.GetPendingJsonSnapshot()[2]);
            }
            finally
            {
                AnalyticsService.ResetForTests();
            }

            // R2-I09: ReportCustomException (default recurring=true, durable=true) applies per-stack failure backoff!
            ExceptionReporter.ResetForTests();
            int customCalls = 0;
            ExceptionReporter.Enable(new ExceptionReportingOptions
            {
                EventSink = (name, props, o) => { customCalls++; return false; },
                FlushAction = () => { }
            });
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, _tempDir, isEditor: false,
                codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
            Assert.AreEqual(
                ExceptionSubmissionOutcome.TransientFailure,
                ExceptionReporter.ReportCustomException("CustomFault", "slow disk", "at POB.Custom.Loop()"));
            Assert.AreEqual(
                ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup,
                ExceptionReporter.ReportCustomException("CustomFault", "slow disk", "at POB.Custom.Loop()"));
            Assert.AreEqual(1, customCalls, "Immediate duplicate ReportCustomException during failure backoff must not stall sink again");

            // R2-I10: Numeric JSON props.code_revision (18500) MUST still match gen=16 Allow and block stale gen=15 422!
            ExceptionPolicyStore.Reset();
            var build18500 = new ExceptionBuildIdentity("POB", "EA 0.8.1", "18500", "", "WindowsPlayer", "pc", "steam", false);
            string allow16 = "{\"schema\":1,\"generation\":16,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"windowsplayer\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"18500\",\"action\":\"allow\",\"ttl_seconds\":900}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(allow16, build18500));
            string qNumDir = Path.Combine(_tempDir, "q_numeric_rev");
            using var numStore = new FileEventQueueStore(qNumDir, maxEvents: 100, minFreeDiskBytes: 0);
            string idNum = "POB:" + new string('8', 32);
            string numericRevEvent =
                $"{{\"event_id\":\"{idNum}\",\"schema_version\":2,\"app_id\":\"POB\",\"event\":\"app_exception\",\"app_version\":\"EA 0.8.1\",\"platform\":\"WindowsPlayer\",\"platform_family\":\"pc\",\"store_channel\":\"steam\",\"is_editor\":false,\"props\":{{\"code_revision\":18500}}}}";
            Assert.IsTrue(numStore.Enqueue(idNum, numericRevEvent, true));
            string stale422Num =
                $"{{\"schema_version\":2,\"ok\":false,\"accepted\":0,\"duplicates\":0,\"rejected\":1,\"total\":1,\"results\":[" +
                $"{{\"index\":0,\"event_id\":\"{idNum}\",\"status\":\"rejected\",\"http_status\":422,\"reason\":\"obsolete_exception_build\",\"policy_generation\":15}}]}}";
            using var tNum = new BatchEventTransport(
                "https://upload.zerogamestudio.com", "secret-test-value", "POB", numStore,
                new SingleResponseHttpClient(new BatchHttpResult(false, 422, stale422Num, null, false)),
                nowSeconds: () => 120.0, nextRandomUnit: () => 0.0);
            Assert.AreEqual(1, tNum.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.AreEqual(1, numStore.Count, "Numeric code_revision event must match Allow and resist stale gen=15 422");
            Assert.AreEqual(0, tNum.ObsoleteExceptionDroppedCount);

            // R2-M01: Watermark advances past >64 foreign stray files to drain own-app file #66!
            ExceptionReporter.ResetForTests();
            _captured.Clear();
            string wmDir = Path.Combine(_tempDir, "wm_test");
            string wmLegacyDir = Path.Combine(wmDir, "Diagnostics", "pending-fatals");
            Directory.CreateDirectory(wmLegacyDir);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int i = 0; i < 66; i++)
            {
                File.WriteAllText(
                    Path.Combine(wmLegacyDir, $"fatal-a{i:D3}.v1.json"),
                    $"{{\"schema\":1,\"eventId\":\"other.fatal.{i:D32}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"other\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"Other.X()\",\"appId\":\"OTHER\"}}");
            }
            string ownBehind66 = Path.Combine(wmLegacyDir, "fatal-z999.v1.json");
            File.WriteAllText(
                ownBehind66,
                $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"own behind 66\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"POB.Own.Run()\",\"appId\":\"POB\",\"appVersion\":\"EA 0.8.1\",\"codeRevision\":\"18500\",\"platform\":\"WindowsPlayer\",\"platformFamily\":\"pc\",\"storeChannel\":\"steam\"}}");
            ExceptionReporter.Enable(CreateOptions(enableLegacyUnpartitionedReplay: true));
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, wmDir, isEditor: false,
                codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
            for (int pass = 0; pass < 4 && File.Exists(ownBehind66); pass++)
                ExceptionReporter.ReplayPendingWorkerFatalForTests(wmDir);
            Assert.IsFalse(File.Exists(ownBehind66), "Watermark must advance past 66 foreign files to drain own-app file");
            Assert.AreEqual(1, _captured.Count);

            // R2-M05: 33 distinct Allow scopes at gen=16 must still protect evicted scope #0 via overflow guard!
            ExceptionPolicyStore.Reset();
            var build0 = new ExceptionBuildIdentity("POB", "EA 0.8.1", "10000", "", "WindowsPlayer", "pc", "steam", false);
            for (int r = 0; r < 33; r++)
            {
                string rev = (10000 + r).ToString();
                var b = new ExceptionBuildIdentity("POB", "EA 0.8.1", rev, "", "WindowsPlayer", "pc", "steam", false);
                string allowR = $"{{\"schema\":1,\"generation\":16,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"windowsplayer\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"{rev}\",\"action\":\"allow\",\"ttl_seconds\":900}}";
                Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(allowR, b));
            }
            string mute0Gen16 = "{\"schema\":1,\"generation\":16,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"windowsplayer\",\"store_channel\":\"steam\",\"app_version\":\"EA 0.8.1\",\"code_revision\":\"10000\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}";
            Assert.IsFalse(ExceptionPolicyStore.ApplyHeader(mute0Gen16, build0), "Overflowed same-gen allow must still reject gen=16 mute");
            Assert.IsTrue(ExceptionPolicyStore.HasNewerAllowConflict(build0, 15), "Overflowed gen=16 allow must still flag stale gen=15 422 conflict");
            // R3-M05: Unversioned legacy 422 (gen=0, no policy header) must also honor overflowed allow within TTL!
            Assert.IsTrue(ExceptionPolicyStore.HasNewerAllowConflict(build0, 0), "Overflowed allow must protect against unversioned gen=0 422 within TTL");
        }

        [Test]
        public void Round3Residuals_UnownedLegacyAuxProviderMissingVersionNonRecurringDurableAndSessionSwitch()
        {
            // R3-I01 & R3-I02 & R3-I08:
            AnalyticsService.ResetForTests();
            try
            {
                string pobDir = Path.Combine(_tempDir, "r3_pob_q");
                string otherDir = Path.Combine(_tempDir, "r3_other_q");
                using var pobStore = new FileEventQueueStore(pobDir, maxEvents: 16, minFreeDiskBytes: 0);
                using var otherStore = new FileEventQueueStore(otherDir, maxEvents: 16, minFreeDiskBytes: 0);
                using var provPob = new ZGSServerProvider("https://upload.zerogamestudio.com", "secret-test-value", "POB", pobStore, storeChannel: "steam");
                using var provOther = new ZGSServerProvider("https://upload.zerogamestudio.com", "secret-test-value", "OTHER", otherStore, storeChannel: "steam");
                var auxMemory = new AlwaysAcceptAuxiliaryProvider();
                AnalyticsService.AddProvider(provPob);
                AnalyticsService.AddProvider(provOther);
                AnalyticsService.AddProvider(auxMemory);
                AnalyticsService.Initialize();

                // R3-I01: Shared legacy dir unowned record (missing appId) MUST be preserved even with pass-through EventSink!
                string sharedRoot = Path.Combine(_tempDir, "r3_shared");
                string sharedLegacy = Path.Combine(sharedRoot, "Diagnostics", "pending-fatals");
                Directory.CreateDirectory(sharedLegacy);
                long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string unownedValid = Path.Combine(sharedLegacy, "fatal-slot-0.v1.json");
                string unownedBadHash = Path.Combine(sharedLegacy, "fatal-slot-1.v1.json");
                File.WriteAllText(unownedValid, $"\ufeff{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"unowned\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"X.Y()\"}}");
                File.WriteAllText(unownedBadHash, $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs},\"exceptionType\":\"System.Exception\",\"message\":\"bad\",\"stackHash\":\"\",\"stackTop\":\"X.Y()\"}}");

                ExceptionReporter.ResetForTests();
                ExceptionReporter.Enable(new ExceptionReportingOptions
                {
                    EnableLegacyUnpartitionedReplay = true,
                    EventSink = AnalyticsService.TryLogEvent,
                    FlushAction = () => { }
                });
                ExceptionReporter.ConfigureMainThreadForTests(
                    Thread.CurrentThread.ManagedThreadId, sharedRoot, isEditor: false,
                    codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
                Assert.IsFalse(ExceptionReporter.ReplayPendingWorkerFatalForTests(sharedRoot));
                Assert.IsTrue(File.Exists(unownedValid), "Unowned shared legacy record must remain untouched with >1 server providers even via pass-through sink");
                Assert.IsTrue(File.Exists(unownedBadHash), "Unowned shared legacy record with bad hash must NOT be deleted before ownership proof");
                Assert.AreEqual(1, pobStore.Count, "POB store must only contain session_start");

                // R3-I02: Auxiliary always-accept provider MUST NOT mask a failed target ZGSServerProvider on worker_thread_replay!
                Assert.IsFalse(AnalyticsService.TryLogEvent(
                    "app_exception",
                    new Dictionary<string, object>
                    {
                        ["worker_thread_replay"] = true,
                        ["app_id"] = "NONEXISTENT_APP",
                        ["app_version"] = "EA 0.8.1",
                        ["platform"] = "WindowsPlayer",
                        ["store_channel"] = "steam",
                    },
                    new AnalyticsEventOptions(durable: true)));
                Assert.AreEqual(1, auxMemory.Calls, "Auxiliary provider may still receive copy without overriding target failure");

                // R3-I08: Direct worker_thread_replay missing app_version uses "unknown", marks incomplete, and skips running-version mute!
                ExceptionPolicyStore.Reset();
                var snap = DeviceInfo.GetCachedOrCaptureSnapshot();
                var currentBuild = new ExceptionBuildIdentity("POB", snap.AppVersion, "", "", snap.Platform, snap.PlatformFamily, "steam", false);
                string runningMute = $"{{\"schema\":1,\"generation\":30,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"{snap.Platform.ToLowerInvariant()}\",\"store_channel\":\"steam\",\"app_version\":\"{snap.AppVersion}\",\"code_revision\":\"\",\"action\":\"mute_app_exception\",\"ttl_seconds\":900}}";
                Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(runningMute, currentBuild));

                int beforeCount = pobStore.Count;
                Assert.IsTrue(provPob.TryLogEvent(
                    "app_exception",
                    new Dictionary<string, object>
                    {
                        ["worker_thread_replay"] = true,
                        ["app_id"] = "POB",
                        ["platform"] = snap.Platform,
                        ["store_channel"] = "steam",
                    },
                    new AnalyticsEventOptions(durable: true)));
                Assert.AreEqual(beforeCount + 1, pobStore.Count, "Direct replay omitting app_version must not be muted as running version");
                string[] pobSnap = pobStore.GetPendingJsonSnapshot();
                string replayJson = pobSnap[pobSnap.Length - 1];
                Assert.IsTrue(AnalyticsJsonWriter.TryReadRootStringField(replayJson, "app_version", out string topVer));
                Assert.AreEqual("unknown", topVer);
                StringAssert.Contains("\"worker_thread_replay_incomplete_identity\":true", replayJson);
            }
            finally
            {
                AnalyticsService.ResetForTests();
            }

            // R3-I09: ReportCustomException with recurring=false, durable=true STILL applies backoff AND bounds failed cache!
            ExceptionReporter.ResetForTests();
            int nonRecCalls = 0;
            ExceptionReporter.Enable(new ExceptionReportingOptions
            {
                EventSink = (n, p, o) => { nonRecCalls++; return false; },
                FlushAction = () => { }
            });
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, _tempDir, isEditor: false,
                codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
            Assert.AreEqual(
                ExceptionSubmissionOutcome.TransientFailure,
                ExceptionReporter.ReportCustomException("Fault", "msg", "at POB.NonRec.Run()", fatal: false, recurring: false, durable: true));
            Assert.AreEqual(
                ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup,
                ExceptionReporter.ReportCustomException("Fault", "msg", "at POB.NonRec.Run()", fatal: false, recurring: false, durable: true));
            Assert.AreEqual(1, nonRecCalls, "Non-recurring durable custom exception must back off on repeated failure");

            // R3-M03: Replay loop switching session inside FlushAction MUST stop before processing second legacy file!
            ExceptionReporter.ResetForTests();
            string swRoot = Path.Combine(_tempDir, "r3_switch");
            string swLegacy = Path.Combine(swRoot, "Diagnostics", "pending-fatals");
            Directory.CreateDirectory(swLegacy);
            long nowMs2 = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string slot0 = Path.Combine(swLegacy, "fatal-slot-0.v1.json");
            string slot1 = Path.Combine(swLegacy, "fatal-slot-1.v1.json");
            File.WriteAllText(slot0, $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs2},\"exceptionType\":\"System.Exception\",\"message\":\"s0\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"POB.S0()\",\"appId\":\"POB\",\"appVersion\":\"EA 0.8.1\",\"platform\":\"WindowsPlayer\",\"storeChannel\":\"steam\"}}");
            File.WriteAllText(slot1, $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs2},\"exceptionType\":\"System.Exception\",\"message\":\"s1\",\"stackHash\":\"1123456789abcdef\",\"stackTop\":\"POB.S1()\",\"appId\":\"POB\",\"appVersion\":\"EA 0.8.1\",\"platform\":\"WindowsPlayer\",\"storeChannel\":\"steam\"}}");
            int oldSinkCalls = 0;
            int newSinkCalls = 0;
            ExceptionReporter.Enable(new ExceptionReportingOptions
            {
                EnableLegacyUnpartitionedReplay = true,
                EventSink = (n, p, o) => { oldSinkCalls++; return true; },
                FlushAction = () =>
                {
                    ExceptionReporter.Disable();
                    ExceptionReporter.Enable(new ExceptionReportingOptions
                    {
                        EnableLegacyUnpartitionedReplay = false,
                        EventSink = (n, p, o) => { newSinkCalls++; return true; },
                        FlushAction = () => { }
                    });
                }
            });
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, swRoot, isEditor: false,
                codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
            Assert.IsFalse(ExceptionReporter.ReplayPendingWorkerFatalForTests(swRoot));
            Assert.AreEqual(1, oldSinkCalls);
            Assert.AreEqual(0, newSinkCalls, "Second legacy file must NOT be replayed into new session that disabled legacy migration");
            Assert.IsTrue(File.Exists(slot1), "Second legacy file must remain on disk after session switch");

            // R3-M03 (NotifySuppressedException): Session switch inside ExceptionTypeUnwrapper must drop the stale event!
            ExceptionReporter.ResetForTests();
            int notifyNewSinkCalls = 0;
            ExceptionReporter.Enable(new ExceptionReportingOptions
            {
                ExceptionTypeUnwrapper = candidate =>
                {
                    ExceptionReporter.Disable();
                    ExceptionReporter.Enable(new ExceptionReportingOptions
                    {
                        EventSink = (n, p, o) => { notifyNewSinkCalls++; return true; },
                        FlushAction = () => { }
                    });
                    return "Unwrapped";
                },
                EventSink = (n, p, o) => true,
                FlushAction = () => { }
            });
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, _tempDir, isEditor: false,
                codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
            Assert.AreEqual(
                ExceptionSubmissionOutcome.Disabled,
                ExceptionReporter.NotifySuppressedException(exceptionType: null, message: "WrapperException: InnerFault: boom", stackTrace: "at POB.Notify.Run()"));
            Assert.AreEqual(0, notifyNewSinkCalls, "NotifySuppressedException must not leak into new session switched during unwrapper");

            // R3-I09-cache: Bounded failed backoff dictionary under 80 distinct failing stacks!
            ExceptionReporter.ResetForTests();
            ExceptionReporter.Enable(new ExceptionReportingOptions
            {
                EventSink = (n, p, o) => false,
                FlushAction = () => { }
            });
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, _tempDir, isEditor: false,
                codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
            for (int i = 0; i < 80; i++)
            {
                ExceptionReporter.ReportCustomException("Fault", "msg", $"at POB.Overflow{i}.Run()", fatal: false, recurring: false, durable: true);
            }
            var stacksField = typeof(ExceptionReporter).GetField("ReportedStacks", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(stacksField);
            var stacksDict = stacksField.GetValue(null) as System.Collections.ICollection;
            Assert.IsNotNull(stacksDict);
            Assert.LessOrEqual(stacksDict.Count, 64, "Failed-only backoff entries must stay bounded <= 64");

            // R3-M01: 130 foreign stray files + 1 POB file at the end drains in <= 5 passes (within MaxAutoReplayFollowUpPasses=16)!
            ExceptionReporter.ResetForTests();
            string bigRoot = Path.Combine(_tempDir, "r3_130_foreign");
            string bigLegacy = Path.Combine(bigRoot, "Diagnostics", "pending-fatals");
            Directory.CreateDirectory(bigLegacy);
            for (int i = 0; i < 130; i++)
            {
                string f = Path.Combine(bigLegacy, $"fatal-a{i:D3}.v1.json");
                File.WriteAllText(f, $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs2},\"exceptionType\":\"System.Exception\",\"message\":\"other\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"Other.Run()\",\"appId\":\"OTHER\"}}");
            }
            string pobTail = Path.Combine(bigLegacy, "fatal-z999.v1.json");
            File.WriteAllText(pobTail, $"{{\"schema\":1,\"eventId\":\"zgs.fatal.{Guid.NewGuid():N}\",\"occurredAtUnixMs\":{nowMs2},\"exceptionType\":\"System.Exception\",\"message\":\"tail\",\"stackHash\":\"0123456789abcdef\",\"stackTop\":\"POB.Tail()\",\"appId\":\"POB\",\"appVersion\":\"EA 0.8.1\",\"platform\":\"WindowsPlayer\",\"storeChannel\":\"steam\"}}");
            int tailDelivered = 0;
            ExceptionReporter.Enable(new ExceptionReportingOptions
            {
                EnableLegacyUnpartitionedReplay = true,
                EventSink = (n, p, o) => { tailDelivered++; return true; },
                FlushAction = () => { }
            });
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, bigRoot, isEditor: false,
                codeRevision: "20818", appVersion: "EA 0.8.2", appId: "POB");
            for (int pass = 0; pass < 6 && tailDelivered == 0; pass++)
                ExceptionReporter.ReplayPendingWorkerFatalForTests(bigRoot);
            Assert.AreEqual(1, tailDelivered, "POB record behind 130 foreign files must drain within auto follow-up passes");
            Assert.IsFalse(File.Exists(pobTail));
        }

        [Test]
        public void NeonAuditResiduals_AsciiHeadersExplicitDeliveryNormalizedChannelAndThrowingUnwrapper()
        {
            // N-I03: Non-ASCII Application.version (e.g. "v生产验收-D", "0.8.1-测试") MUST be omitted from
            // X-ZGS-Client-Version header so UnityWebRequest never throws and Edge falls back to UTF-8 JSON body.
            string qDir = Path.Combine(_tempDir, "neon_ascii_hdr");
            using (var store = new FileEventQueueStore(qDir, maxEvents: 16, minFreeDiskBytes: 0))
            {
                string idAscii = "POB:" + new string('a', 32);
                string evtJson = $"{{\"schema_version\":2,\"app_id\":\"POB\",\"event_id\":\"{idAscii}\",\"event\":\"session_start\",\"user_id\":\"u\",\"session_id\":\"s\",\"ts\":1735000000000,\"seq\":1,\"app_version\":\"0.8.1-测试\",\"platform\":\"WindowsPlayer\",\"platform_family\":\"pc\",\"store_channel\":\"steam\",\"is_editor\":false,\"props\":{{}}}}";
                Assert.IsTrue(store.Enqueue(idAscii, evtJson, true));
                string okResp =
                    $"{{\"schema_version\":2,\"ok\":true,\"accepted\":1,\"duplicates\":0,\"rejected\":0,\"total\":1,\"results\":[{{\"index\":0,\"event_id\":\"{idAscii}\",\"status\":\"accepted\",\"http_status\":200}}]}}";
                var fakeHttp = new SingleResponseHttpClient(new BatchHttpResult(false, 200, okResp, null, false));
                using var transport = new BatchEventTransport(
                    "https://upload.zerogamestudio.com",
                    "secret-test-value",
                    "POB",
                    store,
                    fakeHttp,
                    nowSeconds: () => 90.0,
                    nextRandomUnit: () => 0.0,
                    clientRevisionProvider: () => "20818",
                    clientVersionProvider: () => "0.8.1-测试",
                    clientChannelProvider: () => "steam",
                    clientPlatformProvider: () => "WindowsPlayer",
                    clientPlatformFamilyProvider: () => "pc");
                Assert.AreEqual(1, transport.FlushOnceAsyncForTests().GetAwaiter().GetResult());
                Assert.IsNotNull(fakeHttp.LastRequest);
                Assert.IsTrue(string.IsNullOrEmpty(fakeHttp.LastRequest.ClientVersion), "Non-ASCII version must be omitted from HTTP header");
                Assert.AreEqual("20818", fakeHttp.LastRequest.ClientRevision);
            }

            // N-I04: Explicit ConfigureEventDelivery(validCred, development: false) on Release Player sets
            // RuntimeBuildPurpose=Release and enables EnableExceptionReporting().
            var resetMethod = typeof(AnalyticsBootstrap).GetMethod("ResetStartup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.IsNotNull(resetMethod);
            AnalyticsService.ResetForTests();
            ExceptionReporter.ResetForTests();
            resetMethod.Invoke(null, null);
            var cfg = UnityEngine.ScriptableObject.CreateInstance<ZGSAnalyticsConfig>();
            try
            {
                cfg.EnableAnalytics = true;
                cfg.appId = "POB";
                cfg.zgsServerUrl = "https://example.invalid";
                cfg.useMemoryOnlyEventStore = true;
                AnalyticsBootstrap.ConfigureEventDelivery("valid-prod-secret-0123456789", development: false);
                AnalyticsBootstrap.EnableExceptionReporting();
                AnalyticsBootstrap.Initialize(cfg, editor: false, isDebugBuild: false);
                Assert.AreEqual(AnalyticsBuildPurpose.Release, AnalyticsBootstrap.RuntimeBuildPurpose);
                Assert.IsTrue(ExceptionReporter.IsEnabled, "Explicit Release ConfigureEventDelivery must enable ExceptionReporter");

                // Debug Player build must stay fail-closed even with explicit ConfigureEventDelivery(..., development: false).
                AnalyticsService.Shutdown();
                ExceptionReporter.ResetForTests();
                AnalyticsService.ResetForTests();
                resetMethod.Invoke(null, null);
                AnalyticsBootstrap.ConfigureEventDelivery("valid-prod-secret-0123456789", development: false);
                AnalyticsBootstrap.EnableExceptionReporting();
                AnalyticsBootstrap.Initialize(cfg, editor: false, isDebugBuild: true);
                Assert.AreEqual(AnalyticsBuildPurpose.Off, AnalyticsBootstrap.RuntimeBuildPurpose);
                Assert.IsFalse(ExceptionReporter.IsEnabled, "Debug Player build must remain fail-closed");
            }
            finally
            {
                AnalyticsService.Shutdown();
                UnityEngine.Object.DestroyImmediate(cfg);
                ExceptionReporter.ResetForTests();
                AnalyticsService.ResetForTests();
                resetMethod.Invoke(null, null);
            }

            // N-M04 & N-M05: Invalid raw AnalyticsConfig.StoreChannel resolves canonically in RefreshMainThreadSnapshot,
            // and a throwing ExceptionTypeUnwrapper falls back cleanly instead of escaping.
            ExceptionReporter.ResetForTests();
            string prevStoreChannel = AnalyticsConfig.StoreChannel;
            try
            {
                AnalyticsConfig.StoreChannel = "InvalidTypoChannel";
                ExceptionReporter.Enable(new ExceptionReportingOptions
                {
                    ExceptionTypeUnwrapper = _ => throw new InvalidOperationException("boom"),
                    EventSink = (n, p, o) => true,
                    FlushAction = () => { }
                });
                string resolved = ExceptionReporter.ExtractExceptionType("WrapperException: InnerException: detail");
                Assert.AreEqual("WrapperException", resolved, "Throwing unwrapper must fall back cleanly to outer candidate");
                string resolvedChannel = DeviceInfo.ResolveEffectiveStoreChannel(null, out _);
                Assert.IsTrue(DeviceInfo.IsValidStoreChannel(resolvedChannel), "Resolved channel must be a canonical v2 store_channel");
                Assert.AreNotEqual("invalidtypochannel", resolvedChannel);
            }
            finally
            {
                AnalyticsConfig.StoreChannel = prevStoreChannel;
                ExceptionReporter.ResetForTests();
            }
        }

        private static Exception CreateThrownException(string message, int site)
        {
            try
            {
                if (site == 0) ThrowSiteA(message);
                else if (site == 1) ThrowSiteB(message);
                else ThrowSiteC(message);
            }
            catch (Exception ex) { return ex; }
            return new Exception(message);
        }

        private static void ThrowSiteA(string msg) => throw new IOException(msg, new TaskCanceledException("inner timeout"));
        private static void ThrowSiteB(string msg) => throw new InvalidOperationException(msg);
        private static void ThrowSiteC(string msg) => throw new ArgumentException(msg);

        [Test]
        public void UnobservedTaskQueue_UnwrapsFiltersCapsAndDrainsSafelyOnMainThread()
        {
            ExceptionReporter.Enable(CreateOptions());
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId,
                _tempDir,
                isEditor: false,
                appVersion: "EA 0.8.2",
                codeRevision: "20818");

            // 1. Pure cancellation & all-cancellation AggregateException are dropped
            Assert.IsFalse(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(new TaskCanceledException("canceled")));
            Assert.IsFalse(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(
                new AggregateException(new OperationCanceledException("c1"), new TaskCanceledException("c2"))));

            // 2. Non-cancellation wrapper around TaskCanceledException (e.g. IOException timeout) MUST be preserved!
            var timeoutWrapper = CreateThrownException("socket timeout", 0);
            Assert.IsTrue(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(new AggregateException(timeoutWrapper)));

            // 3. Deep AggregateException chain (> 8 levels) MUST fail open (never silently return null)
            Exception deep = CreateThrownException("deep root cause", 1);
            for (int i = 0; i < 10; i++)
                deep = new AggregateException(deep);
            Assert.IsNotNull(ExceptionReporter.UnwrapUnobservedException(deep));
            Assert.IsTrue(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(deep));

            // 4. Distinct thrown stack + bounded queue cap (max 8 entries total -> 6 more succeed, 9th dropped)
            Assert.IsTrue(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(CreateThrownException("distinct arg fault", 2)));
            for (int i = 0; i < 5; i++)
                Assert.IsTrue(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(new Exception($"bg error {i}")));
            Assert.IsFalse(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(new Exception("overflow 9th")));

            // 5. Main-thread drain emits all distinct queued stacks (> 1) and empties queue
            int drained = ExceptionReporter.TryDrainPendingUnobservedTaskExceptionsOnMainThread();
            Assert.GreaterOrEqual(drained, 3, "Distinct thrown stacks must each drain into app_exception");
            Assert.AreEqual(0, ExceptionReporter.TryDrainPendingUnobservedTaskExceptionsOnMainThread(), "Second drain must be empty no-op");
            Assert.IsTrue(_captured.Any(e => e.EventName == "app_exception" && (string)e.Props["exception_type"] == "System.IO.IOException"));

            // 6. Session generation isolation across Disable()/Enable() discards stale Session 1 items
            _captured.Clear();
            Assert.IsTrue(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(CreateThrownException("stale session 1", 1)));
            ExceptionReporter.Disable();
            ExceptionReporter.Enable(CreateOptions());
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId, _tempDir, isEditor: false, appVersion: "EA 0.8.2", codeRevision: "20818");
            Assert.AreEqual(0, ExceptionReporter.TryDrainPendingUnobservedTaskExceptionsOnMainThread(), "Disable+Enable must discard previous session queue");

            // 7. Re-enabling with opt-out (without Disable) clears buffered queue and prevents further capture
            Assert.IsTrue(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(CreateThrownException("queued before opt-out", 1)));
            var optOut = CreateOptions();
            optOut.EnableUnobservedTaskExceptionCapture = false;
            ExceptionReporter.Enable(optOut);
            Assert.AreEqual(0, ExceptionReporter.TryDrainPendingUnobservedTaskExceptionsOnMainThread(), "Enable(optOut) must clear pending queue");
            Assert.IsFalse(ExceptionReporter.EnqueueUnobservedTaskExceptionForTests(new InvalidOperationException("disabled")));

            // 8. EditMode CoroutineRunner guard & FeedbackUploadQueue null-runner guard
            Assert.IsNull(CoroutineRunner.Instance, "CoroutineRunner.Instance must return null in EditMode");
            Assert.DoesNotThrow(() => FeedbackUploadQueue.StartBackgroundProcessing());
        }

        [Test]
        public void ReportResourceLoadFailure_DedupesChainedOpsSanitizesPathsAndHonorsMutePolicy()
        {
            ExceptionReporter.Enable(CreateOptions());
            ExceptionReporter.ConfigureMainThreadForTests(
                Thread.CurrentThread.ManagedThreadId,
                _tempDir,
                isEditor: false,
                appVersion: "EA 0.8.2",
                codeRevision: "20818",
                storeChannel: "steam");

            // 1. Chained loader failures for the same asset key collapse into 1 non-durable app_exception
            var first = ExceptionReporter.ReportResourceLoadFailure(
                "InvalidKeyException",
                "CompletedOperation",
                "Audio/CatBar4",
                "missing addressables key CatBar4");
            var second = ExceptionReporter.ReportResourceLoadFailure(
                "InvalidKeyException",
                "ChainOperation",
                "Audio/CatBar4",
                "outer chain failed");
            Assert.AreEqual(ExceptionSubmissionOutcome.Enqueued, first);
            Assert.AreEqual(ExceptionSubmissionOutcome.SuppressedByQuotaOrDedup, second);
            Assert.AreEqual(1, _captured.Count);
            Assert.AreEqual("Audio/CatBar4", _captured[0].Props["resource_key"]);
            Assert.AreEqual("CompletedOperation", _captured[0].Props["resource_operation"]);
            Assert.IsFalse(_captured[0].Options.Durable);
            Assert.AreEqual("ZGS.Analytics.ResourceLoadFailure.Audio/CatBar4 ()", _captured[0].Props["stack_top"]);

            // 2. OS paths, file:// / jar:file:// URIs, fragments, queries, and embedded paths are rejected cleanly
            foreach (string badKey in new[] {
                "C:\\Users\\alice\\secret.ogg",
                "/Users/bob/secret.ogg",
                "file:///C:/Users/alice/secret.ogg",
                "file:///Users/bob/secret.ogg",
                "jar:file:///data/app/a.apk!/x",
                "\\Users\\alice\\secret.ogg",
                "bundle(C:\\Users\\alice\\secret.ogg)",
                "Audio/CatBar4?token=123",
                "Audio/CatBar4#secret=1",
                "Audio/../secret"
            })
            {
                Assert.AreEqual("unknown", ExceptionReporter.SanitizeResourceKey(badKey), $"Must reject unsafe key: {badKey}");
            }
            Assert.AreEqual("CatBar4", ExceptionReporter.SanitizeResourceKey("CatBar4"));
            Assert.AreEqual("CatBar4", ExceptionReporter.Sanitize("CatBar4", "ar"));
            Assert.AreEqual("ResourceLoad", ExceptionReporter.SanitizeResourceOperation("LoadBundle(C:\\Users\\alice\\foo.ab)"));

            var unsafeRes = ExceptionReporter.ReportResourceLoadFailure(
                null,
                "LoadBundle(C:\\Users\\alice\\foo.ab)",
                "file:///C:/Users/alice/secret.ogg",
                "failed reading C:\\Users\\alice\\secret.ogg");
            Assert.AreEqual(ExceptionSubmissionOutcome.Enqueued, unsafeRes);
            Assert.AreEqual("ResourceLoadException", _captured[1].Props["exception_type"]);
            Assert.AreEqual("unknown", _captured[1].Props["resource_key"]);
            Assert.AreEqual("ResourceLoad", _captured[1].Props["resource_operation"]);
            StringAssert.DoesNotContain("alice", (string)_captured[1].Props["message"]);
            StringAssert.DoesNotContain("alice", (string)_captured[1].Props["stack_top"]);
            Assert.AreEqual("ZGS.Analytics.ResourceLoadFailure.ResourceLoad ()", _captured[1].Props["stack_top"]);

            // 3. Leading-dot keys & pure non-ASCII keys never emit '..' and fall back to safeOp cleanly
            Assert.AreEqual(ExceptionSubmissionOutcome.Enqueued,
                ExceptionReporter.ReportResourceLoadFailure("InvalidKeyException", "...Load", ".manifest"));
            Assert.AreEqual("ZGS.Analytics.ResourceLoadFailure.manifest ()", _captured[2].Props["stack_top"]);
            StringAssert.DoesNotContain("..", (string)_captured[2].Props["stack_top"]);

            Assert.AreEqual(ExceptionSubmissionOutcome.Enqueued,
                ExceptionReporter.ReportResourceLoadFailure("InvalidKeyException", "LoadLocalizedAsset", "中文资源"));
            Assert.AreEqual("ZGS.Analytics.ResourceLoadFailure.LoadLocalizedAsset ()", _captured[3].Props["stack_top"]);

            // 4. Throwing extraProperties never escapes ReportResourceLoadFailure
            var throwingExtras = new ThrowingReadOnlyDictionary();
            Assert.AreEqual(ExceptionSubmissionOutcome.TransientFailure,
                ExceptionReporter.ReportResourceLoadFailure("InvalidKeyException", "LoadAsset", "Audio/ThrowTest", extraProperties: throwingExtras));

            // 5. Server mute policy suppresses ReportResourceLoadFailure without consuming quota
            var build = new ExceptionBuildIdentity("POB", "EA 0.8.2", "20818", "", "WindowsPlayer", "pc", "steam", false);
            string muteHeader = "{\"schema\":1,\"generation\":30,\"app_id\":\"POB\",\"environment\":\"release\",\"platform_group\":\"*\",\"store_channel\":\"steam\",\"app_version\":\"0.8.2\",\"code_revision\":\"20818\",\"action\":\"mute_app_exception\",\"ttl_seconds\":300}";
            Assert.IsTrue(ExceptionPolicyStore.ApplyHeader(muteHeader, build));
            var muted = ExceptionReporter.ReportResourceLoadFailure("InvalidKeyException", "LoadAsset", "Audio/BossTheme");
            Assert.AreEqual(ExceptionSubmissionOutcome.MutedByPolicy, muted);
            Assert.AreEqual(4, _captured.Count);
        }

        private sealed class ThrowingReadOnlyDictionary : IReadOnlyDictionary<string, object>
        {
            public object this[string key] => throw new InvalidOperationException("boom");
            public IEnumerable<string> Keys => throw new InvalidOperationException("boom");
            public IEnumerable<object> Values => throw new InvalidOperationException("boom");
            public int Count => throw new InvalidOperationException("boom");
            public bool ContainsKey(string key) => throw new InvalidOperationException("boom");
            public IEnumerator<KeyValuePair<string, object>> GetEnumerator() => throw new InvalidOperationException("boom");
            public bool TryGetValue(string key, out object value) => throw new InvalidOperationException("boom");
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => throw new InvalidOperationException("boom");
        }

        private sealed class AlwaysAcceptAuxiliaryProvider : IAnalyticsEnqueueProvider
        {
            public int Calls { get; private set; }
            public void Initialize(string userId) { }
            public void LogEvent(string eventName, Dictionary<string, object> parameters = null) { Calls++; }
            public bool TryLogEvent(string eventName, Dictionary<string, object> parameters, AnalyticsEventOptions options) { Calls++; return true; }
            public void SetUserProperty(string key, object value) { }
            public void TrackScreen(string screenName) { }
            public void LogError(string error, string stackTrace) { }
        }

        private sealed class SingleResponseHttpClient : IEventBatchHttpClient
        {
            private readonly BatchHttpResult _result;
            public BatchHttpRequest LastRequest { get; private set; }

            public SingleResponseHttpClient(BatchHttpResult result) => _result = result;

            public Task<BatchHttpResult> SendAsync(BatchHttpRequest request, CancellationToken cancellationToken = default)
            {
                LastRequest = request;
                return Task.FromResult(_result);
            }
        }
    }
}
