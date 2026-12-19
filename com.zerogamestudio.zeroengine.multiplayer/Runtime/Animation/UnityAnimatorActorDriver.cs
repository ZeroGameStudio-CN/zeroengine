using UnityEngine;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Animation
{
    /// <summary>
    /// Generic 2D/3D Unity <see cref="Animator"/> driver backed by <see cref="ActorAnimationPhaseController"/>.
    /// Automatically disables RootMotion and logic animation events on remote proxies to eliminate visual drift.
    /// </summary>
    public class UnityAnimatorActorDriver : MonoBehaviour, IActorAnimationDriver
    {
        [SerializeField] private Animator targetAnimator;
        [SerializeField] private string moveXParam = "MoveX";
        [SerializeField] private string moveYParam = "MoveY";
        [SerializeField] private string speedParam = "Speed";
        [SerializeField] private float blendDampSeconds = 0.08f;

        private readonly ActorAnimationPhaseController phaseController = new();
        private int moveXHash, moveYHash, speedHash;
        private bool hasMoveX, hasMoveY, hasSpeed;
        private bool paramsCached;

        public ActorAnimationPhaseController PhaseController => phaseController;
        public Animator TargetAnimator => targetAnimator;

        protected virtual void Awake() => BindAnimator(targetAnimator ? targetAnimator : GetComponent<Animator>());

        public void BindAnimator(Animator animator)
        {
            targetAnimator = animator;
            paramsCached = false;
            CacheParameterPresence();
        }

        public void ApplySnapshot(in ActorAnimationSnapshot snapshot, bool isProxy, bool isReconcileReplay = false)
        {
            if (!targetAnimator || !snapshot.IsValid) return;
            CacheParameterPresence();

            if (isProxy)
            {
                targetAnimator.applyRootMotion = false;
                targetAnimator.fireEvents = false;
            }

            if (!snapshot.PrimaryTrack.IsVisible)
            {
                targetAnimator.speed = 0f;
                return;
            }

            int localHash = 0;
            float localTime = 0f;
            if (targetAnimator.isActiveAndEnabled && targetAnimator.runtimeAnimatorController != null)
            {
                var info = targetAnimator.GetCurrentAnimatorStateInfo(0);
                localHash = info.shortNameHash;
                localTime = info.normalizedTime;
            }

            var decision = phaseController.Evaluate(in snapshot, localHash, localTime, isReconcileReplay);
            if (decision.Action == AnimationSyncAction.IgnoreStale) return;

            targetAnimator.speed = decision.AdjustedPlaybackSpeed;
            if (decision.Action == AnimationSyncAction.CrossFadeOrSnap &&
                targetAnimator.isActiveAndEnabled &&
                targetAnimator.runtimeAnimatorController != null)
            {
                int targetHash = snapshot.PrimaryTrack.StateOrClipHash;
                if (targetHash != 0 && targetAnimator.HasState(0, targetHash))
                {
                    float fade = snapshot.PrimaryTrack.CrossFadeSeconds;
                    if (fade > 0f)
                        targetAnimator.CrossFadeInFixedTime(targetHash, fade, 0, decision.TargetNormalizedTime);
                    else
                        targetAnimator.Play(targetHash, 0, decision.TargetNormalizedTime);
                }
            }

            if (targetAnimator.isActiveAndEnabled && targetAnimator.runtimeAnimatorController != null)
            {
                float dt = Time.deltaTime;
                if (hasMoveX) targetAnimator.SetFloat(moveXHash, snapshot.MoveX, blendDampSeconds, dt);
                if (hasMoveY) targetAnimator.SetFloat(moveYHash, snapshot.MoveY, blendDampSeconds, dt);
                if (hasSpeed) targetAnimator.SetFloat(speedHash, snapshot.Speed, blendDampSeconds, dt);
            }
        }

        public void ResetPresentation()
        {
            phaseController.Reset();
            if (targetAnimator) targetAnimator.speed = 1f;
        }

        private void CacheParameterPresence()
        {
            if (paramsCached || !targetAnimator || !targetAnimator.isInitialized) return;
            moveXHash = Animator.StringToHash(moveXParam);
            moveYHash = Animator.StringToHash(moveYParam);
            speedHash = Animator.StringToHash(speedParam);
            hasMoveX = hasMoveY = hasSpeed = false;
            foreach (var p in targetAnimator.parameters)
            {
                if (p.type != AnimatorControllerParameterType.Float) continue;
                if (p.nameHash == moveXHash) hasMoveX = true;
                else if (p.nameHash == moveYHash) hasMoveY = true;
                else if (p.nameHash == speedHash) hasSpeed = true;
            }
            paramsCached = true;
        }
    }

    /// <summary>
    /// Deterministic 2D pixel/sprite frame projection driver consuming <see cref="ActorAnimationSnapshot.OverrideFrameKey"/>.
    /// </summary>
    public sealed class SpriteFrameActorDriver : MonoBehaviour, IActorAnimationDriver
    {
        [SerializeField] private SpriteRenderer targetRenderer;
        private System.Func<string, Sprite> frameResolver;
        private string lastAppliedKey;

        public void Configure(SpriteRenderer renderer, System.Func<string, Sprite> resolver)
        {
            targetRenderer = renderer;
            frameResolver = resolver;
            lastAppliedKey = null;
        }

        public void ApplySnapshot(in ActorAnimationSnapshot snapshot, bool isProxy, bool isReconcileReplay = false)
        {
            if (!targetRenderer || !snapshot.IsValid) return;
            targetRenderer.enabled = snapshot.PrimaryTrack.IsVisible;
            if (!snapshot.PrimaryTrack.IsVisible) return;

            if (snapshot.FacingOrYaw != 0f)
                targetRenderer.flipX = snapshot.FacingOrYaw < 0f;

            string key = snapshot.OverrideFrameKey;
            if (frameResolver != null && !string.IsNullOrEmpty(key) && !string.Equals(key, lastAppliedKey, System.StringComparison.Ordinal))
            {
                var sprite = frameResolver(key);
                if (sprite)
                {
                    targetRenderer.sprite = sprite;
                    lastAppliedKey = key;
                }
            }
        }

        public void ResetPresentation()
        {
            lastAppliedKey = null;
            if (targetRenderer) targetRenderer.enabled = true;
        }
    }
}
