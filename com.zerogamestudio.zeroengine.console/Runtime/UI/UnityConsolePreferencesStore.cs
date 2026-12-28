using System;
using UnityEngine;

namespace ZeroEngine.Console.UI
{
    /// <summary>
    /// Unity PlayerPrefs-backed preferences store for <see cref="NativeConsole"/>.
    /// Scoped per profile key so distinct projects/profiles do not collide.
    /// </summary>
    public sealed class UnityConsolePreferencesStore : IConsolePreferencesStore
    {
        private readonly string prefsKey;

        public UnityConsolePreferencesStore(string profileKey = "default")
        {
            string normalized = string.IsNullOrWhiteSpace(profileKey) ? "default" : profileKey.Trim();
            prefsKey = "ZE.Console.Prefs.v1." + normalized;
        }

        public bool TryLoad(out ConsolePreferencesData data)
        {
            data = null;
            try
            {
                if (!PlayerPrefs.HasKey(prefsKey)) return false;
                string json = PlayerPrefs.GetString(prefsKey, string.Empty);
                if (string.IsNullOrWhiteSpace(json)) return false;
                var loaded = JsonUtility.FromJson<ConsolePreferencesData>(json);
                if (loaded == null) return false;
                loaded.Normalize();
                data = loaded;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public void Save(ConsolePreferencesData data)
        {
            if (data == null) return;
            try
            {
                var copy = data.Clone();
                copy.Normalize();
                PlayerPrefs.SetString(prefsKey, JsonUtility.ToJson(copy));
                PlayerPrefs.Save();
            }
            catch (Exception)
            {
                // Preferences persistence is best-effort and must never break console operation.
            }
        }
    }
}
