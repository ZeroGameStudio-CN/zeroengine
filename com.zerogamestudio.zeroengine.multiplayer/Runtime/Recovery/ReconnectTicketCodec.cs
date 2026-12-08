using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Multiplayer.Recovery
{
    public sealed class ReconnectTicketClaims
    {
        public ReconnectTicketClaims(
            SessionId sessionId,
            uint stateEpoch,
            string playerId,
            int seatIndex,
            string nonce,
            long expiresAtUnixMilliseconds)
        {
            if (string.IsNullOrWhiteSpace(sessionId.Value))
                throw new ArgumentException("Session id is required.", nameof(sessionId));
            if (sessionId.Value.Length > 256)
                throw new ArgumentException("Session id is too long.", nameof(sessionId));
            if (stateEpoch == 0u)
                throw new ArgumentOutOfRangeException(nameof(stateEpoch));
            if (string.IsNullOrWhiteSpace(playerId))
                throw new ArgumentException("Player id is required.", nameof(playerId));
            if (playerId.Length > 256)
                throw new ArgumentException("Player id is too long.", nameof(playerId));
            if (seatIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(seatIndex));
            if (string.IsNullOrWhiteSpace(nonce) || nonce.Length > 128)
                throw new ArgumentException("Reconnect nonce is invalid.", nameof(nonce));
            if (expiresAtUnixMilliseconds <= 0L)
                throw new ArgumentOutOfRangeException(nameof(expiresAtUnixMilliseconds));

            SessionId = sessionId;
            StateEpoch = stateEpoch;
            PlayerId = playerId;
            SeatIndex = seatIndex;
            Nonce = nonce.Trim();
            ExpiresAtUnixMilliseconds = expiresAtUnixMilliseconds;
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public string PlayerId { get; }
        public int SeatIndex { get; }
        public string Nonce { get; }
        public long ExpiresAtUnixMilliseconds { get; }
    }

    public enum ReconnectTicketValidationError
    {
        None = 0,
        Malformed = 1,
        SignatureMismatch = 2,
        SessionMismatch = 3,
        EpochMismatch = 4,
        PlayerMismatch = 5,
        SeatMismatch = 6,
        Expired = 7
    }

    /// <summary>
    /// Platform-neutral, short-lived HMAC ticket. Platform adapters transport the token but
    /// leave logical player and seat ownership to the authenticated session.
    /// </summary>
    public static class ReconnectTicketCodec
    {
        private const int FormatVersion = 1;
        private const int MinimumSecretBytes = 16;
        private const int MaximumTokenLength = 2048;
        private const int MaximumIdentifierLength = 256;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        public static string Issue(ReconnectTicketClaims claims, byte[] secret)
        {
            if (claims == null)
                throw new ArgumentNullException(nameof(claims));
            ValidateSecret(secret);

            string payloadText = string.Join(
                "\n",
                FormatVersion.ToString(CultureInfo.InvariantCulture),
                EncodeText(claims.SessionId.Value),
                claims.StateEpoch.ToString(CultureInfo.InvariantCulture),
                EncodeText(claims.PlayerId),
                claims.SeatIndex.ToString(CultureInfo.InvariantCulture),
                EncodeText(claims.Nonce),
                claims.ExpiresAtUnixMilliseconds.ToString(CultureInfo.InvariantCulture));
            byte[] payload = Utf8.GetBytes(payloadText);
            byte[] signature = ComputeSignature(payload, secret);
            return EncodeBase64Url(payload) + "." + EncodeBase64Url(signature);
        }

        public static bool TryValidate(
            string token,
            byte[] secret,
            SessionId expectedSessionId,
            uint expectedStateEpoch,
            string expectedPlayerId,
            int expectedSeatIndex,
            long nowUnixMilliseconds,
            out ReconnectTicketClaims claims,
            out ReconnectTicketValidationError error,
            int maximumSeatIndex = int.MaxValue)
        {
            claims = null;
            if (secret == null || secret.Length < MinimumSecretBytes ||
                string.IsNullOrWhiteSpace(token) || token.Length > MaximumTokenLength ||
                string.IsNullOrWhiteSpace(expectedSessionId.Value) || expectedStateEpoch == 0u ||
                string.IsNullOrWhiteSpace(expectedPlayerId) || expectedSeatIndex < 0 || expectedSeatIndex > maximumSeatIndex ||
                nowUnixMilliseconds <= 0L)
            {
                error = ReconnectTicketValidationError.Malformed;
                return false;
            }

            int separator = token.IndexOf('.');
            if (separator <= 0 || separator != token.LastIndexOf('.') ||
                !TryDecodeBase64Url(token.Substring(0, separator), out byte[] payload) ||
                !TryDecodeBase64Url(token.Substring(separator + 1), out byte[] signature) ||
                signature.Length != 32)
            {
                error = ReconnectTicketValidationError.Malformed;
                return false;
            }

            byte[] expectedSignature = ComputeSignature(payload, secret);
            if (!CryptographicOperations.FixedTimeEquals(signature, expectedSignature))
            {
                error = ReconnectTicketValidationError.SignatureMismatch;
                return false;
            }
            if (!TryParseClaims(payload, maximumSeatIndex, out claims))
            {
                error = ReconnectTicketValidationError.Malformed;
                return false;
            }
            if (claims.SessionId != expectedSessionId)
            {
                claims = null;
                error = ReconnectTicketValidationError.SessionMismatch;
                return false;
            }
            if (claims.StateEpoch != expectedStateEpoch)
            {
                claims = null;
                error = ReconnectTicketValidationError.EpochMismatch;
                return false;
            }
            if (!string.Equals(claims.PlayerId, expectedPlayerId, StringComparison.Ordinal))
            {
                claims = null;
                error = ReconnectTicketValidationError.PlayerMismatch;
                return false;
            }
            if (claims.SeatIndex != expectedSeatIndex)
            {
                claims = null;
                error = ReconnectTicketValidationError.SeatMismatch;
                return false;
            }
            if (nowUnixMilliseconds >= claims.ExpiresAtUnixMilliseconds)
            {
                claims = null;
                error = ReconnectTicketValidationError.Expired;
                return false;
            }

            error = ReconnectTicketValidationError.None;
            return true;
        }

        private static bool TryParseClaims(byte[] payload, int maximumSeatIndex, out ReconnectTicketClaims claims)
        {
            claims = null;
            try
            {
                string[] parts = Utf8.GetString(payload).Split('\n');
                if (parts.Length != 7 ||
                    !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int version) ||
                    version != FormatVersion ||
                    !TryDecodeText(parts[1], MaximumIdentifierLength, out string sessionId) ||
                    !uint.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint epoch) ||
                    !TryDecodeText(parts[3], MaximumIdentifierLength, out string playerId) ||
                    !int.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out int seat) ||
                    seat > maximumSeatIndex ||
                    !TryDecodeText(parts[5], 128, out string nonce) ||
                    !long.TryParse(parts[6], NumberStyles.None, CultureInfo.InvariantCulture, out long expiresAt))
                {
                    return false;
                }

                claims = new ReconnectTicketClaims(
                    new SessionId(sessionId),
                    epoch,
                    playerId,
                    seat,
                    nonce,
                    expiresAt);
                return true;
            }
            catch (Exception exception) when (
                exception is ArgumentException || exception is DecoderFallbackException)
            {
                claims = null;
                return false;
            }
        }

        private static string EncodeText(string value)
        {
            return EncodeBase64Url(Utf8.GetBytes(value));
        }

        private static bool TryDecodeText(string encoded, int maximumLength, out string value)
        {
            value = string.Empty;
            if (!TryDecodeBase64Url(encoded, out byte[] bytes))
                return false;
            try
            {
                value = Utf8.GetString(bytes);
                return !string.IsNullOrWhiteSpace(value) && value.Length <= maximumLength;
            }
            catch (DecoderFallbackException)
            {
                value = string.Empty;
                return false;
            }
        }

        private static byte[] ComputeSignature(byte[] payload, byte[] secret)
        {
            using var hmac = new HMACSHA256(secret);
            return hmac.ComputeHash(payload);
        }

        private static void ValidateSecret(byte[] secret)
        {
            if (secret == null || secret.Length < MinimumSecretBytes)
                throw new ArgumentException("Reconnect secret must contain at least 16 bytes.", nameof(secret));
        }

        private static string EncodeBase64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static bool TryDecodeBase64Url(string value, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(value) || value.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0)
                return false;

            string padded = value.Replace('-', '+').Replace('_', '/');
            switch (padded.Length % 4)
            {
                case 0:
                    break;
                case 2:
                    padded += "==";
                    break;
                case 3:
                    padded += "=";
                    break;
                default:
                    return false;
            }

            try
            {
                bytes = Convert.FromBase64String(padded);
                return true;
            }
            catch (FormatException)
            {
                bytes = null;
                return false;
            }
        }
    }
}
