using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace ZeroEngine.Playtest
{
    public static class SaveCorpusExpectedBehaviors
    {
        public const string LoadSuccess = "load_success";
        public const string MigrateSuccess = "migrate_success";
        public const string GracefulFallback = "graceful_fallback";
    }

    public static class SaveCorpusOrigins
    {
        public const string Synthetic = "synthetic";
        public const string InternalQaBuild = "internal_qa_build";
    }

    [Serializable]
    public sealed class SaveCorpusFile
    {
        [JsonProperty("name")] public string Name;
        [JsonProperty("bytes")] public long Bytes;
        [JsonProperty("sha256")] public string Sha256;
    }

    [Serializable]
    public sealed class SaveCorpusProducedBy
    {
        [JsonProperty("buildVersion")] public string BuildVersion;
        [JsonProperty("changeset")] public object Changeset;
        [JsonProperty("generator")] public string Generator;
    }

    [Serializable]
    public sealed class SaveCorpusEntry
    {
        [JsonProperty("id")] public string Id;
        [JsonProperty("category")] public string Category;
        [JsonProperty("relativeDir")] public string RelativeDir;
        [JsonProperty("slot")] public int Slot = 1;
        [JsonProperty("origin")] public string Origin;
        [JsonProperty("producedBy")] public SaveCorpusProducedBy ProducedBy;
        [JsonProperty("privacyReview")] public string PrivacyReview;
        [JsonProperty("retention")] public string Retention;
        [JsonProperty("expectedBehavior")] public string ExpectedBehavior;
        [JsonProperty("files")] public List<SaveCorpusFile> Files = new();
        [JsonProperty("expectations")] public Dictionary<string, object> Expectations = new();
    }

    [Serializable]
    public sealed class SaveCorpusManifest
    {
        [JsonProperty("schemaVersion")] public int SchemaVersion = 1;
        [JsonProperty("project")] public string Project;
        [JsonProperty("corpusRoot")] public string CorpusRoot;
        [JsonProperty("maxTotalBytes")] public long MaxTotalBytes = 5L * 1024L * 1024L;
        [JsonProperty("entries")] public List<SaveCorpusEntry> Entries = new();
    }

    /// <summary>
    /// Fail-closed loader and staging helper for packaged save compatibility corpus manifests
    /// (enforcing SHA-256 integrity, <= 5 MiB ceiling, and zero player_reported fixtures).
    /// </summary>
    public static class SaveCorpusLoader
    {
        public const long HardMaxTotalBytes = 5L * 1024L * 1024L;
        private static readonly Regex Sha256LowerRegex = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
        private static readonly Regex RelativeDirRegex = new("^(versioned|corrupted)/[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
        private static readonly Regex SafeEntryIdRegex = new("^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant);

        public static bool LoadAndVerify(
            string manifestPath,
            string corpusBaseDir,
            out SaveCorpusManifest manifest,
            out List<string> errors)
        {
            manifest = null;
            errors = new List<string>();

            if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
            {
                errors.Add($"Save corpus manifest not found: {manifestPath}");
                return false;
            }

            try
            {
                manifest = PlaytestJson.Deserialize<SaveCorpusManifest>(File.ReadAllText(manifestPath));
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to parse save corpus manifest: {ex.GetType().Name}: {ex.Message}");
                return false;
            }

            if (manifest == null)
            {
                errors.Add("Save corpus manifest deserialized to null.");
                return false;
            }

            if (manifest.SchemaVersion != 1)
                errors.Add($"Unsupported save corpus schemaVersion: {manifest.SchemaVersion}");
            if (string.IsNullOrWhiteSpace(manifest.Project))
                errors.Add("Save corpus manifest requires non-empty project.");
            if (string.IsNullOrWhiteSpace(manifest.CorpusRoot))
                errors.Add("Save corpus manifest requires non-empty corpusRoot.");
            if (manifest.MaxTotalBytes <= 0 || manifest.MaxTotalBytes > HardMaxTotalBytes)
                errors.Add($"maxTotalBytes ({manifest.MaxTotalBytes}) must be in [1, {HardMaxTotalBytes}].");
            if (manifest.Entries == null || manifest.Entries.Count == 0)
            {
                errors.Add("Save corpus manifest must declare at least one entry.");
                return false;
            }

            string effectiveBaseDir = !string.IsNullOrWhiteSpace(corpusBaseDir)
                ? Path.GetFullPath(corpusBaseDir)
                : Path.GetDirectoryName(Path.GetFullPath(manifestPath));
            string normalizedBase = effectiveBaseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            long totalBytes = 0;
            var seenIds = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < manifest.Entries.Count; i++)
            {
                var entry = manifest.Entries[i];
                if (entry == null)
                {
                    errors.Add($"Entry[{i}] is null.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(entry.Id) || !SafeEntryIdRegex.IsMatch(entry.Id))
                    errors.Add($"Entry[{i}] has invalid id '{entry.Id}'.");
                else if (!seenIds.Add(entry.Id))
                    errors.Add($"Duplicate corpus entry id '{entry.Id}'.");

                if (entry.Category != "versioned" && entry.Category != "corrupted")
                    errors.Add($"Entry '{entry.Id}' has invalid category '{entry.Category}'.");

                if (string.IsNullOrWhiteSpace(entry.RelativeDir) ||
                    entry.RelativeDir.IndexOf("player_reported", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    entry.RelativeDir.Contains("..") ||
                    !RelativeDirRegex.IsMatch(entry.RelativeDir))
                {
                    errors.Add($"Entry '{entry.Id}' has forbidden or invalid relativeDir '{entry.RelativeDir}'.");
                }

                if (entry.Slot < 1 || entry.Slot > 3)
                    errors.Add($"Entry '{entry.Id}' has out-of-range slot {entry.Slot}.");

                if (entry.Origin != SaveCorpusOrigins.Synthetic && entry.Origin != SaveCorpusOrigins.InternalQaBuild)
                    errors.Add($"Entry '{entry.Id}' has disallowed origin '{entry.Origin}'.");

                if (entry.ProducedBy == null || string.IsNullOrWhiteSpace(entry.ProducedBy.BuildVersion) || string.IsNullOrWhiteSpace(entry.ProducedBy.Generator))
                    errors.Add($"Entry '{entry.Id}' missing producedBy provenance.");

                if (string.IsNullOrWhiteSpace(entry.PrivacyReview) || entry.PrivacyReview.Trim().Length < 8)
                    errors.Add($"Entry '{entry.Id}' missing privacyReview clearance.");

                if (!string.Equals(entry.Retention, "permanent_regression", StringComparison.Ordinal))
                    errors.Add($"Entry '{entry.Id}' must declare retention='permanent_regression'.");

                if (entry.ExpectedBehavior != SaveCorpusExpectedBehaviors.LoadSuccess &&
                    entry.ExpectedBehavior != SaveCorpusExpectedBehaviors.MigrateSuccess &&
                    entry.ExpectedBehavior != SaveCorpusExpectedBehaviors.GracefulFallback)
                {
                    errors.Add($"Entry '{entry.Id}' has invalid expectedBehavior '{entry.ExpectedBehavior}'.");
                }

                if (entry.Files == null || entry.Files.Count == 0)
                {
                    errors.Add($"Entry '{entry.Id}' declares no files.");
                    continue;
                }

                string entryDir = Path.GetFullPath(Path.Combine(effectiveBaseDir, entry.RelativeDir.Replace('/', Path.DirectorySeparatorChar)));
                if (!entryDir.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Entry '{entry.Id}' escapes corpus root: {entry.RelativeDir}");
                    continue;
                }

                for (int f = 0; f < entry.Files.Count; f++)
                {
                    var file = entry.Files[f];
                    if (file == null || string.IsNullOrWhiteSpace(file.Name) || file.Name.Contains("/") || file.Name.Contains("\\") || file.Name.Contains(".."))
                    {
                        errors.Add($"Entry '{entry.Id}' has invalid file name '{file?.Name}'.");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(file.Sha256) || !Sha256LowerRegex.IsMatch(file.Sha256))
                    {
                        errors.Add($"Entry '{entry.Id}' file '{file.Name}' has invalid sha256 '{file.Sha256}'.");
                        continue;
                    }

                    string filePath = Path.Combine(entryDir, file.Name);
                    if (!File.Exists(filePath))
                    {
                        errors.Add($"Entry '{entry.Id}' missing file '{file.RelativePathDisplay(entry.RelativeDir)}'.");
                        continue;
                    }

                    var info = new FileInfo(filePath);
                    if (info.Length != file.Bytes)
                        errors.Add($"Entry '{entry.Id}' file '{file.Name}' byte mismatch: expected={file.Bytes}, actual={info.Length}.");

                    string actualSha = PlaytestJson.ComputeFileSha256Hex(filePath);
                    if (!string.Equals(actualSha, file.Sha256, StringComparison.Ordinal))
                        errors.Add($"Entry '{entry.Id}' file '{file.Name}' sha256 mismatch: expected={file.Sha256}, actual={actualSha}.");

                    totalBytes += info.Length;
                }
            }

            if (totalBytes > manifest.MaxTotalBytes || totalBytes > HardMaxTotalBytes)
                errors.Add($"Total corpus size {totalBytes} exceeds cap {Math.Min(manifest.MaxTotalBytes, HardMaxTotalBytes)}.");

            return errors.Count == 0;
        }

        public static void StageEntryToDirectory(
            SaveCorpusEntry entry,
            string corpusBaseDir,
            string targetSaveDir)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (string.IsNullOrWhiteSpace(corpusBaseDir)) throw new ArgumentException("corpusBaseDir is required.", nameof(corpusBaseDir));
            if (string.IsNullOrWhiteSpace(targetSaveDir)) throw new ArgumentException("targetSaveDir is required.", nameof(targetSaveDir));

            if (Directory.Exists(targetSaveDir))
            {
                foreach (string existing in Directory.GetFiles(targetSaveDir))
                    File.Delete(existing);
            }
            else
            {
                Directory.CreateDirectory(targetSaveDir);
            }

            string sourceDir = Path.Combine(corpusBaseDir, entry.RelativeDir.Replace('/', Path.DirectorySeparatorChar));
            for (int i = 0; i < entry.Files.Count; i++)
            {
                var file = entry.Files[i];
                string src = Path.Combine(sourceDir, file.Name);
                string dst = Path.Combine(targetSaveDir, file.Name);
                File.Copy(src, dst, overwrite: true);
            }
        }

        private static string RelativePathDisplay(this SaveCorpusFile file, string relativeDir) =>
            $"{relativeDir}/{file.Name}";
    }
}
