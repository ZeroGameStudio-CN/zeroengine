using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace ZeroEngine.CI
{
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
