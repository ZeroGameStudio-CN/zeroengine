using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZGS.DataToolkit.Editor
{
    public sealed class DataToolkitAssetEntry
    {
        private long? cachedFileSizeBytes;

        public DataToolkitAssetEntry(string guid, string assetPath, Type assetType, string relativeFolder)
        {
            Guid = guid ?? string.Empty;
            AssetPath = assetPath ?? string.Empty;
            AssetType = assetType;
            TypeId = assetType?.AssemblyQualifiedName ?? string.Empty;
            TypeName = assetType?.Name ?? string.Empty;
            FileName = string.IsNullOrEmpty(AssetPath) ? string.Empty : Path.GetFileNameWithoutExtension(AssetPath);
            RelativeFolder = relativeFolder ?? string.Empty;
            NormalizedSearchText = (FileName + " " + TypeName + " " + RelativeFolder + " " + AssetPath).ToLowerInvariant();
        }

        public string Guid { get; }
        public string AssetPath { get; }
        public string FileName { get; }
        public string RelativeFolder { get; }
        public Type AssetType { get; }
        public string TypeId { get; }
        public string TypeName { get; }
        public string NormalizedSearchText { get; }

        public long GetFileSizeBytes()
        {
            if (cachedFileSizeBytes.HasValue)
                return cachedFileSizeBytes.Value;

            long size = DataToolkitInspectorResolver.GetAssetFileSize(AssetPath);
            cachedFileSizeBytes = size;
            return size;
        }
    }

    public sealed class DataToolkitTypeEntry
    {
        public DataToolkitTypeEntry(Type type)
        {
            Type = type ?? throw new ArgumentNullException(nameof(type));
            TypeId = type.AssemblyQualifiedName ?? type.FullName ?? type.Name;
            DisplayName = type.Name;
            Category = ResolveCategory(type);
            NormalizedSearchText = (DisplayName + " " + Category + " " + (type.FullName ?? string.Empty)).ToLowerInvariant();
        }

        public Type Type { get; }
        public string TypeId { get; }
        public string DisplayName { get; }
        public string Category { get; }
        public string NormalizedSearchText { get; }
        public int? AssetCount { get; internal set; }
        public bool IsCountLoaded => AssetCount.HasValue;

        private static string ResolveCategory(Type type)
        {
            string ns = type.Namespace;
            if (string.IsNullOrWhiteSpace(ns))
                return "General";

            string[] parts = ns.Split('.');
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                string part = parts[i];
                if (string.IsNullOrEmpty(part) ||
                    string.Equals(part, "Data", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(part, "Runtime", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(part, "Config", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(part, "Configs", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(part, "POB", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(part, "ZGS", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return part;
            }

            return parts[parts.Length - 1];
        }
    }

    public enum DataToolkitGlobalSearchKind
    {
        Type = 0,
        Asset = 1
    }

    public sealed class DataToolkitGlobalSearchResult
    {
        public DataToolkitGlobalSearchResult(
            DataToolkitGlobalSearchKind kind,
            DataToolkitTypeEntry typeEntry,
            DataToolkitAssetEntry assetEntry,
            int score,
            bool isFavorited,
            bool isRecent)
        {
            Kind = kind;
            TypeEntry = typeEntry;
            AssetEntry = assetEntry;
            Score = score;
            IsFavorited = isFavorited;
            IsRecent = isRecent;
        }

        public DataToolkitGlobalSearchKind Kind { get; }
        public DataToolkitTypeEntry TypeEntry { get; }
        public DataToolkitAssetEntry AssetEntry { get; }
        public int Score { get; }
        public bool IsFavorited { get; }
        public bool IsRecent { get; }
    }

    /// <summary>
    /// Lightweight metadata index for Data Manager 3.0.
    /// Discovers manageable types and asset paths without loading ScriptableObjects,
    /// warms per-type counts with bounded per-frame budget, and invalidates incrementally
    /// via <see cref="DataToolkitAssetPostprocessor"/>.
    /// </summary>
    public sealed class DataToolkitAssetIndex : IDisposable
    {
        private const double WarmupFrameBudgetMs = 4.0;
        private const int MaxDirectSubAssetInspectCount = 16;
        private const long MaxDirectSubAssetInspectBytes = 512 * 1024;

        private static readonly HashSet<string> IgnoredNonScriptableObjectExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".meta", ".cs", ".js", ".boo", ".shader", ".hlsl", ".cginc", ".compute",
            ".shadergraph", ".shadersubgraph", ".vfx", ".uss", ".uxml", ".tss",
            ".json", ".txt", ".md", ".xml", ".csv", ".yaml", ".yml", ".ini", ".cfg",
            ".png", ".jpg", ".jpeg", ".tga", ".psd", ".exr", ".hdr", ".bmp", ".gif", ".tif", ".tiff", ".svg", ".webp",
            ".fbx", ".obj", ".blend", ".dae", ".3ds", ".max", ".glb", ".gltf",
            ".prefab", ".unity", ".mat", ".physicmaterial", ".physicsmaterial", ".physicsmaterial2d",
            ".anim", ".controller", ".overridecontroller", ".mask", ".avatar",
            ".wav", ".mp3", ".ogg", ".aiff", ".aif", ".flac", ".mixer",
            ".mp4", ".mov", ".webm", ".avi",
            ".ttf", ".otf", ".fontsettings",
            ".asmdef", ".asmref", ".dll", ".so", ".dylib", ".a", ".bundle", ".zip", ".tgz", ".pdf",
            ".lighting", ".rendertexture", ".cubemap", ".flare", ".terrainlayer", ".brush",
            ".preset", ".spriteatlas", ".spriteatlasv2"
        };

        private readonly DataToolkitProjectSettings settings;
        private readonly List<DataToolkitTypeEntry> types = new();
        private readonly Dictionary<Type, DataToolkitTypeEntry> typeByClrType = new();
        private readonly Dictionary<string, DataToolkitTypeEntry> typeById = new(StringComparer.Ordinal);
        private readonly Dictionary<Type, DataToolkitAssetEntry[]> assetsByType = new();
        private readonly Dictionary<string, HashSet<Type>> typesByAssetPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DataToolkitAssetEntry> mainAssetByGuid = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DataToolkitAssetEntry> assetByGuid = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<Type> pendingWarmupTypes = new();
        private readonly Stopwatch warmupStopwatch = new();

        private bool isWarming;
        private bool disposed;

        public DataToolkitAssetIndex(DataToolkitProjectSettings settings)
        {
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            DataToolkitAssetPostprocessor.AssetsChanged += OnAssetsChanged;
            RebuildTypes(clearDiscoveryCaches: false);
        }

        public event Action IndexUpdated;
        public event Action<IReadOnlyCollection<Type>> AffectedTypesChanged;
        public event Action CountsUpdated;

        public DataToolkitProjectSettings Settings => settings;
        public IReadOnlyList<DataToolkitTypeEntry> Types => types;
        public int WarmedTypeCount => assetsByType.Count;
        public bool IsWarmupComplete => types.Count == 0 || assetsByType.Count >= types.Count;

        public int TotalCountedAssets
        {
            get
            {
                int total = 0;
                for (int i = 0; i < types.Count; i++)
                {
                    if (types[i].AssetCount.HasValue)
                        total += types[i].AssetCount.Value;
                }
                return total;
            }
        }

        public void RefreshAll(bool clearDiscoveryCaches = true)
        {
            if (disposed)
                return;

            if (clearDiscoveryCaches)
            {
                ManageableDataTypeDiscovery.ClearCache();
                AssetDiscoveryService.ClearCaches();
            }

            RebuildTypes(clearDiscoveryCaches: false);
            AffectedTypesChanged?.Invoke(null);
            IndexUpdated?.Invoke();
        }

        public DataToolkitTypeEntry FindType(Type type)
        {
            return type != null && typeByClrType.TryGetValue(type, out var entry) ? entry : null;
        }

        public DataToolkitTypeEntry FindTypeById(string typeId)
        {
            if (string.IsNullOrWhiteSpace(typeId))
                return null;
            if (typeById.TryGetValue(typeId.Trim(), out var exact))
                return exact;

            // Support short name or full name fallback when AssemblyQualifiedName version shifts.
            string target = typeId.Trim();
            int commaIdx = target.IndexOf(',');
            string fullName = commaIdx > 0 ? target.Substring(0, commaIdx).Trim() : target;
            for (int i = 0; i < types.Count; i++)
            {
                var candidate = types[i];
                if (string.Equals(candidate.Type.FullName, fullName, StringComparison.Ordinal) ||
                    string.Equals(candidate.Type.Name, fullName, StringComparison.Ordinal))
                {
                    return candidate;
                }
            }

            return null;
        }

        public IReadOnlyList<DataToolkitAssetEntry> GetAssetsForType(Type type)
        {
            if (type == null || !typeByClrType.ContainsKey(type))
                return Array.Empty<DataToolkitAssetEntry>();

            if (assetsByType.TryGetValue(type, out var cached))
                return cached;

            return IndexTypeImmediate(type);
        }

        public int GetAssetCount(Type type, bool computeIfMissing = false)
        {
            if (type == null || !typeByClrType.TryGetValue(type, out var entry))
                return 0;

            if (entry.AssetCount.HasValue)
                return entry.AssetCount.Value;

            if (!computeIfMissing)
                return -1;

            return IndexTypeImmediate(type).Length;
        }

        private DataToolkitAssetEntry FindAssetByGuidInternal(string guid, Type preferredType, bool allowSubAssetFallback)
        {
            if (string.IsNullOrWhiteSpace(guid))
                return null;

            string trimmedGuid = guid.Trim();
            if (preferredType != null)
            {
                if (!typeByClrType.ContainsKey(preferredType))
                    return null;

                var entries = GetAssetsForType(preferredType);
                for (int i = 0; i < entries.Count; i++)
                {
                    if (string.Equals(entries[i].Guid, trimmedGuid, StringComparison.OrdinalIgnoreCase))
                        return entries[i];
                }

                // When an explicit preferredType is requested, never silently return an incompatible type.
                return null;
            }

            if (mainAssetByGuid.TryGetValue(trimmedGuid, out var cachedMain))
                return cachedMain;

            string path = AssetDatabase.GUIDToAssetPath(trimmedGuid);
            if (string.IsNullOrEmpty(path) || !IsPathInScope(path))
                return null;

            Type mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
            if (mainType != null)
            {
                // Prefer exact main type match first, then base manageable types.
                if (typeByClrType.ContainsKey(mainType))
                {
                    var exactEntries = GetAssetsForType(mainType);
                    for (int j = 0; j < exactEntries.Count; j++)
                    {
                        if (string.Equals(exactEntries[j].Guid, trimmedGuid, StringComparison.OrdinalIgnoreCase))
                            return exactEntries[j];
                    }
                }

                for (int i = 0; i < types.Count; i++)
                {
                    Type manageableType = types[i].Type;
                    if (manageableType != mainType && manageableType.IsAssignableFrom(mainType))
                    {
                        var entries = GetAssetsForType(manageableType);
                        for (int j = 0; j < entries.Count; j++)
                        {
                            if (string.Equals(entries[j].Guid, trimmedGuid, StringComparison.OrdinalIgnoreCase))
                                return entries[j];
                        }
                    }
                }
            }

            if (allowSubAssetFallback && assetByGuid.TryGetValue(trimmedGuid, out var cachedFallback))
                return cachedFallback;

            return null;
        }

        public DataToolkitAssetEntry FindAssetByGuid(string guid, Type preferredType = null)
        {
            return FindAssetByGuidInternal(guid, preferredType, allowSubAssetFallback: false);
        }

        public DataToolkitAssetEntry FindAssetByPath(string assetPath, Type preferredType = null)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return null;

            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            if (!string.IsNullOrEmpty(guid))
                return FindAssetByGuid(guid, preferredType);

            if (preferredType != null)
            {
                var entries = GetAssetsForType(preferredType);
                for (int i = 0; i < entries.Count; i++)
                {
                    if (string.Equals(entries[i].AssetPath, assetPath, StringComparison.OrdinalIgnoreCase))
                        return entries[i];
                }
            }

            return null;
        }

        public IReadOnlyList<DataToolkitAssetEntry> ResolveEntriesForGuids(IEnumerable<string> guids)
        {
            if (guids == null)
                return Array.Empty<DataToolkitAssetEntry>();

            var result = new List<DataToolkitAssetEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string guid in guids)
            {
                if (string.IsNullOrWhiteSpace(guid) || !seen.Add(guid))
                    continue;
                var entry = FindAssetByGuid(guid);
                if (entry != null)
                    result.Add(entry);
            }

            return result;
        }

        public void EnsureAllTypesIndexedSync()
        {
            bool changed = false;
            for (int i = 0; i < types.Count; i++)
            {
                var type = types[i].Type;
                if (!assetsByType.ContainsKey(type))
                {
                    IndexTypeImmediate(type);
                    changed = true;
                }
            }

            StopWarmup();
            if (changed)
                CountsUpdated?.Invoke();
        }

        public List<DataToolkitGlobalSearchResult> SearchGlobal(
            string query,
            IReadOnlyCollection<string> favoritedGuids,
            IReadOnlyList<string> recentGuids,
            int maxResults = 60,
            bool warmMissingTypes = true,
            IReadOnlyList<DataToolkitAssetEntry> recentEntries = null)
        {
            if (warmMissingTypes && !IsWarmupComplete)
                WarmBatch(budgetMs: 12.0);

            var results = new List<DataToolkitGlobalSearchResult>();
            string normalized = (query ?? string.Empty).Trim().ToLowerInvariant();
            string[] tokens = string.IsNullOrEmpty(normalized)
                ? Array.Empty<string>()
                : normalized.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

            var favSet = favoritedGuids != null && favoritedGuids.Count > 0
                ? new HashSet<string>(favoritedGuids, StringComparer.OrdinalIgnoreCase)
                : null;
            var recentRanksByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var recentRanksByGuid = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (recentEntries != null)
            {
                for (int i = 0; i < recentEntries.Count; i++)
                {
                    var rec = recentEntries[i];
                    if (rec == null || string.IsNullOrEmpty(rec.Guid))
                        continue;
                    string key = rec.Guid + "|" + rec.TypeId;
                    if (!recentRanksByKey.ContainsKey(key))
                        recentRanksByKey[key] = i;
                }
            }
            else if (recentGuids != null)
            {
                for (int i = 0; i < recentGuids.Count; i++)
                {
                    if (!string.IsNullOrEmpty(recentGuids[i]) && !recentRanksByGuid.ContainsKey(recentGuids[i]))
                        recentRanksByGuid[recentGuids[i]] = i;
                }
            }

            if (tokens.Length == 0)
            {
                // Empty query: show recent (preserving exact visited sub-asset type) + favorited assets first, then top types.
                var emittedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (recentEntries != null)
                {
                    for (int i = 0; i < recentEntries.Count && results.Count < 10; i++)
                    {
                        var entry = recentEntries[i];
                        if (entry == null || string.IsNullOrEmpty(entry.Guid))
                            continue;
                        string key = entry.Guid + "|" + entry.TypeId;
                        if (!emittedKeys.Add(key))
                            continue;
                        bool isFav = favSet != null &&
                                     favSet.Contains(entry.Guid) &&
                                     mainAssetByGuid.TryGetValue(entry.Guid, out var mainRec) &&
                                     mainRec.AssetType == entry.AssetType;
                        results.Add(new DataToolkitGlobalSearchResult(
                            DataToolkitGlobalSearchKind.Asset,
                            FindType(entry.AssetType),
                            entry,
                            500 - i * 5 + (isFav ? 20 : 0),
                            isFav,
                            isRecent: true));
                    }
                }
                else if (recentGuids != null)
                {
                    for (int i = 0; i < recentGuids.Count && results.Count < 10; i++)
                    {
                        var entry = FindAssetByGuid(recentGuids[i]);
                        if (entry != null)
                        {
                            string key = entry.Guid + "|" + entry.TypeId;
                            if (!emittedKeys.Add(key))
                                continue;
                            bool isFav = favSet != null && favSet.Contains(entry.Guid);
                            results.Add(new DataToolkitGlobalSearchResult(
                                DataToolkitGlobalSearchKind.Asset,
                                FindType(entry.AssetType),
                                entry,
                                500 - i * 5 + (isFav ? 20 : 0),
                                isFav,
                                isRecent: true));
                        }
                    }
                }

                if (favSet != null)
                {
                    foreach (string guid in favSet)
                    {
                        if (results.Count >= 18)
                            break;
                        var entry = FindAssetByGuid(guid);
                        if (entry == null)
                            continue;
                        string key = entry.Guid + "|" + entry.TypeId;
                        if (!emittedKeys.Add(key))
                            continue;
                        results.Add(new DataToolkitGlobalSearchResult(
                            DataToolkitGlobalSearchKind.Asset,
                            FindType(entry.AssetType),
                            entry,
                            360,
                            isFavorited: true,
                            isRecent: false));
                    }
                }

                for (int i = 0; i < types.Count && results.Count < maxResults; i++)
                {
                    results.Add(new DataToolkitGlobalSearchResult(
                        DataToolkitGlobalSearchKind.Type,
                        types[i],
                        null,
                        200 - Math.Min(i, 100),
                        isFavorited: false,
                        isRecent: false));
                }

                return results;
            }

            // 1. Score manageable types
            for (int i = 0; i < types.Count; i++)
            {
                var typeEntry = types[i];
                if (!MatchesAllTokens(typeEntry.NormalizedSearchText, tokens))
                    continue;

                int score = ScoreMatch(typeEntry.DisplayName, normalized) + 120;
                results.Add(new DataToolkitGlobalSearchResult(
                    DataToolkitGlobalSearchKind.Type,
                    typeEntry,
                    null,
                    score,
                    isFavorited: false,
                    isRecent: false));
            }

            // 2. Score all currently indexed assets
            foreach (var kvp in assetsByType)
            {
                var typeEntry = FindType(kvp.Key);
                var entries = kvp.Value;
                for (int i = 0; i < entries.Length; i++)
                {
                    var assetEntry = entries[i];
                    if (!MatchesAllTokens(assetEntry.NormalizedSearchText, tokens))
                        continue;

                    bool isFav = favSet != null &&
                                 favSet.Contains(assetEntry.Guid) &&
                                 (!mainAssetByGuid.TryGetValue(assetEntry.Guid, out var mainRec) || mainRec.AssetType == assetEntry.AssetType);
                    int recentIdx;
                    bool isRecent = recentEntries != null
                        ? recentRanksByKey.TryGetValue(assetEntry.Guid + "|" + assetEntry.TypeId, out recentIdx)
                        : recentRanksByGuid.TryGetValue(assetEntry.Guid, out recentIdx);
                    int score = ScoreMatch(assetEntry.FileName, normalized);
                    if (isFav) score += 35;
                    if (isRecent) score += Math.Max(5, 30 - recentIdx);

                    results.Add(new DataToolkitGlobalSearchResult(
                        DataToolkitGlobalSearchKind.Asset,
                        typeEntry,
                        assetEntry,
                        score,
                        isFav,
                        isRecent));
                }
            }

            results.Sort((a, b) =>
            {
                int cmp = b.Score.CompareTo(a.Score);
                if (cmp != 0) return cmp;
                string nameA = a.AssetEntry != null ? a.AssetEntry.FileName : a.TypeEntry.DisplayName;
                string nameB = b.AssetEntry != null ? b.AssetEntry.FileName : b.TypeEntry.DisplayName;
                return StringComparer.OrdinalIgnoreCase.Compare(nameA, nameB);
            });

            if (results.Count > maxResults)
                results.RemoveRange(maxResults, results.Count - maxResults);

            return results;
        }

        public bool IsPathInScope(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return false;

            string normalized = assetPath.Replace('\\', '/');
            bool inRoot = settings.SearchRoots.Count == 0
                ? normalized.Equals("Assets", StringComparison.OrdinalIgnoreCase) ||
                  normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                : settings.SearchRoots.Any(root =>
                    normalized.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                    normalized.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));

            if (!inRoot)
                return false;

            return !settings.ExcludedPaths.Any(excluded =>
                normalized.Equals(excluded, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(excluded + "/", StringComparison.OrdinalIgnoreCase));
        }

        public void StartWarmup()
        {
            if (disposed)
                return;

            pendingWarmupTypes.Clear();
            for (int i = 0; i < types.Count; i++)
            {
                var type = types[i].Type;
                if (!assetsByType.ContainsKey(type))
                    pendingWarmupTypes.Enqueue(type);
            }

            if (pendingWarmupTypes.Count == 0)
            {
                StopWarmup();
                return;
            }

            if (!isWarming)
            {
                isWarming = true;
                EditorApplication.update += OnWarmupUpdate;
            }
        }

        public void StopWarmup()
        {
            if (!isWarming)
                return;
            EditorApplication.update -= OnWarmupUpdate;
            isWarming = false;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            StopWarmup();
            DataToolkitAssetPostprocessor.AssetsChanged -= OnAssetsChanged;
        }

        private void RebuildTypes(bool clearDiscoveryCaches)
        {
            if (clearDiscoveryCaches)
            {
                ManageableDataTypeDiscovery.ClearCache();
                AssetDiscoveryService.ClearCaches();
            }

            StopWarmup();
            types.Clear();
            typeByClrType.Clear();
            typeById.Clear();
            assetsByType.Clear();
            typesByAssetPath.Clear();
            mainAssetByGuid.Clear();
            assetByGuid.Clear();

            var discovered = ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes(settings);
            for (int i = 0; i < discovered.Count; i++)
            {
                var type = discovered[i];
                if (type == null || typeByClrType.ContainsKey(type))
                    continue;
                var entry = new DataToolkitTypeEntry(type);
                types.Add(entry);
                typeByClrType[type] = entry;
                typeById[entry.TypeId] = entry;
            }

            StartWarmup();
        }

        private DataToolkitAssetEntry[] IndexTypeImmediate(Type type)
        {
            DetachIndexedType(type);

            string[] paths = AssetDiscoveryService.GetAssetPathsForType(type, settings);
            var list = new DataToolkitAssetEntry[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                string guid = AssetDatabase.AssetPathToGUID(path);
                string folder = BuildRelativeFolder(path);
                var entry = new DataToolkitAssetEntry(guid, path, type, folder);
                list[i] = entry;
                if (!string.IsNullOrEmpty(guid))
                {
                    Type mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
                    bool isMainOwner = mainType != null && (type == mainType || type.IsAssignableFrom(mainType));
                    if (isMainOwner)
                    {
                        if (!mainAssetByGuid.TryGetValue(guid, out var existingMain) ||
                            existingMain.AssetType != mainType ||
                            type == mainType)
                        {
                            mainAssetByGuid[guid] = entry;
                        }
                        assetByGuid[guid] = entry;
                    }
                    else if (!assetByGuid.ContainsKey(guid))
                    {
                        assetByGuid[guid] = entry;
                    }
                }
                if (!string.IsNullOrEmpty(path))
                {
                    if (!typesByAssetPath.TryGetValue(path, out var owners))
                    {
                        owners = new HashSet<Type>();
                        typesByAssetPath[path] = owners;
                    }
                    owners.Add(type);
                }
            }

            assetsByType[type] = list;
            if (typeByClrType.TryGetValue(type, out var typeEntry))
                typeEntry.AssetCount = list.Length;

            return list;
        }

        private void DetachIndexedType(Type type)
        {
            if (!assetsByType.TryGetValue(type, out var oldEntries))
                return;

            for (int i = 0; i < oldEntries.Length; i++)
            {
                var old = oldEntries[i];
                if (!string.IsNullOrEmpty(old.Guid))
                {
                    if (mainAssetByGuid.TryGetValue(old.Guid, out var currentMain) && currentMain.AssetType == type)
                        mainAssetByGuid.Remove(old.Guid);
                    if (assetByGuid.TryGetValue(old.Guid, out var current) && current.AssetType == type)
                        assetByGuid.Remove(old.Guid);
                }

                if (!string.IsNullOrEmpty(old.AssetPath) &&
                    typesByAssetPath.TryGetValue(old.AssetPath, out var owners))
                {
                    owners.Remove(type);
                    if (owners.Count == 0)
                        typesByAssetPath.Remove(old.AssetPath);
                }
            }

            assetsByType.Remove(type);
        }

        private string BuildRelativeFolder(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return string.Empty;

            string dir = Path.GetDirectoryName(assetPath)?.Replace('\\', '/') ?? string.Empty;
            for (int i = 0; i < settings.SearchRoots.Count; i++)
            {
                string root = settings.SearchRoots[i];
                if (dir.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                    return dir.Substring(root.Length + 1);
                if (dir.Equals(root, StringComparison.OrdinalIgnoreCase))
                    return string.Empty;
            }

            return dir.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                ? dir.Substring("Assets/".Length)
                : dir;
        }

        private void OnWarmupUpdate()
        {
            if (disposed)
            {
                StopWarmup();
                return;
            }

            if (WarmBatch(WarmupFrameBudgetMs))
                CountsUpdated?.Invoke();
        }

        private bool WarmBatch(double budgetMs)
        {
            if (pendingWarmupTypes.Count == 0)
            {
                StopWarmup();
                return false;
            }

            bool updated = false;
            warmupStopwatch.Restart();
            while (pendingWarmupTypes.Count > 0)
            {
                var nextType = pendingWarmupTypes.Dequeue();
                if (nextType != null && typeByClrType.ContainsKey(nextType) && !assetsByType.ContainsKey(nextType))
                {
                    IndexTypeImmediate(nextType);
                    updated = true;
                }

                if (warmupStopwatch.Elapsed.TotalMilliseconds >= budgetMs)
                    break;
            }

            if (pendingWarmupTypes.Count == 0)
                StopWarmup();

            return updated;
        }

        internal void NotifyAssetChangesForTests(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            OnAssetsChanged(importedAssets, deletedAssets, movedAssets, movedFromAssetPaths);
        }

        private void OnAssetsChanged(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (disposed)
                return;

            // Incremental invalidation across all potential ScriptableObject asset files under active search roots
            // (including custom extensions like .playable and sub-assets inside manageable host containers).
            bool anyRelevant = false;
            var affectedTypes = new HashSet<Type>();
            bool needsFullTypeRescan = false;
            bool hasUnknownDeletedOwner = false;

            int importedInScopeCount = CountRelevantPaths(importedAssets) + CountRelevantPaths(movedAssets);
            bool allowSubAssetInspection = importedInScopeCount <= MaxDirectSubAssetInspectCount;

            InspectChangedPaths(importedAssets, checkType: true, allowSubAssetInspection, ref anyRelevant, affectedTypes, ref needsFullTypeRescan, ref hasUnknownDeletedOwner);
            InspectChangedPaths(movedAssets, checkType: true, allowSubAssetInspection, ref anyRelevant, affectedTypes, ref needsFullTypeRescan, ref hasUnknownDeletedOwner);
            InspectChangedPaths(deletedAssets, checkType: false, allowSubAssetInspection: false, ref anyRelevant, affectedTypes, ref needsFullTypeRescan, ref hasUnknownDeletedOwner);
            InspectChangedPaths(movedFromAssetPaths, checkType: false, allowSubAssetInspection: false, ref anyRelevant, affectedTypes, ref needsFullTypeRescan, ref hasUnknownDeletedOwner);

            if (!anyRelevant)
                return;

            AssetDiscoveryService.ClearCaches();
            if (needsFullTypeRescan)
            {
                assetsByType.Clear();
                typesByAssetPath.Clear();
                mainAssetByGuid.Clear();
                assetByGuid.Clear();
                for (int i = 0; i < types.Count; i++)
                    types[i].AssetCount = null;
                StartWarmup();
                AffectedTypesChanged?.Invoke(null);
            }
            else if (affectedTypes.Count > 0)
            {
                foreach (var type in affectedTypes)
                {
                    DetachIndexedType(type);
                    if (typeByClrType.TryGetValue(type, out var typeEntry))
                        typeEntry.AssetCount = null;
                }
                StartWarmup();
                // If an un-warmed deleted path also occurred, signal null so Diagnostics refreshes all types safely.
                AffectedTypesChanged?.Invoke(hasUnknownDeletedOwner ? null : affectedTypes);
            }
            else if (hasUnknownDeletedOwner)
            {
                // Deleted/moved-out file before warmup finished: signal full diagnostics refresh without wiping warmed types.
                AffectedTypesChanged?.Invoke(null);
            }
            else
            {
                AffectedTypesChanged?.Invoke(Array.Empty<Type>());
            }

            IndexUpdated?.Invoke();
        }

        private int CountRelevantPaths(string[] paths)
        {
            if (paths == null)
                return 0;
            int count = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                if (IsPotentialScriptableObjectPath(path) && IsPathInScope(path))
                    count++;
            }
            return count;
        }

        internal static bool IsPotentialScriptableObjectPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return false;
            string ext = Path.GetExtension(assetPath);
            if (string.IsNullOrEmpty(ext))
                return false;
            return !IgnoredNonScriptableObjectExtensions.Contains(ext);
        }

        private void AddMatchingManageableTypes(Type candidateType, HashSet<Type> affectedTypes)
        {
            if (candidateType == null)
                return;
            for (int t = 0; t < types.Count; t++)
            {
                var manageable = types[t].Type;
                if (manageable == candidateType || manageable.IsAssignableFrom(candidateType))
                    affectedTypes.Add(manageable);
            }
        }

        private void InspectChangedPaths(
            string[] paths,
            bool checkType,
            bool allowSubAssetInspection,
            ref bool anyRelevant,
            HashSet<Type> affectedTypes,
            ref bool needsFullTypeRescan,
            ref bool hasUnknownDeletedOwner)
        {
            if (paths == null)
                return;

            for (int i = 0; i < paths.Length; i++)
            {
                string path = paths[i];
                if (!IsPotentialScriptableObjectPath(path) || !IsPathInScope(path))
                    continue;

                anyRelevant = true;

                // Always invalidate every type that previously owned this path (handles deletes, moves, and sub-asset removals).
                bool hadPriorOwner = false;
                if (typesByAssetPath.TryGetValue(path, out var priorOwners))
                {
                    foreach (var owner in priorOwners)
                    {
                        affectedTypes.Add(owner);
                        hadPriorOwner = true;
                    }
                }

                // While warmup is incomplete, even an in-place container reimport may have removed an un-warmed sub-asset,
                // so mark conservative diagnostics refresh while keeping warmed types intact.
                if (!IsWarmupComplete)
                    hasUnknownDeletedOwner = true;

                if (!checkType)
                    continue;

                Type mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
                if (mainType == null)
                {
                    needsFullTypeRescan = true;
                    continue;
                }

                AddMatchingManageableTypes(mainType, affectedTypes);

                // Inspect sub-assets on ALL candidate files (both SO containers and non-SO custom importer containers)
                // when batch size and file size are bounded; otherwise fall back to budgeted incremental rescan.
                long fileSize = DataToolkitInspectorResolver.GetAssetFileSize(path);
                if (allowSubAssetInspection && fileSize <= MaxDirectSubAssetInspectBytes)
                {
                    UnityEngine.Object[] allAtPath = AssetDatabase.LoadAllAssetsAtPath(path);
                    if (allAtPath != null)
                    {
                        for (int k = 0; k < allAtPath.Length; k++)
                        {
                            var obj = allAtPath[k];
                            if (obj != null)
                                AddMatchingManageableTypes(obj.GetType(), affectedTypes);
                        }
                    }
                }
                else
                {
                    needsFullTypeRescan = true;
                }
            }
        }

        private static bool MatchesAllTokens(string normalizedHaystack, string[] tokens)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                if (normalizedHaystack.IndexOf(tokens[i], StringComparison.Ordinal) < 0)
                    return false;
            }
            return true;
        }

        private static int ScoreMatch(string primaryName, string normalizedQuery)
        {
            if (string.IsNullOrEmpty(primaryName))
                return 0;

            string lower = primaryName.ToLowerInvariant();
            if (lower == normalizedQuery)
                return 300;
            if (lower.StartsWith(normalizedQuery, StringComparison.Ordinal))
                return 220;
            int idx = lower.IndexOf(normalizedQuery, StringComparison.Ordinal);
            if (idx > 0)
                return 160 - Math.Min(idx, 40);
            return 80;
        }
    }
}
