using System;
using UnityEngine;
using ZeroEngine.Core;
using ZeroEngine.Save;
using ZeroEngine.Timing;

namespace ZeroEngine.EnvironmentSystem
{
    public enum WeatherType { Clear, Cloudy, Rain, Snow, Fog, Storm, Sandstorm, Custom }
    public enum TimeOfDay { Dawn, Day, Dusk, Night }
    public enum EnvironmentEventType { TimeChanged, HourChanged, TimeOfDayChanged, WeatherChanged, WeatherTransitionStarted, WeatherTransitionCompleted }

    public readonly struct EnvironmentEventArgs
    {
        public readonly EnvironmentEventType Type;
        public readonly float CurrentHour;
        public readonly int HourInt;
        public readonly TimeOfDay TimeOfDay;
        public readonly TimeOfDay PreviousTimeOfDay;
        public readonly WeatherType Weather;
        public readonly WeatherType PreviousWeather;

        private EnvironmentEventArgs(EnvironmentEventType type, float currentHour = 0f, int hourInt = 0,
            TimeOfDay timeOfDay = default, TimeOfDay previousTimeOfDay = default, WeatherType weather = default, WeatherType previousWeather = default)
        {
            Type = type; CurrentHour = currentHour; HourInt = hourInt;
            TimeOfDay = timeOfDay; PreviousTimeOfDay = previousTimeOfDay; Weather = weather; PreviousWeather = previousWeather;
        }

        public static EnvironmentEventArgs TimeChanged(float hour) => new(EnvironmentEventType.TimeChanged, currentHour: hour);
        public static EnvironmentEventArgs HourChanged(int hour) => new(EnvironmentEventType.HourChanged, hourInt: hour);
        public static EnvironmentEventArgs TimeOfDayChanged(TimeOfDay current, TimeOfDay previous) => new(EnvironmentEventType.TimeOfDayChanged, timeOfDay: current, previousTimeOfDay: previous);
        public static EnvironmentEventArgs WeatherChanged(WeatherType current, WeatherType previous) => new(EnvironmentEventType.WeatherChanged, weather: current, previousWeather: previous);
        public static EnvironmentEventArgs WeatherTransitionStarted(WeatherType from, WeatherType to) => new(EnvironmentEventType.WeatherTransitionStarted, weather: to, previousWeather: from);
        public static EnvironmentEventArgs WeatherTransitionCompleted(WeatherType weather) => new(EnvironmentEventType.WeatherTransitionCompleted, weather: weather);
    }

    [Serializable]
    public class WeatherPresetData
    {
        public WeatherType WeatherType = WeatherType.Clear;
        [TextArea(2, 3)] public string Description;
        [Header("VFX")] public GameObject VfxPrefab;
        public Vector3 VfxOffset = new(0, 10, 0);
        [Header("Fog Override")] public bool OverrideFog;
        public bool EnableFog = true;
        public Color FogColor = Color.gray;
        [Range(0f, 0.1f)] public float FogDensity = 0.02f;
        [Header("Lighting")] [Range(0f, 2f)] public float LightIntensityMultiplier = 1f;
        [Header("Transition")] public float TransitionDuration = 2f;
        [Header("Audio")] public AudioClip AmbientSound;
        [Range(0f, 1f)] public float AmbientVolume = 0.5f;
    }

    [CreateAssetMenu(fileName = "WeatherPreset", menuName = "ZeroEngine/Environment/Weather Preset")]
    public class WeatherPresetSO : ScriptableObject
    {
        public WeatherPresetData Data = new();
        public WeatherType WeatherType => Data.WeatherType;
        public GameObject VfxPrefab => Data.VfxPrefab;
        public Vector3 VfxOffset => Data.VfxOffset;
        public bool OverrideFog => Data.OverrideFog;
        public bool EnableFog => Data.EnableFog;
        public Color FogColor => Data.FogColor;
        public float FogDensity => Data.FogDensity;
        public float LightIntensityMultiplier => Data.LightIntensityMultiplier;
        public float TransitionDuration => Data.TransitionDuration;
        public AudioClip AmbientSound => Data.AmbientSound;
        public float AmbientVolume => Data.AmbientVolume;
    }

    public class TimeManager : MonoSingleton<TimeManager>, ISaveable
    {
        [Header("Time Settings")]
        [SerializeField, Range(0f, 24f)] private float _currentHour = 12f;
        [SerializeField, Range(0f, 3600f)] private float _timeScale = 60f;
        [SerializeField] private bool _isPaused;
        [SerializeField] private WorldClockDeltaPolicy _deltaPolicy = WorldClockDeltaPolicy.ScaledUnityDeltaTime;
        [Header("Time of Day Thresholds")]
        [SerializeField] private float _dawnStart = 5f;
        [SerializeField] private float _dayStart = 7f;
        [SerializeField] private float _duskStart = 17f;
        [SerializeField] private float _nightStart = 19f;
        [Header("Debug")]
        [SerializeField] private bool _debugMode;

        public event Action<EnvironmentEventArgs> OnEnvironmentEvent;
        public event Action<float> OnTimeChanged;
        public event Action<int> OnHourChanged;
        public event Action<TimeOfDay> OnTimeOfDayChanged;

        private int _lastHour = -1;
        private TimeOfDay _lastTimeOfDay = (TimeOfDay)(-1);

        public float CurrentHour => _currentHour;
        public float NormalizedTime => _currentHour / 24f;
        public int CurrentHourInt => Mathf.FloorToInt(_currentHour);
        public bool IsPaused => _isPaused;
        public float TimeScale { get => _timeScale; set => _timeScale = Mathf.Max(0, value); }
        public WorldClockDeltaPolicy DeltaPolicy { get => _deltaPolicy; set => _deltaPolicy = value; }
        public TimeOfDay CurrentTimeOfDay => _currentHour >= _nightStart || _currentHour < _dawnStart ? TimeOfDay.Night
            : _currentHour >= _duskStart ? TimeOfDay.Dusk : _currentHour >= _dayStart ? TimeOfDay.Day : TimeOfDay.Dawn;

        public string SaveKey => "TimeManager";
        public void Register() => SaveSlotManager.Instance?.Register(this);
        public void Unregister() => SaveSlotManager.Instance?.Unregister(this);
        public object ExportSaveData() => new TimeSaveData { CurrentHour = _currentHour, TimeScale = _timeScale, IsPaused = _isPaused };

        public void ImportSaveData(object data)
        {
            if (data is not TimeSaveData saveData) return;
            _currentHour = saveData.CurrentHour; _timeScale = saveData.TimeScale; _isPaused = saveData.IsPaused;
            _lastHour = -1; _lastTimeOfDay = (TimeOfDay)(-1);
        }

        public void ResetToDefault() { _currentHour = 12f; _timeScale = 60f; _isPaused = false; _lastHour = -1; _lastTimeOfDay = (TimeOfDay)(-1); }
        private void Start() => Register();
        protected override void OnDestroy() { Unregister(); base.OnDestroy(); }

        private void Update()
        {
            if (_isPaused) return;
            float dt = _deltaPolicy == WorldClockDeltaPolicy.ScaledUnityDeltaTime ? Time.deltaTime : Time.unscaledDeltaTime;
            AdvanceSeconds(dt, _deltaPolicy == WorldClockDeltaPolicy.UnscaledWorldClockDomain);
        }

        public void SetTime(float hour) { _currentHour = Mathf.Repeat(hour, 24f); _lastHour = -1; _lastTimeOfDay = (TimeOfDay)(-1); Log($"时间设置为: {hour:F2}"); }
        public void SetTimeOfDay(TimeOfDay tod) => SetTime(tod switch { TimeOfDay.Dawn => _dawnStart, TimeOfDay.Day => 12f, TimeOfDay.Dusk => _duskStart, _ => _nightStart });
        public void Pause() => _isPaused = true;
        public void Resume() => _isPaused = false;
        public void SetPaused(bool paused) => _isPaused = paused;
        public void AdvanceHours(float hours) => AdvanceHoursInternal(hours);

#if UNITY_INCLUDE_TESTS
        public void AdvanceUnscaledSecondsForTests(float unscaledSeconds)
        {
            if (!_isPaused) AdvanceSeconds(unscaledSeconds, _deltaPolicy == WorldClockDeltaPolicy.UnscaledWorldClockDomain);
        }
#endif

        public string GetFormattedTime()
        {
            int hour = CurrentHourInt, minute = Mathf.FloorToInt((_currentHour - hour) * 60);
            return $"{hour:D2}:{minute:D2}";
        }

        private void AdvanceSeconds(float deltaSeconds, bool applyWorldClockScale)
        {
            float seconds = Mathf.Max(0f, deltaSeconds);
            if (applyWorldClockScale) seconds *= TimeControlLocator.Service.GetScale(TimeDomainIds.WorldClock);
            AdvanceHoursInternal((seconds / 3600f) * _timeScale);
        }

        private void AdvanceHoursInternal(float hours)
        {
            _currentHour = Mathf.Repeat(_currentHour + hours, 24f);
            OnTimeChanged?.Invoke(_currentHour);
            int hourInt = CurrentHourInt;
            if (hourInt != _lastHour)
            {
                _lastHour = hourInt;
                OnHourChanged?.Invoke(hourInt);
                OnEnvironmentEvent?.Invoke(EnvironmentEventArgs.HourChanged(hourInt));
                Log($"小时变更: {hourInt}:00");
            }
            TimeOfDay currentToD = CurrentTimeOfDay;
            if (currentToD != _lastTimeOfDay)
            {
                TimeOfDay prev = _lastTimeOfDay;
                _lastTimeOfDay = currentToD;
                OnTimeOfDayChanged?.Invoke(currentToD);
                OnEnvironmentEvent?.Invoke(EnvironmentEventArgs.TimeOfDayChanged(currentToD, prev));
                Log($"时间段变更: {prev} -> {currentToD}");
            }
        }

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("ZEROENGINE_DEBUG")]
        private void Log(string message) { if (_debugMode) Debug.Log($"[Time] {message}"); }
    }

    [Serializable]
    public class TimeSaveData { public float CurrentHour; public float TimeScale; public bool IsPaused; }
}
