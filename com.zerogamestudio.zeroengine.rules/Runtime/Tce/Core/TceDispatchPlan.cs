using System;
using System.Collections.Generic;

namespace ZeroEngine.TCE
{
    /// <summary>
    /// Install-time compiled dispatch plan separating static sync/view capability checks from per-trigger execution.
    /// Reusable by both <see cref="TceRuntime"/> and external domain adapters.
    /// </summary>
    public sealed class TceDispatchPlan
    {
        public readonly struct ConditionStep
        {
            public readonly ITceCondition Legacy;
            public readonly ITceViewCondition View;

            public ConditionStep(ITceCondition condition)
            {
                Legacy = condition;
                View = condition as ITceViewCondition;
            }
        }

        public readonly struct EffectStep
        {
            public readonly ITceEffect Legacy;
            public readonly ITceSyncEffect Sync;

            public EffectStep(ITceEffect effect)
            {
                Legacy = effect;
                Sync = effect as ITceSyncEffect;
            }
        }

        public readonly struct AcceptedObserverStep
        {
            public readonly ITceExecutionAcceptedObserver Legacy;
            public readonly ITceViewExecutionAcceptedObserver View;

            public AcceptedObserverStep(ITceExecutionAcceptedObserver observer)
            {
                Legacy = observer;
                View = observer as ITceViewExecutionAcceptedObserver;
            }
        }

        public readonly struct ExecutedObserverStep
        {
            public readonly ITceExecutionObserver Legacy;
            public readonly ITceViewExecutionObserver View;

            public ExecutedObserverStep(ITceExecutionObserver observer)
            {
                Legacy = observer;
                View = observer as ITceViewExecutionObserver;
            }
        }

        internal readonly ConditionStep[] Conditions;
        internal readonly EffectStep[] Effects;
        internal readonly AcceptedObserverStep[] AcceptedObservers;
        internal readonly ExecutedObserverStep[] ExecutedObservers;

        private TceDispatchPlan(
            ConditionStep[] conditions,
            EffectStep[] effects,
            AcceptedObserverStep[] acceptedObservers,
            ExecutedObserverStep[] executedObservers,
            int firstLegacyConditionIndex,
            bool allEffectsSupportSync,
            bool allAcceptedObserversSupportView,
            bool allExecutedObserversSupportView)
        {
            Conditions = conditions;
            Effects = effects;
            AcceptedObservers = acceptedObservers;
            ExecutedObservers = executedObservers;
            FirstLegacyConditionIndex = firstLegacyConditionIndex;
            AllConditionsSupportView = firstLegacyConditionIndex < 0;
            AllEffectsSupportSync = allEffectsSupportSync;
            AllAcceptedObserversSupportView = allAcceptedObserversSupportView;
            AllExecutedObserversSupportView = allExecutedObserversSupportView;
            SupportsFullSyncViewPath = AllConditionsSupportView && AllEffectsSupportSync
                && AllAcceptedObserversSupportView && AllExecutedObserversSupportView;
        }

        public int ConditionCount => Conditions.Length;
        public int EffectCount => Effects.Length;
        public int AcceptedObserverCount => AcceptedObservers.Length;
        public int ExecutedObserverCount => ExecutedObservers.Length;
        public int FirstLegacyConditionIndex { get; }
        public bool AllConditionsSupportView { get; }
        public bool AllEffectsSupportSync { get; }
        public bool AllAcceptedObserversSupportView { get; }
        public bool AllExecutedObserversSupportView { get; }
        public bool SupportsFullSyncViewPath { get; }

        public static TceDispatchPlan Build(
            IReadOnlyList<ITceCondition> conditions,
            IReadOnlyList<ITceEffect> effects,
            IReadOnlyList<ITceExecutionAcceptedObserver> acceptedObservers = null,
            IReadOnlyList<ITceExecutionObserver> executedObservers = null)
        {
            int condCount = conditions?.Count ?? 0;
            var condSteps = condCount > 0 ? new ConditionStep[condCount] : Array.Empty<ConditionStep>();
            int firstLegacyCondition = -1;
            for (int i = 0; i < condCount; i++)
            {
                var step = new ConditionStep(conditions[i]);
                condSteps[i] = step;
                if (firstLegacyCondition < 0 && step.View == null)
                    firstLegacyCondition = i;
            }

            int effectCount = effects?.Count ?? 0;
            var effectSteps = effectCount > 0 ? new EffectStep[effectCount] : Array.Empty<EffectStep>();
            bool allEffectsSync = true;
            for (int i = 0; i < effectCount; i++)
            {
                var step = new EffectStep(effects[i]);
                effectSteps[i] = step;
                if (step.Sync == null)
                    allEffectsSync = false;
            }

            int accCount = acceptedObservers?.Count ?? 0;
            var accSteps = accCount > 0 ? new AcceptedObserverStep[accCount] : Array.Empty<AcceptedObserverStep>();
            bool allAcceptedView = true;
            for (int i = 0; i < accCount; i++)
            {
                var step = new AcceptedObserverStep(acceptedObservers[i]);
                accSteps[i] = step;
                if (step.View == null)
                    allAcceptedView = false;
            }

            int execCount = executedObservers?.Count ?? 0;
            var execSteps = execCount > 0 ? new ExecutedObserverStep[execCount] : Array.Empty<ExecutedObserverStep>();
            bool allExecutedView = true;
            for (int i = 0; i < execCount; i++)
            {
                var step = new ExecutedObserverStep(executedObservers[i]);
                execSteps[i] = step;
                if (step.View == null)
                    allExecutedView = false;
            }

            return new TceDispatchPlan(
                condSteps,
                effectSteps,
                accSteps,
                execSteps,
                firstLegacyCondition,
                allEffectsSync,
                allAcceptedView,
                allExecutedView);
        }
    }
}
