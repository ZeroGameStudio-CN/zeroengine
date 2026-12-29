#if ZE_MULTIPLAYER_HAS_UI
using System;
using UnityEngine;

namespace ZeroEngine.Multiplayer.UI
{
    /// <summary>
    /// Strictly opt-in (default OFF) desktop hardware cursor scope so multiplayer cursor styling never
    /// conflicts with <c>ZeroEngine.Display 2.3.0</c>'s <c>CursorService</c>.
    /// Applies proportional hotspot scaling and macOS Retina <see cref="CursorMode.ForceSoftware"/>, and
    /// guarantees <c>Cursor.SetCursor(null, ...)</c> is ALWAYS invoked BEFORE destroying any owned scaled Texture2D.
    /// Compiles safely as a no-op on mobile and console targets.
    /// </summary>
    public sealed class MultiplayerHardwareCursorScope : IDisposable
    {
        private bool _isEnabled;
        private int _targetCursorSize = 64;
        private Texture2D _ownedScaledTexture;
        private bool _ownsAppliedTexture;
        private bool _isActive;
        private bool _disposed;
        private string _activeStyleKey = string.Empty;

        /// <summary>Optional test/platform override for <see cref="Cursor.SetCursor"/>.</summary>
        public Action<Texture2D, Vector2, CursorMode> SetCursorAction { get; set; }

        /// <summary>Optional test override for destroying owned scaled textures.</summary>
        public Action<UnityEngine.Object> DestroyTextureAction { get; set; }

        /// <summary>Optional test override for platform detection (e.g. simulating macOS Retina).</summary>
        public Func<RuntimePlatform> PlatformProvider { get; set; }

        /// <summary>Optional test override for creating scaled cursor textures without GPU blit.</summary>
        public Func<Texture2D, int, Texture2D> ScaleTextureFunc { get; set; }

#pragma warning disable CS0067 // Raised only on desktop targets (UNITY_STANDALONE || UNITY_EDITOR)
        public event Action<string> LocalCursorStyleChanged;
#pragma warning restore CS0067

        /// <summary>Defaults to <c>false</c> (opt-in). Disabling immediately restores the system cursor.</summary>
        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled == value)
                {
                    return;
                }

                _isEnabled = value;
                if (!_isEnabled)
                {
                    RestoreSystemCursor();
                }
            }
        }

        public int TargetCursorSize
        {
            get => _targetCursorSize;
            set => _targetCursorSize = Mathf.Clamp(value, 16, 256);
        }

        public bool IsActive => _isActive;
        public string ActiveStyleKey => _activeStyleKey;
        public Texture2D OwnedScaledTexture => _ownedScaledTexture;

        /// <summary>
        /// Applies a scaled hardware cursor when <see cref="IsEnabled"/> is true on Standalone/Editor platforms.
        /// Returns <c>false</c> without touching the OS cursor when disabled or on non-desktop targets.
        /// </summary>
        public bool ApplyCursor(Texture2D sourceTexture, Vector2 defaultHotspot, string styleKey = "")
        {
            if (_disposed || !_isEnabled)
            {
                return false;
            }

#if UNITY_STANDALONE || UNITY_EDITOR
            if (sourceTexture == null || sourceTexture.width <= 0 || sourceTexture.height <= 0)
            {
                RestoreSystemCursor();
                return false;
            }

            RuntimePlatform platform = PlatformProvider != null ? PlatformProvider() : Application.platform;
            CursorMode mode = platform == RuntimePlatform.OSXPlayer || platform == RuntimePlatform.OSXEditor
                ? CursorMode.ForceSoftware
                : CursorMode.Auto;

            int targetSize = _targetCursorSize;
            Texture2D nextOwned = ScaleTextureFunc != null
                ? ScaleTextureFunc(sourceTexture, targetSize)
                : ScaleTextureGpu(sourceTexture, targetSize, targetSize);

            if (nextOwned == null)
            {
                RestoreSystemCursor();
                return false;
            }

            Vector2 scaledHotspot = ComputeProportionalHotspot(defaultHotspot, sourceTexture.width, sourceTexture.height, targetSize);
            Texture2D previousOwned = _ownsAppliedTexture ? _ownedScaledTexture : null;

            InvokeSetCursor(nextOwned, scaledHotspot, mode);
            _ownedScaledTexture = nextOwned;
            _ownsAppliedTexture = !ReferenceEquals(nextOwned, sourceTexture);
            _isActive = true;

            if (previousOwned != null && !ReferenceEquals(previousOwned, nextOwned))
            {
                InvokeDestroy(previousOwned);
            }

            string normalizedKey = styleKey ?? string.Empty;
            if (!string.Equals(_activeStyleKey, normalizedKey, StringComparison.Ordinal))
            {
                _activeStyleKey = normalizedKey;
                LocalCursorStyleChanged?.Invoke(_activeStyleKey);
            }

            return true;
#else
            return false;
#endif
        }

        /// <summary>
        /// Restores the OS system cursor FIRST and THEN destroys any owned scaled <see cref="Texture2D"/>.
        /// </summary>
        public void RestoreSystemCursor()
        {
            bool hadActive = _isActive;
            Texture2D toDestroy = _ownsAppliedTexture ? _ownedScaledTexture : null;

            _isActive = false;
            _ownedScaledTexture = null;
            _ownsAppliedTexture = false;
            _activeStyleKey = string.Empty;

#if UNITY_STANDALONE || UNITY_EDITOR
            if (hadActive || toDestroy != null)
            {
                InvokeSetCursor(null, Vector2.zero, CursorMode.Auto);
            }

            if (toDestroy != null)
            {
                InvokeDestroy(toDestroy);
            }
#endif
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isEnabled = false;
            RestoreSystemCursor();
        }

        public static Vector2 ComputeProportionalHotspot(
            Vector2 defaultHotspot,
            int sourceWidth,
            int sourceHeight,
            int targetSize)
        {
            if (sourceWidth <= 0 || sourceHeight <= 0 || targetSize <= 0)
            {
                return Vector2.zero;
            }

            float scaleX = (float)targetSize / sourceWidth;
            float scaleY = (float)targetSize / sourceHeight;
            return new Vector2(defaultHotspot.x * scaleX, defaultHotspot.y * scaleY);
        }

        private void InvokeSetCursor(Texture2D texture, Vector2 hotspot, CursorMode mode)
        {
            Action<Texture2D, Vector2, CursorMode> custom = SetCursorAction;
            if (custom != null)
            {
                custom(texture, hotspot, mode);
            }
            else
            {
                Cursor.SetCursor(texture, hotspot, mode);
            }
        }

        private void InvokeDestroy(UnityEngine.Object obj)
        {
            if (obj == null)
            {
                return;
            }

            Action<UnityEngine.Object> custom = DestroyTextureAction;
            if (custom != null)
            {
                custom(obj);
            }
            else if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(obj);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(obj);
            }
        }

        private static Texture2D ScaleTextureGpu(Texture2D source, int targetWidth, int targetHeight)
        {
            RenderTexture rt = RenderTexture.GetTemporary(targetWidth, targetHeight, 0, RenderTextureFormat.ARGB32);
            RenderTexture previous = RenderTexture.active;
            try
            {
                RenderTexture.active = rt;
                Graphics.Blit(source, rt);
                Texture2D result = new Texture2D(targetWidth, targetHeight, TextureFormat.RGBA32, false);
                result.ReadPixels(new Rect(0, 0, targetWidth, targetHeight), 0, 0);
                result.Apply(false, false);
                return result;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
            }
        }
    }
}
#endif
