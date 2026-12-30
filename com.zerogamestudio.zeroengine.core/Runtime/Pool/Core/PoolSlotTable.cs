using System;
using System.Collections.Generic;
using System.Reflection;

namespace ZeroEngine.Pool.Core
{
    [Flags]
    public enum PoolSlotFlags : byte
    {
        None = 0,
        Allocated = 1 << 0,
        Active = 1 << 1,
        CheckoutReserved = 1 << 2,
        Returning = 1 << 3,
        Invalidated = 1 << 4,
        HasCustomReset = 1 << 5,
        KnownTweenFree = 1 << 6,
        Idle = 1 << 7,
    }

    public struct PoolSlot<TInstance>
    {
        public TInstance Instance;
        public int BucketId;
        public long CheckoutVersion;
        public int OwnerId;
        public int PrefabKey;
        public object TypedReturnObject;
        public PoolSlotFlags Flags;
        internal Action<TInstance> ReturnListener;
        internal List<Action<TInstance>> OverflowListeners;

        public bool Has(PoolSlotFlags flag) => (Flags & flag) == flag;
    }

    /// <summary>
    /// Dense slot table with free-index reuse, monotonic checkout versions, and zero-alloc inline return listener.
    /// </summary>
    public sealed class PoolSlotTable<TInstance>
    {
        private PoolSlot<TInstance>[] _slots;
        private int[] _free;
        private int _freeCount;
        private int _highWater;
        private int _allocated;
        private long _versionCounter;

        public PoolSlotTable(int initialCapacity = 32)
        {
            int capacity = Math.Max(4, initialCapacity);
            _slots = new PoolSlot<TInstance>[capacity];
            _free = new int[capacity];
        }

        public int Count => _allocated;
        public int HighWater => _highWater;
        public int Capacity => _slots.Length;
        public ref PoolSlot<TInstance> this[int index] => ref _slots[index];
        public bool IsAllocated(int index) => (uint)index < (uint)_highWater && (_slots[index].Flags & PoolSlotFlags.Allocated) != 0;

        public void EnsureCapacity(int capacity)
        {
            if (capacity <= _slots.Length) return;
            int size = _slots.Length;
            while (size < capacity) size *= 2;
            Array.Resize(ref _slots, size);
            Array.Resize(ref _free, size);
        }

        public int Allocate(TInstance instance, int prefabKey, int bucketId, int ownerId, object typedReturnObject = null)
        {
            int index = _freeCount > 0 ? _free[--_freeCount] : GrowAndNext();
            ref var slot = ref _slots[index];
            var reusable = slot.OverflowListeners;
            reusable?.Clear();
            slot = default;
            slot.OverflowListeners = reusable;
            slot.Instance = instance;
            slot.PrefabKey = prefabKey;
            slot.BucketId = bucketId;
            slot.OwnerId = ownerId;
            slot.TypedReturnObject = typedReturnObject;
            slot.Flags = PoolSlotFlags.Allocated;
            _allocated++;
            return index;
        }

        private int GrowAndNext() { EnsureCapacity(_highWater + 1); return _highWater++; }

        public long BeginCheckout(int index)
        {
            ref var slot = ref _slots[index];
            slot.Flags = (slot.Flags | PoolSlotFlags.Active) & ~(PoolSlotFlags.Idle | PoolSlotFlags.Returning);
            slot.CheckoutVersion = ++_versionCounter;
            return slot.CheckoutVersion;
        }

        public bool IsCheckoutCurrent(int index, long version) =>
            IsAllocated(index) && (_slots[index].Flags & PoolSlotFlags.Active) != 0 && _slots[index].CheckoutVersion == version;

        public void EndCheckout(int index) =>
            _slots[index].Flags &= ~(PoolSlotFlags.Active | PoolSlotFlags.CheckoutReserved);

        public void RevokeAllVersions()
        {
            for (int i = 0; i < _highWater; i++)
                if ((_slots[i].Flags & PoolSlotFlags.Allocated) != 0)
                    _slots[i].CheckoutVersion = ++_versionCounter;
        }

        public void Release(int index)
        {
            if (!IsAllocated(index)) return;
            ref var slot = ref _slots[index];
            var reusable = slot.OverflowListeners;
            reusable?.Clear();
            slot = default;
            slot.OverflowListeners = reusable;
            slot.BucketId = -1;
            _free[_freeCount++] = index;
            _allocated--;
        }

        public void Clear()
        {
            for (int i = 0; i < _highWater; i++)
            {
                var reusable = _slots[i].OverflowListeners;
                reusable?.Clear();
                _slots[i] = default;
                _slots[i].OverflowListeners = reusable;
            }
            _highWater = _freeCount = _allocated = 0;
        }

        private static readonly FieldInfo MonoDelegatesField =
            typeof(MulticastDelegate).GetField("delegates", BindingFlags.Instance | BindingFlags.NonPublic);

        private static Delegate[] TryGetMulticastLeaves(Action<TInstance> listener)
        {
            if (MonoDelegatesField != null)
            {
                var delegates = MonoDelegatesField.GetValue(listener) as Delegate[];
                return delegates != null && delegates.Length > 1 ? delegates : null;
            }
            var list = listener.GetInvocationList();
            return list.Length > 1 ? list : null;
        }

        private static void AddSingleReturnListener(ref PoolSlot<TInstance> slot, Action<TInstance> listener)
        {
            if (slot.ReturnListener == null) slot.ReturnListener = listener;
            else (slot.OverflowListeners ??= new List<Action<TInstance>>(2)).Add(listener);
        }

        public bool AddReturnListener(int index, Action<TInstance> listener)
        {
            if (listener == null || !IsAllocated(index)) return false;
            ref var slot = ref _slots[index];
            var leaves = TryGetMulticastLeaves(listener);
            if (leaves == null) { AddSingleReturnListener(ref slot, listener); return true; }
            for (int i = 0; i < leaves.Length; i++) AddSingleReturnListener(ref slot, (Action<TInstance>)leaves[i]);
            return true;
        }

        public bool RemoveReturnListener(int index, Action<TInstance> listener)
        {
            if (listener == null || !IsAllocated(index)) return false;
            ref var slot = ref _slots[index];
            var leaves = TryGetMulticastLeaves(listener);
            if (leaves != null) return RemoveMulticastReturnListener(ref slot, listener);
            var overflow = slot.OverflowListeners;
            if (overflow != null)
            {
                for (int i = overflow.Count - 1; i >= 0; i--)
                    if (Equals(overflow[i], listener)) { overflow.RemoveAt(i); return true; }
            }
            if (!Equals(slot.ReturnListener, listener)) return false;
            slot.ReturnListener = null;
            if (overflow != null && overflow.Count > 0) { slot.ReturnListener = overflow[0]; overflow.RemoveAt(0); }
            return true;
        }

        private static bool RemoveMulticastReturnListener(ref PoolSlot<TInstance> slot, Action<TInstance> listener)
        {
            Delegate combined = slot.ReturnListener;
            var overflow = slot.OverflowListeners;
            if (overflow != null) for (int i = 0; i < overflow.Count; i++) combined = Delegate.Combine(combined, overflow[i]);
            if (combined == null) return false;
            var remaining = Delegate.Remove(combined, listener);
            if (ReferenceEquals(remaining, combined)) return false;
            slot.ReturnListener = null; overflow?.Clear();
            if (remaining != null)
            {
                var rem = remaining.GetInvocationList();
                for (int i = 0; i < rem.Length; i++) AddSingleReturnListener(ref slot, (Action<TInstance>)rem[i]);
            }
            return true;
        }

        public bool HasReturnListeners(int index) =>
            IsAllocated(index) && (_slots[index].ReturnListener != null
                || (_slots[index].OverflowListeners != null && _slots[index].OverflowListeners.Count > 0));

        public void ClearReturnListeners(int index)
        {
            if (!IsAllocated(index)) return;
            _slots[index].ReturnListener = null;
            _slots[index].OverflowListeners?.Clear();
        }

        public int InvokeAndClearReturnListeners(int index, TInstance instance, Action<Exception> onError)
        {
            if (!IsAllocated(index)) return 0;
            ref var slot = ref _slots[index];
            var inline = slot.ReturnListener;
            var overflow = slot.OverflowListeners;
            slot.ReturnListener = null;
            if (overflow != null && overflow.Count == 0) overflow = null;
            if (overflow != null) slot.OverflowListeners = null;

            int invoked = 0;
            try
            {
                if (inline != null) { invoked++; InvokeSingle(inline, instance, onError); }
                if (overflow != null)
                    for (int i = 0; i < overflow.Count; i++) { invoked++; InvokeSingle(overflow[i], instance, onError); }
            }
            finally
            {
                if (overflow != null)
                {
                    overflow.Clear();
                    if (index < _slots.Length && _slots[index].OverflowListeners == null)
                        _slots[index].OverflowListeners = overflow;
                }
            }
            return invoked;
        }

        private static void InvokeSingle(Action<TInstance> listener, TInstance instance, Action<Exception> onError)
        {
            try { listener(instance); }
            catch (Exception ex) { if (onError != null) onError(ex); else throw; }
        }

        public int PruneDestroyedSlots(Predicate<TInstance> isDestroyed, PoolBucketTable buckets,
            List<int> prunedSlots = null, Action<int, TInstance> onBeforeRelease = null)
        {
            if (isDestroyed == null) throw new ArgumentNullException(nameof(isDestroyed));
            int pruned = 0;
            for (int i = 0; i < _highWater; i++)
            {
                ref var slot = ref _slots[i];
                if ((slot.Flags & PoolSlotFlags.Allocated) == 0 || (slot.Flags & PoolSlotFlags.Returning) != 0) continue;
                if (!isDestroyed(slot.Instance)) continue;
                if (buckets != null && slot.BucketId >= 0)
                {
                    if ((slot.Flags & PoolSlotFlags.Idle) != 0) buckets.RemoveIdleSlot(slot.BucketId, i);
                    else if ((slot.Flags & PoolSlotFlags.Active) != 0) buckets.DecrementActive(slot.BucketId);
                }
                prunedSlots?.Add(i);
                onBeforeRelease?.Invoke(i, slot.Instance);
                Release(i);
                pruned++;
            }
            return pruned;
        }
    }
}
