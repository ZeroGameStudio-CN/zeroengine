using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace ZeroEngine.TCE
{
    public sealed class TceRuntime
    {
        private sealed class Installation
        {
            public readonly List<ITceTrigger> Triggers;
            public readonly List<ITceCondition> Conditions;
            public readonly List<ITceEffect> Effects;
            public readonly List<ITceComponent> Components;
            public readonly List<ITceExecutionAcceptedObserver> AcceptedObservers = new();
            public readonly List<ITceExecutionObserver> ExecutionObservers = new();
            public TceDispatchPlan Plan;
            public Action<ITceActor, object> LegacyTriggerHandler;
            public TceViewTriggeredHandler ViewTriggerHandler;
            public Func<bool> IsCurrentDelegate;
            public bool Released;

            public Installation(int triggerCount, int conditionCount, int effectCount)
            {
                Triggers = new List<ITceTrigger>(triggerCount);
                Conditions = new List<ITceCondition>(conditionCount);
                Effects = new List<ITceEffect>(effectCount);
                Components = new List<ITceComponent>(triggerCount + conditionCount + effectCount);
            }
        }

        private Installation current;

        public event Action<ITceActor, object> Executed;
        public event TceExecutedViewHandler ExecutedView;

        /// <summary>The install-time compiled dispatch plan for the active installation, or null if uninstalled.</summary>
        public TceDispatchPlan CurrentPlan => current != null && !current.Released ? current.Plan : null;

        public void Install(object source, ITceActor owner, TceGraph graph, ITceClock clock = null) =>
            Install(source, owner, graph, clock, lifetime: null);

        public void Install(object source, ITceActor owner, TceGraph graph, ITceClock clock, ITceLifetimeProvider lifetime)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            if (graph == null) throw new ArgumentNullException(nameof(graph));

            var installation = new Installation(graph.Triggers.Count, graph.Conditions.Count, graph.Effects.Count);
            var previous = current;
            // Reserve this request before callbacks: a newer Install/Uninstall wins.
            current = installation;
            try
            {
                Release(previous);
                if (!IsCurrent(installation)) return;

                var context = new TceComponentContext(this, graph, owner, source, clock, lifetime);
                if (!CreateComponents(graph.Conditions, context, installation, installation.Conditions)
                    || !CreateComponents(graph.Effects, context, installation, installation.Effects)
                    || !CreateTriggersOrdered(graph.Triggers, context, installation, installation.Triggers)) return;

                installation.Plan = TceDispatchPlan.Build(
                    installation.Conditions,
                    installation.Effects,
                    installation.AcceptedObservers,
                    installation.ExecutionObservers);

                foreach (ITceComponent component in installation.Components)
                {
                    component.OnBeforeInstall();
                    if (!IsCurrent(installation)) return;
                }

                installation.IsCurrentDelegate = () => IsCurrent(installation);
                installation.ViewTriggerHandler = (in TceEventView view) => HandleTriggeredView(installation, in view);
                installation.LegacyTriggerHandler = (target, triggerSource) => HandleTriggeredLegacy(installation, target, triggerSource);

                for (int i = 0; i < installation.Triggers.Count; i++)
                {
                    ITceTrigger trigger = installation.Triggers[i];
                    if (trigger is ITceViewTrigger viewTrigger)
                        viewTrigger.TriggeredView += installation.ViewTriggerHandler;
                    else
                        trigger.Triggered += installation.LegacyTriggerHandler;

                    if (!IsCurrent(installation)) return;
                }

                foreach (ITceComponent component in installation.Components)
                {
                    component.OnInstall();
                    if (!IsCurrent(installation)) return;
                }
            }
            catch (Exception error)
            {
                if (ReferenceEquals(current, installation)) current = null;
                try { Release(installation); }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("TCE installation and its cleanup failed.", error, cleanupError);
                }
                throw;
            }
        }

        public void Uninstall()
        {
            var installation = current;
            current = null;
            Release(installation);
        }

        /// <summary>
        /// Dispatches a synchronous stack-only <see cref="TceEventView"/> through the active installation's
        /// compiled <see cref="TceDispatchPlan"/> without allocating per-trigger context objects when components
        /// support the view/sync protocol.
        /// </summary>
        public void DispatchView(in TceEventView view)
        {
            var installation = current;
            if (installation == null || installation.Released) return;
            HandleTriggeredView(installation, in view);
        }

        /// <summary>
        /// Dispatches a typed synchronous <see cref="TceEventView{TFacts}"/> without boxing value-type facts.
        /// Components implementing <see cref="ITceViewCondition{TFacts}"/> or <see cref="ITceSyncEffect{TFacts}"/>
        /// receive the typed view directly; legacy components lazily materialize the legacy source once on demand.
        /// </summary>
        public void DispatchView<TFacts>(in TceEventView<TFacts> view, Func<TFacts, object> materializeLegacySource = null)
            where TFacts : struct
        {
            var installation = current;
            if (installation == null || installation.Released) return;
            HandleTriggeredTypedView(installation, in view, materializeLegacySource);
        }

        private bool IsCurrent(Installation installation) => ReferenceEquals(current, installation) && !installation.Released;

        private static void Release(Installation installation)
        {
            if (installation == null || installation.Released) return;
            installation.Released = true;
            List<Exception> errors = null;
            for (int i = 0; i < installation.Triggers.Count; i++)
            {
                ITceTrigger trigger = installation.Triggers[i];
                try
                {
                    if (trigger is ITceViewTrigger viewTrigger)
                        viewTrigger.TriggeredView -= installation.ViewTriggerHandler;
                    else
                        trigger.Triggered -= installation.LegacyTriggerHandler;
                }
                catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
            }
            for (int i = installation.Components.Count - 1; i >= 0; i--)
            {
                try { installation.Components[i].OnUninstall(); }
                catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
            }
            installation.Triggers.Clear();
            installation.Conditions.Clear();
            installation.Effects.Clear();
            installation.Components.Clear();
            installation.AcceptedObservers.Clear();
            installation.ExecutionObservers.Clear();
            installation.Plan = null;
            installation.LegacyTriggerHandler = null;
            installation.ViewTriggerHandler = null;
            installation.IsCurrentDelegate = null;
            if (errors?.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
            if (errors?.Count > 1) throw new AggregateException("TCE component cleanup failed.", errors);
        }

        private void HandleTriggeredLegacy(Installation installation, ITceActor target, object source)
        {
            if (!IsCurrent(installation)) return;
            var view = TceEventView.Create(target, source);
            HandleTriggeredView(installation, in view);
        }

        private void HandleTriggeredView(Installation installation, in TceEventView view)
        {
            if (!IsCurrent(installation)) return;
            TceDispatchPlan plan = installation.Plan;
            if (plan == null) return;

            object legacySource = null;
            bool hasLegacySource = false;

            // Ordered condition evaluation: never re-evaluates conditions 0..i-1 if index i triggers fallback.
            var conditionSteps = plan.Conditions;
            for (int i = 0; i < conditionSteps.Length; i++)
            {
                ref readonly var step = ref conditionSteps[i];
                if (step.View != null)
                {
                    TceCheckResult result = step.View.CheckView(in view);
                    if (!IsCurrent(installation)) return;
                    if (result == TceCheckResult.Reject) return;
                    if (result == TceCheckResult.Pass) continue;
                }

                if (!hasLegacySource)
                {
                    legacySource = view.ResolveLegacySource();
                    hasLegacySource = true;
                }

                bool accepted = step.Legacy.Check(view.TargetActor, legacySource);
                if (!IsCurrent(installation) || !accepted) return;
            }

            var acceptedSteps = plan.AcceptedObservers;
            for (int i = 0; i < acceptedSteps.Length; i++)
            {
                ref readonly var step = ref acceptedSteps[i];
                if (step.View != null)
                {
                    step.View.OnExecutionAcceptedView(in view);
                }
                else
                {
                    if (!hasLegacySource)
                    {
                        legacySource = view.ResolveLegacySource();
                        hasLegacySource = true;
                    }
                    step.Legacy.OnExecutionAccepted(view.TargetActor, legacySource);
                }
                if (!IsCurrent(installation)) return;
            }

            var scope = TceExecutionScope.Create(null, in view, installation.IsCurrentDelegate);

            var effectSteps = plan.Effects;
            for (int i = 0; i < effectSteps.Length; i++)
            {
                ref readonly var step = ref effectSteps[i];
                if (step.Sync != null && step.Sync.CanExecuteSync(in view))
                {
                    step.Sync.ExecuteSync(in scope);
                }
                else
                {
                    if (!hasLegacySource)
                    {
                        legacySource = view.ResolveLegacySource();
                        hasLegacySource = true;
                    }
                    step.Legacy.Execute(view.TargetActor, legacySource);
                }
                if (!IsCurrent(installation)) return;
            }

            var executedSteps = plan.ExecutedObservers;
            for (int i = 0; i < executedSteps.Length; i++)
            {
                ref readonly var step = ref executedSteps[i];
                if (step.View != null)
                {
                    step.View.OnExecutedView(in scope);
                }
                else
                {
                    if (!hasLegacySource)
                    {
                        legacySource = view.ResolveLegacySource();
                        hasLegacySource = true;
                    }
                    step.Legacy.OnExecuted(view.TargetActor, legacySource);
                }
                if (!IsCurrent(installation)) return;
            }

            ExecutedView?.Invoke(in scope);

            var legacyExecuted = Executed;
            if (legacyExecuted != null)
            {
                if (!hasLegacySource)
                {
                    legacySource = view.ResolveLegacySource();
                    hasLegacySource = true;
                }
                legacyExecuted(view.TargetActor, legacySource);
            }
        }

        private void HandleTriggeredTypedView<TFacts>(
            Installation installation,
            in TceEventView<TFacts> view,
            Func<TFacts, object> materializeLegacySource)
            where TFacts : struct
        {
            if (!IsCurrent(installation)) return;
            TceDispatchPlan plan = installation.Plan;
            if (plan == null) return;

            object legacySource = null;
            bool hasLegacySource = false;

            var conditionSteps = plan.Conditions;
            for (int i = 0; i < conditionSteps.Length; i++)
            {
                ref readonly var step = ref conditionSteps[i];
                if (step.Legacy is ITceViewCondition<TFacts> typedCondition)
                {
                    TceCheckResult result = typedCondition.CheckView(in view);
                    if (!IsCurrent(installation)) return;
                    if (result == TceCheckResult.Reject) return;
                    if (result == TceCheckResult.Pass) continue;
                }
                else if (step.View != null)
                {
                    TceCheckResult result = step.View.CheckView(in view.Base);
                    if (!IsCurrent(installation)) return;
                    if (result == TceCheckResult.Reject) return;
                    if (result == TceCheckResult.Pass) continue;
                }

                if (!hasLegacySource)
                {
                    legacySource = ResolveTypedLegacySource(in view, materializeLegacySource);
                    hasLegacySource = true;
                }

                bool accepted = step.Legacy.Check(view.TargetActor, legacySource);
                if (!IsCurrent(installation) || !accepted) return;
            }

            var acceptedSteps = plan.AcceptedObservers;
            for (int i = 0; i < acceptedSteps.Length; i++)
            {
                ref readonly var step = ref acceptedSteps[i];
                if (step.View != null)
                {
                    step.View.OnExecutionAcceptedView(in view.Base);
                }
                else
                {
                    if (!hasLegacySource)
                    {
                        legacySource = ResolveTypedLegacySource(in view, materializeLegacySource);
                        hasLegacySource = true;
                    }
                    step.Legacy.OnExecutionAccepted(view.TargetActor, legacySource);
                }
                if (!IsCurrent(installation)) return;
            }

            var baseScope = TceExecutionScope.Create(null, in view.Base, installation.IsCurrentDelegate);
            var typedScope = new TceExecutionScope<TFacts>(in baseScope, in view.Facts);

            var effectSteps = plan.Effects;
            for (int i = 0; i < effectSteps.Length; i++)
            {
                ref readonly var step = ref effectSteps[i];
                if (step.Legacy is ITceSyncEffect<TFacts> typedEffect && typedEffect.CanExecuteSync(in view))
                {
                    typedEffect.ExecuteSync(in typedScope);
                }
                else if (step.Sync != null && step.Sync.CanExecuteSync(in view.Base))
                {
                    step.Sync.ExecuteSync(in baseScope);
                }
                else
                {
                    if (!hasLegacySource)
                    {
                        legacySource = ResolveTypedLegacySource(in view, materializeLegacySource);
                        hasLegacySource = true;
                    }
                    step.Legacy.Execute(view.TargetActor, legacySource);
                }
                if (!IsCurrent(installation)) return;
            }

            var executedSteps = plan.ExecutedObservers;
            for (int i = 0; i < executedSteps.Length; i++)
            {
                ref readonly var step = ref executedSteps[i];
                if (step.View != null)
                {
                    step.View.OnExecutedView(in baseScope);
                }
                else
                {
                    if (!hasLegacySource)
                    {
                        legacySource = ResolveTypedLegacySource(in view, materializeLegacySource);
                        hasLegacySource = true;
                    }
                    step.Legacy.OnExecuted(view.TargetActor, legacySource);
                }
                if (!IsCurrent(installation)) return;
            }

            ExecutedView?.Invoke(in baseScope);

            var legacyExecuted = Executed;
            if (legacyExecuted != null)
            {
                if (!hasLegacySource)
                {
                    legacySource = ResolveTypedLegacySource(in view, materializeLegacySource);
                    hasLegacySource = true;
                }
                legacyExecuted(view.TargetActor, legacySource);
            }
        }

        private static object ResolveTypedLegacySource<TFacts>(
            in TceEventView<TFacts> view,
            Func<TFacts, object> materializeLegacySource) where TFacts : struct
        {
            if (materializeLegacySource != null)
                return materializeLegacySource(view.Facts);
            if (view.Base.Source != null)
                return view.Base.Source;
            return view.Facts;
        }

        private bool CreateTriggersOrdered(
            IReadOnlyList<TceTriggerData> triggers,
            TceComponentContext context,
            Installation installation,
            List<ITceTrigger> destination)
        {
            int count = triggers.Count;
            if (count == 0)
                return true;

            // Stable descending sort by Order without LINQ allocations or mutating the shared TceGraph.
            Span<int> orderedIndices = count <= 64 ? stackalloc int[count] : new int[count];
            int validCount = 0;
            for (int i = 0; i < count; i++)
            {
                TceTriggerData item = triggers[i];
                if (item == null)
                    continue;

                int order = item.Order;
                int insertAt = validCount;
                while (insertAt > 0 && triggers[orderedIndices[insertAt - 1]].Order < order)
                {
                    orderedIndices[insertAt] = orderedIndices[insertAt - 1];
                    insertAt--;
                }
                orderedIndices[insertAt] = i;
                validCount++;
            }

            for (int i = 0; i < validCount; i++)
            {
                if (!CreateSingleComponent(triggers[orderedIndices[i]], context, installation, destination))
                    return false;
            }

            return true;
        }

        private bool CreateComponents<TData, TComponent>(
            IReadOnlyList<TData> dataItems,
            TceComponentContext context,
            Installation installation,
            List<TComponent> destination)
            where TData : TceComponentData
            where TComponent : ITceComponent
        {
            int count = dataItems.Count;
            for (int i = 0; i < count; i++)
            {
                TData data = dataItems[i];
                if (data == null)
                    continue;

                if (!CreateSingleComponent(data, context, installation, destination))
                    return false;
            }
            return true;
        }

        private bool CreateSingleComponent<TData, TComponent>(
            TData data,
            TceComponentContext context,
            Installation installation,
            List<TComponent> destination)
            where TData : TceComponentData
            where TComponent : ITceComponent
        {
            if (!typeof(TComponent).IsAssignableFrom(data.RuntimeType))
                throw new InvalidOperationException($"{data.RuntimeType.FullName} is not a {typeof(TComponent).Name}.");

            var component = (TComponent)Activator.CreateInstance(data.RuntimeType);
            installation.Components.Add(component);
            component.Initialize(context, data);
            if (!IsCurrent(installation)) return false;
            destination.Add(component);

            if (component is ITceExecutionAcceptedObserver acceptedObserver)
                installation.AcceptedObservers.Add(acceptedObserver);

            if (component is ITceExecutionObserver executionObserver)
                installation.ExecutionObservers.Add(executionObserver);

            return true;
        }
    }
}
