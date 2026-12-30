using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.Tutorial.Editor;
using Object = UnityEngine.Object;

namespace ZeroEngine.Tutorial.Tests
{
    public sealed class TutorialActionAuthoringTests
    {
        private TutorialSequenceSO sequence;
        private TutorialActionSO action;

        [SetUp]
        public void Create()
        {
            sequence = ScriptableObject.CreateInstance<TutorialSequenceSO>();
            sequence.SequenceId = "authoring";
            action = ScriptableObject.CreateInstance<TutorialActionSO>();
            action.DisplayName = "Use ability";
            action.EventKey = "ability.done";
            action.Hints.Add(new TutorialActionSO.Hint { TargetId = "menu", Prompt = "Choose" });
        }

        [TearDown]
        public void Dispose()
        {
            Undo.ClearUndo(sequence);
            Object.DestroyImmediate(sequence);
            Object.DestroyImmediate(action);
        }

        [Test]
        public void GraphProjectsRealStepsAndEditsTheSameSerializedSequence()
        {
            var graph = new TutorialGraphView();
            TutorialSequenceEditing.Insert(sequence, new FocusStep());
            int i = TutorialSequenceEditing.Insert(sequence, new GuidedActionStep { Action = action, ExpectedValue = "example" });
            TutorialSequenceEditing.Insert(sequence, new WaitEventStep { EventKey = "end" });
            graph.LoadSequence(sequence);
            Assert.That(graph.nodes.ToList(), Has.Count.EqualTo(5));
            Assert.That(graph.edges.ToList(), Has.Count.EqualTo(4));
            Assert.That(graph.nodes.ToList().Any(n => n.title.Contains(action.DisplayName)));
            Assert.That(TutorialSequenceEditing.Duplicate(sequence, i), Is.EqualTo(2));
            var copy = (GuidedActionStep)sequence.Steps[2];
            Assert.AreNotSame(copy, sequence.Steps[i]);
            Assert.AreSame(action, copy.Action);
            Assert.AreEqual("example", copy.ExpectedValue);
            Assert.AreNotEqual(sequence.Steps[i].StepId, copy.StepId);
            int moved = TutorialSequenceEditing.Move(sequence, 2, 1);
            Assert.AreSame(copy, sequence.Steps[moved]);
            TutorialSequenceEditing.Remove(sequence, 0);
            graph.LoadSequence(sequence);
            Assert.That(graph.edges.ToList(), Has.Count.EqualTo(4));
            Assert.IsTrue(sequence.Validate(out var errors), string.Join(", ", errors));
            using var serialized = new SerializedObject(sequence);
            Assert.AreEqual(action, serialized.FindProperty("Steps").GetArrayElementAtIndex(2).FindPropertyRelative("Action").objectReferenceValue);
            graph.LoadSequence(null);
            Assert.That(graph.nodes.ToList(), Is.Empty);
        }

        [Test]
        public void WindowInspectsManagedStepsAndTheirActionWithoutOpeningAnotherAsset()
        {
            action.Options.Add(new TutorialActionSO.Option { Label = "One", Value = "ability.one" });
            action.Options.Add(new TutorialActionSO.Option { Label = "Two", Value = "ability.two" });
            TutorialSequenceEditing.Insert(sequence, new GuidedActionStep { Action = action });
            var window = ScriptableObject.CreateInstance<TutorialGraphEditorWindow>();
            try
            {
                window.CreateGUI();
                window.LoadSequence(sequence);
                var root = window.rootVisualElement;
                Assert.AreSame(sequence, root.Q<ObjectField>().value);
                var graph = root.Q<TutorialGraphView>();
                Assert.IsNotNull(graph);
                graph.Pick(0);
                Assert.IsTrue(root.Query<PropertyField>().ToList().Any(p => p.bindingPath == "EventKey"));
                var choice = root.Q<DropdownField>("guided-action-value");
                Assert.IsNotNull(choice);
                // A detached EditorWindow has no event dispatcher in batch mode. Attach the actual
                // control to an owned panel so these changes travel through its normal UI Toolkit path.
                var settings = ScriptableObject.CreateInstance<PanelSettings>();
                var host = new GameObject("Tutorial dropdown test") { hideFlags = HideFlags.HideAndDontSave };
                try
                {
                    var document = host.AddComponent<UIDocument>();
                    document.panelSettings = settings;
                    document.rootVisualElement.Add(choice);
                    Assert.NotNull(choice.panel);
                    choice.index = 2;
                    Assert.AreEqual("ability.two", ((GuidedActionStep)sequence.GetStep(0)).ExpectedValue);
                    choice.index = 0;
                    Assert.IsTrue(string.IsNullOrEmpty(((GuidedActionStep)sequence.GetStep(0)).ExpectedValue));
                }
                finally
                {
                    Object.DestroyImmediate(host);
                    Object.DestroyImmediate(settings);
                }
                graph.Duplicate(0);
                Assert.AreEqual(2, sequence.StepCount);
                graph.Remove(1);
                Assert.AreEqual(1, sequence.StepCount);
                window.LoadSequence(null);
                Assert.IsEmpty(graph.nodes.ToList());
            }
            finally { Object.DestroyImmediate(window); }
        }

        [Test]
        public void InvalidActionsCannotBeSilentlyCompleted()
        {
            var step = new GuidedActionStep();
            sequence.Steps.Add(step);
            Assert.IsFalse(sequence.Validate(out _));
            step.Action = action;
            action.Options.Add(new TutorialActionSO.Option { Label = "One", Value = "ability.one" });
            step.ExpectedValue = "ability.missing";
            Assert.IsFalse(sequence.Validate(out _));
            step.ExpectedValue = "ability.one";
            action.RetryEvent = action.EventKey;
            Assert.IsFalse(sequence.Validate(out _));
            action.RetryEvent = "cancel";
            step.AutoCompleteDelay = .001f;
            Assert.IsFalse(sequence.Validate(out _));
            step.AutoCompleteDelay = 0;
            action.Hints.Add(new TutorialActionSO.Hint { TargetId = "menu", Prompt = "Duplicate" });
            Assert.IsFalse(sequence.Validate(out _));
            action.Hints.RemoveAt(1);
            Assert.IsTrue(sequence.Validate(out _));
            sequence.Steps[0] = new CompositeStep { SubSteps = { step } };
            Assert.IsFalse(sequence.Validate(out _));
        }
    }
}
