using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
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
        private const int DefaultJpgQuality = 82;
        private const long MaxPreviewFileBytes = 20L * 1024L * 1024L;
        private static readonly TimeSpan DefaultRetention = TimeSpan.FromHours(24);

        public static string CaptureDirectory => Path.Combine(Application.temporaryCachePath, CaptureFolderName);

        public static bool CanCaptureScreen()
        {
            return Application.isPlaying &&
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
            if (!CanCaptureScreen())
            {
                onCompleted?.Invoke(null);
                yield break;
            }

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

                if (feedbackGroup != null)
                    feedbackGroup.alpha = prevAlpha;
            }

            onCompleted?.Invoke(savedPath);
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

        public static int PruneOldCaptures(TimeSpan maxAge, string directoryOverride = null)
        {
            string dir = string.IsNullOrWhiteSpace(directoryOverride) ? CaptureDirectory : directoryOverride;
            if (!Directory.Exists(dir))
                return 0;

            int removed = 0;
            DateTime cutoffUtc = DateTime.UtcNow - maxAge;
            try
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                        {
                            File.Delete(file);
                            removed++;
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

        private static Texture2D ResizeTexture(Texture2D source, int width, int height)
        {
            RenderTexture previous = RenderTexture.active;
            RenderTexture rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Texture2D result = null;
            try
            {
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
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
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        private static void DestroyTextureSafe(Texture2D texture)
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
