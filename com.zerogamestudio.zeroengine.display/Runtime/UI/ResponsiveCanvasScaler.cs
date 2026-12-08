using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Core;

namespace ZeroEngine.Display.UI
{
    /// <summary>
    /// Pure uGUI adapter that switches ScaleWithScreenSize CanvasScalers to Expand when running
    /// on an alternate aspect ratio (such as 16:10 or ultrawide), preserving authored modes on OnDisable.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CanvasScaler))]
    public sealed class ResponsiveCanvasScaler : MonoBehaviour
    {
        [SerializeField] private float baselineAspectRatio = 16f / 9f;
        [SerializeField] private float aspectTolerance = 0.002f;
        [SerializeField] private bool enableAlternateAspectExpand = true;

        private CanvasScaler _scaler;
        private CanvasScaler.ScreenMatchMode _authoredMode;
        private bool _ownsOverride;

        public static ResponsiveCanvasScaler Ensure(Canvas canvas)
        {
            if (!Application.isPlaying || canvas == null)
                return null;

            Canvas root = canvas.rootCanvas;
            var source = root.GetComponent<CanvasScaler>();
            if (source == null || source.uiScaleMode != CanvasScaler.ScaleMode.ScaleWithScreenSize)
                return null;

            if (root.TryGetComponent(out ResponsiveCanvasScaler existing))
                return existing;

            var added = root.gameObject.AddComponent<ResponsiveCanvasScaler>();
            added.hideFlags = HideFlags.DontSave;
            return added;
        }

        private void OnEnable()
        {
            EnsureInitialized();
        }

        private void EnsureInitialized()
        {
            if (_scaler == null)
            {
                _scaler = GetComponent<CanvasScaler>();
                if (_scaler != null)
                    _authoredMode = _scaler.screenMatchMode;
                _ownsOverride = false;
            }
        }

        private void LateUpdate()
        {
            bool allowExpand = enableAlternateAspectExpand;
            if (ServiceRegistry.TryResolve<IDisplayService>(out IDisplayService service) && service?.Policy != null)
            {
                if (service.Policy.aspectMode == DisplayAspectPolicyMode.LockedAspect)
                    allowExpand = false;
            }

            ApplyForViewport(new Vector2Int(Screen.width, Screen.height), allowExpand);
        }

        public void ApplyForViewport(Vector2Int viewport, bool allowExpand)
        {
            EnsureInitialized();
            if (_scaler == null)
                return;

            // Preserve any live authoring edits made to the CanvasScaler outside our override.
            if (!_ownsOverride || _scaler.screenMatchMode != CanvasScaler.ScreenMatchMode.Expand)
            {
                _authoredMode = _scaler.screenMatchMode;
                _ownsOverride = false;
            }

            CanvasScaler.ScreenMatchMode mode = SelectMode(
                viewport,
                _scaler.referenceResolution,
                _authoredMode,
                allowExpand && _scaler.uiScaleMode == CanvasScaler.ScaleMode.ScaleWithScreenSize,
                baselineAspectRatio,
                aspectTolerance);

            if (mode == _scaler.screenMatchMode)
                return;

            _scaler.screenMatchMode = mode;
            _ownsOverride = mode != _authoredMode;
        }

        public static CanvasScaler.ScreenMatchMode SelectMode(
            Vector2Int viewport,
            Vector2 referenceResolution,
            CanvasScaler.ScreenMatchMode authoredMode,
            bool allowExpand,
            float baselineAspectRatio = 16f / 9f,
            float aspectTolerance = 0.002f)
        {
            if (!allowExpand)
                return authoredMode;

            return SafeAreaGeometry.ShouldUseExpandMatchMode(viewport, referenceResolution, baselineAspectRatio, aspectTolerance)
                ? CanvasScaler.ScreenMatchMode.Expand
                : authoredMode;
        }

        public void RestoreAuthoredMode()
        {
            if (_scaler != null && _ownsOverride && _scaler.screenMatchMode == CanvasScaler.ScreenMatchMode.Expand)
                _scaler.screenMatchMode = _authoredMode;
            _ownsOverride = false;
        }

        private void OnDisable()
        {
            RestoreAuthoredMode();
        }
    }
}
