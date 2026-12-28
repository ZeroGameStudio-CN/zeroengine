using System;
using UnityEngine;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Physics3D
{
    /// <summary>
    /// 3D physics hurtbox driver bridging a Unity 3D <see cref="Collider"/> with the pure C# <see cref="DamagePipeline"/>.
    /// Feature-equivalent counterpart to HurtboxDriver2D: subscribes while enabled, unsubscribes + disables its
    /// collider on disable, and clears ledger sources only when owning the pipeline.
    /// </summary>
    public class HurtboxDriver3D : MonoBehaviour
    {
        [SerializeField] private Collider hurtboxCollider;
        [SerializeField] private string hitZoneName = "Body";
        [SerializeField, Min(0f)] private float hitZoneMultiplier = 1f;
        [SerializeField] private bool defaultDodge;

        private HurtboxBinding binding;

        public Collider HurtboxCollider => hurtboxCollider;
        public string HitZoneName => hitZoneName;
        public float HitZoneMultiplier => hitZoneMultiplier;
        public DamagePipeline Pipeline => binding.Pipeline ??
            Attach(new DamagePipeline(defaultDodge: defaultDodge), true);
        public bool IsDodging => Pipeline.Dodge.EffectiveDodge;
        public bool IsDamageImmune => Pipeline.Immunity.IsImmune;
        public bool HasVisibleDamageImmunity => Pipeline.Immunity.HasVisibleImmunity;

        public event Action<bool> OnVisibleImmunityChanged;
        public event Action<CombatHitReceipt> OnHitResolved;

        protected virtual void Awake()
        {
            if (!hurtboxCollider)
                hurtboxCollider = GetComponent<Collider>();
            SyncBinding();
        }

        protected virtual void OnEnable() => SyncBinding();

        private void SyncBinding()
        {
            var pipeline = Pipeline;
            if (isActiveAndEnabled) binding.Subscribe();
            ApplyDodgeColliderState(pipeline.Dodge.EffectiveDodge);
        }

        protected virtual void OnDisable()
        {
            binding.Unsubscribe();
            if (hurtboxCollider) hurtboxCollider.enabled = false;
            binding.ClearOwnedSources();
        }

        public void BindPipeline(DamagePipeline externalPipeline, bool takeOwnership = false)
        {
            if (externalPipeline == null) throw new ArgumentNullException(nameof(externalPipeline));
            Attach(externalPipeline, takeOwnership);
            ApplyDodgeColliderState(externalPipeline.Dodge.EffectiveDodge);
        }

        private DamagePipeline Attach(DamagePipeline pipeline, bool owns)
        {
            if (binding.Pipeline == null)
                binding = new HurtboxBinding(ApplyDodgeColliderState, HandleVisibleImmunityChanged, HandleHitResolved);
            binding.Bind(pipeline, owns, isActiveAndEnabled);
            return pipeline;
        }

        public void ConfigureBoxBounds(Vector3 center, Vector3 size, bool isTrigger = true)
        {
            var box = hurtboxCollider as BoxCollider;
            if (!box)
            {
                box = GetComponent<BoxCollider>();
                if (!box) box = gameObject.AddComponent<BoxCollider>();
                hurtboxCollider = box;
            }
            box.isTrigger = isTrigger;
            box.center = center;
            box.size = size;
            if (isActiveAndEnabled)
                ApplyDodgeColliderState(Pipeline.Dodge.EffectiveDodge);
            else
                box.enabled = false;
        }

        public DamagePipelineResult ApplyHit(in DamageApplicationRequest request, IDamageVitalSink sink)
        {
            var scaled = request;
            if ((scaled.Flags & CombatDamageFlags.Heal) == 0 && hitZoneMultiplier != 1f)
                scaled.Amount *= hitZoneMultiplier;
            return Pipeline.Apply(scaled, sink);
        }

        private void OnDestroy() => binding.Unsubscribe();

        public void SyncColliderState() => ApplyDodgeColliderState(IsDodging);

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
