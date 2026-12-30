using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ZeroEngine.Console.Security;

namespace ZeroEngine.Console.Tests
{
    [TestFixture]
    public sealed class ConsoleAccessSecurityTests
    {
        private const long HistoricalNow = 1700000600L;
        private const long Year2099Now = 4070908800L;
        private const string UnitKeyId = "unit-k1";
        private const string UnitPublicKeyHex = "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a";
        private const string SampleDeviceRawGuid = "11111111-2222-3333-4444-555555555555";
        private const string SampleDeviceFingerprint = "win:72bbc4e846180d73a38eeac2f7736904";

        // Expired 2023 historical smoke token signed with StudioQaKeyrings.ZeroGameStudioV1 active key (POBQA1 legacy prefix).
        private const string StudioLegacyPobToken2023 =
            "POBQA1.eyJ2IjoxLCJraWQiOiJwb2ItcWEtMjAyNnE0IiwiYXBwIjoicG9iIiwiaWQiOiJzbW9rZS10ZXN0LXRpY2tldC0yMDIzIiwiaWF0IjoxNzAwMDAwMDAwLCJleHAiOjE3MDAwODY0MDAsInNjb3BlcyI6WyJjb25zb2xlLnJlYWRvbmx5IiwiY29uc29sZS5nYW1lcGxheSIsInJ1bm5lci5hdXRvbWF0aW9uIl0sImlzb2xhdGVfc2F2ZSI6dHJ1ZX0.q9kSKlQM3yiAPSACs1XjhvOx6th-wcHJkTDZpMvMo5yHfcpJgG5lNxlbmCwpBHOwzZ2izirimPEQIUlYuqyBDA";

        // Unit-key tokens (POBQA1 + ZGSQA1 vectors).
        private const string LegacyReadonlyToken =
            "POBQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoicG9iIiwiaWQiOiJyby0xIiwiaWF0IjoxNzk4MTcxMjAwLCJleHAiOjE3OTgxNzQ4MDAsInNjb3BlcyI6WyJjb25zb2xlLnJlYWRvbmx5Il0sImlzb2xhdGVfc2F2ZSI6dHJ1ZX0.c40SDd0K0n4iQBhBJeNpkkf9XN3_e1jeVXjrAith9Vvsr9YEeTfDH1Kd6XY-2mi1aVPJ2HSUx6p9xX3bRoEwAA";

        private const string LegacyUnboundGameplayToken =
            "POBQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoicG9iIiwiaWQiOiJncC0xIiwiaWF0IjoxNzk4MTcxMjAwLCJleHAiOjE3OTgxNzQ4MDAsInNjb3BlcyI6WyJjb25zb2xlLmdhbWVwbGF5Il0sImlzb2xhdGVfc2F2ZSI6ZmFsc2V9.pVplfaj_ZU9iM-oeLA752spxcOnnpEXDH-RtD9zcqwi0dZtnKp45rDbhJWvK-1URhz_okgSR_eY1fOYJlb8_BQ";

        private const string LegacyDevicePermanentWildcardToken =
            "POBQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoiKiIsImlkIjoiZGV2LXBjLWZvcmV2ZXIiLCJpYXQiOjE3MDAwMDAwMDAsImV4cCI6MCwic2NvcGVzIjpbImNvbnNvbGUucmVhZG9ubHkiLCJjb25zb2xlLmdhbWVwbGF5Il0sImlzb2xhdGVfc2F2ZSI6dHJ1ZSwiZGV2aWNlIjoid2luOjcyYmJjNGU4NDYxODBkNzNhMzhlZWFjMmY3NzM2OTA0In0.jgwp_8s-cRDvJOhIv2ctUFHK-d-CQMHBigmZUIWVIg1KAecGXoKIp-qxKhsTtCq4tXUcAHip74iFfTOvUyW2CQ";

        private const string LegacySteamPermanentToken =
            "POBQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoiKiIsImlkIjoic3RlYW0tZm9yZXZlciIsImlhdCI6MTcwMDAwMDAwMCwiZXhwIjowLCJzY29wZXMiOlsiY29uc29sZS5yZWFkb25seSJdLCJpc29sYXRlX3NhdmUiOnRydWUsInN0ZWFtX2lkIjoiNzY1NjExOTgwMDAwMDAwMDEifQ.ZHu1UYaF6wShrRwTCHTl87wxbbE_DAEckogrCsu8BMz84gr_9NzVK3j_q1IAu8odCusrrVK8lkzI-8Lx7z0xAw";

        private const string LegacyRunnerToken =
            "POBQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoicG9iIiwiaWQiOiJydW4tMSIsImlhdCI6MTc5ODE3MTIwMCwiZXhwIjoxNzk4MTc0ODAwLCJzY29wZXMiOlsicnVubmVyLmF1dG9tYXRpb24iXX0.DmxpJmCipntyfdjLAGYLlWjwmWG3QPFc_8dBNnqJ2lzemfO1ugI__SycdN5QXHqJ4r6cl5k6JAxBbivs46MTCA";

        private const string UnboundPermanentIllegalToken =
            "POBQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoicG9iIiwiaWQiOiJiYWQtcGVybSIsImlhdCI6MTcwMDAwMDAwMCwiZXhwIjowLCJzY29wZXMiOlsiY29uc29sZS5yZWFkb25seSJdLCJpc29sYXRlX3NhdmUiOnRydWV9.83qsa59rnxdSLiVgQ3JCblqoVG_BuzJ-6H-jskXsq7rkPKw-MkE5kwNTn_Aooc6XioPvtq5yU3cX_bYmwSzGCQ";

        private const string CanonicalZgsReadonlyToken =
            "ZGSQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoicG9iIiwiaWQiOiJ6Z3Mtcm8tMSIsImlhdCI6MTc5ODE3MTIwMCwiZXhwIjoxNzk4MTc0ODAwLCJzY29wZXMiOlsiY29uc29sZS5yZWFkb25seSJdLCJpc29sYXRlX3NhdmUiOnRydWV9.V1Eg7j6udh27JQQyBO3vFMcQR3rhGLNK932GVptkN_hVF5VQEEtxB0JRxHfxA2V60XO-UmFXAUPc6YpcbqRFCw";

        private const string CanonicalZgsCustomScopeToken =
            "ZGSQA1.eyJ2IjoxLCJraWQiOiJ1bml0LWsxIiwiYXBwIjoicG9iIiwiaWQiOiJ6Z3MtY3VzdG9tLTEiLCJpYXQiOjE3OTgxNzEyMDAsImV4cCI6MTc5ODE3NDgwMCwic2NvcGVzIjpbImNvbnNvbGUucmVhZG9ubHkiLCJwb2IucWEuZ29kIl0sImlzb2xhdGVfc2F2ZSI6dHJ1ZX0.Xi0oGftjGHgr34MsJr8or6kQkR9srH96W9CxpHm8cBwAzhHsh3LEorwcG3EX4Yuk3n8q8WEOGGsgV-3ioQQiBg";

        private sealed class FakeEffects : IQaRuntimeEffects
        {
            public int IsolateCalls;
            public int GameplayTaintCalls;
            public Func<QaSessionDescriptor, QaSaveIsolationResult> IsolationHandler;

            public Task<QaSaveIsolationResult> PrepareIsolatedSaveAsync(QaSessionDescriptor descriptor, CancellationToken cancellation)
            {
                IsolateCalls++;
                return Task.FromResult(IsolationHandler != null
                    ? IsolationHandler(descriptor)
                    : QaSaveIsolationResult.Ready("isolated/" + descriptor.DirectorySlug));
            }

            public void MarkGameplayUse() => GameplayTaintCalls++;
        }

        private static QaTicketKeyring UnitKeyring() => QaTicketKeyring.Single(UnitKeyId, UnitPublicKeyHex);

        private static ConsoleAccessOptions CreatePobLikeOptions(QaTicketKeyring keyring = null, bool requireMarker = false) =>
            new ConsoleAccessOptions(
                expectedApp: "pob",
                keyring: keyring ?? UnitKeyring(),
                privateChannels: new[] { "pobtest", "pobtest2", "pobsmoke", "public", "beta" },
                requirePrivateBuildMarker: requireMarker,
                enforceReleaseSaveIsolation: true,
                acceptedPrefixes: new[] { QaTicketValidationOptions.CanonicalPrefix, "POBQA1" });

        [Test]
        public void EmptyKeyringAndNoPrivateChannel_FailsClosedInRelease()
        {
            var opts = new ConsoleAccessOptions(expectedApp: "pob");
            var gate = new ConsoleAccessGate(opts, isEditor: false, isDevelopmentBuild: false, utcNowProvider: () => HistoricalNow);

            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.CanExecuteGameplay, Is.False);
            Assert.That(gate.Current.CanRunAutomation, Is.False);

            var verifyRes = SignedQaTicketVerifier.VerifyToken(StudioLegacyPobToken2023, HistoricalNow, opts.ValidationOptions);
            Assert.That(verifyRes.Status, Is.EqualTo(QaTicketVerificationStatus.KeyringEmpty));
        }

        [Test]
        public void StudioPresetKeyring_VerifiesLegacyTokenAndComputesDeterministicFingerprint()
        {
            Assert.That(
                SignedQaTicketVerifier.ComputeDeviceFingerprint("win", SampleDeviceRawGuid),
                Is.EqualTo(SampleDeviceFingerprint));

            var opts = new QaTicketValidationOptions(
                "pob",
                StudioQaKeyrings.ZeroGameStudioV1,
                new[] { QaTicketValidationOptions.CanonicalPrefix, "POBQA1" });

            var ok = SignedQaTicketVerifier.VerifyToken(StudioLegacyPobToken2023, HistoricalNow, opts);
            Assert.That(ok.IsValid, Is.True, ok.Error);
            Assert.That(ok.Ticket.TicketId, Is.EqualTo("smoke-test-ticket-2023"));

            // Canonical-only prefix rejects legacy POBQA1 unless opted in.
            var strictOpts = new QaTicketValidationOptions("pob", StudioQaKeyrings.ZeroGameStudioV1);
            Assert.That(SignedQaTicketVerifier.VerifyToken(StudioLegacyPobToken2023, HistoricalNow, strictOpts).Status,
                Is.EqualTo(QaTicketVerificationStatus.MalformedFormat));

            // Unbound permanent rejected.
            Assert.That(SignedQaTicketVerifier.VerifyToken(
                UnboundPermanentIllegalToken, HistoricalNow, CreatePobLikeOptions().ValidationOptions).Status,
                Is.EqualTo(QaTicketVerificationStatus.InvalidLifetime));
        }

        [Test]
        public void Tier2PrivateChannel_StaysCleanUntilGameplayExecution_AndRejectsPublicOrBeta()
        {
            var effects = new FakeEffects();
            var gate = new ConsoleAccessGate(
                CreatePobLikeOptions(),
                isEditor: false,
                isDevelopmentBuild: false,
                effects: effects,
                utcNowProvider: () => Year2099Now,
                deviceIdsProvider: () => new[] { SampleDeviceFingerprint });

            // Reserved public channels must NEVER be authorized even if passed into PrivateChannels config.
            gate.UpdateChannel(new RuntimeChannelEvidence("public", true, true, true));
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            gate.UpdateChannel(new RuntimeChannelEvidence("beta", true, true, true));
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            gate.UpdateChannel(new RuntimeChannelEvidence("pobtest2", isVerifiedPlatform: false, appIdVerified: true, identityVerified: true));
            Assert.That(gate.Current.CanOpenConsole, Is.False);

            // Passive permanent device ticket + valid pobtest2 -> clean Tier 2 wins without pre-tainting!
            gate.IngestDiscoveredCandidates(new[]
            {
                new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketSharedStudio, LegacyDevicePermanentWildcardToken, "shared")
            });
            gate.UpdateChannel(new RuntimeChannelEvidence("pobtest2", true, true, true));
            Assert.That(gate.Current.Source, Is.EqualTo(ConsoleAccessSource.TrustedPrivateChannel));
            Assert.That(gate.Current.CanOpenConsole, Is.True);
            Assert.That(gate.Current.CanExecuteGameplay, Is.True);
            Assert.That(gate.Current.IsTainted, Is.False, "Opening private branch must keep leaderboard/achievement eligibility clean.");
            Assert.That(effects.GameplayTaintCalls, Is.Zero);

            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry, policy: new ConsoleAccessExecutionPolicy(gate));
            using var common = ConsoleCommonCommands.Register(session);
            int cheatRan = 0;
            using var mod = registry.Register("pob", new[]
            {
                new ConsoleBinding(
                    new ConsoleCommand("pob.status", "pob-status", "pob", "Readonly status.",
                        environments: ConsoleEnvironment.All, capabilities: new[] { ConsoleAccessScopes.Readonly }),
                    (inv, args, ct) => Task.FromResult(ConsoleResult.Success("ok"))),
                new ConsoleBinding(
                    new ConsoleCommand("pob.cheat", "pob-cheat", "pob", "Mutate state.",
                        environments: ConsoleEnvironment.All, capabilities: new[] { ConsoleAccessScopes.Gameplay }),
                    (inv, args, ct) =>
                    {
                        // Taint & isolation MUST already be latched BEFORE handler body runs (Astra C4)!
                        Assert.That(gate.Current.IsTainted, Is.True);
                        Assert.That(gate.Current.IsSaveIsolated, Is.True);
                        cheatRan++;
                        return Task.FromResult(ConsoleResult.Success("cheated"));
                    }),
                new ConsoleBinding(
                    new ConsoleCommand("pob.unclassified", "pob-unclassified", "pob", "Missing classification.",
                        environments: ConsoleEnvironment.All),
                    (inv, args, ct) => Task.FromResult(ConsoleResult.Success("bad")))
            });

            var caller = gate.CreateCaller(ConsoleEnvironment.Player);

            // Discovery/completion & built-in/readonly commands must NOT taint.
            var visible = session.GetCommands(caller);
            Assert.That(Array.Exists(visible, c => c.Name == "pob-unclassified"), Is.False, "Unclassified Player command must fail closed.");
            var roRes = session.ExecuteLineAsync("pob-status", caller).GetAwaiter().GetResult();
            Assert.That(roRes.IsSuccess, Is.True, roRes.Message);
            var helpRes = session.ExecuteLineAsync("ze-help", caller).GetAwaiter().GetResult();
            Assert.That(helpRes.IsSuccess, Is.True, helpRes.Message);
            Assert.That(gate.Current.IsTainted, Is.False);
            Assert.That(effects.IsolateCalls, Is.Zero);

            // Unclassified command rejected even if invoked directly.
            var unclassRes = session.ExecuteLineAsync("pob-unclassified", caller).GetAwaiter().GetResult();
            Assert.That(unclassRes.IsSuccess, Is.False);
            Assert.That(unclassRes.Code, Is.EqualTo("unclassified-player-command"));

            // If save isolation requires restart, gameplay command MUST be blocked BEFORE handler or taint!
            effects.IsolationHandler = _ => QaSaveIsolationResult.RequiresRestart("Main save already loaded.");
            var blockedCheat = session.ExecuteLineAsync("pob-cheat", caller).GetAwaiter().GetResult();
            Assert.That(blockedCheat.IsSuccess, Is.False);
            Assert.That(blockedCheat.Code, Is.EqualTo("requires-isolated-restart"));
            Assert.That(cheatRan, Is.Zero);
            Assert.That(gate.Current.IsTainted, Is.False);

            // Once isolation succeeds, gameplay command isolates + taints BEFORE running handler.
            effects.IsolationHandler = d => QaSaveIsolationResult.Ready("sandbox/" + d.DirectorySlug);
            var cheatRes = session.ExecuteLineAsync("pob-cheat", caller).GetAwaiter().GetResult();
            Assert.That(cheatRes.IsSuccess, Is.True, cheatRes.Message);
            Assert.That(cheatRan, Is.EqualTo(1));
            Assert.That(gate.Current.IsTainted, Is.True);
            Assert.That(effects.GameplayTaintCalls, Is.EqualTo(1));

            // Switching to public revokes access immediately while taint stays latched forever.
            gate.UpdateChannel(new RuntimeChannelEvidence("public", true, true, true));
            // Passive shared ticket still works on matching dev PC unless locked; locking must stay revoked & tainted.
            gate.Lock();
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.IsTainted, Is.True);
        }

        [Test]
        public void Tier3_UnboundGameplayTicketEnforcesHostIsolation_AndSteamSwitchRevokesAccess()
        {
            long now = 1798171800L;
            var effects = new FakeEffects();
            var gate = new ConsoleAccessGate(
                CreatePobLikeOptions(),
                isEditor: false,
                isDevelopmentBuild: false,
                effects: effects,
                utcNowProvider: () => now);

            // Unbound gameplay ticket has isolate_save=false, but host EnforceReleaseSaveIsolation=true still isolates!
            var act = gate.ActivateManualAsync(LegacyUnboundGameplayToken).GetAwaiter().GetResult();
            Assert.That(act.IsSuccess, Is.True, act.Diagnostic);
            Assert.That(effects.IsolateCalls, Is.EqualTo(1));
            Assert.That(gate.Current.IsSaveIsolated, Is.True);
            Assert.That(gate.Current.IsTainted, Is.True);

            // Expiry dynamically revokes access.
            now = 1798174801L;
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.State, Is.EqualTo(ConsoleAccessState.Revoked));
            Assert.That(gate.Current.IsTainted, Is.True);

            // Steam-bound ticket defers when Steam not initialized, activates on match, revokes on account switch.
            var steamGate = new ConsoleAccessGate(
                CreatePobLikeOptions(),
                isEditor: false,
                isDevelopmentBuild: false,
                utcNowProvider: () => Year2099Now);

            steamGate.IngestDiscoveredCandidates(new[]
            {
                new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketSharedStudio, LegacySteamPermanentToken, "shared")
            });
            Assert.That(steamGate.Current.State, Is.EqualTo(ConsoleAccessState.PendingIdentity));
            Assert.That(steamGate.Current.CanOpenConsole, Is.False);

            steamGate.UpdateIdentity("76561198000000001");
            Assert.That(steamGate.Current.CanOpenConsole, Is.True);
            Assert.That(steamGate.Current.IsPermanent, Is.True);

            // Switching Steam accounts immediately revokes the ticket.
            steamGate.UpdateIdentity("76561198000000999");
            Assert.That(steamGate.Current.CanOpenConsole, Is.False);
        }

        [Test]
        public void AutomationRunner_RequiresExplicitRunnerScope_AndEnforcesIsolationAndTaint()
        {
            long now = 1798171800L;
            var effects = new FakeEffects();
            var gate = new ConsoleAccessGate(
                CreatePobLikeOptions(),
                isEditor: false,
                isDevelopmentBuild: false,
                effects: effects,
                utcNowProvider: () => now);

            // Private branch alone does NOT authorize automation runners.
            gate.UpdateChannel(new RuntimeChannelEvidence("pobtest2", true, true, true));
            var denied = gate.TryAuthorizeAutomationRunnerAsync().GetAwaiter().GetResult();
            Assert.That(denied.IsSuccess, Is.False);

            // Valid runner ticket authorizes + isolates + taints.
            gate.IngestDiscoveredCandidates(new[]
            {
                new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketCli, LegacyRunnerToken, "cli")
            });
            var ok = gate.TryAuthorizeAutomationRunnerAsync().GetAwaiter().GetResult();
            Assert.That(ok.IsSuccess, Is.True, ok.Diagnostic);
            Assert.That(gate.Current.IsTainted, Is.True);
            Assert.That(gate.Current.IsSaveIsolated, Is.True);
            Assert.That(effects.IsolateCalls, Is.EqualTo(1));
        }

        [Test]
        public void CanonicalZgsqa1Prefix_AndCustomScopeWhitelist_WorkEndToEnd()
        {
            long now = 1798171800L;

            // Default options accept canonical ZGSQA1 without legacy opt-in.
            var defaultOpts = new ConsoleAccessOptions("pob", UnitKeyring());
            var ok = SignedQaTicketVerifier.VerifyToken(CanonicalZgsReadonlyToken, now, defaultOpts.ValidationOptions);
            Assert.That(ok.IsValid, Is.True, ok.Error);
            Assert.That(ok.Ticket.TicketId, Is.EqualTo("zgs-ro-1"));

            // Unlisted custom scope must fail closed.
            var rejected = SignedQaTicketVerifier.VerifyToken(CanonicalZgsCustomScopeToken, now, defaultOpts.ValidationOptions);
            Assert.That(rejected.IsValid, Is.False);
            Assert.That(rejected.Status, Is.EqualTo(QaTicketVerificationStatus.InvalidScopes));

            // Explicitly whitelisted custom scope is accepted and propagated to caller capabilities.
            var customOpts = new ConsoleAccessOptions("pob", UnitKeyring(), allowedCustomScopes: new[] { "pob.qa.god" });
            var effects = new FakeEffects();
            var gate = new ConsoleAccessGate(customOpts, isEditor: false, isDevelopmentBuild: false, effects: effects, utcNowProvider: () => now);
            var act = gate.ActivateManualAsync(CanonicalZgsCustomScopeToken).GetAwaiter().GetResult();
            Assert.That(act.IsSuccess, Is.True, act.Diagnostic);
            Assert.That(gate.Current.HasCustomScope("pob.qa.god"), Is.True);
            var caller = gate.CreateCaller(ConsoleEnvironment.Player);
            Assert.That(caller.HasCapability("pob.qa.god"), Is.True);
        }

        [Test]
        public void Tier2PrivateChannel_WithRequirePasscode_StaysLockedAndCleanUntilUnlocked_AndRevokesOnSessionEnd()
        {
            var effects = new FakeEffects();
            var opts = new ConsoleAccessOptions(
                expectedApp: "pob",
                keyring: UnitKeyring(),
                privateChannels: new[] { "pobtest", "pobtest2", "pobsmoke" },
                requirePrivateBuildMarker: false,
                enforceReleaseSaveIsolation: true,
                requirePasscodeOnPrivateChannel: true);

            var gate = new ConsoleAccessGate(
                opts,
                isEditor: false,
                isDevelopmentBuild: false,
                effects: effects,
                utcNowProvider: () => Year2099Now);

            int changedEvents = 0;
            gate.Changed += _ => changedEvents++;

            // Before Steam private branch evidence: strictly locked, no passcode listening.
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.False);
            Assert.That(gate.UnlockPrivateChannelWithPasscode(), Is.False);

            // Entering verified private branch keeps console closed & untainted while requesting passcode.
            gate.UpdateChannel(new RuntimeChannelEvidence("pobtest", true, true, true));
            Assert.That(gate.Current.Source, Is.EqualTo(ConsoleAccessSource.TrustedPrivateChannel));
            Assert.That(gate.Current.State, Is.EqualTo(ConsoleAccessState.Locked));
            Assert.That(gate.Current.ChannelName, Is.EqualTo("pobtest"));
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.True);
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.CanExecuteGameplay, Is.False);
            Assert.That(gate.Current.IsTainted, Is.False);
            Assert.That(effects.GameplayTaintCalls, Is.Zero);

            // Core ConsoleSession must reject commands before passcode unlock.
            using var registry = new ConsoleRegistry();
            using var session = new ConsoleSession(registry, policy: new ConsoleAccessExecutionPolicy(gate));
            using var mod = registry.Register("pob", new[]
            {
                new ConsoleBinding(
                    new ConsoleCommand("pob.status", "pob-status", "pob", "Readonly status.",
                        environments: ConsoleEnvironment.All, capabilities: new[] { ConsoleAccessScopes.Readonly }),
                    (inv, args, ct) => Task.FromResult(ConsoleResult.Success("ok"))),
                new ConsoleBinding(
                    new ConsoleCommand("pob.cheat", "pob-cheat", "pob", "Mutate state.",
                        environments: ConsoleEnvironment.All, capabilities: new[] { ConsoleAccessScopes.Gameplay }),
                    (inv, args, ct) => Task.FromResult(ConsoleResult.Success("cheated")))
            });

            var lockedCaller = gate.CreateCaller(ConsoleEnvironment.Player);
            var blocked = session.ExecuteLineAsync("pob-status", lockedCaller).GetAwaiter().GetResult();
            Assert.That(blocked.IsSuccess, Is.False);
            Assert.That(blocked.Code, Is.EqualTo("access-denied"));

            // Unlocking with passcode opens console, latches taint once, and emits Changed.
            int eventsBeforeUnlock = changedEvents;
            Assert.That(gate.UnlockPrivateChannelWithPasscode(taintGameplay: true), Is.True);
            Assert.That(gate.Current.State, Is.EqualTo(ConsoleAccessState.Authorized));
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.False);
            Assert.That(gate.Current.CanOpenConsole, Is.True);
            Assert.That(gate.Current.CanExecuteGameplay, Is.True);
            Assert.That(gate.Current.IsTainted, Is.True);
            Assert.That(effects.GameplayTaintCalls, Is.EqualTo(1));
            Assert.That(changedEvents, Is.GreaterThan(eventsBeforeUnlock));

            // Idempotent repeat unlock does not double-taint or spam Changed.
            int eventsAfterUnlock = changedEvents;
            Assert.That(gate.UnlockPrivateChannelWithPasscode(taintGameplay: true), Is.True);
            Assert.That(effects.GameplayTaintCalls, Is.EqualTo(1));
            Assert.That(changedEvents, Is.EqualTo(eventsAfterUnlock));

            // Redundant UpdateChannel for the same trusted branch preserves unlock state.
            gate.UpdateChannel(new RuntimeChannelEvidence("pobtest", true, true, true));
            Assert.That(gate.Current.CanOpenConsole, Is.True);

            var unlockedCaller = gate.CreateCaller(ConsoleEnvironment.Player);
            var ok = session.ExecuteLineAsync("pob-status", unlockedCaller).GetAwaiter().GetResult();
            Assert.That(ok.IsSuccess, Is.True, ok.Message);

            // Ending channel session revokes access and resets passcode requirement.
            gate.UpdateChannel(RuntimeChannelEvidence.None);
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.False);
            Assert.That(gate.UnlockPrivateChannelWithPasscode(), Is.False);

            // Re-entering trusted branch requires passcode again.
            gate.UpdateChannel(new RuntimeChannelEvidence("pobtest2", true, true, true));
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.True);

            // Lock() revokes and blocks further passcode unlock for the session.
            gate.Lock();
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.False);
            Assert.That(gate.UnlockPrivateChannelWithPasscode(), Is.False);
        }

        [TestCase("", true, true, true)]
        [TestCase("public", true, true, true)]
        [TestCase("default", true, true, true)]
        [TestCase("beta", true, true, true)]
        [TestCase("demo", true, true, true)]
        [TestCase("pobtest", false, true, true)]
        [TestCase("pobtest", true, false, true)]
        [TestCase("pobtest", true, true, false)]
        public void RequirePasscodeOnPrivateChannel_RetailAndUnverifiedChannels_AlwaysFailClosed(
            string channel, bool verifiedPlatform, bool appIdVerified, bool identityVerified)
        {
            var opts = new ConsoleAccessOptions(
                expectedApp: "pob",
                keyring: UnitKeyring(),
                privateChannels: new[] { "pobtest", "public", "beta", "demo" },
                requirePasscodeOnPrivateChannel: true);
            var gate = new ConsoleAccessGate(opts, isEditor: false, isDevelopmentBuild: false, utcNowProvider: () => Year2099Now);

            gate.UpdateChannel(new RuntimeChannelEvidence(channel, verifiedPlatform, appIdVerified, identityVerified));
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.False);
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.UnlockPrivateChannelWithPasscode(), Is.False);
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.IsTainted, Is.False);
        }

        [Test]
        public void ConsoleSequenceMatcher_HandlesOverlapsRepeatedPrefixesAndResets()
        {
            var kmp = new ConsoleSequenceMatcher<int>(new[] { 1, 1, 2, 1, 2 });
            Assert.That(kmp.IsConfigured, Is.True);
            int[] stream = { 1, 1, 1, 2, 1, 1, 2, 1, 2 };
            int matches = 0;
            for (int i = 0; i < stream.Length; i++)
            {
                if (kmp.Advance(stream[i]))
                    matches++;
            }
            Assert.That(matches, Is.EqualTo(1));
            Assert.That(kmp.MatchedLength, Is.Zero);

            // Buffer-backed API matches identical overlapping semantics (e.g. "ababc" in "abababc").
            var target = new[] { 'a', 'b', 'a', 'b', 'c' };
            var buffer = new List<char>(8);
            string input = "abababc";
            bool matched = false;
            for (int i = 0; i < input.Length; i++)
            {
                bool hit = ConsoleSequenceMatcher.Advance(target, buffer, input[i]);
                if (i < input.Length - 1)
                    Assert.That(hit, Is.False);
                else
                    matched = hit;
            }
            Assert.That(matched, Is.True);
            Assert.That(buffer, Is.Empty);

            // Case-insensitive string helper.
            var ci = ConsoleSequenceMatcher.ForString("UpUp", ignoreCase: true);
            Assert.That(ci.Advance('u'), Is.False);
            Assert.That(ci.Advance('P'), Is.False);
            Assert.That(ci.Advance('u'), Is.False);
            Assert.That(ci.Advance('p'), Is.True);

            // Timed sequence matcher resets partial progress after idle gap and rejects stale continuation.
            var timed = ConsoleSequenceMatcher.ForString("abc");
            Assert.That(timed.AdvanceWithTimeout('a', nowSeconds: 10.0, timeoutSeconds: 3.0), Is.False);
            Assert.That(timed.AdvanceWithTimeout('b', nowSeconds: 11.5, timeoutSeconds: 3.0), Is.False);
            Assert.That(timed.MatchedLength, Is.EqualTo(2));
            Assert.That(timed.AdvanceWithTimeout('c', nowSeconds: 15.0, timeoutSeconds: 3.0), Is.False, "Idle gap > 3s must reset partial sequence.");
            Assert.That(timed.MatchedLength, Is.Zero);

            Assert.That(timed.AdvanceWithTimeout('a', nowSeconds: 20.0, timeoutSeconds: 3.0), Is.False);
            Assert.That(timed.AdvanceWithTimeout('b', nowSeconds: 21.0, timeoutSeconds: 3.0), Is.False);
            Assert.That(timed.AdvanceWithTimeout('c', nowSeconds: 22.0, timeoutSeconds: 3.0), Is.True);
        }

        [Test]
        public void UnlockPrivateChannelWithPasscode_FailsClosedWhenPreemptedByExplicitCliOrManualTicket()
        {
            long now = 1798171800L;
            var opts = new ConsoleAccessOptions(
                expectedApp: "pob",
                keyring: UnitKeyring(),
                privateChannels: new[] { "pobtest" },
                requirePasscodeOnPrivateChannel: true);

            // Case A: Rejected explicit CLI ticket must block passcode unlock and avoid taint.
            var cliEffects = new FakeEffects();
            var cliGate = new ConsoleAccessGate(opts, isEditor: false, isDevelopmentBuild: false, effects: cliEffects, utcNowProvider: () => now);
            cliGate.UpdateChannel(new RuntimeChannelEvidence("pobtest", true, true, true));
            cliGate.IngestDiscoveredCandidates(new[]
            {
                new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketCli, "INVALID.TOKEN", "cli")
            });
            Assert.That(cliGate.Current.CanOpenConsole, Is.False);
            Assert.That(cliGate.Current.IsPrivateChannelPasscodeRequired, Is.False);
            Assert.That(cliGate.UnlockPrivateChannelWithPasscode(taintGameplay: true), Is.False);
            Assert.That(cliGate.Current.IsTainted, Is.False);
            Assert.That(cliEffects.GameplayTaintCalls, Is.Zero);

            // Case B: Active clean readonly manual ticket must block passcode unlock, stay clean,
            // and NOT escalate to gameplay access once the readonly ticket expires.
            var roEffects = new FakeEffects();
            var roGate = new ConsoleAccessGate(opts, isEditor: false, isDevelopmentBuild: false, effects: roEffects, utcNowProvider: () => now);
            roGate.UpdateChannel(new RuntimeChannelEvidence("pobtest", true, true, true));
            var act = roGate.ActivateManualAsync(CanonicalZgsReadonlyToken).GetAwaiter().GetResult();
            Assert.That(act.IsSuccess, Is.True, act.Diagnostic);
            Assert.That(roGate.Current.CanOpenConsole, Is.True);
            Assert.That(roGate.Current.CanExecuteGameplay, Is.False);
            Assert.That(roGate.Current.IsPrivateChannelPasscodeRequired, Is.False);
            Assert.That(roGate.UnlockPrivateChannelWithPasscode(taintGameplay: true), Is.False);
            Assert.That(roGate.Current.IsTainted, Is.False);
            Assert.That(roEffects.GameplayTaintCalls, Is.Zero);

            // After readonly ticket expires, Priority 3 becomes active again and MUST still require passcode.
            now = 1798174801L;
            Assert.That(roGate.Current.CanOpenConsole, Is.False);
            Assert.That(roGate.Current.CanExecuteGameplay, Is.False);
            Assert.That(roGate.Current.IsPrivateChannelPasscodeRequired, Is.True);
            Assert.That(roGate.Current.IsTainted, Is.False);
        }

        [Test]
        public void ClearPlatformSession_AtomicallyClearsChannelAndSteamIdentityWithoutTransientAuthorization()
        {
            var opts = new ConsoleAccessOptions(
                expectedApp: "pob",
                keyring: UnitKeyring(),
                privateChannels: new[] { "pobtest" },
                acceptedPrefixes: new[] { QaTicketValidationOptions.CanonicalPrefix, "POBQA1" },
                requirePasscodeOnPrivateChannel: true);
            var gate = new ConsoleAccessGate(opts, isEditor: false, isDevelopmentBuild: false, utcNowProvider: () => Year2099Now);

            gate.IngestDiscoveredCandidates(new[]
            {
                new DiscoveredTicketCandidate(ConsoleAccessSource.SignedTicketSharedStudio, LegacySteamPermanentToken, "shared")
            });
            gate.UpdateIdentity("76561198000000001");
            gate.UpdateChannel(new RuntimeChannelEvidence("pobtest", true, true, true));
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.True);

            var observedSnapshots = new List<ConsoleAccessSnapshot>();
            gate.Changed += snap => observedSnapshots.Add(snap);

            gate.ClearPlatformSession();

            Assert.That(observedSnapshots.Count, Is.EqualTo(1), "Atomic clear should emit a single snapshot transition.");
            Assert.That(observedSnapshots[0].CanOpenConsole, Is.False, "Must never flash Authorized via passive Steam ticket.");
            Assert.That(gate.Current.CanOpenConsole, Is.False);
            Assert.That(gate.Current.IsPrivateChannelPasscodeRequired, Is.False);
        }
    }
}
