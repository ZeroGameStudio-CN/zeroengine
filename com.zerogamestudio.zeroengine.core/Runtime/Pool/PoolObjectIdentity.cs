using System;
using UnityEngine;

namespace ZeroEngine.Pool
{
    /// <summary>Version-portable zero-boxing Unity object identity (<see cref="UnityEngine.EntityId"/> on 6000.2+, <see cref="int"/> fallback).</summary>
    public readonly struct PoolObjectId : IEquatable<PoolObjectId>
    {
#if UNITY_6000_2_OR_NEWER
        private readonly EntityId _value;
        internal PoolObjectId(EntityId value) => _value = value;
        public bool IsValid => _value.IsValid();
        public bool Equals(PoolObjectId other) => _value.Equals(other._value);
        public override int GetHashCode() => _value.GetHashCode();
        public override string ToString() => _value.ToString();
#else
        private readonly int _value;
        internal PoolObjectId(int value) => _value = value;
        public bool IsValid => _value != 0;
        public bool Equals(PoolObjectId other) => _value == other._value;
        public override int GetHashCode() => _value;
        public override string ToString() => _value.ToString();
#endif
        public static PoolObjectId None => default;
        public override bool Equals(object obj) => obj is PoolObjectId other && Equals(other);
        public static bool operator ==(PoolObjectId left, PoolObjectId right) => left.Equals(right);
        public static bool operator !=(PoolObjectId left, PoolObjectId right) => !left.Equals(right);
    }

    /// <summary>Cross-version Unity object identity and canonical source prefab normalization.</summary>
    public static class PoolObjectIdentity
    {
        public static PoolObjectId GetId(UnityEngine.Object obj)
        {
            if (ReferenceEquals(obj, null)) return PoolObjectId.None;
#if UNITY_6000_2_OR_NEWER
            return new PoolObjectId(obj.GetEntityId());
#else
            return new PoolObjectId(obj.GetInstanceID());
#endif
        }

        public static UnityEngine.Object NormalizeSourcePrefab(UnityEngine.Object source) =>
            !source ? null : (source is Component component ? component.gameObject : source);
    }
}
