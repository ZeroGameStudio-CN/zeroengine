using System;
using UnityEngine;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Physics2D
{
    /// <summary>
    /// 2D physics hurtbox driver bridging a Unity <see cref="Collider2D"/> with the pure C# <see cref="DamagePipeline"/>.
    /// Subscribes while enabled and unsubscribes + disables its collider when disabled; clears ledger sources
    /// on disable only when this component owns the pipeline.
    /// </summary>
    public class HurtboxDriver2D : MonoBehaviour
    {
        [SerializeField] private Collider2D hurtboxCollider;
        [SerializeField] private string hitZoneName = "Body";
        [SerializeField, Min(0f)] private float hitZoneMultiplier = 1f;
        [SerializeField] private bool defaultDodge;

        private DamagePipeline pipeline;
        private bool ownsPipeline;
        private bool isSubscribed;

        public Collider2D HurtboxCollider => hurtboxCollider;
        public string HitZoneName => hitZoneName;
        public float HitZoneMultiplier => hitZoneMultiplier;
        public DamagePipeline Pipeline => EnsurePipeline();
        public bool IsDodging => EnsurePipeline().Dodge.EffectiveDodge;
        public bool IsDamageImmune => EnsurePipeline().Immunity.IsImmune;
        public bool HasVisibleDamageImmunity => EnsurePipeline().Immunity.HasVisibleImmunity;

        public event Action<bool> OnVisibleImmunityChanged;
        public event Action<CombatHitReceipt> OnHitResolved;

        protected virtual void Awake()
        {
            if (!hurtboxCollider)
                hurtboxCollider = GetComponent<Collider2D>();
            EnsurePipeline();
            if (isActiveAndEnabled)
            {
                SubscribePipeline();
                ApplyDodgeColliderState(pipeline.Dodge.EffectiveDodge);
            }
            else if (hurtboxCollider)
            {
                hurtboxCollider.enabled = false;
            }
        }

        protected virtual void OnEnable()
        {
            EnsurePipeline();
            SubscribePipeline();
            ApplyDodgeColliderState(pipeline.Dodge.EffectiveDodge);
        }

        protected virtual void OnDisable()
        {
            UnsubscribePipeline();
            if (hurtboxCollider)
                hurtboxCollider.enabled = false;

            if (pipeline == null || !ownsPipeline) return;
            pipeline.Dodge.ClearAllSources();
            pipeline.Immunity.ClearAllSources();
        }

        public void BindPipeline(DamagePipeline externalPipeline, bool takeOwnership = false)
        {
            if (externalPipeline == null) throw new ArgumentNullException(nameof(externalPipeline));
            UnsubscribePipeline();
            pipeline = externalPipeline;
            ownsPipeline = takeOwnership;
            if (isActiveAndEnabled)
            {
                SubscribePipeline();
                ApplyDodgeColliderState(pipeline.Dodge.EffectiveDodge);
            }
            else if (hurtboxCollider)
            {
                hurtboxCollider.enabled = false;
            }
        }

        public void ConfigureBoxBounds(Vector2 offset, Vector2 size, bool isTrigger = true)
        {
            var box = hurtboxCollider as BoxCollider2D;
            if (!box)
            {
                box = GetComponent<BoxCollider2D>();
                if (!box) box = gameObject.AddComponent<BoxCollider2D>();
                hurtboxCollider = box;
            }
            box.isTrigger = isTrigger;
            box.offset = offset;
            box.size = size;
            if (isActiveAndEnabled)
                ApplyDodgeColliderState(EnsurePipeline().Dodge.EffectiveDodge);
            else
                box.enabled = false;
        }

        public DamagePipelineResult ApplyHit(in DamageApplicationRequest request, IDamageVitalSink sink)
        {
            var scaled = request;
            if ((scaled.Flags & CombatDamageFlags.Heal) == 0 && hitZoneMultiplier != 1f)
                scaled.Amount *= hitZoneMultiplier;
            return EnsurePipeline().Apply(scaled, sink);
        }

        private DamagePipeline EnsurePipeline()
        {
            if (pipeline != null) return pipeline;
            pipeline = new DamagePipeline(defaultDodge: defaultDodge);
            ownsPipeline = true;
            if (isActiveAndEnabled)
                SubscribePipeline();
            return pipeline;
        }

        private void SubscribePipeline()
        {
            if (pipeline == null || isSubscribed) return;
            pipeline.Dodge.EffectiveDodgeChanged += ApplyDodgeColliderState;
            pipeline.Immunity.VisibleImmunityChanged += HandleVisibleImmunityChanged;
            pipeline.HitResolved += HandleHitResolved;
            isSubscribed = true;
        }

        private void UnsubscribePipeline()
        {
            if (pipeline == null || !isSubscribed) return;
            pipeline.Dodge.EffectiveDodgeChanged -= ApplyDodgeColliderState;
            pipeline.Immunity.VisibleImmunityChanged -= HandleVisibleImmunityChanged;
            pipeline.HitResolved -= HandleHitResolved;
            isSubscribed = false;
        }

        private void OnDestroy() => UnsubscribePipeline();

        public void SyncColliderState()
        {
            ApplyDodgeColliderState(EnsurePipeline().Dodge.EffectiveDodge);
        }

        private void ApplyDodgeColliderState(bool dodging)
        {
            if (hurtboxCollider)
                hurtboxCollider.enabled = isActiveAndEnabled && !dodging;
        }

        private void HandleVisibleImmunityChanged(bool visible)
        {
            if (!isActiveAndEnabled) return;
            OnVisibleImmunityChanged?.Invoke(visible);
        }

        private void HandleHitResolved(CombatHitReceipt receipt)
        {
            if (!isActiveAndEnabled) return;
            OnHitResolved?.Invoke(receipt);
        }
    }
}
