using System;
using UnityEngine;

namespace ZeroEngine.Pool
{
    /// <summary>
    /// Version-portable Unity object identity (<see cref="UnityEngine.EntityId"/> on Unity 6000.2+,
    /// <see cref="int"/> instance id on older Unity versions). Safe as a zero-boxing dictionary key
    /// and works on destroyed Unity object wrappers to retire accounting.
    /// </summary>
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

    /// <summary>
    /// Encapsulates cross-version Unity object identity and prefab normalization.
    /// </summary>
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

        /// <summary>
        /// Normalizes a spawn source prefab so a <see cref="Component"/> prefab and its owning
        /// <see cref="GameObject"/> share one canonical pool identity. Non-GameObject assets stay as-is.
        /// </summary>
        public static UnityEngine.Object NormalizeSourcePrefab(UnityEngine.Object source)
        {
            if (!source) return null;
            return source is Component component ? component.gameObject : source;
        }
    }
}
