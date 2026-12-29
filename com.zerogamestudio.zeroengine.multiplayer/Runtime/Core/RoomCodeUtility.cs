using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    public enum RoomCodeLookupStatus : byte
    {
        Found = 0,
        NotFound = 1,
        Ambiguous = 2,
        RoomFull = 3,
        RoomClosed = 4,
        Incompatible = 5,
        PrivateAccessDenied = 6,
        Unavailable = 7
    }

    public readonly struct RoomCodeLookupResult
    {
        private readonly IReadOnlyList<RoomListing> _matches;

        public RoomCodeLookupResult(
            RoomCodeLookupStatus status,
            string normalizedCode,
            RoomListing? listing,
            IReadOnlyList<RoomListing> matches = null,
            string connectionAddress = "")
        {
            Status = status;
            NormalizedCode = normalizedCode ?? string.Empty;
            Listing = listing;
            _matches = matches ?? (listing.HasValue ? new[] { listing.Value } : Array.Empty<RoomListing>());
            ConnectionAddress = connectionAddress ?? string.Empty;
        }

        public RoomCodeLookupStatus Status { get; }
        public string NormalizedCode { get; }
        public RoomListing? Listing { get; }
        public IReadOnlyList<RoomListing> Matches => _matches ?? Array.Empty<RoomListing>();
        public string ConnectionAddress { get; }
        public bool IsFound => Status == RoomCodeLookupStatus.Found && Listing.HasValue;

        public static RoomCodeLookupResult Found(string normalizedCode, RoomListing listing, string connectionAddress = "")
        {
            return new RoomCodeLookupResult(RoomCodeLookupStatus.Found, normalizedCode, listing, new[] { listing }, connectionAddress);
        }

        public static RoomCodeLookupResult NotFound(string normalizedCode)
        {
            return new RoomCodeLookupResult(RoomCodeLookupStatus.NotFound, normalizedCode, null);
        }

        public static RoomCodeLookupResult Ambiguous(string normalizedCode, IReadOnlyList<RoomListing> matches)
        {
            return new RoomCodeLookupResult(RoomCodeLookupStatus.Ambiguous, normalizedCode, null, matches);
        }

        public static RoomCodeLookupResult FailureStatus(RoomCodeLookupStatus status, string normalizedCode, RoomListing? listing = null)
        {
            return new RoomCodeLookupResult(status, normalizedCode, listing);
        }
    }

    public interface IRoomCodeDirectory
    {
        Task<OperationResult<RoomCodeLookupResult>> FindRoomByCodeAsync(
            string roomCode,
            CompatibilityDescriptor compatibility,
            string protocolVersion,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Cryptographically generated, locale-independent 6–8 character room code utility.
    /// Excludes visually ambiguous characters (0/O/1/I) and strictly normalizes ASCII only.
    /// </summary>
    public static class RoomCodeUtility
    {
        public const int MinimumLength = 6;
        public const int DefaultLength = 6;
        public const int MaximumLength = 8;

        // Exactly 32 unambiguous ASCII characters (power of 2 -> unbiased byte & 31 mapping).
        public const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

        private static readonly bool[] AllowedAscii = BuildAllowedTable();

        public static string Generate(int length = DefaultLength)
        {
            if (length < MinimumLength || length > MaximumLength)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(length),
                    $"Room code length must be between {MinimumLength} and {MaximumLength}.");
            }

            byte[] randomBytes = new byte[length];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(randomBytes);
            }

            char[] chars = new char[length];
            for (int i = 0; i < length; i++)
            {
                chars[i] = Alphabet[randomBytes[i] & 31];
            }

            return new string(chars);
        }

        public static bool IsValid(string input)
        {
            return TryNormalize(input, out _);
        }

        public static bool TryNormalize(string input, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrEmpty(input))
            {
                return false;
            }

            char[] buffer = new char[MaximumLength];
            int count = 0;
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '-' || c == '_')
                {
                    continue;
                }

                // Reject any non-ASCII character (including Turkish dotted/dotless I or full-width digits).
                if (c > 127)
                {
                    return false;
                }

                if (c >= 'a' && c <= 'z')
                {
                    c = (char)(c - 'a' + 'A');
                }

                if (!AllowedAscii[c])
                {
                    return false;
                }

                if (count >= MaximumLength)
                {
                    return false;
                }

                buffer[count++] = c;
            }

            if (count < MinimumLength)
            {
                return false;
            }

            normalized = new string(buffer, 0, count);
            return true;
        }

        public static string FormatForDisplay(string input)
        {
            if (!TryNormalize(input, out string normalized))
            {
                return string.Empty;
            }

            int split = normalized.Length / 2;
            return normalized.Substring(0, split) + "-" + normalized.Substring(split);
        }

        private static bool[] BuildAllowedTable()
        {
            bool[] table = new bool[128];
            for (int i = 0; i < Alphabet.Length; i++)
            {
                table[Alphabet[i]] = true;
            }

            return table;
        }
    }
}
