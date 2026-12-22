using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace ZGS.Analytics.Editor
{
    /// <summary>
    /// Universal Unity build processor that stamps every Player build with its explicit
    /// <see cref="AnalyticsBuildPurpose"/> (default <see cref="AnalyticsBuildPurpose.Off"/>)
    /// and packages the app's dedicated v2 event credential only for authorized
    /// <see cref="AnalyticsBuildPurpose.AdvisoryOnly"/> or <see cref="AnalyticsBuildPurpose.Release"/>
    /// non-Development builds.
    /// </summary>
    public sealed class AnalyticsBuildPurposeBuildProcessor : BuildPlayerProcessor
    {
        private static readonly UTF8Encoding Utf8NoBom = new(false);
        private static AnalyticsBuildPurpose activeBuildPurpose = AnalyticsBuildPurpose.Off;

        public override int callbackOrder => 0;

        /// <summary>
        /// Active build purpose for the current single-build scope. Defaults to <see cref="AnalyticsBuildPurpose.Off"/>.
        /// </summary>
        public static AnalyticsBuildPurpose ActiveBuildPurpose => activeBuildPurpose;

        /// <summary>
        /// Scopes an explicit build purpose to a single <see cref="BuildPipeline.BuildPlayer"/> invocation.
        /// Always wrap in a <c>using</c> block so subsequent manual or automated builds return to <see cref="AnalyticsBuildPurpose.Off"/>.
        /// </summary>
        public static IDisposable BeginBuildScope(AnalyticsBuildPurpose purpose)
        {
            AnalyticsBuildPurpose previous = activeBuildPurpose;
            activeBuildPurpose = purpose;
            return new BuildPurposeScope(previous);
        }

        private sealed class BuildPurposeScope : IDisposable
        {
            private readonly AnalyticsBuildPurpose previous;
            private bool disposed;

            internal BuildPurposeScope(AnalyticsBuildPurpose previous) => this.previous = previous;

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;
                activeBuildPurpose = previous;
            }
        }

        public override void PrepareForBuild(BuildPlayerContext context)
        {
            var config = Resources.Load<ZGSAnalyticsConfig>("ZGSAnalyticsConfig");
            bool isDevelopment = (context.BuildPlayerOptions.options & BuildOptions.Development) != 0;
            string hostKeyPath = config != null
                ? AnalyticsBuildDelivery.GetDefaultHostCredentialPath(config.appId)
                : null;
            string tempPurposePath = Path.Combine("Temp", "ZGSAnalytics", "build-purpose.txt");

            PrepareBuildInputs(
                config,
                activeBuildPurpose,
                isDevelopment,
                hostKeyPath,
                tempPurposePath,
                out string packagedPurposePath,
                out string packagedCredentialPath,
                out string packagedCredentialAssetPath);

            context.AddAdditionalPathToStreamingAssets(packagedPurposePath, AnalyticsBuildDelivery.PurposeAssetPath);
            if (!string.IsNullOrEmpty(packagedCredentialPath) && !string.IsNullOrEmpty(packagedCredentialAssetPath))
            {
                context.AddAdditionalPathToStreamingAssets(packagedCredentialPath, packagedCredentialAssetPath);
            }
        }

        internal static void PrepareBuildInputs(
            ZGSAnalyticsConfig config,
            AnalyticsBuildPurpose purpose,
            bool isDevelopmentBuild,
            string hostCredentialPath,
            string purposeOutputPath,
            out string packagedPurposePath,
            out string packagedCredentialPath,
            out string packagedCredentialAssetPath)
        {
            packagedPurposePath = null;
            packagedCredentialPath = null;
            packagedCredentialAssetPath = null;

            if (purpose != AnalyticsBuildPurpose.Off && isDevelopmentBuild)
            {
                throw new BuildFailedException(
                    $"ZGS Analytics build purpose '{purpose}' is not allowed for Development builds.");
            }

            if (purpose is not (AnalyticsBuildPurpose.Off or AnalyticsBuildPurpose.AdvisoryOnly or AnalyticsBuildPurpose.Release))
            {
                throw new BuildFailedException(
                    $"Unsupported ZGS Analytics build purpose '{purpose}'.");
            }

            if (string.IsNullOrWhiteSpace(purposeOutputPath))
                throw new BuildFailedException("ZGS Analytics build purpose output path is invalid.");

            string purposeDirectory = Path.GetDirectoryName(purposeOutputPath);
            if (!string.IsNullOrEmpty(purposeDirectory))
                Directory.CreateDirectory(purposeDirectory);
            File.WriteAllText(purposeOutputPath, purpose.ToString(), Utf8NoBom);
            packagedPurposePath = purposeOutputPath;

            if (purpose == AnalyticsBuildPurpose.Off)
                return;

            if (config == null || !config.EnableAnalytics)
                return;

            string assetPath = AnalyticsBuildDelivery.GetCredentialAssetPath(config.appId);
            if (string.IsNullOrEmpty(assetPath))
            {
                throw new BuildFailedException(
                    $"ZGS Analytics requires a valid ASCII appId for build purpose '{purpose}'.");
            }

            if (string.IsNullOrEmpty(hostCredentialPath) || !File.Exists(hostCredentialPath))
            {
                throw new BuildFailedException(
                    $"ZGS Analytics v2 build credential missing for app '{config.appId}' and purpose '{purpose}'.");
            }

            using (var input = File.OpenRead(hostCredentialPath))
            {
                string value = AnalyticsBuildDelivery.ReadCredential(input);
                if (value == null)
                {
                    throw new BuildFailedException(
                        "ZGS Analytics v2 requires 8–256 printable ASCII bytes without spaces or a trailing newline.");
                }
                if (!AnalyticsBuildDelivery.IsDedicatedEventCredential(config, value))
                {
                    throw new BuildFailedException(
                        "ZGS Analytics v2 cannot reuse a legacy or upload credential.");
                }
            }

            packagedCredentialPath = hostCredentialPath;
            packagedCredentialAssetPath = assetPath;
        }
    }
}
