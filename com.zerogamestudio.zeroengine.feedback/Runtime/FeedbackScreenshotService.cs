using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace ZeroEngine.Feedback
{
    /// <summary>
    /// Cross-platform in-game screenshot capture, downscaling, thumbnail preview loading,
    /// and bounded temporary-capture lifecycle management.
    /// </summary>
    public static class FeedbackScreenshotService
    {
        private const string CaptureFolderName = "ZeroEngineFeedbackCaptures";
        private const int DefaultMaxCaptureDimension = 1920;
        private const int DefaultPreviewMaxDimension = 384;
        private const int DefaultJpgQuality = 82;
        internal const long MaxPreviewFileBytes = 20L * 1024L * 1024L;
        internal const int MaxDecodeDimension = 12000;
        internal const long MaxDecodePixels = 64L * 1024L * 1024L;
        private static readonly TimeSpan DefaultRetention = TimeSpan.FromHours(24);
        private static readonly object ActiveManagedFilesLock = new();
        private static readonly Dictionary<string, int> ActiveManagedFiles = new(StringComparer.OrdinalIgnoreCase);

        internal sealed class FeedbackGpuSnapshot : IDisposable
        {
            private bool _disposed;

            internal FeedbackGpuSnapshot(RenderTexture renderTexture, bool verticalFlipNeeded)
            {
                RenderTexture = renderTexture;
                Width = renderTexture != null ? renderTexture.width : 0;
                Height = renderTexture != null ? renderTexture.height : 0;
                VerticalFlipNeeded = verticalFlipNeeded;
            }

            internal RenderTexture RenderTexture { get; private set; }
            internal int Width { get; }
            internal int Height { get; }
            internal bool VerticalFlipNeeded { get; }

            internal bool IsValid => !_disposed && RenderTexture != null && RenderTexture.IsCreated() && Width > 0 && Height > 0;

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                RenderTexture rt = RenderTexture;
                RenderTexture = null;
                if (rt != null)
                {
                    if (rt.IsCreated())
                        rt.Release();
                    DestroyTextureSafe(rt);
                }
            }
        }

        internal sealed class FeedbackPendingEncode
        {
            private readonly string _captureDir;
            private readonly object _lock = new();
            private bool _cancelled;
            private bool _completed;
            private bool _succeeded;
            private bool _needsMainThreadFallback;
            private byte[] _fallbackRawRgba;
            private int _fallbackWidth;
            private int _fallbackHeight;
            private long _byteSize;
            private string _writtenPath;

            internal FeedbackPendingEncode(string targetPath, string captureDir)
            {
                TargetPath = targetPath;
                _captureDir = captureDir;
            }

            internal string TargetPath { get; }

            internal bool IsCompleted
            {
                get { lock (_lock) return _completed; }
            }

            internal bool Succeeded
            {
                get { lock (_lock) return _succeeded; }
            }

            internal bool IsCancelled
            {
                get { lock (_lock) return _cancelled; }
            }

            internal bool NeedsMainThreadFallback
            {
                get { lock (_lock) return _needsMainThreadFallback && !_completed && !_cancelled; }
            }

            internal long ByteSize
            {
                get { lock (_lock) return _byteSize; }
            }

            internal void RunBackgroundWork(byte[] rawRgba, int width, int height, string captureDir)
            {
                lock (_lock)
                {
                    if (_cancelled)
                    {
                        _completed = true;
                        return;
                    }
                }

                try
                {
                    PruneOldCapturesInternal(DefaultRetention, captureDir);

                    byte[] encoded = null;
                    try
                    {
                        encoded = ImageConversion.EncodeArrayToJPG(
                            rawRgba,
                            GraphicsFormat.R8G8B8A8_UNorm,
                            (uint)width,
                            (uint)height,
                            0,
                            DefaultJpgQuality);
                    }
                    catch (Exception)
                    {
                        lock (_lock)
                        {
                            if (_cancelled)
                            {
                                _completed = true;
                                _succeeded = false;
                                return;
                            }
                            _fallbackRawRgba = rawRgba;
                            _fallbackWidth = width;
                            _fallbackHeight = height;
                            _needsMainThreadFallback = true;
                        }
                        return;
                    }

                    if (encoded == null || encoded.Length == 0)
                    {
                        lock (_lock)
                        {
                            if (_cancelled)
                            {
                                _completed = true;
                                _succeeded = false;
                                return;
                            }
                            _fallbackRawRgba = rawRgba;
                            _fallbackWidth = width;
                            _fallbackHeight = height;
                            _needsMainThreadFallback = true;
                        }
                        return;
                    }

                    CommitEncodedBytes(encoded, captureDir);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ZeroEngine.Feedback] Background screenshot encode failed: {ex.GetType().Name}");
                    lock (_lock)
                    {
                        _completed = true;
                        _succeeded = false;
                    }
                }
            }

            internal void CompleteMainThreadFallbackIfNeeded()
            {
                byte[] rawRgba;
                int width;
                int height;
                lock (_lock)
                {
                    if (!_needsMainThreadFallback || _completed || _cancelled)
                        return;
                    _needsMainThreadFallback = false;
                    rawRgba = _fallbackRawRgba;
                    width = _fallbackWidth;
                    height = _fallbackHeight;
                    _fallbackRawRgba = null;
                }

                if (rawRgba == null || width <= 0 || height <= 0)
                {
                    lock (_lock)
                    {
                        _completed = true;
                        _succeeded = false;
                    }
                    return;
                }

                Texture2D temp = null;
                try
                {
                    temp = new Texture2D(width, height, TextureFormat.RGBA32, false)
                    {
                        hideFlags = HideFlags.HideAndDontSave
                    };
                    temp.LoadRawTextureData(rawRgba);
                    temp.Apply(false, false);
                    byte[] encoded = temp.EncodeToJPG(DefaultJpgQuality);

                    if (encoded == null || encoded.Length == 0)
                    {
                        lock (_lock)
                        {
                            _completed = true;
                            _succeeded = false;
                        }
                        return;
                    }

                    CommitEncodedBytes(encoded, _captureDir);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ZeroEngine.Feedback] Main-thread screenshot fallback encode failed: {ex.GetType().Name}");
                    lock (_lock)
                    {
                        _completed = true;
                        _succeeded = false;
                    }
                }
                finally
                {
                    if (temp != null)
                        DestroyTextureSafe(temp);
                }
            }

            private void CommitEncodedBytes(byte[] encoded, string captureDir)
            {
                string tempPath = TargetPath + ".tmp";
                try
                {
                    Directory.CreateDirectory(captureDir);
                    File.WriteAllBytes(tempPath, encoded);

                    lock (_lock)
                    {
                        if (_cancelled)
                        {
                            TryDeleteFileQuietly(tempPath);
                            _completed = true;
                            _succeeded = false;
                            return;
                        }

                        if (File.Exists(TargetPath))
                            File.Delete(TargetPath);
                        File.Move(tempPath, TargetPath);
                        _writtenPath = TargetPath;
                        _byteSize = encoded.Length;
                        _succeeded = true;
                        _completed = true;
                    }
                }
                catch
                {
                    TryDeleteFileQuietly(tempPath);
                    throw;
                }
            }

            internal void CancelAndCleanup()
            {
                string pathToDelete;
                lock (_lock)
                {
                    _cancelled = true;
                    _completed = true;
                    _succeeded = false;
                    _needsMainThreadFallback = false;
                    _fallbackRawRgba = null;
                    pathToDelete = _writtenPath;
                    _writtenPath = null;
                }

                if (!string.IsNullOrEmpty(pathToDelete))
                    TryDeleteFileQuietly(pathToDelete);
            }

            private static void TryDeleteFileQuietly(string path)
            {
                if (string.IsNullOrEmpty(path))
                    return;
                try
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }

        internal sealed class FeedbackCapturedFrame
        {
            internal string FilePath;
            internal FeedbackPendingEncode PendingEncode;
            internal Texture2D PreviewTexture;
            internal Texture2D BlurredBackdrop;
        }

        internal static bool ShouldFlipCapturedRenderTexture => SystemInfo.graphicsUVStartsAtTop;

        internal static FeedbackGpuSnapshot CaptureScreenToGpuSnapshot()
        {
            if (!CanCaptureScreen())
                return null;

            int width = Screen.width;
            int height = Screen.height;
            if (width <= 0 || height <= 0)
                return null;

            RenderTexture rt = null;
            try
            {
                rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                if (!rt.Create())
                {
                    DestroyTextureSafe(rt);
                    return null;
                }

                ScreenCapture.CaptureScreenshotIntoRenderTexture(rt);
                var snapshot = new FeedbackGpuSnapshot(rt, ShouldFlipCapturedRenderTexture);
                rt = null;
                return snapshot;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.Feedback] GPU snapshot capture failed: {ex.GetType().Name}");
                if (rt != null)
                {
                    if (rt.IsCreated())
                        rt.Release();
                    DestroyTextureSafe(rt);
                }
                return null;
            }
        }

        internal static FeedbackCapturedFrame CaptureFromSnapshot(
            FeedbackGpuSnapshot snapshot,
            bool captureAttachment,
            bool buildBlurredBackdrop,
            float blurStrength = 0.42f,
            float desaturate = 0.62f,
            int maxDimension = DefaultMaxCaptureDimension,
            int previewMaxDimension = DefaultPreviewMaxDimension)
        {
            if (snapshot == null || !snapshot.IsValid)
                return null;

            return CaptureFromTexture(
                snapshot.RenderTexture,
                snapshot.VerticalFlipNeeded,
                captureAttachment,
                buildBlurredBackdrop,
                blurStrength,
                desaturate,
                maxDimension,
                previewMaxDimension);
        }

        internal static FeedbackCapturedFrame CaptureFromTexture(
            Texture source,
            bool flipVertical,
            bool captureAttachment,
            bool buildBlurredBackdrop,
            float blurStrength = 0.42f,
            float desaturate = 0.62f,
            int maxDimension = DefaultMaxCaptureDimension,
            int previewMaxDimension = DefaultPreviewMaxDimension)
        {
            if (source == null || source.width <= 0 || source.height <= 0 || (!captureAttachment && !buildBlurredBackdrop))
                return null;

            var frame = new FeedbackCapturedFrame();
            try
            {
                if (captureAttachment)
                {
                    frame.PreviewTexture = CreatePreviewTextureFromMemory(source, previewMaxDimension, flipVertical);
                    frame.PendingEncode = StartAsyncJpgSave(source, maxDimension, flipVertical);
                    if (frame.PendingEncode != null)
                    {
                        frame.FilePath = frame.PendingEncode.TargetPath;
                    }
                    else if (frame.PreviewTexture != null)
                    {
                        DestroyTextureSafe(frame.PreviewTexture);
                        frame.PreviewTexture = null;
                    }
                }

                if (buildBlurredBackdrop)
                {
                    frame.BlurredBackdrop = CreateBlurredBackdrop(
                        source,
                        blurStrength,
                        desaturate,
                        flipVertical: flipVertical);
                }

                return frame;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.Feedback] Frame extraction failed: {ex.GetType().Name}");
                if (frame.PendingEncode != null)
                {
                    UnregisterActiveManagedFile(frame.PendingEncode.TargetPath);
                    frame.PendingEncode.CancelAndCleanup();
                }
                DestroyTextureSafe(frame.PreviewTexture);
                DestroyTextureSafe(frame.BlurredBackdrop);
                return null;
            }
        }

        internal static Texture2D CreatePreviewTextureFromMemory(
            Texture source,
            int maxDimension = DefaultPreviewMaxDimension,
            bool flipVertical = false)
        {
            if (source == null || source.width <= 0 || source.height <= 0)
                return null;
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                return null;

            Vector2Int target = ComputeScaledDimensions(source.width, source.height, Mathf.Max(64, maxDimension));
            if (target.x <= 0 || target.y <= 0)
                return null;

            Texture2D preview = BlitTextureToReadableTexture2D(source, target.x, target.y, flipVertical, makeNoLongerReadable: true);
            if (preview != null)
            {
                preview.hideFlags = HideFlags.HideAndDontSave;
                preview.filterMode = FilterMode.Bilinear;
                preview.wrapMode = TextureWrapMode.Clamp;
            }
            return preview;
        }

        internal static FeedbackPendingEncode StartAsyncJpgSave(
            Texture source,
            int maxDimension = DefaultMaxCaptureDimension,
            bool flipVertical = false,
            string directoryOverride = null)
        {
            if (source == null || source.width <= 0 || source.height <= 0)
                return null;

            Vector2Int target = ComputeScaledDimensions(source.width, source.height, maxDimension);
            if (target.x <= 0 || target.y <= 0)
                return null;

            byte[] rawRgba = ExtractRgbaBytes(source, target.x, target.y, flipVertical);
            if (rawRgba == null || rawRgba.Length < target.x * target.y * 4)
                return null;

            string captureDir = string.IsNullOrWhiteSpace(directoryOverride) ? CaptureDirectory : directoryOverride;
            string fileName = $"shot_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N").Substring(0, 6)}.jpg";
            string fullPath = Path.Combine(captureDir, fileName);

            var pending = new FeedbackPendingEncode(fullPath, captureDir);
            RegisterActiveManagedFile(fullPath);

            try
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                pending.RunBackgroundWork(rawRgba, target.x, target.y, captureDir);
                pending.CompleteMainThreadFallbackIfNeeded();
#else
                Task.Run(() => pending.RunBackgroundWork(rawRgba, target.x, target.y, captureDir));
#endif
                return pending;
            }
            catch
            {
                pending.CancelAndCleanup();
                UnregisterActiveManagedFile(fullPath);
                throw;
            }
        }

        private static byte[] ExtractRgbaBytes(Texture source, int targetW, int targetH, bool flipVertical)
        {
            if (source is Texture2D tex2d &&
                !flipVertical &&
                tex2d.isReadable &&
                tex2d.format == TextureFormat.RGBA32 &&
                tex2d.width == targetW &&
                tex2d.height == targetH)
            {
                return tex2d.GetRawTextureData<byte>().ToArray();
            }

            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                if (source is Texture2D cpuTex && cpuTex.isReadable)
                {
                    Color32[] pixels = cpuTex.GetPixels32();
                    if (pixels == null || pixels.Length != cpuTex.width * cpuTex.height)
                        return null;
                    if (cpuTex.width == targetW && cpuTex.height == targetH)
                    {
                        var bytes = new byte[pixels.Length * 4];
                        for (int i = 0; i < pixels.Length; i++)
                        {
                            int srcIndex = flipVertical
                                ? ((targetH - 1 - (i / targetW)) * targetW + (i % targetW))
                                : i;
                            Color32 c = pixels[srcIndex];
                            int o = i * 4;
                            bytes[o] = c.r;
                            bytes[o + 1] = c.g;
                            bytes[o + 2] = c.b;
                            bytes[o + 3] = c.a;
                        }
                        return bytes;
                    }
                }
                return null;
            }

            Texture2D readable = BlitTextureToReadableTexture2D(source, targetW, targetH, flipVertical, makeNoLongerReadable: false);
            if (readable == null)
                return null;
            try
            {
                return readable.GetRawTextureData<byte>().ToArray();
            }
            finally
            {
                DestroyTextureSafe(readable);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState()
        {
            lock (ActiveManagedFilesLock)
                ActiveManagedFiles.Clear();
        }

        internal static void RegisterActiveManagedFile(string path)
        {
            string normalized = NormalizePathOrNull(path);
            if (string.IsNullOrEmpty(normalized))
                return;

            lock (ActiveManagedFilesLock)
            {
                ActiveManagedFiles.TryGetValue(normalized, out int count);
                ActiveManagedFiles[normalized] = count + 1;
            }
        }

        internal static void UnregisterActiveManagedFile(string path)
        {
            string normalized = NormalizePathOrNull(path);
            if (string.IsNullOrEmpty(normalized))
                return;

            lock (ActiveManagedFilesLock)
            {
                if (!ActiveManagedFiles.TryGetValue(normalized, out int count))
                    return;
                if (count <= 1)
                    ActiveManagedFiles.Remove(normalized);
                else
                    ActiveManagedFiles[normalized] = count - 1;
            }
        }

        private static bool IsActiveManagedFile(string path)
        {
            string normalized = NormalizePathOrNull(path);
            if (string.IsNullOrEmpty(normalized))
                return false;

            lock (ActiveManagedFilesLock)
                return ActiveManagedFiles.ContainsKey(normalized);
        }

        private static string NormalizePathOrNull(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return null;
            }
        }

        internal static bool IsManagedCaptureFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return false;

            if (!(fileName.StartsWith("shot_", StringComparison.OrdinalIgnoreCase) ||
                  fileName.StartsWith("pick_", StringComparison.OrdinalIgnoreCase)))
                return false;

            return fileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                   fileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                   fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                   fileName.EndsWith(".jpg.tmp", StringComparison.OrdinalIgnoreCase) ||
                   fileName.EndsWith(".jpeg.tmp", StringComparison.OrdinalIgnoreCase) ||
                   fileName.EndsWith(".png.tmp", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveActiveLockPath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            string trimmed = filePath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                ? filePath.Substring(0, filePath.Length - 4)
                : filePath;
            return NormalizePathOrNull(trimmed);
        }

        internal static bool TryReadImageDimensions(byte[] bytes, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (bytes == null || bytes.Length < 24)
                return false;

            // PNG signature + IHDR chunk
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A &&
                bytes[12] == (byte)'I' && bytes[13] == (byte)'H' && bytes[14] == (byte)'D' && bytes[15] == (byte)'R')
            {
                width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
                height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
                return width > 0 && height > 0;
            }

            // JPEG SOI + SOF0..SOF15 (excluding DHT/JPG/DAC)
            if (bytes[0] == 0xFF && bytes[1] == 0xD8)
            {
                int i = 2;
                while (i + 3 < bytes.Length)
                {
                    while (i < bytes.Length && bytes[i] != 0xFF)
                        i++;
                    while (i < bytes.Length && bytes[i] == 0xFF)
                        i++;
                    if (i >= bytes.Length)
                        break;

                    byte marker = bytes[i++];
                    if (marker == 0xD9 || marker == 0xDA)
                        break;
                    if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
                        continue;

                    if (i + 1 >= bytes.Length)
                        break;
                    int segLen = (bytes[i] << 8) | bytes[i + 1];
                    if (segLen < 2 || i + segLen > bytes.Length)
                        break;

                    bool isSof = (marker >= 0xC0 && marker <= 0xCF) &&
                                 marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
                    if (isSof && segLen >= 7 && i + 6 < bytes.Length)
                    {
                        height = (bytes[i + 3] << 8) | bytes[i + 4];
                        width = (bytes[i + 5] << 8) | bytes[i + 6];
                        return width > 0 && height > 0;
                    }

                    i += segLen;
                }
            }

            return false;
        }

        internal static bool IsWithinDecodePixelBudget(byte[] bytes)
        {
            if (!TryReadImageDimensions(bytes, out int w, out int h))
                return true;

            if (w <= 0 || h <= 0 || w > MaxDecodeDimension || h > MaxDecodeDimension)
                return false;

            return (long)w * h <= MaxDecodePixels;
        }

        public static string CaptureDirectory => Path.Combine(Application.temporaryCachePath, CaptureFolderName);

        public static bool CanCaptureScreen()
        {
            return Application.isPlaying &&
                   !FeedbackPanel.IsApplicationQuitting &&
                   !Application.isBatchMode &&
                   SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null &&
                   Screen.width > 0 &&
                   Screen.height > 0;
        }

        public static IEnumerator CaptureToTempFile(
            Canvas[] canvasesToHide,
            Action<string> onCompleted,
            int maxDimension = DefaultMaxCaptureDimension)
        {
            if (!CanCaptureScreen())
            {
                onCompleted?.Invoke(null);
                yield break;
            }

            PruneOldCaptures(DefaultRetention);

            var hiddenCanvases = new List<(Canvas canvas, bool previousEnabled)>();
            if (canvasesToHide != null && canvasesToHide.Length > 0)
            {
                var seen = new HashSet<Canvas>();
                for (int i = 0; i < canvasesToHide.Length; i++)
                {
                    Canvas canvas = canvasesToHide[i];
                    if (canvas == null || !seen.Add(canvas))
                        continue;
                    hiddenCanvases.Add((canvas, canvas.enabled));
                    canvas.enabled = false;
                }
            }

            string savedPath = null;
            Texture2D rawCapture = null;
            Texture2D exportTexture = null;
            try
            {
                yield return null;
                yield return new WaitForEndOfFrame();

                try
                {
                    savedPath = CaptureAndSaveFrame(maxDimension, out rawCapture, out exportTexture);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ZeroEngine.Feedback] In-game screenshot capture failed: {ex.GetType().Name}");
                }
            }
            finally
            {
                if (exportTexture != null)
                    UnityEngine.Object.Destroy(exportTexture);
                if (rawCapture != null)
                    UnityEngine.Object.Destroy(rawCapture);

                for (int i = 0; i < hiddenCanvases.Count; i++)
                {
                    (Canvas canvas, bool prev) = hiddenCanvases[i];
                    if (canvas != null)
                        canvas.enabled = prev;
                }
            }

            onCompleted?.Invoke(savedPath);
        }

        /// <summary>
        /// Captures the current rendered game frame while temporarily hiding only a feedback-owned
        /// <see cref="CanvasGroup"/> via alpha so shared host game HUD canvases are never disabled.
        /// </summary>
        internal static IEnumerator CaptureHidingCanvasGroup(
            CanvasGroup feedbackGroup,
            Action<string> onCompleted,
            int maxDimension = DefaultMaxCaptureDimension)
        {
            return CaptureHidingCanvasGroup(
                feedbackGroup,
                (path, _) => onCompleted?.Invoke(path),
                buildBlurredBackdrop: false,
                maxDimension: maxDimension);
        }

        internal static IEnumerator CaptureHidingCanvasGroup(
            CanvasGroup feedbackGroup,
            Action<string, Texture2D> onCompleted,
            bool buildBlurredBackdrop,
            float blurStrength = 0.42f,
            float desaturate = 0.62f,
            int maxDimension = DefaultMaxCaptureDimension,
            bool saveToFile = true)
        {
            if (!CanCaptureScreen() || (!saveToFile && !buildBlurredBackdrop))
            {
                onCompleted?.Invoke(null, null);
                yield break;
            }

            if (saveToFile)
                PruneOldCaptures(DefaultRetention);

            FeedbackPanelAnimator animator = feedbackGroup != null
                ? feedbackGroup.GetComponent<FeedbackPanelAnimator>()
                : null;
            bool wasPlayingEnter = animator != null && animator.IsPlayingEnter;
            animator?.CancelEnter();

            float prevAlpha = feedbackGroup != null ? (wasPlayingEnter ? 1f : feedbackGroup.alpha) : 1f;
            if (feedbackGroup != null)
                feedbackGroup.alpha = 0f;

            string savedPath = null;
            Texture2D rawCapture = null;
            Texture2D exportTexture = null;
            Texture2D blurredBackdrop = null;
            try
            {
                yield return null;
                yield return new WaitForEndOfFrame();

                try
                {
                    if (saveToFile)
                    {
                        savedPath = CaptureAndSaveFrame(maxDimension, out rawCapture, out exportTexture);
                    }
                    else
                    {
                        rawCapture = ScreenCapture.CaptureScreenshotAsTexture();
                        if (rawCapture != null && (rawCapture.width <= 0 || rawCapture.height <= 0))
                        {
                            DestroyTextureSafe(rawCapture);
                            rawCapture = null;
                        }
                    }

                    if (buildBlurredBackdrop && rawCapture != null)
                        blurredBackdrop = CreateBlurredBackdrop(exportTexture != null ? exportTexture : rawCapture, blurStrength, desaturate);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ZeroEngine.Feedback] In-game screenshot capture failed: {ex.GetType().Name}");
                }
            }
            finally
            {
                if (exportTexture != null)
                    UnityEngine.Object.Destroy(exportTexture);
                if (rawCapture != null)
                    UnityEngine.Object.Destroy(rawCapture);

                if (feedbackGroup != null)
                    feedbackGroup.alpha = prevAlpha;
            }

            Texture2D transferredBackdrop = blurredBackdrop;
            blurredBackdrop = null;
            onCompleted?.Invoke(savedPath, transferredBackdrop);
        }

        internal static IEnumerator CaptureFrameHidingCanvasGroup(
            CanvasGroup feedbackGroup,
            Action<FeedbackCapturedFrame> onCompleted,
            bool buildBlurredBackdrop,
            float blurStrength = 0.42f,
            float desaturate = 0.62f,
            int maxDimension = DefaultMaxCaptureDimension,
            bool saveToFile = true,
            int previewMaxDimension = DefaultPreviewMaxDimension)
        {
            if (!CanCaptureScreen() || (!saveToFile && !buildBlurredBackdrop))
            {
                onCompleted?.Invoke(null);
                yield break;
            }

            FeedbackPanelAnimator animator = feedbackGroup != null
                ? feedbackGroup.GetComponent<FeedbackPanelAnimator>()
                : null;
            bool wasPlayingEnter = animator != null && animator.IsPlayingEnter;
            animator?.CancelEnter();

            float prevAlpha = feedbackGroup != null ? (wasPlayingEnter ? 1f : feedbackGroup.alpha) : 1f;
            if (feedbackGroup != null)
                feedbackGroup.alpha = 0f;

            FeedbackCapturedFrame captured = null;
            Texture2D rawCapture = null;
            try
            {
                yield return new WaitForEndOfFrame();

                try
                {
                    rawCapture = ScreenCapture.CaptureScreenshotAsTexture();
                    if (rawCapture != null && rawCapture.width > 0 && rawCapture.height > 0)
                    {
                        captured = CaptureFromTexture(
                            rawCapture,
                            flipVertical: false,
                            captureAttachment: saveToFile,
                            buildBlurredBackdrop: buildBlurredBackdrop,
                            blurStrength: blurStrength,
                            desaturate: desaturate,
                            maxDimension: maxDimension,
                            previewMaxDimension: previewMaxDimension);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ZeroEngine.Feedback] In-game screenshot capture failed: {ex.GetType().Name}");
                }
            }
            finally
            {
                if (rawCapture != null)
                    DestroyTextureSafe(rawCapture);

                if (feedbackGroup != null)
                    feedbackGroup.alpha = prevAlpha;
            }

            onCompleted?.Invoke(captured);
        }

        private static string CaptureAndSaveFrame(
            int maxDimension,
            out Texture2D rawCapture,
            out Texture2D exportTexture)
        {
            exportTexture = null;
            rawCapture = ScreenCapture.CaptureScreenshotAsTexture();
            if (rawCapture == null || rawCapture.width <= 0 || rawCapture.height <= 0)
                return null;

            Vector2Int target = ComputeScaledDimensions(rawCapture.width, rawCapture.height, maxDimension);
            if (target.x < rawCapture.width || target.y < rawCapture.height)
                exportTexture = ResizeTexture(rawCapture, target.x, target.y);

            Texture2D source = exportTexture != null ? exportTexture : rawCapture;
            byte[] bytes = source.EncodeToJPG(DefaultJpgQuality);
            string ext = ".jpg";
            if (bytes == null || bytes.Length == 0)
            {
                bytes = source.EncodeToPNG();
                ext = ".png";
            }

            if (bytes == null || bytes.Length == 0)
                return null;

            Directory.CreateDirectory(CaptureDirectory);
            string fileName = $"shot_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N").Substring(0, 6)}{ext}";
            string fullPath = Path.Combine(CaptureDirectory, fileName);
            File.WriteAllBytes(fullPath, bytes);
            return fullPath;
        }

        public static Texture2D LoadPreviewTexture(string path, int maxDimension, out long byteSize)
        {
            byteSize = 0;
            if (string.IsNullOrWhiteSpace(path))
                return null;

            Texture2D loaded = null;
            Texture2D resized = null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= 0 || info.Length > MaxPreviewFileBytes)
                    return null;

                byteSize = info.Length;
                byte[] bytes = File.ReadAllBytes(path);
                if (!IsWithinDecodePixelBudget(bytes))
                    return null;
                loaded = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };

                if (!loaded.LoadImage(bytes, markNonReadable: false))
                    return null;

                Vector2Int target = ComputeScaledDimensions(loaded.width, loaded.height, Mathf.Max(64, maxDimension));
                if (target.x < loaded.width || target.y < loaded.height)
                {
                    resized = ResizeTexture(loaded, target.x, target.y);
                    if (resized == null)
                        return null;

                    resized.hideFlags = HideFlags.HideAndDontSave;
                    resized.filterMode = FilterMode.Bilinear;
                    resized.wrapMode = TextureWrapMode.Clamp;
                    resized.Apply(false, true);

                    Texture2D result = resized;
                    resized = null;
                    return result;
                }

                loaded.Apply(false, true);
                Texture2D direct = loaded;
                loaded = null;
                return direct;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (resized != null)
                    DestroyTextureSafe(resized);
                if (loaded != null)
                    DestroyTextureSafe(loaded);
            }
        }

        public static Vector2Int ComputeScaledDimensions(int width, int height, int maxDimension)
        {
            if (width <= 0 || height <= 0)
                return Vector2Int.zero;
            if (maxDimension <= 0)
                return new Vector2Int(width, height);

            int longest = Mathf.Max(width, height);
            if (longest <= maxDimension)
                return new Vector2Int(width, height);

            float scale = maxDimension / (float)longest;
            int scaledW = Mathf.Max(1, Mathf.RoundToInt(width * scale));
            int scaledH = Mathf.Max(1, Mathf.RoundToInt(height * scale));
            return new Vector2Int(scaledW, scaledH);
        }

        public static string FormatFileSize(long bytes)
        {
            if (bytes <= 0)
                return "0 B";
            if (bytes < 1024L)
                return string.Format(CultureInfo.InvariantCulture, "{0} B", bytes);
            if (bytes < 1024L * 1024L)
                return string.Format(CultureInfo.InvariantCulture, "{0} KB", Mathf.Max(1, Mathf.RoundToInt(bytes / 1024f)));
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", bytes / (1024f * 1024f));
        }

        public static bool IsManagedCapturePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;
            try
            {
                string root = Path.GetFullPath(CaptureDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(path);
                StringComparison comparison = Application.platform == RuntimePlatform.WindowsEditor ||
                                              Application.platform == RuntimePlatform.WindowsPlayer ||
                                              Application.platform == RuntimePlatform.OSXEditor ||
                                              Application.platform == RuntimePlatform.OSXPlayer
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;
                return full.StartsWith(root, comparison);
            }
            catch
            {
                return false;
            }
        }

        public static void DeleteManagedCapture(string path)
        {
            if (!IsManagedCapturePath(path))
                return;
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore transient file locks on temp cleanup.
            }
        }

        public static int PruneOldCaptures(TimeSpan maxAge)
        {
            return PruneOldCapturesInternal(maxAge, CaptureDirectory);
        }

        internal static int PruneOldCaptures(TimeSpan maxAge, string directoryOverride)
        {
            string dir = string.IsNullOrWhiteSpace(directoryOverride) ? CaptureDirectory : directoryOverride;
            return PruneOldCapturesInternal(maxAge, dir);
        }

        private static int PruneOldCapturesInternal(TimeSpan maxAge, string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return 0;

            int removed = 0;
            DateTime cutoffUtc = DateTime.UtcNow - maxAge;
            try
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    try
                    {
                        if (!IsManagedCaptureFileName(Path.GetFileName(file)))
                            continue;
                        if (File.GetLastWriteTimeUtc(file) >= cutoffUtc)
                            continue;

                        string normalized = NormalizePathOrNull(file);
                        string activeKey = ResolveActiveLockPath(file);
                        lock (ActiveManagedFilesLock)
                        {
                            if ((!string.IsNullOrEmpty(normalized) && ActiveManagedFiles.ContainsKey(normalized)) ||
                                (!string.IsNullOrEmpty(activeKey) && ActiveManagedFiles.ContainsKey(activeKey)))
                                continue;

                            if (File.Exists(file))
                            {
                                File.Delete(file);
                                removed++;
                            }
                        }
                    }
                    catch
                    {
                        // Best-effort cleanup of individual temp files.
                    }
                }
            }
            catch
            {
                // Ignore unreadable temp directories.
            }

            return removed;
        }

        internal static void ResolveBlurParameters(float blurStrength, out int maxDimension, out int radius, out int passes)
        {
            float clamped = Mathf.Clamp01(blurStrength);
            if (clamped < 0.04f)
            {
                maxDimension = 640;
                radius = 0;
                passes = 0;
                return;
            }

            maxDimension = Mathf.RoundToInt(Mathf.Lerp(640f, 220f, clamped));
            radius = clamped >= 0.78f ? 3 : 2;
            passes = clamped < 0.26f ? 2 : 3;
        }

        internal static Texture2D CreateBlurredBackdrop(
            Texture source,
            float blurStrength,
            float desaturate = 0.62f,
            float cornerVignette = 0.46f,
            float grainAmplitude = 2.4f,
            bool makeNoLongerReadable = true,
            bool flipVertical = false)
        {
            ResolveBlurParameters(blurStrength, out int maxDimension, out int radius, out int passes);
            return CreateBlurredBackdrop(source, maxDimension, radius, passes, desaturate, cornerVignette, grainAmplitude, makeNoLongerReadable, flipVertical);
        }

        /// <summary>
        /// Loads an image file and produces a soft, shader-free frosted-glass backdrop texture.
        /// Caller owns the returned texture and must destroy it when released.
        /// </summary>
        internal static Texture2D LoadBlurredBackdropTexture(
            string path,
            float blurStrength = 0.42f,
            float desaturate = 0.62f,
            float cornerVignette = 0.46f,
            float grainAmplitude = 2.4f)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            Texture2D loaded = null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= 0 || info.Length > MaxPreviewFileBytes)
                    return null;

                byte[] bytes = File.ReadAllBytes(path);
                if (!IsWithinDecodePixelBudget(bytes))
                    return null;
                loaded = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!loaded.LoadImage(bytes, markNonReadable: false))
                    return null;

                return CreateBlurredBackdrop(loaded, blurStrength, desaturate, cornerVignette, grainAmplitude);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (loaded != null)
                    DestroyTextureSafe(loaded);
            }
        }

        /// <summary>
        /// Builds a downsampled separable box-blurred copy of <paramref name="source"/> in sRGB space
        /// with optional desaturation, radial corner vignetting, and deterministic monochrome micro-grain.
        /// Uses a 2-step hardware blit downsample when a GPU is active and zero custom shaders so frosted
        /// backdrops stay fast and immune to pipeline shader stripping.
        /// </summary>
        internal static Texture2D CreateBlurredBackdrop(
            Texture source,
            int maxDimension,
            int radius,
            int passes,
            float desaturate = 0.62f,
            float cornerVignette = 0.46f,
            float grainAmplitude = 2.4f,
            bool makeNoLongerReadable = true,
            bool flipVertical = false)
        {
            if (source == null || source.width <= 0 || source.height <= 0)
                return null;

            Vector2Int target = ComputeScaledDimensions(source.width, source.height, Mathf.Clamp(maxDimension, 16, 640));
            int w = target.x;
            int h = target.y;
            if (w <= 0 || h <= 0)
                return null;

            Texture2D readableTemp = null;
            Texture2D output = null;
            try
            {
                Texture2D readable = source as Texture2D;
                bool hasGpu = SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null;
                bool needsGpuCopy = readable == null ||
                                    flipVertical ||
                                    !readable.isReadable ||
                                    (hasGpu && (source.width > w * 2 || source.height > h * 2));
                if (needsGpuCopy)
                {
                    if (!hasGpu)
                        return null;
                    readableTemp = DownsampleForBlur(source, w, h, flipVertical);
                    if (readableTemp == null)
                        return null;
                    readable = readableTemp;
                }

                int srcW = readable.width;
                int srcH = readable.height;
                Color32[] src = readable.GetPixels32();
                int count = w * h;
                if (src == null || src.Length < srcW * srcH)
                    return null;

                var rA = new float[count];
                var gA = new float[count];
                var bA = new float[count];
                if (srcW == w && srcH == h)
                {
                    for (int i = 0; i < count; i++)
                    {
                        Color32 c = src[i];
                        rA[i] = c.r;
                        gA[i] = c.g;
                        bA[i] = c.b;
                    }
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        int y0 = (int)((long)y * srcH / h);
                        int y1 = (int)((long)(y + 1) * srcH / h);
                        if (y1 <= y0) y1 = Mathf.Min(y0 + 1, srcH);
                        int dstRow = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            int x0 = (int)((long)x * srcW / w);
                            int x1 = (int)((long)(x + 1) * srcW / w);
                            if (x1 <= x0) x1 = Mathf.Min(x0 + 1, srcW);
                            long sr = 0, sg = 0, sb = 0;
                            int samples = 0;
                            for (int sy = y0; sy < y1; sy++)
                            {
                                int srcRow = sy * srcW;
                                for (int sx = x0; sx < x1; sx++)
                                {
                                    Color32 c = src[srcRow + sx];
                                    sr += c.r;
                                    sg += c.g;
                                    sb += c.b;
                                    samples++;
                                }
                            }

                            float inv = samples > 0 ? 1f / samples : 0f;
                            int idx = dstRow + x;
                            rA[idx] = sr * inv;
                            gA[idx] = sg * inv;
                            bA[idx] = sb * inv;
                        }
                    }
                }

                if (radius > 0 && passes > 0)
                {
                    var rB = new float[count];
                    var gB = new float[count];
                    var bB = new float[count];
                    int clampedRadius = Mathf.Clamp(radius, 1, 16);
                    int clampedPasses = Mathf.Clamp(passes, 1, 5);
                    float invWindow = 1f / (clampedRadius * 2 + 1);
                    for (int p = 0; p < clampedPasses; p++)
                    {
                        for (int y = 0; y < h; y++)
                        {
                            int row = y * w;
                            float sumR = rA[row] * (clampedRadius + 1);
                            float sumG = gA[row] * (clampedRadius + 1);
                            float sumB = bA[row] * (clampedRadius + 1);
                            for (int k = 1; k <= clampedRadius; k++)
                            {
                                int sx = row + (k < w ? k : w - 1);
                                sumR += rA[sx];
                                sumG += gA[sx];
                                sumB += bA[sx];
                            }

                            for (int x = 0; x < w; x++)
                            {
                                int dstIdx = row + x;
                                rB[dstIdx] = sumR * invWindow;
                                gB[dstIdx] = sumG * invWindow;
                                bB[dstIdx] = sumB * invWindow;
                                int outX = x - clampedRadius;
                                int inX = x + clampedRadius + 1;
                                int outIdx = row + (outX > 0 ? outX : 0);
                                int inIdx = row + (inX < w ? inX : w - 1);
                                sumR += rA[inIdx] - rA[outIdx];
                                sumG += gA[inIdx] - gA[outIdx];
                                sumB += bA[inIdx] - bA[outIdx];
                            }
                        }

                        for (int x = 0; x < w; x++)
                        {
                            float sumR = rB[x] * (clampedRadius + 1);
                            float sumG = gB[x] * (clampedRadius + 1);
                            float sumB = bB[x] * (clampedRadius + 1);
                            for (int k = 1; k <= clampedRadius; k++)
                            {
                                int sy = (k < h ? k : h - 1) * w + x;
                                sumR += rB[sy];
                                sumG += gB[sy];
                                sumB += bB[sy];
                            }

                            for (int y = 0; y < h; y++)
                            {
                                int dstIdx = y * w + x;
                                rA[dstIdx] = sumR * invWindow;
                                gA[dstIdx] = sumG * invWindow;
                                bA[dstIdx] = sumB * invWindow;
                                int outY = y - clampedRadius;
                                int inY = y + clampedRadius + 1;
                                int outIdx = (outY > 0 ? outY : 0) * w + x;
                                int inIdx = (inY < h ? inY : h - 1) * w + x;
                                sumR += rB[inIdx] - rB[outIdx];
                                sumG += gB[inIdx] - gB[outIdx];
                                sumB += bB[inIdx] - bB[outIdx];
                            }
                        }
                    }
                }

                float clampedDesat = Mathf.Clamp01(desaturate);
                float clampedVig = Mathf.Clamp01(cornerVignette);
                float clampedGrain = Mathf.Clamp(grainAmplitude, 0f, 8f);
                float invHalfW = w > 1 ? 2f / (w - 1) : 0f;
                float invHalfH = h > 1 ? 2f / (h - 1) : 0f;
                var dst = new Color32[count];
                for (int y = 0; y < h; y++)
                {
                    float ny = y * invHalfH - 1f;
                    float ny2 = ny * ny;
                    int row = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        float nx = x * invHalfW - 1f;
                        float distSq = Mathf.Clamp01((nx * nx + ny2) * 0.5f);
                        float vig = 1f - clampedVig * distSq;
                        int idx = row + x;
                        float r = rA[idx];
                        float g = gA[idx];
                        float b = bA[idx];
                        if (clampedDesat > 0f)
                        {
                            float luma = r * 0.2126f + g * 0.7152f + b * 0.0722f;
                            r += (luma - r) * clampedDesat;
                            g += (luma - g) * clampedDesat;
                            b += (luma - b) * clampedDesat;
                        }

                        float grain = 0f;
                        if (clampedGrain > 0f)
                        {
                            uint hash = (uint)idx * 747796405u + 2891336453u;
                            hash = ((hash >> ((int)(hash >> 28) + 4)) ^ hash) * 277803737u;
                            hash = (hash >> 22) ^ hash;
                            grain = ((hash & 0xFFFFu) * (2f / 65535f) - 1f) * clampedGrain;
                        }

                        dst[idx] = new Color32(
                            (byte)Mathf.Clamp(Mathf.RoundToInt(r * vig + grain), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(g * vig + grain), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt(b * vig + grain), 0, 255),
                            255);
                    }
                }

                output = new Texture2D(w, h, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                output.SetPixels32(dst);
                output.Apply(false, makeNoLongerReadable);
                Texture2D transferred = output;
                output = null;
                return transferred;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (output != null)
                    DestroyTextureSafe(output);
                if (readableTemp != null)
                    DestroyTextureSafe(readableTemp);
            }
        }

        private static Texture2D DownsampleForBlur(Texture source, int width, int height, bool flipVertical = false)
        {
            if (source.width <= width * 2 && source.height <= height * 2)
                return BlitTextureToReadableTexture2D(source, width, height, flipVertical, makeNoLongerReadable: false);

            RenderTexture previous = RenderTexture.active;
            int midW = Mathf.Min(source.width, width * 2);
            int midH = Mathf.Min(source.height, height * 2);
            RenderTexture mid = null;
            RenderTexture finalRt = null;
            Texture2D result = null;
            try
            {
                mid = RenderTexture.GetTemporary(midW, midH, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                finalRt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                BlitWithOptionalFlip(source, mid, flipVertical);
                Graphics.Blit(mid, finalRt);
                RenderTexture.active = finalRt;
                result = new Texture2D(width, height, TextureFormat.RGBA32, false);
                result.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                result.Apply(false, false);
                Texture2D transferred = result;
                result = null;
                return transferred;
            }
            finally
            {
                if (result != null)
                    DestroyTextureSafe(result);
                RenderTexture.active = previous;
                if (finalRt != null)
                    RenderTexture.ReleaseTemporary(finalRt);
                if (mid != null)
                    RenderTexture.ReleaseTemporary(mid);
            }
        }

        private static Texture2D BlitTextureToReadableTexture2D(
            Texture source,
            int width,
            int height,
            bool flipVertical,
            bool makeNoLongerReadable)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D result = null;
            try
            {
                rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                BlitWithOptionalFlip(source, rt, flipVertical);
                RenderTexture.active = rt;
                result = new Texture2D(width, height, TextureFormat.RGBA32, false);
                result.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                result.Apply(false, makeNoLongerReadable);
                Texture2D transferred = result;
                result = null;
                return transferred;
            }
            finally
            {
                if (result != null)
                    DestroyTextureSafe(result);
                RenderTexture.active = previous;
                if (rt != null)
                    RenderTexture.ReleaseTemporary(rt);
            }
        }

        private static void BlitWithOptionalFlip(Texture source, RenderTexture destination, bool flipVertical)
        {
            if (flipVertical)
                Graphics.Blit(source, destination, new Vector2(1f, -1f), new Vector2(0f, 1f));
            else
                Graphics.Blit(source, destination);
        }

        private static Texture2D ResizeTexture(Texture2D source, int width, int height)
        {
            return BlitTextureToReadableTexture2D(source, width, height, flipVertical: false, makeNoLongerReadable: false);
        }

        internal static void DestroyTextureSafe(Texture texture)
        {
            if (texture == null)
                return;
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(texture);
            else
                UnityEngine.Object.DestroyImmediate(texture);
        }
    }
}
