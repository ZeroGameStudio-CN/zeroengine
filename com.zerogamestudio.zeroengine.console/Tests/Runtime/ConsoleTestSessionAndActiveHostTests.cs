using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ZeroEngine.Console.Unity;
using Object = UnityEngine.Object;

namespace ZeroEngine.Console.Tests.Runtime
{
    public sealed class ConsoleTestSessionAndActiveHostTests
    {
        [Test]
        public async Task ConsoleTestSession_ExecutesUnityValuesCompletionAndDisposesModules()
        {
            bool disposed = false;
            using (var test = ConsoleTestSession.Create(registry =>
            {
                var module = registry.Register("demo", new[]
                {
                    new ConsoleBinding(
                        new ConsoleCommand(
                            "demo.move",
                            "demo-move",
                            "demo",
                            "Move to a Vector3 position.",
                            new[]
                            {
                                new ConsoleParameter("position", typeof(Vector3), "Target coordinates."),
                                new ConsoleParameter("snap", typeof(bool), "Snap to ground.", optional: true, defaultValue: true)
                            }),
                        (_, args, _) => Task.FromResult(ConsoleResult.Success(
                            "moved",
                            data: new object[] { args.Get<Vector3>(0), args.Get<bool>(1) })))
                });
                return ConsoleLeases.Combine(module, new ActionLease(() => disposed = true));
            }))
            {
                var commands = test.GetCommands();
                Assert.That(commands.Select(c => c.Name), Does.Contain("ze-help"));
                Assert.That(commands.Select(c => c.Name), Does.Contain("demo-move"));

                var completions = await test.CompleteAsync("demo-");
                Assert.That(completions.Items.Select(i => i.Value), Does.Contain("demo-move"));

                var textResult = await test.ExecuteLineAsync("demo-move (1.5,2,-3.25) false");
                Assert.That(textResult.IsSuccess, Is.True, textResult.Message);
                var textData = (object[])textResult.Data;
                Assert.That((Vector3)textData[0], Is.EqualTo(new Vector3(1.5f, 2f, -3.25f)));
                Assert.That((bool)textData[1], Is.False);

                var typedResult = await test.ExecuteAsync("demo-move", new object[] { new Vector3(4f, 5f, 6f), true });
                Assert.That(typedResult.IsSuccess, Is.True, typedResult.Message);
                var typedData = (object[])typedResult.Data;
                Assert.That((Vector3)typedData[0], Is.EqualTo(new Vector3(4f, 5f, 6f)));
                Assert.That((bool)typedData[1], Is.True);

                var denied = await test.ExecuteLineAsync("demo-move (0,0,0)", new ConsoleCaller(ConsoleEnvironment.Player));
                Assert.That(denied.IsSuccess, Is.False);
                Assert.That(denied.Code, Is.EqualTo("environment-denied"));
            }

            Assert.That(disposed, Is.True);
        }

        [UnityTest]
        public IEnumerator ActiveHost_TracksEnabledHostsPrefersInitializedAndClearsOnDisable()
        {
            GameObject firstRoot = null;
            GameObject secondRoot = null;
            try
            {
                firstRoot = new GameObject("ActiveHostFirst");
                firstRoot.SetActive(false);
                var first = firstRoot.AddComponent<ConsoleHost>();
                first.StartupMode = ConsoleStartupMode.OnDemand;
                firstRoot.SetActive(true);

                Assert.That(ConsoleHost.Active, Is.SameAs(first));
                Assert.That(ConsoleHost.GetActiveHosts(), Has.Member(first));

                secondRoot = new GameObject("ActiveHostSecond");
                secondRoot.SetActive(false);
                var second = secondRoot.AddComponent<ConsoleHost>();
                second.StartupMode = ConsoleStartupMode.OnDemand;
                secondRoot.SetActive(true);

                // Latest enabled active host wins when both are dormant.
                Assert.That(ConsoleHost.Active, Is.SameAs(second));

                // Initializing the first host makes it preferred over dormant hosts.
                first.Initialize();
                Assert.That(ConsoleHost.Active, Is.SameAs(first));

                firstRoot.SetActive(false);
                Assert.That(ConsoleHost.Active, Is.SameAs(second));

                secondRoot.SetActive(false);
                Assert.That(ConsoleHost.GetActiveHosts(), Has.No.Member(first));
                Assert.That(ConsoleHost.GetActiveHosts(), Has.No.Member(second));
                yield return null;
            }
            finally
            {
                if (firstRoot) Object.DestroyImmediate(firstRoot);
                if (secondRoot) Object.DestroyImmediate(secondRoot);
            }
        }

        private sealed class ActionLease : IDisposable
        {
            private readonly Action action;
            public ActionLease(Action action) => this.action = action;
            public void Dispose() => action();
        }
    }
}
