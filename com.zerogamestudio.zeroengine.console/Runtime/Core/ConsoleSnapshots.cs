using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ZeroEngine.Console
{
    /// <summary>
    /// Project-supplied read-only runtime state snapshot section exposed via the unified
    /// <c>ze-snapshot</c> command and <c>ze.console snapshot</c> Pipeline CLI.
    /// </summary>
    public interface IConsoleSnapshotProvider
    {
        string Section { get; }
        string Description { get; }
        object Capture(ConsoleCaller caller);
    }

    public enum ConsoleSnapshotSectionStatus
    {
        Found = 0,
        NotFound = 1,
        AccessDenied = 2,
        Failed = 3
    }

    public sealed class ConsoleSnapshotSectionResult
    {
        public ConsoleSnapshotSectionStatus Status { get; }
        public string Section { get; }
        public object Data { get; }
        public string Error { get; }
        public bool IsFound => Status == ConsoleSnapshotSectionStatus.Found;

        public ConsoleSnapshotSectionResult(ConsoleSnapshotSectionStatus status, string section, object data, string error)
        {
            Status = status;
            Section = section ?? string.Empty;
            Data = data;
            Error = error ?? string.Empty;
        }
    }

    public sealed class ConsoleSnapshotBatchResult
    {
        public string[] Sections { get; }
        public Dictionary<string, object> Data { get; }
        public Dictionary<string, string> Errors { get; }
        public int CapturedCount { get; }
        public int ErrorCount => Errors.Count;
        public bool Partial => CapturedCount > 0 && ErrorCount > 0;
        public bool Succeeded => ErrorCount == 0;

        public ConsoleSnapshotBatchResult(string[] sections, Dictionary<string, object> data, Dictionary<string, string> errors, int capturedCount)
        {
            Sections = sections ?? Array.Empty<string>();
            Data = data ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            Errors = errors ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            CapturedCount = capturedCount;
        }
    }

    /// <summary>
    /// Thread-safe registry of named read-only state snapshot providers attached to a <see cref="ConsoleSession"/>.
    /// </summary>
    public sealed class ConsoleSnapshotRegistry : IDisposable
    {
        private static readonly HashSet<string> ReservedSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "_meta",
            "_errors"
        };

        private readonly object sync = new object();
        private readonly Dictionary<string, RegisteredEntry> providers =
            new Dictionary<string, RegisteredEntry>(StringComparer.OrdinalIgnoreCase);
        private bool disposed;

        public IDisposable Register(string section, Func<ConsoleCaller, object> capture, string description = "") =>
            Register(section, capture, description, canAccess: null);

        public IDisposable Register(string section, Func<ConsoleCaller, object> capture, string description, Func<ConsoleCaller, bool> canAccess)
        {
            if (string.IsNullOrWhiteSpace(section))
                throw new ArgumentException("A snapshot section name is required.", nameof(section));
            if (capture == null)
                throw new ArgumentNullException(nameof(capture));
            return Register(new DelegateSnapshotProvider(section.Trim(), description ?? string.Empty, capture), canAccess);
        }

        public IDisposable Register(IConsoleSnapshotProvider provider) => Register(provider, canAccess: null);

        public IDisposable Register(IConsoleSnapshotProvider provider, Func<ConsoleCaller, bool> canAccess)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            string section = provider.Section?.Trim();
            if (string.IsNullOrWhiteSpace(section))
                throw new ArgumentException("Snapshot provider section name must be non-empty.", nameof(provider));
            if (ReservedSections.Contains(section))
                throw new ArgumentException("Snapshot section name is reserved by the protocol: " + section, nameof(provider));
            for (int i = 0; i < section.Length; i++)
            {
                char c = section[i];
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '"' || c == '\'' || c == '\\')
                    throw new ArgumentException("Snapshot section name must not contain whitespace, quotes, or escapes.", nameof(provider));
            }

            var entry = new RegisteredEntry(section, provider.Description ?? string.Empty, provider, canAccess);
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException(nameof(ConsoleSnapshotRegistry));
                if (providers.ContainsKey(section))
                    throw new InvalidOperationException("Duplicate snapshot section: " + section);
                providers.Add(section, entry);
            }

            return new RegistrationLease(this, entry);
        }

        public string[] GetSections() => GetSections(caller: null);

        public string[] GetSections(ConsoleCaller caller)
        {
            RegisteredEntry[] snapshot;
            lock (sync)
            {
                if (disposed || providers.Count == 0) return Array.Empty<string>();
                snapshot = providers.Values.OrderBy(e => e.Section, StringComparer.OrdinalIgnoreCase).ToArray();
            }

            var visible = new List<string>(snapshot.Length);
            for (int i = 0; i < snapshot.Length; i++)
                if (CanAccess(snapshot[i], caller)) visible.Add(snapshot[i].Section);
            return visible.ToArray();
        }

        public IReadOnlyList<ConsoleCompletionItem> GetSectionCompletions() => GetSectionCompletions(caller: null);

        public IReadOnlyList<ConsoleCompletionItem> GetSectionCompletions(ConsoleCaller caller)
        {
            RegisteredEntry[] snapshot;
            lock (sync)
            {
                if (disposed || providers.Count == 0) return Array.Empty<ConsoleCompletionItem>();
                snapshot = providers.Values
                    .OrderBy(e => e.Section, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            var items = new List<ConsoleCompletionItem>(snapshot.Length);
            for (int i = 0; i < snapshot.Length; i++)
            {
                var entry = snapshot[i];
                if (!CanAccess(entry, caller)) continue;
                items.Add(new ConsoleCompletionItem(
                    "snapshot:" + entry.Section,
                    entry.Section,
                    entry.Section,
                    entry.Description));
            }
            return items;
        }

        public ConsoleSnapshotSectionResult CaptureSection(string section, ConsoleCaller caller)
        {
            if (caller == null) throw new ArgumentNullException(nameof(caller));
            if (string.IsNullOrWhiteSpace(section))
                return new ConsoleSnapshotSectionResult(ConsoleSnapshotSectionStatus.NotFound, string.Empty, null, "A snapshot section name is required.");

            string normalized = section.Trim();
            RegisteredEntry entry;
            lock (sync)
            {
                if (disposed || !providers.TryGetValue(normalized, out entry) || entry.Disposed)
                    return new ConsoleSnapshotSectionResult(ConsoleSnapshotSectionStatus.NotFound, normalized, null, "Unknown snapshot section: " + normalized);
            }

            if (!CanAccess(entry, caller))
                return new ConsoleSnapshotSectionResult(ConsoleSnapshotSectionStatus.AccessDenied, entry.Section, null, "Caller lacks permission for snapshot section: " + entry.Section);

            lock (sync)
            {
                if (disposed || entry.Disposed || !providers.TryGetValue(entry.Section, out var current) || !ReferenceEquals(current, entry))
                    return new ConsoleSnapshotSectionResult(ConsoleSnapshotSectionStatus.NotFound, entry.Section, null, "Unknown snapshot section: " + entry.Section);
            }

            try
            {
                return new ConsoleSnapshotSectionResult(ConsoleSnapshotSectionStatus.Found, entry.Section, entry.Provider.Capture(caller), string.Empty);
            }
            catch (Exception ex)
            {
                return new ConsoleSnapshotSectionResult(ConsoleSnapshotSectionStatus.Failed, entry.Section, null, ex.Message);
            }
        }

        public bool TryCaptureSection(string section, ConsoleCaller caller, out object data, out string error)
        {
            var res = CaptureSection(section, caller);
            data = res.Data;
            error = res.Error;
            return res.IsFound;
        }

        public ConsoleSnapshotBatchResult CaptureAllDetailed(ConsoleCaller caller)
        {
            if (caller == null) throw new ArgumentNullException(nameof(caller));
            RegisteredEntry[] ordered;
            lock (sync)
            {
                ordered = disposed
                    ? Array.Empty<RegisteredEntry>()
                    : providers.Values.OrderBy(e => e.Section, StringComparer.OrdinalIgnoreCase).ToArray();
            }

            var capturedSections = new List<string>(ordered.Length);
            var data = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int capturedCount = 0;

            for (int i = 0; i < ordered.Length; i++)
            {
                var entry = ordered[i];
                if (!CanAccess(entry, caller)) continue;
                lock (sync)
                {
                    if (disposed || entry.Disposed || !providers.TryGetValue(entry.Section, out var current) || !ReferenceEquals(current, entry))
                        continue;
                }

                capturedSections.Add(entry.Section);
                try
                {
                    data[entry.Section] = entry.Provider.Capture(caller);
                    capturedCount++;
                }
                catch (Exception ex)
                {
                    errors[entry.Section] = ex.Message;
                }
            }

            return new ConsoleSnapshotBatchResult(capturedSections.ToArray(), data, errors, capturedCount);
        }

        public Dictionary<string, object> CaptureAll(ConsoleCaller caller, out Dictionary<string, string> errors)
        {
            var batch = CaptureAllDetailed(caller);
            errors = batch.Errors;
            return batch.Data;
        }

        private static bool CanAccess(RegisteredEntry entry, ConsoleCaller caller)
        {
            if (entry.CanAccess == null) return true;
            if (caller == null) return false;
            try { return entry.CanAccess(caller); }
            catch (Exception) { return false; }
        }

        private void Unregister(RegisteredEntry entry)
        {
            lock (sync)
            {
                entry.Disposed = true;
                if (providers.TryGetValue(entry.Section, out var current) && ReferenceEquals(current, entry))
                    providers.Remove(entry.Section);
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                foreach (var entry in providers.Values) entry.Disposed = true;
                providers.Clear();
            }
        }

        private sealed class RegisteredEntry
        {
            public readonly string Section;
            public readonly string Description;
            public readonly IConsoleSnapshotProvider Provider;
            public readonly Func<ConsoleCaller, bool> CanAccess;
            public bool Disposed;

            public RegisteredEntry(string section, string description, IConsoleSnapshotProvider provider, Func<ConsoleCaller, bool> canAccess)
            {
                Section = section;
                Description = description;
                Provider = provider;
                CanAccess = canAccess;
            }
        }

        private sealed class DelegateSnapshotProvider : IConsoleSnapshotProvider
        {
            private readonly Func<ConsoleCaller, object> capture;
            public string Section { get; }
            public string Description { get; }

            public DelegateSnapshotProvider(string section, string description, Func<ConsoleCaller, object> capture)
            {
                Section = section;
                Description = description;
                this.capture = capture;
            }

            public object Capture(ConsoleCaller caller) => capture(caller);
        }

        private sealed class RegistrationLease : IDisposable
        {
            private ConsoleSnapshotRegistry owner;
            private readonly RegisteredEntry entry;

            public RegistrationLease(ConsoleSnapshotRegistry owner, RegisteredEntry entry)
            {
                this.owner = owner;
                this.entry = entry;
            }

            public void Dispose() => Interlocked.Exchange(ref owner, null)?.Unregister(entry);
        }
    }
}
