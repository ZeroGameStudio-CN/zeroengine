using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZGS.Analytics
{
    public partial class ZipAttachmentUploader
    {
        private static bool TryPrepareAttachmentBytes(
            AttachmentCandidate candidate,
            string temporaryDirectory,
            out byte[] bytes,
            out Exception lastException)
        {
            if (candidate.GeneratedBytes != null)
            {
                bytes = candidate.GeneratedBytes;
                lastException = null;
                return true;
            }

            if (candidate.IsLog)
                return TryReadTailFileBytes(candidate.SourcePath, MaxLogBytes, out bytes, out lastException);

            if (candidate.Kind == AttachmentKind.Screenshot)
            {
                if (!TryPrepareScreenshot(candidate.SourcePath, out bytes))
                {
                    bytes = Array.Empty<byte>();
                    lastException = new InvalidDataException("Selected screenshot could not be prepared.");
                    return false;
                }

                lastException = null;
                return true;
            }

            return TryReadFileBytes(candidate.SourcePath, out bytes, out lastException);
        }

        private static void AddBytesToZip(ZipArchive zip, byte[] bytes, string entryName)
        {
            entryName = NormalizeEntryName(entryName);
            ZipArchiveEntry entry = zip.CreateEntry(entryName);
            using Stream entryStream = entry.Open();
            entryStream.Write(bytes, 0, bytes.Length);
        }

        private static byte[] BuildManifestBytesWithinBudget(UploadManifest manifest, long maxManifestBytes)
        {
            return BuildManifestBytesWithinBudgetForEntries(manifest, maxManifestBytes, null, null);
        }

        private static byte[] BuildManifestBytesWithinBudgetForEntries(
            UploadManifest manifest,
            long maxManifestBytes,
            string canonicalFeedbackEntry,
            string canonicalContextEntry)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(manifest, true));
            if (bytes.Length <= maxManifestBytes)
                return bytes;

            manifest.partial = true;
            manifest.skipped = true;
            manifest.manifestTruncated = true;
            manifest.manifestTruncationReason = "manifest_budget_exceeded";

            while (bytes.Length > maxManifestBytes)
            {
                if (!TryOmitLastManifestAttachment(manifest, canonicalFeedbackEntry, canonicalContextEntry) &&
                    !TryOmitLastManifestMetadata(manifest))
                {
                    break;
                }

                bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(manifest, true));
            }

            if (bytes.Length > maxManifestBytes)
                bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(manifest, false));

            while (bytes.Length > maxManifestBytes && manifest.attachments.Count > 0)
            {
                int last = manifest.attachments.Count - 1;
                UploadManifestAttachment dropped = manifest.attachments[last];
                manifest.omittedAttachmentRecords++;
                manifest.omittedAttachmentOriginalBytes += dropped.originalBytes;
                manifest.omittedAttachmentIncludedBytes += dropped.includedBytes;
                manifest.attachments.RemoveAt(last);
                bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(manifest, false));
            }

            if (bytes.Length > maxManifestBytes)
            {
                var minimal = new UploadManifest
                {
                    clientPolicyVersion = manifest.clientPolicyVersion,
                    submissionId = manifest.submissionId,
                    partial = true,
                    truncated = manifest.truncated,
                    skipped = true,
                    manifestTruncated = true,
                    manifestTruncationReason = "manifest_budget_exceeded",
                    maxEntries = manifest.maxEntries,
                    maxUncompressedBytes = manifest.maxUncompressedBytes,
                    maxLogBytes = manifest.maxLogBytes,
                    omittedAttachmentRecords = manifest.omittedAttachmentRecords,
                    omittedAttachmentOriginalBytes = manifest.omittedAttachmentOriginalBytes,
                    omittedAttachmentIncludedBytes = manifest.omittedAttachmentIncludedBytes
                };
                bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(minimal, false));
            }

            return bytes;
        }

        private static bool TryOmitLastManifestMetadata(UploadManifest manifest)
        {
            if (manifest.metadata.Count == 0)
                return false;

            manifest.metadata.RemoveAt(manifest.metadata.Count - 1);
            return true;
        }

        private static bool IsProtectedCanonicalAttachment(
            UploadManifestAttachment attachment,
            string canonicalFeedbackEntry,
            string canonicalContextEntry)
        {
            if (attachment == null || !string.Equals(attachment.status, "included", StringComparison.Ordinal))
                return false;

            if (!string.IsNullOrEmpty(canonicalFeedbackEntry) || !string.IsNullOrEmpty(canonicalContextEntry))
            {
                return (!string.IsNullOrEmpty(canonicalFeedbackEntry) &&
                        string.Equals(attachment.entryName, canonicalFeedbackEntry, StringComparison.Ordinal)) ||
                       (!string.IsNullOrEmpty(canonicalContextEntry) &&
                        string.Equals(attachment.entryName, canonicalContextEntry, StringComparison.Ordinal));
            }

            return string.Equals(attachment.path, FeedbackFileName, StringComparison.Ordinal) ||
                   string.Equals(attachment.path, FeedbackContextEntryPath, StringComparison.Ordinal);
        }

        private static bool TryOmitLastManifestAttachment(
            UploadManifest manifest,
            string canonicalFeedbackEntry,
            string canonicalContextEntry)
        {
            for (int i = manifest.attachments.Count - 1; i >= 0; i--)
            {
                UploadManifestAttachment attachment = manifest.attachments[i];
                if (IsProtectedCanonicalAttachment(attachment, canonicalFeedbackEntry, canonicalContextEntry))
                    continue;

                manifest.omittedAttachmentRecords++;
                manifest.omittedAttachmentOriginalBytes += attachment.originalBytes;
                manifest.omittedAttachmentIncludedBytes += attachment.includedBytes;
                manifest.attachments.RemoveAt(i);
                return true;
            }

            return false;
        }

        private static void AddManifestAttachment(
            UploadManifest manifest,
            string path,
            string entryName,
            long originalBytes,
            long includedBytes,
            string status,
            string reason)
        {
            manifest.attachments.Add(new UploadManifestAttachment
            {
                path = path,
                entryName = entryName,
                originalBytes = originalBytes,
                includedBytes = includedBytes,
                status = status,
                reason = reason
            });

            if (status == "truncated")
            {
                manifest.partial = true;
                manifest.truncated = true;
            }
            else if (status == "skipped")
            {
                manifest.partial = true;
                manifest.skipped = true;
            }
        }

        private static bool TryReadFileBytes(string path, out byte[] bytes, out Exception lastException)
        {
            bytes = Array.Empty<byte>();
            lastException = null;

            for (int attempt = 1; attempt <= MaxFileReadAttempts; attempt++)
            {
                try
                {
                    using var stream = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var memory = new MemoryStream();
                    stream.CopyTo(memory);
                    bytes = memory.ToArray();
                    return true;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    lastException = e;
                    if (attempt < MaxFileReadAttempts)
                        Thread.Sleep(FileReadRetryDelayMs);
                }
            }

            return false;
        }

        private static bool TryReadTailFileBytes(
            string path,
            long maxBytes,
            out byte[] bytes,
            out Exception lastException)
        {
            bytes = Array.Empty<byte>();
            lastException = null;

            for (int attempt = 1; attempt <= MaxFileReadAttempts; attempt++)
            {
                try
                {
                    using var stream = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    int bytesToRead = (int)Math.Min(stream.Length, maxBytes);
                    bytes = new byte[bytesToRead];
                    stream.Seek(Math.Max(0, stream.Length - bytesToRead), SeekOrigin.Begin);

                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = stream.Read(bytes, offset, bytes.Length - offset);
                        if (read == 0)
                            break;

                        offset += read;
                    }

                    if (offset != bytes.Length)
                        Array.Resize(ref bytes, offset);

                    return true;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    lastException = e;
                    if (attempt < MaxFileReadAttempts)
                        Thread.Sleep(FileReadRetryDelayMs);
                }
            }

            return false;
        }

        private static long GetFileLength(string path)
        {
            try
            {
                return string.IsNullOrEmpty(path) ? 0 : new FileInfo(path).Length;
            }
            catch
            {
                return 0;
            }
        }

        private static AttachmentKind GetAttachmentKind(string path)
        {
            string fileName = Path.GetFileName(path);
            if (string.Equals(fileName, CurrentPlayerLogFileName, StringComparison.OrdinalIgnoreCase))
                return AttachmentKind.CurrentPlayerLog;
            if (string.Equals(fileName, PreviousPlayerLogFileName, StringComparison.OrdinalIgnoreCase))
                return AttachmentKind.PreviousPlayerLog;
            return AttachmentKind.Generic;
        }

        private static AttachmentKind ToAttachmentKind(FeedbackAttachmentKind kind)
        {
            switch (kind)
            {
                case FeedbackAttachmentKind.Log:
                    return AttachmentKind.CurrentPlayerLog;
                case FeedbackAttachmentKind.Screenshot:
                    return AttachmentKind.Screenshot;
                case FeedbackAttachmentKind.ProjectState:
                    return AttachmentKind.ProjectState;
                default:
                    return AttachmentKind.Generic;
            }
        }

        private static bool IsPlayerLog(AttachmentKind kind)
        {
            return kind == AttachmentKind.CurrentPlayerLog || kind == AttachmentKind.PreviousPlayerLog;
        }

        private static int CompareCandidatePriority(AttachmentCandidate left, AttachmentCandidate right)
        {
            int priorityCompare = left.Priority.CompareTo(right.Priority);
            return priorityCompare != 0 ? priorityCompare : left.Order.CompareTo(right.Order);
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private static string BuildZipEntryPrefix(string version, string safeUserName, string timestamp)
        {
            string safeVersion = SanitizeZipEntryPathSegment(version);
            string safeTimestamp = SanitizeZipEntryPathSegment(timestamp);
            string safeUserSegment = ContainsAsciiLetterOrDigit(safeUserName)
                ? SanitizeZipEntryPathSegment(safeUserName)
                : string.Empty;

            if (string.IsNullOrEmpty(safeUserSegment))
                return $"{safeVersion}_{safeTimestamp}";

            return $"{safeVersion}_{safeUserSegment}_{safeTimestamp}";
        }

        private static string BuildUploadVersion(string appId, string productName, string appVersion)
        {
            string gameCode = string.IsNullOrWhiteSpace(appId) ? productName : appId;
            if (string.IsNullOrWhiteSpace(gameCode))
                gameCode = "unknown";

            string version = string.IsNullOrWhiteSpace(appVersion) ? "unknown" : appVersion;
            return $"{gameCode.Trim()}_v{version.Trim()}".Replace(" ", "");
        }

        private static bool ContainsAsciiLetterOrDigit(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;

            foreach (char c in value)
            {
                if ((c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') ||
                    (c >= '0' && c <= '9'))
                {
                    return true;
                }
            }

            return false;
        }

        private static string BuildZipFileName(string zipEntryPrefix)
        {
            return SanitizeZipEntryPathSegment(zipEntryPrefix) + ".zip";
        }

        private static bool TryPrepareScreenshot(string srcPath, out byte[] jpgBytes)
        {
            jpgBytes = Array.Empty<byte>();
            Texture2D texIn = null;
            Texture2D scaled = null;

            try
            {
                byte[] bytes = File.ReadAllBytes(srcPath);
                texIn = new Texture2D(2, 2);
                if (!texIn.LoadImage(bytes, false))
                    return false;

                scaled = DownscaleIfNeeded(texIn);
                byte[] encoded = scaled.EncodeToJPG(JpgQuality);
                if (encoded == null || encoded.Length == 0)
                    return false;

                jpgBytes = encoded;
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
            {
                AnalyticsLog.LogWarning($"[ZipAttachmentUploader] 截图处理失败: {e.GetType().Name}");
                return false;
            }
            finally
            {
                if (scaled != null && scaled != texIn)
                    DestroyTextureSafe(scaled);
                if (texIn != null)
                    DestroyTextureSafe(texIn);
            }
        }

        private static Texture2D DownscaleIfNeeded(Texture2D src)
        {
            int pixels = src.width * src.height;
            if (pixels <= MaxPixels) return src;

            float ratio = Mathf.Sqrt(MaxPixels / (float)pixels);
            int w = Mathf.Max(1, Mathf.RoundToInt(src.width * ratio));
            int h = Mathf.Max(1, Mathf.RoundToInt(src.height * ratio));

            Texture2D dst = null;
            RenderTexture rt = null;
            RenderTexture previousActive = RenderTexture.active;
            bool transferred = false;
            try
            {
                dst = new Texture2D(w, h, TextureFormat.RGB24, false);
                rt = RenderTexture.GetTemporary(w, h, 0);
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                dst.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                dst.Apply();
                transferred = true;
                return dst;
            }
            finally
            {
                RenderTexture.active = previousActive;
                if (rt != null)
                    RenderTexture.ReleaseTemporary(rt);
                if (!transferred && dst != null)
                    DestroyTextureSafe(dst);
            }
        }

        private static void DestroyTextureSafe(Texture2D texture)
        {
            if (texture == null)
                return;
            if (Application.isPlaying)
                Object.Destroy(texture);
            else
                Object.DestroyImmediate(texture);
        }

        private static bool IsImageFile(string path)
        {
            string ext = Path.GetExtension(path);
            return string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildRelativeEntryName(string root, string file)
        {
            try
            {
                string fullRoot = Path.GetFullPath(root)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                                  Path.DirectorySeparatorChar;
                string fullFile = Path.GetFullPath(file);
                if (fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    return NormalizeEntryName(fullFile.Substring(fullRoot.Length));
            }
            catch
            {
                // Fall back to the file name below.
            }

            return NormalizeEntryName(Path.GetFileName(file));
        }

        private static string MakeUniqueEntryName(string entryName, HashSet<string> usedEntryNames)
        {
            entryName = NormalizeEntryName(entryName);
            string baseFileName = Path.GetFileName(entryName);
            if (string.Equals(baseFileName, ManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                string dir = NormalizeEntryName(Path.GetDirectoryName(entryName) ?? string.Empty);
                string dirPrefix = string.IsNullOrEmpty(dir) ? string.Empty : dir + "/";
                entryName = dirPrefix + "UploadManifest_attachment.json";
            }

            if (usedEntryNames.Add(entryName))
                return entryName;

            string directory = NormalizeEntryName(Path.GetDirectoryName(entryName) ?? string.Empty);
            string prefix = string.IsNullOrEmpty(directory) ? string.Empty : directory + "/";
            string fileName = Path.GetFileNameWithoutExtension(entryName);
            string extension = Path.GetExtension(entryName);
            int suffix = 2;

            while (true)
            {
                string candidate = $"{prefix}{fileName}_{suffix}{extension}";
                if (usedEntryNames.Add(candidate))
                    return candidate;
                suffix++;
            }
        }

        private static string NormalizeEntryName(string value)
        {
            string normalized = (value ?? string.Empty).Replace('\\', '/');
            string[] parts = normalized.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                return "entry";

            for (int i = 0; i < parts.Length; i++)
                parts[i] = SanitizeZipEntryPathSegment(parts[i]);

            return string.Join("/", parts);
        }

        private static string NormalizeEntryDirectory(string value)
        {
            return NormalizeEntryName(value) + "/";
        }

        private static string SanitizeZipEntryPathSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "entry";

            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if ((c >= 'A' && c <= 'Z') ||
                    (c >= 'a' && c <= 'z') ||
                    (c >= '0' && c <= '9') ||
                    c == '.' ||
                    c == '-' ||
                    c == '_')
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('_');
                }
            }

            string segment = sb.ToString().Trim('_', '.', '-');
            if (string.IsNullOrEmpty(segment) || segment == "." || segment == "..")
                return "entry";

            string extension = Path.GetExtension(value);
            if (!string.IsNullOrEmpty(extension) && value.Length > extension.Length)
            {
                string safeExtension = SanitizeZipEntryPathSegment(extension.TrimStart('.'));
                if (!string.IsNullOrEmpty(safeExtension) &&
                    string.Equals(segment, safeExtension, StringComparison.Ordinal))
                {
                    return "entry." + safeExtension;
                }
            }

            return segment;
        }

        private static string NormalizePath(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return path ?? string.Empty;
            }
        }

        private static bool PathsEqual(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
                return false;

            return string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPathInsideDirectory(string path, string directory)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(directory))
                return false;

            try
            {
                string fullDirectory = Path.GetFullPath(directory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                                       Path.DirectorySeparatorChar;
                string fullPath = Path.GetFullPath(path);
                return fullPath.StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void DeleteIfExists(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best effort cleanup only.
            }
        }
    }
}
