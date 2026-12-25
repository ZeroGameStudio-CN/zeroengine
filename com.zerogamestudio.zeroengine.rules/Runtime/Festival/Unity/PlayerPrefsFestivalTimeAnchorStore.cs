using System;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Default Unity-side persistence store for <see cref="FestivalTimeAnchorRecord"/> using <see cref="PlayerPrefs"/>.
    /// Hosts with isolated slot/global storage may supply their own <see cref="IFestivalTimeAnchorStore"/>.
    /// </summary>
    public sealed class PlayerPrefsFestivalTimeAnchorStore : IFestivalTimeAnchorStore
    {
        private const string DefaultKey = "ZeroEngine.Festival.TimeAnchor.v1";
        private readonly string _prefsKey;

        [Serializable]
        private struct SerializedRecord
        {
            public long highWaterUtcTicks;
            public long lastVerifiedUtcTicks;
            public string signature;
        }

        public PlayerPrefsFestivalTimeAnchorStore(string prefsKey = DefaultKey)
        {
            _prefsKey = string.IsNullOrWhiteSpace(prefsKey) ? DefaultKey : prefsKey.Trim();
        }

        public bool TryLoad(out FestivalTimeAnchorRecord record)
        {
            record = default;
            if (!PlayerPrefs.HasKey(_prefsKey))
                return false;

            string json = PlayerPrefs.GetString(_prefsKey, string.Empty);
            if (string.IsNullOrWhiteSpace(json))
                return false;

            try
            {
                SerializedRecord dto = JsonUtility.FromJson<SerializedRecord>(json);
                record = new FestivalTimeAnchorRecord(dto.highWaterUtcTicks, dto.lastVerifiedUtcTicks, dto.signature);
                return true;
            }
            catch
            {
                // Return a record with empty signature so TrustedFestivalClock detects payload tampering.
                record = new FestivalTimeAnchorRecord(0L, 0L, string.Empty);
                return true;
            }
        }

        public void Save(FestivalTimeAnchorRecord record)
        {
            if (!Application.isPlaying)
                return;

            var dto = new SerializedRecord
            {
                highWaterUtcTicks = record.HighWaterUtcTicks,
                lastVerifiedUtcTicks = record.LastVerifiedUtcTicks,
                signature = record.Signature ?? string.Empty
            };

            PlayerPrefs.SetString(_prefsKey, JsonUtility.ToJson(dto));
            PlayerPrefs.Save();
        }
    }
}
