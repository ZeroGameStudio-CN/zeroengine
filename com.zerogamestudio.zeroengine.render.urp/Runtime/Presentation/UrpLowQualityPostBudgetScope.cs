using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Idempotent URP global Volume scope that applies a low-quality post-processing budget
    /// (DepthOfField Off + Quarter-res Bloom) when active, protecting low-end iGPUs (e.g. Intel UHD 730)
    /// while leaving Medium+ quality untouched. Restores cleanly on Disable/Dispose.
    /// </summary>
    public sealed class UrpLowQualityPostBudgetScope : System.IDisposable
    {
        private Volume _volume;
        private VolumeProfile _profile;
        private bool _disposed;

        public bool IsActive => _volume != null && _volume.enabled;

        /// <summary>
        /// Ensures the override Volume matches <paramref name="shouldApply"/>.
        /// Creates lazily on first enable and destroys cleanly when disabled or disposed.
        /// </summary>
        public void Sync(bool shouldApply, int lowQualityMaxLevel = 1, bool useCurrentQualityLevel = false)
        {
            if (_disposed)
                return;

            bool active = useCurrentQualityLevel
                ? QualitySettings.GetQualityLevel() <= lowQualityMaxLevel
                : shouldApply;

            if (!active)
            {
                Release();
                return;
            }

            if (_volume != null)
            {
                if (!_volume.enabled)
                    _volume.enabled = true;
                return;
            }

            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.name = "ZE Low Quality Post Budget";
            _profile.hideFlags = HideFlags.HideAndDontSave;

            DepthOfField dof = _profile.Add<DepthOfField>();
            dof.mode.overrideState = true;
            dof.mode.value = DepthOfFieldMode.Off;

            Bloom bloom = _profile.Add<Bloom>();
            bloom.downscale.overrideState = true;
            bloom.downscale.value = BloomDownscaleMode.Quarter;

            var host = new GameObject("ZE Low Quality Post Budget")
            {
                hideFlags = Application.isPlaying
                    ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild)
                    : HideFlags.HideAndDontSave
            };
            if (Application.isPlaying)
                Object.DontDestroyOnLoad(host);

            _volume = host.AddComponent<Volume>();
            _volume.isGlobal = true;
            _volume.priority = float.MaxValue;
            _volume.weight = 1f;
            _volume.sharedProfile = _profile;
        }

        public void Release()
        {
            if (_volume != null)
            {
                _volume.enabled = false;
                DestroyObject(_volume.gameObject);
                _volume = null;
            }

            if (_profile != null)
            {
                DestroyObject(_profile);
                _profile = null;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Release();
        }

        private static void DestroyObject(Object target)
        {
            if (!target)
                return;
            if (Application.isPlaying)
                Object.Destroy(target);
            else
                Object.DestroyImmediate(target);
        }
    }
}
