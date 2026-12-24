using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ZeroEngine.CI
{
    /// <summary>
    /// Disables and shuts down Unity.PlasticSCM.Editor.UVCSPlugin during explicit CI batchmode
    /// quality-gate sessions, persisting a crash-safe recovery journal under Library/ so even
    /// force-killed CI runs restore original EditorPrefs keys on the next Editor launch.
    /// </summary>
    [InitializeOnLoad]
    public static class CiBatchUvcsGuard
    {
        public const string DisableEnvVar = "ZGS_CI_DISABLE_UVCS";
        private const string JournalRelativePath = "Library/ZgsCiUvcsPrefsBackup.json";

        public sealed class UvcsPrefsJournal
        {
            public int OwnerPid { get; set; }
            public long OwnerStartTicksUtc { get; set; }
            public string CurrentKey { get; set; }
            public bool HadCurrentKey { get; set; }
            public bool PrevCurrentValue { get; set; }
            public bool MutatedCurrentKey { get; set; }
            public string LegacyKey { get; set; }
            public bool HadLegacyKey { get; set; }
            public bool PrevLegacyValue { get; set; }
            public bool MutatedLegacyKey { get; set; }
        }

        private static bool engaged;
        private static string currentKey;
        private static string legacyKey;
        private static bool hadCurrentKey;
        private static bool prevCurrentValue;
        private static bool mutatedCurrentKey;
        private static bool hadLegacyKey;
        private static bool prevLegacyValue;
        private static bool mutatedLegacyKey;

        static CiBatchUvcsGuard()
        {
            if (ShouldDisableUvcs(
                    Application.isBatchMode,
                    Environment.GetEnvironmentVariable(DisableEnvVar),
                    Environment.GetCommandLineArgs()))
            {
                EngageIfConfigured();
            }
            else
            {
                RecoverOrphanedJournalIfOwnerDead(GetDefaultJournalPath());
            }
        }

        public static bool ShouldDisableUvcs(bool isBatchMode, string envValue, string[] args)
        {
            if (!isBatchMode)
                return false;
            if (string.Equals(envValue?.Trim(), "1", StringComparison.Ordinal))
                return true;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "-ciGateProfile", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        internal static string GetDefaultJournalPath()
        {
            try
            {
                string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                return Path.Combine(root, JournalRelativePath);
            }
            catch
            {
                return string.Empty;
            }
        }

        internal static bool IsProcessAlive(int pid, long expectedStartTicksUtc)
        {
            if (pid <= 0)
                return false;
            try
            {
                using (Process proc = Process.GetProcessById(pid))
                {
                    if (proc.HasExited)
                        return false;
                    if (expectedStartTicksUtc > 0)
                    {
                        try
                        {
                            return proc.StartTime.ToUniversalTime().Ticks == expectedStartTicksUtc;
                        }
                        catch
                        {
                            return true;
                        }
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        internal static UvcsPrefsJournal TryReadJournal(string journalPath)
        {
            if (string.IsNullOrEmpty(journalPath) || !File.Exists(journalPath))
                return null;
            try
            {
                return JsonConvert.DeserializeObject<UvcsPrefsJournal>(File.ReadAllText(journalPath, CiQualityGateUtilities.Utf8NoBom));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.CI] Could not read UVCS backup journal: {ex.Message}");
                return null;
            }
        }

        public static bool WriteJournal(string journalPath, UvcsPrefsJournal journal)
        {
            if (string.IsNullOrEmpty(journalPath) || journal == null)
                return false;
            try
            {
                CiQualityGateUtilities.WriteAtomicText(journalPath, JsonConvert.SerializeObject(journal, Formatting.Indented));
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.CI] Could not persist UVCS backup journal: {ex.Message}");
                return false;
            }
        }

        internal static void DeleteJournalIfOwned(string journalPath, int expectedPid, long expectedStartTicksUtc = 0)
        {
            if (string.IsNullOrEmpty(journalPath) || !File.Exists(journalPath))
                return;
            try
            {
                UvcsPrefsJournal existing = TryReadJournal(journalPath);
                bool ownedBySelf = existing != null
                    && existing.OwnerPid == expectedPid
                    && (expectedStartTicksUtc <= 0 || existing.OwnerStartTicksUtc <= 0 || existing.OwnerStartTicksUtc == expectedStartTicksUtc);
                if (existing == null || ownedBySelf || !IsProcessAlive(existing.OwnerPid, existing.OwnerStartTicksUtc))
                    File.Delete(journalPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.CI] Could not delete UVCS backup journal: {ex.Message}");
            }
        }

        public static bool RecoverOrphanedJournalIfOwnerDead(
            string journalPath,
            Func<int, long, bool> isAliveProbe = null,
            Action<string, bool, bool> restorePrefAction = null)
        {
            UvcsPrefsJournal existing = TryReadJournal(journalPath);
            if (existing == null)
                return false;
            Func<int, long, bool> aliveFn = isAliveProbe ?? IsProcessAlive;
            if (aliveFn(existing.OwnerPid, existing.OwnerStartTicksUtc))
                return false;

            Action<string, bool, bool> apply = restorePrefAction ?? ApplyPrefRestore;
            try
            {
                if (existing.MutatedCurrentKey && !string.IsNullOrEmpty(existing.CurrentKey))
                    apply(existing.CurrentKey, existing.HadCurrentKey, existing.PrevCurrentValue);
                if (existing.MutatedLegacyKey && !string.IsNullOrEmpty(existing.LegacyKey))
                    apply(existing.LegacyKey, existing.HadLegacyKey, existing.PrevLegacyValue);
                if (File.Exists(journalPath))
                    File.Delete(journalPath);
                Debug.Log($"[ZeroEngine.CI] Recovered orphaned UVCS EditorPrefs backup from terminated pid={existing.OwnerPid}.");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.CI] Failed to recover orphaned UVCS backup journal: {ex.Message}");
                return false;
            }
        }

        private static void ApplyPrefRestore(string prefKey, bool hadKey, bool prevValue)
        {
            if (hadKey) EditorPrefs.SetBool(prefKey, prevValue);
            else EditorPrefs.DeleteKey(prefKey);
        }

        internal static (int Pid, long StartTicksUtc) GetCurrentProcessIdentity()
        {
            try
            {
                using (Process self = Process.GetCurrentProcess())
                    return (self.Id, self.StartTime.ToUniversalTime().Ticks);
            }
            catch
            {
                return (0, 0L);
            }
        }

        public static bool TryResolveBaselineFromJournal(
            UvcsPrefsJournal existing,
            int selfPid,
            long selfStartTicksUtc,
            string targetCurrentKey,
            string targetLegacyKey,
            Func<int, long, bool> isAliveProbe,
            out bool reattachedSameOwner,
            out bool otherLiveOwner)
        {
            reattachedSameOwner = false;
            otherLiveOwner = false;
            if (existing == null)
                return false;

            bool keysMatch = string.Equals(existing.CurrentKey, targetCurrentKey, StringComparison.Ordinal)
                && string.Equals(existing.LegacyKey, targetLegacyKey, StringComparison.Ordinal);

            bool sameOwner = selfPid > 0
                && existing.OwnerPid == selfPid
                && (selfStartTicksUtc <= 0 || existing.OwnerStartTicksUtc <= 0 || existing.OwnerStartTicksUtc == selfStartTicksUtc);
            if (sameOwner && keysMatch)
            {
                reattachedSameOwner = true;
                return true;
            }

            Func<int, long, bool> aliveFn = isAliveProbe ?? IsProcessAlive;
            if (aliveFn(existing.OwnerPid, existing.OwnerStartTicksUtc))
            {
                otherLiveOwner = true;
                return false;
            }

            return keysMatch;
        }

        public static void EngageIfConfigured()
        {
            if (!ShouldDisableUvcs(
                    Application.isBatchMode,
                    Environment.GetEnvironmentVariable(DisableEnvVar),
                    Environment.GetCommandLineArgs()))
                return;

            try
            {
                string journalPath = GetDefaultJournalPath();
                if (!engaged)
                {
                    string guid = PlayerSettings.productGUID.ToString();
                    currentKey = guid + "_UVCSPluginIsEnabled";
                    legacyKey = guid + "_PlasticPluginIsEnabled";

                    (int selfPid, long selfStartTicks) = GetCurrentProcessIdentity();

                    // Inherit original pre-CI baseline both across same-PID Unity domain reloads
                    // and after a prior force-killed CI run; never overwrite another live owner's journal.
                    UvcsPrefsJournal existing = TryReadJournal(journalPath);
                    bool inherited = TryResolveBaselineFromJournal(
                        existing, selfPid, selfStartTicks, currentKey, legacyKey, IsProcessAlive,
                        out bool reattachedSameOwner, out bool otherLiveOwner);
                    if (otherLiveOwner)
                    {
                        Debug.LogWarning($"[ZeroEngine.CI] Skipping UVCS EditorPrefs mutation because active owner pid={existing.OwnerPid} owns '{journalPath}'.");
                        ShutdownUvcsPluginIfEnabled();
                        return;
                    }

                    if (inherited)
                    {
                        hadCurrentKey = existing.HadCurrentKey;
                        prevCurrentValue = existing.PrevCurrentValue;
                        mutatedCurrentKey = existing.MutatedCurrentKey;
                        hadLegacyKey = existing.HadLegacyKey;
                        prevLegacyValue = existing.PrevLegacyValue;
                        mutatedLegacyKey = existing.MutatedLegacyKey;
                    }
                    else
                    {
                        hadCurrentKey = EditorPrefs.HasKey(currentKey);
                        prevCurrentValue = hadCurrentKey && EditorPrefs.GetBool(currentKey, true);
                        hadLegacyKey = EditorPrefs.HasKey(legacyKey);
                        prevLegacyValue = hadLegacyKey && EditorPrefs.GetBool(legacyKey, true);
                        mutatedCurrentKey = !hadCurrentKey || prevCurrentValue;
                        mutatedLegacyKey = !hadLegacyKey || prevLegacyValue;
                    }

                    if ((mutatedCurrentKey || mutatedLegacyKey) && !reattachedSameOwner)
                    {
                        bool persisted = WriteJournal(journalPath, new UvcsPrefsJournal
                        {
                            OwnerPid = selfPid,
                            OwnerStartTicksUtc = selfStartTicks,
                            CurrentKey = currentKey,
                            HadCurrentKey = hadCurrentKey,
                            PrevCurrentValue = prevCurrentValue,
                            MutatedCurrentKey = mutatedCurrentKey,
                            LegacyKey = legacyKey,
                            HadLegacyKey = hadLegacyKey,
                            PrevLegacyValue = prevLegacyValue,
                            MutatedLegacyKey = mutatedLegacyKey,
                        });
                        if (!persisted)
                        {
                            // Fail safe: never persist EditorPrefs mutations without a durable recovery journal.
                            mutatedCurrentKey = false;
                            mutatedLegacyKey = false;
                            Debug.LogWarning("[ZeroEngine.CI] Aborting UVCS EditorPrefs mutation because recovery journal could not be written.");
                            return;
                        }
                    }

                    engaged = true;
                    EditorApplication.quitting -= Restore;
                    EditorApplication.quitting += Restore;
                }

                if (mutatedCurrentKey)
                    EditorPrefs.SetBool(currentKey, false);
                if (mutatedLegacyKey)
                    EditorPrefs.SetBool(legacyKey, false);
                ShutdownUvcsPluginIfEnabled();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.CI] Non-fatal UVCS batch guard error: {ex.Message}");
            }
        }

        public static void ShutdownUvcsPluginIfEnabled()
        {
            if (!engaged)
                return;
            try
            {
                Type pluginType = Type.GetType("Unity.PlasticSCM.Editor.UVCSPlugin, Unity.PlasticSCM.Editor", throwOnError: false);
                if (pluginType == null)
                    return;
                PropertyInfo instanceProp = pluginType.GetProperty("Instance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                object instance = instanceProp?.GetValue(null);
                if (instance == null)
                    return;
                MethodInfo isEnabled = pluginType.GetMethod("IsEnabled", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);
                bool active = isEnabled != null && isEnabled.Invoke(instance, null) is bool b && b;
                if (!active)
                    return;
                MethodInfo shutdown = pluginType.GetMethod("Shutdown", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);
                shutdown?.Invoke(instance, null);
                Debug.Log("[ZeroEngine.CI] Shut down active UVCSPlugin in CI batchmode.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.CI] Non-fatal UVCS shutdown error: {ex.Message}");
            }
        }

        public static void Restore()
        {
            EditorApplication.quitting -= Restore;
            if (!engaged)
                return;
            try
            {
                if (mutatedCurrentKey)
                    ApplyPrefRestore(currentKey, hadCurrentKey, prevCurrentValue);
                if (mutatedLegacyKey)
                    ApplyPrefRestore(legacyKey, hadLegacyKey, prevLegacyValue);
                (int selfPid, long selfStartTicks) = GetCurrentProcessIdentity();
                DeleteJournalIfOwned(GetDefaultJournalPath(), selfPid, selfStartTicks);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ZeroEngine.CI] UVCS EditorPrefs restore failed: {ex.Message}");
            }
            finally
            {
                engaged = false;
                mutatedCurrentKey = false;
                mutatedLegacyKey = false;
            }
        }
    }
}
