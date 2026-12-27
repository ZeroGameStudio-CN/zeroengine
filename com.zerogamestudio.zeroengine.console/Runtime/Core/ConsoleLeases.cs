using System;
using System.Collections.Generic;

namespace ZeroEngine.Console
{
    /// <summary>Combines multiple console module or converter leases into one idempotent disposable handle.</summary>
    public static class ConsoleLeases
    {
        public static IDisposable Combine(params IDisposable[] leases)
            => Combine((IEnumerable<IDisposable>)leases);

        public static IDisposable Combine(IEnumerable<IDisposable> leases)
        {
            if (leases == null) return EmptyLease.Instance;
            var items = new List<IDisposable>();
            foreach (var lease in leases)
            {
                if (lease != null) items.Add(lease);
            }

            if (items.Count == 0) return EmptyLease.Instance;
            if (items.Count == 1) return new SingleIdempotentLease(items[0]);
            return new CompositeLease(items.ToArray());
        }

        private sealed class EmptyLease : IDisposable
        {
            public static readonly EmptyLease Instance = new EmptyLease();
            public void Dispose() { }
        }

        private sealed class SingleIdempotentLease : IDisposable
        {
            private IDisposable inner;
            public SingleIdempotentLease(IDisposable inner) => this.inner = inner;
            public void Dispose()
            {
                var target = System.Threading.Interlocked.Exchange(ref inner, null);
                target?.Dispose();
            }
        }

        private sealed class CompositeLease : IDisposable
        {
            private IDisposable[] items;
            public CompositeLease(IDisposable[] items) => this.items = items;

            public void Dispose()
            {
                var snapshot = System.Threading.Interlocked.Exchange(ref items, null);
                if (snapshot == null) return;

                List<Exception> errors = null;
                for (int i = snapshot.Length - 1; i >= 0; i--)
                {
                    try { snapshot[i]?.Dispose(); }
                    catch (Exception exception) { (errors ??= new List<Exception>()).Add(exception); }
                }

                if (errors != null)
                {
                    if (errors.Count == 1) throw errors[0];
                    throw new AggregateException("One or more console leases failed to dispose.", errors);
                }
            }
        }
    }
}
