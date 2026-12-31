using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Tutorial.Editor
{
    /// <summary>One window, one asset. Only the simulator can send signals, on its own private context.</summary>
    internal sealed class TutorialGraphSession : IDisposable
    {
        internal readonly TutorialSequenceSO Sequence;
        internal readonly bool Live;
        internal int Index { get; private set; } = -1;
        internal int Revision { get; private set; }
        internal string Status { get; private set; }
        internal bool Failed { get; private set; }
        internal string Problem { get; private set; }
        internal string History { get; private set; } = "";
        internal TutorialStep Step => Sequence ? Sequence.GetStep(Index) : null;
        internal float Elapsed => manager?.Context.StepElapsedTime ?? clock;
        internal string Target => manager?.Context.Actions.VisibleTargetId;

        private readonly Queue<string> trace = new();
        private TutorialManager manager;
        private IDisposable signals;
        private TutorialContext sandbox;
        private GuidedActionStep operation;
        private float clock;
        private bool disposed;

        internal TutorialGraphSession(TutorialSequenceSO sequence, bool live)
        {
            Sequence = sequence;
            Live = live;
            if (live)
            {
                Status = "等待此序列启动";
                TutorialManager.EditorSequenceStarting += Observe;
                var running = TutorialManager.EditorRun;
                if (running is not null) Observe(running);
            }
            else Restart();
        }

        private void Record(string text)
        {
            if (trace.Count == 8) trace.Dequeue();
            trace.Enqueue(Index < 0 ? text : $"{Index + 1:00}   {text}");
            History = string.Join("\n", trace.Reverse());
        }

        private void Enter(TutorialStep step, int index)
        {
            Index = index;
            clock = 0;
            Failed = false;
            Status = Problem = null;
            Revision++;
            Record("进入 " + TutorialStepNode.Title(step));
        }

        private void End(string status, bool failed = false)
        {
            Disconnect();
            Status = status;
            Problem = null;
            Failed = failed;
            Record(status);
            Index = -1;
            Revision++;
        }

        // A live session records results, never infers completion from a click or a signal.
        private void Observe(TutorialManager owner)
        {
            if (owner.CurrentSequence != Sequence)
            {
                if (ReferenceEquals(manager, owner)) End("已切换到其他序列");
                return;
            }
            Disconnect();
            manager = owner;
            manager.OnStepStarted += Enter;
            manager.OnStepCompleted += Completed;
            manager.OnStepSkipped += Skipped;
            manager.OnSequenceCompleted += Finished;
            manager.OnSequenceInterrupted += Interrupted;
            manager.OnSequenceSkipped += Closed;
            signals = owner.Context.Focus.Signals.Subscribe(RecordSignal);
            Record("已连接当前序列");
            if (owner.Context.CurrentStep is { } step) Enter(step, owner.CurrentStepIndex);
        }

        private void Completed(TutorialStep step, int index) => Record("已完成");
        private void Skipped(TutorialStep step, int index) => Record("已跳过");
        private void Finished(TutorialSequenceSO sequence) => End("序列已完成");
        private void Closed(TutorialSequenceSO sequence) => End("序列已跳过");
        private void Interrupted(TutorialSequenceSO sequence, string error) =>
            End(string.IsNullOrEmpty(error) ? "序列已取消" : "中断 · " + error, !string.IsNullOrEmpty(error));

        internal void Refresh()
        {
            if (signals != null && (!manager.IsRunning || manager.CurrentSequence != Sequence))
                End("序列已停止");
        }

        private void RecordSignal(string key, string value)
        {
            if (Step == null) return;
            var (expected, required, retry) = Signal;
            string label = string.IsNullOrEmpty(value) ? key : key + " = " + ValueLabel(value);
            Problem = null;
            if (!string.IsNullOrEmpty(retry) && key == retry) Record("取消并退回 · " + key);
            else if (!string.IsNullOrEmpty(expected) && key != expected)
            {
                Problem = $"收到 {key}，当前等待 {expected}。";
                Record("事件不符 · " + label);
            }
            else if (!string.IsNullOrEmpty(required) && value != required)
            {
                Problem = $"收到 {ValueLabel(value)}，需要 {ValueLabel(required)}。";
                Record("结果不符 · " + label);
            }
            else Record("收到 · " + label);
        }

        internal (string key, string value, string retry) Signal => Step switch
        {
            GuidedActionStep a when a.Action => (a.Action.EventKey, a.ExpectedValue, a.Action.RetryEvent),
            WaitEventStep e => (e.EventKey, e.ExpectedValue, null),
            FocusStep f when f.Focus != null => (f.Focus.CompletionEvent, f.Focus.CompletionValue, null),
            _ => default
        };

        internal string ValueLabel(string value)
        {
            var option = (Step as GuidedActionStep)?.Action?.Options?.Find(o => o?.Value == value);
            return option == null ? value : $"{option.Label} ({value})";
        }

        internal float Timeout => Step switch
        {
            GuidedActionStep action => action.Timeout,
            WaitEventStep wait => wait.Timeout,
            WaitInputStep input => input.Timeout,
            WaitInteractionStep interaction => interaction.Timeout,
            MoveToStep move => move.Timeout,
            _ => 0
        };

        // Manual clock. No scene, manager, input, callbacks, rewards, presentation or save service.
        internal void Restart()
        {
            if (Live || disposed) return;
            trace.Clear();
            Run(0);
        }

        internal void Retry()
        {
            if (!Live && !disposed && Index >= 0) Run(Index);
        }

        internal void CancelAction()
        {
            if (Live || disposed || operation == null) return;
            if (string.IsNullOrEmpty(Signal.retry)) Record(Problem = "未配置退回事件，取消后仍等待本步");
            else Send(Signal.retry, "");
        }

        private void Run(int index)
        {
            Disconnect();
            if (!Sequence.Validate(out var errors)) { End(string.Join("\n", errors), true); return; }
            if (index >= Sequence.StepCount) { End("模拟完成"); return; }
            Enter(Sequence.GetStep(index), index);
            if (Step is not GuidedActionStep guided) return;
            // Use the package's real result filter, retry and timeout on a fresh step. The empty
            // target registry keeps the UI path dormant, even with a project scene open.
            sandbox = new TutorialContext();
            sandbox.Focus.Realtime = () => clock;
            sandbox.Initialize(Sequence);
            operation = new GuidedActionStep { Action = guided.Action, ExpectedValue = guided.ExpectedValue, Timeout = guided.Timeout };
            sandbox.SetCurrentStep(operation, index);
            operation.OnEnter(sandbox);
        }

        internal void Send(string key, string value)
        {
            if (Live || disposed || Step == null || string.IsNullOrWhiteSpace(key)) return;
            RecordSignal(key, value);
            if (operation != null)
            {
                sandbox.Signal(key, value);
                if (operation.RetryRequested) Run(Math.Max(0, Index - 1));
                else if (operation.IsCompleted(sandbox)) Next();
                return;
            }
            var (expected, required, _) = Signal;
            if (key == expected && (string.IsNullOrEmpty(required) || value == required)) Next();
        }

        internal void AdvanceTime(float seconds)
        {
            if (Live || disposed || Step == null || !(seconds > 0)) return;
            clock += seconds;
            if (operation != null)
            {
                operation.OnUpdate(sandbox);
                if (sandbox.Failure != null) End("超时 · " + Signal.key, true);
            }
            else if (Timeout > 0 && clock >= Timeout) End("超时 · " + TutorialStepNode.Title(Step), true);
            else if ((Step is DelayStep delay && clock >= delay.Duration) ||
                     (Step.SupportsAutomaticCompletion && Step.AutoCompleteDelay > 0 && clock >= Step.AutoCompleteDelay)) Next();
        }

        internal void SimulateExternalResult()
        {
            if (Live || disposed || Step == null || Step is DelayStep || !string.IsNullOrEmpty(Signal.key)) return;
            Record("模拟外部结果");
            Next();
        }

        private void Next()
        {
            Record("已完成");
            Run(Index + 1);
        }

        private void Disconnect()
        {
            operation?.OnExit(sandbox);
            operation = null;
            sandbox = null;
            signals?.Dispose();
            signals = null;
            if (manager is null) return;
            manager.OnStepStarted -= Enter;
            manager.OnStepCompleted -= Completed;
            manager.OnStepSkipped -= Skipped;
            manager.OnSequenceCompleted -= Finished;
            manager.OnSequenceInterrupted -= Interrupted;
            manager.OnSequenceSkipped -= Closed;
            manager = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            TutorialManager.EditorSequenceStarting -= Observe;
            Disconnect();
        }
    }
}
