using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.Tests.Runtime
{
    public sealed class ConsoleHostBatchAndProjectionTests
    {
        private sealed class CyclicNode
        {
            public string Name;
            public CyclicNode Next;
        }

        [Test]
        public void DataProjection_SerializesUnityTypesAndBreaksCycles()
        {
            var vecMap = ConsoleDataProjection.ToSerializable(new Vector3(1f, 2f, 3f)) as Dictionary<string, object>;
            Assert.That(vecMap, Is.Not.Null);
            Assert.That(vecMap["x"], Is.EqualTo(1f));
            Assert.That(vecMap["y"], Is.EqualTo(2f));
            Assert.That(vecMap["z"], Is.EqualTo(3f));

            var colorMap = ConsoleDataProjection.ToSerializable(new Color(0.25f, 0.5f, 0.75f, 1f)) as Dictionary<string, object>;
            Assert.That(colorMap, Is.Not.Null);
            Assert.That(colorMap["r"], Is.EqualTo(0.25f));

            var node = new CyclicNode { Name = "root" };
            node.Next = node;
            var cyclicMap = ConsoleDataProjection.ToSerializable(node) as Dictionary<string, object>;
            Assert.That(cyclicMap, Is.Not.Null);
            Assert.That(cyclicMap["Name"], Is.EqualTo("root"));
            Assert.That(cyclicMap["Next"], Is.EqualTo("<cycle:CyclicNode>"));
        }

        [Test]
        public async Task ConsoleTestSession_ExecuteScriptAsync_RunsMultiLineSequence()
        {
            using var session = ConsoleTestSession.Create(registerModules: registry =>
                registry.Register("test", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("test.vec", "vec", "test", "Echo Vector3.",
                            new[] { new ConsoleParameter("pos", typeof(Vector3), "Position") }),
                        (_, args, _) => Task.FromResult(ConsoleResult.Success("moved", args.Get<Vector3>(0))))
                }));

            var batch = await session.ExecuteScriptAsync("// comment\nvec (1,2,3)\nvec (4,5,6)");
            Assert.That(batch.Succeeded, Is.True);
            Assert.That(batch.ExecutedCount, Is.EqualTo(2));
            Assert.That(batch.Steps[1].Result.Data, Is.EqualTo(new Vector3(4f, 5f, 6f)));
        }

        [UnityTest]
        public IEnumerator ConsoleHost_CompleteAsyncAndExecuteBatchAsync_WorkOnActiveHost()
        {
            var hostObject = new GameObject("ConsoleHostBatchTest");
            try
            {
                var host = hostObject.AddComponent<ConsoleHost>();
                host.StartupMode = ConsoleStartupMode.OnDemand;
                yield return null;

                host.Initialize();
                using var moduleLease = host.Registry.Register("demo", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("demo.goto", "demo-goto", "demo", "Goto anchor.",
                            new[] { new ConsoleParameter("anchor", typeof(string), "Anchor ID") }),
                        (_, args, _) => Task.FromResult(ConsoleResult.Success("at:" + args.Get<string>(0), args.Get<string>(0))),
                        (ctx, _) => Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(new[]
                        {
                            new ConsoleCompletionItem("a1", "anchor_alpha"),
                            new ConsoleCompletionItem("a2", "anchor_beta")
                        }))
                });

                var completeTask = host.CompleteAsync("demo-goto ", null);
                while (!completeTask.IsCompleted) yield return null;
                var completions = completeTask.GetAwaiter().GetResult();
                Assert.That(completions.Items.Select(i => i.Value), Has.Member("anchor_alpha"));
                Assert.That(completions.Items.Select(i => i.Value), Has.Member("anchor_beta"));

                var batchTask = host.ExecuteBatchAsync(new[] { "demo-goto anchor_alpha", "demo-goto anchor_beta" });
                while (!batchTask.IsCompleted) yield return null;
                var batch = batchTask.GetAwaiter().GetResult();
                Assert.That(batch.Succeeded, Is.True);
                Assert.That(batch.ExecutedCount, Is.EqualTo(2));
                Assert.That(batch.Steps[0].Result.Data, Is.EqualTo("anchor_alpha"));
                Assert.That(batch.Steps[1].Result.Data, Is.EqualTo("anchor_beta"));

                using var legacyLease = host.Registry.Register("legacy", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand("legacy.step", "legacy-step", "legacy", "Legacy unconfirmed step."),
                        (_, _, _) => Task.FromResult(ConsoleResult.Unconfirmed(data: "legacy-ok")))
                });
                var mixedTask = host.ExecuteBatchAsync(new[] { "legacy-step", "demo-goto anchor_alpha" });
                while (!mixedTask.IsCompleted) yield return null;
                var mixed = mixedTask.GetAwaiter().GetResult();
                Assert.That(mixed.Succeeded, Is.True);
                Assert.That(mixed.ExecutedCount, Is.EqualTo(2));
                Assert.That(mixed.Steps[0].Result.Status, Is.EqualTo(ConsoleResultStatus.Unconfirmed));
                Assert.That(mixed.Steps[1].Result.Data, Is.EqualTo("anchor_alpha"));
            }
            finally
            {
                UnityEngine.Object.Destroy(hostObject);
            }
        }

        [Test]
        public void FormatUnityLogMessage_IncludesTopUserFrameForErrorsAndExceptions()
        {
            string trace = "UnityEngine.Debug:LogError (object)\nPOB.Combat.WeaponController:Fire () (at Assets/Weapon.cs:42)\nPOB.GameLoop:Tick ()";
            string formattedError = ConsoleHost.FormatUnityLogMessage("NullRef", trace, LogType.Error);
            Assert.That(formattedError, Is.EqualTo("NullRef\n  at POB.Combat.WeaponController:Fire () (at Assets/Weapon.cs:42)"));

            string formattedInfo = ConsoleHost.FormatUnityLogMessage("Hello", trace, LogType.Log);
            Assert.That(formattedInfo, Is.EqualTo("Hello"));
        }
    }
}
