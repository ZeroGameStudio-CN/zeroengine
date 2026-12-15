using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Localization.Settings;
using ZeroEngine.Audio;
using ZeroEngine.Core;
using ZeroEngine.Display;
using ZeroEngine.Save;

namespace ZeroEngine.PlayerSettings
{
    /// <summary>
    /// Concrete turnkey bootstrap for full-ZeroEngine projects.
    /// Place once on a persistent bootstrap prefab with a PlayerSettingsConfigAsset to initialize
    /// IDisplayService, DisplayRuntimeHost, and ISettingsService with a single display writer.
    /// </summary>
    public class StandardSettingsBootstrap : SettingsBootstrap
    {
        [SerializeField] private PlayerSettingsConfigAsset config;

        private IDisplayService _ownedDisplayService;
        private DisplaySettingsApplier _displayApplier;

        public PlayerSettingsConfigAsset Config
        {
            get => config;
            set => config = value;
        }

        public IDisplayService DisplayService => _ownedDisplayService;
        public DisplaySettingsApplier DisplayApplier => _displayApplier;
        public InputSettingsApplier InputApplier { get; private set; }

        protected virtual IDisplayService CreateDisplayService(DisplayPolicy policy) =>
            new DisplayService(policy);

        protected virtual ISettingsStore CreateStore(string keyPrefix, bool preferSaveManager)
        {
            if (preferSaveManager)
            {
                SaveManager saveManager = FindFirstObjectByType<SaveManager>();
                if (saveManager != null)
                    return new SaveManagerSettingsStore(saveManager, keyPrefix);
            }
            return new PlayerPrefsSettingsStore(keyPrefix);
        }

        protected virtual void ApplyInputPreferences(SettingsSnapshot snapshot) { }
        protected virtual void ApplyAccessibilityPreferences(SettingsSnapshot snapshot) { }

        protected override SettingsService CreateService()
        {
            DisplayPolicy displayPolicy = config != null ? config.CreateRuntimeDisplayPolicy() : DisplayPolicy.CreateDefault();
            StandardSettingsDefaults defaults = config != null ? config.Defaults : new StandardSettingsDefaults();
            bool includeConfineCursor = config != null && config.IncludeConfineCursor;

            if (string.IsNullOrEmpty(defaults.QualityName) || !QualitySettings.names.Contains(defaults.QualityName))
            {
                if (QualitySettings.names.Length > 0)
                    defaults.QualityName = QualitySettings.names[Mathf.Clamp(QualitySettings.GetQualityLevel(), 0, QualitySettings.names.Length - 1)];
            }

            _ownedDisplayService = CreateDisplayService(displayPolicy);
            _displayApplier = new DisplaySettingsApplier(_ownedDisplayService);

            var definitions = StandardSettingsCatalog.Create(
                defaults,
                ResolveLocaleOptions,
                () => QualitySettings.names.Length > 0 ? QualitySettings.names : new[] { defaults.QualityName },
                _ownedDisplayService.Capabilities,
                includeConfineCursor);

            var appliers = new List<ISettingApplier> { _displayApplier };

            AudioManager audioManager = FindFirstObjectByType<AudioManager>();
            if (audioManager != null)
                appliers.Add(new AudioSettingsApplier(audioManager));
            else
                appliers.Add(new NoOpApplier(StandardSettingIds.MasterVolume, StandardSettingIds.MusicVolume, StandardSettingIds.SfxVolume));

            bool useLocalization = config != null && config.BindUnityLocalization;
            if (useLocalization && LocalizationSettings.HasSettings)
                appliers.Add(new LocalizationSettingsApplier());
            else
                appliers.Add(new NoOpApplier(StandardSettingIds.Locale));

            if (config != null && config.InputActions != null)
            {
                InputApplier = new InputSettingsApplier(config.InputActions, ApplyInputPreferences);
                appliers.Add(InputApplier);
            }
            else
                appliers.Add(new NoOpApplier(
                    StandardSettingIds.PointerSensitivity, StandardSettingIds.GamepadSensitivity,
                    StandardSettingIds.GamepadDeadzone, StandardSettingIds.InvertY,
                    StandardSettingIds.Vibration, StandardSettingIds.GlyphStyle,
                    StandardSettingIds.BindingOverrides));

            appliers.Add(new AccessibilitySettingsApplier(ApplyAccessibilityPreferences));

            string prefix = config != null ? config.StorageKeyPrefix : "ZeroEngine.Settings";
            bool preferSave = config == null || config.PreferSaveManager;
            ISettingsStore store = CreateStore(prefix, preferSave);

            return new SettingsService(new SettingsCatalog(definitions), store, appliers);
        }

        protected override void OnServiceRegistered(ISettingsService service)
        {
            if (_ownedDisplayService != null)
            {
                ServiceRegistry.Register<IDisplayService>(_ownedDisplayService);
                if ((config == null || config.AutoCreateDisplayRuntimeHost) && Application.isPlaying)
                    DisplayRuntimeHost.EnsureCreated(_ownedDisplayService);
            }
        }

        protected override void OnBeforeUnregisterService(ISettingsService service)
        {
            InputApplier?.Bindings.Dispose();
            InputApplier = null;
            if (_ownedDisplayService != null)
            {
                ServiceRegistry.Unregister(_ownedDisplayService);
                _ownedDisplayService = null;
            }
        }

        private IReadOnlyList<string> ResolveLocaleOptions()
        {
            if (LocalizationSettings.HasSettings && LocalizationSettings.AvailableLocales?.Locales?.Count > 0)
                return LocalizationSettings.AvailableLocales.Locales.Select(x => x.Identifier.Code).ToArray();

            string[] fallback = config != null ? config.FallbackLocaleCodes : Array.Empty<string>();
            if (fallback.Length > 0)
                return fallback;

            string defLocale = config?.Defaults?.LocaleCode ?? "en";
            return new[] { defLocale };
        }

        private sealed class NoOpApplier : ISettingApplier
        {
            public NoOpApplier(params SettingId[] ids) => SettingIds = ids;
            public IReadOnlyCollection<SettingId> SettingIds { get; }

            public Task<SettingApplyResult> ApplyAsync(SettingsSnapshot snapshot, CancellationToken cancellationToken) =>
                Task.FromResult(SettingApplyResult.Applied());
        }
    }
}
