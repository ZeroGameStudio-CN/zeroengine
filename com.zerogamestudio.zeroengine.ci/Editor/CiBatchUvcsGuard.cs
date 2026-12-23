using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.CI
{
    /// <summary>
    /// Disables and shuts down Unity.PlasticSCM.Editor.UVCSPlugin during explicit CI batchmode
    /// quality-gate sessions, then restores original EditorPrefs keys on exit.
    /// </summary>
    [InitializeOnLoad]
    public static class CiBatchUvcsGuard
    {
        public const string DisableEnvVar = "ZGS_CI_DISABLE_UVCS";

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
            EngageIfConfigured();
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

        public static void EngageIfConfigured()
        {
            if (!ShouldDisableUvcs(
                    Application.isBatchMode,
                    Environment.GetEnvironmentVariable(DisableEnvVar),
                    Environment.GetCommandLineArgs()))
                return;

            try
            {
                if (!engaged)
                {
                    string guid = PlayerSettings.productGUID.ToString();
                    currentKey = guid + "_UVCSPluginIsEnabled";
                    legacyKey = guid + "_PlasticPluginIsEnabled";
                    hadCurrentKey = EditorPrefs.HasKey(currentKey);
                    prevCurrentValue = hadCurrentKey && EditorPrefs.GetBool(currentKey, true);
                    hadLegacyKey = EditorPrefs.HasKey(legacyKey);
                    prevLegacyValue = hadLegacyKey && EditorPrefs.GetBool(legacyKey, true);
                    mutatedCurrentKey = !hadCurrentKey || prevCurrentValue;
                    mutatedLegacyKey = !hadLegacyKey || prevLegacyValue;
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
                {
                    if (hadCurrentKey) EditorPrefs.SetBool(currentKey, prevCurrentValue);
                    else EditorPrefs.DeleteKey(currentKey);
                }
                if (mutatedLegacyKey)
                {
                    if (hadLegacyKey) EditorPrefs.SetBool(legacyKey, prevLegacyValue);
                    else EditorPrefs.DeleteKey(legacyKey);
                }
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
