using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldAddressablesAuthoringUtility
    {
        private const string Asm = "Unity.Addressables.Editor";
        private static readonly string SettingsTypeName = "UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject, " + Asm;
        private static readonly string[] SchemaTypeNames =
        {
            "UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema, " + Asm,
            "UnityEditor.AddressableAssets.Settings.GroupSchemas.ContentUpdateGroupSchema, " + Asm
        };
        private static readonly string ModEventTypeName = "UnityEditor.AddressableAssets.Settings.AddressableAssetSettings+ModificationEvent, " + Asm;

        public static bool RegisterAsset(string groupName, string assetPath, string address, string logPrefix = nameof(WorldAddressablesAuthoringUtility))
        {
            if (string.IsNullOrWhiteSpace(groupName) || string.IsNullOrWhiteSpace(assetPath) || string.IsNullOrWhiteSpace(address))
            { Debug.LogWarning($"[{logPrefix}] Addressables registration requires group, asset path, and address."); return false; }

            var settings = Type.GetType(SettingsTypeName)?.GetProperty("Settings", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (settings == null) { Debug.LogWarning($"[{logPrefix}] AddressableAssetSettings is missing."); return false; }

            var group = FindOrCreateGroup(settings, groupName, logPrefix);
            if (group == null) return false;
            EnsureDefaultSchemas(group, logPrefix);

            var guid = AssetDatabase.AssetPathToGUID(assetPath);
            if (string.IsNullOrWhiteSpace(guid)) { Debug.LogWarning($"[{logPrefix}] Missing asset guid for {assetPath}."); return false; }

            var createEntry = settings.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "CreateOrMoveEntry" && m.GetParameters().Length == 4
                    && m.GetParameters()[0].ParameterType == typeof(string) && m.GetParameters()[1].ParameterType.IsInstanceOfType(group));
            var entry = createEntry?.Invoke(settings, new object[] { guid, group, false, false });
            if (entry == null) { Debug.LogWarning($"[{logPrefix}] Could not create/move Addressable entry."); return false; }

            var setAddr = entry.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "SetAddress" && m.GetParameters().Length is >= 1 and <= 2 && m.GetParameters()[0].ParameterType == typeof(string));
            setAddr?.Invoke(entry, setAddr.GetParameters().Length == 1 ? new object[] { address } : new object[] { address, true });

            var modType = Type.GetType(ModEventTypeName);
            var setDirty = modType == null ? null : settings.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "SetDirty" && m.GetParameters().Length is >= 3 and <= 4);
            if (setDirty != null)
            {
                var ev = Enum.Parse(modType, "EntryMoved");
                setDirty.Invoke(settings, setDirty.GetParameters().Length == 3 ? new[] { ev, entry, true } : new[] { ev, entry, true, true });
            }
            return true;
        }

        private static object FindOrCreateGroup(object settings, string groupName, string logPrefix)
        {
            var st = settings.GetType();
            var existing = st.GetMethod("FindGroup", new[] { typeof(string) })?.Invoke(settings, new object[] { groupName });
            if (existing != null) return existing;
            var create = st.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "CreateGroup" && m.GetParameters().Length == 6 && m.GetParameters()[0].ParameterType == typeof(string));
            if (create == null) { Debug.LogWarning($"[{logPrefix}] Could not find AddressableAssetSettings.CreateGroup."); return null; }
            return create.Invoke(settings, new object[] { groupName, false, false, true, null, SchemaTypeNames.Select(Type.GetType).Where(t => t != null).ToArray() });
        }

        private static void EnsureDefaultSchemas(object group, string logPrefix)
        {
            var gt = group.GetType();
            var get = gt.GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m => m.Name == "GetSchema" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            var add = gt.GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m => m.Name == "AddSchema" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            if (get == null || add == null) { Debug.LogWarning($"[{logPrefix}] Could not inspect Addressables group schemas."); return; }
            foreach (var st in SchemaTypeNames.Select(Type.GetType).Where(t => t != null))
                if (get.MakeGenericMethod(st).Invoke(group, null) == null) add.MakeGenericMethod(st).Invoke(group, null);
        }
    }
}
