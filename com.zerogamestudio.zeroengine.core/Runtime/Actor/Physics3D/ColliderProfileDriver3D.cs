using UnityEngine;

namespace ZeroEngine.Actor.Physics3D
{
    /// <summary>
    /// Drives 3D body (<see cref="CharacterController"/>, <see cref="CapsuleCollider"/>, or <see cref="BoxCollider"/>)
    /// and hurtbox (<see cref="BoxCollider"/> / <see cref="CapsuleCollider"/>) from <see cref="ColliderProfileStack"/>.
    /// </summary>
    public class ColliderProfileDriver3D : MonoBehaviour
    {
        [SerializeField] private Collider bodyCollider;
        [SerializeField] private Collider hurtboxCollider;
        [SerializeField] private ColliderProfile[] phaseProfiles;

        private readonly ColliderProfileStack stack = new();

        public ColliderProfileStack Stack => stack;

        public ColliderProfile CurrentProfile
        {
            get
            {
                ReadCollider(bodyCollider, out var bodySize, out var bodyOffset);
                ReadCollider(hurtboxCollider, out var hurtSize, out var hurtOffset);
                return new ColliderProfile
                {
                    BodySize = bodySize,
                    BodyOffset = bodyOffset,
                    HurtboxSize = hurtSize,
                    HurtboxOffset = hurtOffset
                };
            }
        }

        protected virtual void Awake()
        {
            stack.SetPhaseProfiles(phaseProfiles);
        }

        protected virtual void OnDisable()
        {
            stack.ClearOverrides();
        }

        public void ConfigureTargets(Collider body, Collider hurtbox, ColliderProfile[] phases = null)
        {
            bodyCollider = body;
            hurtboxCollider = hurtbox;
            if (phases != null)
            {
                phaseProfiles = phases;
                stack.SetPhaseProfiles(phases);
            }
        }

        public bool ApplyPhase(int phase)
        {
            if (!stack.TryGetPhase(phase, out var profile)) return false;
            ApplyProfileImmediate(in profile);
            return true;
        }

        public void PushStateOverride(in ColliderProfile profile)
        {
            stack.PushOverride(CurrentProfile);
            ApplyProfileImmediate(in profile);
        }

        public bool PopStateOverride()
        {
            if (!stack.TryPopOverride(out var restored)) return false;
            ApplyProfileImmediate(in restored);
            return true;
        }

        public void ApplyProfileImmediate(in ColliderProfile profile)
        {
            if (bodyCollider && profile.HasBody)
                WriteCollider(bodyCollider, profile.BodySize, profile.BodyOffset);
            if (hurtboxCollider && profile.HasHurtbox)
                WriteCollider(hurtboxCollider, profile.HurtboxSize, profile.HurtboxOffset);
        }

        private static void ReadCollider(Collider col, out ActorVector3 size, out ActorVector3 offset)
        {
            size = ActorVector3.Zero;
            offset = ActorVector3.Zero;
            if (!col) return;

            switch (col)
            {
                case CharacterController cc:
                    size = new ActorVector3(cc.radius * 2f, cc.height, cc.radius * 2f);
                    offset = new ActorVector3(cc.center.x, cc.center.y, cc.center.z);
                    break;
                case CapsuleCollider cap:
                    size = new ActorVector3(cap.radius * 2f, cap.height, cap.radius * 2f);
                    offset = new ActorVector3(cap.center.x, cap.center.y, cap.center.z);
                    break;
                case BoxCollider box:
                    size = new ActorVector3(box.size.x, box.size.y, box.size.z);
                    offset = new ActorVector3(box.center.x, box.center.y, box.center.z);
                    break;
            }
        }

        private static void WriteCollider(Collider col, ActorVector3 size, ActorVector3 offset)
        {
            Vector3 center = new(offset.X, offset.Y, offset.Z);
            switch (col)
            {
                case CharacterController cc:
                    cc.radius = Mathf.Max(0.01f, Mathf.Max(size.X, size.Z) * 0.5f);
                    cc.height = Mathf.Max(cc.radius * 2f, size.Y);
                    cc.center = center;
                    break;
                case CapsuleCollider cap:
                    cap.radius = Mathf.Max(0.01f, Mathf.Max(size.X, size.Z) * 0.5f);
                    cap.height = Mathf.Max(cap.radius * 2f, size.Y);
                    cap.center = center;
                    break;
                case BoxCollider box:
                    box.size = new Vector3(size.X, size.Y, size.Z);
                    box.center = center;
                    break;
            }
        }
    }
}
