using System;
using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    public enum UrpIdleBackdropMode
    {
        Auto = 0,
        ForceEnable = 1,
        Disable = 2
    }

    public enum UrpIdleAuxCameraMode
    {
        HalfRateWhenStationary = 0,
        FullRate = 1
    }

    /// <summary>
    /// Optional declarative override component for any idle/wallpaper room prefab.
    /// Zero configuration is required by default: UrpIdleSceneOptimizer automatically scans
    /// depth/opaque demand, renderer features, static meshes, and auxiliary cameras without this component.
    /// Attach only when a specific room needs custom pacing or budget hints.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class UrpIdleRoomHint : MonoBehaviour
    {
        [Min(0)]
        [Tooltip("0 uses the session default visible FPS.")]
        public int overrideVisibleFps;

        [Tooltip("Auto lets the conservative backdrop cache decide safely; Disable bypasses it for this room.")]
        public UrpIdleBackdropMode staticBackdropMode = UrpIdleBackdropMode.Auto;

        [Tooltip("HalfRateWhenStationary paces offscreen reflection/auxiliary cameras at half rate with zero visual drift.")]
        public UrpIdleAuxCameraMode auxiliaryCameraMode = UrpIdleAuxCameraMode.HalfRateWhenStationary;

        [Tooltip("Force _CameraDepthTexture on even if automatic shader/volume scanning did not detect a consumer.")]
        public bool forceDepthTexture;

        [Tooltip("Force _CameraOpaqueTexture on even if automatic shader/volume scanning did not detect a consumer.")]
        public bool forceOpaqueTexture;

        [Tooltip("Disable automatic runtime static mesh batching for this room (e.g. if meshes deform or move via script).")]
        public bool disableRuntimeStaticBatching;

        [Tooltip("Extra shader name substrings treated as animated when partitioning static geometry or batching.")]
        public string[] extraAnimatedShaderTokens = Array.Empty<string>();
    }
}
