using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Core;
using ZeroEngine.Save;

namespace ZeroEngine.EnvironmentSystem
{
    /// <summary>Owns weather state, lookup, save data, and events; visuals delegate to an explicit adapter.</summary>
    public class WeatherManager : MonoSingleton<WeatherManager>, ISaveable
    {
        [Header("Current Weather")]
        [SerializeField] private WeatherPresetSO _currentWeather;
        [Header("Available Presets")]
        [SerializeField] private List<WeatherPresetSO> _weatherPresets = new();
        [Header("Presentation (Optional)")]
        [Tooltip("Leave empty for state-only weather. Assign an IWeatherPresentationAdapter to opt into visuals and audio.")]
        [SerializeField] private MonoBehaviour _presentationAdapterBehaviour;
        [Header("Debug")]
        [SerializeField] private bool _debugMode;

        public event Action<EnvironmentEventArgs> OnEnvironmentEvent;
        private readonly Dictionary<WeatherType, WeatherPresetSO> _presetLookup = new();
        private IWeatherPresentationAdapter _presentationAdapter;

        public WeatherPresetSO CurrentWeather => _currentWeather;
        public WeatherType CurrentWeatherType => _currentWeather != null ? _currentWeather.WeatherType : WeatherType.Clear;
        public bool HasPresentationAdapter => _presentationAdapter != null;

        public string SaveKey => "WeatherManager";
        public void Register() => SaveSlotManager.Instance?.Register(this);
        public void Unregister() => SaveSlotManager.Instance?.Unregister(this);
        public object ExportSaveData() => new WeatherSaveData { CurrentWeatherType = CurrentWeatherType };
        public void ImportSaveData(object data) { if (data is WeatherSaveData saveData) SetWeather(saveData.CurrentWeatherType); }

        public void ResetToDefault()
        {
            ClearWeather();
            if (_weatherPresets.Count > 0) SetWeather(_weatherPresets[0]);
        }

        protected override void Awake() { base.Awake(); ResolvePresentationAdapter(); BuildPresetLookup(); }
        private void Start() { Register(); if (_currentWeather != null) PresentWeather(_currentWeather, WeatherType.Clear, true); }
        protected override void OnDestroy() { Unregister(); base.OnDestroy(); }

        public void SetWeather(WeatherPresetSO preset)
        {
            if (preset == null || preset == _currentWeather) return;
            WeatherType previousType = CurrentWeatherType;
            _currentWeather = preset;
            PresentWeather(preset, previousType, false);
            OnEnvironmentEvent?.Invoke(EnvironmentEventArgs.WeatherChanged(preset.WeatherType, previousType));
            Log($"天气变更: {previousType} -> {preset.WeatherType}");
        }

        public void SetWeather(WeatherType type) { if (GetPreset(type) is { } preset) SetWeather(preset); }
        public WeatherPresetSO GetPreset(WeatherType type) => _presetLookup.TryGetValue(type, out var preset) ? preset : null;

        public void ClearWeather()
        {
            WeatherType previousType = CurrentWeatherType;
            _currentWeather = null;
            _presentationAdapter?.ClearWeatherPresentation(previousType);
        }

        public void RegisterPreset(WeatherPresetSO preset)
        {
            if (preset == null) return;
            if (!_weatherPresets.Contains(preset)) _weatherPresets.Add(preset);
            _presetLookup[preset.WeatherType] = preset;
        }

#if UNITY_INCLUDE_TESTS
        public void ConfigurePresentationAdapterForTests(MonoBehaviour adapterBehaviour)
        {
            _presentationAdapterBehaviour = adapterBehaviour;
            ResolvePresentationAdapter();
        }
#endif

        private void ResolvePresentationAdapter()
        {
            _presentationAdapter = null;
            if (_presentationAdapterBehaviour == null) return;
            if (_presentationAdapterBehaviour is not IWeatherPresentationAdapter adapter)
                throw new InvalidOperationException(
                    $"Weather presentation component '{_presentationAdapterBehaviour.GetType().FullName}' must implement {nameof(IWeatherPresentationAdapter)}.");
            _presentationAdapter = adapter;
        }

        private void BuildPresetLookup()
        {
            _presetLookup.Clear();
            foreach (var preset in _weatherPresets) if (preset != null) _presetLookup[preset.WeatherType] = preset;
        }

        private void PresentWeather(WeatherPresetSO preset, WeatherType previousType, bool immediate)
            => _presentationAdapter?.ApplyWeatherPresentation(new WeatherPresentationContext(previousType, preset.WeatherType, preset, immediate));

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("ZEROENGINE_DEBUG")]
        private void Log(string message) { if (_debugMode) Debug.Log($"[Weather] {message}"); }
    }

    [Serializable]
    public class WeatherSaveData { public WeatherType CurrentWeatherType; }
}
