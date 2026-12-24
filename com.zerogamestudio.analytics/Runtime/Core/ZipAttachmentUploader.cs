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
    /// <summary>
    /// 通用 ZIP 附件上传器 - SDK 内置实现
    /// 支持指数退避重试和离线队列
    /// </summary>
    public partial class ZipAttachmentUploader : IAttachmentUploader
    {
        private const int MaxPixels = 1920 * 1080;
        private const int JpgQuality = 70;
        private const int MaxFileReadAttempts = 3;
        private const int FileReadRetryDelayMs = 40;
        private const int MaxZipEntries = 90;
        private const int ReservedManifestEntries = 1;
        private const long MaxLogBytes = 4L * 1024L * 1024L;
        private const long MaxZipUncompressedBytes = 45L * 1024L * 1024L;
        private const long ManifestReserveBytes = 64L * 1024L;
        private const long AttachmentBytesBudget = MaxZipUncompressedBytes - ManifestReserveBytes;
        private const string ClientPolicyVersion = "zgs-analytics-upload-v1";
        private const string FeedbackFileName = "Feedback.txt";
        private const string FeedbackContextEntryPath = FeedbackContextSnapshot.ArchiveEntryRelativePath;
        private const string ManifestFileName = "UploadManifest.json";
        private const string CurrentPlayerLogFileName = "Player.log";
        private const string PreviousPlayerLogFileName = "Player-prev.log";
        private enum AttachmentKind
        {
            Generic,
            Screenshot,
            CurrentPlayerLog,
            PreviousPlayerLog,
            ProjectState
        }

        private sealed class AttachmentCandidate
        {
            public string SourcePath;
            public string ManifestPath;
            public string EntryName;
            public byte[] GeneratedBytes;
            public AttachmentKind Kind;
            public int Priority;
            public int Order;
            public string PreSkippedReason;

            public bool IsLog => Kind == AttachmentKind.CurrentPlayerLog || Kind == AttachmentKind.PreviousPlayerLog;
        }

        [Serializable]
        private sealed class UploadManifest
        {
            public string clientPolicyVersion = ClientPolicyVersion;
            public string submissionId = string.Empty;
            public bool partial;
            public bool truncated;
            public bool skipped;
            public int maxEntries = MaxZipEntries;
            public long maxUncompressedBytes = MaxZipUncompressedBytes;
            public long maxLogBytes = MaxLogBytes;
            public bool manifestTruncated;
            public int omittedAttachmentRecords;
            public long omittedAttachmentOriginalBytes;
            public long omittedAttachmentIncludedBytes;
            public string manifestTruncationReason = string.Empty;
            public List<UploadManifestAttachment> attachments = new();
            public List<UploadManifestMetadata> metadata = new();
        }

        [Serializable]
        private sealed class UploadManifestMetadata
        {
            public string key;
            public string value;
        }

        [Serializable]
        private sealed class UploadManifestAttachment
        {
            public string path;
            public string entryName;
            public long originalBytes;
            public long includedBytes;
            public string status;
            public string reason;
        }

        public IEnumerator Upload(AttachmentUploadRequest request)
        {
            request = request ?? new AttachmentUploadRequest();
            var submissionRequest = new FeedbackSubmissionRequest
            {
                UserMessage = request.UserMessage,
                UserName = request.UserName,
                FilesToInclude = request.FilesToInclude ?? Array.Empty<string>(),
                ExtraData = request.ExtraData ?? new Dictionary<string, object>(),
                LegacyTimelineJson = request.TimelineJson,
                LegacyDirectoriesToInclude = request.DirectoriesToInclude ?? Array.Empty<string>()
            };

            yield return FeedbackSubmissionService.Submit(submissionRequest, null);
        }

        internal static bool TryCreateFeedbackZip(
            FeedbackSubmissionRequest request,
            FeedbackPackageCollector collector,
            string submissionId,
            string timelineJson,
            out string zipPath,
            out string version,
            out string safeUserName,
            byte[] feedbackContextBytes = null)
        {
            safeUserName = SanitizeFileName(request.UserName ?? "Unknown");
            version = BuildUploadVersion(AnalyticsConfig.AppId, Application.productName, Application.version);
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string prefixBase = BuildZipEntryPrefix(version, safeUserName, timestamp);
            string zipEntryPrefix = prefixBase + "_" + SanitizeZipEntryPathSegment(submissionId);
            string prefixDir = zipEntryPrefix + "/";
            string feedbackDirectory = FeedbackUploadQueue.FeedbackDirectory;
            zipPath = Path.Combine(feedbackDirectory, BuildZipFileName(zipEntryPrefix));
            string temporaryZipPath = zipPath + ".tmp-" + Guid.NewGuid().ToString("N");
            DeleteIfExists(zipPath);
            DeleteIfExists(temporaryZipPath);

            byte[] effectiveContextBytes = feedbackContextBytes ??
                FeedbackContextSnapshot.Capture(
                    submissionId,
                    FeedbackSubmissionService.ResolveContextSupplement(request)).ToUtf8Bytes();

            string legacyTimeline = FeedbackTimelineSerializer.BoundLegacyText(request.LegacyTimelineJson);
            string effectiveTimeline = string.IsNullOrEmpty(legacyTimeline) ? timelineJson : legacyTimeline;
            bool created = TryCreateZip(
                request.UserName,
                request.Contact,
                request.UserMessage,
                effectiveTimeline,
                request.LegacyDirectoriesToInclude,
                Array.Empty<string>(),
                collector,
                submissionId,
                temporaryZipPath,
                zipEntryPrefix,
                prefixDir,
                Application.temporaryCachePath,
                feedbackDirectory,
                effectiveContextBytes);

            if (!created || !IsValidZip(temporaryZipPath))
            {
                DeleteIfExists(temporaryZipPath);
                return false;
            }

            try
            {
                File.Move(temporaryZipPath, zipPath);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                AnalyticsLog.LogWarning($"[ZipAttachmentUploader] 反馈 ZIP 落盘失败: {e.GetType().Name}");
                DeleteIfExists(temporaryZipPath);
                DeleteIfExists(zipPath);
                return false;
            }
        }

        private static bool IsValidZip(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length <= 0)
                    return false;

                using (ZipArchive archive = ZipFile.OpenRead(path))
                {
                    return archive.Entries.Count > 0;
                }
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            {
                AnalyticsLog.LogWarning($"[ZipAttachmentUploader] 反馈 ZIP 校验失败: {e.GetType().Name}");
                return false;
            }
        }

        private static bool TryCreateZip(
            AttachmentUploadRequest request,
            string zipPath,
            string prefix,
            string prefixDir,
            string temporaryDirectory,
            string feedbackDirectory)
        {
            return TryCreateZip(
                request.UserName,
                request.UserMessage,
                request.TimelineJson,
                request.DirectoriesToInclude,
                request.FilesToInclude,
                zipPath,
                prefix,
                prefixDir,
                temporaryDirectory,
                feedbackDirectory);
        }

        private static bool TryCreateZip(
            string userName,
            string userMessage,
            string timelineJson,
            IEnumerable<string> directoriesToInclude,
            IEnumerable<string> filesToInclude,
            string zipPath,
            string prefix,
            string prefixDir,
            string temporaryDirectory,
            string feedbackDirectory)
        {
            return TryCreateZip(
                userName,
                string.Empty,
                userMessage,
                timelineJson,
                directoriesToInclude,
                filesToInclude,
                null,
                string.Empty,
                zipPath,
                prefix,
                prefixDir,
                temporaryDirectory,
                feedbackDirectory);
        }

        private static bool TryCreateZip(
            string userName,
            string contact,
            string userMessage,
            string timelineJson,
            IEnumerable<string> directoriesToInclude,
            IEnumerable<string> filesToInclude,
            FeedbackPackageCollector collector,
            string submissionId,
            string zipPath,
            string prefix,
            string prefixDir,
            string temporaryDirectory,
            string feedbackDirectory,
            byte[] feedbackContextBytes = null)
        {
            try
            {
                prefix = SanitizeZipEntryPathSegment(prefix);
                prefixDir = NormalizeEntryDirectory(prefixDir);

                string feedbackContent = BuildFeedbackContent(
                    userName,
                    contact,
                    userMessage,
                    timelineJson);
                byte[] feedbackBytes = Encoding.UTF8.GetBytes(feedbackContent);
                if (feedbackBytes.Length > AttachmentBytesBudget)
                    return false;

                var manifest = new UploadManifest { submissionId = submissionId ?? string.Empty };
                AddCollectorMetadata(manifest, collector);
                int entryCount = 0;
                long uncompressedBytes = 0;

                using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    string feedbackEntryName = prefixDir + FeedbackFileName;
                    AddBytesToZip(zip, feedbackBytes, feedbackEntryName);
                    entryCount++;
                    uncompressedBytes += feedbackBytes.Length;
                    AddManifestAttachment(
                        manifest,
                        FeedbackFileName,
                        feedbackEntryName,
                        feedbackBytes.Length,
                        feedbackBytes.Length,
                        "included",
                        "required");

                    if (feedbackContextBytes != null &&
                        feedbackContextBytes.Length > 0 &&
                        feedbackContextBytes.Length <= FeedbackContextSnapshot.MaxJsonBytes &&
                        uncompressedBytes + feedbackContextBytes.Length <= AttachmentBytesBudget)
                    {
                        string contextEntryName = prefixDir + FeedbackContextEntryPath;
                        AddBytesToZip(zip, feedbackContextBytes, contextEntryName);
                        entryCount++;
                        uncompressedBytes += feedbackContextBytes.Length;
                        AddManifestAttachment(
                            manifest,
                            FeedbackContextEntryPath,
                            contextEntryName,
                            feedbackContextBytes.Length,
                            feedbackContextBytes.Length,
                            "included",
                            "required");
                    }

                    List<AttachmentCandidate> candidates = BuildAttachmentCandidates(
                        directoriesToInclude,
                        filesToInclude,
                        zipPath,
                        feedbackDirectory,
                        prefix,
                        prefixDir,
                        collector);

                    for (int i = 0; i < candidates.Count; i++)
                    {
                        AddCandidateToZip(
                            zip,
                            candidates[i],
                            temporaryDirectory,
                            manifest,
                            ref entryCount,
                            ref uncompressedBytes);
                    }

                    long maxManifestBytes = Math.Min(
                        ManifestReserveBytes,
                        Math.Max(256, MaxZipUncompressedBytes - uncompressedBytes));
                    byte[] manifestBytes = BuildManifestBytesWithinBudgetForEntries(
                        manifest,
                        maxManifestBytes,
                        NormalizeEntryName(prefixDir + FeedbackFileName),
                        NormalizeEntryName(prefixDir + FeedbackContextEntryPath));
                    AddBytesToZip(zip, manifestBytes, prefixDir + ManifestFileName);
                }

                return true;
            }
            catch (Exception e)
            {
                AnalyticsLog.LogWarning($"[ZipAttachmentUploader] 创建反馈 ZIP 失败: {e.GetType().Name}");
                DeleteIfExists(zipPath);
                return false;
            }
        }

        private static string BuildFeedbackContent(
            string userName,
            string contact,
            string userMessage,
            string timelineJson)
        {
            var builder = new StringBuilder();
            builder.Append("User: ").AppendLine(userName ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(contact))
                builder.Append("Contact: ").AppendLine(contact);
            builder.Append("Message: ").AppendLine(userMessage ?? string.Empty);
            builder.AppendLine().AppendLine("---TIMELINE---");
            builder.Append(timelineJson ?? string.Empty);
            return builder.ToString();
        }

        private static void AddCollectorMetadata(
            UploadManifest manifest,
            FeedbackPackageCollector collector)
        {
            if (collector == null)
                return;

            foreach (FeedbackPackageCollector.MetadataItem item in collector.Metadata)
            {
                manifest.metadata.Add(new UploadManifestMetadata
                {
                    key = item.Key,
                    value = item.Value
                });
            }
        }

        private static List<AttachmentCandidate> BuildAttachmentCandidates(
            IEnumerable<string> directoriesToInclude,
            IEnumerable<string> filesToInclude,
            string zipPath,
            string feedbackDirectory,
            string prefix,
            string prefixDir,
            FeedbackPackageCollector collector = null)
        {
            var result = new List<AttachmentCandidate>();
            var usedSourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                NormalizeEntryName(prefixDir + FeedbackFileName),
                NormalizeEntryName(prefixDir + ManifestFileName),
                NormalizeEntryName(prefixDir + FeedbackContextEntryPath)
            };
            int order = 0;

            if (directoriesToInclude != null)
            {
                foreach (string directory in directoriesToInclude)
                    AddDirectoryCandidates(result, usedSourcePaths, usedEntryNames, directory, zipPath, feedbackDirectory, prefixDir, ref order);
            }

            if (filesToInclude != null)
            {
                int screenshotIndex = 0;
                foreach (string path in filesToInclude)
                {
                    if (string.IsNullOrEmpty(path) || !File.Exists(path) || !usedSourcePaths.Add(NormalizePath(path)))
                        continue;

                    AttachmentKind kind = GetAttachmentKind(path);
                    string entryName;
                    int priority;
                    if (IsImageFile(path) && !IsPlayerLog(kind))
                    {
                        screenshotIndex++;
                        kind = AttachmentKind.Screenshot;
                        entryName = prefixDir + $"{prefix}_Screenshot{screenshotIndex}.jpg";
                        priority = 20;
                    }
                    else
                    {
                        entryName = prefixDir + Path.GetFileName(path);
                        priority = IsPlayerLog(kind) ? 10 : 30;
                    }

                    result.Add(new AttachmentCandidate
                    {
                        SourcePath = path,
                        ManifestPath = Path.GetFileName(path),
                        EntryName = MakeUniqueEntryName(entryName, usedEntryNames),
                        Kind = kind,
                        Priority = priority,
                        Order = order++
                    });
                }
            }

            AddCollectorCandidates(
                result,
                usedSourcePaths,
                usedEntryNames,
                collector,
                feedbackDirectory,
                prefixDir,
                ref order);

            result.Sort(CompareCandidatePriority);
            return result;
        }

        private static void AddCollectorCandidates(
            List<AttachmentCandidate> result,
            HashSet<string> usedSourcePaths,
            HashSet<string> usedEntryNames,
            FeedbackPackageCollector collector,
            string feedbackDirectory,
            string prefixDir,
            ref int order)
        {
            if (collector == null)
                return;

            foreach (FeedbackPackageCollector.Item item in collector.Items)
            {
                bool generated = item.GeneratedBytes != null;
                string normalizedSource = generated ? string.Empty : NormalizePath(item.SourcePath);
                if (!generated && !usedSourcePaths.Add(normalizedSource))
                    continue;

                string relativePath = string.IsNullOrWhiteSpace(item.ArchiveRelativePath)
                    ? Path.GetFileName(item.SourcePath)
                    : item.ArchiveRelativePath;
                if (item.Kind == FeedbackAttachmentKind.Screenshot)
                    relativePath = Path.ChangeExtension(relativePath, ".jpg");

                string skippedReason = string.Empty;
                if (!generated && !File.Exists(item.SourcePath))
                    skippedReason = "file_missing";
                else if (!generated && IsPathInsideDirectory(item.SourcePath, feedbackDirectory))
                    skippedReason = "feedback_queue_directory";

                result.Add(new AttachmentCandidate
                {
                    SourcePath = item.SourcePath,
                    ManifestPath = NormalizeEntryName(relativePath),
                    EntryName = MakeUniqueEntryName(prefixDir + relativePath, usedEntryNames),
                    GeneratedBytes = item.GeneratedBytes,
                    Kind = ToAttachmentKind(item.Kind),
                    Priority = (int)item.Priority,
                    Order = order++,
                    PreSkippedReason = skippedReason
                });
            }
        }

        private static void AddDirectoryCandidates(
            List<AttachmentCandidate> result,
            HashSet<string> usedSourcePaths,
            HashSet<string> usedEntryNames,
            string directory,
            string zipPath,
            string feedbackDirectory,
            string prefixDir,
            ref int order)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return;

            try
            {
                foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    if (string.IsNullOrEmpty(file) || !File.Exists(file) || !usedSourcePaths.Add(NormalizePath(file)))
                        continue;

                    string rel = BuildRelativeEntryName(directory, file);
                    AttachmentKind kind = GetAttachmentKind(file);
                    string skippedReason = string.Empty;
                    if (PathsEqual(file, zipPath))
                        skippedReason = "current_zip_file";
                    else if (IsPathInsideDirectory(file, feedbackDirectory))
                        skippedReason = "feedback_queue_directory";

                    result.Add(new AttachmentCandidate
                    {
                        SourcePath = file,
                        ManifestPath = rel,
                        EntryName = MakeUniqueEntryName(prefixDir + rel, usedEntryNames),
                        Kind = kind,
                        Priority = IsPlayerLog(kind) ? 10 : 40,
                        Order = order++,
                        PreSkippedReason = skippedReason
                    });
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                AnalyticsLog.LogWarning($"[ZipAttachmentUploader] 扫描附件目录失败: {e.GetType().Name}");
            }
        }

        private static void AddCandidateToZip(
            ZipArchive zip,
            AttachmentCandidate candidate,
            string temporaryDirectory,
            UploadManifest manifest,
            ref int entryCount,
            ref long uncompressedBytes)
        {
            long originalBytes = candidate.GeneratedBytes == null
                ? GetFileLength(candidate.SourcePath)
                : candidate.GeneratedBytes.LongLength;
            string manifestPath = string.IsNullOrWhiteSpace(candidate.ManifestPath)
                ? Path.GetFileName(candidate.SourcePath)
                : candidate.ManifestPath;

            if (!string.IsNullOrEmpty(candidate.PreSkippedReason))
            {
                AddManifestAttachment(
                    manifest,
                    manifestPath,
                    candidate.EntryName,
                    originalBytes,
                    0,
                    "skipped",
                    candidate.PreSkippedReason);
                return;
            }

            if (entryCount + 1 + ReservedManifestEntries > MaxZipEntries)
            {
                AddManifestAttachment(
                    manifest,
                    manifestPath,
                    candidate.EntryName,
                    originalBytes,
                    0,
                    "skipped",
                    "entry_budget_exceeded");
                return;
            }

            long budgetBytes = candidate.IsLog ? Math.Min(originalBytes, MaxLogBytes) : originalBytes;
            if (candidate.Kind != AttachmentKind.Screenshot &&
                uncompressedBytes + budgetBytes > AttachmentBytesBudget)
            {
                AddManifestAttachment(
                    manifest,
                    manifestPath,
                    candidate.EntryName,
                    originalBytes,
                    0,
                    "skipped",
                    "uncompressed_budget_exceeded");
                return;
            }

            if (!TryPrepareAttachmentBytes(candidate, temporaryDirectory, out byte[] bytes, out Exception lastException))
            {
                string failureType = lastException == null ? "Unknown" : lastException.GetType().Name;
                AddManifestAttachment(
                    manifest,
                    manifestPath,
                    candidate.EntryName,
                    originalBytes,
                    0,
                    "skipped",
                    $"read_failed: {failureType}");
                AnalyticsLog.LogWarning($"[ZipAttachmentUploader] 跳过附件: {failureType}");
                return;
            }

            if (uncompressedBytes + bytes.Length > AttachmentBytesBudget)
            {
                AddManifestAttachment(
                    manifest,
                    manifestPath,
                    candidate.EntryName,
                    originalBytes,
                    0,
                    "skipped",
                    "uncompressed_budget_exceeded");
                return;
            }

            AddBytesToZip(zip, bytes, candidate.EntryName);
            entryCount++;
            uncompressedBytes += bytes.Length;

            bool truncated = candidate.IsLog && originalBytes > bytes.Length;
            AddManifestAttachment(
                manifest,
                manifestPath,
                candidate.EntryName,
                originalBytes,
                bytes.Length,
                truncated ? "truncated" : "included",
                truncated ? $"tail_truncated_to_{MaxLogBytes}_bytes" : "within_budget");
        }
    }
}
