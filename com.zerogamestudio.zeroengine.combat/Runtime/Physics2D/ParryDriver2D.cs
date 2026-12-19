using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Physics2D
{
    /// <summary>
    /// 2D physics parry driver delegating contact matching and per-window deduplication to <see cref="ParryWindowState"/>.
    /// Verifies exact collider identity on both sides, enforces active hierarchy + enabled state, and deduplicates
    /// per-window trigger contacts so sibling colliders on the same GameObject cannot double-trigger Enter or falsely Exit.
    /// </summary>
    public class ParryDriver2D : MonoBehaviour
    {
        [SerializeField] private Collider2D parryCollider;

        private readonly Dictionary<ParryDriver2D, int> activeTriggerContacts = new();
        private readonly List<Collider2D> siblingScratch = new(2);
        private ParryWindowState windowState;
        private Func<Collider2D, bool> areaFilter;

        public Collider2D ParryCollider => parryCollider;
        public ParryWindowState State => windowState ??= new ParryWindowState();

        public event Action<ParryDriver2D, CombatParryReceipt> OnParryMatched;

        protected virtual void Awake()
        {
            if (!parryCollider)
                parryCollider = GetComponent<Collider2D>();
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

        public void SetAreaFilter(Func<Collider2D, bool> filter) => areaFilter = filter;

        public void BeginBoxWindow(Vector2 offset, Vector2 size, CombatParryKind kind, CombatActorId actorId, bool hitAll)
        {
            if (kind == CombatParryKind.None) return;
            var box = parryCollider as BoxCollider2D;
            if (!box)
            {
                box = GetComponent<BoxCollider2D>();
                if (!box) box = gameObject.AddComponent<BoxCollider2D>();
                parryCollider = box;
            }
            areaFilter = null;
            activeTriggerContacts.Clear();
            box.isTrigger = true;
            box.offset = offset;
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

        public bool EvaluateOverlap(ParryDriver2D other, bool isStaying)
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
            if (!State.TryEvaluateContact(other.State, isStaying, usesAreaFilter, contact.ToPlanarCombatVector3(), out var receipt))
                return false;

            OnParryMatched?.Invoke(other, receipt);
            return true;
        }

        internal void HandleTriggerEnter(Collider2D other) => OnTriggerEnter2D(other);
        internal void HandleTriggerStay(Collider2D other) => OnTriggerStay2D(other);
        internal void HandleTriggerExit(Collider2D other) => OnTriggerExit2D(other);

        private static bool IsColliderActive(Collider2D col) =>
            col && col.enabled && col.gameObject.activeInHierarchy;

        private bool HasSiblingCollidersOnOwner()
        {
            siblingScratch.Clear();
            GetComponents(siblingScratch);
            bool hasSibling = siblingScratch.Count > 1 || (siblingScratch.Count == 1 && siblingScratch[0] != parryCollider);
            siblingScratch.Clear();
            return hasSibling;
        }

        private bool IsSelfParryColliderTouching(Collider2D other, bool forExit)
        {
            if (!IsColliderActive(parryCollider) || !IsColliderActive(other)) return false;
            if (!HasSiblingCollidersOnOwner())
                return !forExit;
            return parryCollider.IsTouching(other) || UnityEngine.Physics2D.Distance(parryCollider, other).isOverlapped;
        }

        private bool TryResolveMatchingParryDriver(Collider2D other, out ParryDriver2D driver)
        {
            driver = null;
            if (!other || !other.TryGetComponent<ParryDriver2D>(out var candidate)) return false;
            if (candidate.parryCollider != other) return false;
            driver = candidate;
            return true;
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (!TryResolveMatchingParryDriver(other, out var otherDriver)) return;
            if (!IsSelfParryColliderTouching(other, forExit: false)) return;
            if (activeTriggerContacts.TryGetValue(otherDriver, out int seenVersion) && seenVersion == otherDriver.State.WindowVersion)
                return;

            activeTriggerContacts[otherDriver] = otherDriver.State.WindowVersion;
            EvaluateOverlap(otherDriver, isStaying: false);
        }

        private void OnTriggerStay2D(Collider2D other)
        {
            if (!TryResolveMatchingParryDriver(other, out var otherDriver)) return;
            if (areaFilter == null && otherDriver.areaFilter == null) return;
            if (!IsSelfParryColliderTouching(other, forExit: false)) return;
            if (EvaluateOverlap(otherDriver, isStaying: true))
                activeTriggerContacts[otherDriver] = otherDriver.State.WindowVersion;
        }

        private void OnTriggerExit2D(Collider2D other)
        {
            if (!TryResolveMatchingParryDriver(other, out var otherDriver)) return;
            if (IsSelfParryColliderTouching(other, forExit: true)) return;
            activeTriggerContacts.Remove(otherDriver);
            State.NotifyContactExit(otherDriver.State);
        }
    }
}
