using System;
using System.IO;

namespace ZeroEngine.Persistence
{
    public static class SlotTransactionPaths
    {
        public const string MissingDigest = "<missing>";

        private static readonly char[] InvalidSlotIdCharacters = { '/', '\\', ':', '\0' };

        public static bool IsValidSlotId(string slotId)
        {
            return !string.IsNullOrWhiteSpace(slotId) &&
                   slotId.IndexOfAny(InvalidSlotIdCharacters) < 0 &&
                   slotId != "." &&
                   slotId != "..";
        }

        public static string Journal(string livePath)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + ".txn.journal.json";
        }

        public static string Candidate(string livePath, string transactionId)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + ".txn." + SanitizeToken(transactionId, nameof(transactionId)) + ".candidate";
        }

        public static string Rollback(string livePath, string transactionId)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + ".txn." + SanitizeToken(transactionId, nameof(transactionId)) + ".rollback";
        }

        public static string FailedPublish(string livePath, string transactionId)
        {
            if (string.IsNullOrEmpty(livePath))
                throw new ArgumentException("Live path is required.", nameof(livePath));

            return livePath + ".txn." + SanitizeToken(transactionId, nameof(transactionId)) + ".failed-live";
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
