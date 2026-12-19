using UnityEngine;

namespace ZeroEngine.Actor.Physics2D
{
    /// <summary>
    /// Drives 2D body and hurtbox <see cref="BoxCollider2D"/> instances from a pure C# <see cref="ColliderProfileStack"/>.
    /// </summary>
    public class ColliderProfileDriver2D : MonoBehaviour
    {
        [SerializeField] private BoxCollider2D bodyCollider;
        [SerializeField] private BoxCollider2D hurtboxCollider;
        [SerializeField] private ColliderProfile[] phaseProfiles;

        private readonly ColliderProfileStack stack = new();

        public ColliderProfileStack Stack => stack;

        public ColliderProfile CurrentProfile => new()
        {
            BodySize = bodyCollider ? new ActorVector3(bodyCollider.size.x, bodyCollider.size.y, 0f) : ActorVector3.Zero,
            BodyOffset = bodyCollider ? new ActorVector3(bodyCollider.offset.x, bodyCollider.offset.y, 0f) : ActorVector3.Zero,
            HurtboxSize = hurtboxCollider ? new ActorVector3(hurtboxCollider.size.x, hurtboxCollider.size.y, 0f) : ActorVector3.Zero,
            HurtboxOffset = hurtboxCollider ? new ActorVector3(hurtboxCollider.offset.x, hurtboxCollider.offset.y, 0f) : ActorVector3.Zero
        };

        protected virtual void Awake()
        {
            stack.SetPhaseProfiles(phaseProfiles);
        }

        protected virtual void OnDisable()
        {
            stack.ClearOverrides();
        }

        public void ConfigureTargets(BoxCollider2D body, BoxCollider2D hurtbox, ColliderProfile[] phases = null)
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
            {
                bodyCollider.size = new Vector2(profile.BodySize.X, profile.BodySize.Y);
                bodyCollider.offset = new Vector2(profile.BodyOffset.X, profile.BodyOffset.Y);
            }
            if (hurtboxCollider && profile.HasHurtbox)
            {
                hurtboxCollider.size = new Vector2(profile.HurtboxSize.X, profile.HurtboxSize.Y);
                hurtboxCollider.offset = new Vector2(profile.HurtboxOffset.X, profile.HurtboxOffset.Y);
            }
        }
    }
}
