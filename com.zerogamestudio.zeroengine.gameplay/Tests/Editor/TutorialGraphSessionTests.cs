using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.Tutorial.Editor;
using Object = UnityEngine.Object;

namespace ZeroEngine.Tutorial.Tests
{
    public sealed class TutorialGraphSessionTests
    {
        private readonly List<Object> owned = new();
        private TutorialSequenceSO sequence;
        private GuidedActionStep cast;
        private TutorialManager manager;

        private T Own<T>(T item) where T : Object { owned.Add(item); return item; }

        [SetUp]
        public void Setup()
        {
            Assert.IsNull(Object.FindFirstObjectByType<TutorialManager>(), "Preserve an existing tutorial owner.");
            sequence = Own(ScriptableObject.CreateInstance<TutorialSequenceSO>());
            sequence.SequenceId = "test.sequence";
            sequence.Replayable = true;
            var select = Action("select");
            var confirm = Action("confirm");
            confirm.Action.RetryEvent = "back";
            cast = Action("cast");
            cast.ExpectedValue = "pierce";
            cast.Action.Options.Add(new TutorialActionSO.Option { Label = "Sweep", Value = "sweep" });
            cast.Action.Options.Add(new TutorialActionSO.Option { Label = "Pierce", Value = "pierce" });
            sequence.Steps.AddRange(new TutorialStep[] { select, confirm, cast });
        }

        private GuidedActionStep Action(string key)
        {
            var action = Own(ScriptableObject.CreateInstance<TutorialActionSO>());
            action.EventKey = action.DisplayName = key;
            action.Hints.Add(new TutorialActionSO.Hint { TargetId = "control", Prompt = "hint" });
            return new GuidedActionStep { StepId = key, Action = action };
        }

        private void StartOwner()
        {
            manager = Own(new GameObject("Test owner")).AddComponent<TutorialManager>();
            manager.Configure(null);
            manager.StartSequence(sequence);
        }

        [TearDown]
        public void Cleanup()
        {
            if (manager) manager.CancelCurrentSequence();
            foreach (var item in owned.AsEnumerable().Reverse()) if (item) Object.DestroyImmediate(item);
            owned.Clear();
        }

        [Test]
        public void SimulationUsesPrivateActionStateAndOnlyAcceptsConfiguredResults()
        {
            string before = EditorJsonUtility.ToJson(sequence);
            using var sim = new TutorialGraphSession(sequence, false);
            sim.Send("select", null);
            sim.Send("back", null);
            Assert.AreEqual(0, sim.Index);
            sim.Send("select", "");
            sim.Send("confirm", "");
            sim.Send("back", "");
            Assert.AreEqual(2, sim.Index);
            StringAssert.Contains("事件不符", sim.History);
            sim.Send("cast", "sweep");
            StringAssert.Contains("结果不符", sim.History);
            Assert.AreEqual(2, sim.Index);
            sim.Send("cast", "pierce");
            Assert.IsNull(sim.Step);
            Assert.IsFalse(sim.Failed);
            StringAssert.Contains("模拟完成", sim.Status);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(sequence));
            Assert.IsNull(Object.FindFirstObjectByType<TutorialManager>());
            Assert.IsNull(Object.FindFirstObjectByType<TutorialUIManager>());
            sim.Restart();
            Assert.AreEqual(0, sim.Index);
            StringAssert.DoesNotContain("sweep", sim.History);
        }

        [Test]
        public void TimeoutRetryAndInvalidConfigurationDoNotAdvance()
        {
            cast.Timeout = 2;
            sequence.Steps.RemoveRange(0, 2);
            using var sim = new TutorialGraphSession(sequence, false);
            sim.AdvanceTime(1);
            sim.Retry();
            Assert.Zero(sim.Elapsed);
            sim.AdvanceTime(1);
            sim.SimulateExternalResult();
            Assert.AreEqual(0, sim.Index);
            sim.AdvanceTime(1);
            Assert.IsTrue(sim.Failed);
            StringAssert.Contains("cast", sim.Status);
            cast.ExpectedValue = "removed";
            sim.Restart();
            Assert.IsTrue(sim.Failed);
            Assert.IsNull(sim.Step);
            StringAssert.Contains("missing", sim.Status);
        }

        [Test]
        public void ManualClockAndExternalBoundaryNeverRunGameCallbacks()
        {
            sequence.Steps = new List<TutorialStep> {
                new DelayStep { Duration = 3, AutoCompleteDelay = 2, ShowProgress = true },
                new WaitEventStep { EventKey = "ready", ExpectedValue = "yes", Timeout = 4 },
                new CallbackStep { CallbackId = "external", WaitForComplete = true }
            };
            int calls = 0;
            void Handler(string id, string[] p, Action done) => calls++;
            CallbackStep.RegisterHandler(Handler);
            try
            {
                using var sim = new TutorialGraphSession(sequence, false);
                sim.AdvanceTime(1);
                Assert.Zero(sim.Index);
                sim.AdvanceTime(1);
                Assert.AreEqual(1, sim.Index);
                sim.Send("ready", "no");
                Assert.AreEqual(1, sim.Index);
                sim.Send("ready", "yes");
                Assert.AreEqual(2, sim.Index);
                sim.SimulateExternalResult();
                Assert.IsNull(sim.Step);
                Assert.Zero(calls);
                Assert.IsNull(Object.FindFirstObjectByType<TutorialUIManager>());
            }
            finally { CallbackStep.UnregisterHandler(Handler); }
        }

        [Test]
        public void LiveIsPassiveAndFollowsActualTicksRetriesAndCompletion()
        {
            using var live = new TutorialGraphSession(sequence, true);
            Assert.IsNull(Object.FindFirstObjectByType<TutorialManager>());
            StartOwner();
            int lookups = 0;
            manager.Context.Actions.ResolveTarget = (id, value) => { lookups++; return null; };
            Assert.Zero(live.Index);
            live.Send("select", "");
            live.SimulateExternalResult();
            live.AdvanceTime(30);
            live.Restart();
            manager.Tick();
            Assert.Zero(manager.CurrentStepIndex);
            manager.Context.Signal("select");
            Assert.Zero(live.Index, "A signal is not a committed transition.");
            manager.Tick();
            Assert.AreEqual(1, live.Index);
            manager.Context.Signal("back");
            manager.Tick();
            Assert.Zero(live.Index);
            manager.Context.Signal("select");
            manager.Tick();
            manager.Context.Signal("confirm");
            manager.Tick();
            manager.Context.Signal("cast", "sweep");
            manager.Tick();
            Assert.AreSame(cast, live.Step);
            StringAssert.Contains("Sweep", live.History);
            int before = lookups;
            live.Refresh();
            Assert.IsNull(live.Target);
            Assert.AreEqual(before, lookups, "The observer must not re-resolve a control.");
            manager.Context.Signal("cast", "pierce");
            manager.Tick();
            Assert.IsNull(live.Step);
            Assert.IsTrue(manager.IsSequenceCompleted(sequence.SequenceId));
            StringAssert.Contains("序列已完成", live.Status);
        }

        [Test]
        public void MidRunAttachSwitchesAndDisposeAreScopedToTheExactAsset()
        {
            StartOwner();
            manager.Context.Signal("select");
            manager.Tick();
            using var live = new TutorialGraphSession(sequence, true);
            Assert.AreEqual(1, live.Index);
            var other = Own(Object.Instantiate(sequence));
            manager.StartSequence(other);
            Assert.IsNull(live.Step);
            manager.Context.Signal("other");
            StringAssert.DoesNotContain("other", live.History);
            manager.StartSequence(sequence);
            Assert.Zero(live.Index);
            live.Dispose();
            var frozen = live.History;
            manager.Context.Signal("select");
            manager.Tick();
            manager.StartSequence(sequence);
            manager.CancelCurrentSequence();
            Assert.AreEqual(frozen, live.History);
        }

        [Test]
        public void InterruptedSkippedAndRepeatedRunsRetainTheirOwnResult()
        {
            double now = 0;
            cast.Timeout = 1;
            StartOwner();
            using var live = new TutorialGraphSession(sequence, true);
            manager.Context.Focus.Realtime = () => now;
            manager.StartSequence(sequence, 2);
            now = 1;
            manager.Tick();
            Assert.IsTrue(live.Failed);
            StringAssert.Contains("cast", live.Status);
            manager.StartSequence(sequence);
            Assert.IsFalse(live.Failed);
            manager.SkipCurrentSequence();
            StringAssert.Contains("跳过", live.Status);
            manager.StartSequence(sequence);
            manager.CancelCurrentSequence();
            StringAssert.Contains("取消", live.Status);
            Assert.LessOrEqual(live.History.Split('\n').Length, 8);
        }

        [Test]
        public void RuntimeAndSimulationOfTheSameAssetCannotAdvanceEachOther()
        {
            StartOwner();
            using var sim = new TutorialGraphSession(sequence, false);
            sim.Send("select", "");
            manager.Tick();
            Assert.AreEqual(0, manager.CurrentStepIndex);
            manager.Context.Signal("select");
            manager.Tick();
            manager.Context.Signal("confirm");
            manager.Tick();
            Assert.AreEqual(1, sim.Index);
            Assert.AreEqual(2, manager.CurrentStepIndex);
            sim.Dispose();
            manager.Context.Signal("cast", "pierce");
            manager.Tick();
            Assert.IsTrue(manager.IsSequenceCompleted(sequence.SequenceId));
        }

        [Test]
        public void ActualPanelButtonsReportWrongChoicesAndCancelAccordingToTheActiveAction()
        {
            var settings = Own(ScriptableObject.CreateInstance<PanelSettings>());
            var host = Own(new GameObject("Tutorial simulator panel") { hideFlags = HideFlags.HideAndDontSave });
            var document = host.AddComponent<UIDocument>();
            document.panelSettings = settings;
            using var sim = new TutorialGraphSession(sequence, false);
            var graph = new TutorialGraphView();
            graph.LoadSequence(sequence, locked: true);
            var panel = new TutorialGraphRunPanel(sim, graph);
            document.rootVisualElement.Add(panel);
            void Press(string id)
            {
                var button = panel.Q<Button>(id);
                Assert.NotNull(button, id);
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = button;
                button.SendEvent(submit);
            }

            Press("run-send");
            Assert.AreEqual(1, sim.Index);
            Press("run-cancel");
            Assert.Zero(sim.Index);
            Press("run-send");
            Press("run-send");
            Press("run-cancel");
            Assert.AreEqual(2, sim.Index);
            StringAssert.Contains("未配置退回", panel.Q<Label>("run-history").text);
            var menu = panel.Q<DropdownField>("run-choice");
            Assert.AreEqual(1, menu.index);
            menu.index = 0;
            Press("run-send");
            StringAssert.Contains("结果不符", panel.Q<Label>("run-history").text);
            StringAssert.Contains("Sweep", panel.Q<Label>("run-problem").text);
            StringAssert.Contains("Pierce", panel.Q<Label>("run-problem").text);
            Assert.AreEqual("pierce", cast.ExpectedValue);
            menu.index = 1;
            Press("run-send");
            Assert.IsNull(sim.Step);
            Press("run-restart");
            Assert.Zero(sim.Index);
        }

        [Test]
        public void TheExistingWindowHighlightsTheActiveNodeAndProtectsTheAsset()
        {
            var window = Own(ScriptableObject.CreateInstance<TutorialGraphEditorWindow>());
            window.CreateGUI();
            window.LoadSequence(sequence);
            var root = window.rootVisualElement;
            var graph = root.Q<TutorialGraphView>();
            window.ToggleRun(false);
            var first = graph.nodes.OfType<TutorialStepNode>().First(n => n.StepIndex == 0);
            Assert.True(first.ClassListContains("tutorial-current"));
            Assert.False(first.capabilities.HasFlag(Capabilities.Movable));
            graph.Remove(0);
            graph.Duplicate(1);
            Assert.AreEqual(3, sequence.StepCount);
            Assert.NotNull(root.Q<Button>("run-send"));
            StartOwner();
            window.ToggleRun(true);
            Assert.IsNull(root.Q<Button>("run-send"));
            var panel = root.Q<TutorialGraphRunPanel>();
            manager.Context.Signal("select");
            manager.Tick();
            panel.Refresh();
            var current = graph.nodes.OfType<TutorialStepNode>().Single(n => n.ClassListContains("tutorial-current"));
            Assert.AreEqual(1, current.StepIndex);
            StringAssert.Contains("confirm", root.Q<Label>("run-event").text);
            StringAssert.Contains("没有可用目标", root.Q<Label>("run-target").text);
            window.ToggleRun(true);
            Assert.IsNull(root.Q<TutorialGraphRunPanel>());
            Assert.IsTrue(manager.IsRunning);
            Assert.True(graph.nodes.OfType<TutorialStepNode>().First().capabilities.HasFlag(Capabilities.Movable));
        }
    }
}
