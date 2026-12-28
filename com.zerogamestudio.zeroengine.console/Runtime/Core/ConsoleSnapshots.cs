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

    /// <summary>
    /// Thread-safe registry of named read-only state snapshot providers attached to a <see cref="ConsoleSession"/>.
    /// </summary>
    public sealed class ConsoleSnapshotRegistry : IDisposable
    {
        private readonly object sync = new object();
        private readonly Dictionary<string, IConsoleSnapshotProvider> providers =
            new Dictionary<string, IConsoleSnapshotProvider>(StringComparer.OrdinalIgnoreCase);
        private bool disposed;

        public IDisposable Register(string section, Func<ConsoleCaller, object> capture, string description = "")
        {
            if (string.IsNullOrWhiteSpace(section))
                throw new ArgumentException("A snapshot section name is required.", nameof(section));
            if (capture == null)
                throw new ArgumentNullException(nameof(capture));
            return Register(new DelegateSnapshotProvider(section.Trim(), description ?? string.Empty, capture));
        }

        public IDisposable Register(IConsoleSnapshotProvider provider)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            string section = provider.Section?.Trim();
            if (string.IsNullOrWhiteSpace(section))
                throw new ArgumentException("Snapshot provider section name must be non-empty.", nameof(provider));
            for (int i = 0; i < section.Length; i++)
            {
                char c = section[i];
                if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '"' || c == '\'' || c == '\\')
                    throw new ArgumentException("Snapshot section name must not contain whitespace, quotes, or escapes.", nameof(provider));
            }

            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException(nameof(ConsoleSnapshotRegistry));
                if (providers.ContainsKey(section))
                    throw new InvalidOperationException("Duplicate snapshot section: " + section);
                providers.Add(section, provider);
            }

            return new RegistrationLease(this, section, provider);
        }

        public string[] GetSections()
        {
            lock (sync)
            {
                if (disposed || providers.Count == 0) return Array.Empty<string>();
                return providers.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        public IReadOnlyList<ConsoleCompletionItem> GetSectionCompletions()
        {
            IConsoleSnapshotProvider[] snapshot;
            lock (sync)
            {
                if (disposed || providers.Count == 0) return Array.Empty<ConsoleCompletionItem>();
                snapshot = providers.Values
                    .OrderBy(p => p.Section, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            var items = new ConsoleCompletionItem[snapshot.Length];
            for (int i = 0; i < snapshot.Length; i++)
            {
                items[i] = new ConsoleCompletionItem(
                    "snapshot:" + snapshot[i].Section,
                    snapshot[i].Section,
                    snapshot[i].Section,
                    snapshot[i].Description);
            }
            return items;
        }

        public bool TryCaptureSection(string section, ConsoleCaller caller, out object data, out string error)
        {
            if (caller == null) throw new ArgumentNullException(nameof(caller));
            data = null;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(section))
            {
                error = "A snapshot section name is required.";
                return false;
            }

            IConsoleSnapshotProvider provider;
            lock (sync)
            {
                if (disposed || !providers.TryGetValue(section.Trim(), out provider))
                {
                    error = "Unknown snapshot section: " + section;
                    return false;
                }
            }

            try
            {
                data = provider.Capture(caller);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public Dictionary<string, object> CaptureAll(ConsoleCaller caller, out Dictionary<string, string> errors)
        {
            if (caller == null) throw new ArgumentNullException(nameof(caller));
            IConsoleSnapshotProvider[] ordered;
            lock (sync)
            {
                ordered = disposed
                    ? Array.Empty<IConsoleSnapshotProvider>()
                    : providers.Values.OrderBy(p => p.Section, StringComparer.OrdinalIgnoreCase).ToArray();
            }

            var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ordered.Length; i++)
            {
                var provider = ordered[i];
                try
                {
                    result[provider.Section] = provider.Capture(caller);
                }
                catch (Exception ex)
                {
                    errors[provider.Section] = ex.Message;
                    result[provider.Section] = null;
                }
            }
            return result;
        }

        private void Unregister(string section, IConsoleSnapshotProvider provider)
        {
            lock (sync)
            {
                if (providers.TryGetValue(section, out var current) && ReferenceEquals(current, provider))
                    providers.Remove(section);
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                providers.Clear();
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
            private readonly string section;
            private readonly IConsoleSnapshotProvider provider;

            public RegistrationLease(ConsoleSnapshotRegistry owner, string section, IConsoleSnapshotProvider provider)
            {
                this.owner = owner;
                this.section = section;
                this.provider = provider;
            }

            public void Dispose() => Interlocked.Exchange(ref owner, null)?.Unregister(section, provider);
        }
    }
}
