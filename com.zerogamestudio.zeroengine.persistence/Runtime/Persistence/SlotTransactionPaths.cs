using System;
using System.IO;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence
{
    public static class SlotTransactionPaths
    {
        public const int CurrentJournalSchemaVersion = 1;
        public const int CurrentMarkerSchemaVersion = 1;
        public const string MissingDigest = "<missing>";
        public const string RecoveryDirectoryName = "SaveRecovery";
        public const string TransactionArtifactInfix = ".txn.";
        public const string JournalSuffix = ".txn.journal.json";
        public const string CandidateSuffix = ".candidate";
        public const string RollbackSuffix = ".rollback";
        public const string FailedPublishSuffix = ".failed-live";
        public const string JournalTempInfix = ".tmp.";
        public const string RollbackStagingInfix = ".rollback.staging.";
        public const string PosixRollbackSlot0Token = "slot0";
        public const string PosixRollbackSlot1Token = "slot1";
        public const string PosixRetiredCandidateSuffix = ".retired-candidate.tmp";

        private static readonly char[] InvalidSlotIdCharacters = { '/', '\\', ':', '\0' };

        public static StringComparer PathComparer => VerifiedFileIO.PathComparer;

        public static string ToFileAccessPath(string path) => VerifiedFileIO.ToFileAccessPath(path);

        public static bool IsSha256Hex(string value) => VerifiedFileIO.IsSha256Hex(value);

        public static string NormalizeSha256(string value) => VerifiedFileIO.NormalizeSha256(value);

        public static bool DigestEquals(string left, string right) => VerifiedFileIO.DigestEquals(left, right);

        public static bool IsMissingDigest(string value) =>
            StringComparer.Ordinal.Equals(value, MissingDigest);

        public static bool IsValidSlotId(string slotId)
        {
            return !string.IsNullOrWhiteSpace(slotId) &&
                   slotId.IndexOfAny(InvalidSlotIdCharacters) < 0 &&
                   slotId != "." &&
                   slotId != "..";
        }

        /// <summary>
        /// Validates that a persisted transaction identifier is non-empty, contains no whitespace
        /// or path separators, and requires no lossy filename sanitization.
        /// </summary>
        public static bool IsValidTransactionId(string transactionId)
        {
            if (string.IsNullOrWhiteSpace(transactionId) ||
                transactionId == "." ||
                transactionId == ".." ||
                transactionId.IndexOfAny(InvalidSlotIdCharacters) >= 0)
            {
                return false;
            }

            for (int i = 0; i < transactionId.Length; i++)
            {
                if (char.IsWhiteSpace(transactionId[i]))
                    return false;
            }

            return StringComparer.Ordinal.Equals(
                SanitizeToken(transactionId, nameof(transactionId)),
                transactionId);
        }

        public static string Journal(string livePath)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + JournalSuffix;
        }

        public static string Candidate(string livePath, string transactionId)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + TransactionArtifactInfix + SanitizeToken(transactionId, nameof(transactionId)) + CandidateSuffix;
        }

        public static string Rollback(string livePath, string transactionId)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + TransactionArtifactInfix + SanitizeToken(transactionId, nameof(transactionId)) + RollbackSuffix;
        }

        public static string PosixRollbackSlotToken(long sequence) =>
            (sequence & 1L) == 0 ? PosixRollbackSlot0Token : PosixRollbackSlot1Token;

        public static string PosixRetiredCandidate(string livePath)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + PosixRetiredCandidateSuffix;
        }

        public static bool IsBoundedPosixRollbackPath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            return path.EndsWith(TransactionArtifactInfix + PosixRollbackSlot0Token + RollbackSuffix, StringComparison.Ordinal) ||
                   path.EndsWith(TransactionArtifactInfix + PosixRollbackSlot1Token + RollbackSuffix, StringComparison.Ordinal);
        }

        public static bool IsRollbackStaging(string livePath, string path)
        {
            if (string.IsNullOrEmpty(livePath) || string.IsNullOrEmpty(path))
                return false;

            string name = Path.GetFileName(path);
            string prefix = Path.GetFileName(livePath) + TransactionArtifactInfix;
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            string tail = name.Substring(prefix.Length);
            string matchedSlot;
            if (tail.StartsWith(PosixRollbackSlot0Token + RollbackStagingInfix, StringComparison.Ordinal))
                matchedSlot = PosixRollbackSlot0Token;
            else if (tail.StartsWith(PosixRollbackSlot1Token + RollbackStagingInfix, StringComparison.Ordinal))
                matchedSlot = PosixRollbackSlot1Token;
            else
                return false;

            int guidOffset = matchedSlot.Length + RollbackStagingInfix.Length;
            return tail.Length == guidOffset + 32 &&
                   Guid.TryParseExact(tail.Substring(guidOffset), "N", out _);
        }

        public static string JournalTempPattern(string journalPath) =>
            Path.GetFileName(journalPath) + JournalTempInfix + "*";

        public static string RollbackStagingPattern(string livePath) =>
            Path.GetFileName(livePath) + TransactionArtifactInfix + "*" + RollbackStagingInfix + "*";

        public static string FailedPublish(string livePath, string transactionId)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + TransactionArtifactInfix + SanitizeToken(transactionId, nameof(transactionId)) + FailedPublishSuffix;
        }

        public static bool IsValidRollbackFileName(string livePath, string fileName)
        {
            if (string.IsNullOrEmpty(livePath) || string.IsNullOrEmpty(fileName))
                return false;
            if (!StringComparer.Ordinal.Equals(Path.GetFileName(fileName), fileName))
                return false;
            string prefix = Path.GetFileName(livePath) + TransactionArtifactInfix;
            if (!fileName.StartsWith(prefix, StringComparison.Ordinal) ||
                !fileName.EndsWith(RollbackSuffix, StringComparison.Ordinal))
            {
                return false;
            }
            int tokenLength = fileName.Length - prefix.Length - RollbackSuffix.Length;
            return tokenLength > 0 && fileName.IndexOfAny(InvalidSlotIdCharacters) < 0;
        }

        public static bool IsValidCandidateFileName(string livePath, string fileName) =>
            IsValidCandidateFileName(livePath, fileName, expectedTransactionId: null);

        public static bool IsValidCandidateFileName(string livePath, string fileName, string expectedTransactionId)
        {
            if (string.IsNullOrEmpty(livePath) || string.IsNullOrEmpty(fileName))
                return false;
            if (!StringComparer.Ordinal.Equals(Path.GetFileName(fileName), fileName))
                return false;
            if (expectedTransactionId != null)
            {
                if (!IsValidTransactionId(expectedTransactionId))
                    return false;
                string expected = Path.GetFileName(Candidate(livePath, expectedTransactionId));
                return StringComparer.Ordinal.Equals(fileName, expected);
            }
            string prefix = Path.GetFileName(livePath) + TransactionArtifactInfix;
            if (!fileName.StartsWith(prefix, StringComparison.Ordinal) ||
                !fileName.EndsWith(CandidateSuffix, StringComparison.Ordinal))
            {
                return false;
            }
            int tokenLength = fileName.Length - prefix.Length - CandidateSuffix.Length;
            return tokenLength > 0 && fileName.IndexOfAny(InvalidSlotIdCharacters) < 0;
        }

        public static string ResolveSibling(string livePath, string fileName)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));
            if (string.IsNullOrEmpty(fileName))
                return null;

            if (fileName == "." ||
                fileName == ".." ||
                fileName.IndexOfAny(InvalidSlotIdCharacters) >= 0 ||
                !StringComparer.Ordinal.Equals(Path.GetFileName(fileName), fileName))
            {
                throw new InvalidDataException("Transaction artifact file name must be a sibling file name.");
            }

            return Path.Combine(Path.GetDirectoryName(livePath) ?? string.Empty, fileName);
        }

        public static string SanitizeToken(string value, string paramName = "value")
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("Token value is required.", paramName);

            string sanitized = value;
            foreach (char invalid in Path.GetInvalidFileNameChars())
                sanitized = sanitized.Replace(invalid, '_');
            sanitized = sanitized.Replace('/', '_').Replace('\\', '_').Replace(':', '_');
            return sanitized;
        }
    }
}
