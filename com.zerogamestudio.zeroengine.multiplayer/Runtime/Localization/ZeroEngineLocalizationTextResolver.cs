#if ZE_MULTIPLAYER_HAS_LOCALIZATION
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Localization;
using ZeroEngine.Multiplayer.Presentation;

namespace ZeroEngine.Multiplayer.Localization
{
    /// <summary>
    /// Bridges <see cref="IMultiplayerTextResolver"/> onto ZE.Localization's <see cref="LocalizationManager"/>.
    /// Avoids auto-creating singleton GameObjects when no manager exists in the scene and falls back
    /// safely to the supplied fallback resolver when the manager is absent or a key is missing.
    /// </summary>
    public sealed class ZeroEngineLocalizationTextResolver : IMultiplayerTextResolver
    {
        private readonly string _tableName;
        private readonly IMultiplayerTextResolver _fallback;
        private readonly LocalizationManager _explicitManager;

        public ZeroEngineLocalizationTextResolver(
            string tableName = "Multiplayer",
            IMultiplayerTextResolver fallback = null,
            LocalizationManager manager = null)
        {
            _tableName = string.IsNullOrWhiteSpace(tableName) ? "Multiplayer" : tableName.Trim();
            _fallback = fallback ?? DelegateMultiplayerTextResolver.Identity;
            _explicitManager = manager;
        }

        public string TableName => _tableName;

        public string Resolve(string key, IReadOnlyList<string> arguments = null)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            LocalizationManager manager = _explicitManager != null
                ? _explicitManager
                : Object.FindFirstObjectByType<LocalizationManager>();
            if (manager == null)
            {
                return _fallback.Resolve(key, arguments);
            }

            string resolved;
            if (arguments == null || arguments.Count == 0)
            {
                resolved = manager.GetString(_tableName, key);
            }
            else
            {
                object[] boxed = new object[arguments.Count];
                for (int i = 0; i < arguments.Count; i++)
                {
                    boxed[i] = arguments[i] ?? string.Empty;
                }

                resolved = manager.GetString(_tableName, key, boxed);
            }

            return string.IsNullOrEmpty(resolved) || string.Equals(resolved, key, System.StringComparison.Ordinal)
                ? _fallback.Resolve(key, arguments)
                : resolved;
        }
    }
}
#endif
