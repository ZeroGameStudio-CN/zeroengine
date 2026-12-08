using System;
using UnityEngine;
using UnityEngine.InputSystem;
using ZeroEngine.Display;

namespace ZeroEngine.PlayerSettings
{
    /// <summary>
    /// Turnkey ScriptableObject configuration for full-ZeroEngine games.
    /// Assign one asset to StandardSettingsBootstrap to wire Display, Audio, Input, Localization,
    /// Accessibility, and Persistence with zero boilerplate.
    /// </summary>
    [CreateAssetMenu(
        fileName = "PlayerSettingsConfig",
        menuName = "ZeroEngine/Services/Player Settings Config",
        order = 20)]
    public sealed class PlayerSettingsConfigAsset : ScriptableObject
    {
        [Header("Display")]
        [SerializeField] private DisplayPolicyAsset displayPolicy;
        [SerializeField] private bool includeConfineCursor = false;
        [SerializeField] private bool autoCreateDisplayRuntimeHost = true;

        [Header("Storage")]
        [SerializeField] private string storageKeyPrefix = "ZeroEngine.Settings";
        [SerializeField] private bool preferSaveManager = true;

        [Header("Subsystems")]
        [SerializeField] private InputActionAsset inputActions;
        [SerializeField] private bool bindUnityLocalization = true;
        [SerializeField] private string[] fallbackLocaleCodes = { "en", "zh-CN" };

        [Header("Defaults")]
        [SerializeField] private StandardSettingsDefaults defaults = new();

        public DisplayPolicyAsset DisplayPolicy => displayPolicy;
        public bool IncludeConfineCursor => includeConfineCursor;
        public bool AutoCreateDisplayRuntimeHost => autoCreateDisplayRuntimeHost;
        public string StorageKeyPrefix => string.IsNullOrWhiteSpace(storageKeyPrefix) ? "ZeroEngine.Settings" : storageKeyPrefix;
        public bool PreferSaveManager => preferSaveManager;
        public InputActionAsset InputActions => inputActions;
        public bool BindUnityLocalization => bindUnityLocalization;
        public string[] FallbackLocaleCodes => fallbackLocaleCodes ?? Array.Empty<string>();
        public StandardSettingsDefaults Defaults => defaults ?? new StandardSettingsDefaults();

        public DisplayPolicy CreateRuntimeDisplayPolicy() =>
            displayPolicy != null ? displayPolicy.CreateRuntimePolicy() : ZeroEngine.Display.DisplayPolicy.CreateDefault();
    }
}
