using System;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Console.Tests
{
    public sealed class ConsoleBatchTests
    {
        [Test]
        public void ParseScript_IgnoresBlankLinesAndComments()
        {
            var lines = ConsoleBatch.ParseScript("  // setup\r\n  cmd-a 1 \n\n// comment\ncmd-b \"hello\"\r\n");
            Assert.That(lines, Is.EqualTo(new[] { "cmd-a 1", "cmd-b \"hello\"" }));
        }

        [Test]
        public async Task ExecuteAsync_StopsOnFirstErrorByDefaultAndCapturesOutputs()
        {
            var registry = new ConsoleRegistry();
            var session = new ConsoleSession(registry, outputCapacity: 4);
            var caller = new ConsoleCaller(ConsoleEnvironment.Editor);

            using var lease = registry.Register("test", new[]
            {
                new ConsoleBinding(
                    new ConsoleCommand("test.say", "say", "test", "Emit message.",
                        new[] { new ConsoleParameter("text", typeof(string), "Text") }),
                    (inv, args, _) =>
                    {
                        var text = args.Get<string>(0);
                        inv.Write("said:" + text);
                        return Task.FromResult(ConsoleResult.Success("ok:" + text, text));
                    }),
                new ConsoleBinding(
                    new ConsoleCommand("test.fail", "fail", "test", "Always fails."),
                    (_, _, _) => Task.FromResult(ConsoleResult.Failure("boom", "failed step")))
            });

            var result = await ConsoleBatch.ExecuteAsync(
                session,
                new[] { "say one", "fail", "say two" },
                caller,
                stopOnError: true);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.ExecutedCount, Is.EqualTo(2));
            Assert.That(result.TotalCount, Is.EqualTo(3));
            Assert.That(result.Steps[0].Result.IsSuccess, Is.True);
            Assert.That(result.Steps[0].Outputs.Count, Is.EqualTo(2));
            Assert.That(result.Steps[0].Outputs[0].Message, Is.EqualTo("said:one"));
            Assert.That(result.Steps[0].Outputs[1].Message, Is.EqualTo("ok:one"));
            Assert.That(result.Steps[1].Result.IsSuccess, Is.False);
            Assert.That(result.Steps[1].Result.Code, Is.EqualTo("boom"));
        }

        [Test]
        public async Task ExecuteAsync_ContinueOnErrorAndSaturatedRingBufferDelta()
        {
            var registry = new ConsoleRegistry();
            var session = new ConsoleSession(registry, outputCapacity: 3);
            var caller = new ConsoleCaller(ConsoleEnvironment.Editor);

            using var lease = registry.Register("test", new[]
            {
                new ConsoleBinding(
                    new ConsoleCommand("test.log", "log", "test", "Write one line.",
                        new[] { new ConsoleParameter("text", typeof(string), "Text") }),
                    (inv, args, _) =>
                    {
                        inv.Write(args.Get<string>(0));
                        return Task.FromResult(ConsoleResult.Success());
                    })
            });

            // Saturate ring buffer before batch runs.
            await session.ExecuteLineAsync("log pre1", caller);
            await session.ExecuteLineAsync("log pre2", caller);
            await session.ExecuteLineAsync("log pre3", caller);

            var result = await ConsoleBatch.ExecuteAsync(
                session,
                new[] { "log step1", "unknown-cmd", "log step3" },
                caller,
                stopOnError: false);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.ExecutedCount, Is.EqualTo(3));
            Assert.That(result.Steps[0].Outputs.Count, Is.EqualTo(1));
            Assert.That(result.Steps[0].Outputs[0].Message, Is.EqualTo("step1"));
            Assert.That(result.Steps[1].Result.IsSuccess, Is.False);
            Assert.That(result.Steps[2].Result.IsSuccess, Is.True);
            Assert.That(result.Steps[2].Outputs.Count, Is.EqualTo(1));
            Assert.That(result.Steps[2].Outputs[0].Message, Is.EqualTo("step3"));
        }

        [Test]
        public void ConsoleCompletions_Empty_ClampsCaretAndHasNoItems()
        {
            var empty = ConsoleCompletions.Empty("abc", 99);
            Assert.That(empty.Start, Is.EqualTo(3));
            Assert.That(empty.Length, Is.EqualTo(0));
            Assert.That(empty.Items, Is.Empty);
        }

        [Test]
        public async Task ExecuteAsync_AllowsLegacyUnconfirmedAndStartedByDefault_AndEnforcesStrictSuccessWhenRequested()
        {
            var registry = new ConsoleRegistry();
            var session = new ConsoleSession(registry);
            var caller = new ConsoleCaller(ConsoleEnvironment.Editor);

            using var lease = registry.Register("legacy", new[]
            {
                new ConsoleBinding(
                    new ConsoleCommand("legacy.unconfirmed", "legacy-u", "legacy", "Legacy unconfirmed."),
                    (_, _, _) => Task.FromResult(ConsoleResult.Unconfirmed(data: "u-ok"))),
                new ConsoleBinding(
                    new ConsoleCommand("legacy.started", "legacy-s", "legacy", "Legacy started."),
                    (_, _, _) => Task.FromResult(ConsoleResult.Started("started-ok"))),
                new ConsoleBinding(
                    new ConsoleCommand("legacy.ok", "legacy-ok", "legacy", "Confirmed success."),
                    (_, _, _) => Task.FromResult(ConsoleResult.Success("confirmed", "done")))
            });

            var defaultBatch = await ConsoleBatch.ExecuteAsync(
                session,
                new[] { "legacy-u", "legacy-s", "legacy-ok" },
                caller,
                stopOnError: true);

            Assert.That(defaultBatch.Succeeded, Is.True);
            Assert.That(defaultBatch.ExecutedCount, Is.EqualTo(3));
            Assert.That(defaultBatch.Steps[0].Result.Status, Is.EqualTo(ConsoleResultStatus.Unconfirmed));
            Assert.That(defaultBatch.Steps[0].Result.IsFailure, Is.False);
            Assert.That(defaultBatch.Steps[1].Result.Status, Is.EqualTo(ConsoleResultStatus.Started));
            Assert.That(defaultBatch.Steps[2].Result.IsSuccess, Is.True);

            var strictBatch = await ConsoleBatch.ExecuteAsync(
                session,
                new[] { "legacy-u", "legacy-ok" },
                caller,
                stopOnError: true,
                strictSuccess: true);

            Assert.That(strictBatch.Succeeded, Is.False);
            Assert.That(strictBatch.ExecutedCount, Is.EqualTo(1));
        }
    }
}
