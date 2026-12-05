using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Tests
{
    public sealed class StatePluginExecutionTests
    {
        private static readonly StatePluginStep Step = new(1f, 0.1f, 0);

        [Test]
        public void RequiredSuccessStopsBackgroundWorkAndExitRemainsSeparate()
        {
            var trace = new List<string>();
            var required = new Plugin("required", trace) { OnAdvance = _ => StateTaskResult.Success };
            var background = new Plugin("background", trace);
            var run = new StatePluginExecution(this, 28, StateCompletionRule.RequiredTasks,
                new[] { new StatePluginDefinition("required", () => required), new StatePluginDefinition("background", () => background, required: false) });
            run.Enter(Step);
            run.Advance(Step);
            Assert.That(run.Result, Is.EqualTo(StateExecutionResult.Running));
            Assert.That(run.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Success));
            run.Advance(Step);
            Assert.That(run.HasExited, Is.False);
            run.Exit("transition");
            run.Exit("repeat");
            CollectionAssert.AreEqual(new[]
            {
                "enter:required", "enter:background", "step:required", "end:required:Completed",
                "step:background", "end:background:StateCompleted", "exit:background", "exit:required"
            }, trace);
        }

        [Test]
        public void SynchronousFailureAfterRequiredSuccessWinsBeforeConfirmation()
        {
            var trace = new List<string>();
            var task = new Plugin("task", trace) { OnAdvance = _ => StateTaskResult.Success };
            var background = new Plugin("background", trace) { OnAdvance = _ => StateTaskResult.Failure };
            var run = new StatePluginExecution(this, 29, StateCompletionRule.RequiredTasks, new[]
            {
                new StatePluginDefinition("task", () => task),
                new StatePluginDefinition("background", () => background, required: false),
            });
            run.Enter(Step);
            run.Advance(Step);

            Assert.That(run.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Failure));
            CollectionAssert.Contains(trace, "step:background");
            CollectionAssert.Contains(trace, "end:background:Failed");
        }

        [Test]
        public void FailedEntrySkipsRemainingFactoriesAndCleansPreviouslyEnteredPlugins()
        {
            var trace = new List<string>();
            var first = new Plugin("first", trace) { ThrowOnEnd = true };
            var failed = new Plugin("failed", trace) { OnEnter = _ => throw new InvalidOperationException("entry failure") };
            int notEntered = 0;
            var run = new StatePluginExecution(this, 32, StateCompletionRule.Hold,
                new[] { new StatePluginDefinition("first", () => first), new StatePluginDefinition("failed", () => failed),
                    new StatePluginDefinition("never", () => { notEntered++; return new Plugin("never", trace); }) });
            run.Enter(Step);
            Assert.That(notEntered, Is.Zero);
            Assert.That(run.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Failure));
            run.Exit("fault");
            Assert.That(run.EndReason, Is.EqualTo("failed"));
            Assert.That(run.Faults, Has.Count.EqualTo(2));
            CollectionAssert.AreEqual(new[] {"enter:first", "enter:failed", "end:failed:Failed", "end:first:StateFailed", "exit:failed", "exit:first"}, trace);
        }

        [Test]
        public void ValidCancellationWinsOverUnconfirmedCompletionAndIgnoresLateSignals()
        {
            var trace = new List<string>();
            var plugin = new Plugin("action", trace);
            var run = new StatePluginExecution(this, 9, StateCompletionRule.Signal,
                new[] { new StatePluginDefinition("action", () => plugin) });
            run.Enter(Step);
            Assert.That(run.SignalCompletion(8, "previous"), Is.False);
            Assert.That(run.SignalCompletion(9, "animation-ended"), Is.True);
            Assert.That(run.Cancel(9, "lost-authority"), Is.True);
            Assert.That(run.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Cancelled));
            Assert.That(run.EndReason, Is.EqualTo("lost-authority"));
            Assert.That(run.SignalCompletion(9, "late"), Is.False);
            Assert.That(run.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Cancelled));
            run.Exit("retired");
            CollectionAssert.AreEqual(new[] {"enter:action", "end:action:StateCancelled", "exit:action"}, trace);
        }

        [Test]
        public void OptionalFailureReleasesThatPluginAndAConfirmedResultIsFinal()
        {
            var trace = new List<string>();
            var optional = new Plugin("optional", trace) { OnEnter = _ => StateTaskResult.Failure };
            var required = new Plugin("required", trace) { OnAdvance = _ => StateTaskResult.Success };
            var run = new StatePluginExecution(this, 14, StateCompletionRule.RequiredTasks,
                new[] { new StatePluginDefinition("optional", () => optional, required: false, allowsDegrade: true),
                    new StatePluginDefinition("required", () => required) });
            run.Enter(Step);
            Assert.That(run.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Running));
            run.Advance(Step);
            Assert.That(run.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Success));
            Assert.That(run.Cancel(14, "later"), Is.False);
            run.Exit("next state");
            CollectionAssert.AreEqual(new[]
            {
                "enter:optional", "end:optional:Degraded", "enter:required", "step:required", "end:required:Completed",
                "exit:required", "exit:optional"
            }, trace);
        }

        [Test]
        public void ConfigRejectsConflictingExclusiveChannelsAndEmptyRequiredTasks()
        {
            var next = new List<string>();
            var a = new StatePluginDefinition("a", () => new Plugin("a", next), exclusiveChannels: new[] { "movement" });
            var b = new StatePluginDefinition("b", () => new Plugin("b", next), exclusiveChannels: new[] { "movement" });
            Assert.Throws<ArgumentException>(() => new StatePluginExecution(this, 1, StateCompletionRule.Hold, new[] { a, b }));
            Assert.Throws<ArgumentException>(() => new StatePluginExecution(this, 2, StateCompletionRule.RequiredTasks, Array.Empty<StatePluginDefinition>()));
            Assert.Throws<ArgumentException>(() => new StatePluginDefinition("invalid", () => new Plugin("invalid", next), allowsDegrade: true));
        }

        private sealed class Plugin : IStatePlugin
        {
            private readonly string _name;
            private readonly List<string> _trace;
            public Func<StatePluginExecution, StateTaskResult> OnEnter;
            public Func<StatePluginExecution, StateTaskResult> OnAdvance;
            public bool ThrowOnEnd;

            public Plugin(string name, List<string> trace) { _name = name; _trace = trace; }

            public StateTaskResult Enter(StatePluginExecution execution, in StatePluginStep step)
            {
                _trace.Add("enter:" + _name);
                return OnEnter?.Invoke(execution) ?? StateTaskResult.Running;
            }

            public StateTaskResult Advance(StatePluginExecution execution, in StatePluginStep step)
            {
                _trace.Add("step:" + _name);
                return OnAdvance?.Invoke(execution) ?? StateTaskResult.Running;
            }

            public void EndTask(StatePluginExecution execution, StateTaskEndReason reason)
            {
                _trace.Add($"end:{_name}:{reason}");
                if (ThrowOnEnd) throw new InvalidOperationException("cleanup failure");
            }

            public void Exit(StatePluginExecution execution) => _trace.Add("exit:" + _name);
        }
    }
}
