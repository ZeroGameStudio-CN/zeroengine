using System;
using NUnit.Framework;
using ZeroEngine.FSM;

namespace ZeroEngine.AI.Tests
{
    public sealed class StateExecutionReplayTests
    {
        [Test]
        public void RestorationKeepsProgressWithoutReplayingEnterOrConfirmingTheOutcomeTwice()
        {
            var record = new Counters();
            var run = new StatePluginExecution(this, 31, StateCompletionRule.RequiredTasks,
                new[] { new StatePluginDefinition("windup", () => new Windup(record)) });
            var ledger = new StateTerminalLedger(8);
            ledger.BeginActivation(6);
            Assert.That(ledger.RegisterEntry(6, run.ExecutionId), Is.True);
            run.Enter(new StatePluginStep(10f, 0f, 0));
            run.Advance(new StatePluginStep(10.25f, 0.25f, 0));
            var saved = run.CaptureSnapshot();
            run.Advance(new StatePluginStep(10.55f, 0.30f, 0));
            Assert.That(ledger.TryConfirm(6, run.ExecutionId, run.ConfirmTerminal()), Is.True);

            var replay = StatePluginExecution.RestoreSnapshot(saved);
            Assert.That(replay.Owner, Is.SameAs(run.Owner));
            Assert.That(replay.ExecutionId, Is.EqualTo(run.ExecutionId));
            Assert.That(replay.Result, Is.EqualTo(StateExecutionResult.Running));
            replay.Advance(new StatePluginStep(10.55f, 0.30f, 0, isReplay: true));
            Assert.That(replay.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Success));
            Assert.That(ledger.TryConfirm(6, replay.ExecutionId, replay.Result), Is.False);
            Assert.That(record.Entered, Is.EqualTo(1));
            Assert.That(record.Restored, Is.EqualTo(1));
            Assert.That(record.Effects, Is.EqualTo(1));
        }

        [Test]
        public void CancellationWithTheSameReceiptCannotRewriteAConfirmedOutcome()
        {
            var ledger = new StateTerminalLedger(2);
            ledger.BeginActivation(4);
            Assert.That(ledger.RegisterEntry(4, 9), Is.True);
            Assert.That(ledger.RegisterEntry(4, 10), Is.True);
            Assert.That(ledger.TryConfirm(4, 10, StateExecutionResult.Failure), Is.True);
            Assert.That(ledger.TryConfirm(4, 9, StateExecutionResult.Success), Is.True);
            Assert.That(ledger.TryConfirm(4, 9, StateExecutionResult.Cancelled), Is.False);
            Assert.That(ledger.TryGetResult(4, 9, out var result), Is.True);
            Assert.That(result, Is.EqualTo(StateExecutionResult.Success));
            Assert.That(ledger.RegisterEntry(4, 11), Is.True);
            Assert.That(ledger.TryConfirm(4, 9, StateExecutionResult.Success), Is.False);
            ledger.BeginActivation(5);
            Assert.That(ledger.RegisterEntry(5, 9), Is.True);
            Assert.That(ledger.TryConfirm(4, 9, StateExecutionResult.Success), Is.False);
            Assert.That(ledger.TryConfirm(5, 9, StateExecutionResult.Success), Is.True);
        }

        [Test]
        public void SparseIdsFillDistinctSlotsAndActiveReceiptsAreRetained()
        {
            var ledger = new StateTerminalLedger(2);
            ledger.BeginActivation(4);
            Assert.That(ledger.RegisterEntry(4, 1), Is.True);
            Assert.That(ledger.RegisterEntry(4, 3), Is.True);
            Assert.That(ledger.RegisterEntry(4, 5), Is.False);
            Assert.That(ledger.TryGetResult(4, 1, out var first), Is.True);
            Assert.That(first, Is.EqualTo(StateExecutionResult.Running));
            Assert.That(ledger.TryConfirm(4, 3, StateExecutionResult.Success), Is.True);
            Assert.That(ledger.RegisterEntry(4, 5), Is.True);
            Assert.That(ledger.TryConfirm(4, 1, StateExecutionResult.Cancelled), Is.True);
            Assert.That(ledger.TryGetResult(4, 3, out _), Is.False);
        }

        [Test]
        public void FailedRestorationCannotReplaceTheCurrentExecution()
        {
            var record = new Counters();
            var run = new StatePluginExecution(this, 252, StateCompletionRule.RequiredTasks,
                new[] { new StatePluginDefinition("windup", () => new Windup(record)) });
            run.Enter(new StatePluginStep(1f, 0f, 0));
            run.Advance(new StatePluginStep(1.25f, 0.25f, 0));
            var saved = run.CaptureSnapshot();
            record.FailRestore = true;
            Assert.Throws<InvalidOperationException>(() => StatePluginExecution.RestoreSnapshot(saved));
            Assert.That(run.HasExited, Is.False);
            run.Advance(new StatePluginStep(1.6f, 0.35f, 0));
            Assert.That(run.ConfirmTerminal(), Is.EqualTo(StateExecutionResult.Success));
            Assert.That(record.Effects, Is.EqualTo(1));
        }

        private sealed class Counters
        {
            public int Entered;
            public int Restored;
            public int Effects;
            public bool FailRestore;
        }

        private sealed class Windup : IStatePluginSnapshot
        {
            private readonly Counters _record;
            private float _elapsed;
            public Windup(Counters record) => _record = record;

            public StateTaskResult Enter(StatePluginExecution execution, in StatePluginStep step)
            {
                _record.Entered++;
                return StateTaskResult.Running;
            }

            public StateTaskResult Advance(StatePluginExecution execution, in StatePluginStep step)
            {
                _elapsed += step.DeltaTime;
                if (_elapsed < 0.5f) return StateTaskResult.Running;
                if (!execution.IsReplaying) _record.Effects++;
                return StateTaskResult.Success;
            }

            public void EndTask(StatePluginExecution execution, StateTaskEndReason reason) { }
            public void Exit(StatePluginExecution execution) { }
            public object CaptureProgress() => _elapsed;
            public void RestoreProgress(StatePluginExecution execution, object progress)
            {
                if (_record.FailRestore) throw new InvalidOperationException("restore failure");
                Assert.That(execution.IsReplaying, Is.True);
                _record.Restored++;
                _elapsed = (float)progress;
            }
        }
    }
}
