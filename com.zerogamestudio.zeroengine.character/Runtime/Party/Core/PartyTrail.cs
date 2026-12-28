using System;
using UnityEngine;

namespace ZeroEngine.Party
{
    /// <summary>
    /// A bounded arc-length history of the leader's actual path.
    /// Followers sample distance, independent of frame rate and the leader's speed.
    /// Call Reset on a warp. Sampling never allocates.
    /// </summary>
    public sealed class PartyTrail
    {
        private readonly Vector3[] _path;
        private readonly float _spacing;
        private Vector3 _head;
        private int _latest;
        private int _count;

        public PartyTrail(int capacity = 128, float spacing = 0.06f)
        {
            if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (!float.IsFinite(spacing) || spacing < 0.001f)
                throw new ArgumentOutOfRangeException(nameof(spacing));
            _path = new Vector3[capacity];
            _spacing = spacing;
        }

        public void Reset(Vector3 position)
        {
            Check(position);
            _head = _path[0] = position;
            _latest = 0;
            _count = 1;
        }

        public void Record(Vector3 position)
        {
            Check(position);
            if (_count == 0)
            {
                Reset(position);
                return;
            }

            Vector3 delta = position - _path[_latest];
            float length = delta.magnitude;
            if (!float.IsFinite(length)) throw new ArgumentOutOfRangeException(nameof(position));
            if (length > _spacing * _path.Length)
            {
                Reset(position);
                return;
            }

            // Keep a short bend before the next regular sample so corners do not get cut.
            Vector3 prior = _head - _path[_latest];
            Vector3 motion = position - _head;
            if (prior.sqrMagnitude > _spacing * _spacing * 0.04f && motion.sqrMagnitude > 1e-9f
                && Vector3.Dot(prior.normalized, motion.normalized) < 0.92f)
            {
                Append(_head);
                delta = motion;
                length = delta.magnitude;
            }
            _head = position;
            if (length < _spacing) return;
            Vector3 start = _path[_latest];
            Vector3 direction = delta / length;
            int steps = Mathf.FloorToInt(length / _spacing);
            for (int i = 1; i <= steps; i++)
                Append(start + direction * (_spacing * i));
        }

        public Vector3 Sample(float distance)
        {
            if (!float.IsFinite(distance) || distance < 0) throw new ArgumentOutOfRangeException(nameof(distance));
            if (_count == 0) throw new InvalidOperationException("Record a position first.");
            var from = _head;
            int index = _latest;
            for (int i = 0; i < _count; i++)
            {
                var to = _path[index];
                float length = (from - to).magnitude;
                if (distance <= length && length > 0.000001f)
                    return Vector3.LerpUnclamped(from, to, distance / length);
                distance -= length;
                from = to;
                index = (index + _path.Length - 1) % _path.Length;
            }
            return from;
        }

        private void Append(Vector3 p)
        {
            _latest = (_latest + 1) % _path.Length;
            _path[_latest] = p;
            if (_count < _path.Length) _count++;
        }

        private static void Check(Vector3 p)
        {
            if (!float.IsFinite(p.x) || !float.IsFinite(p.y) || !float.IsFinite(p.z))
                throw new ArgumentOutOfRangeException(nameof(p));
        }
    }
}
