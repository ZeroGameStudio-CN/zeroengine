using System;
using System.IO;
using UnityEngine;

namespace POB.Extraction
{
    public static class ExtractionProfileSerialization
    {
        public static string ToJson(ExtractionProfileSaveData profile)
        {
            ValidateInventoryState(profile);
            return JsonUtility.ToJson(profile);
        }

        public static ExtractionProfileSaveData FromJson(string json)
        {
            var profile = JsonUtility.FromJson<ExtractionProfileSaveData>(json);
            if (profile == null) return null;
            ValidateInventoryState(profile);

            // JsonUtility 不会为普通 JSON 应用 FormerlySerializedAs。v0/v1 先用仅含旧字段的
            // envelope 读取 Loadout，再交给唯一 migrator；v2 只保存 CarryGrid，不保留双份网格。
            if (profile.SchemaVersion < 2)
            {
                var legacy = JsonUtility.FromJson<LegacyProfileV1Envelope>(json);
                if (legacy?.Loadout != null)
                    profile.CarryGrid = legacy.Loadout;
            }

            profile.EnsureInitialized();
            return profile;
        }

        private static void ValidateInventoryState(ExtractionProfileSaveData profile)
        {
            if (profile?.Items?.Entries == null || profile.SchemaVersion > ExtractionProfileSaveData.CurrentSchemaVersion) return;
            foreach (var item in profile.Items.Entries)
                if (item != null && !item.IsInventoryStateValid) throw new InvalidDataException("Invalid inventory state on item " + item.InstanceId);
        }

        [Serializable]
        private sealed class LegacyProfileV1Envelope
        {
            public ExtractionItemGrid Loadout;
        }
    }
}
