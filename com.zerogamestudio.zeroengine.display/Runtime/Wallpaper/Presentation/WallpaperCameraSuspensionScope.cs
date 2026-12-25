using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Wallpaper
{
    /// <summary>
    /// Idempotent camera and UI canvas suspension scope for Idle/Wallpaper presentation.
    /// Suspends non-target cameras via Camera.enabled = false (preserving GameObject active state so
    /// AudioListeners and managers stay live) and captures exact original enabled &amp; cullingMask values
    /// so exit/exception/destroy never blindly forces disabled cameras back on.
    /// Supports a second independent zero-scene-render suspension layer for provably invisible OS states
    /// (session lock / display power off / minimized) with synchronous instant restore on wake.
    /// </summary>
    public sealed class WallpaperCameraSuspensionScope
    {
        private readonly struct CameraSnapshot
        {
            public CameraSnapshot(bool enabled, int cullingMask)
            {
                Enabled = enabled;
                CullingMask = cullingMask;
            }

            public bool Enabled { get; }
            public int CullingMask { get; }
        }

        private readonly Dictionary<Camera, CameraSnapshot> _worldSuspended = new();
        private readonly HashSet<Camera> _worldExempt = new();
        private readonly Dictionary<Camera, bool> _invisibleSuspendedCameras = new();
        private readonly Dictionary<Canvas, bool> _invisibleSuspendedCanvases = new();

        private bool _isWorldSuspended;
        private bool _isInvisibleRenderSuspended;

        public bool IsWorldSuspended => _isWorldSuspended;
        public bool IsInvisibleRenderSuspended => _isInvisibleRenderSuspended;
        public int WorldSuspendedCameraCount => _worldSuspended.Count;
        public int InvisibleSuspendedCameraCount => _invisibleSuspendedCameras.Count;

        /// <summary>
        /// Captures and suspends all currently active cameras not matched by <paramref name="shouldKeepActive"/>.
        /// Captures original state once; calling again while active is a safe no-op.
        /// </summary>
        public void SuspendWorldCameras(Func<Camera, bool> shouldKeepActive = null)
        {
            if (_isWorldSuspended)
                return;

            _worldSuspended.Clear();
            _worldExempt.Clear();
            _isWorldSuspended = true;

            Camera[] cameras = Camera.allCameras;
            for (int i = 0; i < cameras.Length; i++)
            {
                Camera cam = cameras[i];
                if (!cam)
                    continue;
                if (shouldKeepActive != null && shouldKeepActive(cam))
                    continue;

                CaptureAndSuspendWorldCamera(cam);
            }
        }

        /// <summary>
        /// Captures and suspends an additional camera discovered after initial world suspension.
        /// </summary>
        public void TrackAndSuspendWorldCamera(Camera cam)
        {
            if (!_isWorldSuspended || !cam || _worldSuspended.ContainsKey(cam))
                return;

            CaptureAndSuspendWorldCamera(cam);
        }

        /// <summary>
        /// Dynamically exempts or re-suspends a world-suspended camera (e.g. a PanelCamera whose
        /// ScreenSpaceCamera Canvas temporarily needs to show an alert or tooltip).
        /// </summary>
        public void SetWorldCameraExempt(Camera cam, bool exempt)
        {
            if (!_isWorldSuspended || !cam)
                return;
            if (!_worldSuspended.TryGetValue(cam, out CameraSnapshot snap))
                return;

            if (exempt)
            {
                if (_worldExempt.Add(cam) && !_isInvisibleRenderSuspended)
                {
                    cam.cullingMask = snap.CullingMask;
                    cam.enabled = snap.Enabled;
                }
            }
            else
            {
                if (_worldExempt.Remove(cam))
                {
                    cam.enabled = false;
                }
            }
        }

        /// <summary>
        /// Releases a camera from world suspension (e.g. a pre-existing idle/wallpaper scene camera
        /// attached as the active target after BeginSession), restoring its captured state immediately.
        /// </summary>
        public void ReleaseWorldCamera(Camera cam)
        {
            if (!cam || !_worldSuspended.TryGetValue(cam, out CameraSnapshot snap))
                return;

            _worldSuspended.Remove(cam);
            _worldExempt.Remove(cam);
            if (!_isInvisibleRenderSuspended)
            {
                cam.cullingMask = snap.CullingMask;
                cam.enabled = snap.Enabled;
            }
        }

        /// <summary>
        /// Suspends or synchronously restores ALL remaining active scene cameras (and optional overlay canvases)
        /// when entering/leaving WallpaperRenderTier.InvisibleZeroScene (lock / display off / minimized).
        /// </summary>
        public void SetInvisibleRenderSuspended(
            bool suspended,
            IEnumerable<Camera> sceneCameras = null,
            IEnumerable<Canvas> overlayCanvases = null)
        {
            if (suspended)
            {
                if (_isInvisibleRenderSuspended)
                {
                    // Also pick up any newly-created scene cameras while still invisible.
                    if (sceneCameras != null)
                    {
                        foreach (Camera cam in sceneCameras)
                            SuspendCameraForInvisible(cam);
                    }
                    return;
                }

                _isInvisibleRenderSuspended = true;
                _invisibleSuspendedCameras.Clear();
                _invisibleSuspendedCanvases.Clear();

                if (sceneCameras != null)
                {
                    foreach (Camera cam in sceneCameras)
                        SuspendCameraForInvisible(cam);
                }
                else
                {
                    Camera[] all = Camera.allCameras;
                    for (int i = 0; i < all.Length; i++)
                        SuspendCameraForInvisible(all[i]);
                }

                if (overlayCanvases != null)
                {
                    foreach (Canvas canvas in overlayCanvases)
                    {
                        if (!canvas || _invisibleSuspendedCanvases.ContainsKey(canvas))
                            continue;
                        _invisibleSuspendedCanvases[canvas] = canvas.enabled;
                        if (canvas.enabled)
                            canvas.enabled = false;
                    }
                }
            }
            else
            {
                RestoreInvisibleRenderOnly();
            }
        }

        public void RestoreInvisibleRenderOnly()
        {
            if (!_isInvisibleRenderSuspended && _invisibleSuspendedCameras.Count == 0 && _invisibleSuspendedCanvases.Count == 0)
                return;

            _isInvisibleRenderSuspended = false;

            foreach (KeyValuePair<Camera, bool> pair in _invisibleSuspendedCameras)
            {
                Camera cam = pair.Key;
                if (!cam)
                    continue;
                // Do not re-enable a camera that is still suspended by the world suspension layer (unless exempt).
                if (_isWorldSuspended && _worldSuspended.ContainsKey(cam) && !_worldExempt.Contains(cam))
                    continue;
                cam.enabled = pair.Value;
            }
            _invisibleSuspendedCameras.Clear();

            foreach (KeyValuePair<Canvas, bool> pair in _invisibleSuspendedCanvases)
            {
                if (pair.Key)
                    pair.Key.enabled = pair.Value;
            }
            _invisibleSuspendedCanvases.Clear();

            // Re-sync exempt world cameras in case any were exempted during invisible suspension.
            if (_isWorldSuspended)
            {
                foreach (Camera exemptCam in _worldExempt)
                {
                    if (exemptCam && _worldSuspended.TryGetValue(exemptCam, out CameraSnapshot snap))
                    {
                        exemptCam.cullingMask = snap.CullingMask;
                        exemptCam.enabled = snap.Enabled;
                    }
                }
            }
        }

        /// <summary>
        /// Idempotently restores both invisible suspension and world camera suspension back to original state.
        /// </summary>
        public void RestoreAll()
        {
            RestoreInvisibleRenderOnly();

            if (!_isWorldSuspended && _worldSuspended.Count == 0)
                return;

            _isWorldSuspended = false;

            foreach (KeyValuePair<Camera, CameraSnapshot> pair in _worldSuspended)
            {
                Camera cam = pair.Key;
                if (!cam)
                    continue;
                cam.cullingMask = pair.Value.CullingMask;
                cam.enabled = pair.Value.Enabled;
            }

            _worldSuspended.Clear();
            _worldExempt.Clear();
        }

        private void CaptureAndSuspendWorldCamera(Camera cam)
        {
            _worldSuspended[cam] = new CameraSnapshot(cam.enabled, cam.cullingMask);
            // Disable camera rendering instead of merely zeroing cullingMask, while keeping GameObject active
            // so AudioListeners and components attached to Main Camera continue operating undisturbed.
            cam.enabled = false;
        }

        private void SuspendCameraForInvisible(Camera cam)
        {
            if (!cam || _invisibleSuspendedCameras.ContainsKey(cam))
                return;
            // Skip cameras already turned off by world suspension unless currently exempt.
            if (_isWorldSuspended && _worldSuspended.ContainsKey(cam) && !_worldExempt.Contains(cam))
                return;
            _invisibleSuspendedCameras[cam] = cam.enabled;
            if (cam.enabled)
                cam.enabled = false;
        }
    }
}
