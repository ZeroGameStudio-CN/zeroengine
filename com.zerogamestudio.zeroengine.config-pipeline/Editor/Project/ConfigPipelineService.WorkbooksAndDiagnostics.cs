using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ZeroGameStudio.ConfigPipeline.Editor
{
    public sealed partial class ConfigPipelineService
    {
        internal static XlsxReadResult ReadWorkbooks(
            string root,
            ConfigSetProfile set,
            ConfigSchema schema)
        {
            return ReadWorkbooks(root, set, schema, null);
        }

        private static XlsxReadResult ReadWorkbooks(
            string root,
            ConfigSetProfile set,
            ConfigSchema schema,
            IReadOnlyDictionary<string, byte[]> workbookOverrides)
        {
            return ReadWorkbooks(
                set,
                schema,
                workbook =>
                {
                    string path = ConfigPathGuard.NormalizeRelativePath(workbook.Path);
                    if (workbookOverrides != null &&
                        workbookOverrides.TryGetValue(path, out byte[] content))
                    {
                        return new MemoryStream(content, false);
                    }

                    return File.OpenRead(ConfigPathGuard.ResolveInside(root, path));
                },
                workbook => workbook.Path);
        }

        private static XlsxReadResult ReadWorkbooks(
            ConfigSetProfile set,
            ConfigSchema schema,
            Func<ConfigWorkbookProfile, string> pathResolver,
            Func<ConfigWorkbookProfile, string> workbookNameResolver)
        {
            return ReadWorkbooks(
                set,
                schema,
                workbook => File.OpenRead(pathResolver(workbook)),
                workbookNameResolver);
        }

        private static XlsxReadResult ReadWorkbooks(
            ConfigSetProfile set,
            ConfigSchema schema,
            Func<ConfigWorkbookProfile, Stream> streamResolver,
            Func<ConfigWorkbookProfile, string> workbookNameResolver)
        {
            ValidateWorkbookOwnership(set, schema);
            var properties = new Dictionary<string, ConfigNode>(StringComparer.Ordinal);
            var sourceMap = new List<XlsxSourceMapEntry>();
            foreach (ConfigWorkbookProfile workbook in set.Workbooks)
            {
                using (Stream stream = streamResolver(workbook))
                {
                    XlsxReadResult read = new XlsxConfigSourceReader(
                        schema,
                        null,
                        workbook.Tables,
                        set.UsesMacroEnabledWorkbooks).ReadWithSourceMap(
                            stream,
                            new ConfigReadContext(set.ConfigSetId, schema.SchemaId, schema.SchemaVersion),
                            workbookNameResolver(workbook));
                    foreach (ConfigProperty property in read.Document.Root.Properties)
                    {
                        if (properties.ContainsKey(property.Name))
                        {
                            throw new InvalidDataException("Table has multiple workbook owners: " + property.Name);
                        }

                        properties.Add(property.Name, property.Value);
                    }

                    sourceMap.AddRange(read.SourceMap);
                }
            }

            var ordered = new List<ConfigProperty>();
            foreach (ConfigSchemaProperty property in schema.Root.Properties)
            {
                if (properties.TryGetValue(property.Name, out ConfigNode value))
                {
                    ordered.Add(new ConfigProperty(property.Name, value));
                }
            }

            if (ordered.Count != properties.Count)
            {
                throw new InvalidDataException("Workbook produced a table not declared by the schema.");
            }

            return new XlsxReadResult(
                new ConfigDocument(set.ConfigSetId, schema.SchemaId, schema.SchemaVersion, new ConfigObjectNode(ordered)),
                string.Empty,
                sourceMap);
        }

        private static string CandidateWorkbookName(
            ConfigWorkbookProfile workbook,
            ConfigSetProfile set)
        {
            string extension = set.UsesMacroEnabledWorkbooks ? ".xlsm" : ".xlsx";
            return Path.GetFileNameWithoutExtension(workbook.Path) +
                   ".candidate" +
                   extension;
        }

        private static string ResolveUpgradeSourceWorkbook(
            string root,
            ConfigSetProfile currentSet,
            ConfigWorkbookProfile nextWorkbook)
        {
            string direct = ConfigPathGuard.ResolveInside(root, nextWorkbook.Path);
            if (File.Exists(direct))
            {
                return direct;
            }

            ConfigWorkbookProfile byTables = currentSet.Workbooks.SingleOrDefault(workbook =>
                workbook.Tables.Count == nextWorkbook.Tables.Count &&
                workbook.Tables.All(nextWorkbook.Tables.Contains));
            if (byTables != null)
            {
                string fallback = ConfigPathGuard.ResolveInside(root, byTables.Path);
                if (File.Exists(fallback))
                {
                    return fallback;
                }
            }

            bool overlapsCurrentWorkbook = currentSet.Workbooks.Any(workbook =>
                workbook.Tables.Any(nextWorkbook.Tables.Contains));
            if (!overlapsCurrentWorkbook)
            {
                return null;
            }

            throw new InvalidDataException(
                "CONFIG_WORKBOOK_SOURCE_MIGRATION_REQUIRED: " + nextWorkbook.Path);
        }

        private static void ValidateWorkbookOwnership(
            ConfigSetProfile set,
            ConfigSchema schema)
        {
            var declared = new HashSet<string>(
                set.Workbooks.SelectMany(workbook => workbook.Tables),
                StringComparer.Ordinal);
            var required = new HashSet<string>(
                schema.Root.Properties
                    .Where(property => property.Schema.Type == ConfigSchemaType.Array &&
                                       !string.IsNullOrEmpty(property.Schema.Sheet) &&
                                       property.Schema.Items?.Type == ConfigSchemaType.Object)
                    .Select(property => property.Name),
                StringComparer.Ordinal);
            if (!declared.SetEquals(required))
            {
                string missing = string.Join(",", required.Except(declared).OrderBy(value => value));
                string unknown = string.Join(",", declared.Except(required).OrderBy(value => value));
                throw new InvalidDataException(
                    "CONFIG_WORKBOOK_OWNERSHIP_INCOMPLETE missing=[" + missing +
                    "] unknown=[" + unknown + "]");
            }
        }

        private static void ValidateAssets(
            ConfigSchemaNode schema,
            ConfigNode value,
            string path,
            ConfigDocument document,
            IConfigAssetResolver resolver,
            List<ConfigDiagnostic> diagnostics)
        {
            if (!string.IsNullOrEmpty(schema.AssetType) && value is ConfigStringNode contentId)
            {
                if (resolver == null)
                {
                    diagnostics.Add(new ConfigDiagnostic(
                        "CONFIG_ASSET_RESOLVER_REQUIRED",
                        ConfigDiagnosticSeverity.Error,
                        "An asset resolver is required for contentId '" + contentId.Value + "'.",
                        document.ConfigSetId,
                        path));
                }
                else
                {
                    ConfigDiagnostic result = resolver.Validate(
                        document.ConfigSetId,
                        path,
                        contentId.Value,
                        schema.AssetType);
                    if (result != null)
                    {
                        diagnostics.Add(result);
                    }
                }
            }

            if (schema.Type == ConfigSchemaType.Object && value is ConfigObjectNode objectValue)
            {
                foreach (ConfigSchemaProperty property in schema.Properties)
                {
                    if (objectValue.TryGetValue(property.Name, out ConfigNode child))
                    {
                        ValidateAssets(property.Schema, child, path + "." + property.Name, document, resolver, diagnostics);
                    }
                }
            }
            else if (schema.Type == ConfigSchemaType.Array && value is ConfigArrayNode array)
            {
                for (int index = 0; index < array.Items.Count; index++)
                {
                    ValidateAssets(schema.Items, array.Items[index], path + "[" + index + "]", document, resolver, diagnostics);
                }
            }
        }

        private static void ThrowIfErrors(IEnumerable<ConfigDiagnostic> diagnostics)
        {
            List<ConfigDiagnostic> errors = diagnostics
                .Where(value => value.Severity == ConfigDiagnosticSeverity.Error)
                .ToList();
            if (errors.Count != 0)
            {
                throw new ConfigPipelineValidationException(errors);
            }
        }

        private static List<ConfigDiagnostic> EnrichErrorDiagnostics(
            IEnumerable<ConfigDiagnostic> diagnostics,
            IReadOnlyList<XlsxSourceMapEntry> sourceMap)
        {
            var enriched = new List<ConfigDiagnostic>();
            IReadOnlyList<XlsxSourceMapEntry> available =
                sourceMap ?? Array.Empty<XlsxSourceMapEntry>();
            foreach (ConfigDiagnostic diagnostic in diagnostics)
            {
                if (diagnostic.Severity != ConfigDiagnosticSeverity.Error ||
                    diagnostic.SourceLocation != null)
                {
                    enriched.Add(diagnostic);
                    continue;
                }

                ConfigSourceLocation source = FindSourceLocation(
                    diagnostic.FieldPath,
                    available);
                enriched.Add(source == null
                    ? diagnostic
                    : new ConfigDiagnostic(
                        diagnostic.Code,
                        diagnostic.Severity,
                        diagnostic.Message,
                        diagnostic.ConfigSetId,
                        diagnostic.FieldPath,
                        source));
            }

            return enriched;
        }

        private static ConfigSourceLocation FindSourceLocation(
            string fieldPath,
            IReadOnlyList<XlsxSourceMapEntry> sourceMap)
        {
            string[] fieldSegments = ParseFieldPath(fieldPath);
            if (fieldSegments.Length == 0)
            {
                return null;
            }

            var nearest = new List<XlsxSourceMapEntry>();
            int bestRecordDepth = 0;
            int bestCommonPrefix = 0;
            foreach (XlsxSourceMapEntry candidate in sourceMap)
            {
                string[] sourceSegments = ParseFieldPath(candidate.JsonPath);
                if (sourceSegments.Length == 0)
                {
                    continue;
                }

                int commonPrefix = 0;
                int sharedLength = Math.Min(fieldSegments.Length, sourceSegments.Length);
                while (commonPrefix < sharedLength &&
                       string.Equals(
                           fieldSegments[commonPrefix],
                           sourceSegments[commonPrefix],
                           StringComparison.Ordinal))
                {
                    commonPrefix++;
                }

                if (commonPrefix == fieldSegments.Length &&
                    commonPrefix == sourceSegments.Length)
                {
                    return new ConfigSourceLocation(
                        candidate.Workbook,
                        candidate.Sheet,
                        candidate.Row,
                        candidate.Column);
                }

                int recordDepth = RecordDepth(sourceSegments);
                if (recordDepth == 0 ||
                    recordDepth > fieldSegments.Length ||
                    !HasPrefix(fieldSegments, sourceSegments, recordDepth))
                {
                    continue;
                }

                if (recordDepth > bestRecordDepth ||
                    (recordDepth == bestRecordDepth && commonPrefix > bestCommonPrefix))
                {
                    nearest.Clear();
                    nearest.Add(candidate);
                    bestRecordDepth = recordDepth;
                    bestCommonPrefix = commonPrefix;
                }
                else if (recordDepth == bestRecordDepth &&
                         commonPrefix == bestCommonPrefix)
                {
                    nearest.Add(candidate);
                }
            }

            if (nearest.Count == 0)
            {
                return null;
            }

            XlsxSourceMapEntry first = nearest[0];
            if (nearest.Any(candidate =>
                    !string.Equals(candidate.Workbook, first.Workbook, StringComparison.Ordinal) ||
                    !string.Equals(candidate.Sheet, first.Sheet, StringComparison.Ordinal) ||
                    candidate.Row != first.Row))
            {
                return null;
            }

            return new ConfigSourceLocation(
                first.Workbook,
                first.Sheet,
                first.Row,
                null);
        }

        private static int RecordDepth(IReadOnlyList<string> segments)
        {
            for (int index = segments.Count - 1; index >= 0; index--)
            {
                if (IsArrayIndex(segments[index]))
                {
                    return index + 1;
                }
            }

            return 0;
        }

        private static bool HasPrefix(
            IReadOnlyList<string> value,
            IReadOnlyList<string> prefix,
            int length)
        {
            for (int index = 0; index < length; index++)
            {
                if (!string.Equals(value[index], prefix[index], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsArrayIndex(string segment)
        {
            if (string.IsNullOrEmpty(segment))
            {
                return false;
            }

            for (int index = 0; index < segment.Length; index++)
            {
                if (segment[index] < '0' || segment[index] > '9')
                {
                    return false;
                }
            }

            return true;
        }

        private static string[] ParseFieldPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return Array.Empty<string>();
            }

            if (path[0] == '/')
            {
                return ParseJsonPointer(path.Substring(1));
            }

            if (path[0] != '$')
            {
                return Array.Empty<string>();
            }

            if (path.StartsWith("$/", StringComparison.Ordinal))
            {
                return ParseJsonPointer(path.Substring(2));
            }

            var segments = new List<string>();
            int index = 1;
            while (index < path.Length)
            {
                if (path[index] == '.')
                {
                    index++;
                    continue;
                }

                if (path[index] == '[')
                {
                    int end = path.IndexOf(']', index + 1);
                    if (end < 0)
                    {
                        return Array.Empty<string>();
                    }

                    string segment = path.Substring(index + 1, end - index - 1);
                    if (segment.Length >= 2 &&
                        ((segment[0] == '\'' && segment[segment.Length - 1] == '\'') ||
                         (segment[0] == '"' && segment[segment.Length - 1] == '"')))
                    {
                        segment = segment.Substring(1, segment.Length - 2);
                    }

                    if (segment.Length == 0)
                    {
                        return Array.Empty<string>();
                    }

                    segments.Add(segment);
                    index = end + 1;
                    continue;
                }

                int start = index;
                while (index < path.Length && path[index] != '.' && path[index] != '[')
                {
                    index++;
                }

                if (index == start)
                {
                    return Array.Empty<string>();
                }

                segments.Add(path.Substring(start, index - start));
            }

            return segments.ToArray();
        }

        private static string[] ParseJsonPointer(string pointer)
        {
            string[] encoded = pointer.Split(new[] { '/' }, StringSplitOptions.None);
            var decoded = new string[encoded.Length];
            for (int index = 0; index < encoded.Length; index++)
            {
                if (!TryDecodePointerSegment(encoded[index], out decoded[index]))
                {
                    return Array.Empty<string>();
                }
            }

            return decoded;
        }

        private static bool TryDecodePointerSegment(string encoded, out string decoded)
        {
            var result = new System.Text.StringBuilder(encoded.Length);
            for (int index = 0; index < encoded.Length; index++)
            {
                char value = encoded[index];
                if (value != '~')
                {
                    result.Append(value);
                    continue;
                }

                if (index + 1 >= encoded.Length)
                {
                    decoded = null;
                    return false;
                }

                char escape = encoded[++index];
                if (escape == '0')
                {
                    result.Append('~');
                }
                else if (escape == '1')
                {
                    result.Append('/');
                }
                else
                {
                    decoded = null;
                    return false;
                }
            }

            decoded = result.ToString();
            return true;
        }

        private static void EnsureUniqueArtifacts(IEnumerable<ConfigArtifact> artifacts)
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (ConfigArtifact artifact in artifacts)
            {
                if (!paths.Add(artifact.RelativePath))
                {
                    throw new InvalidDataException("Multiple targets produce artifact: " + artifact.RelativePath);
                }
            }
        }

        internal static void AddRequiredUnityMetas(
            string projectRoot,
            string configSetId,
            List<ConfigArtifact> artifacts)
        {
            var directoryPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (ConfigArtifact artifact in artifacts)
            {
                string path = ConfigPathGuard.NormalizeRelativePath(artifact.RelativePath);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                    path.EndsWith(".meta", StringComparison.Ordinal))
                {
                    continue;
                }

                string directory = Path.GetDirectoryName(path)?.Replace('\\', '/');
                while (!string.IsNullOrEmpty(directory) &&
                       !string.Equals(directory, "Assets", StringComparison.Ordinal))
                {
                    directoryPaths.Add(directory);
                    directory = Path.GetDirectoryName(directory)?.Replace('\\', '/');
                }
            }

            foreach (string directoryPath in directoryPaths.OrderBy(value => value, StringComparer.Ordinal))
            {
                AddUnityMeta(projectRoot, configSetId, artifacts, directoryPath, true);
            }

            foreach (ConfigArtifact artifact in artifacts.ToList())
            {
                string path = ConfigPathGuard.NormalizeRelativePath(artifact.RelativePath);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                    path.EndsWith(".meta", StringComparison.Ordinal))
                {
                    continue;
                }

                AddUnityMeta(projectRoot, configSetId, artifacts, path, false);
            }
        }

        private static void AddUnityMeta(
            string projectRoot,
            string configSetId,
            List<ConfigArtifact> artifacts,
            string assetPath,
            bool isDirectory)
        {
            string metaPath = assetPath + ".meta";
            if (File.Exists(ConfigPathGuard.ResolveInside(projectRoot, metaPath)) ||
                artifacts.Any(value => value.RelativePath == metaPath))
            {
                return;
            }

            string identity = isDirectory
                ? "unity-directory:" + assetPath
                : configSetId + ":" + assetPath;
            string guid = ConfigHash.Sha256(
                System.Text.Encoding.UTF8.GetBytes(identity)).Substring(0, 32);
            string importer = !isDirectory && assetPath.EndsWith(".cs", StringComparison.Ordinal)
                ? "MonoImporter:\n  externalObjects: {}\n  serializedVersion: 2\n  defaultReferences: []\n  executionOrder: 0\n  icon: {instanceID: 0}\n"
                : "DefaultImporter:\n  externalObjects: {}\n";
            string folderAsset = isDirectory ? "folderAsset: yes\n" : string.Empty;
            string content = "fileFormatVersion: 2\nguid: " + guid + "\n" + folderAsset + importer +
                             "  userData: \n  assetBundleName: \n  assetBundleVariant:\n";
            artifacts.Add(new ConfigArtifact(
                metaPath,
                new System.Text.UTF8Encoding(false).GetBytes(content)));
        }
    }
}
