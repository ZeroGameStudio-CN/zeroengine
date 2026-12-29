using System;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace ZeroEngine.Animation
{
    /// <summary>基于 Unity Addressables 的可选图集异步加载器（仅在安装 com.unity.addressables 时自动编译）。</summary>
    public sealed class AddressablesAtlasTextureLoader : IAtlasTextureLoader
    {
        public object BeginLoad(string key, Action<bool, Texture2D> onCompleted)
        {
            AsyncOperationHandle<Texture2D> handle = Addressables.LoadAssetAsync<Texture2D>(key);
            handle.Completed += op =>
            {
                bool ok = op.IsValid() && op.Status == AsyncOperationStatus.Succeeded && op.Result != null;
                onCompleted?.Invoke(ok, ok ? op.Result : null);
            };
            return handle;
        }

        public void Release(object handle)
        {
            if (handle is AsyncOperationHandle<Texture2D> typed && typed.IsValid())
            {
                Addressables.Release(typed);
            }
        }
    }
}
