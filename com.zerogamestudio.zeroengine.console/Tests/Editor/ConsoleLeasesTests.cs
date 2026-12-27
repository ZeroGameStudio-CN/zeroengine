using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.Console.Tests
{
    public sealed class ConsoleLeasesTests
    {
        [Test]
        public void Combine_DisposesInReverseOrderOnceAndAggregatesFailures()
        {
            var order = new List<string>();
            var first = new RecordingLease(() => order.Add("first"));
            var failing = new RecordingLease(() =>
            {
                order.Add("failing");
                throw new InvalidOperationException("boom");
            });
            var last = new RecordingLease(() => order.Add("last"));

            var combined = ConsoleLeases.Combine(null, first, failing, last);
            Assert.Throws<InvalidOperationException>(() => combined.Dispose());
            Assert.That(order, Is.EqualTo(new[] { "last", "failing", "first" }));

            // Subsequent disposes are idempotent no-ops.
            Assert.DoesNotThrow(() => combined.Dispose());
            Assert.That(order, Has.Count.EqualTo(3));
        }

        [Test]
        public void Combine_EmptyOrNull_ReturnsSafeNoOpHandle()
        {
            Assert.DoesNotThrow(() => ConsoleLeases.Combine((IDisposable[])null).Dispose());
            Assert.DoesNotThrow(() => ConsoleLeases.Combine().Dispose());
            Assert.DoesNotThrow(() => ConsoleLeases.Combine(null, null).Dispose());
        }

        private sealed class RecordingLease : IDisposable
        {
            private readonly Action onDispose;
            public RecordingLease(Action onDispose) => this.onDispose = onDispose;
            public void Dispose() => onDispose();
        }
    }
}
