using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Leaderboards.Catalog
{
    public sealed class LeaderboardCatalogFileStore : ILeaderboardCatalogStore
    {
        private readonly string directory;
        private readonly LeaderboardCatalogIsolationPolicy isolation;
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        public LeaderboardCatalogFileStore(string directory, LeaderboardCatalogIsolationPolicy isolation)
        {
            if (string.IsNullOrWhiteSpace(directory))
                throw new ArgumentException("Catalog cache directory is required.", nameof(directory));
            this.isolation = isolation ?? throw new ArgumentNullException(nameof(isolation));
            this.directory = Path.GetFullPath(directory);
        }

        public string GetFilePath(string endpoint, string channel)
        {
            if (!LeaderboardCatalogChannel.IsValid(channel))
                throw new ArgumentException("Unsupported catalog channel.", nameof(channel));
            string normalized = LeaderboardCatalogValidator.NormalizeHttpsEndpoint(endpoint);
            if (string.IsNullOrEmpty(normalized))
                throw new ArgumentException("Endpoint must be a valid https:// URL.", nameof(endpoint));
            string scopeKey = isolation.Mode == CatalogIsolationMode.DedicatedDeployment
                ? isolation.DeploymentId + "|" + channel + "|" + normalized
                : channel + "|" + normalized;
            return Path.Combine(directory,
                $"catalog_v{LeaderboardCatalogValidator.SchemaVersion}_{channel}_{HashPrefix16(scopeKey)}.json");
        }

        public LeaderboardCatalogCacheRecord Load(string endpoint, string channel)
        {
            string normalized = LeaderboardCatalogValidator.NormalizeHttpsEndpoint(endpoint);
            if (string.IsNullOrEmpty(normalized) || !isolation.MatchesEndpoint(normalized, channel))
                return null;
            try
            {
                if (!Directory.Exists(directory) || IsReparsePoint(directory))
                    return null;
                string path = GetFilePath(normalized, channel);
                if (!File.Exists(path) || IsReparsePoint(path))
                    return null;
                if (new FileInfo(path).Length > LeaderboardCatalogValidator.MaxCacheRecordBytes)
                    return null;
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0 || bytes.Length > LeaderboardCatalogValidator.MaxCacheRecordBytes)
                    return null;
                string raw = Utf8NoBom.GetString(bytes);
                if (!LeaderboardCatalogJson.TryParseCacheRecord(raw, LeaderboardCatalogValidator.MaxCacheRecordBytes, out var record, out _))
                    return null;
                if (record.FormatVersion != LeaderboardCatalogCacheRecord.CurrentFormatVersion ||
                    record.FetchedAtUnix <= 0 ||
                    !string.Equals(LeaderboardCatalogValidator.NormalizeHttpsEndpoint(record.Endpoint), normalized, StringComparison.Ordinal) ||
                    !string.Equals(record.Channel, channel, StringComparison.Ordinal) ||
                    !LeaderboardCatalogValidator.TryValidate(record.Snapshot, channel, isolation, out _))
                    return null;

                string safeETag = LeaderboardCatalogValidator.IsValidSingleEntityTag(record.ETag) ? record.ETag : null;
                if (!string.Equals(safeETag, record.ETag, StringComparison.Ordinal))
                {
                    record = new LeaderboardCatalogCacheRecord(
                        record.FormatVersion, normalized, channel, safeETag, record.FetchedAtUnix, record.Snapshot);
                }
                return record;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or DecoderFallbackException)
            {
                return null;
            }
        }

        public void Save(LeaderboardCatalogCacheRecord record)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            string normalized = LeaderboardCatalogValidator.NormalizeHttpsEndpoint(record.Endpoint);
            string reason = null;
            if (string.IsNullOrEmpty(normalized) ||
                record.FetchedAtUnix <= 0 ||
                !isolation.MatchesEndpoint(normalized, record.Channel) ||
                !LeaderboardCatalogValidator.TryValidate(record.Snapshot, record.Channel, isolation, out reason))
                throw new ArgumentException("Refusing to persist an invalid catalog cache record: " + (reason ?? "invalid_record"), nameof(record));

            string safeETag = LeaderboardCatalogValidator.IsValidSingleEntityTag(record.ETag) ? record.ETag : null;
            var safeRecord = new LeaderboardCatalogCacheRecord(
                LeaderboardCatalogCacheRecord.CurrentFormatVersion,
                normalized,
                record.Channel,
                safeETag,
                record.FetchedAtUnix,
                record.Snapshot);

            string serialized = LeaderboardCatalogJson.SerializeCacheRecord(safeRecord);
            byte[] payload = Utf8NoBom.GetBytes(serialized);
            if (payload.Length > LeaderboardCatalogValidator.MaxCacheRecordBytes)
                throw new InvalidOperationException("Serialized catalog cache record exceeds maximum size.");

            Directory.CreateDirectory(directory);
            if (IsReparsePoint(directory))
                throw new IOException("Refusing to write catalog cache into a reparse point directory.");

            string target = GetFilePath(normalized, safeRecord.Channel);
            if (File.Exists(target) && IsReparsePoint(target))
                throw new IOException("Refusing to overwrite a reparse point catalog cache file.");

            string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, payload);
                if (File.Exists(target))
                    File.Replace(temp, target, null, ignoreMetadataErrors: true);
                else
                    File.Move(temp, target);
            }
            finally
            {
                if (File.Exists(temp))
                    try { File.Delete(temp); } catch (IOException) { }
            }
        }

        private static bool IsReparsePoint(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return true; }
        }

        private static string HashPrefix16(string input)
        {
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(input ?? string.Empty));
            var sb = new StringBuilder(16);
            for (int i = 0; i < 8; i++)
                sb.Append(digest[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
