using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Standalone component that enrolls a character/actor renderer in
    /// <see cref="CharacterHighlightGuardRegistry"/> without coupling to rim-lighting ownership.
    /// Automatically re-registers across play generations when Domain Reload is disabled.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CharacterHighlightGuardBinding : MonoBehaviour
    {
        private Renderer target;
        private Renderer registeredTarget;
        private int registeredGeneration;

        public static CharacterHighlightGuardBinding Bind(Renderer renderer)
        {
            if (!renderer) return null;
            var binding = renderer.GetComponent<CharacterHighlightGuardBinding>();
            if (!binding)
                binding = renderer.gameObject.AddComponent<CharacterHighlightGuardBinding>();
            binding.SetTarget(renderer);
            binding.Refresh();
            return binding;
        }

        public void SetTarget(Renderer renderer)
        {
            target = renderer;
        }

        private void LateUpdate() => Refresh();

        public void Refresh()
        {
            var desired = isActiveAndEnabled && target && CharacterHighlightGuardRegistry.IsGuardEligibleRenderer(target)
                ? target
                : null;
            SyncRegistration(desired);
        }

        private void SyncRegistration(Renderer desired)
        {
            int currentGeneration = CharacterHighlightGuardRegistry.Generation;
            if (ReferenceEquals(registeredTarget, desired) &&
                (!desired || registeredGeneration == currentGeneration))
                return;

            if (!ReferenceEquals(registeredTarget, null) && registeredGeneration == currentGeneration)
                CharacterHighlightGuardRegistry.Unregister(registeredTarget);

            registeredTarget = desired;
            registeredGeneration = desired ? currentGeneration : 0;
            if (registeredTarget)
                CharacterHighlightGuardRegistry.Register(registeredTarget);
        }

        private void OnDisable() => SyncRegistration(null);

        private void OnDestroy() => SyncRegistration(null);
    }
}
