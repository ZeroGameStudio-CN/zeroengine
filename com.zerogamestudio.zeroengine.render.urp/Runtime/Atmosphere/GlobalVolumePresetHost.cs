using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Self-managed persistent additive global URP <see cref="Volume"/> host for player-selectable
    /// visual style / color-grading presets. Uses <see cref="Volume.sharedProfile"/> and
    /// <see cref="HideFlags.DontSave"/> so serialized scene and profile assets are never mutated,
    /// and avoids spawning a host <see cref="GameObject"/> while inactive.
    /// </summary>
    public sealed class GlobalVolumePresetHost : IDisposable
    {
        public const float DefaultPriority = 200f;

        private readonly string _name;
        private readonly float _priority;
        private readonly int _layer;
        private readonly bool _dontDestroyOnLoad;
        private GameObject _hostObject;
        private Volume _volume;
        private VolumeProfile _profile;
        private float _weight;
        private bool _disposed;

        public GlobalVolumePresetHost(
            string name = "ZeroEngine.GlobalVolumePresetHost",
            float priority = DefaultPriority,
            int layer = 0,
            bool dontDestroyOnLoad = true)
        {
            _name = string.IsNullOrWhiteSpace(name) ? "ZeroEngine.GlobalVolumePresetHost" : name;
            _priority = float.IsNaN(priority) || float.IsInfinity(priority) ? DefaultPriority : priority;
            _layer = Mathf.Clamp(layer, 0, 31);
            _dontDestroyOnLoad = dontDestroyOnLoad;
        }

        public Volume Volume => _volume;
        public VolumeProfile CurrentProfile => _profile;
        public float CurrentWeight => _weight;
        public float Priority => _priority;
        public bool IsActive => !_disposed && _volume != null && _volume.enabled && _profile != null && _weight > 0f;

        public void Apply(VolumeProfile profile, float weight = 1f)
        {
            if (_disposed) return;

            float clamped = float.IsNaN(weight) || float.IsInfinity(weight) ? 0f : Mathf.Clamp01(weight);
            bool active = profile != null && clamped > 0f;

            if (!active)
            {
                _profile = null;
                _weight = 0f;
                if (_volume != null)
                {
                    _volume.sharedProfile = null;
                    _volume.weight = 0f;
                    _volume.enabled = false;
                }
                return;
            }

            if (_volume != null && ReferenceEquals(_profile, profile) && Mathf.Approximately(_weight, clamped) && _volume.enabled)
                return;

            EnsureVolume();
            _profile = profile;
            _weight = clamped;
            _volume.sharedProfile = profile;
            _volume.weight = clamped;
            _volume.enabled = true;
        }

        public void Clear() => Apply(null, 0f);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _profile = null;
            _weight = 0f;

            if (_volume != null)
            {
                _volume.sharedProfile = null;
                _volume.weight = 0f;
                _volume.enabled = false;
            }

            if (_hostObject != null)
            {
                if (Application.isPlaying) Object.Destroy(_hostObject);
                else Object.DestroyImmediate(_hostObject);
            }

            _volume = null;
            _hostObject = null;
        }

        private void EnsureVolume()
        {
            if (_hostObject != null && _volume != null) return;

            _hostObject = new GameObject(_name)
            {
                layer = _layer,
                hideFlags = Application.isPlaying
                    ? HideFlags.DontSaveInBuild
                    : HideFlags.DontSave
            };

            if (_dontDestroyOnLoad && Application.isPlaying)
                Object.DontDestroyOnLoad(_hostObject);

            _volume = _hostObject.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = _priority;
            _volume.weight = 0f;
            _volume.enabled = false;
        }
    }
}
