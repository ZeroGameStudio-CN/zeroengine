using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Console.Security
{
    public sealed class ConsoleAccessOptions
    {
        public string ExpectedApp { get; }
        public QaTicketKeyring Keyring { get; }
        public IReadOnlyList<string> AcceptedPrefixes { get; }
        public IReadOnlyCollection<string> AllowedCustomScopes { get; }
        public IReadOnlyCollection<string> PrivateChannels { get; }
        public bool RequirePrivateBuildMarker { get; }
        public bool EnforceReleaseSaveIsolation { get; }
        public bool RequirePasscodeOnPrivateChannel { get; }
        public ConsoleCapabilityMapping CapabilityMapping { get; }
        public QaTicketValidationOptions ValidationOptions { get; }

        public ConsoleAccessOptions(
            string expectedApp,
            QaTicketKeyring keyring = null,
            IEnumerable<string> privateChannels = null,
            bool requirePrivateBuildMarker = false,
            bool enforceReleaseSaveIsolation = true,
            IEnumerable<string> acceptedPrefixes = null,
            IEnumerable<string> allowedCustomScopes = null,
            ConsoleCapabilityMapping capabilityMapping = null,
            bool requirePasscodeOnPrivateChannel = false)
        {
            ExpectedApp = (expectedApp ?? string.Empty).Trim();
            Keyring = keyring ?? QaTicketKeyring.Empty;
            RequirePrivateBuildMarker = requirePrivateBuildMarker;
            EnforceReleaseSaveIsolation = enforceReleaseSaveIsolation;
            RequirePasscodeOnPrivateChannel = requirePasscodeOnPrivateChannel;

            var channels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (privateChannels != null)
            {
                foreach (string c in privateChannels)
                {
                    string clean = (c ?? string.Empty).Trim();
                    if (clean.Length > 0 && !ConsoleAccessChannelRules.IsReservedPublicChannel(clean))
                        channels.Add(clean);
                }
            }
            PrivateChannels = channels;

            ValidationOptions = new QaTicketValidationOptions(
                ExpectedApp,
                Keyring,
                acceptedPrefixes,
                allowedCustomScopes);

            AcceptedPrefixes = ValidationOptions.AcceptedPrefixes;
            AllowedCustomScopes = ValidationOptions.AllowedCustomScopes;
            CapabilityMapping = capabilityMapping ?? (AllowedCustomScopes.Count > 0
                ? new ConsoleCapabilityMapping(customCapabilities: AllowedCustomScopes)
                : ConsoleCapabilityMapping.Default);
        }
    }

    public readonly struct DiscoveredTicketCandidate
    {
        public ConsoleAccessSource Source { get; }
        public string RawToken { get; }
        public string OriginLabel { get; }

        public DiscoveredTicketCandidate(ConsoleAccessSource source, string rawToken, string originLabel = "")
        {
            Source = source;
            RawToken = rawToken ?? string.Empty;
            OriginLabel = originLabel ?? string.Empty;
        }
    }

    /// <summary>
    /// Pure C# 3-tier release console &amp; QA access state machine.
    /// Separates ticket discovery, cryptographic verification, activation, and pre-execution side effects
    /// so Tier 2 private-branch sessions and personal dev PCs stay clean until a mutating command executes.
    /// </summary>
    public sealed class ConsoleAccessGate : IConsoleAccessGate
    {
        private sealed class VerifiedCandidate
        {
            public ConsoleAccessSource Source;
            public SignedQaTicket Ticket;
            public string RawToken;
            public string OriginLabel;
        }

        private sealed class PendingSteamCandidate
        {
            public ConsoleAccessSource Source;
            public string RawToken;
            public string OriginLabel;
        }

        private const int MaxPendingSteamCandidates = 4;

        private readonly object sync = new object();
        private readonly ConsoleAccessOptions options;
        private readonly IQaTicketVerifier verifier;
        private readonly IQaRuntimeEffects effects;
        private readonly Func<long> utcNowProvider;
        private readonly Func<IReadOnlyCollection<string>> deviceIdsProvider;
        private readonly bool isEditor;
        private readonly bool isDevelopmentBuild;
        private readonly List<PendingSteamCandidate> pendingSteamCandidates = new List<PendingSteamCandidate>(MaxPendingSteamCandidates);

        private RuntimeChannelEvidence channelEvidence;
        private string currentSteamId = string.Empty;
        private VerifiedCandidate explicitCliCandidate;
        private bool explicitCliRejected;
        private string explicitCliError = string.Empty;
        private VerifiedCandidate manualCandidate;
        private VerifiedCandidate passiveCandidate;
        private bool privateChannelPasscodeUnlocked;
        private bool lockedByUser;
        private bool revokedByExpiryOrIdentity;
        private string lastRevocationReason = string.Empty;
        private bool isTainted;
        private bool isSaveIsolated;
        private long revision;
        private ConsoleAccessSnapshot currentSnapshot;

        public ConsoleAccessOptions Options => options;
        public ConsoleCapabilityMapping CapabilityMapping => options.CapabilityMapping;
        public event Action<ConsoleAccessSnapshot> Changed;

        public ConsoleAccessSnapshot Current
        {
            get
            {
                Revalidate();
                lock (sync) return currentSnapshot;
            }
        }

        public ConsoleAccessGate(
            ConsoleAccessOptions options,
            bool isEditor,
            bool isDevelopmentBuild,
            IQaRuntimeEffects effects = null,
            Func<long> utcNowProvider = null,
            Func<IReadOnlyCollection<string>> deviceIdsProvider = null,
            IQaTicketVerifier verifier = null)
        {
            this.options = options ?? throw new ArgumentNullException(nameof(options));
            this.isEditor = isEditor;
            this.isDevelopmentBuild = isDevelopmentBuild;
            this.effects = effects;
            this.utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            this.deviceIdsProvider = deviceIdsProvider ?? (() => Array.Empty<string>());
            this.verifier = verifier ?? SignedQaTicketVerifier.Default;

            currentSnapshot = ComputeSnapshotLocked(utcNowProvider != null ? this.utcNowProvider() : DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }

        public bool IsEditorOrDevelopmentBuild => isEditor || isDevelopmentBuild;

        /// <summary>
        /// Evaluates startup-discovered ticket candidates in strict priority order without merging permissions.
        /// If an explicit CLI ticket is supplied and invalid, startup fails closed without falling back to passive tickets.
        /// </summary>
        public ConsoleAccessSnapshot IngestDiscoveredCandidates(IReadOnlyList<DiscoveredTicketCandidate> candidates)
        {
            if (IsEditorOrDevelopmentBuild || candidates == null || candidates.Count == 0)
                return Current;

            long now = utcNowProvider();
            IReadOnlyCollection<string> deviceIds = deviceIdsProvider();
            ConsoleAccessSnapshot changedTo = null;
            bool shouldPreTaintUnbound = false;
            QaSessionDescriptor? preIsolateDescriptor = null;

            lock (sync)
            {
                var binding = new QaTicketBindingContext(deviceIds, currentSteamId);
                for (int i = 0; i < candidates.Count; i++)
                {
                    var item = candidates[i];
                    var res = verifier.Verify(item.RawToken, now, options.ValidationOptions, binding);
                    if (item.Source == ConsoleAccessSource.SignedTicketCli)
                    {
                        if (res.IsValid)
                        {
                            explicitCliCandidate = new VerifiedCandidate
                            {
                                Source = item.Source,
                                Ticket = res.Ticket,
                                RawToken = item.RawToken,
                                OriginLabel = item.OriginLabel
                            };
                            explicitCliRejected = false;
                            explicitCliError = string.Empty;
                        }
                        else if (res.Status == QaTicketVerificationStatus.SteamIdMismatch && string.IsNullOrEmpty(currentSteamId))
                        {
                            AddPendingSteamLocked(item.Source, item.RawToken, item.OriginLabel);
                        }
                        else
                        {
                            explicitCliCandidate = null;
                            explicitCliRejected = true;
                            explicitCliError = res.Error;
                        }
                        break; // Explicit CLI always dominates passive disk discovery.
                    }

                    if (res.IsValid)
                    {
                        if (passiveCandidate == null)
                        {
                            passiveCandidate = new VerifiedCandidate
                            {
                                Source = item.Source,
                                Ticket = res.Ticket,
                                RawToken = item.RawToken,
                                OriginLabel = item.OriginLabel
                            };
                        }
                        break; // Keep highest-priority single valid passive source.
                    }
                    else if (res.Status == QaTicketVerificationStatus.SteamIdMismatch && string.IsNullOrEmpty(currentSteamId))
                    {
                        AddPendingSteamLocked(item.Source, item.RawToken, item.OriginLabel);
                    }
                }

                changedTo = RefreshSnapshotIfChangedLocked(now, out var activatedTicket, out var activatedSource);
                if (activatedTicket != null && !activatedTicket.IsIdentityBound && activatedTicket.RequiresGameplayTaint)
                {
                    shouldPreTaintUnbound = true;
                    preIsolateDescriptor = CreateDescriptor(activatedSource, activatedTicket);
                }
            }

            if (preIsolateDescriptor.HasValue && effects != null && ShouldIsolateSave(preIsolateDescriptor.Value))
            {
                var iso = effects.PrepareIsolatedSaveAsync(preIsolateDescriptor.Value, CancellationToken.None).GetAwaiter().GetResult();
                if (iso.IsReady)
                {
                    lock (sync)
                    {
                        if (iso.Status == QaSaveIsolationStatus.Ready) isSaveIsolated = true;
                        changedTo = RefreshSnapshotIfChangedLocked(utcNowProvider(), out _, out _);
                    }
                }
                else
                {
                    // Fail closed if host cannot isolate an unbound gameplay QA ticket.
                    lock (sync)
                    {
                        if (explicitCliCandidate != null && !explicitCliCandidate.Ticket.IsIdentityBound)
                        {
                            explicitCliCandidate = null;
                            explicitCliRejected = true;
                            explicitCliError = iso.Message;
                        }
                        if (passiveCandidate != null && !passiveCandidate.Ticket.IsIdentityBound)
                            passiveCandidate = null;
                        changedTo = RefreshSnapshotIfChangedLocked(utcNowProvider(), out _, out _);
                    }
                    shouldPreTaintUnbound = false;
                }
            }

            if (shouldPreTaintUnbound)
                LatchTaintAndNotify();
            else if (changedTo != null)
                Changed?.Invoke(changedTo);

            lock (sync) return currentSnapshot;
        }

        public ConsoleAccessSnapshot UpdateChannel(RuntimeChannelEvidence evidence)
        {
            if (IsEditorOrDevelopmentBuild)
                return Current;

            ConsoleAccessSnapshot changedTo;
            lock (sync)
            {
                bool wasTrusted = ConsoleAccessChannelRules.IsTrustedPrivateChannel(
                    channelEvidence, options.PrivateChannels, options.RequirePrivateBuildMarker);
                bool nowTrusted = ConsoleAccessChannelRules.IsTrustedPrivateChannel(
                    evidence, options.PrivateChannels, options.RequirePrivateBuildMarker);
                if (!nowTrusted || !wasTrusted || !string.Equals(channelEvidence.ChannelName, evidence.ChannelName, StringComparison.OrdinalIgnoreCase))
                    privateChannelPasscodeUnlocked = false;

                channelEvidence = evidence;
                changedTo = RefreshSnapshotIfChangedLocked(utcNowProvider(), out _, out _);
            }
            if (changedTo != null)
                Changed?.Invoke(changedTo);
            lock (sync) return currentSnapshot;
        }

        /// <summary>
        /// Unlocks a verified Tier 2 trusted private channel when RequirePasscodeOnPrivateChannel is enabled.
        /// Strictly fail-closed: retail/public/beta/demo/unverified channels, locked sessions, and sessions
        /// preempted by Priority 1/2 states (explicitCliRejected or active manual/CLI tickets) always return false.
        /// </summary>
        public bool UnlockPrivateChannelWithPasscode(bool taintGameplay = true)
        {
            if (IsEditorOrDevelopmentBuild)
                return true;

            ConsoleAccessSnapshot changedTo = null;
            bool newlyTainted = false;
            bool unlocked = false;
            long now = utcNowProvider();

            lock (sync)
            {
                if (lockedByUser || !options.RequirePasscodeOnPrivateChannel)
                    return false;

                if (explicitCliRejected ||
                    IsValidCandidateAt(manualCandidate, now) ||
                    IsValidCandidateAt(explicitCliCandidate, now))
                    return false;

                if (!ConsoleAccessChannelRules.IsTrustedPrivateChannel(
                    channelEvidence, options.PrivateChannels, options.RequirePrivateBuildMarker))
                    return false;

                unlocked = true;
                privateChannelPasscodeUnlocked = true;
                if (taintGameplay)
                {
                    newlyTainted = !isTainted;
                    isTainted = true;
                }
                changedTo = RefreshSnapshotIfChangedLocked(now, out _, out _);
            }

            if (newlyTainted)
                effects?.MarkGameplayUse();
            if (changedTo != null)
                Changed?.Invoke(changedTo);

            return unlocked;
        }

        /// <summary>
        /// Atomically clears verified platform channel evidence, private-channel passcode state,
        /// and platform identity in one lock acquisition and one snapshot notification (avoiding transient
        /// fallback snapshots when a Steam-bound passive ticket was present alongside a private channel).
        /// </summary>
        public ConsoleAccessSnapshot ClearPlatformSession()
        {
            if (IsEditorOrDevelopmentBuild)
                return Current;

            long now = utcNowProvider();
            ConsoleAccessSnapshot changedTo;
            lock (sync)
            {
                channelEvidence = RuntimeChannelEvidence.None;
                privateChannelPasscodeUnlocked = false;

                bool identityWasSet = !string.IsNullOrEmpty(currentSteamId);
                currentSteamId = string.Empty;
                if (identityWasSet)
                {
                    bool revokedAny = false;
                    if (explicitCliCandidate != null && !MatchesSteamBinding(explicitCliCandidate.Ticket, currentSteamId))
                    {
                        explicitCliCandidate = null;
                        revokedAny = true;
                    }
                    if (manualCandidate != null && !MatchesSteamBinding(manualCandidate.Ticket, currentSteamId))
                    {
                        manualCandidate = null;
                        revokedAny = true;
                    }
                    if (passiveCandidate != null && !MatchesSteamBinding(passiveCandidate.Ticket, currentSteamId))
                    {
                        passiveCandidate = null;
                        revokedAny = true;
                    }
                    if (revokedAny)
                    {
                        revokedByExpiryOrIdentity = true;
                        lastRevocationReason = "QA ticket revoked due to Steam session end.";
                    }
                }

                changedTo = RefreshSnapshotIfChangedLocked(now, out _, out _);
            }
            if (changedTo != null)
                Changed?.Invoke(changedTo);
            lock (sync) return currentSnapshot;
        }

        public ConsoleAccessSnapshot UpdateIdentity(string steamId64)
        {
            if (IsEditorOrDevelopmentBuild)
                return Current;

            string normalized = (steamId64 ?? string.Empty).Trim();
            long now = utcNowProvider();
            ConsoleAccessSnapshot changedTo;

            lock (sync)
            {
                bool changedIdentity = !string.Equals(currentSteamId, normalized, StringComparison.Ordinal);
                currentSteamId = normalized;

                // Revoke any active candidate whose steam_id binding no longer matches.
                if (changedIdentity)
                {
                    bool revokedAny = false;
                    if (explicitCliCandidate != null && !MatchesSteamBinding(explicitCliCandidate.Ticket, currentSteamId))
                    {
                        explicitCliCandidate = null;
                        revokedAny = true;
                    }
                    if (manualCandidate != null && !MatchesSteamBinding(manualCandidate.Ticket, currentSteamId))
                    {
                        manualCandidate = null;
                        revokedAny = true;
                    }
                    if (passiveCandidate != null && !MatchesSteamBinding(passiveCandidate.Ticket, currentSteamId))
                    {
                        passiveCandidate = null;
                        revokedAny = true;
                    }
                    if (revokedAny)
                    {
                        revokedByExpiryOrIdentity = true;
                        lastRevocationReason = "QA ticket revoked due to Steam identity change.";
                    }
                }

                // Attempt deferred verification for pending steam-bound candidates when Steam identity becomes available.
                if (!string.IsNullOrEmpty(currentSteamId) && pendingSteamCandidates.Count > 0)
                {
                    var binding = CreateBindingContextLocked();
                    for (int i = 0; i < pendingSteamCandidates.Count; i++)
                    {
                        var pending = pendingSteamCandidates[i];
                        var res = verifier.Verify(pending.RawToken, now, options.ValidationOptions, binding);
                        if (!res.IsValid) continue;

                        var verified = new VerifiedCandidate
                        {
                            Source = pending.Source,
                            Ticket = res.Ticket,
                            RawToken = pending.RawToken,
                            OriginLabel = pending.OriginLabel
                        };

                        if (pending.Source == ConsoleAccessSource.SignedTicketCli && explicitCliCandidate == null)
                        {
                            explicitCliCandidate = verified;
                            explicitCliRejected = false;
                            explicitCliError = string.Empty;
                            break;
                        }
                        if (pending.Source == ConsoleAccessSource.SignedTicketManual && manualCandidate == null)
                        {
                            manualCandidate = verified;
                            break;
                        }
                        if (passiveCandidate == null)
                        {
                            passiveCandidate = verified;
                            break;
                        }
                    }
                    pendingSteamCandidates.Clear();
                }

                changedTo = RefreshSnapshotIfChangedLocked(now, out _, out _);
            }

            if (changedTo != null)
                Changed?.Invoke(changedTo);
            lock (sync) return currentSnapshot;
        }

        public async Task<ConsoleAccessActivationResult> ActivateManualAsync(string token, CancellationToken cancellation = default)
        {
            if (IsEditorOrDevelopmentBuild)
                return new ConsoleAccessActivationResult(ConsoleAccessActivationStatus.Activated, Current, "Editor/Development build is already authorized.");

            long now = utcNowProvider();
            QaTicketBindingContext binding;
            lock (sync) binding = CreateBindingContextLocked();

            var res = verifier.Verify(token, now, options.ValidationOptions, binding);
            if (!res.IsValid)
            {
                if (res.Status == QaTicketVerificationStatus.SteamIdMismatch && string.IsNullOrEmpty(binding.SteamId))
                {
                    ConsoleAccessSnapshot pendingSnap;
                    lock (sync)
                    {
                        AddPendingSteamLocked(ConsoleAccessSource.SignedTicketManual, token, "manual");
                        pendingSnap = RefreshSnapshotIfChangedLocked(now, out _, out _) ?? currentSnapshot;
                    }
                    Changed?.Invoke(pendingSnap);
                    return new ConsoleAccessActivationResult(
                        ConsoleAccessActivationStatus.PendingIdentity,
                        pendingSnap,
                        "Ticket is bound to a Steam account and waiting for Steam initialization.");
                }

                var failStatus = MapVerificationFailure(res.Status);
                return new ConsoleAccessActivationResult(failStatus, Current, res.Error);
            }

            var ticket = res.Ticket;
            // Unbound gameplay tickets require save isolation + taint on activation.
            if (!ticket.IsIdentityBound && ticket.RequiresGameplayTaint)
            {
                var descriptor = CreateDescriptor(ConsoleAccessSource.SignedTicketManual, ticket);
                if (effects != null && ShouldIsolateSave(descriptor))
                {
                    var iso = await effects.PrepareIsolatedSaveAsync(descriptor, cancellation);
                    if (iso.Status == QaSaveIsolationStatus.RequiresRestart)
                    {
                        return new ConsoleAccessActivationResult(
                            ConsoleAccessActivationStatus.RequiresIsolatedRestart,
                            Current,
                            string.IsNullOrEmpty(iso.Message) ? "Isolated QA save restart is required before activating gameplay access." : iso.Message);
                    }
                    if (!iso.IsReady)
                    {
                        return new ConsoleAccessActivationResult(
                            ConsoleAccessActivationStatus.IsolationFailed,
                            Current,
                            string.IsNullOrEmpty(iso.Message) ? "Failed to prepare isolated QA save." : iso.Message);
                    }
                    if (iso.Status == QaSaveIsolationStatus.Ready)
                    {
                        lock (sync) isSaveIsolated = true;
                    }
                }
            }

            ConsoleAccessSnapshot snap;
            lock (sync)
            {
                lockedByUser = false;
                manualCandidate = new VerifiedCandidate
                {
                    Source = ConsoleAccessSource.SignedTicketManual,
                    Ticket = ticket,
                    RawToken = token.Trim(),
                    OriginLabel = "manual"
                };
                snap = RefreshSnapshotIfChangedLocked(utcNowProvider(), out _, out _) ?? currentSnapshot;
            }

            if (!ticket.IsIdentityBound && ticket.RequiresGameplayTaint)
                LatchTaintAndNotify();
            else
                Changed?.Invoke(snap);

            lock (sync) snap = currentSnapshot;
            return new ConsoleAccessActivationResult(
                ConsoleAccessActivationStatus.Activated,
                snap,
                $"Activated QA ticket '{ticket.TicketId}' (scopes={ticket.Scopes}).");
        }

        public async Task<ConsoleAccessActivationResult> TryAuthorizeAutomationRunnerAsync(CancellationToken cancellation = default)
        {
            if (IsEditorOrDevelopmentBuild)
                return new ConsoleAccessActivationResult(ConsoleAccessActivationStatus.Activated, Current, "Editor/Development build authorizes runners.");

            long now = utcNowProvider();
            VerifiedCandidate runnerCandidate = null;
            lock (sync)
            {
                if (lockedByUser)
                    return new ConsoleAccessActivationResult(ConsoleAccessActivationStatus.Denied, currentSnapshot, "QA access is locked for this session.");

                // Check active candidate first, then validated passive candidate (which stays dormant during clean Tier 2).
                if (IsValidCandidateAt(explicitCliCandidate, now) && explicitCliCandidate.Ticket.HasScope(QaTicketScopeFlags.RunnerAutomation))
                    runnerCandidate = explicitCliCandidate;
                else if (IsValidCandidateAt(manualCandidate, now) && manualCandidate.Ticket.HasScope(QaTicketScopeFlags.RunnerAutomation))
                    runnerCandidate = manualCandidate;
                else if (!explicitCliRejected && IsValidCandidateAt(passiveCandidate, now) && passiveCandidate.Ticket.HasScope(QaTicketScopeFlags.RunnerAutomation))
                    runnerCandidate = passiveCandidate;
            }

            if (runnerCandidate == null)
                return new ConsoleAccessActivationResult(ConsoleAccessActivationStatus.Denied, Current, "No valid runner.automation QA ticket is active.");

            var descriptor = CreateDescriptor(runnerCandidate.Source, runnerCandidate.Ticket);
            if (effects != null && ShouldIsolateSave(descriptor))
            {
                var iso = await effects.PrepareIsolatedSaveAsync(descriptor, cancellation);
                if (iso.Status == QaSaveIsolationStatus.RequiresRestart)
                    return new ConsoleAccessActivationResult(ConsoleAccessActivationStatus.RequiresIsolatedRestart, Current, iso.Message);
                if (!iso.IsReady)
                    return new ConsoleAccessActivationResult(ConsoleAccessActivationStatus.IsolationFailed, Current, iso.Message);
                if (iso.Status == QaSaveIsolationStatus.Ready)
                {
                    lock (sync) isSaveIsolated = true;
                }
            }

            LatchTaintAndNotify();
            lock (sync)
            {
                return new ConsoleAccessActivationResult(
                    ConsoleAccessActivationStatus.Activated,
                    currentSnapshot,
                    $"Authorized automation runner via ticket '{runnerCandidate.Ticket.TicketId}'.");
            }
        }

        public void Lock()
        {
            if (IsEditorOrDevelopmentBuild)
                return;

            ConsoleAccessSnapshot changedTo;
            lock (sync)
            {
                lockedByUser = true;
                privateChannelPasscodeUnlocked = false;
                manualCandidate = null;
                pendingSteamCandidates.Clear();
                changedTo = RefreshSnapshotIfChangedLocked(utcNowProvider(), out _, out _);
            }
            if (changedTo != null)
                Changed?.Invoke(changedTo);
        }

        public void ClearPassiveCandidate()
        {
            if (IsEditorOrDevelopmentBuild)
                return;

            ConsoleAccessSnapshot changedTo;
            lock (sync)
            {
                passiveCandidate = null;
                changedTo = RefreshSnapshotIfChangedLocked(utcNowProvider(), out _, out _);
            }
            if (changedTo != null)
                Changed?.Invoke(changedTo);
        }

        public void Revalidate()
        {
            if (IsEditorOrDevelopmentBuild)
                return;

            ConsoleAccessSnapshot changedTo;
            lock (sync)
            {
                changedTo = RefreshSnapshotIfChangedLocked(utcNowProvider(), out _, out _);
            }
            if (changedTo != null)
                Changed?.Invoke(changedTo);
        }

        public ConsoleCaller CreateCaller(ConsoleEnvironment runtimeEnvironment)
        {
            var snap = Current;
            if (runtimeEnvironment == ConsoleEnvironment.Editor || runtimeEnvironment == ConsoleEnvironment.DevelopmentPlayer)
            {
                return new ConsoleCaller(runtimeEnvironment, "dev", options.CapabilityMapping.BuildCallerCapabilities(snap));
            }

            string identity = snap.IsAuthorized
                ? (!string.IsNullOrEmpty(snap.TicketId) ? "qa:" + snap.TicketId : "channel:" + snap.ChannelName)
                : "release:locked";
            return new ConsoleCaller(ConsoleEnvironment.Player, identity, options.CapabilityMapping.BuildCallerCapabilities(snap));
        }

        public ConsoleResult Check(ConsoleCommand command, ConsoleCaller caller)
        {
            if (command == null || caller == null)
                return ConsoleResult.Failure("access-denied", "Invalid command or caller.");

            if ((command.Environments & caller.Environment) == 0)
                return ConsoleResult.Failure("environment-denied", "Command unavailable in this environment.");

            if (caller.Environment == ConsoleEnvironment.Editor || caller.Environment == ConsoleEnvironment.DevelopmentPlayer)
            {
                for (int i = 0; i < command.Capabilities.Count; i++)
                    if (!caller.HasCapability(command.Capabilities[i]))
                        return ConsoleResult.Failure("capability-denied", "Missing capability: " + command.Capabilities[i]);
                return ConsoleResult.Success();
            }

            // Strict Release Player enforcement (C2).
            var snap = Current;
            if (!snap.CanOpenConsole)
                return ConsoleResult.Failure("access-denied", "Console access is locked in Release.");

            if (!options.CapabilityMapping.IsClassifiedForPlayer(command))
                return ConsoleResult.Failure("unclassified-player-command", "Command lacks an explicit Release capability classification.");

            if (options.CapabilityMapping.RequiresGameplayExecution(command) && !snap.CanExecuteGameplay)
                return ConsoleResult.Failure("capability-denied", "Gameplay QA access is required for this command.");

            for (int i = 0; i < command.Capabilities.Count; i++)
            {
                if (!caller.HasCapability(command.Capabilities[i]))
                    return ConsoleResult.Failure("capability-denied", "Missing capability: " + command.Capabilities[i]);
            }

            return ConsoleResult.Success();
        }

        public async Task<ConsoleResult> PrepareExecutionAsync(ConsoleCommand command, ConsoleCaller caller, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            ConsoleResult check = Check(command, caller);
            if (!check.IsSuccess)
                return check;

            if (caller.Environment == ConsoleEnvironment.Editor || caller.Environment == ConsoleEnvironment.DevelopmentPlayer)
                return ConsoleResult.Success();

            if (!options.CapabilityMapping.RequiresGameplayExecution(command))
                return ConsoleResult.Success();

            // Pre-execution isolation and taint gate (Astra C4): runs BEFORE handler touches any game state.
            QaSessionDescriptor descriptor;
            bool needIsolation;
            lock (sync)
            {
                if (!currentSnapshot.CanExecuteGameplay)
                    return ConsoleResult.Failure("access-revoked", "Gameplay QA authorization is no longer active.");

                bool ticketRequestedIso = true;
                var active = SelectActiveTicketLocked(utcNowProvider());
                if (active != null)
                    ticketRequestedIso = active.Ticket.IsolateSave;

                descriptor = new QaSessionDescriptor(
                    currentSnapshot.Source,
                    options.ExpectedApp,
                    !string.IsNullOrEmpty(currentSnapshot.TicketId) ? currentSnapshot.TicketId : currentSnapshot.ChannelName,
                    SignedQaTicketVerifier.ComputeSafeDirectorySlug(
                        options.ExpectedApp,
                        !string.IsNullOrEmpty(currentSnapshot.TicketId) ? currentSnapshot.TicketId : currentSnapshot.ChannelName),
                    ticketRequestedIso);
                needIsolation = !isSaveIsolated && effects != null && ShouldIsolateSave(descriptor);
            }

            if (needIsolation)
            {
                var iso = await effects.PrepareIsolatedSaveAsync(descriptor, cancellation);
                if (iso.Status == QaSaveIsolationStatus.RequiresRestart)
                    return ConsoleResult.Failure("requires-isolated-restart",
                        string.IsNullOrEmpty(iso.Message) ? "Please switch to QA isolated save mode before running gameplay commands." : iso.Message);
                if (!iso.IsReady)
                    return ConsoleResult.Failure("save-isolation-failed",
                        string.IsNullOrEmpty(iso.Message) ? "Failed to prepare isolated QA save before execution." : iso.Message);
                if (iso.Status == QaSaveIsolationStatus.Ready)
                {
                    lock (sync) isSaveIsolated = true;
                }
            }

            // Re-verify once more after await in case access was revoked during isolation preparation.
            cancellation.ThrowIfCancellationRequested();
            var postSnap = Current;
            if (!postSnap.CanExecuteGameplay)
                return ConsoleResult.Failure("access-revoked", "Gameplay QA authorization expired or was revoked.");

            LatchTaintAndNotify();
            return ConsoleResult.Success();
        }

        private bool ShouldIsolateSave(QaSessionDescriptor descriptor) =>
            options.EnforceReleaseSaveIsolation || descriptor.TicketRequestedIsolation;

        private void LatchTaintAndNotify()
        {
            ConsoleAccessSnapshot changedTo;
            bool newlyTainted;
            lock (sync)
            {
                newlyTainted = !isTainted;
                isTainted = true;
                changedTo = RefreshSnapshotIfChangedLocked(utcNowProvider(), out _, out _);
            }
            if (newlyTainted)
                effects?.MarkGameplayUse();
            if (changedTo != null)
                Changed?.Invoke(changedTo);
        }

        private QaTicketBindingContext CreateBindingContextLocked() =>
            new QaTicketBindingContext(deviceIdsProvider(), currentSteamId);

        private void AddPendingSteamLocked(ConsoleAccessSource source, string rawToken, string originLabel)
        {
            if (pendingSteamCandidates.Count >= MaxPendingSteamCandidates)
                return;
            pendingSteamCandidates.Add(new PendingSteamCandidate
            {
                Source = source,
                RawToken = rawToken,
                OriginLabel = originLabel
            });
        }

        private static bool MatchesSteamBinding(SignedQaTicket ticket, string steamId) =>
            ticket == null || string.IsNullOrEmpty(ticket.SteamId) ||
            string.Equals(ticket.SteamId, steamId, StringComparison.Ordinal);

        private static bool IsValidCandidateAt(VerifiedCandidate candidate, long now) =>
            candidate != null && candidate.Ticket != null && !candidate.Ticket.IsExpiredAt(now);

        private VerifiedCandidate SelectActiveTicketLocked(long now)
        {
            if (IsValidCandidateAt(manualCandidate, now))
                return manualCandidate;
            if (IsValidCandidateAt(explicitCliCandidate, now))
                return explicitCliCandidate;
            if (explicitCliRejected)
                return null;
            if (ConsoleAccessChannelRules.IsTrustedPrivateChannel(channelEvidence, options.PrivateChannels, options.RequirePrivateBuildMarker))
                return null; // Tier 2 clean private channel takes precedence over passive disk tickets.
            if (IsValidCandidateAt(passiveCandidate, now))
                return passiveCandidate;
            return null;
        }

        private QaSessionDescriptor CreateDescriptor(ConsoleAccessSource source, SignedQaTicket ticket) =>
            new QaSessionDescriptor(
                source,
                options.ExpectedApp,
                ticket.TicketId,
                SignedQaTicketVerifier.ComputeSafeDirectorySlug(options.ExpectedApp, ticket.TicketId),
                ticket.IsolateSave);

        private ConsoleAccessSnapshot RefreshSnapshotIfChangedLocked(
            long now,
            out SignedQaTicket newlyActiveTicket,
            out ConsoleAccessSource newlyActiveSource)
        {
            newlyActiveTicket = null;
            newlyActiveSource = ConsoleAccessSource.None;
            var prev = currentSnapshot;
            var next = ComputeSnapshotLocked(now);
            if (SnapshotsEquivalent(prev, next))
                return null;

            revision++;
            next = new ConsoleAccessSnapshot(
                next.Source,
                next.State,
                next.GrantedScopes,
                next.CustomScopes,
                next.TicketId,
                next.ChannelName,
                next.ExpiresAtUnixSeconds,
                next.IsPermanent,
                next.IsTainted,
                next.IsSaveIsolated,
                revision,
                next.Diagnostic,
                next.IsPrivateChannelPasscodeRequired);
            currentSnapshot = next;

            var active = SelectActiveTicketLocked(now);
            if (active != null && (prev == null || !string.Equals(prev.TicketId, active.Ticket.TicketId, StringComparison.Ordinal) || prev.Source != active.Source))
            {
                newlyActiveTicket = active.Ticket;
                newlyActiveSource = active.Source;
            }
            return next;
        }

        private ConsoleAccessSnapshot ComputeSnapshotLocked(long now)
        {
            if (isEditor)
            {
                return new ConsoleAccessSnapshot(
                    ConsoleAccessSource.Editor,
                    ConsoleAccessState.Authorized,
                    QaTicketScopeFlags.ConsoleReadonly | QaTicketScopeFlags.ConsoleGameplay | QaTicketScopeFlags.RunnerAutomation,
                    options.AllowedCustomScopes,
                    string.Empty,
                    string.Empty,
                    0L,
                    true,
                    isTainted,
                    isSaveIsolated,
                    revision,
                    "Editor");
            }

            if (isDevelopmentBuild)
            {
                return new ConsoleAccessSnapshot(
                    ConsoleAccessSource.DevelopmentBuild,
                    ConsoleAccessState.Authorized,
                    QaTicketScopeFlags.ConsoleReadonly | QaTicketScopeFlags.ConsoleGameplay | QaTicketScopeFlags.RunnerAutomation,
                    options.AllowedCustomScopes,
                    string.Empty,
                    string.Empty,
                    0L,
                    true,
                    isTainted,
                    isSaveIsolated,
                    revision,
                    "DevelopmentBuild");
            }

            if (lockedByUser)
            {
                return new ConsoleAccessSnapshot(
                    ConsoleAccessSource.None,
                    ConsoleAccessState.Revoked,
                    QaTicketScopeFlags.None,
                    null,
                    string.Empty,
                    string.Empty,
                    0L,
                    false,
                    isTainted,
                    isSaveIsolated,
                    revision,
                    "Locked by user for this session.");
            }

            // Expire any stale candidates.
            if (manualCandidate != null && manualCandidate.Ticket.IsExpiredAt(now)) { manualCandidate = null; revokedByExpiryOrIdentity = true; lastRevocationReason = "QA ticket expired."; }
            if (explicitCliCandidate != null && explicitCliCandidate.Ticket.IsExpiredAt(now)) { explicitCliCandidate = null; revokedByExpiryOrIdentity = true; lastRevocationReason = "QA ticket expired."; }
            if (passiveCandidate != null && passiveCandidate.Ticket.IsExpiredAt(now)) { passiveCandidate = null; revokedByExpiryOrIdentity = true; lastRevocationReason = "QA ticket expired."; }

            // Priority 1: Manual activation via in-game modal.
            if (manualCandidate != null)
            {
                revokedByExpiryOrIdentity = false;
                return FromTicket(manualCandidate, isTainted, isSaveIsolated, revision);
            }

            // Priority 2: Explicit CLI ticket.
            if (explicitCliCandidate != null)
            {
                revokedByExpiryOrIdentity = false;
                return FromTicket(explicitCliCandidate, isTainted, isSaveIsolated, revision);
            }

            if (explicitCliRejected)
                return ConsoleAccessSnapshot.Locked(revision, isTainted, isSaveIsolated, "CLI ticket rejected: " + explicitCliError);

            // Priority 3: Clean Tier 2 Trusted Private Channel (prevents passive shared tickets from pre-tainting private branch runs).
            if (ConsoleAccessChannelRules.IsTrustedPrivateChannel(channelEvidence, options.PrivateChannels, options.RequirePrivateBuildMarker))
            {
                revokedByExpiryOrIdentity = false;
                if (options.RequirePasscodeOnPrivateChannel && !privateChannelPasscodeUnlocked)
                {
                    return new ConsoleAccessSnapshot(
                        ConsoleAccessSource.TrustedPrivateChannel,
                        ConsoleAccessState.Locked,
                        QaTicketScopeFlags.None,
                        null,
                        string.Empty,
                        channelEvidence.ChannelName,
                        0L,
                        false,
                        isTainted,
                        isSaveIsolated,
                        revision,
                        "Trusted private channel '" + channelEvidence.ChannelName + "' requires passcode unlock.",
                        isPrivateChannelPasscodeRequired: true);
                }

                return new ConsoleAccessSnapshot(
                    ConsoleAccessSource.TrustedPrivateChannel,
                    ConsoleAccessState.Authorized,
                    QaTicketScopeFlags.ConsoleReadonly | QaTicketScopeFlags.ConsoleGameplay,
                    null,
                    string.Empty,
                    channelEvidence.ChannelName,
                    0L,
                    true,
                    isTainted,
                    isSaveIsolated,
                    revision,
                    "Trusted private channel: " + channelEvidence.ChannelName);
            }

            // Priority 4: Passive discovered ticket (app-dir / persistentDataPath / shared studio user folder).
            if (passiveCandidate != null)
            {
                revokedByExpiryOrIdentity = false;
                return FromTicket(passiveCandidate, isTainted, isSaveIsolated, revision);
            }

            // Pending Steam identity for deferred Steam-bound tickets.
            if (pendingSteamCandidates.Count > 0 && string.IsNullOrEmpty(currentSteamId))
            {
                return new ConsoleAccessSnapshot(
                    ConsoleAccessSource.None,
                    ConsoleAccessState.PendingIdentity,
                    QaTicketScopeFlags.None,
                    null,
                    string.Empty,
                    string.Empty,
                    0L,
                    false,
                    isTainted,
                    isSaveIsolated,
                    revision,
                    "Waiting for Steam identity to verify bound QA ticket.");
            }

            if (revokedByExpiryOrIdentity)
            {
                return new ConsoleAccessSnapshot(
                    ConsoleAccessSource.None,
                    ConsoleAccessState.Revoked,
                    QaTicketScopeFlags.None,
                    null,
                    string.Empty,
                    string.Empty,
                    0L,
                    false,
                    isTainted,
                    isSaveIsolated,
                    revision,
                    string.IsNullOrEmpty(lastRevocationReason) ? "QA ticket expired." : lastRevocationReason);
            }

            return ConsoleAccessSnapshot.Locked(revision, isTainted, isSaveIsolated, "No active QA authorization.");
        }

        private static ConsoleAccessSnapshot FromTicket(VerifiedCandidate c, bool tainted, bool isolated, long rev) =>
            new ConsoleAccessSnapshot(
                c.Source,
                ConsoleAccessState.Authorized,
                c.Ticket.Scopes,
                c.Ticket.CustomScopes,
                c.Ticket.TicketId,
                string.Empty,
                c.Ticket.ExpiresAtUnixSeconds,
                c.Ticket.IsPermanent,
                tainted,
                isolated,
                rev,
                "Ticket " + c.Ticket.TicketId);

        private static bool SnapshotsEquivalent(ConsoleAccessSnapshot a, ConsoleAccessSnapshot b)
        {
            if (a == null || b == null) return false;
            return a.Source == b.Source &&
                   a.State == b.State &&
                   a.GrantedScopes == b.GrantedScopes &&
                   a.IsTainted == b.IsTainted &&
                   a.IsSaveIsolated == b.IsSaveIsolated &&
                   a.IsPrivateChannelPasscodeRequired == b.IsPrivateChannelPasscodeRequired &&
                   a.IsPermanent == b.IsPermanent &&
                   a.ExpiresAtUnixSeconds == b.ExpiresAtUnixSeconds &&
                   string.Equals(a.TicketId, b.TicketId, StringComparison.Ordinal) &&
                   string.Equals(a.ChannelName, b.ChannelName, StringComparison.Ordinal) &&
                   string.Equals(a.Diagnostic, b.Diagnostic, StringComparison.Ordinal);
        }

        private static ConsoleAccessActivationStatus MapVerificationFailure(QaTicketVerificationStatus status)
        {
            switch (status)
            {
                case QaTicketVerificationStatus.Expired:
                    return ConsoleAccessActivationStatus.Expired;
                case QaTicketVerificationStatus.DeviceMismatch:
                case QaTicketVerificationStatus.SteamIdMismatch:
                    return ConsoleAccessActivationStatus.BindingMismatch;
                case QaTicketVerificationStatus.KeyringEmpty:
                    return ConsoleAccessActivationStatus.Denied;
                default:
                    return ConsoleAccessActivationStatus.InvalidTicket;
            }
        }
    }
}
