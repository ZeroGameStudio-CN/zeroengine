using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ZeroEngine.ProjectAtlas
{
    public static partial class ProjectAtlasCatalogLoader
    {
        private static T ReadStrict<T>(string path)
        {
            JObject token = ReadJObjectStrict(path);
            var serializer = JsonSerializer.Create(new JsonSerializerSettings
            {
                MissingMemberHandling = MissingMemberHandling.Error,
                DateParseHandling = DateParseHandling.None
            });
            return token.ToObject<T>(serializer);
        }

        private static JObject ReadJObjectStrict(string path)
        {
            string json = File.ReadAllText(path);
            JToken token = JToken.Parse(json, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                LineInfoHandling = LineInfoHandling.Load
            });
            if (!(token is JObject result))
                throw new JsonException("JSON 根必须是对象：" + path);
            return result;
        }

        private static string NormalizeRoot(string projectRoot)
        {
            if (string.IsNullOrWhiteSpace(projectRoot))
                return string.Empty;
            try
            {
                return Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string MakeRelativePath(string root, string path)
        {
            string rootUriText = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var rootUri = new Uri(rootUriText);
            var pathUri = new Uri(path);
            return Uri.UnescapeDataString(rootUri.MakeRelativeUri(pathUri).ToString()).Replace('\\', '/');
        }

        private static void ValidateStableId(
            string value,
            string field,
            string sourcePath,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            if (!StableIdPattern.IsMatch(Trim(value)))
                diagnostics.Add(Error("invalid-stable-id", field + " 必须是小写稳定 ID：" + value, sourcePath, field));
        }

        private static void ValidateStableExtensionId(
            string value,
            string field,
            string source,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            if (!StableIdPattern.IsMatch(Trim(value)))
                diagnostics.Add(Error("invalid-extension-id", source + " 的 " + field + " 无效：" + value));
        }

        private static void RequireText(
            string value,
            string field,
            string sourcePath,
            ICollection<ProjectAtlasDiagnostic> diagnostics)
        {
            if (string.IsNullOrWhiteSpace(value))
                diagnostics.Add(Error("missing-required-text", field + " 不能为空。", sourcePath, field));
        }

        private static string Trim(string value)
        {
            return (value ?? string.Empty).Trim();
        }

        private static string[] Clean(IEnumerable<string> values)
        {
            return (values ?? Array.Empty<string>())
                .Select(Trim)
                .Where(value => !string.IsNullOrEmpty(value))
                .ToArray();
        }

        private static ProjectAtlasDiagnostic Error(string code, string message, string sourcePath = null, string fieldPath = null)
        {
            return new ProjectAtlasDiagnostic(ProjectAtlasDiagnosticSeverity.Error, code, message, sourcePath, fieldPath);
        }

        private static ProjectAtlasDiagnostic Warning(string code, string message, string sourcePath = null, string fieldPath = null)
        {
            return new ProjectAtlasDiagnostic(ProjectAtlasDiagnosticSeverity.Warning, code, message, sourcePath, fieldPath);
        }

        [Serializable]
        private sealed class RootData
        {
            public int schemaVersion;
            public ProjectData project;
            public string[] sources;
            public string[] sourceDirectories;
            public CoverageExclusionData[] coverageExclusions;
        }

        [Serializable]
        private sealed class ProjectData
        {
            public string id;
            public string displayName;
            public string summary;
            public string rootAgentRule;
        }

        [Serializable]
        private sealed class CoverageExclusionData
        {
            public string kind;
            public string target;
            public string reason;
        }

        [Serializable]
        private sealed class FragmentData
        {
            public int schemaVersion;
            public ReferenceData[] references;
            public SystemData[] systems;
            public ContributionData[] contributions;
        }

        // Append-only module routing: cannot override system ownership, boundaries or policy.
        [Serializable]
        private sealed class ContributionData
        {
            public string id;
            public string systemId;
            public string[] entryRefs;
            public string[] structureRefs;
            public string[] verificationRefs;
            public string[] dataFlow;
        }

        [Serializable]
        private sealed class ReferenceData
        {
            public string id;
            public string kind;
            public string target;
            public string displayName;
            public bool required;
            public string coverageOwnerSystemId;
        }

        [Serializable]
        private sealed class SystemData
        {
            public string id;
            public string displayName;
            public string summary;
            public string category;
            public int order;
            public string[] keywords;
            public string[] ownerRoles;
            public string lifecycle;
            public string ownership;
            public TeamData team;
            public ProgramData program;
            public AgentData agent;
            public RelationData[] relations;
        }

        [Serializable]
        private sealed class TeamData
        {
            public string purpose;
            public string[] audiences;
            public string[] workflows;
            public string configurationMode;
            public string configurationReason;
            public string[] configurationRefs;
            public string[] diagnosticRefs;
        }

        [Serializable]
        private sealed class ProgramData
        {
            public string[] entryRefs;
            public string[] structureRefs;
            public string[] dataFlow;
            public string[] verificationRefs;
        }

        [Serializable]
        private sealed class AgentData
        {
            public string[] readFirstRefs;
            public string changeBoundary;
            public string[] verificationRefs;
            public string[] updateTriggers;
        }

        [Serializable]
        private sealed class RelationData
        {
            public string kind;
            public string targetSystemId;
        }
    }
}
