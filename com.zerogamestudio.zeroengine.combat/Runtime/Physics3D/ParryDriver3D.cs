using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Physics3D
{
    /// <summary>
    /// 3D physics parry driver delegating contact matching and per-window deduplication to <see cref="ParryWindowState"/>.
    /// Feature-equivalent counterpart to ParryDriver2D verifying exact collider identity on both sides, active hierarchy
    /// + enabled state, per-window Enter deduplication across sibling colliders, and fail-closed geometric overlap
    /// checks when sibling colliders share the same GameObject (dedicated trigger child GameObject recommended).
    /// </summary>
    public class ParryDriver3D : MonoBehaviour
    {
        [SerializeField] private Collider parryCollider;

        private readonly Dictionary<ParryDriver3D, int> activeTriggerContacts = new();
        private readonly List<Collider> siblingScratch = new(2);
        private ParryWindowState windowState;
        private Func<Collider, bool> areaFilter;

        public Collider ParryCollider => parryCollider;
        public ParryWindowState State => windowState ??= new ParryWindowState();

        public event Action<ParryDriver3D, CombatParryReceipt> OnParryMatched;

        protected virtual void Awake()
        {
            if (!parryCollider)
                parryCollider = GetComponent<Collider>();
            _ = State;
        }

        protected virtual void OnEnable()
        {
            areaFilter = null;
            activeTriggerContacts.Clear();
            State.SetEnabled(false);
            if (parryCollider) parryCollider.enabled = false;
        }

        protected virtual void OnDisable()
        {
            areaFilter = null;
            activeTriggerContacts.Clear();
            if (windowState != null) windowState.SetEnabled(false);
            if (parryCollider) parryCollider.enabled = false;
        }

        public void BindState(ParryWindowState externalState)
        {
            windowState = externalState ?? throw new ArgumentNullException(nameof(externalState));
        }

        public void SetAreaFilter(Func<Collider, bool> filter) => areaFilter = filter;

        public void BeginBoxWindow(Vector3 center, Vector3 size, CombatParryKind kind, CombatActorId actorId, bool hitAll)
        {
            if (kind == CombatParryKind.None) return;
            var box = parryCollider as BoxCollider;
            if (!box)
            {
                box = GetComponent<BoxCollider>();
                if (!box) box = gameObject.AddComponent<BoxCollider>();
                parryCollider = box;
            }
            areaFilter = null;
            activeTriggerContacts.Clear();
            box.isTrigger = true;
            box.center = center;
            box.size = size;
            bool active = isActiveAndEnabled && box.gameObject.activeInHierarchy;
            box.enabled = active;
            State.BeginWindow(kind, actorId, hitAll);
            if (!active)
                State.SetEnabled(false);
        }

        public void SetColliderEnabled(bool enabled)
        {
            bool effective = enabled && isActiveAndEnabled && parryCollider && parryCollider.gameObject.activeInHierarchy;
            State.SetEnabled(effective);
            if (parryCollider) parryCollider.enabled = effective;
        }

        public bool EvaluateOverlap(ParryDriver3D other, bool isStaying)
        {
            if (!other || ReferenceEquals(other, this)) return false;
            if (!isActiveAndEnabled || !other.isActiveAndEnabled) return false;
            if (!IsColliderActive(parryCollider) || !IsColliderActive(other.parryCollider))
                return false;

            bool usesAreaFilter = areaFilter != null || other.areaFilter != null;
            if (usesAreaFilter)
            {
                if ((areaFilter != null && !areaFilter(other.parryCollider)) ||
                    (other.areaFilter != null && !other.areaFilter(parryCollider)))
                    return false;
            }

            Vector3 contact = (parryCollider.bounds.center + other.parryCollider.bounds.center) * 0.5f;
            if (!State.TryEvaluateContact(other.State, isStaying, usesAreaFilter, contact.ToSpatialCombatVector3(), out var receipt))
                return false;

            OnParryMatched?.Invoke(other, receipt);
            return true;
        }

        internal void HandleTriggerEnter(Collider other) => OnTriggerEnter(other);
        internal void HandleTriggerStay(Collider other) => OnTriggerStay(other);
        internal void HandleTriggerExit(Collider other) => OnTriggerExit(other);

        private static bool IsColliderActive(Collider col) =>
            col && col.enabled && col.gameObject.activeInHierarchy;

        private bool HasSiblingCollidersOnOwner()
        {
            siblingScratch.Clear();
            GetComponents(siblingScratch);
            bool hasSibling = siblingScratch.Count > 1 || (siblingScratch.Count == 1 && siblingScratch[0] != parryCollider);
            siblingScratch.Clear();
            return hasSibling;
        }

        private bool IsSelfParryColliderOverlapping(Collider other, bool forExit)
        {
            if (!IsColliderActive(parryCollider) || !IsColliderActive(other)) return false;
            if (!HasSiblingCollidersOnOwner())
                return !forExit;

            if (!parryCollider.bounds.Intersects(other.bounds)) return false;
            if (SupportsComputePenetration(parryCollider) && SupportsComputePenetration(other))
            {
                return Physics.ComputePenetration(
                    parryCollider, parryCollider.transform.position, parryCollider.transform.rotation,
                    other, other.transform.position, other.transform.rotation,
                    out _, out _);
            }

            // Fail closed when co-located with sibling colliders and exact geometric penetration cannot be evaluated
            // (never approximate with AABB which can false-trigger Enter or block real Exit).
            return false;
        }

        private static bool SupportsComputePenetration(Collider col) =>
            col is BoxCollider or SphereCollider or CapsuleCollider || (col is MeshCollider mc && mc.convex);

        private bool TryResolveMatchingParryDriver(Collider other, out ParryDriver3D driver)
        {
            driver = null;
            if (!other || !other.TryGetComponent<ParryDriver3D>(out var candidate)) return false;
            if (candidate.parryCollider != other) return false;
            driver = candidate;
            return true;
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!TryResolveMatchingParryDriver(other, out var otherDriver)) return;
            if (!IsSelfParryColliderOverlapping(other, forExit: false)) return;
            if (activeTriggerContacts.TryGetValue(otherDriver, out int seenVersion) && seenVersion == otherDriver.State.WindowVersion)
                return;

            activeTriggerContacts[otherDriver] = otherDriver.State.WindowVersion;
            EvaluateOverlap(otherDriver, isStaying: false);
        }

        private void OnTriggerStay(Collider other)
        {
            if (!TryResolveMatchingParryDriver(other, out var otherDriver)) return;
            if (areaFilter == null && otherDriver.areaFilter == null) return;
            if (!IsSelfParryColliderOverlapping(other, forExit: false)) return;
            if (EvaluateOverlap(otherDriver, isStaying: true))
                activeTriggerContacts[otherDriver] = otherDriver.State.WindowVersion;
        }

        private void OnTriggerExit(Collider other)
        {
            if (!TryResolveMatchingParryDriver(other, out var otherDriver)) return;
            if (IsSelfParryColliderOverlapping(other, forExit: true)) return;
            activeTriggerContacts.Remove(otherDriver);
            State.NotifyContactExit(otherDriver.State);
        }
    }
}
