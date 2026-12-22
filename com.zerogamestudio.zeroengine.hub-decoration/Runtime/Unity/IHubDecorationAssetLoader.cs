using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.HubDecoration.Unity
{
    public interface IHubDecorationHandle
    {
        GameObject Instance { get; }
        void Release();
    }

    /// <summary>
    /// Host-pluggable asset loader for hub decorations (defaults to direct prefab instantiation;
    /// games can inject Addressables so unmounted decorations keep zero memory footprint).
    /// </summary>
    public interface IHubDecorationAssetLoader
    {
        Task<IHubDecorationHandle> MountAsync(
            string assetKey,
            GameObject directPrefab,
            Transform parent,
            CancellationToken cancellationToken);
    }

    /// <summary>
    /// Optional component interface implemented by decoration prefabs that support color/mesh variants.
    /// </summary>
    public interface IHubDecorationVariantReceiver
    {
        void ApplyHubDecorationVariant(string variantId);
    }

    /// <summary>
    /// Optional component interface allowing a stackable parent decoration to specify an explicit surface anchor.
    /// </summary>
    public interface IHubDecorationSurfaceAnchor
    {
        Transform SurfaceAnchorTransform { get; }
    }

    public sealed class DefaultPrefabHubDecorationAssetLoader : IHubDecorationAssetLoader
    {
        public static readonly DefaultPrefabHubDecorationAssetLoader Instance = new DefaultPrefabHubDecorationAssetLoader();

        public Task<IHubDecorationHandle> MountAsync(
            string assetKey,
            GameObject directPrefab,
            Transform parent,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested || directPrefab == null || parent == null)
                return Task.FromResult<IHubDecorationHandle>(null);

            GameObject instance = Object.Instantiate(directPrefab, parent, worldPositionStays: false);
            return Task.FromResult<IHubDecorationHandle>(new DirectHandle(instance));
        }

        private sealed class DirectHandle : IHubDecorationHandle
        {
            public GameObject Instance { get; private set; }

            public DirectHandle(GameObject instance) => Instance = instance;

            public void Release()
            {
                if (Instance == null)
                    return;

                GameObject obj = Instance;
                Instance = null;
                obj.SetActive(false);
                if (Application.isPlaying)
                    Object.Destroy(obj);
                else
                    Object.DestroyImmediate(obj);
            }
        }
    }
}
