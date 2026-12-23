using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace ZGS.DataToolkit.Editor
{
    public enum DataToolkitListDensity
    {
        Compact = 0,
        Cozy = 1
    }

    public enum DataToolkitHostKind
    {
        Standalone = 0,
        Embedded = 1
    }

    [Serializable]
    public sealed class DataToolkitUserScopeState
    {
        public string scopeKey = string.Empty;
        public string selectedTypeId = string.Empty;
        public string selectedAssetGuid = string.Empty;
        public string selectedAssetPath = string.Empty;
        public string typeSearch = string.Empty;
        public string assetSearch = string.Empty;
        public float typeColumnWidth = 216f;
        public float assetColumnWidth = 264f;
        public bool leftRailCollapsed;
        public int density = (int)DataToolkitListDensity.Compact;
        public bool diagnosticsDrawerOpen;
        public float diagnosticsDrawerHeight = 220f;
        public List<string> recentAssetGuids = new();
        public List<string> recentAssetTypeIds = new();
        public bool legacyMigrated;
    }

    [Serializable]
    internal sealed class DataToolkitUserStateDocument
    {
        public int schemaVersion = 1;
        public List<DataToolkitUserScopeState> scopes = new();
    }

    /// <summary>
    /// Workspace-local user preference store (<c>UserSettings/ZeroEngine.DataToolkit.v1.json</c>)
    /// with atomic replace + backup, per-scope merge-on-write, corrupt/future-schema preservation,
    /// and one-time <see cref="EditorPrefs"/> migration.
    /// </summary>
    public sealed class DataToolkitUserStateStore
    {
        private const int CurrentSchemaVersion = 1;
        private const int MaxRecentGuids = 24;
        private const string DefaultRelativePath = "UserSettings/ZeroEngine.DataToolkit.v1.json";

        private static readonly DataToolkitUserStateStore shared = new(ResolveDefaultPath());
        private static readonly ConcurrentDictionary<string, object> PathSyncLocks = new(StringComparer.OrdinalIgnoreCase);
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        private readonly string storagePath;
        private readonly string normalizedStoragePath;
        private readonly string backupPath;
        private readonly string mutexName;
        private readonly HashSet<string> unverifiedFallbackScopes = new(StringComparer.Ordinal);

        private DataToolkitUserStateDocument document;
        private bool readOnlyDueToLoadError;

        [Serializable]
        private struct RawSchemaProbe
        {
            public int schemaVersion;
        }

        public DataToolkitUserStateStore(string storagePath)
        {
            this.storagePath = string.IsNullOrWhiteSpace(storagePath) ? ResolveDefaultPath() : storagePath;
            normalizedStoragePath = Path.GetFullPath(this.storagePath);
            backupPath = normalizedStoragePath + ".bak";
            mutexName = BuildMutexName(normalizedStoragePath);
        }

        public static DataToolkitUserStateStore Shared => TestOverride ?? shared;

        internal static DataToolkitUserStateStore TestOverride { get; set; }

        public string StoragePath => storagePath;

        internal bool IsReadOnlyDueToLoadError => readOnlyDueToLoadError;
        internal string MutexNameForTests => mutexName;
        internal TimeSpan? LockTimeoutOverrideForTests { get; set; }
        internal bool LastSaveSkippedDueToLockTimeout { get; private set; }

        public static string BuildScopeKey(DataToolkitProjectSettings settings, DataToolkitHostKind hostKind)
        {
            string project = settings?.ProjectId ?? "ZGS";
            string prefix = settings?.EditorPrefsPrefix ?? project;
            return $"{project}|{prefix}|{hostKind}";
        }

        public DataToolkitUserScopeState LoadOrMigrate(DataToolkitProjectSettings settings, DataToolkitHostKind hostKind)
        {
            DataToolkitUserScopeState result = null;
            bool acquired = ExecuteUnderPathLock(() =>
            {
                // Always refresh from latest on-disk (or backup) document so an older Store instance
                // never thinks a newly saved sibling scope is missing and overwrites it with defaults.
                ReloadLatestDocumentLocked();
                string key = BuildScopeKey(settings, hostKind);
                var existing = document.scopes.FirstOrDefault(s => string.Equals(s.scopeKey, key, StringComparison.Ordinal));
                bool createdNew = false;
                if (existing == null)
                {
                    existing = new DataToolkitUserScopeState { scopeKey = key };
                    document.scopes.Add(existing);
                    createdNew = true;
                }

                existing.recentAssetGuids ??= new List<string>();
                existing.recentAssetTypeIds ??= new List<string>();
                if (!existing.legacyMigrated && settings != null)
                {
                    MigrateFromLegacyEditorPrefs(settings, existing);
                    existing.legacyMigrated = true;
                    if (!readOnlyDueToLoadError)
                        SaveMergedScopeLocked(key, existing);
                }
                else if (createdNew && !readOnlyDueToLoadError && settings == null)
                {
                    existing.legacyMigrated = true;
                }

                unverifiedFallbackScopes.Remove(key);

                // Honor explicit EditorPrefs updates made by tests or legacy callers without mutating disk until Save.
                var clone = CloneScope(existing);
                if (settings != null)
                {
                    SyncFromLegacyPrefsIfPresent(settings, clone);
                }

                result = clone;
            });

            if (!acquired)
            {
                // Lock timeout during read: mark scope unverified so later Save/Dispose never overwrites persisted disk state!
                string key = BuildScopeKey(settings, hostKind);
                lock (unverifiedFallbackScopes)
                    unverifiedFallbackScopes.Add(key);
                var fallback = new DataToolkitUserScopeState { scopeKey = key };
                if (settings != null)
                    SyncFromLegacyPrefsIfPresent(settings, fallback);
                return fallback;
            }

            return result ?? new DataToolkitUserScopeState();
        }

        public void Save(DataToolkitProjectSettings settings, DataToolkitHostKind hostKind, DataToolkitUserScopeState state)
        {
            if (state == null)
                return;

            string scopeKey = BuildScopeKey(settings, hostKind);
            lock (unverifiedFallbackScopes)
            {
                if (unverifiedFallbackScopes.Contains(scopeKey))
                {
                    LastSaveSkippedDueToLockTimeout = true;
                    return;
                }
            }

            LastSaveSkippedDueToLockTimeout = false;
            bool acquired = ExecuteUnderPathLock(() =>
            {
                EnsureLoadedLocked();
                string key = BuildScopeKey(settings, hostKind);
                var clone = CloneScope(state);
                clone.scopeKey = key;
                clone.legacyMigrated = true;

                UpsertScope(document, key, clone);

                // Never overwrite corrupt or future-schema files on disk.
                if (readOnlyDueToLoadError)
                    return;

                SaveMergedScopeLocked(key, clone);
            });

            if (!acquired)
                LastSaveSkippedDueToLockTimeout = true;
        }

        public static void PushRecentGuid(List<string> recentGuids, string assetGuid)
        {
            PushRecent(recentGuids, null, assetGuid, null);
        }

        public static void PushRecent(List<string> recentGuids, List<string> recentTypeIds, string assetGuid, string typeId)
        {
            if (recentGuids == null || string.IsNullOrWhiteSpace(assetGuid))
                return;

            string trimmedGuid = assetGuid.Trim();
            string trimmedType = typeId?.Trim() ?? string.Empty;

            if (recentTypeIds != null)
            {
                while (recentTypeIds.Count < recentGuids.Count)
                    recentTypeIds.Add(string.Empty);
                if (recentTypeIds.Count > recentGuids.Count)
                    recentTypeIds.RemoveRange(recentGuids.Count, recentTypeIds.Count - recentGuids.Count);
            }

            for (int i = recentGuids.Count - 1; i >= 0; i--)
            {
                bool guidMatch = string.Equals(recentGuids[i], trimmedGuid, StringComparison.OrdinalIgnoreCase);
                bool typeMatch = recentTypeIds == null ||
                                 string.IsNullOrEmpty(trimmedType) ||
                                 string.IsNullOrEmpty(recentTypeIds[i]) ||
                                 string.Equals(recentTypeIds[i], trimmedType, StringComparison.Ordinal);
                if (guidMatch && typeMatch)
                {
                    recentGuids.RemoveAt(i);
                    recentTypeIds?.RemoveAt(i);
                }
            }

            recentGuids.Insert(0, trimmedGuid);
            recentTypeIds?.Insert(0, trimmedType);

            if (recentGuids.Count > MaxRecentGuids)
                recentGuids.RemoveRange(MaxRecentGuids, recentGuids.Count - MaxRecentGuids);
            if (recentTypeIds != null && recentTypeIds.Count > MaxRecentGuids)
                recentTypeIds.RemoveRange(MaxRecentGuids, recentTypeIds.Count - MaxRecentGuids);
        }

        private static void MigrateFromLegacyEditorPrefs(DataToolkitProjectSettings settings, DataToolkitUserScopeState state)
        {
            string typeId = EditorPrefs.GetString(settings.PrefKey("SelectedType"), string.Empty);
            if (!string.IsNullOrEmpty(typeId))
                state.selectedTypeId = typeId;

            string guid = EditorPrefs.GetString(settings.PrefKey("SelectedAssetGuid"), string.Empty);
            if (!string.IsNullOrEmpty(guid))
                state.selectedAssetGuid = guid;

            string path = EditorPrefs.GetString(settings.PrefKey("SelectedAssetPath"), string.Empty);
            if (!string.IsNullOrEmpty(path))
                state.selectedAssetPath = path;

            state.typeSearch = EditorPrefs.GetString(settings.PrefKey("TypeSearch"), state.typeSearch ?? string.Empty);
            state.assetSearch = EditorPrefs.GetString(settings.PrefKey("AssetSearch"), state.assetSearch ?? string.Empty);

            if (EditorPrefs.HasKey(settings.PrefKey("TypeColumnWidth")))
                state.typeColumnWidth = Mathf.Clamp(EditorPrefs.GetFloat(settings.PrefKey("TypeColumnWidth"), 216f), 140f, 480f);
            if (EditorPrefs.HasKey(settings.PrefKey("AssetColumnWidth")))
                state.assetColumnWidth = Mathf.Clamp(EditorPrefs.GetFloat(settings.PrefKey("AssetColumnWidth"), 264f), 180f, 520f);
        }

        private static void SyncFromLegacyPrefsIfPresent(DataToolkitProjectSettings settings, DataToolkitUserScopeState state)
        {
            if (EditorPrefs.HasKey(settings.PrefKey("SelectedType")))
                state.selectedTypeId = EditorPrefs.GetString(settings.PrefKey("SelectedType"), state.selectedTypeId);
            if (EditorPrefs.HasKey(settings.PrefKey("SelectedAssetGuid")))
                state.selectedAssetGuid = EditorPrefs.GetString(settings.PrefKey("SelectedAssetGuid"), state.selectedAssetGuid);
            if (EditorPrefs.HasKey(settings.PrefKey("SelectedAssetPath")))
                state.selectedAssetPath = EditorPrefs.GetString(settings.PrefKey("SelectedAssetPath"), state.selectedAssetPath);
            if (EditorPrefs.HasKey(settings.PrefKey("TypeSearch")))
                state.typeSearch = EditorPrefs.GetString(settings.PrefKey("TypeSearch"), state.typeSearch);
            if (EditorPrefs.HasKey(settings.PrefKey("AssetSearch")))
                state.assetSearch = EditorPrefs.GetString(settings.PrefKey("AssetSearch"), state.assetSearch);
        }

        private void EnsureLoadedLocked()
        {
            if (document != null)
                return;

            ReloadLatestDocumentLocked();
        }

        private void ReloadLatestDocumentLocked()
        {
            if (TryReadDocumentFromPath(normalizedStoragePath, out var parsed, out bool fileExisted, out bool corruptOrFuture))
            {
                readOnlyDueToLoadError = false;
                if (!fileExisted && File.Exists(backupPath) &&
                    TryReadDocumentFromPath(backupPath, out var recovered, out _, out bool backupCorrupt) &&
                    !backupCorrupt)
                {
                    document = recovered;
                }
                else
                {
                    document = parsed;
                }
                return;
            }

            readOnlyDueToLoadError = corruptOrFuture;
            document ??= new DataToolkitUserStateDocument();
        }

        private bool TryReadDocumentFromPath(
            string path,
            out DataToolkitUserStateDocument parsedDocument,
            out bool fileExisted,
            out bool corruptOrFutureSchema)
        {
            parsedDocument = new DataToolkitUserStateDocument();
            fileExisted = false;
            corruptOrFutureSchema = false;

            if (!File.Exists(path))
                return true;

            fileExisted = true;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                string trimmed = (json ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(trimmed) || !trimmed.StartsWith("{", StringComparison.Ordinal))
                {
                    corruptOrFutureSchema = true;
                    Debug.LogWarning($"[ZGS.DataToolkit] State file '{path}' is malformed; preserving file without overwriting.");
                    return false;
                }

                var probe = JsonUtility.FromJson<RawSchemaProbe>(trimmed);
                if (probe.schemaVersion <= 0)
                {
                    corruptOrFutureSchema = true;
                    Debug.LogWarning($"[ZGS.DataToolkit] State file '{path}' has invalid schemaVersion ({probe.schemaVersion}); preserving file without overwriting.");
                    return false;
                }

                if (probe.schemaVersion > CurrentSchemaVersion)
                {
                    corruptOrFutureSchema = true;
                    Debug.LogWarning($"[ZGS.DataToolkit] State file '{path}' uses newer schemaVersion {probe.schemaVersion} (> {CurrentSchemaVersion}); running read-only to preserve user data.");
                    return false;
                }

                var parsed = JsonUtility.FromJson<DataToolkitUserStateDocument>(trimmed);
                if (parsed == null || parsed.scopes == null)
                {
                    corruptOrFutureSchema = true;
                    Debug.LogWarning($"[ZGS.DataToolkit] State file '{path}' could not be parsed; preserving file without overwriting.");
                    return false;
                }

                parsedDocument = parsed;
                return true;
            }
            catch (Exception exception)
            {
                corruptOrFutureSchema = true;
                Debug.LogWarning($"[ZGS.DataToolkit] Could not read user state '{path}', running read-only to preserve bytes: {exception.Message}");
                return false;
            }
        }

        private void SaveMergedScopeLocked(string scopeKey, DataToolkitUserScopeState updatedScope)
        {
            string tempPath = null;
            try
            {
                // Merge against latest on-disk state (falling back to verified .bak if primary is missing)
                // so concurrent hosts, backup recovery, and sibling scopes are never clobbered.
                DataToolkitUserStateDocument diskDoc;
                if (TryReadDocumentFromPath(normalizedStoragePath, out var latestDisk, out bool primaryExisted, out bool corruptOrFuture))
                {
                    if (!primaryExisted && File.Exists(backupPath))
                    {
                        if (TryReadDocumentFromPath(backupPath, out var backupDoc, out _, out bool backupCorrupt))
                        {
                            diskDoc = backupDoc;
                        }
                        else
                        {
                            if (backupCorrupt)
                                readOnlyDueToLoadError = true;
                            return;
                        }
                    }
                    else
                    {
                        diskDoc = latestDisk;
                    }
                }
                else
                {
                    if (corruptOrFuture)
                        readOnlyDueToLoadError = true;
                    return;
                }

                diskDoc.schemaVersion = CurrentSchemaVersion;
                diskDoc.scopes ??= new List<DataToolkitUserScopeState>();
                UpsertScope(diskDoc, scopeKey, CloneScope(updatedScope));
                document = diskDoc;

                string dir = Path.GetDirectoryName(normalizedStoragePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonUtility.ToJson(diskDoc, prettyPrint: true);
                tempPath = Path.Combine(
                    dir ?? string.Empty,
                    $"{Path.GetFileName(normalizedStoragePath)}.{Guid.NewGuid():N}.tmp");

                File.WriteAllText(tempPath, json, Utf8NoBom);
                if (File.Exists(normalizedStoragePath))
                {
                    File.Replace(tempPath, normalizedStoragePath, backupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempPath, normalizedStoragePath);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[ZGS.DataToolkit] Failed to persist user state '{normalizedStoragePath}': {exception.Message}");
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath) && File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
                }
            }
        }

        private bool ExecuteUnderPathLock(Action action)
        {
            object syncRoot = PathSyncLocks.GetOrAdd(normalizedStoragePath, _ => new object());
            lock (syncRoot)
            {
                Mutex mutex = null;
                bool acquired = false;
                bool mutexAvailable = false;
                try
                {
                    TimeSpan waitTimeout = LockTimeoutOverrideForTests ?? TimeSpan.FromSeconds(2);
                    try
                    {
                        mutex = new Mutex(false, mutexName);
                        mutexAvailable = true;
                        acquired = mutex.WaitOne(waitTimeout);
                    }
                    catch (AbandonedMutexException)
                    {
                        mutexAvailable = true;
                        acquired = true;
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
                    {
                        // Platform or ACL restricts named mutex; rely on in-process syncRoot only.
                        mutexAvailable = false;
                    }

                    if (mutexAvailable && !acquired)
                    {
                        Debug.LogWarning($"[ZGS.DataToolkit] Timed out waiting for lock on '{normalizedStoragePath}'; skipping operation to prevent lost update.");
                        return false;
                    }

                    action();
                    return true;
                }
                finally
                {
                    if (acquired && mutex != null)
                    {
                        try { mutex.ReleaseMutex(); } catch { /* ignore */ }
                    }
                    mutex?.Dispose();
                }
            }
        }

        private static void UpsertScope(DataToolkitUserStateDocument doc, string scopeKey, DataToolkitUserScopeState scope)
        {
            doc.scopes ??= new List<DataToolkitUserScopeState>();
            int idx = doc.scopes.FindIndex(s => string.Equals(s.scopeKey, scopeKey, StringComparison.Ordinal));
            if (idx >= 0)
                doc.scopes[idx] = scope;
            else
                doc.scopes.Add(scope);
        }

        private static DataToolkitUserScopeState CloneScope(DataToolkitUserScopeState source)
        {
            return new DataToolkitUserScopeState
            {
                scopeKey = source.scopeKey ?? string.Empty,
                selectedTypeId = source.selectedTypeId ?? string.Empty,
                selectedAssetGuid = source.selectedAssetGuid ?? string.Empty,
                selectedAssetPath = source.selectedAssetPath ?? string.Empty,
                typeSearch = source.typeSearch ?? string.Empty,
                assetSearch = source.assetSearch ?? string.Empty,
                typeColumnWidth = source.typeColumnWidth,
                assetColumnWidth = source.assetColumnWidth,
                leftRailCollapsed = source.leftRailCollapsed,
                density = source.density,
                diagnosticsDrawerOpen = source.diagnosticsDrawerOpen,
                diagnosticsDrawerHeight = source.diagnosticsDrawerHeight,
                recentAssetGuids = source.recentAssetGuids != null ? new List<string>(source.recentAssetGuids) : new List<string>(),
                recentAssetTypeIds = source.recentAssetTypeIds != null ? new List<string>(source.recentAssetTypeIds) : new List<string>(),
                legacyMigrated = source.legacyMigrated
            };
        }

        private static string BuildMutexName(string fullPath)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant()));
            var sb = new StringBuilder("Local\\ZeroEngine_DataToolkitState_", 64);
            for (int i = 0; i < 12; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        private static string ResolveDefaultPath()
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath) ?? Directory.GetCurrentDirectory();
            return Path.GetFullPath(Path.Combine(projectRoot, DefaultRelativePath));
        }
    }
}
