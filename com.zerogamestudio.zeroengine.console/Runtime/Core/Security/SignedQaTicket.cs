using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Console.Security
{
    [Flags]
    public enum QaTicketScopeFlags
    {
        None = 0,
        ConsoleReadonly = 1 << 0,
        ConsoleGameplay = 1 << 1,
        RunnerAutomation = 1 << 2
    }

    public static class ConsoleAccessScopes
    {
        public const string Readonly = "console.readonly";
        public const string Gameplay = "console.gameplay";
        public const string RunnerAutomation = "runner.automation";

        public static bool TryParseBuiltIn(string raw, out QaTicketScopeFlags flag)
        {
            if (string.Equals(raw, Readonly, StringComparison.Ordinal))
            {
                flag = QaTicketScopeFlags.ConsoleReadonly;
                return true;
            }
            if (string.Equals(raw, Gameplay, StringComparison.Ordinal))
            {
                flag = QaTicketScopeFlags.ConsoleGameplay;
                return true;
            }
            if (string.Equals(raw, RunnerAutomation, StringComparison.Ordinal))
            {
                flag = QaTicketScopeFlags.RunnerAutomation;
                return true;
            }
            flag = QaTicketScopeFlags.None;
            return false;
        }

        public static bool RequiresGameplayTaint(QaTicketScopeFlags scopes) =>
            (scopes & QaTicketScopeFlags.ConsoleGameplay) != 0;

        public static bool RequiresAutomationTaint(QaTicketScopeFlags scopes) =>
            (scopes & QaTicketScopeFlags.RunnerAutomation) != 0;

        public static bool RequiresAnyTaint(QaTicketScopeFlags scopes) =>
            (scopes & (QaTicketScopeFlags.ConsoleGameplay | QaTicketScopeFlags.RunnerAutomation)) != 0;
    }

    public enum QaTicketVerificationStatus
    {
        Valid = 0,
        Empty,
        TooLong,
        MalformedFormat,
        InvalidEncoding,
        InvalidPayload,
        UnsupportedVersion,
        AppMismatch,
        InvalidScopes,
        InvalidLifetime,
        KeyringEmpty,
        UnknownKeyId,
        InvalidSignature,
        NotYetValid,
        Expired,
        DeviceMismatch,
        SteamIdMismatch
    }

    public readonly struct QaTicketBindingContext
    {
        public IReadOnlyCollection<string> DeviceIds { get; }
        public string SteamId { get; }

        public QaTicketBindingContext(IReadOnlyCollection<string> deviceIds, string steamId)
        {
            DeviceIds = deviceIds;
            SteamId = steamId ?? string.Empty;
        }

        public static QaTicketBindingContext Empty => default;
    }

    public sealed class QaTicketKeyring
    {
        private readonly Dictionary<string, byte[]> keys;

        public static QaTicketKeyring Empty { get; } = new QaTicketKeyring(Array.Empty<KeyValuePair<string, byte[]>>());

        public int Count => keys.Count;

        private QaTicketKeyring(IEnumerable<KeyValuePair<string, byte[]>> entries)
        {
            keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (entries == null) return;
            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Key) || entry.Value == null || entry.Value.Length != Ed25519Verifier.PublicKeyLength)
                    continue;
                var copy = new byte[Ed25519Verifier.PublicKeyLength];
                Buffer.BlockCopy(entry.Value, 0, copy, 0, copy.Length);
                keys[entry.Key.Trim()] = copy;
            }
        }

        public static QaTicketKeyring FromHex(IEnumerable<KeyValuePair<string, string>> hexEntries)
        {
            var parsed = new List<KeyValuePair<string, byte[]>>();
            if (hexEntries != null)
            {
                foreach (var entry in hexEntries)
                {
                    if (string.IsNullOrWhiteSpace(entry.Key) || string.IsNullOrWhiteSpace(entry.Value))
                        continue;
                    if (TryParseHex(entry.Value.Trim(), out byte[] bytes) && bytes.Length == Ed25519Verifier.PublicKeyLength)
                        parsed.Add(new KeyValuePair<string, byte[]>(entry.Key.Trim(), bytes));
                }
            }
            return parsed.Count == 0 ? Empty : new QaTicketKeyring(parsed);
        }

        public static QaTicketKeyring Single(string keyId, string publicKeyHex) =>
            FromHex(new[] { new KeyValuePair<string, string>(keyId, publicKeyHex) });

        public static QaTicketKeyring Pair(string activeKeyId, string activePublicKeyHex, string nextKeyId, string nextPublicKeyHex) =>
            FromHex(new[]
            {
                new KeyValuePair<string, string>(activeKeyId, activePublicKeyHex),
                new KeyValuePair<string, string>(nextKeyId, nextPublicKeyHex)
            });

        public bool TryGetKey(string keyId, out byte[] publicKey)
        {
            publicKey = null;
            if (string.IsNullOrWhiteSpace(keyId) || !keys.TryGetValue(keyId, out byte[] stored))
                return false;
            publicKey = stored;
            return true;
        }

        public static bool TryParseHex(string hex, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(hex) || (hex.Length & 1) != 0)
                return false;
            byte[] result = new byte[hex.Length / 2];
            for (int i = 0; i < result.Length; i++)
            {
                int hi = HexNibble(hex[2 * i]);
                int lo = HexNibble(hex[2 * i + 1]);
                if (hi < 0 || lo < 0)
                    return false;
                result[i] = (byte)((hi << 4) | lo);
            }
            bytes = result;
            return true;
        }

        private static int HexNibble(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }
    }

    /// <summary>
    /// Explicit opt-in studio public key presets. ZeroEngine itself defaults to QaTicketKeyring.Empty
    /// so installing the package never implicitly trusts any key without host opt-in.
    /// </summary>
    public static class StudioQaKeyrings
    {
        public const string ZeroGameStudioActiveKeyId = "pob-qa-2026q4";
        public const string ZeroGameStudioActivePublicKeyHex = "c20e899aacdbfb37f20b1ea56a483a719c360fc2569fc45dfb024b721b3d8f27";
        public const string ZeroGameStudioNextKeyId = "pob-qa-next";
        public const string ZeroGameStudioNextPublicKeyHex = "";

        public static QaTicketKeyring ZeroGameStudioV1 { get; } = QaTicketKeyring.Pair(
            ZeroGameStudioActiveKeyId,
            ZeroGameStudioActivePublicKeyHex,
            ZeroGameStudioNextKeyId,
            ZeroGameStudioNextPublicKeyHex);
    }

    public sealed class QaTicketValidationOptions
    {
        public const string CanonicalPrefix = "ZGSQA1";
        public const string WildcardApp = "*";

        public string ExpectedApp { get; }
        public QaTicketKeyring Keyring { get; }
        public IReadOnlyList<string> AcceptedPrefixes { get; }
        public IReadOnlyCollection<string> AllowedCustomScopes { get; }

        public QaTicketValidationOptions(
            string expectedApp,
            QaTicketKeyring keyring = null,
            IEnumerable<string> acceptedPrefixes = null,
            IEnumerable<string> allowedCustomScopes = null)
        {
            ExpectedApp = (expectedApp ?? string.Empty).Trim();
            Keyring = keyring ?? QaTicketKeyring.Empty;

            var prefixList = new List<string>(2);
            if (acceptedPrefixes != null)
            {
                foreach (string p in acceptedPrefixes)
                {
                    string clean = (p ?? string.Empty).Trim();
                    if (clean.Length > 0 && !prefixList.Contains(clean))
                        prefixList.Add(clean);
                }
            }
            if (prefixList.Count == 0)
                prefixList.Add(CanonicalPrefix);
            AcceptedPrefixes = new ReadOnlyCollection<string>(prefixList);

            var customSet = new HashSet<string>(StringComparer.Ordinal);
            if (allowedCustomScopes != null)
            {
                foreach (string s in allowedCustomScopes)
                {
                    string clean = (s ?? string.Empty).Trim();
                    if (clean.Length > 0)
                        customSet.Add(clean);
                }
            }
            AllowedCustomScopes = customSet;
        }
    }

    public sealed class SignedQaTicket
    {
        public int Version { get; }
        public string Prefix { get; }
        public string KeyId { get; }
        public string App { get; }
        public string TicketId { get; }
        public long IssuedAtUnixSeconds { get; }
        public long ExpiresAtUnixSeconds { get; }
        public QaTicketScopeFlags Scopes { get; }
        public IReadOnlyCollection<string> CustomScopes { get; }
        public bool IsolateSave { get; }
        public string DeviceId { get; }
        public string SteamId { get; }

        public bool IsPermanent => ExpiresAtUnixSeconds == 0L;
        public bool IsIdentityBound => !string.IsNullOrEmpty(DeviceId) || !string.IsNullOrEmpty(SteamId);
        public bool RequiresGameplayTaint => ConsoleAccessScopes.RequiresGameplayTaint(Scopes);
        public bool RequiresAutomationTaint => ConsoleAccessScopes.RequiresAutomationTaint(Scopes);
        public bool RequiresAnyTaint => ConsoleAccessScopes.RequiresAnyTaint(Scopes);

        public SignedQaTicket(
            int version,
            string prefix,
            string keyId,
            string app,
            string ticketId,
            long issuedAtUnixSeconds,
            long expiresAtUnixSeconds,
            QaTicketScopeFlags scopes,
            bool isolateSave,
            string deviceId = "",
            string steamId = "",
            IEnumerable<string> customScopes = null)
        {
            Version = version;
            Prefix = prefix ?? QaTicketValidationOptions.CanonicalPrefix;
            KeyId = keyId ?? string.Empty;
            App = app ?? string.Empty;
            TicketId = ticketId ?? string.Empty;
            IssuedAtUnixSeconds = issuedAtUnixSeconds;
            ExpiresAtUnixSeconds = expiresAtUnixSeconds;
            Scopes = scopes;
            IsolateSave = isolateSave;
            DeviceId = deviceId ?? string.Empty;
            SteamId = steamId ?? string.Empty;
            var custom = new HashSet<string>(StringComparer.Ordinal);
            if (customScopes != null)
            {
                foreach (string s in customScopes)
                    if (!string.IsNullOrWhiteSpace(s))
                        custom.Add(s.Trim());
            }
            CustomScopes = custom;
        }

        public bool HasScope(QaTicketScopeFlags scope) =>
            scope != QaTicketScopeFlags.None && (Scopes & scope) == scope;

        public bool HasCustomScope(string scope)
        {
            if (string.IsNullOrWhiteSpace(scope) || CustomScopes.Count == 0)
                return false;
            foreach (string s in CustomScopes)
                if (string.Equals(s, scope, StringComparison.Ordinal))
                    return true;
            return false;
        }

        public bool IsExpiredAt(long utcNowUnixSeconds) =>
            !IsPermanent && utcNowUnixSeconds > ExpiresAtUnixSeconds;
    }

    public readonly struct QaTicketVerificationResult
    {
        public QaTicketVerificationStatus Status { get; }
        public SignedQaTicket Ticket { get; }
        public string Error { get; }
        public bool IsValid => Status == QaTicketVerificationStatus.Valid && Ticket != null;

        private QaTicketVerificationResult(QaTicketVerificationStatus status, SignedQaTicket ticket, string error)
        {
            Status = status;
            Ticket = ticket;
            Error = error ?? string.Empty;
        }

        public static QaTicketVerificationResult Success(SignedQaTicket ticket) =>
            new QaTicketVerificationResult(QaTicketVerificationStatus.Valid, ticket, string.Empty);

        public static QaTicketVerificationResult Fail(QaTicketVerificationStatus status, string error) =>
            new QaTicketVerificationResult(status, null, error);
    }

    public interface IQaTicketVerifier
    {
        QaTicketVerificationResult Verify(
            string token,
            long utcNowUnixSeconds,
            QaTicketValidationOptions options,
            QaTicketBindingContext bindingContext = default);
    }

    public sealed class SignedQaTicketVerifier : IQaTicketVerifier
    {
        public const int SupportedVersion = 1;
        public const int MaxTokenBytes = 2048;
        public const long MaxUnboundLifetimeSeconds = 30L * 24 * 60 * 60;
        public const long ClockSkewAllowanceSeconds = 300L;
        public const long MaxPastRollbackAllowanceSeconds = 30L * 24 * 60 * 60;

        public static SignedQaTicketVerifier Default { get; } = new SignedQaTicketVerifier();

        public static string ComputeDeviceFingerprint(string prefix, string rawId)
        {
            if (string.IsNullOrWhiteSpace(prefix) || string.IsNullOrWhiteSpace(rawId))
                return string.Empty;
            string cleanPrefix = prefix.Trim().ToLowerInvariant();
            string cleanRaw = rawId.Trim().ToLowerInvariant();
            byte[] input = Encoding.UTF8.GetBytes("zgs-qa-device-v1:" + cleanPrefix + ":" + cleanRaw);
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(input);
                var sb = new StringBuilder(cleanPrefix.Length + 1 + 32);
                sb.Append(cleanPrefix);
                sb.Append(':');
                const string Hex = "0123456789abcdef";
                for (int i = 0; i < 16; i++)
                {
                    sb.Append(Hex[hash[i] >> 4]);
                    sb.Append(Hex[hash[i] & 0x0F]);
                }
                return sb.ToString();
            }
        }

        public static string ComputeSafeDirectorySlug(string app, string ticketId)
        {
            string seed = (app ?? string.Empty).Trim().ToLowerInvariant() + ":" + (ticketId ?? string.Empty).Trim();
            byte[] hash;
            using (var sha = SHA256.Create())
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes("zgs-qa-save-v1:" + seed));
            var sb = new StringBuilder(20);
            sb.Append("qa_");
            const string Hex = "0123456789abcdef";
            for (int i = 0; i < 8; i++)
            {
                sb.Append(Hex[hash[i] >> 4]);
                sb.Append(Hex[hash[i] & 0x0F]);
            }
            return sb.ToString();
        }

        public QaTicketVerificationResult Verify(
            string token,
            long utcNowUnixSeconds,
            QaTicketValidationOptions options,
            QaTicketBindingContext bindingContext = default) =>
            VerifyToken(token, utcNowUnixSeconds, options, bindingContext);

        public static QaTicketVerificationResult VerifyToken(
            string token,
            long utcNowUnixSeconds,
            QaTicketValidationOptions options,
            QaTicketBindingContext bindingContext = default)
        {
            if (options == null || options.Keyring == null || options.Keyring.Count == 0)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.KeyringEmpty, "QA ticket keyring is empty.");

            if (string.IsNullOrWhiteSpace(options.ExpectedApp))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.AppMismatch, "Expected app identifier is not configured.");

            if (string.IsNullOrWhiteSpace(token))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.Empty, "QA ticket is empty.");

            string trimmed = token.Trim();
            if (Encoding.UTF8.GetByteCount(trimmed) > MaxTokenBytes)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.TooLong, "QA ticket exceeds 2048-byte maximum.");

            int firstDot = trimmed.IndexOf('.');
            if (firstDot <= 0)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.MalformedFormat, "QA ticket must have 3 dot-separated segments.");
            int secondDot = trimmed.IndexOf('.', firstDot + 1);
            if (secondDot <= firstDot + 1 || secondDot >= trimmed.Length - 1 || trimmed.IndexOf('.', secondDot + 1) >= 0)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.MalformedFormat, "QA ticket must have exactly 3 dot-separated segments.");

            string prefix = trimmed.Substring(0, firstDot);
            if (!IsAcceptedPrefix(prefix, options.AcceptedPrefixes))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.MalformedFormat, "Unsupported QA ticket prefix.");

            string payloadB64 = trimmed.Substring(firstDot + 1, secondDot - firstDot - 1);
            string sigB64 = trimmed.Substring(secondDot + 1);

            if (!TryDecodeBase64Url(payloadB64, out byte[] payloadBytes) ||
                !TryDecodeBase64Url(sigB64, out byte[] signatureBytes) ||
                signatureBytes.Length != Ed25519Verifier.SignatureLength)
            {
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidEncoding, "QA ticket Base64Url encoding or signature length is invalid.");
            }

            string payloadJson;
            try
            {
                payloadJson = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(payloadBytes);
            }
            catch (DecoderFallbackException)
            {
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidEncoding, "QA ticket payload is not valid UTF-8.");
            }

            if (!TryParsePayload(payloadJson, out var parsed, out string parseError))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidPayload, parseError);

            if (string.IsNullOrWhiteSpace(parsed.KeyId))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.UnknownKeyId, "QA ticket key id is missing.");

            if (!options.Keyring.TryGetKey(parsed.KeyId, out byte[] publicKey))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.UnknownKeyId, "QA ticket key id is not recognized.");

            // Verify Ed25519 signature BEFORE semantic claim checks.
            byte[] signingInput = Encoding.ASCII.GetBytes(trimmed.Substring(0, secondDot));
            if (!Ed25519Verifier.Verify(publicKey, signingInput, signatureBytes))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidSignature, "QA ticket signature is invalid.");

            if (parsed.Version != SupportedVersion)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.UnsupportedVersion, "Unsupported QA ticket version.");

            bool hasDeviceBinding = !string.IsNullOrEmpty(parsed.DeviceId);
            bool hasSteamBinding = !string.IsNullOrEmpty(parsed.SteamId);
            bool isIdentityBound = hasDeviceBinding || hasSteamBinding;

            if (hasDeviceBinding && (string.IsNullOrWhiteSpace(parsed.DeviceId) || parsed.DeviceId.Length > 128))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidPayload, "QA ticket device id is invalid.");

            if (hasSteamBinding && !IsValidSteamId64(parsed.SteamId))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidPayload, "QA ticket steam_id is invalid.");

            bool appMatches = string.Equals(parsed.App, options.ExpectedApp, StringComparison.Ordinal) ||
                              (isIdentityBound && string.Equals(parsed.App, QaTicketValidationOptions.WildcardApp, StringComparison.Ordinal));
            if (!appMatches)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.AppMismatch, "QA ticket app does not match.");

            if (string.IsNullOrWhiteSpace(parsed.TicketId) || parsed.TicketId.Length > 128)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidPayload, "QA ticket id is missing or too long.");

            if (parsed.RawScopes == null || parsed.RawScopes.Count == 0)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidScopes, "QA ticket declares no valid scopes.");

            QaTicketScopeFlags scopes = QaTicketScopeFlags.None;
            List<string> customScopes = null;
            for (int i = 0; i < parsed.RawScopes.Count; i++)
            {
                string rawScope = parsed.RawScopes[i];
                if (ConsoleAccessScopes.TryParseBuiltIn(rawScope, out var flag))
                {
                    scopes |= flag;
                }
                else if (IsAllowedCustomScope(rawScope, options.AllowedCustomScopes))
                {
                    customScopes ??= new List<string>(2);
                    customScopes.Add(rawScope);
                }
                else
                {
                    return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidScopes, "Unknown QA ticket scope: " + rawScope);
                }
            }
            if (scopes == QaTicketScopeFlags.None && (customScopes == null || customScopes.Count == 0))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidScopes, "QA ticket declares no valid scopes.");

            if (parsed.IssuedAt <= 0)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidLifetime, "QA ticket issued-at timestamp is invalid.");

            if (utcNowUnixSeconds < parsed.IssuedAt - ClockSkewAllowanceSeconds)
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.NotYetValid, "QA ticket is not yet valid.");

            if (parsed.ExpiresAt == 0L)
            {
                if (!isIdentityBound)
                    return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidLifetime, "Permanent QA tickets must be bound to a device or Steam ID.");
            }
            else
            {
                if (parsed.ExpiresAt <= parsed.IssuedAt)
                    return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidLifetime, "QA ticket lifetime is invalid.");

                long lifetime = parsed.ExpiresAt - parsed.IssuedAt;
                if (!isIdentityBound && lifetime > MaxUnboundLifetimeSeconds)
                    return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidLifetime, "Unbound QA ticket lifetime exceeds 30-day maximum.");

                if (utcNowUnixSeconds > parsed.ExpiresAt)
                    return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.Expired, "QA ticket has expired.");

                if (!isIdentityBound && parsed.ExpiresAt - utcNowUnixSeconds > MaxUnboundLifetimeSeconds + MaxPastRollbackAllowanceSeconds)
                    return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.InvalidLifetime, "QA ticket expiration window is out of bounds.");
            }

            if (hasDeviceBinding && !MatchesDeviceId(bindingContext.DeviceIds, parsed.DeviceId))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.DeviceMismatch, "QA ticket is bound to a different device.");

            if (hasSteamBinding && !string.Equals(bindingContext.SteamId, parsed.SteamId, StringComparison.Ordinal))
                return QaTicketVerificationResult.Fail(QaTicketVerificationStatus.SteamIdMismatch, "QA ticket is bound to a different Steam account.");

            var ticket = new SignedQaTicket(
                parsed.Version,
                prefix,
                parsed.KeyId,
                parsed.App,
                parsed.TicketId,
                parsed.IssuedAt,
                parsed.ExpiresAt,
                scopes,
                parsed.IsolateSave,
                parsed.DeviceId,
                parsed.SteamId,
                customScopes);

            return QaTicketVerificationResult.Success(ticket);
        }

        private static bool IsAcceptedPrefix(string prefix, IReadOnlyList<string> accepted)
        {
            if (accepted == null) return false;
            for (int i = 0; i < accepted.Count; i++)
                if (string.Equals(prefix, accepted[i], StringComparison.Ordinal))
                    return true;
            return false;
        }

        private static bool IsAllowedCustomScope(string scope, IReadOnlyCollection<string> allowed)
        {
            if (string.IsNullOrWhiteSpace(scope) || allowed == null || allowed.Count == 0)
                return false;
            foreach (string s in allowed)
                if (string.Equals(s, scope, StringComparison.Ordinal))
                    return true;
            return false;
        }

        private static bool IsValidSteamId64(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 1 || value.Length > 24)
                return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c < '0' || c > '9')
                    return false;
            }
            return true;
        }

        private static bool MatchesDeviceId(IReadOnlyCollection<string> localDeviceIds, string expectedDeviceId)
        {
            if (localDeviceIds == null || localDeviceIds.Count == 0 || string.IsNullOrEmpty(expectedDeviceId))
                return false;
            foreach (string candidate in localDeviceIds)
            {
                if (string.Equals(candidate, expectedDeviceId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool TryDecodeBase64Url(string input, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(input))
                return false;

            int mod = input.Length & 3;
            if (mod == 1)
                return false;

            var sb = new StringBuilder(input.Length + 2);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                    sb.Append(c);
                else if (c == '-')
                    sb.Append('+');
                else if (c == '_')
                    sb.Append('/');
                else
                    return false;
            }
            if (mod == 2) sb.Append("==");
            else if (mod == 3) sb.Append('=');

            try
            {
                bytes = Convert.FromBase64String(sb.ToString());
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private struct ParsedPayload
        {
            public int Version;
            public string KeyId;
            public string App;
            public string TicketId;
            public long IssuedAt;
            public long ExpiresAt;
            public List<string> RawScopes;
            public bool IsolateSave;
            public string DeviceId;
            public string SteamId;
        }

        // Strict reflection-free JSON parser for the fixed flat QA ticket schema.
        private static bool TryParsePayload(string json, out ParsedPayload payload, out string error)
        {
            payload = new ParsedPayload { IsolateSave = true };
            error = string.Empty;
            int pos = 0;
            SkipWhitespace(json, ref pos);
            if (!ConsumeChar(json, ref pos, '{'))
            {
                error = "Payload must be a JSON object.";
                return false;
            }

            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            bool hasV = false, hasKid = false, hasApp = false, hasId = false, hasIat = false, hasExp = false, hasScopes = false;

            SkipWhitespace(json, ref pos);
            if (pos < json.Length && json[pos] == '}')
            {
                error = "Payload object is empty.";
                return false;
            }

            while (true)
            {
                SkipWhitespace(json, ref pos);
                if (!TryReadJsonString(json, ref pos, out string key))
                {
                    error = "Expected JSON property name.";
                    return false;
                }
                if (!seenKeys.Add(key))
                {
                    error = "Duplicate JSON property: " + key;
                    return false;
                }

                SkipWhitespace(json, ref pos);
                if (!ConsumeChar(json, ref pos, ':'))
                {
                    error = "Expected ':' after property name.";
                    return false;
                }
                SkipWhitespace(json, ref pos);

                switch (key)
                {
                    case "v":
                        if (!TryReadJsonInt64(json, ref pos, out long vLong) || vLong < int.MinValue || vLong > int.MaxValue)
                        {
                            error = "Invalid integer for 'v'.";
                            return false;
                        }
                        payload.Version = (int)vLong;
                        hasV = true;
                        break;
                    case "kid":
                        if (!TryReadJsonString(json, ref pos, out payload.KeyId))
                        {
                            error = "Invalid string for 'kid'.";
                            return false;
                        }
                        hasKid = true;
                        break;
                    case "app":
                        if (!TryReadJsonString(json, ref pos, out payload.App))
                        {
                            error = "Invalid string for 'app'.";
                            return false;
                        }
                        hasApp = true;
                        break;
                    case "id":
                        if (!TryReadJsonString(json, ref pos, out payload.TicketId))
                        {
                            error = "Invalid string for 'id'.";
                            return false;
                        }
                        hasId = true;
                        break;
                    case "iat":
                        if (!TryReadJsonInt64(json, ref pos, out payload.IssuedAt))
                        {
                            error = "Invalid integer for 'iat'.";
                            return false;
                        }
                        hasIat = true;
                        break;
                    case "exp":
                        if (!TryReadJsonInt64(json, ref pos, out payload.ExpiresAt))
                        {
                            error = "Invalid integer for 'exp'.";
                            return false;
                        }
                        hasExp = true;
                        break;
                    case "scopes":
                        if (!TryReadScopesArray(json, ref pos, out payload.RawScopes, out error))
                            return false;
                        hasScopes = true;
                        break;
                    case "isolate_save":
                        if (!TryReadJsonBool(json, ref pos, out payload.IsolateSave))
                        {
                            error = "Invalid boolean for 'isolate_save'.";
                            return false;
                        }
                        break;
                    case "device":
                        if (!TryReadJsonString(json, ref pos, out payload.DeviceId))
                        {
                            error = "Invalid string for 'device'.";
                            return false;
                        }
                        break;
                    case "steam_id":
                        if (!TryReadJsonString(json, ref pos, out payload.SteamId))
                        {
                            error = "Invalid string for 'steam_id'.";
                            return false;
                        }
                        break;
                    default:
                        error = "Unexpected QA ticket field: " + key;
                        return false;
                }

                SkipWhitespace(json, ref pos);
                if (ConsumeChar(json, ref pos, ','))
                    continue;
                if (ConsumeChar(json, ref pos, '}'))
                    break;

                error = "Expected ',' or '}' in payload object.";
                return false;
            }

            SkipWhitespace(json, ref pos);
            if (pos != json.Length)
            {
                error = "Unexpected trailing characters after payload object.";
                return false;
            }

            if (!hasV || !hasKid || !hasApp || !hasId || !hasIat || !hasExp || !hasScopes)
            {
                error = "Missing required QA ticket field(s).";
                return false;
            }

            return true;
        }

        private static bool TryReadScopesArray(string json, ref int pos, out List<string> scopes, out string error)
        {
            scopes = new List<string>(4);
            error = string.Empty;
            if (!ConsumeChar(json, ref pos, '['))
            {
                error = "Expected '[' for 'scopes'.";
                return false;
            }

            SkipWhitespace(json, ref pos);
            if (ConsumeChar(json, ref pos, ']'))
                return true;

            while (true)
            {
                SkipWhitespace(json, ref pos);
                if (!TryReadJsonString(json, ref pos, out string scope))
                {
                    error = "Expected string element in 'scopes'.";
                    return false;
                }
                scopes.Add(scope);

                SkipWhitespace(json, ref pos);
                if (ConsumeChar(json, ref pos, ','))
                    continue;
                if (ConsumeChar(json, ref pos, ']'))
                    return true;

                error = "Expected ',' or ']' in 'scopes'.";
                return false;
            }
        }

        private static void SkipWhitespace(string s, ref int pos)
        {
            while (pos < s.Length)
            {
                char c = s[pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                else break;
            }
        }

        private static bool ConsumeChar(string s, ref int pos, char expected)
        {
            if (pos < s.Length && s[pos] == expected)
            {
                pos++;
                return true;
            }
            return false;
        }

        private static bool TryReadJsonBool(string s, ref int pos, out bool value)
        {
            value = false;
            if (pos + 4 <= s.Length && string.Compare(s, pos, "true", 0, 4, StringComparison.Ordinal) == 0)
            {
                pos += 4;
                value = true;
                return true;
            }
            if (pos + 5 <= s.Length && string.Compare(s, pos, "false", 0, 5, StringComparison.Ordinal) == 0)
            {
                pos += 5;
                value = false;
                return true;
            }
            return false;
        }

        private static bool TryReadJsonInt64(string s, ref int pos, out long value)
        {
            value = 0;
            int start = pos;
            if (pos < s.Length && s[pos] == '-')
                pos++;
            int digitsStart = pos;
            while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9')
                pos++;
            if (pos == digitsStart)
                return false;
            if (pos - digitsStart > 1 && s[digitsStart] == '0')
                return false;
            return long.TryParse(s.Substring(start, pos - start), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out value);
        }

        private static bool TryReadJsonString(string s, ref int pos, out string value)
        {
            value = null;
            if (!ConsumeChar(s, ref pos, '"'))
                return false;

            var sb = new StringBuilder();
            while (pos < s.Length)
            {
                char c = s[pos++];
                if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }
                if (c < 0x20)
                    return false;
                if (c == '\\')
                {
                    if (pos >= s.Length) return false;
                    char esc = s[pos++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (pos + 4 > s.Length) return false;
                            if (!int.TryParse(s.Substring(pos, 4), NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture, out int codeUnit))
                                return false;
                            sb.Append((char)codeUnit);
                            pos += 4;
                            break;
                        default:
                            return false;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            return false;
        }
    }
}
