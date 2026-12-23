using System;
using UnityEngine;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Reusable single-asset configuration preset for any ZeroEngine URP game's idle/wallpaper mode.
    /// Most projects only need one preset asset and zero per-room code.
    /// </summary>
    [CreateAssetMenu(fileName = "UrpIdlePipelinePreset", menuName = "ZeroEngine/Render/URP Idle Pipeline Preset")]
    public sealed class UrpIdlePipelinePreset : ScriptableObject
    {
        [Header("Frame Pacing")]
        [Min(15)] public int visibleTargetFps = 30;
        [Range(0.25f, 10f)] public float occludedTargetFps = 1.0f;
        public bool enableLowCpuSleepWhenThrottled = true;

        [Header("Quality & Memory")]
        public bool enableCompactHdrBloom = true;
        public bool enableLowQualityPostBudget = true;
        [Min(0)] public int lowQualityMaxLevel = 1;
        public bool allowExplicitSafeTierScale;

        [Header("Room Optimizations")]
        public bool enableStaticBackdropCache = true;
        public bool enableAuxiliaryCameraHalfRatePacing = true;
        public bool enableRuntimeStaticBatching = true;

        [Header("Optional Gated Fullscreen Feature Tokens")]
        [Tooltip("Any RendererFeature whose name contains one of these tokens is gated off during idle display and restored on transition/exit.")]
        public string[] gatedIdleFeatureNameTokens =
        {
            "Voroni", "ScreenBreak", "Shockwave", "Transition", "Glitch"
        };

        public static bool MatchesAnyToken(string name, string[] tokens)
        {
            if (string.IsNullOrEmpty(name) || tokens == null || tokens.Length == 0)
                return false;

            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i];
                if (!string.IsNullOrEmpty(tok) && name.IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
    }
}
