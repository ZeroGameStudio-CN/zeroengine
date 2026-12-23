using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace ZGS.Analytics.Editor
{
    /// <summary>
    /// Universal Unity build processor that stamps every Player build with its explicit
    /// <see cref="AnalyticsBuildPurpose"/> (default <see cref="AnalyticsBuildPurpose.Off"/>)
    /// and packages an isolated validated snapshot of the app's dedicated v2 event credential
    /// only for authorized <see cref="AnalyticsBuildPurpose.AdvisoryOnly"/> or
    /// <see cref="AnalyticsBuildPurpose.Release"/> non-Development builds.
    /// </summary>
    public sealed class AnalyticsBuildPurposeBuildProcessor : BuildPlayerProcessor, IPostprocessBuildWithReport
    {
        private static readonly UTF8Encoding Utf8NoBom = new(false);
        private static readonly string SnapshotRootDir =
            Path.Combine(Path.GetTempPath(), "zgs-analytics-build-purpose");
        private static readonly HashSet<string> AllowedSnapshotFiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "build-purpose.txt",
            "analytics-v2.key"
        };
        private static readonly List<BuildPurposeScope> ActiveScopes = new();
        private static readonly List<string> PendingCleanupDirs = new();

        static AnalyticsBuildPurposeBuildProcessor()
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                AnalyticsBuildDelivery.SetActiveBuildEventCredential(null);
                CleanupPendingSnapshotDirs();
            };
        }

        // Run before game-specific processors (callbackOrder 0) so event-key validation
        // and immutable snapshotting complete before upload-key distinctness checks run.
        public override int callbackOrder => -10;

        /// <summary>
        /// Active build purpose for the current single-build scope. Defaults to <see cref="AnalyticsBuildPurpose.Off"/>.
        /// </summary>
        public static AnalyticsBuildPurpose ActiveBuildPurpose =>
            ActiveScopes.Count > 0 ? ActiveScopes[ActiveScopes.Count - 1].Purpose : AnalyticsBuildPurpose.Off;

        /// <summary>
        /// Scopes an explicit build purpose to a single <see cref="BuildPipeline.BuildPlayer"/> invocation.
        /// Always wrap in a <c>using</c> block. Out-of-order disposal fails closed back to
        /// <see cref="AnalyticsBuildPurpose.Off"/> and scrubs any pending build snapshots.
        /// </summary>
        public static IDisposable BeginBuildScope(AnalyticsBuildPurpose purpose)
        {
            var scope = new BuildPurposeScope(purpose);
            ActiveScopes.Add(scope);
            return scope;
        }

        private sealed class BuildPurposeScope : IDisposable
        {
            internal readonly AnalyticsBuildPurpose Purpose;
            internal readonly List<string> OwnedSnapshotDirs = new();
            internal bool OwnedEventCredential;
            private bool disposed;

            internal BuildPurposeScope(AnalyticsBuildPurpose purpose) => Purpose = purpose;

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;

                bool inOrder = ActiveScopes.Count > 0 && ReferenceEquals(ActiveScopes[ActiveScopes.Count - 1], this);
                if (inOrder)
                {
                    ActiveScopes.RemoveAt(ActiveScopes.Count - 1);
                }
                else
                {
                    // Out-of-order disposal cannot safely restore an earlier scope; fail closed to Off.
                    ActiveScopes.Clear();
                }

                if (OwnedEventCredential || !inOrder || ActiveScopes.Count == 0)
                {
                    AnalyticsBuildDelivery.SetActiveBuildEventCredential(null);
                }

                for (int i = OwnedSnapshotDirs.Count - 1; i >= 0; i--)
                {
                    string dir = OwnedSnapshotDirs[i];
                    if (TryScrubAndDeleteDirectory(dir))
                        PendingCleanupDirs.Remove(dir);
                    OwnedSnapshotDirs.RemoveAt(i);
                }

                if (!inOrder || ActiveScopes.Count == 0)
                {
                    CleanupPendingSnapshotDirs();
                }
            }
        }

        internal static void RegisterSnapshotForCurrentScope(string snapshotDir, string validatedEventCredential)
        {
            if (!string.IsNullOrEmpty(snapshotDir))
            {
                PendingCleanupDirs.Add(snapshotDir);
                if (ActiveScopes.Count > 0)
                    ActiveScopes[ActiveScopes.Count - 1].OwnedSnapshotDirs.Add(snapshotDir);
            }
            if (!string.IsNullOrEmpty(validatedEventCredential))
            {
                AnalyticsBuildDelivery.SetActiveBuildEventCredential(validatedEventCredential);
                if (ActiveScopes.Count > 0)
                    ActiveScopes[ActiveScopes.Count - 1].OwnedEventCredential = true;
            }
        }

        public override void PrepareForBuild(BuildPlayerContext context)
        {
            CleanupPendingSnapshotDirs();
            AnalyticsBuildDelivery.SetActiveBuildEventCredential(null);

            var config = Resources.Load<ZGSAnalyticsConfig>("ZGSAnalyticsConfig");
            bool isDevelopment = (context.BuildPlayerOptions.options & BuildOptions.Development) != 0;
            string hostKeyPath = config != null
                ? AnalyticsBuildDelivery.GetDefaultHostCredentialPath(config.appId)
                : null;
            string snapshotDir = CreatePerBuildSnapshotDirectoryPath(SnapshotRootDir);
            RegisterSnapshotForCurrentScope(snapshotDir, null);

            try
            {
                PrepareBuildInputs(
                    config,
                    ActiveBuildPurpose,
                    isDevelopment,
                    hostKeyPath,
                    snapshotDir,
                    Application.streamingAssetsPath,
                    out string packagedPurposePath,
                    out string packagedCredentialPath,
                    out string packagedCredentialAssetPath,
                    out string validatedEventCredential);

                RegisterSnapshotForCurrentScope(null, validatedEventCredential);

                context.AddAdditionalPathToStreamingAssets(packagedPurposePath, AnalyticsBuildDelivery.PurposeAssetPath);
                if (!string.IsNullOrEmpty(packagedCredentialPath) && !string.IsNullOrEmpty(packagedCredentialAssetPath))
                {
                    context.AddAdditionalPathToStreamingAssets(packagedCredentialPath, packagedCredentialAssetPath);
                }
            }
            catch
            {
                AnalyticsBuildDelivery.SetActiveBuildEventCredential(null);
                CleanupPendingSnapshotDirs();
                throw;
            }
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            AnalyticsBuildDelivery.SetActiveBuildEventCredential(null);
            CleanupPendingSnapshotDirs();
        }

        internal static string CreatePerBuildSnapshotDirectoryPath(string rootDir)
        {
            int pid = Process.GetCurrentProcess().Id;
            return Path.Combine(rootDir, $"p{pid}-{Guid.NewGuid():N}");
        }

        internal static void CleanupPendingSnapshotDirs(string snapshotRootOverride = null)
        {
            for (int i = PendingCleanupDirs.Count - 1; i >= 0; i--)
            {
                if (TryScrubAndDeleteDirectory(PendingCleanupDirs[i], scrubContents: true))
                    PendingCleanupDirs.RemoveAt(i);
            }

            SweepOrphanedSnapshotDirs(snapshotRootOverride ?? SnapshotRootDir);
        }

        internal static void SweepOrphanedSnapshotDirs(string rootDir, Func<int, bool> isPidAlive = null)
        {
            if (string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir))
                return;
            try
            {
                if ((File.GetAttributes(rootDir) & FileAttributes.ReparsePoint) != 0)
                    return;
            }
            catch (Exception)
            {
                return;
            }

            Func<int, bool> probe = isPidAlive ?? IsProcessAlive;
            try
            {
                foreach (string child in Directory.GetDirectories(rootDir))
                {
                    string name = Path.GetFileName(child);
                    if (!TryParseSnapshotOwnerPid(name, out int ownerPid))
                        continue;
                    if (probe(ownerPid))
                        continue;
                    // Unlink only for orphaned directories (never overwrite bytes) so a hardlink cannot corrupt external files.
                    TryScrubAndDeleteDirectory(child, scrubContents: false);
                }
            }
            catch (Exception)
            {
                // Best-effort cleanup of orphaned snapshots must never block a valid build.
            }
        }

        internal static bool TryParseSnapshotOwnerPid(string directoryName, out int pid)
        {
            pid = 0;
            if (string.IsNullOrEmpty(directoryName) || directoryName[0] != 'p')
                return false;
            int dash = directoryName.IndexOf('-');
            if (dash <= 1 || directoryName.Length - (dash + 1) != 32)
                return false;
            if (!int.TryParse(
                    directoryName.Substring(1, dash - 1),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out pid) || pid <= 0)
                return false;
            for (int i = dash + 1; i < directoryName.Length; i++)
            {
                char ch = directoryName[i];
                bool isHex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                if (!isHex)
                    return false;
            }
            return true;
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                return !proc.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            catch (Exception)
            {
                // On permission error or unknown OS probe failure, assume alive to avoid racing another live Editor.
                return true;
            }
        }

        internal static bool TryScrubAndDeleteDirectory(string dir, bool scrubContents = true)
        {
            if (string.IsNullOrEmpty(dir))
                return true;
            try
            {
                if (!Directory.Exists(dir))
                    return true;
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    return false;
                if (Directory.GetDirectories(dir).Length > 0)
                    return false;

                string[] files = Directory.GetFiles(dir);
                foreach (string file in files)
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                        return false;
                    if (!AllowedSnapshotFiles.Contains(Path.GetFileName(file)))
                        return false;
                    if (new FileInfo(file).Length > 4096)
                        return false;
                }

                foreach (string file in files)
                {
                    if (scrubContents)
                    {
                        long len = new FileInfo(file).Length;
                        if (len > 0)
                            File.WriteAllBytes(file, new byte[len]);
                    }
                    File.Delete(file);
                }

                Directory.Delete(dir, recursive: false);
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string FindCheckedInEventCredential(string projectStreamingAssetsPath)
        {
            if (string.IsNullOrEmpty(projectStreamingAssetsPath) || !Directory.Exists(projectStreamingAssetsPath))
                return null;

            foreach (string file in Directory.EnumerateFiles(projectStreamingAssetsPath, "*", SearchOption.AllDirectories))
            {
                if (string.Equals(Path.GetFileName(file), "analytics-v2.key", StringComparison.OrdinalIgnoreCase))
                    return file;
            }

            return null;
        }

        internal static void PrepareBuildInputs(
            ZGSAnalyticsConfig config,
            AnalyticsBuildPurpose purpose,
            bool isDevelopmentBuild,
            string hostCredentialPath,
            string snapshotDirectory,
            string projectStreamingAssetsPath,
            out string packagedPurposePath,
            out string packagedCredentialPath,
            out string packagedCredentialAssetPath,
            out string validatedEventCredential)
        {
            packagedPurposePath = null;
            packagedCredentialPath = null;
            packagedCredentialAssetPath = null;
            validatedEventCredential = null;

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

            if (string.IsNullOrWhiteSpace(snapshotDirectory))
                throw new BuildFailedException("ZGS Analytics build snapshot directory is invalid.");

            // Independent of current purpose/config/appId, reject ANY checked-in analytics-v2.key under StreamingAssets.
            // Only the isolated per-build validated snapshot injected for the active appId may be packaged.
            string checkedIn = FindCheckedInEventCredential(projectStreamingAssetsPath);
            if (checkedIn != null)
            {
                throw new BuildFailedException(
                    $"ZGS Analytics v2 credential must not exist in project StreamingAssets ('{Path.GetFileName(Path.GetDirectoryName(checkedIn))}/analytics-v2.key') for any Player build.");
            }

            Directory.CreateDirectory(snapshotDirectory);
            string purposeOutputPath = Path.Combine(snapshotDirectory, "build-purpose.txt");
            File.WriteAllText(purposeOutputPath, purpose.ToString(), Utf8NoBom);
            packagedPurposePath = purposeOutputPath;

            if (purpose == AnalyticsBuildPurpose.Off)
                return;

            if (config == null || !config.EnableAnalytics)
            {
                UnityEngine.Debug.LogWarning(
                    $"[ZGS.Analytics] Build purpose is '{purpose}' but ZGSAnalyticsConfig is missing or EnableAnalytics=false; no event credential packaged.");
                return;
            }

            if (!AnalyticsBuildDelivery.IsValidHttpsServerUrl(config.zgsServerUrl))
            {
                throw new BuildFailedException(
                    $"ZGS Analytics requires a valid HTTPS zgsServerUrl when EnableAnalytics=true and build purpose is '{purpose}'.");
            }

            string assetPath = AnalyticsBuildDelivery.GetCredentialAssetPath(config.appId);

            if (string.IsNullOrEmpty(assetPath))
            {
                throw new BuildFailedException(
                    $"ZGS Analytics requires a valid ASCII appId for build purpose '{purpose}'.");
            }

            if (string.IsNullOrEmpty(hostCredentialPath))
            {
                throw new BuildFailedException(
                    $"ZGS Analytics v2 build credential missing for app '{config.appId}' and purpose '{purpose}'.");
            }

            string value;
            try
            {
                // Open directly without File.Exists so permission/IO failures never masquerade as Missing.
                using var input = File.OpenRead(hostCredentialPath);
                value = AnalyticsBuildDelivery.ReadCredential(input);
            }
            catch (FileNotFoundException)
            {
                throw new BuildFailedException(
                    $"ZGS Analytics v2 build credential missing for app '{config.appId}' and purpose '{purpose}'.");
            }
            catch (DirectoryNotFoundException)
            {
                throw new BuildFailedException(
                    $"ZGS Analytics v2 build credential missing for app '{config.appId}' and purpose '{purpose}'.");
            }
            catch (Exception ex)
            {
                throw new BuildFailedException(
                    $"ZGS Analytics v2 build credential could not be read ({ex.GetType().Name}).");
            }

            if (value == null)
            {
                throw new BuildFailedException(
                    "ZGS Analytics v2 requires 8–256 printable ASCII bytes without spaces or a trailing newline.");
            }
            if (!AnalyticsBuildDelivery.IsDedicatedEventCredential(config, value))
            {
                throw new BuildFailedException(
                    "ZGS Analytics v2 cannot reuse a legacy, upload, or canary upload credential.");
            }

            // Write the exact validated bytes into the isolated per-build snapshot so Unity packages
            // the verified content without TOCTOU exposure to concurrent host file changes.
            string snapshotCredentialPath = Path.Combine(snapshotDirectory, "analytics-v2.key");
            File.WriteAllBytes(snapshotCredentialPath, Encoding.ASCII.GetBytes(value));

            packagedCredentialPath = snapshotCredentialPath;
            packagedCredentialAssetPath = assetPath;
            validatedEventCredential = value;
        }
    }
}
