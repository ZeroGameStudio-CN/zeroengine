using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace ZeroEngine.CI
{
    /// <summary>
    /// Strongly-typed options for baking edition slicing metadata into <c>ZeroEngineBuildInfo.json</c>
    /// consumed by <c>ZeroEngine.Build.BuildDistribution</c> / <c>BuildEditionProfile</c> without global macros.
    /// </summary>
    public sealed class CiBuildEditionOptions
    {
        public string DistributionChannel { get; set; } = "local";
        public IEnumerable<string> Flags { get; set; }
        public string EditionId { get; set; } = "full";
        public string BuildSurface { get; set; } = "Release";
        public string ProfileId { get; set; }
        public string ExperienceProfileAddress { get; set; }
        public string StorageNamespace { get; set; }
        public IEnumerable<string> AllowedContentPacks { get; set; }
        public bool RestrictContentPacks { get; set; }
        public string StorefrontTarget { get; set; }
        public IReadOnlyDictionary<string, object> ExtraFields { get; set; }
    }
    /// <summary>
    /// Deterministic, disposable Editor scope that writes canonical build-time distribution metadata
    /// JSON into <c>Assets/Resources/&lt;resourceName&gt;.json</c> (or an explicit file path) before
    /// <c>BuildPipeline.BuildPlayer</c> and restores or removes the temporary asset on disposal so the
    /// workspace stays clean.
    /// </summary>
    public sealed class CiBuildInfoAssetScope : IDisposable
    {
        public const string DefaultAssetPath = "Assets/Resources/ZeroEngineBuildInfo.json";

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static readonly Regex SafeSegmentPattern =
            new Regex("^[a-z0-9]+(?:[-_][a-z0-9]+)*$", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> ReservedEditionKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "distributionChannel",
            "flags",
            "editionId",
            "buildSurface",
            "profileId",
            "experienceProfileAddress",
            "storageNamespace",
            "allowedContentPacks",
            "restrictContentPacks",
            "storefrontTarget",
        };

        private readonly string filePath;
        private readonly string unityAssetPath;
        private readonly bool importViaAssetDatabase;
        private readonly bool existedBefore;
        private readonly byte[] previousBytes;
        private readonly bool createdParentDirectory;
        private bool disposed;

        public string FilePath => filePath;

        public string UnityAssetPath => unityAssetPath;

        private CiBuildInfoAssetScope(
            string filePath,
            string unityAssetPath,
            bool importViaAssetDatabase,
            bool existedBefore,
            byte[] previousBytes,
            bool createdParentDirectory)
        {
            this.filePath = filePath;
            this.unityAssetPath = unityAssetPath;
            this.importViaAssetDatabase = importViaAssetDatabase;
            this.existedBefore = existedBefore;
            this.previousBytes = previousBytes;
            this.createdParentDirectory = createdParentDirectory;
        }

        public static string SerializeMetadataJson(
            string distributionChannel,
            IEnumerable<string> flags = null,
            IReadOnlyDictionary<string, object> extraFields = null)
        {
            string channel = string.IsNullOrWhiteSpace(distributionChannel)
                ? "local"
                : distributionChannel.Trim().ToLowerInvariant();
            if (channel == "offlinedemo")
                channel = "offline_demo";

            string[] normalizedFlags = flags == null
                ? Array.Empty<string>()
                : flags
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(f => f.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

            var root = new JObject
            {
                ["distributionChannel"] = channel,
                ["flags"] = new JArray(normalizedFlags),
            };

            if (extraFields != null)
            {
                foreach (KeyValuePair<string, object> kv in extraFields.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(kv.Key))
                        continue;
                    if (string.Equals(kv.Key, "distributionChannel", StringComparison.Ordinal)
                        || string.Equals(kv.Key, "flags", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    root[kv.Key] = kv.Value == null ? JValue.CreateNull() : JToken.FromObject(kv.Value);
                }
            }

            return root.ToString(Formatting.Indented) + "\n";
        }

        /// <summary>
        /// Serializes canonical edition slicing metadata matching <c>ZeroEngine.Build.BuildDistribution</c>
        /// and <c>BuildEditionProfile</c>. Fails fast at build time on invalid surface, storage namespace,
        /// or unsafe profile address.
        /// </summary>
        public static string SerializeEditionMetadataJson(CiBuildEditionOptions options)
        {
            if (options == null)
                throw new ArgumentNullException(nameof(options));

            string channel = string.IsNullOrWhiteSpace(options.DistributionChannel)
                ? "local"
                : options.DistributionChannel.Trim().ToLowerInvariant();
            if (channel == "offlinedemo")
                channel = "offline_demo";

            string editionId = string.IsNullOrWhiteSpace(options.EditionId)
                ? (channel == "offline_demo" ? "offline_demo" : "full")
                : options.EditionId.Trim().ToLowerInvariant();
            if (editionId == "publicdemo") editionId = "public_demo";
            else if (editionId == "offlinedemo") editionId = "offline_demo";
            else if (editionId == "internalpreview") editionId = "internal_preview";

            if (editionId.Length > 64 || !SafeSegmentPattern.IsMatch(editionId))
            {
                throw new ArgumentException(
                    $"EditionId must be a safe lowercase segment (1-64 chars): '{options.EditionId}'.",
                    nameof(options));
            }

            string normalizedSurface = NormalizeAndValidateBuildSurface(options.BuildSurface, editionId);

            string storageNamespace = string.IsNullOrWhiteSpace(options.StorageNamespace)
                ? string.Empty
                : options.StorageNamespace.Trim();
            if (!string.IsNullOrEmpty(storageNamespace)
                && (storageNamespace.Length > 64 || !SafeSegmentPattern.IsMatch(storageNamespace)))
            {
                throw new ArgumentException(
                    $"StorageNamespace must be one safe lowercase segment (1-64 chars): '{options.StorageNamespace}'.",
                    nameof(options));
            }

            string experienceAddress = string.IsNullOrWhiteSpace(options.ExperienceProfileAddress)
                ? string.Empty
                : options.ExperienceProfileAddress.Trim();
            if (!string.IsNullOrEmpty(experienceAddress) && !IsSafeProfileAddress(experienceAddress))
            {
                throw new ArgumentException(
                    $"ExperienceProfileAddress is invalid or unsafe: '{options.ExperienceProfileAddress}'.",
                    nameof(options));
            }

            string[] normalizedFlags = options.Flags == null
                ? Array.Empty<string>()
                : options.Flags
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(f => f.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

            string[] normalizedPacks = options.AllowedContentPacks == null
                ? Array.Empty<string>()
                : options.AllowedContentPacks
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

            bool restrictPacks = options.RestrictContentPacks || normalizedPacks.Length > 0;

            var root = new JObject
            {
                ["distributionChannel"] = channel,
                ["flags"] = new JArray(normalizedFlags),
                ["editionId"] = editionId,
                ["buildSurface"] = normalizedSurface,
            };

            if (!string.IsNullOrWhiteSpace(options.ProfileId))
                root["profileId"] = options.ProfileId.Trim();
            if (!string.IsNullOrEmpty(experienceAddress))
                root["experienceProfileAddress"] = experienceAddress;
            if (!string.IsNullOrEmpty(storageNamespace))
                root["storageNamespace"] = storageNamespace;
            if (normalizedPacks.Length > 0)
                root["allowedContentPacks"] = new JArray(normalizedPacks);
            if (restrictPacks)
                root["restrictContentPacks"] = true;
            if (!string.IsNullOrWhiteSpace(options.StorefrontTarget))
                root["storefrontTarget"] = options.StorefrontTarget.Trim();

            if (options.ExtraFields != null)
            {
                foreach (KeyValuePair<string, object> kv in options.ExtraFields.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || ReservedEditionKeys.Contains(kv.Key))
                        continue;

                    root[kv.Key] = kv.Value == null ? JValue.CreateNull() : JToken.FromObject(kv.Value);
                }
            }

            return root.ToString(Formatting.Indented) + "\n";
        }

        public static CiBuildInfoAssetScope CreateEditionProjectResource(
            CiBuildEditionOptions options,
            string assetPath = DefaultAssetPath)
        {
            string normalizedAssetPath = string.IsNullOrWhiteSpace(assetPath)
                ? DefaultAssetPath
                : assetPath.Replace('\\', '/').Trim();
            if (!normalizedAssetPath.StartsWith("Assets/", StringComparison.Ordinal)
                || !normalizedAssetPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Build info asset path must be under 'Assets/' and end with '.json': '{normalizedAssetPath}'.",
                    nameof(assetPath));
            }

            string json = SerializeEditionMetadataJson(options);
            return CreateAtFilePath(
                Path.GetFullPath(normalizedAssetPath),
                json,
                unityAssetPath: normalizedAssetPath,
                importViaAssetDatabase: true);
        }

        internal static string NormalizeAndValidateBuildSurface(string rawSurface, string normalizedEditionId)
        {
            if (string.IsNullOrWhiteSpace(rawSurface))
            {
                return normalizedEditionId == "public_demo" || normalizedEditionId == "offline_demo"
                    ? "PublicDemo"
                    : "Release";
            }

            switch (rawSurface.Trim().ToLowerInvariant())
            {
                case "release":
                    return "Release";
                case "publicdemo":
                case "public_demo":
                    return "PublicDemo";
                case "development":
                    return "Development";
                case "automation":
                    return "Automation";
                default:
                    throw new ArgumentException(
                        $"BuildSurface must be Release, PublicDemo, Development, or Automation: '{rawSurface}'.",
                        nameof(rawSurface));
            }
        }

        private static bool IsSafeProfileAddress(string address)
        {
            return address.Length <= 256
                && !address.Contains("..")
                && address.IndexOfAny(new[] { '\\', ':', '\r', '\n' }) < 0
                && !address.StartsWith("/", StringComparison.Ordinal)
                && !address.EndsWith("/", StringComparison.Ordinal);
        }

        /// <summary>
        /// Creates a temporary Unity Resources JSON asset inside the active project and imports it via
        /// <see cref="AssetDatabase"/>. On <see cref="Dispose"/>, restores any previous content or removes
        /// the temporary file cleanly.
        /// </summary>
        public static CiBuildInfoAssetScope CreateProjectResource(
            string distributionChannel,
            IEnumerable<string> flags = null,
            IReadOnlyDictionary<string, object> extraFields = null,
            string assetPath = DefaultAssetPath)
        {
            string normalizedAssetPath = string.IsNullOrWhiteSpace(assetPath)
                ? DefaultAssetPath
                : assetPath.Replace('\\', '/').Trim();
            if (!normalizedAssetPath.StartsWith("Assets/", StringComparison.Ordinal)
                || !normalizedAssetPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Build info asset path must be under 'Assets/' and end with '.json': '{normalizedAssetPath}'.",
                    nameof(assetPath));
            }

            string json = SerializeMetadataJson(distributionChannel, flags, extraFields);
            return CreateAtFilePath(
                Path.GetFullPath(normalizedAssetPath),
                json,
                unityAssetPath: normalizedAssetPath,
                importViaAssetDatabase: true);
        }

        /// <summary>
        /// File-system-only scope useful for isolated unit tests or custom non-AssetDatabase pipelines.
        /// </summary>
        public static CiBuildInfoAssetScope CreateAtFilePath(
            string filePath,
            string jsonContent,
            string unityAssetPath = null,
            bool importViaAssetDatabase = false)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path is required.", nameof(filePath));

            string fullPath = Path.GetFullPath(filePath);
            string parentDir = Path.GetDirectoryName(fullPath);
            bool createdParent = false;
            if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
            {
                Directory.CreateDirectory(parentDir);
                createdParent = true;
            }

            bool existed = File.Exists(fullPath);
            byte[] backup = existed ? File.ReadAllBytes(fullPath) : null;

            File.WriteAllText(fullPath, jsonContent ?? string.Empty, Utf8NoBom);
            if (importViaAssetDatabase && !string.IsNullOrEmpty(unityAssetPath))
                AssetDatabase.ImportAsset(unityAssetPath, ImportAssetOptions.ForceSynchronousImport);

            return new CiBuildInfoAssetScope(
                fullPath,
                unityAssetPath,
                importViaAssetDatabase,
                existed,
                backup,
                createdParent);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            if (existedBefore)
            {
                File.WriteAllBytes(filePath, previousBytes ?? Array.Empty<byte>());
                if (importViaAssetDatabase && !string.IsNullOrEmpty(unityAssetPath))
                    AssetDatabase.ImportAsset(unityAssetPath, ImportAssetOptions.ForceSynchronousImport);
                return;
            }

            if (importViaAssetDatabase && !string.IsNullOrEmpty(unityAssetPath))
            {
                if (!AssetDatabase.DeleteAsset(unityAssetPath))
                    DeleteFileAndMeta(filePath);
            }
            else
            {
                DeleteFileAndMeta(filePath);
            }

            if (createdParentDirectory)
            {
                string parentDir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(parentDir)
                    && Directory.Exists(parentDir)
                    && !Directory.EnumerateFileSystemEntries(parentDir).Any())
                {
                    Directory.Delete(parentDir, recursive: false);
                    string parentMeta = parentDir + ".meta";
                    if (File.Exists(parentMeta))
                        File.Delete(parentMeta);
                }
            }
        }

        private static void DeleteFileAndMeta(string path)
        {
            if (File.Exists(path))
                File.Delete(path);
            string metaPath = path + ".meta";
            if (File.Exists(metaPath))
                File.Delete(metaPath);
        }
    }
}
