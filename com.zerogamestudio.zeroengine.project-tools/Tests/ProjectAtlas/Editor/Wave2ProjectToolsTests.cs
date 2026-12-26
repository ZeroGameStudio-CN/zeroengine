using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.ProjectAtlas.Editor;

namespace ZeroEngine.ProjectAtlas.Tests.Editor
{
    [TestFixture]
    public sealed class Wave2ProjectToolsTests
    {
        private sealed class ThrowingRule : IBuildGuardRule
        {
            public string RuleId => "test.throwing";
            public void Evaluate(List<BuildGuardIssue> issues) => throw new InvalidOperationException("boom");
        }

        [Test]
        public void SnapshotCaptureBatchPlanner_ClassifiesNewStaleUpToDateAndOrphanDeterministically()
        {
            var desired = new Dictionary<string, string>
            {
                ["room.same"] = "hash-1",
                ["room.stale"] = "hash-2b",
                ["room.new"] = "hash-3",
                ["room.missing_file"] = "hash-4",
            };
            var manifest = new Dictionary<string, string>
            {
                ["room.same"] = "hash-1",
                ["room.stale"] = "hash-2a",
                ["room.missing_file"] = "hash-4",
                ["room.orphan"] = "hash-old",
            };

            var plan = SnapshotCaptureBatchPlanner.BuildPlan(
                desired,
                manifest,
                outputArtifactExists: k => k != "room.missing_file");

            Assert.AreEqual(5, plan.Count);
            Assert.AreEqual(SnapshotCaptureDecision.CaptureNew, plan.Find(x => x.Key == "room.missing_file").Decision);
            Assert.AreEqual(SnapshotCaptureDecision.CaptureNew, plan.Find(x => x.Key == "room.new").Decision);
            Assert.AreEqual(SnapshotCaptureDecision.SkipUpToDate, plan.Find(x => x.Key == "room.same").Decision);
            Assert.AreEqual(SnapshotCaptureDecision.CaptureStale, plan.Find(x => x.Key == "room.stale").Decision);
            Assert.AreEqual(SnapshotCaptureDecision.PruneOrphan, plan.Find(x => x.Key == "room.orphan").Decision);
        }

        [Test]
        public void BuildGuardRunner_CapturesUnhandledExceptionAsBlockerFailClosed()
        {
            var report = BuildGuardRunner.Run(new IBuildGuardRule[] { new ThrowingRule() });
            Assert.IsFalse(report.Passed);
            Assert.AreEqual(1, report.BlockerCount);
            StringAssert.Contains("boom", report.Issues[0].Message);
        }
    }
}
