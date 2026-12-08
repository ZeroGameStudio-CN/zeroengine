using System;
using UnityEngine;

namespace ZeroEngine.Display.Editor
{
    /// <summary>
    /// Non-persistent Editor-only resolution/aspect preview helper.
    /// Never mutates PlayerPrefs, saved settings documents, or user preferences.
    /// </summary>
    public static class DisplayResolutionPreview
    {
        private static bool _isPreviewActive;
        private static Vector2Int _previewViewport;

        public static bool IsPreviewActive => _isPreviewActive;
        public static Vector2Int PreviewViewport => _previewViewport;

        public static IDisposable BeginPreviewScope(Vector2Int viewport)
        {
            if (viewport.x <= 0 || viewport.y <= 0)
                throw new ArgumentOutOfRangeException(nameof(viewport), "Preview viewport dimensions must be positive.");

            bool prevActive = _isPreviewActive;
            Vector2Int prevViewport = _previewViewport;
            _isPreviewActive = true;
            _previewViewport = viewport;
            return new PreviewScope(prevActive, prevViewport);
        }

        public static void ClearPreview()
        {
            _isPreviewActive = false;
            _previewViewport = Vector2Int.zero;
        }

        private sealed class PreviewScope : IDisposable
        {
            private readonly bool _prevActive;
            private readonly Vector2Int _prevViewport;
            private bool _disposed;

            public PreviewScope(bool prevActive, Vector2Int prevViewport)
            {
                _prevActive = prevActive;
                _prevViewport = prevViewport;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _isPreviewActive = _prevActive;
                _previewViewport = _prevViewport;
                _disposed = true;
            }
        }
    }
}
