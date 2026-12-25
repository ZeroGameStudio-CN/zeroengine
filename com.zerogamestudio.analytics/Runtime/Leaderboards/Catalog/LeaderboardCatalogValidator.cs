using System;
using System.Collections.Generic;

namespace ZeroEngine.Leaderboards.Catalog
{
    public static class LeaderboardCatalogValidator
    {
        public const int SchemaVersion = 1;
        public const int MaxCatalogBytes = 32 * 1024;
        public const int MaxCacheRecordBytes = 64 * 1024;
        public const int MinTtlSeconds = 30;
        public const int MaxTtlSeconds = 3600;
        public const int MaxEntries = 128;

        public static string NormalizeHttpsEndpoint(string endpoint)
        {
            if (string.IsNullOrWhiteSpace(endpoint))
                return string.Empty;
            string trimmed = endpoint.Trim().TrimEnd('/');
            if (!IsPrintableAscii(trimmed, 256))
                return string.Empty;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
                return string.Empty;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                return string.Empty;
            if (string.IsNullOrEmpty(uri.Host))
                return string.Empty;
            return trimmed;
        }

        // Strict single RFC 9110 entity-tag ("..." or W/"..."). Never accepts '*' or comma-separated lists.
        public static bool IsValidSingleEntityTag(string etag)
        {
            if (string.IsNullOrEmpty(etag) || etag.Length > 128)
                return false;
            int start = 0;
            if (etag.StartsWith("W/", StringComparison.Ordinal))
                start = 2;
            if (etag.Length - start < 2 || etag[start] != '"' || etag[etag.Length - 1] != '"')
                return false;
            for (int i = start + 1; i < etag.Length - 1; i++)
            {
                char ch = etag[i];
                if (ch < 32 || ch > 126 || ch == '"' || ch == '\\' || ch == ',')
                    return false;
            }
            return true;
        }

        public static bool EntityTagsEqualWeak(string left, string right)
        {
            if (!IsValidSingleEntityTag(left) || !IsValidSingleEntityTag(right))
                return false;
            string a = left.StartsWith("W/", StringComparison.Ordinal) ? left.Substring(2) : left;
            string b = right.StartsWith("W/", StringComparison.Ordinal) ? right.Substring(2) : right;
            return string.Equals(a, b, StringComparison.Ordinal);
        }

        public static bool TryParseAndValidate(
            string json,
            string expectedChannel,
            LeaderboardCatalogIsolationPolicy isolation,
            out LeaderboardCatalogSnapshot snapshot,
            out string reason)
        {
            snapshot = null;
            if (isolation == null)
            {
                reason = "missing_isolation_policy";
                return false;
            }
            if (!isolation.AllowsChannel(expectedChannel))
            {
                reason = "invalid_channel";
                return false;
            }
            if (!LeaderboardCatalogJson.TryParseSnapshot(json, MaxCatalogBytes, out var parsed, out reason))
                return false;
            if (!TryValidate(parsed, expectedChannel, isolation, out reason))
                return false;
            snapshot = parsed;
            return true;
        }

        public static bool TryParseAndValidate(
            byte[] utf8Bytes,
            string expectedChannel,
            LeaderboardCatalogIsolationPolicy isolation,
            out LeaderboardCatalogSnapshot snapshot,
            out string reason)
        {
            snapshot = null;
            if (isolation == null)
            {
                reason = "missing_isolation_policy";
                return false;
            }
            if (!isolation.AllowsChannel(expectedChannel))
            {
                reason = "invalid_channel";
                return false;
            }
            if (!LeaderboardCatalogJson.TryParseSnapshot(utf8Bytes, MaxCatalogBytes, out var parsed, out reason))
                return false;
            if (!TryValidate(parsed, expectedChannel, isolation, out reason))
                return false;
            snapshot = parsed;
            return true;
        }

        // Atomic whole-snapshot validation: any single invalid entry rejects the entire snapshot.
        public static bool TryValidate(
            LeaderboardCatalogSnapshot snapshot,
            string expectedChannel,
            LeaderboardCatalogIsolationPolicy isolation,
            out string reason)
        {
            if (isolation == null)
            {
                reason = "missing_isolation_policy";
                return false;
            }
            if (!isolation.AllowsChannel(expectedChannel))
            {
                reason = "invalid_channel";
                return false;
            }
            if (snapshot == null)
            {
                reason = "null_snapshot";
                return false;
            }
            if (snapshot.SchemaVersion != SchemaVersion)
            {
                reason = "unsupported_schema";
                return false;
            }
            if (!string.Equals(snapshot.Channel, expectedChannel, StringComparison.Ordinal))
            {
                reason = "channel_mismatch";
                return false;
            }
            if (string.IsNullOrEmpty(snapshot.Revision) || !IsPrintableAscii(snapshot.Revision, 64))
            {
                reason = "invalid_revision";
                return false;
            }
            if (snapshot.TtlSeconds < MinTtlSeconds || snapshot.TtlSeconds > MaxTtlSeconds)
            {
                reason = "invalid_ttl";
                return false;
            }
            if (!string.IsNullOrEmpty(snapshot.NoticeKey) && !IsPrintableAscii(snapshot.NoticeKey, 64))
            {
                reason = "invalid_notice_key";
                return false;
            }
            if (snapshot.Entries == null || snapshot.Entries.Count > MaxEntries)
            {
                reason = "invalid_entries";
                return false;
            }

            var seenSlots = new HashSet<string>(StringComparer.Ordinal);
            var submitToRead = new Dictionary<string, string>(StringComparer.Ordinal);
            var readToDescending = new Dictionary<string, bool>(StringComparer.Ordinal);
            var logicalToSpec = new Dictionary<string, LogicalBoardSpec>(StringComparer.Ordinal);

            for (int i = 0; i < snapshot.Entries.Count; i++)
            {
                var entry = snapshot.Entries[i];
                if (entry == null)
                {
                    reason = "null_entry";
                    return false;
                }
                if (string.IsNullOrEmpty(entry.Slot) || !IsPrintableAscii(entry.Slot, 64))
                {
                    reason = "invalid_slot";
                    return false;
                }
                if (!seenSlots.Add(entry.Slot))
                {
                    reason = "duplicate_slot";
                    return false;
                }
                if (!isolation.IsModeAllowed(entry.Mode))
                {
                    reason = "invalid_mode";
                    return false;
                }
                if (entry.Season < 0 || entry.Season > 10000)
                {
                    reason = "invalid_season";
                    return false;
                }
                if (string.IsNullOrEmpty(entry.LogicalBoard) || !IsPrintableAscii(entry.LogicalBoard, 95))
                {
                    reason = "invalid_logical_board";
                    return false;
                }
                if (string.IsNullOrEmpty(entry.ReadBoard) || !IsPrintableAscii(entry.ReadBoard, 127))
                {
                    reason = "invalid_read_board";
                    return false;
                }
                if (!string.IsNullOrEmpty(entry.SubmitBoard) && !IsPrintableAscii(entry.SubmitBoard, 95))
                {
                    reason = "invalid_submit_board";
                    return false;
                }

                if (entry.ReadonlyArchive)
                {
                    if (entry.Writable)
                    {
                        reason = "writable_archive";
                        return false;
                    }
                    if (!string.IsNullOrEmpty(entry.SubmitBoard))
                    {
                        reason = "archive_submit_board";
                        return false;
                    }
                    if (!isolation.IsValidArchiveReadBoardForChannel(entry.ReadBoard, expectedChannel))
                    {
                        reason = "invalid_archive_read_board";
                        return false;
                    }
                }
                else
                {
                    if (string.IsNullOrEmpty(entry.SubmitBoard))
                    {
                        reason = "missing_submit_board";
                        return false;
                    }
                    if (!isolation.IsValidSubmitBoardForChannel(entry.SubmitBoard, expectedChannel))
                    {
                        reason = "invalid_submit_board_for_channel";
                        return false;
                    }
                    if (!isolation.IsValidActiveReadBoardForChannel(entry.ReadBoard, expectedChannel))
                    {
                        reason = "invalid_read_board_for_channel";
                        return false;
                    }
                    if (submitToRead.TryGetValue(entry.SubmitBoard, out string prevRead) &&
                        !string.Equals(prevRead, entry.ReadBoard, StringComparison.Ordinal))
                    {
                        reason = "conflicting_submit_read";
                        return false;
                    }
                    submitToRead[entry.SubmitBoard] = entry.ReadBoard;
                }

                if (readToDescending.TryGetValue(entry.ReadBoard, out bool prevDesc) && prevDesc != entry.Descending)
                {
                    reason = "conflicting_sort_direction";
                    return false;
                }
                readToDescending[entry.ReadBoard] = entry.Descending;

                var spec = new LogicalBoardSpec(entry.SubmitBoard, entry.ReadBoard, entry.Descending, entry.Writable, entry.ReadonlyArchive);
                if (logicalToSpec.TryGetValue(entry.LogicalBoard, out var prevSpec) && !prevSpec.Equals(spec))
                {
                    reason = "ambiguous_logical_board";
                    return false;
                }
                logicalToSpec[entry.LogicalBoard] = spec;
            }

            reason = null;
            return true;
        }

        public static bool IsValidFrozenRoute(
            string expectedEndpoint,
            string routeEndpoint,
            string channel,
            string submitBoard,
            string targetReadBoard,
            string catalogRevision,
            LeaderboardCatalogIsolationPolicy isolation)
        {
            if (isolation == null || !isolation.AllowsChannel(channel))
                return false;
            string normExpected = NormalizeHttpsEndpoint(expectedEndpoint);
            string normRoute = NormalizeHttpsEndpoint(routeEndpoint);
            if (string.IsNullOrEmpty(normExpected) || !string.Equals(normExpected, normRoute, StringComparison.Ordinal))
                return false;
            if (!isolation.MatchesEndpoint(normRoute, channel))
                return false;
            if (string.IsNullOrEmpty(catalogRevision) || !IsPrintableAscii(catalogRevision, 64))
                return false;
            return isolation.IsValidSubmitBoardForChannel(submitBoard, channel) &&
                   isolation.IsValidActiveReadBoardForChannel(targetReadBoard, channel);
        }

        internal static bool IsPrintableAscii(string value, int maxBytes)
        {
            if (value == null || value.Length > maxBytes) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (ch < 32 || ch > 126) return false;
            }
            return true;
        }

        private readonly struct LogicalBoardSpec : IEquatable<LogicalBoardSpec>
        {
            private readonly string submitBoard;
            private readonly string readBoard;
            private readonly bool descending;
            private readonly bool writable;
            private readonly bool readonlyArchive;

            public LogicalBoardSpec(string submitBoard, string readBoard, bool descending, bool writable, bool readonlyArchive)
            {
                this.submitBoard = submitBoard;
                this.readBoard = readBoard;
                this.descending = descending;
                this.writable = writable;
                this.readonlyArchive = readonlyArchive;
            }

            public bool Equals(LogicalBoardSpec other) =>
                string.Equals(submitBoard, other.submitBoard, StringComparison.Ordinal) &&
                string.Equals(readBoard, other.readBoard, StringComparison.Ordinal) &&
                descending == other.descending &&
                writable == other.writable &&
                readonlyArchive == other.readonlyArchive;

            public override bool Equals(object obj) => obj is LogicalBoardSpec other && Equals(other);

            public override int GetHashCode() =>
                HashCode.Combine(submitBoard, readBoard, descending, writable, readonlyArchive);
        }
    }
}
