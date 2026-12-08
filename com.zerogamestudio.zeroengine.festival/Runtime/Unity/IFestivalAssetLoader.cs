using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Owned instance returned by <see cref="IFestivalAssetLoader"/>. Calling <see cref="Release"/>
    /// must destroy the spawned instance and free any underlying asset handle.
    /// </summary>
    public interface IFestivalMountedHandle
    {
        GameObject Instance { get; }
        void Release();
    }

    /// <summary>
    /// Asset loading boundary used by <see cref="FestivalMountPoint"/>.
    /// Defaults to direct Prefab instantiation; hosts can inject an Addressables or pooled loader
    /// so off-season festivals keep zero memory footprint.
    /// </summary>
    public interface IFestivalAssetLoader
    {
        Task<IFestivalMountedHandle> MountAsync(
            string assetKey,
            GameObject directPrefab,
            Transform parent,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Context supplied to <see cref="IFestivalPreviewTarget"/> when applying a snapshot.
    /// </summary>
    public readonly struct FestivalApplyContext
    {
        public bool IsEditorPreview { get; }
        public IFestivalAssetLoader AssetLoader { get; }
        public Func<string, GameObject> EditorPrefabResolver { get; }

        public FestivalApplyContext(
            bool isEditorPreview,
            IFestivalAssetLoader assetLoader = null,
            Func<string, GameObject> editorPrefabResolver = null)
        {
            IsEditorPreview = isEditorPreview;
            AssetLoader = assetLoader;
            EditorPrefabResolver = editorPrefabResolver;
        }
    }

    /// <summary>
    /// Default synchronous prefab instantiator requiring no external packages.
    /// </summary>
    public sealed class DefaultPrefabFestivalAssetLoader : IFestivalAssetLoader
    {
        public static readonly DefaultPrefabFestivalAssetLoader Instance = new DefaultPrefabFestivalAssetLoader();

        public Task<IFestivalMountedHandle> MountAsync(
            string assetKey,
            GameObject directPrefab,
            Transform parent,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested || directPrefab == null)
                return Task.FromResult<IFestivalMountedHandle>(null);

            GameObject instance = Object.Instantiate(directPrefab, parent, worldPositionStays: false);
            return Task.FromResult<IFestivalMountedHandle>(new DirectInstanceHandle(instance));
        }

        private sealed class DirectInstanceHandle : IFestivalMountedHandle
        {
            public GameObject Instance { get; private set; }

            public DirectInstanceHandle(GameObject instance)
            {
                Instance = instance;
            }

            public void Release()
            {
                if (Instance == null)
                    return;

                if (Application.isPlaying)
                    Object.Destroy(Instance);
                else
                    Object.DestroyImmediate(Instance);

                Instance = null;
            }
        }
    }
}
