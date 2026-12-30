using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Console.Security
{
    public enum ConsoleAccessSource
    {
        None = 0,
        Editor,
        DevelopmentBuild,
        TrustedPrivateChannel,
        SignedTicketCli,
        SignedTicketAppDir,
        SignedTicketPersistentData,
        SignedTicketSharedStudio,
        SignedTicketManual
    }

    public enum ConsoleAccessState
    {
        Locked = 0,
        PendingIdentity,
        Authorized,
        Revoked
    }

    public enum ConsoleAccessActivationStatus
    {
        Activated = 0,
        PendingIdentity,
        RequiresIsolatedRestart,
        InvalidTicket,
        Expired,
        BindingMismatch,
        IsolationFailed,
        Denied
    }

    public enum QaSaveIsolationStatus
    {
        Ready = 0,
        NotRequired,
        RequiresRestart,
        Failed
    }

    public readonly struct QaSaveIsolationResult
    {
        public QaSaveIsolationStatus Status { get; }
        public string SandboxPath { get; }
        public string Message { get; }
        public bool IsReady => Status == QaSaveIsolationStatus.Ready || Status == QaSaveIsolationStatus.NotRequired;

        public QaSaveIsolationResult(QaSaveIsolationStatus status, string sandboxPath = "", string message = "")
        {
            Status = status;
            SandboxPath = sandboxPath ?? string.Empty;
            Message = message ?? string.Empty;
        }

        public static QaSaveIsolationResult Ready(string sandboxPath = "") =>
            new QaSaveIsolationResult(QaSaveIsolationStatus.Ready, sandboxPath, string.Empty);

        public static QaSaveIsolationResult NotRequired() =>
            new QaSaveIsolationResult(QaSaveIsolationStatus.NotRequired, string.Empty, string.Empty);

        public static QaSaveIsolationResult RequiresRestart(string message) =>
            new QaSaveIsolationResult(QaSaveIsolationStatus.RequiresRestart, string.Empty, message);

        public static QaSaveIsolationResult Failed(string message) =>
            new QaSaveIsolationResult(QaSaveIsolationStatus.Failed, string.Empty, message);
    }

    public readonly struct QaSessionDescriptor
    {
        public ConsoleAccessSource Source { get; }
        public string App { get; }
        public string SessionId { get; }
        public string DirectorySlug { get; }
        public bool TicketRequestedIsolation { get; }

        public QaSessionDescriptor(
            ConsoleAccessSource source,
            string app,
            string sessionId,
            string directorySlug,
            bool ticketRequestedIsolation)
        {
            Source = source;
            App = app ?? string.Empty;
            SessionId = sessionId ?? string.Empty;
            DirectorySlug = directorySlug ?? string.Empty;
            TicketRequestedIsolation = ticketRequestedIsolation;
        }
    }

    public interface IQaRuntimeEffects
    {
        Task<QaSaveIsolationResult> PrepareIsolatedSaveAsync(QaSessionDescriptor descriptor, CancellationToken cancellation);
        void MarkGameplayUse();
    }

    public readonly struct RuntimeChannelEvidence
    {
        public string ChannelName { get; }
        public bool IsVerifiedPlatform { get; }
        public bool AppIdVerified { get; }
        public bool IdentityVerified { get; }
        public bool HasPrivateBuildMarker { get; }
        public string Diagnostic { get; }

        public RuntimeChannelEvidence(
            string channelName,
            bool isVerifiedPlatform,
            bool appIdVerified,
            bool identityVerified,
            bool hasPrivateBuildMarker = false,
            string diagnostic = "")
        {
            ChannelName = (channelName ?? string.Empty).Trim();
            IsVerifiedPlatform = isVerifiedPlatform;
            AppIdVerified = appIdVerified;
            IdentityVerified = identityVerified;
            HasPrivateBuildMarker = hasPrivateBuildMarker;
            Diagnostic = diagnostic ?? string.Empty;
        }

        public static RuntimeChannelEvidence None => default;
    }

    public static class ConsoleAccessChannelRules
    {
        private static readonly HashSet<string> ReservedPublicChannels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "",
            "public",
            "default",
            "beta",
            "openbeta",
            "public-beta",
            "demo",
            "retail",
            "release",
            "live"
        };

        public static bool IsReservedPublicChannel(string channelName)
        {
            string clean = (channelName ?? string.Empty).Trim();
            return clean.Length == 0 || ReservedPublicChannels.Contains(clean);
        }

        public static bool IsTrustedPrivateChannel(
            RuntimeChannelEvidence evidence,
            IReadOnlyCollection<string> allowlist,
            bool requirePrivateBuildMarker)
        {
            if (allowlist == null || allowlist.Count == 0)
                return false;
            if (!evidence.IsVerifiedPlatform || !evidence.AppIdVerified || !evidence.IdentityVerified)
                return false;
            if (requirePrivateBuildMarker && !evidence.HasPrivateBuildMarker)
                return false;
            if (IsReservedPublicChannel(evidence.ChannelName))
                return false;

            foreach (string allowed in allowlist)
            {
                string cleanAllowed = (allowed ?? string.Empty).Trim();
                if (cleanAllowed.Length == 0 || IsReservedPublicChannel(cleanAllowed))
                    continue;
                if (string.Equals(evidence.ChannelName, cleanAllowed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }

    public sealed class ConsoleAccessSnapshot
    {
        private static readonly IReadOnlyCollection<string> EmptyCustom = new ReadOnlyCollection<string>(Array.Empty<string>());

        public ConsoleAccessSource Source { get; }
        public ConsoleAccessState State { get; }
        public QaTicketScopeFlags GrantedScopes { get; }
        public IReadOnlyCollection<string> CustomScopes { get; }
        public string TicketId { get; }
        public string ChannelName { get; }
        public long ExpiresAtUnixSeconds { get; }
        public bool IsPermanent { get; }
        public bool IsTainted { get; }
        public bool IsSaveIsolated { get; }
        public bool IsPrivateChannelPasscodeRequired { get; }
        public long Revision { get; }
        public string Diagnostic { get; }

        public bool IsAuthorized => State == ConsoleAccessState.Authorized;
        public bool CanOpenConsole => IsAuthorized &&
            ((GrantedScopes & (QaTicketScopeFlags.ConsoleReadonly | QaTicketScopeFlags.ConsoleGameplay)) != 0);
        public bool CanExecuteGameplay => IsAuthorized &&
            (GrantedScopes & QaTicketScopeFlags.ConsoleGameplay) != 0;
        public bool CanRunAutomation => IsAuthorized &&
            (GrantedScopes & QaTicketScopeFlags.RunnerAutomation) != 0;

        public ConsoleAccessSnapshot(
            ConsoleAccessSource source,
            ConsoleAccessState state,
            QaTicketScopeFlags grantedScopes,
            IReadOnlyCollection<string> customScopes,
            string ticketId,
            string channelName,
            long expiresAtUnixSeconds,
            bool isPermanent,
            bool isTainted,
            bool isSaveIsolated,
            long revision,
            string diagnostic,
            bool isPrivateChannelPasscodeRequired = false)
        {
            Source = source;
            State = state;
            GrantedScopes = grantedScopes;
            CustomScopes = customScopes ?? EmptyCustom;
            TicketId = ticketId ?? string.Empty;
            ChannelName = channelName ?? string.Empty;
            ExpiresAtUnixSeconds = expiresAtUnixSeconds;
            IsPermanent = isPermanent;
            IsTainted = isTainted;
            IsSaveIsolated = isSaveIsolated;
            IsPrivateChannelPasscodeRequired = isPrivateChannelPasscodeRequired;
            Revision = revision;
            Diagnostic = diagnostic ?? string.Empty;
        }

        public bool HasCustomScope(string scope)
        {
            if (string.IsNullOrWhiteSpace(scope) || CustomScopes.Count == 0)
                return false;
            foreach (string s in CustomScopes)
                if (string.Equals(s, scope, StringComparison.Ordinal))
                    return true;
            return false;
        }

        public static ConsoleAccessSnapshot Locked(long revision, bool isTainted, bool isSaveIsolated, string diagnostic = "") =>
            new ConsoleAccessSnapshot(
                ConsoleAccessSource.None,
                ConsoleAccessState.Locked,
                QaTicketScopeFlags.None,
                EmptyCustom,
                string.Empty,
                string.Empty,
                0L,
                false,
                isTainted,
                isSaveIsolated,
                revision,
                diagnostic);
    }

    public readonly struct ConsoleAccessActivationResult
    {
        public ConsoleAccessActivationStatus Status { get; }
        public ConsoleAccessSnapshot Snapshot { get; }
        public string Diagnostic { get; }
        public bool IsSuccess => Status == ConsoleAccessActivationStatus.Activated;

        public ConsoleAccessActivationResult(
            ConsoleAccessActivationStatus status,
            ConsoleAccessSnapshot snapshot,
            string diagnostic)
        {
            Status = status;
            Snapshot = snapshot;
            Diagnostic = diagnostic ?? string.Empty;
        }
    }

    /// <summary>
    /// Maps project-defined capability identifiers to ZeroEngine's canonical readonly/gameplay access tiers.
    /// Any Player-visible command outside the built-in `ze.console` module must declare at least one recognized capability
    /// or fail closed in Release builds.
    /// </summary>
    public sealed class ConsoleCapabilityMapping
    {
        private readonly HashSet<string> readonlyCapabilities;
        private readonly HashSet<string> gameplayCapabilities;
        private readonly HashSet<string> releaseGateCapabilities;
        private readonly HashSet<string> customCapabilities;

        public static ConsoleCapabilityMapping Default { get; } = new ConsoleCapabilityMapping();

        public IReadOnlyCollection<string> ReadonlyCapabilities => readonlyCapabilities;
        public IReadOnlyCollection<string> GameplayCapabilities => gameplayCapabilities;
        public IReadOnlyCollection<string> ReleaseGateCapabilities => releaseGateCapabilities;
        public IReadOnlyCollection<string> CustomCapabilities => customCapabilities;

        public ConsoleCapabilityMapping(
            IEnumerable<string> readonlyCapabilities = null,
            IEnumerable<string> gameplayCapabilities = null,
            IEnumerable<string> releaseGateCapabilities = null,
            IEnumerable<string> customCapabilities = null)
        {
            this.readonlyCapabilities = new HashSet<string>(StringComparer.Ordinal) { ConsoleAccessScopes.Readonly };
            this.gameplayCapabilities = new HashSet<string>(StringComparer.Ordinal) { ConsoleAccessScopes.Gameplay };
            this.releaseGateCapabilities = new HashSet<string>(StringComparer.Ordinal);
            this.customCapabilities = new HashSet<string>(StringComparer.Ordinal);

            if (readonlyCapabilities != null)
                foreach (string c in readonlyCapabilities)
                    if (!string.IsNullOrWhiteSpace(c)) this.readonlyCapabilities.Add(c.Trim());

            if (gameplayCapabilities != null)
                foreach (string c in gameplayCapabilities)
                    if (!string.IsNullOrWhiteSpace(c)) this.gameplayCapabilities.Add(c.Trim());

            if (releaseGateCapabilities != null)
                foreach (string c in releaseGateCapabilities)
                    if (!string.IsNullOrWhiteSpace(c)) this.releaseGateCapabilities.Add(c.Trim());

            if (customCapabilities != null)
                foreach (string c in customCapabilities)
                    if (!string.IsNullOrWhiteSpace(c)) this.customCapabilities.Add(c.Trim());
        }

        public bool IsBuiltInReadonlyCommand(ConsoleCommand command) =>
            command != null && string.Equals(command.Module, "ze.console", StringComparison.Ordinal);

        public bool RequiresGameplayExecution(ConsoleCommand command)
        {
            if (command == null || IsBuiltInReadonlyCommand(command))
                return false;

            bool hasReadonly = false;
            for (int i = 0; i < command.Capabilities.Count; i++)
            {
                string cap = command.Capabilities[i];
                if (gameplayCapabilities.Contains(cap) || customCapabilities.Contains(cap))
                    return true;
                if (readonlyCapabilities.Contains(cap))
                    hasReadonly = true;
            }

            // Fail-closed: any unclassified non-built-in command is treated as mutating gameplay.
            return !hasReadonly;
        }

        public bool IsClassifiedForPlayer(ConsoleCommand command)
        {
            if (command == null)
                return false;
            if (IsBuiltInReadonlyCommand(command))
                return true;

            bool hasRecognizedTier = false;
            for (int i = 0; i < command.Capabilities.Count; i++)
            {
                string cap = command.Capabilities[i];
                if (readonlyCapabilities.Contains(cap) || gameplayCapabilities.Contains(cap) || customCapabilities.Contains(cap))
                    hasRecognizedTier = true;
                else if (!releaseGateCapabilities.Contains(cap))
                    return false; // Unknown capability fails closed unless explicitly mapped.
            }
            return hasRecognizedTier;
        }

        public string[] BuildCallerCapabilities(ConsoleAccessSnapshot snapshot)
        {
            if (snapshot == null || !snapshot.IsAuthorized)
                return Array.Empty<string>();

            var result = new HashSet<string>(StringComparer.Ordinal);
            bool anyConsole = snapshot.CanOpenConsole;
            if (anyConsole)
            {
                foreach (string c in releaseGateCapabilities) result.Add(c);
                foreach (string c in readonlyCapabilities) result.Add(c);
            }
            if (snapshot.CanExecuteGameplay)
            {
                foreach (string c in gameplayCapabilities) result.Add(c);
            }
            foreach (string custom in snapshot.CustomScopes)
                result.Add(custom);

            var arr = new string[result.Count];
            result.CopyTo(arr);
            return arr;
        }
    }

    public interface IConsoleAccessGate
    {
        ConsoleAccessSnapshot Current { get; }
        ConsoleCapabilityMapping CapabilityMapping { get; }
        ConsoleCaller CreateCaller(ConsoleEnvironment runtimeEnvironment);
        ConsoleResult Check(ConsoleCommand command, ConsoleCaller caller);
        Task<ConsoleResult> PrepareExecutionAsync(ConsoleCommand command, ConsoleCaller caller, CancellationToken cancellation);
        bool UnlockPrivateChannelWithPasscode(bool taintGameplay = true);
        ConsoleAccessSnapshot ClearPlatformSession();
        void Lock();
        event Action<ConsoleAccessSnapshot> Changed;
    }

    /// <summary>
    /// Reusable Knuth-Morris-Pratt (KMP) streaming sequence matcher for project-supplied
    /// hidden debug/QA passcodes and key combos (chars, legacy KeyCode, InputSystem Key, or any token).
    /// Zero allocations during matching; never hardcodes secrets inside ZeroEngine.
    /// </summary>
    public sealed class ConsoleSequenceMatcher<T>
    {
        private readonly T[] sequence;
        private readonly int[] prefixes;
        private readonly IEqualityComparer<T> comparer;
        private int position;
        private double lastTokenTimestampSeconds;
        private bool hasLastTokenTimestamp;

        public int Length => sequence.Length;
        public int MatchedLength => position;
        public bool IsConfigured => sequence.Length > 0;

        public ConsoleSequenceMatcher(
            IReadOnlyList<T> sequence,
            IEqualityComparer<T> comparer = null,
            int maxLength = ConsoleSequenceMatcher.DefaultMaxSequenceLength)
        {
            if (maxLength <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxLength));

            this.comparer = comparer ?? EqualityComparer<T>.Default;

            if (sequence == null || sequence.Count == 0)
            {
                this.sequence = Array.Empty<T>();
                prefixes = Array.Empty<int>();
                return;
            }

            if (sequence.Count > maxLength)
                throw new ArgumentOutOfRangeException(nameof(sequence), $"Sequence length {sequence.Count} exceeds maximum {maxLength}.");

            this.sequence = new T[sequence.Count];
            for (int i = 0; i < sequence.Count; i++)
                this.sequence[i] = sequence[i];

            prefixes = new int[this.sequence.Length];
            for (int i = 1; i < this.sequence.Length; i++)
            {
                int prefix = prefixes[i - 1];
                while (prefix > 0 && !this.comparer.Equals(this.sequence[i], this.sequence[prefix]))
                    prefix = prefixes[prefix - 1];
                if (this.comparer.Equals(this.sequence[i], this.sequence[prefix]))
                    prefix++;
                prefixes[i] = prefix;
            }
        }

        public bool Advance(T token)
        {
            if (sequence.Length == 0)
                return false;

            while (position > 0 && !comparer.Equals(token, sequence[position]))
                position = prefixes[position - 1];

            if (comparer.Equals(token, sequence[position]))
                position++;

            if (position < sequence.Length)
                return false;

            position = 0;
            hasLastTokenTimestamp = false;
            return true;
        }

        public bool AdvanceWithTimeout(T token, double nowSeconds, double timeoutSeconds)
        {
            if (sequence.Length == 0)
                return false;
            if (double.IsNaN(nowSeconds) || double.IsInfinity(nowSeconds))
                throw new ArgumentOutOfRangeException(nameof(nowSeconds));
            if (double.IsNaN(timeoutSeconds) || double.IsInfinity(timeoutSeconds) || timeoutSeconds <= 0d)
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));

            ResetIfTimedOut(nowSeconds, timeoutSeconds);
            lastTokenTimestampSeconds = nowSeconds;
            hasLastTokenTimestamp = true;
            return Advance(token);
        }

        public bool ResetIfTimedOut(double nowSeconds, double timeoutSeconds)
        {
            if (!hasLastTokenTimestamp || position == 0 || timeoutSeconds <= 0d)
                return false;
            if (nowSeconds - lastTokenTimestampSeconds > timeoutSeconds || nowSeconds < lastTokenTimestampSeconds)
            {
                Reset();
                return true;
            }
            return false;
        }

        public void Reset()
        {
            position = 0;
            hasLastTokenTimestamp = false;
            lastTokenTimestampSeconds = 0d;
        }
    }

    public static class ConsoleSequenceMatcher
    {
        public const int DefaultMaxSequenceLength = 128;

        public static ConsoleSequenceMatcher<char> ForString(string sequence, bool ignoreCase = false, int maxLength = DefaultMaxSequenceLength)
        {
            if (string.IsNullOrEmpty(sequence))
                return new ConsoleSequenceMatcher<char>(Array.Empty<char>(), null, maxLength);
            if (sequence.Length > maxLength)
                throw new ArgumentOutOfRangeException(nameof(sequence), $"Sequence length {sequence.Length} exceeds maximum {maxLength}.");

            var chars = new char[sequence.Length];
            for (int i = 0; i < sequence.Length; i++)
                chars[i] = ignoreCase ? char.ToLowerInvariant(sequence[i]) : sequence[i];

            return new ConsoleSequenceMatcher<char>(
                chars,
                ignoreCase ? CaseInsensitiveCharComparer.Instance : EqualityComparer<char>.Default,
                maxLength);
        }

        /// <summary>
        /// Buffer-backed sequence advancement retaining the longest matching prefix on mismatch.
        /// Handy when callers keep a serialized/inspector-visible buffer alongside project asset sequences.
        /// </summary>
        public static bool Advance<T>(
            IReadOnlyList<T> sequence,
            List<T> buffer,
            T token,
            IEqualityComparer<T> comparer = null)
        {
            if (sequence == null || sequence.Count == 0 || buffer == null)
            {
                buffer?.Clear();
                return false;
            }

            comparer ??= EqualityComparer<T>.Default;
            if (buffer.Capacity < sequence.Count)
                buffer.Capacity = sequence.Count;

            buffer.Add(token);
            if (buffer.Count > sequence.Count || !IsPrefixMatch(sequence, buffer, comparer))
                TrimToLongestMatchingSuffix(sequence, buffer, comparer);

            if (buffer.Count == sequence.Count)
            {
                buffer.Clear();
                return true;
            }

            return false;
        }

        private static bool IsPrefixMatch<T>(IReadOnlyList<T> sequence, List<T> buffer, IEqualityComparer<T> comparer)
        {
            for (int i = 0; i < buffer.Count; i++)
            {
                if (!comparer.Equals(sequence[i], buffer[i]))
                    return false;
            }
            return true;
        }

        private static void TrimToLongestMatchingSuffix<T>(IReadOnlyList<T> sequence, List<T> buffer, IEqualityComparer<T> comparer)
        {
            int count = buffer.Count;
            int maxKeep = Math.Min(count - 1, sequence.Count);
            for (int keep = maxKeep; keep > 0; keep--)
            {
                int start = count - keep;
                bool matches = true;
                for (int i = 0; i < keep; i++)
                {
                    if (!comparer.Equals(sequence[i], buffer[start + i]))
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    for (int i = 0; i < keep; i++)
                        buffer[i] = buffer[start + i];
                    buffer.RemoveRange(keep, count - keep);
                    return;
                }
            }

            buffer.Clear();
        }

        private sealed class CaseInsensitiveCharComparer : IEqualityComparer<char>
        {
            public static readonly CaseInsensitiveCharComparer Instance = new CaseInsensitiveCharComparer();
            public bool Equals(char x, char y) => char.ToLowerInvariant(x) == char.ToLowerInvariant(y);
            public int GetHashCode(char obj) => char.ToLowerInvariant(obj).GetHashCode();
        }
    }

    /// <summary>
    /// Unified IConsoleExecutionPolicy bridging ConsoleSession to an IConsoleAccessGate.
    /// Check() is strictly pure for discovery/completion/hints; PrepareExecutionAsync() enforces
    /// live authorization, pre-execution save isolation, and taint latching before side effects.
    /// </summary>
    public sealed class ConsoleAccessExecutionPolicy : IConsoleExecutionPolicy
    {
        private readonly IConsoleAccessGate gate;

        public ConsoleAccessExecutionPolicy(IConsoleAccessGate gate)
        {
            this.gate = gate ?? throw new ArgumentNullException(nameof(gate));
        }

        public ConsoleResult Check(ConsoleCommand command, ConsoleCaller caller) =>
            gate.Check(command, caller);

        public Task<ConsoleResult> PrepareExecutionAsync(ConsoleCommand command, ConsoleCaller caller, CancellationToken cancellation) =>
            gate.PrepareExecutionAsync(command, caller, cancellation);
    }
}
