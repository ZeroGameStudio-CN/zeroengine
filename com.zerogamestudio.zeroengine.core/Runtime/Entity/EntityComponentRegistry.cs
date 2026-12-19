using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ZeroEngine.Entity
{
    /// <summary>
    /// Optional tick contract for components hosted inside <see cref="EntityComponentRegistry{TBase}"/>.
    /// </summary>
    public interface IEntityTickableComponent
    {
        void LogicUpdate();
        void PhysicUpdate();
    }

    /// <summary>
    /// Type-keyed component registry and capability lookup container for an entity host.
    /// Preserves deterministic registration order for tick pumps, uses reference identity
    /// for list synchronization, and safely handles mutations during iteration without per-tick allocation.
    /// </summary>
    public sealed class EntityComponentRegistry<TBase> where TBase : class
    {
        private readonly Dictionary<Type, TBase> _byType = new Dictionary<Type, TBase>();
        private readonly ReadOnlyDictionary<Type, TBase> _readOnlyByType;
        private readonly List<TBase> _ordered = new List<TBase>();
        private readonly LiveComponentView _allView;
        private int _iterationDepth;
        private bool _hasTombstones;

        public EntityComponentRegistry()
        {
            _readOnlyByType = new ReadOnlyDictionary<Type, TBase>(_byType);
            _allView = new LiveComponentView(this);
        }

        public int Count => _byType.Count;
        public IReadOnlyList<TBase> All => _allView;
        public IReadOnlyDictionary<Type, TBase> ByType => _readOnlyByType;

        public bool Add(TBase component)
        {
            if (component == null) return false;
            var type = component.GetType();
            if (_byType.TryGetValue(type, out var existing))
            {
                if (ReferenceEquals(existing, component)) return false;
                _byType[type] = component;
                int index = IndexOfReference(existing);
                if (_iterationDepth > 0)
                {
                    if (index >= 0)
                    {
                        _ordered[index] = null;
                        _hasTombstones = true;
                    }
                    _ordered.Add(component);
                }
                else
                {
                    if (index >= 0) _ordered[index] = component;
                    else _ordered.Add(component);
                }
                return true;
            }

            _byType.Add(type, component);
            _ordered.Add(component);
            return true;
        }

        public bool Remove(TBase component)
        {
            if (component == null) return false;
            var type = component.GetType();
            if (!_byType.TryGetValue(type, out var existing) || !ReferenceEquals(existing, component))
                return false;

            _byType.Remove(type);
            int index = IndexOfReference(component);
            if (index >= 0)
            {
                if (_iterationDepth > 0)
                {
                    _ordered[index] = null;
                    _hasTombstones = true;
                }
                else
                {
                    _ordered.RemoveAt(index);
                }
            }
            return true;
        }

        public bool Contains<T>() where T : class, TBase => _byType.ContainsKey(typeof(T));

        public T Get<T>() where T : class, TBase
        {
            return _byType.TryGetValue(typeof(T), out var component) ? component as T : null;
        }

        public bool TryGet<T>(out T component) where T : class, TBase
        {
            if (_byType.TryGetValue(typeof(T), out var raw) && raw is T typed)
            {
                component = typed;
                return true;
            }

            component = null;
            return false;
        }

        /// <summary>
        /// Returns an existing component matching <typeparamref name="T"/> (checking exact type first,
        /// then registered subtype capability), or invokes <paramref name="resolver"/> once and registers it.
        /// </summary>
        public bool TryGetOrResolve<T>(Func<T> resolver, out T component) where T : class, TBase
        {
            if (TryGet(out component) || TryGetCapability(out component))
                return true;
            if (resolver == null) return false;

            var resolved = resolver();
            if (resolved == null) return false;

            Add(resolved);
            component = resolved;
            return true;
        }

        /// <summary>
        /// Looks up a component implementing an interface or base capability <typeparamref name="TCapability"/>.
        /// Checks exact type first before scanning registered components in deterministic order.
        /// </summary>
        public bool TryGetCapability<TCapability>(out TCapability capability) where TCapability : class
        {
            if (_byType.TryGetValue(typeof(TCapability), out var exact) && exact is TCapability exactCap)
            {
                capability = exactCap;
                return true;
            }

            for (int i = 0; i < _ordered.Count; i++)
            {
                if (_ordered[i] is TCapability matched)
                {
                    capability = matched;
                    return true;
                }
            }

            capability = null;
            return false;
        }

        public void ForEach(Action<TBase> action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            int count = _ordered.Count;
            _iterationDepth++;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var item = _ordered[i];
                    if (item != null) action(item);
                }
            }
            finally
            {
                EndIteration();
            }
        }

        public void LogicUpdateAll()
        {
            LogicUpdateFiltered(null, null);
        }

        public void PhysicUpdateAll()
        {
            PhysicUpdateFiltered(null, null);
        }

        internal void UpdateFiltered(Action<TBase> updateAction, Func<bool> shouldContinue, Func<TBase, bool> isAliveFilter)
        {
            if (updateAction == null) throw new ArgumentNullException(nameof(updateAction));
            int count = _ordered.Count;
            _iterationDepth++;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (shouldContinue != null && !shouldContinue())
                        break;

                    var item = _ordered[i];
                    if (item == null) continue;

                    if (isAliveFilter != null)
                    {
                        bool alive = isAliveFilter(item);
                        if (shouldContinue != null && !shouldContinue())
                            break;
                        if (!ReferenceEquals(_ordered[i], item))
                            continue;
                        if (!alive)
                        {
                            Remove(item);
                            continue;
                        }
                    }

                    updateAction(item);
                }
            }
            finally
            {
                EndIteration();
            }
        }

        internal void LogicUpdateFiltered(Func<bool> shouldContinue, Func<TBase, bool> isAliveFilter)
        {
            int count = _ordered.Count;
            _iterationDepth++;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (shouldContinue != null && !shouldContinue())
                        break;

                    var item = _ordered[i];
                    if (item == null) continue;

                    if (isAliveFilter != null)
                    {
                        bool alive = isAliveFilter(item);
                        if (shouldContinue != null && !shouldContinue())
                            break;
                        if (!ReferenceEquals(_ordered[i], item))
                            continue;
                        if (!alive)
                        {
                            Remove(item);
                            continue;
                        }
                    }

                    if (item is IEntityTickableComponent tickable)
                        tickable.LogicUpdate();
                }
            }
            finally
            {
                EndIteration();
            }
        }

        internal void PhysicUpdateFiltered(Func<bool> shouldContinue, Func<TBase, bool> isAliveFilter)
        {
            int count = _ordered.Count;
            _iterationDepth++;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (shouldContinue != null && !shouldContinue())
                        break;

                    var item = _ordered[i];
                    if (item == null) continue;

                    if (isAliveFilter != null)
                    {
                        bool alive = isAliveFilter(item);
                        if (shouldContinue != null && !shouldContinue())
                            break;
                        if (!ReferenceEquals(_ordered[i], item))
                            continue;
                        if (!alive)
                        {
                            Remove(item);
                            continue;
                        }
                    }

                    if (item is IEntityTickableComponent tickable)
                        tickable.PhysicUpdate();
                }
            }
            finally
            {
                EndIteration();
            }
        }

        public void Clear()
        {
            _byType.Clear();
            if (_iterationDepth > 0)
            {
                for (int i = 0; i < _ordered.Count; i++)
                    _ordered[i] = null;
                _hasTombstones = true;
            }
            else
            {
                _ordered.Clear();
                _hasTombstones = false;
            }
        }

        private sealed class LiveComponentView : IReadOnlyList<TBase>
        {
            private readonly EntityComponentRegistry<TBase> _owner;

            internal LiveComponentView(EntityComponentRegistry<TBase> owner)
            {
                _owner = owner;
            }

            public int Count => _owner._byType.Count;

            public TBase this[int index]
            {
                get
                {
                    if ((uint)index >= (uint)_owner._byType.Count)
                        throw new ArgumentOutOfRangeException(nameof(index));

                    var ordered = _owner._ordered;
                    if (!_owner._hasTombstones)
                        return ordered[index];

                    int seen = 0;
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        var item = ordered[i];
                        if (item == null) continue;
                        if (seen == index) return item;
                        seen++;
                    }

                    throw new ArgumentOutOfRangeException(nameof(index));
                }
            }

            public IEnumerator<TBase> GetEnumerator()
            {
                var ordered = _owner._ordered;
                for (int i = 0; i < ordered.Count; i++)
                {
                    var item = ordered[i];
                    if (item != null)
                        yield return item;
                }
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private int IndexOfReference(TBase target)
        {
            for (int i = 0; i < _ordered.Count; i++)
            {
                if (ReferenceEquals(_ordered[i], target))
                    return i;
            }
            return -1;
        }

        private void EndIteration()
        {
            _iterationDepth--;
            if (_iterationDepth == 0 && _hasTombstones)
            {
                int write = 0;
                for (int read = 0; read < _ordered.Count; read++)
                {
                    var item = _ordered[read];
                    if (item != null)
                        _ordered[write++] = item;
                }
                if (write < _ordered.Count)
                    _ordered.RemoveRange(write, _ordered.Count - write);
                _hasTombstones = false;
            }
        }
    }
}
