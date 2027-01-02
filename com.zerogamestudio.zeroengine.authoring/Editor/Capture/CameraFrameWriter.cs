using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ZeroEngine.Capture
{
    // Every borrowed camera/canvas property is restored in the same synchronous call.
    internal sealed class CameraFrameWriter : IDisposable
    {
        private readonly RenderTexture _target;
        private readonly Texture2D _pixels;
        private readonly int _expectedRgbBytes;
        private readonly List<CanvasState> _states = new List<CanvasState>();
        private readonly List<CanvasSortState> _sorting = new List<CanvasSortState>();
        private readonly HashSet<Canvas> _seen = new HashSet<Canvas>();
        private readonly Dictionary<GameObject, int> _layers = new Dictionary<GameObject, int>();
        private readonly List<Graphic> _graphics = new List<Graphic>();
        private byte[] _rgbBuffer;
        private bool _disposed;

        public CameraFrameWriter(int width, int height)
        {
            // RenderTextureReadWrite.Default selects sRGB in Linear projects (preventing gamma darkening)
            // and UNorm in Gamma projects (preventing double-gamma washout), matching PNG and MP4 output.
            _target = new RenderTexture(width, height, 24, RenderTextureFormat.Default, RenderTextureReadWrite.Default)
            { name = "ZE Capture Target", hideFlags = HideFlags.HideAndDontSave };
            _pixels = new Texture2D(width, height, TextureFormat.RGB24, false, false)
            { name = "ZE Capture Pixels", hideFlags = HideFlags.HideAndDontSave };
            _expectedRgbBytes = checked(width * height * 3);
        }

        public void Write(Camera camera, Canvas[] overlays, string path)
        {
            RenderIntoTexture(camera, overlays, applyToGpu: true);
            var bytes = _pixels.EncodeToPNG();
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                stream.Write(bytes, 0, bytes.Length);
        }

        /// <summary>
        /// Renders the camera and returns a reusable bottom-up RGB24 buffer overwritten on the next call.
        /// Uses NativeArray&lt;byte&gt; copy to avoid per-frame multi-megabyte managed allocations.
        /// </summary>
        public byte[] CaptureRawRgb24(Camera camera, Canvas[] overlays)
        {
            RenderIntoTexture(camera, overlays, applyToGpu: false);
            var raw = _pixels.GetRawTextureData<byte>();
            if (raw.Length != _expectedRgbBytes)
                throw new InvalidOperationException(
                    $"Unexpected RGB24 texture buffer size: {raw.Length} (expected {_expectedRgbBytes}).");
            if (_rgbBuffer == null) _rgbBuffer = new byte[_expectedRgbBytes];
            raw.CopyTo(_rgbBuffer);
            return _rgbBuffer;
        }

        private void RenderIntoTexture(Camera camera, Canvas[] overlays, bool applyToGpu)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CameraFrameWriter));
            if (camera == null) throw new InvalidOperationException("The capture camera is unavailable.");
            var previousTarget = camera.targetTexture;
            var previousActive = RenderTexture.active;
            var previousAspect = camera.aspect;
            ClearScratch();
            try
            {
                CollectOverlays(camera, overlays, _states, _sorting, _seen, _layers, _graphics);
                // Record native Overlay order before converting any root. Camera-space
                // canvases otherwise compete with world sprites at their original orders.
                foreach (var state in _states) state.BorrowCamera(camera);
                PromoteOverlaySorting(_sorting);
                camera.targetTexture = _target;
                camera.aspect = (float)_target.width / _target.height;
                InvalidateGraphics(_graphics);
                Canvas.ForceUpdateCanvases();
                camera.Render();
                RenderTexture.active = _target;
                _pixels.ReadPixels(new Rect(0, 0, _target.width, _target.height), 0, 0, false);
                if (applyToGpu) _pixels.Apply(false, false);
            }
            finally
            {
                try
                {
                    RestoreState(camera, previousTarget, previousActive, previousAspect, _states, _sorting, _layers, _graphics);
                }
                finally
                {
                    ClearScratch();
                }
            }
        }

        private void ClearScratch()
        {
            _states.Clear();
            _sorting.Clear();
            _seen.Clear();
            _layers.Clear();
            _graphics.Clear();
        }

        private static void CollectOverlays(
            Camera camera, Canvas[] overlays, List<CanvasState> states, List<CanvasSortState> sorting,
            HashSet<Canvas> seen, Dictionary<GameObject, int> layers, List<Graphic> graphics)
        {
            if (overlays == null) return;
            foreach (var canvas in overlays)
            {
                if (canvas == null || !canvas.isActiveAndEnabled || !canvas.isRootCanvas ||
                    canvas.renderMode != RenderMode.ScreenSpaceOverlay || !seen.Add(canvas)) continue;
                var renderers = canvas.GetComponentsInChildren<CanvasRenderer>(true);
                if (renderers.Length > 0)
                {
                    int layer = FindVisibleLayer(camera.cullingMask);
                    foreach (var nested in canvas.GetComponentsInChildren<Canvas>(true))
                        BorrowLayer(nested.gameObject, layer, layers);
                    foreach (var renderer in renderers)
                        BorrowLayer(renderer.gameObject, layer, layers);
                }
                states.Add(new CanvasState(canvas));
                foreach (var nested in canvas.GetComponentsInChildren<Canvas>(true))
                    if (nested.isActiveAndEnabled && (nested == canvas || nested.overrideSorting))
                        sorting.Add(new CanvasSortState(nested, sorting.Count));
                graphics.AddRange(canvas.GetComponentsInChildren<Graphic>(true));
            }
        }

        private static void RestoreState(
            Camera camera, RenderTexture previousTarget, RenderTexture previousActive, float previousAspect,
            List<CanvasState> states, List<CanvasSortState> sorting, Dictionary<GameObject, int> layers,
            List<Graphic> graphics)
        {
            // Overlay canvases ignore sortingLayerID assignments in Unity 6.
            // Restore the layer while each root is still in camera space.
            foreach (var state in sorting) state.Restore();
            foreach (var state in states) state.Restore();
            foreach (var pair in layers)
                if (pair.Key != null) pair.Key.layer = pair.Value;
            if (camera != null)
            {
                camera.targetTexture = previousTarget;
                camera.aspect = previousAspect;
            }
            RenderTexture.active = previousActive;
            // Scale-sensitive geometry (for example SDF text) must also be rebuilt
            // for the normal Game View after the borrowed camera-space capture.
            InvalidateGraphics(graphics);
            if (graphics.Count > 0) Canvas.ForceUpdateCanvases();
        }

        private static void InvalidateGraphics(List<Graphic> graphics)
        {
            // Equal logical RectTransform sizes can hide a change in pixel scale from
            // uGUI's layout invalidation. Explicitly rebuild only the supplied UI trees.
            foreach (var graphic in graphics)
                if (graphic != null) graphic.SetAllDirty();
        }

        private static void PromoteOverlaySorting(List<CanvasSortState> states)
        {
            if (states.Count == 0) return;
            // Canvas orders are signed 16-bit values. Compress only the supplied UI's
            // existing order into the top end; do not depend on project layer names.
            if (states.Count > short.MaxValue)
                throw new InvalidOperationException("Too many independently sorted overlay canvases to capture.");
            var topLayer = SortingLayer.layers[0];
            foreach (var layer in SortingLayer.layers)
                if (layer.value > topLayer.value) topLayer = layer;
            states.Sort((left, right) => left.CompareTo(right));
            for (int index = 0; index < states.Count; index++)
                states[index].Apply(topLayer.id, short.MaxValue - states.Count + 1 + index);
        }

        private static int FindVisibleLayer(int mask)
        {
            for (int layer = 0; layer < 32; layer++)
                if ((mask & (1 << layer)) != 0) return layer;
            throw new InvalidOperationException(
                "Overlay capture requires at least one visible camera layer. " +
                "A zero culling mask cannot render UI without exposing excluded world content.");
        }

        private static void BorrowLayer(GameObject target, int layer, Dictionary<GameObject, int> layers)
        {
            if (target.layer == layer || layers.ContainsKey(target)) return;
            if (target.GetComponent<Renderer>() != null)
                throw new InvalidOperationException("Overlay UI and a world Renderer must not share a GameObject.");
            layers.Add(target, target.layer);
            target.layer = layer;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _rgbBuffer = null;
            ClearScratch();
            if (_target != null) { _target.Release(); Object.DestroyImmediate(_target); }
            if (_pixels != null) Object.DestroyImmediate(_pixels);
        }

        private readonly struct CanvasState
        {
            private readonly Canvas _canvas;
            private readonly Camera _camera;
            private readonly float _distance;
            public CanvasState(Canvas canvas)
            {
                _canvas = canvas; _camera = canvas.worldCamera; _distance = canvas.planeDistance;
            }
            public void BorrowCamera(Camera camera)
            {
                _canvas.renderMode = RenderMode.ScreenSpaceCamera;
                _canvas.worldCamera = camera;
                _canvas.planeDistance = Mathf.Max(camera.nearClipPlane + 0.01f, 1f);
            }
            public void Restore()
            {
                if (_canvas == null) return;
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.worldCamera = _camera;
                _canvas.planeDistance = _distance;
            }
        }

        private readonly struct CanvasSortState
        {
            private readonly Canvas _canvas;
            private readonly int _layer;
            private readonly int _order;
            private readonly int _renderOrder;
            private readonly int _index;

            public CanvasSortState(Canvas canvas, int index)
            {
                _canvas = canvas;
                _layer = canvas.sortingLayerID;
                _order = canvas.sortingOrder;
                _renderOrder = canvas.renderOrder;
                _index = index;
            }

            public int CompareTo(CanvasSortState other)
            {
                int result = _renderOrder.CompareTo(other._renderOrder);
                if (result == 0) result = _order.CompareTo(other._order);
                return result == 0 ? _index.CompareTo(other._index) : result;
            }

            public void Apply(int layer, int order)
            {
                _canvas.sortingLayerID = layer;
                _canvas.sortingOrder = order;
            }

            public void Restore()
            {
                if (_canvas == null) return;
                _canvas.sortingLayerID = _layer;
                _canvas.sortingOrder = _order;
            }
        }
    }
}
