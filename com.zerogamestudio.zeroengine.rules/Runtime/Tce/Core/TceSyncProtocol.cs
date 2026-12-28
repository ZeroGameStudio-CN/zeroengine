using System;
using UnityEngine;

namespace ZeroEngine.TCE
{
    /// <summary>Result of evaluating a condition against a synchronous stack-only <see cref="TceEventView"/>.</summary>
    public enum TceCheckResult : byte
    {
        /// <summary>The condition rejected synchronously without requiring a heap-owned context.</summary>
        Reject = 0,
        /// <summary>The condition passed synchronously without requiring a heap-owned context.</summary>
        Pass = 1,
        /// <summary>The condition requires a heap-owned context; trigger lazy single-shot materialization at this index.</summary>
        RequiresOwnedContext = 2
    }

    public delegate void TceViewTriggeredHandler(in TceEventView view);
    public delegate void TceExecutedViewHandler(in TceExecutionScope scope);

    /// <summary>
    /// Stack-only, read-only event facts for synchronous TCE dispatch.
    /// Cannot escape to heap objects, closures, or async continuations; call <see cref="Materialize()"/>
    /// to promote once into a genuine owned <see cref="TceEventContext"/> preserving exact identity.
    /// </summary>
    public readonly ref struct TceEventView
    {
        public TceEventView(
            long id,
            long rootId,
            long causeId,
            ITceActor targetActor,
            TceObjectRef subject,
            TceObjectRef target,
            TceObjectRef instigator,
            TceObjectRef emitter,
            object source,
            bool hasPosition,
            Vector3 position,
            bool hasDirection,
            Vector2 direction,
            bool hasNumericValue,
            float numericValue,
            TceEventContext existingContext = null)
        {
            Id = id;
            RootId = rootId != 0 ? rootId : id;
            CauseId = causeId;
            TargetActor = targetActor;
            Subject = subject;
            Target = target;
            Instigator = instigator;
            Emitter = emitter;
            Source = source;
            HasPosition = hasPosition;
            Position = position;
            HasDirection = hasDirection;
            Direction = direction;
            HasNumericValue = hasNumericValue;
            NumericValue = numericValue;
            ExistingContext = existingContext;
        }

        public long Id { get; }
        public long RootId { get; }
        public long CauseId { get; }
        public ITceActor TargetActor { get; }
        public TceObjectRef Subject { get; }
        public TceObjectRef Target { get; }
        public TceObjectRef Instigator { get; }
        public TceObjectRef Emitter { get; }
        public object Source { get; }
        public bool HasPosition { get; }
        public Vector3 Position { get; }
        public bool HasDirection { get; }
        public Vector2 Direction { get; }
        public bool HasNumericValue { get; }
        public float NumericValue { get; }
        public TceEventContext ExistingContext { get; }

        public bool TryGetSource<T>(out T value)
        {
            if (Source is T typed)
            {
                value = typed;
                return true;
            }
            value = default;
            return false;
        }

        /// <summary>
        /// Resolves the legacy <c>object</c> source for compatibility with <see cref="ITceCondition"/>,
        /// <see cref="ITceEffect"/>, and <see cref="TceRuntime.Executed"/>. Boxes a <see cref="NumericValueSource"/>
        /// only when no reference source was supplied and a numeric value is present.
        /// </summary>
        public object ResolveLegacySource()
        {
            if (Source != null)
                return Source;
            if (HasNumericValue)
                return new NumericValueSource(NumericValue);
            return null;
        }

        /// <summary>
        /// Materializes this view into an immutable heap-owned <see cref="TceEventContext"/> preserving
        /// exact <see cref="Id"/>, <see cref="RootId"/>, and <see cref="CauseId"/>. Never pooled.
        /// </summary>
        public TceEventContext Materialize()
        {
            if (ExistingContext != null)
                return ExistingContext;

            return new TceEventContext(
                Id,
                RootId,
                CauseId,
                Subject,
                Target,
                Instigator,
                Emitter,
                ResolveLegacySource(),
                HasPosition ? Position : (Vector3?)null,
                HasDirection ? Direction : (Vector2?)null);
        }

        /// <summary>
        /// Materializes this view with an explicit immutable payload snapshot while preserving
        /// exact <see cref="Id"/>, <see cref="RootId"/>, and <see cref="CauseId"/>. Never pooled.
        /// </summary>
        public TceEventContext Materialize(object materializedPayload)
        {
            if (ExistingContext != null && ReferenceEquals(ExistingContext.Payload, materializedPayload))
                return ExistingContext;

            return new TceEventContext(
                Id,
                RootId,
                CauseId,
                Subject,
                Target,
                Instigator,
                Emitter,
                materializedPayload,
                HasPosition ? Position : (Vector3?)null,
                HasDirection ? Direction : (Vector2?)null);
        }

        public static TceEventView Create(
            ITceActor targetActor,
            object source = null,
            TceObjectRef subject = default,
            TceObjectRef target = default,
            TceObjectRef instigator = default,
            TceObjectRef emitter = default,
            Vector3? position = null,
            Vector2? direction = null,
            TceEventContext cause = null)
        {
            long id = TceEventContext.AllocateId();
            return new TceEventView(
                id,
                cause?.RootId ?? id,
                cause?.Id ?? 0,
                targetActor,
                subject,
                target,
                instigator,
                emitter,
                source,
                position.HasValue,
                position ?? default,
                direction.HasValue,
                direction ?? default,
                hasNumericValue: false,
                numericValue: 0f,
                existingContext: null);
        }

        public static TceEventView Create(
            TceObjectRef subject,
            TceObjectRef target,
            TceObjectRef instigator,
            TceObjectRef emitter,
            object source = null,
            bool hasPosition = false,
            Vector3 position = default,
            bool hasDirection = false,
            Vector2 direction = default,
            long causeRootId = 0,
            long causeId = 0,
            ITceActor targetActor = null)
        {
            long id = TceEventContext.AllocateId();
            return new TceEventView(
                id,
                causeRootId != 0 ? causeRootId : id,
                causeId,
                targetActor,
                subject,
                target,
                instigator,
                emitter,
                source,
                hasPosition,
                position,
                hasDirection,
                direction,
                hasNumericValue: false,
                numericValue: 0f,
                existingContext: null);
        }

        public static TceEventView CreateChild(
            in TceEventView cause,
            ITceActor targetActor,
            object source = null,
            TceObjectRef subject = default,
            TceObjectRef target = default,
            TceObjectRef instigator = default,
            TceObjectRef emitter = default,
            Vector3? position = null,
            Vector2? direction = null)
        {
            long id = TceEventContext.AllocateId();
            return new TceEventView(
                id,
                cause.RootId != 0 ? cause.RootId : id,
                cause.Id,
                targetActor,
                subject,
                target,
                instigator,
                emitter,
                source,
                position.HasValue,
                position ?? default,
                direction.HasValue,
                direction ?? default,
                hasNumericValue: false,
                numericValue: 0f,
                existingContext: null);
        }

        public static TceEventView CreateNumeric(
            ITceActor targetActor,
            float numericValue,
            object source = null,
            TceObjectRef subject = default,
            TceObjectRef target = default,
            TceObjectRef instigator = default,
            TceObjectRef emitter = default,
            TceEventContext cause = null)
        {
            long id = TceEventContext.AllocateId();
            return new TceEventView(
                id,
                cause?.RootId ?? id,
                cause?.Id ?? 0,
                targetActor,
                subject,
                target,
                instigator,
                emitter,
                source,
                hasPosition: false,
                position: default,
                hasDirection: false,
                direction: default,
                hasNumericValue: true,
                numericValue: numericValue,
                existingContext: null);
        }

        public static TceEventView FromContext(TceEventContext context, ITceActor targetActor = null)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            return new TceEventView(
                context.Id,
                context.RootId,
                context.CauseId,
                targetActor,
                context.Subject,
                context.Target,
                context.Instigator,
                context.Emitter,
                context.Payload,
                context.Position.HasValue,
                context.Position ?? default,
                context.Direction.HasValue,
                context.Direction ?? default,
                hasNumericValue: false,
                numericValue: 0f,
                existingContext: context);
        }
    }

    /// <summary>
    /// Typed stack-only event view carrying inline value-type domain facts without boxing.
    /// </summary>
    public readonly ref struct TceEventView<TFacts> where TFacts : struct
    {
        public readonly TceEventView Base;
        public readonly TFacts Facts;

        public TceEventView(in TceEventView baseView, in TFacts facts)
        {
            Base = baseView;
            Facts = facts;
        }

        public long Id => Base.Id;
        public long RootId => Base.RootId;
        public long CauseId => Base.CauseId;
        public ITceActor TargetActor => Base.TargetActor;
        public TceObjectRef Subject => Base.Subject;
        public TceObjectRef Target => Base.Target;
        public TceObjectRef Instigator => Base.Instigator;
        public TceObjectRef Emitter => Base.Emitter;
        public object Source => Base.Source;
        public bool HasPosition => Base.HasPosition;
        public Vector3 Position => Base.Position;
        public bool HasDirection => Base.HasDirection;
        public Vector2 Direction => Base.Direction;

        public TceEventContext Materialize(Func<TFacts, object> materializePayload = null)
        {
            if (Base.ExistingContext != null)
                return Base.ExistingContext;

            object payload = materializePayload != null
                ? materializePayload(Facts)
                : (Base.Source ?? (object)Facts);
            return Base.Materialize(payload);
        }

        public static TceEventView<TFacts> Create(
            ITceActor targetActor,
            in TFacts facts,
            object source = null,
            TceObjectRef subject = default,
            TceObjectRef target = default,
            TceObjectRef instigator = default,
            TceObjectRef emitter = default,
            Vector3? position = null,
            Vector2? direction = null,
            TceEventContext cause = null)
        {
            var baseView = TceEventView.Create(
                targetActor,
                source,
                subject,
                target,
                instigator,
                emitter,
                position,
                direction,
                cause);
            return new TceEventView<TFacts>(in baseView, in facts);
        }
    }

    /// <summary>
    /// Stack-only synchronous execution scope. Cannot escape to async continuations;
    /// call <see cref="Materialize(Func{bool})"/> to capture a genuine owned <see cref="TceExecutionContext"/>
    /// preserving exact execution and event identity.
    /// </summary>
    public readonly ref struct TceExecutionScope
    {
        private readonly Func<bool> isCurrent;

        public readonly TceEventView Event;

        public TceExecutionScope(
            long id,
            long parentExecutionId,
            TceInstallationContext installation,
            in TceEventView eventView,
            Func<bool> isCurrent = null)
        {
            Id = id;
            ParentExecutionId = parentExecutionId;
            Installation = installation;
            Event = eventView;
            this.isCurrent = isCurrent;
        }

        public long Id { get; }
        public long ParentExecutionId { get; }
        public TceInstallationContext Installation { get; }
        public bool IsCurrent => isCurrent == null || isCurrent();

        public static TceExecutionScope Create(
            TceInstallationContext installation,
            in TceEventView eventView,
            Func<bool> isCurrent = null,
            long parentExecutionId = 0)
        {
            return new TceExecutionScope(
                TceExecutionContext.AllocateId(),
                parentExecutionId,
                installation,
                in eventView,
                isCurrent);
        }

        public TceExecutionContext Materialize(Func<bool> ownedIsCurrent = null) =>
            Materialize(Installation, Event.Materialize(), ownedIsCurrent);

        public TceExecutionContext Materialize(TceEventContext materializedEvent, Func<bool> ownedIsCurrent = null) =>
            Materialize(Installation, materializedEvent, ownedIsCurrent);

        public TceExecutionContext Materialize(
            TceInstallationContext installation,
            TceEventContext materializedEvent,
            Func<bool> ownedIsCurrent = null)
        {
            if (installation == null) throw new ArgumentNullException(nameof(installation));
            if (materializedEvent == null) throw new ArgumentNullException(nameof(materializedEvent));
            return new TceExecutionContext(
                Id,
                installation,
                materializedEvent,
                ownedIsCurrent ?? isCurrent,
                ParentExecutionId);
        }
    }

    /// <summary>
    /// Typed stack-only synchronous execution scope carrying inline value-type domain facts without boxing.
    /// </summary>
    public readonly ref struct TceExecutionScope<TFacts> where TFacts : struct
    {
        public readonly TceExecutionScope Base;
        public readonly TFacts Facts;

        public TceExecutionScope(in TceExecutionScope baseScope, in TFacts facts)
        {
            Base = baseScope;
            Facts = facts;
        }

        public long Id => Base.Id;
        public long ParentExecutionId => Base.ParentExecutionId;
        public TceInstallationContext Installation => Base.Installation;
        public bool IsCurrent => Base.IsCurrent;
        public TceEventView<TFacts> Event => new TceEventView<TFacts>(in Base.Event, in Facts);

        public TceExecutionContext Materialize(
            Func<TFacts, object> materializePayload = null,
            Func<bool> ownedIsCurrent = null)
        {
            var eventView = new TceEventView<TFacts>(in Base.Event, in Facts);
            return Base.Materialize(eventView.Materialize(materializePayload), ownedIsCurrent);
        }
    }

    /// <summary>Optional zero-allocation trigger ingress carrying a stack-only <see cref="TceEventView"/>.</summary>
    public interface ITceViewTrigger : ITceTrigger
    {
        event TceViewTriggeredHandler TriggeredView;
    }

    /// <summary>Optional zero-allocation synchronous condition evaluated against <see cref="TceEventView"/>.</summary>
    public interface ITceViewCondition : ITceCondition
    {
        TceCheckResult CheckView(in TceEventView view);
    }

    /// <summary>Optional zero-boxing synchronous condition evaluated against typed <see cref="TceEventView{TFacts}"/>.</summary>
    public interface ITceViewCondition<TFacts> : ITceCondition where TFacts : struct
    {
        TceCheckResult CheckView(in TceEventView<TFacts> view);
    }

    /// <summary>Optional zero-allocation synchronous effect evaluated against <see cref="TceExecutionScope"/>.</summary>
    public interface ITceSyncEffect : ITceEffect
    {
        bool CanExecuteSync(in TceEventView view);
        void ExecuteSync(in TceExecutionScope scope);
    }

    /// <summary>Optional zero-boxing synchronous effect evaluated against typed <see cref="TceExecutionScope{TFacts}"/>.</summary>
    public interface ITceSyncEffect<TFacts> : ITceEffect where TFacts : struct
    {
        bool CanExecuteSync(in TceEventView<TFacts> view);
        void ExecuteSync(in TceExecutionScope<TFacts> scope);
    }

    /// <summary>Optional zero-allocation observer notified immediately after all conditions pass.</summary>
    public interface ITceViewExecutionAcceptedObserver : ITceExecutionAcceptedObserver
    {
        void OnExecutionAcceptedView(in TceEventView view);
    }

    /// <summary>Optional zero-allocation observer notified immediately after all effects complete.</summary>
    public interface ITceViewExecutionObserver : ITceExecutionObserver
    {
        void OnExecutedView(in TceExecutionScope scope);
    }
}
