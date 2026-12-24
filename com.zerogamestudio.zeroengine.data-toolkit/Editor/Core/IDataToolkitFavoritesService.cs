using System;
using System.Collections.Generic;
using Object = UnityEngine.Object;

namespace ZGS.DataToolkit.Editor
{
    /// <summary>
    /// Narrow optional service contract enabling bidirectional Favorites integration
    /// inside Data Manager without introducing any package dependency on Favorites.
    /// </summary>
    public interface IDataToolkitFavoritesService
    {
        event Action Changed;
        bool IsFavorited(string assetGuid);
        IReadOnlyCollection<string> GetFavoritedGuids();
        bool ToggleFavorite(Object asset, out bool isNowFavorited, out string statusMessage);
        bool ToggleFavoriteByPath(string assetPath, out bool isNowFavorited, out string statusMessage);
    }

    public static class DataToolkitFavoritesRegistry
    {
        private static IDataToolkitFavoritesService current;

        public static event Action ServiceChanged;

        public static IDataToolkitFavoritesService Current => current;

        public static void Register(IDataToolkitFavoritesService service)
        {
            if (ReferenceEquals(current, service))
                return;
            current = service;
            ServiceChanged?.Invoke();
        }

        public static void Unregister(IDataToolkitFavoritesService service)
        {
            if (service == null || !ReferenceEquals(current, service))
                return;
            current = null;
            ServiceChanged?.Invoke();
        }
    }
}
