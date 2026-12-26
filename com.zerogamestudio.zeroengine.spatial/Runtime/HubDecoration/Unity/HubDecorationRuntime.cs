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
        private static IDecorationOwnershipProvider _commitOwnership;
        private static HubLayoutDocument _localDocument;
        private static int _editSessionEpoch;
        private static Func<bool> _editSessionAllowedPredicate;
        private static IHubDecorationThumbnailProvider _sharedThumbnailProvider;
        private static HubDecorationCatalogAsset _sharedThumbnailCatalog;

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
            _commitOwnership = null;
            _localDocument = null;
            _editSessionEpoch = 0;
            _editSessionAllowedPredicate = null;
            DisposeSharedThumbnailProvider();
            IsInitialized = false;
            OnLocalDocumentCommitted = null;
            HubDecorationSession.ResetTokenCounter();
        }

        /// <summary>
        /// Returns a catalog-scoped persistent thumbnail provider shared across editor Open/Close cycles
        /// so opening the decoration workbench never repeats synchronous offscreen captures (F3).
        /// Automatically disposed on catalog change or <see cref="ResetStaticState"/>.
        /// </summary>
        public static IHubDecorationThumbnailProvider GetOrCreateSharedThumbnailProvider(
            Func<IHubDecorationThumbnailProvider> customFactory = null)
        {
            if (_sharedThumbnailProvider != null && ReferenceEquals(_sharedThumbnailCatalog, _catalogAsset))
                return _sharedThumbnailProvider;

            DisposeSharedThumbnailProvider();
            _sharedThumbnailCatalog = _catalogAsset;
            _sharedThumbnailProvider = customFactory != null
                ? customFactory()
                : new DefaultHubDecorationThumbnailProvider(_catalogAsset, AssetLoader, enableOffscreenRender: Application.isPlaying);
            return _sharedThumbnailProvider;
        }

        public static void DisposeSharedThumbnailProvider()
        {
            if (_sharedThumbnailProvider != null)
            {
                try { _sharedThumbnailProvider.Dispose(); }
                catch { /* Ignore teardown exceptions on static reset */ }
                _sharedThumbnailProvider = null;
            }
            _sharedThumbnailCatalog = null;
        }

        public static void Initialize(
            HubDecorationCatalogAsset catalogAsset,
            IHubLayoutStore layoutStore = null,
            IDecorationOwnershipProvider ownership = null,
            IHubDecorationAssetLoader assetLoader = null,
            IDecorationOwnershipProvider commitOwnership = null)
        {
            if (!ReferenceEquals(_catalogAsset, catalogAsset))
                DisposeSharedThumbnailProvider();
            _catalogAsset = catalogAsset;
            _catalog = catalogAsset != null ? catalogAsset.BuildCatalog() : new HubDecorationCatalog(Array.Empty<DecorationSpec>());
            _layoutStore = layoutStore ?? new InMemoryHubLayoutStore();
            _ownership = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            _commitOwnership = commitOwnership;
            _assetLoader = assetLoader ?? DefaultPrefabHubDecorationAssetLoader.Instance;
            _authority ??= new HubPresentationAuthorityController();
            _editSessionEpoch++;

            if (!_layoutStore.TryLoad(out _localDocument) || _localDocument == null)
                _localDocument = new HubLayoutDocument();

            _localDocument.ReconcileWithCatalog(_catalog);
            IsInitialized = true;
        }

        /// <summary>
        /// Replaces the active layout store (e.g., on save-slot switch or feature reactivation),
        /// invalidating any previously issued edit sessions so stale sessions become read-only immediately.
        /// </summary>
        public static void ReplaceLayoutStore(IHubLayoutStore layoutStore, bool reloadDocument = true)
        {
            _layoutStore = layoutStore ?? new InMemoryHubLayoutStore();
            _editSessionEpoch++;
            if (reloadDocument)
                ReloadLocalDocumentFromStore();
        }

        /// <summary>
        /// Optional predicate evaluated dynamically by issued <see cref="HubEditSession"/> instances.
        /// When returning false (e.g., feature gate disabled), sessions fail closed as read-only.
        /// </summary>
        public static void SetEditSessionAllowedPredicate(Func<bool> predicate) =>
            _editSessionAllowedPredicate = predicate;

        /// <summary>
        /// Immediately invalidates all previously issued <see cref="HubEditSession"/> instances so they
        /// cannot mutate or commit after a lifecycle boundary (feature deactivation, slot switch, etc.).
        /// </summary>
        public static void InvalidateActiveEditSessions() => _editSessionEpoch++;

        public static void ReloadLocalDocumentFromStore()
        {
            _editSessionEpoch++;
            if (_layoutStore != null && _layoutStore.TryLoad(out HubLayoutDocument loaded) && loaded != null)
                _localDocument = loaded;
            else
                _localDocument = new HubLayoutDocument();

            if (_catalog != null)
                _localDocument.ReconcileWithCatalog(_catalog);
        }

        public static HubEditSession BeginEditSession(params HubRoomDescriptor[] rooms)
        {
            int capturedEpoch = _editSessionEpoch;
            IHubLayoutStore boundStore = _layoutStore;
            return new HubEditSession(
                rooms,
                _catalog,
                Ownership,
                boundStore,
                LocalDocument,
                authorityReader: () =>
                {
                    if (Authority.IsReadOnly)
                        return Authority.Mode;
                    if (capturedEpoch != _editSessionEpoch)
                        return HubAuthorityMode.RemoteReadOnly;
                    if (_editSessionAllowedPredicate != null && !_editSessionAllowedPredicate())
                        return HubAuthorityMode.RemoteReadOnly;
                    return Authority.Mode;
                },
                commitOwnership: _commitOwnership);
        }

        public static void NotifyLocalDocumentCommitted(HubLayoutDocument committed)
        {
            if (committed == null || Authority.IsReadOnly)
                return;

            _localDocument = committed.Clone();
            OnLocalDocumentCommitted?.Invoke(_localDocument);
        }
    }
}
