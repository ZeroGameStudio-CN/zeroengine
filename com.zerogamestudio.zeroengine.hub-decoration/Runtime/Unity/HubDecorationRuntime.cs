using System;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    /// <summary>
    /// Global runtime facade for ZeroEngine.HubDecoration.
    /// Resets cleanly on Domain Reload and Enter Play Mode without Domain Reload.
    /// </summary>
    public static class HubDecorationRuntime
    {
        private static HubPresentationAuthorityController _authority;
        private static HubDecorationCatalogAsset _catalogAsset;
        private static HubDecorationCatalog _catalog;
        private static IHubDecorationAssetLoader _assetLoader;
        private static IHubFestivalEntryAssetResolver _festivalAssetResolver;
        private static IHubLayoutStore _layoutStore;
        private static IDecorationOwnershipProvider _ownership;
        private static HubLayoutDocument _localDocument;

        public static HubPresentationAuthorityController Authority => _authority ??= new HubPresentationAuthorityController();
        public static HubDecorationCatalogAsset CatalogAsset => _catalogAsset;
        public static HubDecorationCatalog Catalog => _catalog;
        public static IHubDecorationAssetLoader AssetLoader => _assetLoader ?? DefaultPrefabHubDecorationAssetLoader.Instance;
        public static IHubFestivalEntryAssetResolver FestivalAssetResolver
        {
            get => _festivalAssetResolver;
            set => _festivalAssetResolver = value;
        }
        public static IHubLayoutStore LayoutStore => _layoutStore;
        public static IDecorationOwnershipProvider Ownership => _ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
        public static HubLayoutDocument LocalDocument => _localDocument ??= new HubLayoutDocument();
        public static bool IsInitialized { get; private set; }

        public static event Action<HubLayoutDocument> OnLocalDocumentCommitted;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void ResetStaticState()
        {
            _authority = null;
            _catalogAsset = null;
            _catalog = null;
            _assetLoader = null;
            _festivalAssetResolver = null;
            _layoutStore = null;
            _ownership = null;
            _localDocument = null;
            IsInitialized = false;
            OnLocalDocumentCommitted = null;
            HubDecorationSession.ResetTokenCounter();
        }

        public static void Initialize(
            HubDecorationCatalogAsset catalogAsset,
            IHubLayoutStore layoutStore = null,
            IDecorationOwnershipProvider ownership = null,
            IHubDecorationAssetLoader assetLoader = null)
        {
            _catalogAsset = catalogAsset;
            _catalog = catalogAsset != null ? catalogAsset.BuildCatalog() : new HubDecorationCatalog(Array.Empty<DecorationSpec>());
            _layoutStore = layoutStore ?? new InMemoryHubLayoutStore();
            _ownership = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            _assetLoader = assetLoader ?? DefaultPrefabHubDecorationAssetLoader.Instance;
            _authority ??= new HubPresentationAuthorityController();

            if (!_layoutStore.TryLoad(out _localDocument) || _localDocument == null)
                _localDocument = new HubLayoutDocument();

            _localDocument.ReconcileWithCatalog(_catalog);
            IsInitialized = true;
        }

        public static void ReloadLocalDocumentFromStore()
        {
            if (_layoutStore != null && _layoutStore.TryLoad(out HubLayoutDocument loaded) && loaded != null)
                _localDocument = loaded;
            else
                _localDocument = new HubLayoutDocument();

            if (_catalog != null)
                _localDocument.ReconcileWithCatalog(_catalog);
        }

        public static HubEditSession BeginEditSession(params HubRoomDescriptor[] rooms) =>
            new HubEditSession(
                rooms,
                _catalog,
                Ownership,
                _layoutStore,
                LocalDocument,
                authorityReader: () => Authority.Mode);

        public static void NotifyLocalDocumentCommitted(HubLayoutDocument committed)
        {
            if (committed == null || Authority.IsRemoteReadOnly)
                return;

            _localDocument = committed.Clone();
            OnLocalDocumentCommitted?.Invoke(_localDocument);
        }
    }
}
