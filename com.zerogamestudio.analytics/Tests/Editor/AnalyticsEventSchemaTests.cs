using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZGS.Analytics.Tests.Editor
{
    public sealed class AnalyticsEventSchemaTests
    {
        [Test]
        public void InRun_RequiresIdentityAndPreservesTheOpeningAcrossUpgrade()
        {
            var schema = new AnalyticsEventSchema("action_result", 2, true,
                AnalyticsField.AttemptId("attempt_id"), AnalyticsField.Category("result", "won", "lost"));
            var data = new Dictionary<string, object> { ["attempt_id"] = "a.2", ["result"] = "won" };
            Assert.That(schema.TryPrepare(data, null, out _), Is.False);
            Assert.That(schema.TryPrepare(data, default(AnalyticsRunContext), out _), Is.False);
            Assert.That(schema.TryPrepare(data, new AnalyticsRunContext("r", "v1"), out var payload));
            Assert.That(payload["run_start_version"], Is.EqualTo("v1"));
            Assert.That(payload["run_id"], Is.EqualTo("r"));
            Assert.That(payload["schema_version"], Is.EqualTo(2));
            Assert.That(data.Count, Is.EqualTo(2));
            Assert.That(schema.TryPrepare(data, new AnalyticsRunContext("r", null), out var legacy));
            Assert.That(legacy.ContainsKey("run_start_version"), Is.False);
            data["result"] = "raw text";
            Assert.That(schema.TryPrepare(data, new AnalyticsRunContext("r", "v1"), out var rejected), Is.False);
            Assert.That(rejected, Is.Null);
        }

        [Test]
        public void BeforeRun_RejectsContextAndUnexpectedFields()
        {
            var schema = new AnalyticsEventSchema("screen_open", 1, false, AnalyticsField.Flag("first"));
            var data = new Dictionary<string, object> { ["first"] = true };
            Assert.That(schema.TryPrepare(data, null, out var start));
            Assert.That(start.ContainsKey("run_id"), Is.False);
            Assert.That(schema.TryPrepare(data, new AnalyticsRunContext("r", null), out _), Is.False);
            data["comment"] = "not declared";
            Assert.That(schema.TryPrepare(data, null, out _), Is.False);
            Assert.That(schema.TryLog(data, new AnalyticsEventOptions("e.1", 123)), Is.False);
        }

        [Test]
        public void ScalarTypesAndNamesFailClosed()
        {
            Assert.Throws<ArgumentException>(() => AnalyticsField.AttemptId("user_id"));
            Assert.Throws<ArgumentException>(() => AnalyticsField.Number("duration", ""));
            Assert.Throws<ArgumentException>(() => AnalyticsField.Category("step", "start", "start"));
            var field = AnalyticsField.Number("latency", "ms");
            Assert.Throws<ArgumentException>(() => new AnalyticsEventSchema("test", 1, false, field, field));
            var schema = new AnalyticsEventSchema("test", 1, false, field);
            foreach (var bad in new object[] { "12", double.NaN, float.NegativeInfinity, null, new[] { 2 } })
                Assert.That(schema.TryPrepare(new Dictionary<string, object> { ["latency"] = bad }, null, out _), Is.False);
            Assert.That(schema.TryPrepare(new Dictionary<string, object> { ["latency"] = 0 }, null, out _));
        }
    }
}
