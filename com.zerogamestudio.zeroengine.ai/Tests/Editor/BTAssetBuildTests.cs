using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.BehaviorTree;

namespace ZeroEngine.AI.Tests
{
    public sealed class BTAssetBuildTests
    {
        private readonly List<BTTreeAsset> _assets = new();

        [TearDown]
        public void DestroyAssets()
        {
            foreach (var asset in _assets) Object.DestroyImmediate(asset);
            _assets.Clear();
        }

        [Test]
        public void LegacyBuilderRemainsAvailableAndRejectsCyclesSafely()
        {
            var tree = Asset("legacy", Node("root", BTNodeType.Sequence, "log"), Node("log", BTNodeType.Log));
            Assert.That(tree.BuildRuntimeTree(null).Root, Is.TypeOf<Sequence>());
            Assert.That(tree.Validate(), Is.Empty);
            tree.AddNode(Node("cycle", BTNodeType.Sequence, "root"));
            tree.GetRootNode().ChildIds.Add("cycle");
            Assert.That(tree.BuildRuntimeTree(null).Root, Is.Null);
            Assert.That(tree.TryBuildRuntimeTree(null, null, out var invalid, out var reasons), Is.False);
            Assert.That(invalid, Is.Null);
            Assert.That(reasons, Has.Some.Contains("Cycle"));
        }

        [Test]
        public void RejectsSubtreeCyclesInTheAuthoredAssetGraph()
        {
            var left = Node("left", BTNodeType.Subtree);
            var right = Node("right", BTNodeType.Subtree);
            var leftAsset = Asset("left asset", left);
            var rightAsset = Asset("right asset", right);
            left.Subtree = rightAsset;
            right.Subtree = leftAsset;

            Assert.That(leftAsset.Validate(), Has.Some.Contains("Subtree cycle"));
            Assert.That(leftAsset.TryBuildRuntimeTree(null, null, out var invalid, out _), Is.False);
            Assert.That(invalid, Is.Null);
        }

        [Test]
        public void SharedSubtreeDefinitionsCreateSeparateActionsAndCancelTheActiveOne()
        {
            var actionData = Node("action", BTNodeType.Action);
            actionData.BindingKey = "move";
            var branch = Asset("move branch", actionData);
            var condition = Node("condition", BTNodeType.Conditional, "subtree");
            condition.BindingKey = "target-present";
            condition.AbortMode = AbortMode.Self;
            var subtree = Node("subtree", BTNodeType.Subtree);
            subtree.Subtree = branch;
            var graph = Asset("owner tree", condition, subtree);
            var actions = new List<RunningAction>();
            bool available = true;
            var bindings = new BTAssetBindings
            {
                ResolveCondition = key => key == "target-present" ? _ => available : null,
                CreateAction = key =>
                {
                    if (key != "move") return null;
                    var action = new RunningAction();
                    actions.Add(action);
                    return action;
                }
            };
            Assert.That(graph.TryBuildRuntimeTree("first owner", bindings, out var first, out var firstErrors), Is.True,
                () => string.Join(", ", firstErrors));
            Assert.That(graph.TryBuildRuntimeTree("second owner", bindings, out var second, out _), Is.True);
            Assert.That(actions.Count, Is.EqualTo(2));
            Assert.That(first.Blackboard, Is.Not.SameAs(second.Blackboard));
            first.Start();
            first.Tick(0f);
            Assert.That(actions[0].Updates, Is.EqualTo(1));
            Assert.That(actions[1].Updates, Is.Zero);

            available = false;
            first.Tick(0.1f);
            first.Stop();
            Assert.That(actions[0].Aborts, Is.EqualTo(1));
            Assert.That(actions[1].Aborts, Is.Zero);
            Assert.That(first.CurrentState, Is.EqualTo(NodeState.Failure));
        }

        [Test]
        public void UnboundActionDoesNotProduceAPartialTree()
        {
            var action = Node("action", BTNodeType.Action);
            action.BindingKey = "missing";
            var graph = Asset("action graph", Node("root", BTNodeType.Sequence, "log", "action"),
                Node("log", BTNodeType.Log), action);
            Assert.That(graph.TryBuildRuntimeTree(null, new BTAssetBindings(), out var invalid, out var reasons), Is.False);
            Assert.That(invalid, Is.Null);
            Assert.That(reasons, Has.Some.Contains("Unbound action"));
            Assert.That(((Sequence)graph.BuildRuntimeTree(null).Root).Children, Has.Count.EqualTo(1));
        }

        [Test]
        public void WeightedSelectionReadsGuardsInChildOrderAndDrawsOnlyForTheSelectedPriority()
        {
            var root = Node("root", BTNodeType.PriorityWeightedSelector, "first", "second", "excluded-tier");
            root.WeightedChildren.Add(new BTWeightedChildSettings { ChildId = "second", ConditionKey = "second", Priority = 0, Weight = 2f });
            root.WeightedChildren.Add(new BTWeightedChildSettings { ChildId = "excluded-tier", ConditionKey = "third", Priority = 1, Weight = 800f });
            root.WeightedChildren.Add(new BTWeightedChildSettings { ChildId = "first", ConditionKey = "first", Priority = 0, Weight = 1f });
            var first = Action("first"); var second = Action("second"); var third = Action("excluded-tier");
            var tree = Asset("weighted graph", root, first, second, third);
            var reads = new List<string>();
            var actions = new Dictionary<string, RunningAction>();
            int draws = 0;
            var bindings = new BTAssetBindings
            {
                ResolveCondition = key => _ => { reads.Add(key); return true; },
                CreateAction = key => actions[key] = new RunningAction(),
                DrawWeight = (_, range) => { draws++; Assert.That(range, Is.EqualTo(3f)); return 2f; }
            };
            Assert.That(tree.TryBuildRuntimeTree(null, bindings, out var runtime, out var reasons), Is.True,
                () => string.Join(", ", reasons));
            runtime.Start();
            runtime.Tick(0f);
            runtime.Tick(0.1f);
            CollectionAssert.AreEqual(new[] { "first", "second", "third" }, reads);
            Assert.That(draws, Is.EqualTo(1));
            Assert.That(actions["second"].Updates, Is.EqualTo(2));
            Assert.That(actions["first"].Updates + actions["excluded-tier"].Updates, Is.Zero);
            runtime.Stop();
            Assert.That(actions["second"].Aborts, Is.EqualTo(1));
        }

        [Test]
        public void TimeoutUsesTheHostStepAndAbortsThePreviouslyStartedChildOnce()
        {
            var timeout = Node("timeout", BTNodeType.Timeout, "move");
            timeout.TimeoutDuration = 0.5f;
            var asset = Asset("timeout graph", timeout, Action("move"));
            var action = new RunningAction();
            var bindings = new BTAssetBindings { CreateAction = _ => action };
            Assert.That(asset.TryBuildRuntimeTree(null, bindings, out var runtime, out _), Is.True);
            runtime.Start();
            runtime.Tick(0f);
            runtime.Tick(0.25f);
            runtime.Tick(0.25f);
            Assert.That(runtime.CurrentState, Is.EqualTo(NodeState.Failure));
            Assert.That(action.Updates, Is.EqualTo(2));
            runtime.Stop();
            Assert.That(action.Aborts, Is.EqualTo(1));
        }


        [TestCase(false, false, NodeState.Success, 2)]
        [TestCase(true, false, NodeState.Success, 3)]
        [TestCase(true, false, NodeState.Failure, 3)]
        [TestCase(true, true, NodeState.Success, 1)]
        public void ParallelCompletionBoundaryMatchesTheSelectedPolicy(
            bool defer, bool instantaneous, NodeState terminal, int expectedTerminalTick)
        {
            var parallel = Node("parallel", BTNodeType.Parallel, "first", "second");
            parallel.DeferParallelCompletion = defer;
            var first = Node("first", BTNodeType.Action);
            first.BindingKey = "first";
            var second = Node("second", BTNodeType.Action);
            second.BindingKey = "second";
            int tick = 0;
            int firstRuns = 0;
            int terminalCalls = 0;
            var treeAsset = Asset("parallel completion", parallel, first, second);
            var bindings = new BTAssetBindings
            {
                CreateAction = key => key == "first"
                    ? new ActionNode(_ => { firstRuns++; return NodeState.Success; })
                    : new ActionNode(_ =>
                    {
                        if (!instantaneous && tick == 1) return NodeState.Running;
                        terminalCalls++;
                        return terminal;
                    })
            };

            Assert.That(treeAsset.TryBuildRuntimeTree(null, bindings, out var tree, out var errors),
                Is.True, string.Join("\n", errors));
            tree.Start();
            for (tick = 1; tick <= expectedTerminalTick; tick++)
            {
                tree.Tick(.02f);
                Assert.That(tree.CurrentState, Is.EqualTo(tick < expectedTerminalTick ? NodeState.Running : terminal));
            }

            Assert.That(firstRuns, Is.EqualTo(1));
            Assert.That(terminalCalls, Is.EqualTo(1));
            tree.Stop();
        }

        [TestCase(3, false, false, false, new[] { 1, 2, 3, 3, 3, 3 }, "RRSSSS")]
        [TestCase(3, false, true, false, new[] { 1, 2, 3, 3, 3, 3 }, "RRFFFF")]
        [TestCase(-1, true, true, false, new[] { 1, 1, 1, 1, 1, 1 }, "FFFFFF")]
        [TestCase(-1, false, true, false, new[] { 1, 2, 3, 4, 5, 6 }, "RRRRRR")]
        [TestCase(-1, true, true, true, new[] { 0, 1, 1, 1, 1, 1 }, "RFFFFF")]
        [TestCase(-1, false, true, true, new[] { 0, 1, 2, 3, 4, 5 }, "RRRRRR")]
        [TestCase(-1, true, false, false, new[] { 1, 2, 3, 4, 5, 6 }, "RRRRRR")]
        [TestCase(0, false, false, false, new[] { 0, 0, 0, 0, 0, 0 }, "FFFFFF")]
        public void RepeatCompletionPreservesObservedChildResultAndTickBoundary(int limit, bool stopOnFailure,
            bool fail, bool delayed, int[] expectedCompletions, string expectedStates)
        {
            var repeat = Node("repeat", BTNodeType.Repeater, "action");
            repeat.RepeatCount = limit;
            repeat.StopRepeatOnFailure = stopOnFailure;
            repeat.PreserveRepeatCompletion = true;
            var root = Node("root", BTNodeType.Sequence, "repeat", "tail");
            var graph = Asset("completion graph", root, repeat, Action("action"), Action("tail"));
            int tick = 0;
            int firstTick = 0;
            int completions = 0;
            int tailRuns = 0;
            var bindings = new BTAssetBindings
            {
                CreateAction = key => key == "action"
                    ? new ActionNode(_ =>
                    {
                        if (delayed && firstTick == 0)
                        {
                            firstTick = tick;
                            return NodeState.Running;
                        }

                        Assert.That(!delayed || tick > firstTick, Is.True);
                        firstTick = 0;
                        completions++;
                        return fail ? NodeState.Failure : NodeState.Success;
                    })
                    : new ActionNode(_ => { tailRuns++; return NodeState.Success; })
            };
            Assert.That(graph.TryBuildRuntimeTree(null, bindings, out var runtime, out var errors), Is.True,
                () => string.Join(", ", errors));
            runtime.Start();
            for (tick = 1; tick <= expectedCompletions.Length; tick++)
            {
                if (runtime.IsRunning) runtime.Tick(1f);
                Assert.That(completions, Is.EqualTo(expectedCompletions[tick - 1]), $"step {tick}");
                Assert.That(runtime.CurrentState.ToString()[0], Is.EqualTo(expectedStates[tick - 1]), $"step {tick}");
                if (runtime.CurrentState != NodeState.Running) runtime.Stop();
            }

            Assert.That(tailRuns, Is.EqualTo(expectedStates.Contains('S') ? 1 : 0));
        }

        [Test]
        public void RepeatWithoutCompletionOptionsStillCountsFailureAndContinuesOnTheNextTick()
        {
            var repeat = Node("repeat", BTNodeType.Repeater, "action");
            repeat.RepeatCount = 2;
            var graph = Asset("existing repeat", repeat, Action("action"));
            int executions = 0;
            var bindings = new BTAssetBindings
            {
                CreateAction = _ => new ActionNode(_ => { executions++; return NodeState.Failure; })
            };
            Assert.That(graph.TryBuildRuntimeTree(null, bindings, out var runtime, out _), Is.True);
            runtime.Start();
            runtime.Tick(1f);
            Assert.That(executions, Is.EqualTo(1));
            Assert.That(runtime.CurrentState, Is.EqualTo(NodeState.Running));
            runtime.Tick(1f);
            Assert.That(executions, Is.EqualTo(2));
            Assert.That(runtime.CurrentState, Is.EqualTo(NodeState.Success));
        }

        [TestCase(2, false, false, new[] { "12", "1", "2", "T" })]
        [TestCase(3, false, false, new[] { "123", "13", "2", "T" })]
        [TestCase(3, true, false, new[] { "123", "13", "2", "2", "T" })]
        [TestCase(2, true, true, new[] { "12", "1", "C2" })]
        public void DeferredParallelPreservesActiveSiblingOrderAndSettlesOnTheNextTick(int siblingCount,
            bool secondFinishesLater, bool firstFails, string[] expectedTicks)
        {
            var ids = siblingCount == 2 ? new[] { "1", "2" } : new[] { "1", "2", "3" };
            var parallel = Node("parallel", BTNodeType.Parallel, ids);
            parallel.DeferParallelCompletion = true;
            var definitions = new List<BTNodeData> { Node("root", BTNodeType.Sequence, "parallel", "tail"), parallel };
            foreach (string id in ids) definitions.Add(Action(id));
            definitions.Add(Action("tail"));
            var graph = Asset("parallel branches", definitions.ToArray());
            var seen = new List<string>();
            int tick = 0;
            var bindings = new BTAssetBindings
            {
                CreateAction = key =>
                {
                    if (key == "tail")
                        return new ActionNode(_ => { seen.Add("T"); return NodeState.Success; });
                    return new ParallelWitness(() =>
                    {
                        seen.Add(key);
                        int completesAt = key == "2" && secondFinishesLater ? 4 : 2;
                        if (tick < completesAt) return NodeState.Running;
                        return key == "1" && firstFails ? NodeState.Failure : NodeState.Success;
                    }, () => seen.Add("C" + key));
                }
            };
            Assert.That(graph.TryBuildRuntimeTree(null, bindings, out var runtime, out var errors), Is.True,
                () => string.Join(", ", errors));
            runtime.Start();
            for (tick = 1; tick <= expectedTicks.Length; tick++)
            {
                seen.Clear();
                runtime.Tick(.1f);
                Assert.That(string.Concat(seen), Is.EqualTo(expectedTicks[tick - 1]), $"tick {tick}");
                Assert.That(runtime.CurrentState, Is.EqualTo(tick == expectedTicks.Length
                    ? firstFails ? NodeState.Failure : NodeState.Success
                    : NodeState.Running));
            }
            runtime.Stop();
        }

        [Test]
        public void OrdinaryParallelStillUpdatesAllRunningChildrenAndCompletesOnTheSameTick()
        {
            var graph = Asset("ordinary parallel", Node("parallel", BTNodeType.Parallel, "first", "second"),
                Action("first"), Action("second"));
            var visited = new List<string>();
            int tick = 0;
            var bindings = new BTAssetBindings
            {
                CreateAction = key => new ActionNode(_ =>
                {
                    visited.Add(key);
                    return tick < 2 ? NodeState.Running : NodeState.Success;
                })
            };
            Assert.That(graph.TryBuildRuntimeTree(null, bindings, out var runtime, out _), Is.True);
            runtime.Start();
            tick = 1;
            runtime.Tick(.1f);
            tick = 2;
            runtime.Tick(.1f);
            CollectionAssert.AreEqual(new[] { "first", "second", "first", "second" }, visited);
            Assert.That(runtime.CurrentState, Is.EqualTo(NodeState.Success));
        }

        private sealed class ParallelWitness : BTNode
        {
            private readonly System.Func<NodeState> run;
            private readonly System.Action abort;

            internal ParallelWitness(System.Func<NodeState> run, System.Action abort)
            {
                this.run = run;
                this.abort = abort;
            }

            protected override NodeState OnExecute(BTContext context) => run();
            protected override void OnAbort() => abort();
        }

        [Test]
        public void NestedDeferredParallelsAdvanceInOneActiveBranchOrder()
        {
            var outer = Node("outer", BTNodeType.Parallel, "A", "B", "nested");
            var inner = Node("nested", BTNodeType.Parallel, "C", "D");
            outer.DeferParallelCompletion = inner.DeferParallelCompletion = true;
            var graph = Asset("nested parallel",
                Node("root", BTNodeType.Sequence, "outer", "tail"), outer, inner,
                Action("A"), Action("B"), Action("C"), Action("D"), Action("tail"));
            int step = 0;
            var observed = new List<string>();
            var bindings = new BTAssetBindings
            {
                CreateAction = key => new ActionNode(_ =>
                {
                    observed.Add(key);
                    int completedAt = key == "A" ? 2 : 3;
                    return key == "tail" || step >= completedAt ? NodeState.Success : NodeState.Running;
                })
            };
            Assert.That(graph.TryBuildRuntimeTree(null, bindings, out var tree, out var errors), Is.True,
                () => string.Join(", ", errors));
            tree.Start();

            var expected = new[] { "ABCD", "ACD", "BC", "D", "", "tail" };
            for (step = 1; step <= expected.Length; step++)
            {
                observed.Clear();
                tree.Tick(1f);
                Assert.That(string.Concat(observed), Is.EqualTo(expected[step - 1]), $"step {step}");
                Assert.That(tree.CurrentState, Is.EqualTo(step == expected.Length ? NodeState.Success : NodeState.Running));
            }
            tree.Stop();
        }

        [Test]
        public void StoppingANestedDeferredParallelClearsItsBranchesExactlyOnce()
        {
            var outer = Node("outer", BTNodeType.Parallel, "first", "inner");
            var inner = Node("inner", BTNodeType.Parallel, "one", "two");
            outer.DeferParallelCompletion = inner.DeferParallelCompletion = true;
            var graph = Asset("parallel cancellation", outer, inner, Action("first"), Action("one"), Action("two"));
            int updates = 0;
            int stops = 0;
            var bindings = new BTAssetBindings
            {
                CreateAction = _ => new ParallelWitness(() => { updates++; return NodeState.Running; }, () => stops++)
            };
            Assert.That(graph.TryBuildRuntimeTree(null, bindings, out var tree, out _), Is.True);
            tree.Start();
            tree.Tick(1f);
            Assert.That(updates, Is.EqualTo(3));
            tree.Stop();
            tree.Stop();
            Assert.That(stops, Is.EqualTo(3));
            tree.Start();
            tree.Tick(1f);
            Assert.That(updates, Is.EqualTo(6));
            tree.Stop();
            Assert.That(stops, Is.EqualTo(6));
        }

        private BTTreeAsset Asset(string label, params BTNodeData[] nodes)
        {
            var asset = ScriptableObject.CreateInstance<BTTreeAsset>();
            asset.DisplayName = label;
            asset.RootNodeId = nodes[0].Id;
            foreach (var node in nodes) asset.AddNode(node);
            _assets.Add(asset);
            return asset;
        }

        private static BTNodeData Node(string id, BTNodeType type, params string[] children) => new()
        {
            Id = id, Name = id, Type = type, ChildIds = new List<string>(children)
        };

        private static BTNodeData Action(string id)
        {
            var node = Node(id, BTNodeType.Action);
            node.BindingKey = id;
            return node;
        }

        private sealed class RunningAction : BTNode
        {
            public int Updates { get; private set; }
            public int Aborts { get; private set; }
            protected override NodeState OnExecute(BTContext context) { Updates++; return NodeState.Running; }
            protected override void OnAbort() => Aborts++;
        }
    }
}
