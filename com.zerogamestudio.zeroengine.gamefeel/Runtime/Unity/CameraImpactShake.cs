using System;
using UnityEngine;

namespace ZeroEngine.GameFeel.Unity
{
    /// <summary>
    /// Legacy single-impulse camera shake facade retained for backwards compatibility.
    /// Delegates to <see cref="CameraShakeHost"/> on the same Camera so only one component writes camera pose.
    /// </summary>
    [Obsolete("Use CameraShakeHost for unified multi-layer camera shake.")]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Camera))]
    public sealed class CameraImpactShake : MonoBehaviour
    {
        private CameraShakeHost host;
        private CameraShakeHandle activeHandle;
        private float activeWorldAmplitude;

        public bool IsPlaying => activeHandle.IsValid && host && host.IsPlaying(activeHandle);

        public bool Play(Vector2 direction, float worldAmplitude, float seconds)
        {
            if (!isActiveAndEnabled || !float.IsFinite(seconds) || seconds <= 0f
                || !float.IsFinite(worldAmplitude) || worldAmplitude <= 0f
                || !float.IsFinite(direction.x) || !float.IsFinite(direction.y))
                return false;
            if (IsPlaying && worldAmplitude < activeWorldAmplitude)
                return false;

            var targetHost = EnsureHost();
            if (!targetHost || !targetHost.isActiveAndEnabled)
                return false;

            float viewportHeight = Mathf.Max(0.01f, targetHost.ResolveViewportWorldHeight());
            float normalizedAmplitude = worldAmplitude / viewportHeight;
            var spec = new CameraShakeSpec(
                amplitude: normalizedAmplitude,
                frequency: 24f,
                sustainSeconds: 0f,
                decaySeconds: seconds,
                axes: CameraShakeAxes.XY,
                stacking: CameraShakeStackingMode.Additive,
                directionalWeight: 1f);

            if (activeHandle.IsValid)
                targetHost.Cancel(activeHandle);

            var request = new CameraShakeRequest(
                spec: spec,
                layer: CameraShakeLayer.Impact,
                role: CameraShakeRole.Normal,
                directionX: direction.x,
                directionY: direction.y);
            activeHandle = targetHost.Submit(in request);
            activeWorldAmplitude = activeHandle.IsValid ? worldAmplitude : 0f;
            return activeHandle.IsValid;
        }

        public void Stop()
        {
            if (activeHandle.IsValid && host)
                host.Cancel(activeHandle);
            activeHandle = default;
            activeWorldAmplitude = 0f;
        }

        private void OnDisable() => Stop();

        private CameraShakeHost EnsureHost()
        {
            if (!host)
            {
                if (!TryGetComponent(out host))
                    host = gameObject.AddComponent<CameraShakeHost>();
            }
            return host;
        }
    }
}
