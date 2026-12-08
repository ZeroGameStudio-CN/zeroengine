using System;
using UnityEngine;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Manages optional desktop cursor confinement (CursorLockMode.Confined).
    /// Defaults to OFF, releases on blur/wallpaper/quit, and never overrides gameplay CursorLockMode.Locked.
    /// </summary>
    public sealed class CursorConfinementService
    {
        private readonly Func<CursorLockMode> _getLockState;
        private readonly Action<CursorLockMode> _setLockState;
        private readonly bool _supported;
        private bool _desiredEnabled;
        private bool _focused = true;
        private bool _suspendedByWallpaper;
        private bool _quitting;
        private bool _ownsConfinement;

        public CursorConfinementService(
            bool supported,
            Func<CursorLockMode> getLockState = null,
            Action<CursorLockMode> setLockState = null,
            bool initialFocused = true)
        {
            _supported = supported;
            _getLockState = getLockState ?? (() => Cursor.lockState);
            _setLockState = setLockState ?? (mode => Cursor.lockState = mode);
            _focused = initialFocused;
        }

        public bool IsEnabled => _desiredEnabled;
        public bool IsSupported => _supported;
        public bool IsEffectivelyConfined => _ownsConfinement && _getLockState() == CursorLockMode.Confined;

        public void SetEnabled(bool enabled)
        {
            _desiredEnabled = enabled;
            Reconcile();
        }

        public void OnApplicationFocus(bool focused)
        {
            _focused = focused;
            Reconcile();
        }

        public void SetWallpaperSuspended(bool suspended)
        {
            _suspendedByWallpaper = suspended;
            Reconcile();
        }

        public void OnApplicationQuit()
        {
            _quitting = true;
            Reconcile();
        }

        private void Reconcile()
        {
            if (!_supported)
            {
                _ownsConfinement = false;
                return;
            }

            CursorLockMode current = _getLockState();
            // Never hijack first-person or gameplay pointer locks.
            if (current == CursorLockMode.Locked)
            {
                _ownsConfinement = false;
                return;
            }

            bool shouldConfine = _desiredEnabled && _focused && !_suspendedByWallpaper && !_quitting;
            if (shouldConfine)
            {
                if (current != CursorLockMode.Confined)
                    _setLockState(CursorLockMode.Confined);
                _ownsConfinement = true;
            }
            else if (_ownsConfinement)
            {
                if (current == CursorLockMode.Confined)
                    _setLockState(CursorLockMode.None);
                _ownsConfinement = false;
            }
        }
    }
}
