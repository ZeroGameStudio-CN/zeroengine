using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Console.Unity
{
    /// <summary>
    /// Self-contained headless ConsoleSession configured with Unity value converters and formatters
    /// for EditMode, PlayMode, and automated agent verification without creating scene GameObjects.
    /// </summary>
    public sealed class ConsoleTestSession : IDisposable
    {
        private readonly List<IDisposable> moduleLeases = new List<IDisposable>();
        private readonly IDisposable commonLease;
        private bool disposed;

        public ConsoleRegistry Registry { get; }
        public ConsoleSession Session { get; }
        public ConsoleCaller DefaultCaller { get; set; }

        private ConsoleTestSession(
            ConsoleRegistry registry,
            ConsoleSession session,
            IDisposable commonLease,
            ConsoleCaller defaultCaller)
        {
            Registry = registry;
            Session = session;
            this.commonLease = commonLease;
            DefaultCaller = defaultCaller ?? new ConsoleCaller(ConsoleEnvironment.Editor);
        }

        public static ConsoleTestSession Create(
            Func<ConsoleRegistry, IDisposable> registerModules = null,
            bool includeCommonCommands = true,
            IConsolePolicy policy = null,
            ConsoleCaller defaultCaller = null)
        {
            var registry = new ConsoleRegistry();
            var session = new ConsoleSession(
                registry,
                new ConsoleValues(UnityConsoleValues.TryConvert),
                policy: policy)
            {
                ResultFormatter = new UnityConsoleValueFormatter()
            };

            IDisposable common = null;
            ConsoleTestSession testSession = null;
            try
            {
                if (includeCommonCommands)
                {
                    common = ConsoleCommonCommands.Register(session);
                }

                testSession = new ConsoleTestSession(registry, session, common, defaultCaller);
                if (registerModules != null)
                {
                    testSession.Register(registerModules);
                }

                return testSession;
            }
            catch
            {
                if (testSession != null)
                {
                    testSession.Dispose();
                }
                else
                {
                    common?.Dispose();
                    session.Dispose();
                    registry.Dispose();
                }

                throw;
            }
        }

        public IDisposable Register(Func<ConsoleRegistry, IDisposable> registrar)
        {
            if (registrar == null) throw new ArgumentNullException(nameof(registrar));
            if (disposed) throw new ObjectDisposedException(nameof(ConsoleTestSession));
            var lease = registrar(Registry);
            if (lease != null) moduleLeases.Add(lease);
            return lease;
        }

        public ConsoleCommand[] GetCommands(ConsoleCaller caller = null)
            => Session.GetCommands(caller ?? DefaultCaller);

        public Task<ConsoleResult> ExecuteLineAsync(
            string line,
            ConsoleCaller caller = null,
            CancellationToken cancellation = default,
            TimeSpan? timeout = null)
            => Session.ExecuteLineAsync(line, caller ?? DefaultCaller, cancellation, timeout);

        public Task<ConsoleResult> ExecuteAsync(
            string idOrName,
            object[] arguments = null,
            ConsoleCaller caller = null,
            CancellationToken cancellation = default,
            TimeSpan? timeout = null)
            => Session.ExecuteAsync(idOrName, arguments ?? Array.Empty<object>(), caller ?? DefaultCaller, cancellation, timeout);

        public Task<ConsoleCompletions> CompleteAsync(
            string line,
            int? caret = null,
            ConsoleCaller caller = null,
            CancellationToken cancellation = default,
            int limit = 32)
        {
            string source = line ?? string.Empty;
            int position = caret ?? source.Length;
            return Session.CompleteAsync(source, position, caller ?? DefaultCaller, cancellation, limit);
        }

        public Task<ConsoleBatchResult> ExecuteBatchAsync(
            IReadOnlyList<string> lines,
            bool stopOnError = true,
            ConsoleCaller caller = null,
            CancellationToken cancellation = default,
            TimeSpan? perStepTimeout = null)
            => ConsoleBatch.ExecuteAsync(Session, lines, caller ?? DefaultCaller, stopOnError, cancellation, perStepTimeout);

        public Task<ConsoleBatchResult> ExecuteScriptAsync(
            string script,
            bool stopOnError = true,
            ConsoleCaller caller = null,
            CancellationToken cancellation = default,
            TimeSpan? perStepTimeout = null)
            => ExecuteBatchAsync(ConsoleBatch.ParseScript(script), stopOnError, caller, cancellation, perStepTimeout);

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                ConsoleLeases.Combine(moduleLeases).Dispose();
            }
            finally
            {
                moduleLeases.Clear();
                try { commonLease?.Dispose(); }
                finally
                {
                    try { Session.Dispose(); }
                    finally { Registry.Dispose(); }
                }
            }
        }
    }
}
