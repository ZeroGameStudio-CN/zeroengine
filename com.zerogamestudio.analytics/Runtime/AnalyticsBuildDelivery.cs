using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>
    /// Explicit per-build analytics authorization declared by the build entrypoint.
    /// Defaults to <see cref="Off"/> so local, development, and ad-hoc diagnostic builds
    /// never embed production event credentials or pollute production telemetry.
    /// </summary>
    public enum AnalyticsBuildPurpose
    {
        Off = 0,
        AdvisoryOnly = 1,
        Release = 2
    }

    /// <summary>
    /// Universal fail-closed build-purpose contract, packaged credential reader,
    /// and isolated advisory batch helper shared across all ZeroEngine games.
    /// </summary>
    public static class AnalyticsBuildDelivery
    {
        public const string PurposeAssetPath = "zgs-analytics/build-purpose.txt";
        public const string PurposeCommandLineArg = "analyticsPurpose";
        private const int MaxCredentialBytes = 256;
        private const int MaxPurposeBytes = 64;
        private const int MaxAppIdLength = 64;

        public static string NormalizeAppIdForPath(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId))
                return null;

            string trimmed = appId.Trim();
            if (trimmed.Length == 0 || trimmed.Length > MaxAppIdLength)
                return null;

            foreach (char ch in trimmed)
            {
                bool valid = (ch >= 'a' && ch <= 'z')
                    || (ch >= 'A' && ch <= 'Z')
                    || (ch >= '0' && ch <= '9')
                    || ch == '_'
                    || ch == '-';
                if (!valid)
                    return null;
            }

            return trimmed.ToLowerInvariant();
        }

        public static string GetCredentialAssetPath(string appId)
        {
            string normalized = NormalizeAppIdForPath(appId);
            return normalized == null ? null : normalized + "/analytics-v2.key";
        }

        public static string GetDefaultHostCredentialPath(string appId, string userHomeOverride = null)
        {
            string normalized = NormalizeAppIdForPath(appId);
            if (normalized == null)
                return null;

            string home = userHomeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
                return null;

            return Path.Combine(home, ".config", "zerogamestudio", normalized, "analytics-v2.key");
        }

        public static bool TryParsePurpose(string raw, out AnalyticsBuildPurpose purpose)
        {
            purpose = AnalyticsBuildPurpose.Off;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, nameof(AnalyticsBuildPurpose.Off), StringComparison.OrdinalIgnoreCase))
            {
                purpose = AnalyticsBuildPurpose.Off;
                return true;
            }
            if (string.Equals(trimmed, nameof(AnalyticsBuildPurpose.AdvisoryOnly), StringComparison.OrdinalIgnoreCase))
            {
                purpose = AnalyticsBuildPurpose.AdvisoryOnly;
                return true;
            }
            if (string.Equals(trimmed, nameof(AnalyticsBuildPurpose.Release), StringComparison.OrdinalIgnoreCase))
            {
                purpose = AnalyticsBuildPurpose.Release;
                return true;
            }

            return false;
        }

        public static AnalyticsBuildPurpose ParsePurposeOrDefault(
            string raw,
            AnalyticsBuildPurpose fallback = AnalyticsBuildPurpose.Off)
        {
            return TryParsePurpose(raw, out AnalyticsBuildPurpose parsed) ? parsed : fallback;
        }

        public static AnalyticsBuildPurpose ResolvePurposeFromArgs(
            IReadOnlyDictionary<string, string> args,
            bool isDevelopmentBuild)
        {
            AnalyticsBuildPurpose purpose = AnalyticsBuildPurpose.Off;
            if (args != null && args.TryGetValue(PurposeCommandLineArg, out string requested))
            {
                if (!TryParsePurpose(requested, out purpose))
                {
                    throw new ArgumentException(
                        $"Unsupported {PurposeCommandLineArg} '{requested}'. Expected Off, AdvisoryOnly, or Release.");
                }
            }

            if (isDevelopmentBuild && purpose != AnalyticsBuildPurpose.Off)
            {
                throw new ArgumentException(
                    $"{PurposeCommandLineArg}='{purpose}' is not allowed for Development builds.");
            }

            return purpose;
        }

        public static AnalyticsBuildPurpose ResolveRuntimePurpose(
            bool isEditor,
            bool isDebugBuild,
            AnalyticsBuildPurpose packagedPurpose)
        {
            if (isEditor || isDebugBuild)
                return AnalyticsBuildPurpose.Off;

            return packagedPurpose is AnalyticsBuildPurpose.AdvisoryOnly or AnalyticsBuildPurpose.Release
                ? packagedPurpose
                : AnalyticsBuildPurpose.Off;
        }

        public static bool AllowsNormalEventDelivery(AnalyticsBuildPurpose runtimePurpose) =>
            runtimePurpose == AnalyticsBuildPurpose.Release;

        public static bool AllowsAdvisoryBatch(AnalyticsBuildPurpose runtimePurpose) =>
            runtimePurpose is AnalyticsBuildPurpose.AdvisoryOnly or AnalyticsBuildPurpose.Release;

        public static bool IsValidCredential(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 8 || value.Length > MaxCredentialBytes)
                return false;
            foreach (char ch in value)
            {
                if (ch < '!' || ch > '~')
                    return false;
            }
            return true;
        }

        public static string ReadCredential(Stream input)
        {
            string value = ReadBoundedAscii(input, MaxCredentialBytes);
            return IsValidCredential(value) ? value : null;
        }

        public static bool IsDedicatedEventCredential(ZGSAnalyticsConfig config, string value) =>
            config != null
            && NormalizeAppIdForPath(config.appId) != null
            && IsValidCredential(value)
            && !string.Equals(value, config.zgsSecret, StringComparison.Ordinal)
            && !string.Equals(value, config.zgsUploadSecret, StringComparison.Ordinal)
            && !string.Equals(value, config.canaryUploadSecret, StringComparison.Ordinal);

#if UNITY_EDITOR
        private static string activeBuildEventCredential;

        /// <summary>
        /// True while <c>AnalyticsBuildPurposeBuildProcessor</c> holds a validated, snapshotted
        /// v2 event credential for the active Player build.
        /// </summary>
        public static bool HasActiveBuildEventCredential => !string.IsNullOrEmpty(activeBuildEventCredential);

        /// <summary>
        /// Compares a candidate secret (such as a game upload credential) against the exact
        /// immutable event credential snapshotted for the active Player build without exposing the raw secret.
        /// </summary>
        public static bool MatchesActiveBuildEventCredential(string candidate)
        {
            if (string.IsNullOrEmpty(activeBuildEventCredential) || string.IsNullOrEmpty(candidate))
                return false;
            return string.Equals(activeBuildEventCredential, candidate, StringComparison.Ordinal);
        }

        internal static void SetActiveBuildEventCredential(string credential)
        {
            activeBuildEventCredential = string.IsNullOrEmpty(credential) ? null : credential;
        }
#endif

        internal static string ReadBoundedAscii(Stream input, int maxBytes)
        {
            if (input == null || maxBytes <= 0)
                return null;

            var buffer = new byte[maxBytes + 1];
            int count = 0;
            while (count < buffer.Length)
            {
                int read = input.Read(buffer, count, buffer.Length - count);
                if (read <= 0)
                    break;
                count += read;
            }

            if (count <= 0 || count > maxBytes)
                return null;

            for (int i = 0; i < count; i++)
            {
                if (buffer[i] > 127)
                    return null;
            }

            return Encoding.ASCII.GetString(buffer, 0, count);
        }

        /// <summary>
        /// Reads the packaged build purpose text from StreamingAssets. Always returns null in the Editor.
        /// </summary>
        public static string ReadPackagedPurposeText()
        {
#if UNITY_EDITOR
            return null;
#else
            return ReadPackagedStreamingAssetAscii(PurposeAssetPath, MaxPurposeBytes);
#endif
        }

        public static AnalyticsBuildPurpose ReadPackagedPurpose() =>
            ParsePurposeOrDefault(ReadPackagedPurposeText(), AnalyticsBuildPurpose.Off);

        /// <summary>
        /// Reads the packaged v2 event credential from StreamingAssets for <paramref name="appId"/>.
        /// Always returns null in the Editor or when missing/invalid.
        /// </summary>
        public static string ReadPackagedCredential(string appId)
        {
#if UNITY_EDITOR
            return null;
#else
            string assetPath = GetCredentialAssetPath(appId);
            if (string.IsNullOrEmpty(assetPath))
                return null;

            string value = ReadPackagedStreamingAssetAscii(assetPath, MaxCredentialBytes);
            return IsValidCredential(value) ? value : null;
#endif
        }

        /// <summary>
        /// Builds a one-shot v2 batch request for an isolated post-build advisory check without
        /// initializing normal SDK queues or exposing raw credentials. Returns null in Editor,
        /// non-isolated sessions, debug builds, or builds with purpose <see cref="AnalyticsBuildPurpose.Off"/>.
        /// </summary>
        public static object CreateAdvisoryBatch(
            ZGSAnalyticsConfig config,
            byte[] body,
            string expectedOrigin = null)
        {
#if UNITY_EDITOR
            return null;
#else
            AnalyticsBuildPurpose purpose = ResolveRuntimePurpose(
                Application.isEditor,
                Debug.isDebugBuild,
                ReadPackagedPurpose());
            return CreateAdvisoryBatchForPurpose(
                config,
                purpose,
                AnalyticsBootstrap.IsAutomationIsolated,
                Debug.isDebugBuild,
                () => ReadPackagedCredential(config?.appId),
                body,
                expectedOrigin);
#endif
        }

        internal static object CreateAdvisoryBatchForPurpose(
            ZGSAnalyticsConfig config,
            AnalyticsBuildPurpose runtimePurpose,
            bool isAutomationIsolated,
            bool isDebugBuild,
            Func<string> credentialReader,
            byte[] body,
            string expectedOrigin = null)
        {
            if (!isAutomationIsolated || isDebugBuild || !AllowsAdvisoryBatch(runtimePurpose))
                return null;

            string credential = null;
            try
            {
                credential = credentialReader?.Invoke();
            }
            catch (Exception)
            {
                return null;
            }

            return CreateAdvisoryBatchRequest(config, credential, body, expectedOrigin);
        }

        public static bool IsValidHttpsServerUrl(string serverUrl)
        {
            string normalized = serverUrl?.Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(normalized))
                return false;
            return Uri.TryCreate(normalized, UriKind.Absolute, out Uri parsed)
                && string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(parsed.Host);
        }

        internal static object CreateAdvisoryBatchRequest(
            ZGSAnalyticsConfig config,
            string credential,
            byte[] body,
            string expectedOrigin = null)
        {
            if (config == null || !config.EnableAnalytics || body == null || !IsDedicatedEventCredential(config, credential))
                return null;

            string normalizedServer = config.zgsServerUrl?.Trim().TrimEnd('/');
            if (!IsValidHttpsServerUrl(normalizedServer))
                return null;

            if (!string.IsNullOrWhiteSpace(expectedOrigin))
            {
                string normalizedExpected = expectedOrigin.Trim().TrimEnd('/');
                if (!string.Equals(normalizedServer, normalizedExpected, StringComparison.OrdinalIgnoreCase))
                    return null;
            }

            return new BatchHttpRequest(normalizedServer + "/events/v2/batch", credential, body, false, body.Length);
        }

#if !UNITY_EDITOR
        private static string ReadPackagedStreamingAssetAscii(string relativeAssetPath, int maxBytes)
        {
            if (string.IsNullOrWhiteSpace(relativeAssetPath))
                return null;

            try
            {
#if UNITY_ANDROID
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var assets = activity.Call<AndroidJavaObject>("getAssets");
                using var stream = assets.Call<AndroidJavaObject>("open", relativeAssetPath);
                try
                {
                    var result = new StringBuilder(Math.Min(maxBytes, 256));
                    while (result.Length <= maxBytes)
                    {
                        int b = stream.Call<int>("read");
                        if (b == -1)
                            return result.Length == 0 ? null : result.ToString();
                        if (b < 0 || b > 127)
                            return null;
                        result.Append((char)b);
                    }
                    return null;
                }
                finally
                {
                    stream.Call("close");
                }
#else
                string fullPath = Path.Combine(Application.streamingAssetsPath, relativeAssetPath);
                if (!File.Exists(fullPath))
                    return null;
                using var input = File.OpenRead(fullPath);
                return ReadBoundedAscii(input, maxBytes);
#endif
            }
            catch (Exception)
            {
                return null;
            }
        }
#endif
    }
}
