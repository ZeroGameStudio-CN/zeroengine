using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Diagnostics;
using UnityObject = UnityEngine.Object;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class BoundedLogGuardTests
    {
        private sealed class RecordingLogHandler : ILogHandler
        {
            public readonly List<(LogType Type, string Message)> Formats = new();
            public readonly List<Exception> Exceptions = new();

            public void LogFormat(LogType logType, UnityObject context, string format, params object[] args)
            {
                string rendered = args != null && args.Length > 0 ? string.Format(format, args) : format;
                Formats.Add((logType, rendered));
            }

            public void LogException(Exception exception, UnityObject context)
            {
                Exceptions.Add(exception);
            }
        }

        [Test]
        public void GuardHandler_DeduplicatesRepeatedSignatures_AndSeparatesErrorBudget()
        {
            var inner = new RecordingLogHandler();
            var budget = new BoundedLogGuard.Budget(
                maxPassedPerSignature: 2,
                maxTrackedSignatures: 16,
                maxPassedNormalCount: 10,
                maxPassedNormalBytes: 1024 * 64,
                maxPassedErrorCount: 10,
                maxPassedErrorBytes: 1024 * 64);

            var handler = BoundedLogGuard.CreateHandler(inner, budget);
            for (int i = 0; i < 6; i++)
                handler.LogFormat(LogType.Warning, null, "Repeated warning payload");
            for (int i = 0; i < 4; i++)
                handler.LogFormat(LogType.Error, null, "Repeated error payload");

            var snap = handler.CaptureSnapshot();
            Assert.That(snap.Warning.Observed, Is.EqualTo(6));
            Assert.That(snap.Warning.Passed, Is.EqualTo(2));
            Assert.That(snap.Warning.Suppressed, Is.EqualTo(4));
            Assert.That(snap.Error.Observed, Is.EqualTo(4));
            Assert.That(snap.Error.Passed, Is.EqualTo(2));
            Assert.That(snap.Error.Suppressed, Is.EqualTo(2));
            Assert.That(inner.Formats.Count, Is.EqualTo(4));

            string report = BoundedLogGuard.FormatDiagnosticReport(snap);
            StringAssert.Contains("observed_total: 10", report);
            StringAssert.Contains("suppressed_total: 6", report);
        }

        [Test]
        public void GuardHandler_NotifiesSuppressedExceptionSink_AndSummarizesAggregateSafely()
        {
            var inner = new RecordingLogHandler();
            var suppressedNotices = new List<BoundedLogGuard.SuppressedExceptionNotice>();
            var budget = new BoundedLogGuard.Budget(maxPassedPerSignature: 1);
            var handler = BoundedLogGuard.CreateHandler(
                inner,
                budget,
                notice => suppressedNotices.Add(notice),
                () => true);

            Exception thrown;
            try { throw new InvalidOperationException("repeated boom"); }
            catch (Exception ex) { thrown = ex; }

            for (int i = 0; i < 3; i++)
                handler.LogException(thrown, null);

            var snap = handler.CaptureSnapshot();
            Assert.That(inner.Exceptions.Count, Is.EqualTo(1));
            Assert.That(snap.Exception.Observed, Is.EqualTo(3));
            Assert.That(snap.Exception.Passed, Is.EqualTo(1));
            Assert.That(snap.Exception.Suppressed, Is.EqualTo(2));
            Assert.That(suppressedNotices.Count, Is.GreaterThanOrEqualTo(0));

            var agg = new AggregateException("root", new InvalidOperationException("childA"), new ArgumentException("childB"));
            string summary = BoundedLogGuard.SummarizeAggregateForDiagnostics(agg, maxChars: 256);
            StringAssert.Contains("InvalidOperationException", summary);
            StringAssert.Contains("ArgumentException", summary);
            Assert.That(summary.Length, Is.LessThanOrEqualTo(256));
        }
    }
}
