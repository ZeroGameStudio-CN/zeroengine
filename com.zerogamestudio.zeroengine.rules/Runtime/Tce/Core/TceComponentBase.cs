using System;

namespace ZeroEngine.TCE
{
    public sealed class TceComponentContext
    {
        public TceComponentContext(TceRuntime runtime, TceGraph graph, ITceActor owner, object installSource, ITceClock clock)
            : this(runtime, graph, owner, installSource, clock, null)
        {
        }

        public TceComponentContext(TceRuntime runtime, TceGraph graph, ITceActor owner, object installSource,
            ITceClock clock, ITceLifetimeProvider lifetime)
        {
            Runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            Graph = graph ?? throw new ArgumentNullException(nameof(graph));
            Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            InstallSource = installSource;
            Clock = clock ?? new TceActorClock(owner);
            Lifetime = lifetime;
        }

        public TceRuntime Runtime { get; }
        public TceGraph Graph { get; }
        public ITceActor Owner { get; }
        public object InstallSource { get; }
        public ITceClock Clock { get; }
        public ITceLifetimeProvider Lifetime { get; }
        public ITceStateStore State => (InstallSource as ITceStateSource)?.State ?? (Owner as ITceStateSource)?.State;

        public bool TryGetLifetimeSnapshot(out TceLifetimeSnapshot snapshot)
        {
            if (Lifetime != null && Lifetime.TryGetSnapshot(out snapshot))
                return true;
            snapshot = default;
            return false;
        }
    }

    public interface ITceComponent
    {
        void Initialize(TceComponentContext context, TceComponentData data);
        void OnBeforeInstall();
        void OnInstall();
        void OnUninstall();
    }

    public interface ITceTrigger : ITceComponent
    {
        event Action<ITceActor, object> Triggered;
    }

    public interface ITceCondition : ITceComponent
    {
        bool Check(ITceActor target, object source);
    }

    public interface ITceEffect : ITceComponent
    {
        void Execute(ITceActor target, object source);
    }

    public interface ITceExecutionAcceptedObserver : ITceComponent
    {
        void OnExecutionAccepted(ITceActor target, object source);
    }

    public interface ITceExecutionObserver : ITceComponent
    {
        void OnExecuted(ITceActor target, object source);
    }

    public abstract class TceComponent<TData> : ITceComponent where TData : TceComponentData
    {
        protected TceComponentContext Context { get; private set; }
        protected TData Data { get; private set; }

        public void Initialize(TceComponentContext context, TceComponentData data)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Data = data as TData ?? throw new ArgumentException($"Expected {typeof(TData).Name}, got {data?.GetType().Name ?? "null"}.");
        }

        public virtual void OnBeforeInstall()
        {
        }

        public virtual void OnInstall()
        {
        }

        public virtual void OnUninstall()
        {
        }
    }

    public abstract class TceTrigger<TData> : TceComponent<TData>, ITceViewTrigger where TData : TceTriggerData
    {
        public event Action<ITceActor, object> Triggered;
        public event TceViewTriggeredHandler TriggeredView;

        protected void Trigger(ITceActor target, object source = null)
        {
            if (target == null || !target.IsAlive)
                return;

            var viewHandler = TriggeredView;
            if (viewHandler != null)
            {
                var view = TceEventView.Create(target, source);
                viewHandler(in view);
            }

            Triggered?.Invoke(target, source);
        }

        protected void TriggerView(in TceEventView view)
        {
            if (view.TargetActor == null || !view.TargetActor.IsAlive)
                return;

            TriggeredView?.Invoke(in view);

            var legacy = Triggered;
            if (legacy != null)
                legacy(view.TargetActor, view.ResolveLegacySource());
        }

        protected void TriggerNumeric(ITceActor target, float numericValue, object source = null)
        {
            if (target == null || !target.IsAlive)
                return;

            var view = TceEventView.CreateNumeric(target, numericValue, source);
            TriggerView(in view);
        }
    }

    public abstract class TceCondition<TData> : TceComponent<TData>, ITceCondition where TData : TceConditionData
    {
        public virtual bool Check(ITceActor target, object source)
        {
            return true;
        }
    }

    public abstract class TceEffect<TData> : TceComponent<TData>, ITceEffect where TData : TceEffectData
    {
        public virtual void Execute(ITceActor target, object source)
        {
        }

        protected ITceActor ResolveTarget(ITceActor triggerTarget, object source)
        {
            return Data.Target switch
            {
                TceTargetMode.FromTrigger => triggerTarget,
                TceTargetMode.Self => Context.Owner,
                TceTargetMode.Source => source as ITceActor ?? triggerTarget,
                _ => triggerTarget
            };
        }
    }
}
