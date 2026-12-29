using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Animation
{
    public enum AtlasResidencyStatus : byte
    {
        Unloaded = 0,
        Loading = 1,
        Ready = 2,
        Failed = 3,
        Released = 4
    }

    /// <summary>可插拔异步贴图加载后端（默认隔离具体资产管线，支持 Addressables 或测试桩）。</summary>
    public interface IAtlasTextureLoader
    {
        object BeginLoad(string key, Action<bool, Texture2D> onCompleted);
        void Release(object handle);
    }

    /// <summary>引用计数图集驻留租约，Dispose 幂等且防旧加载回调污染。</summary>
    public sealed class AtlasResidencyLease : IDisposable
    {
        private readonly AtlasResidencyService _service;
        private readonly string _key;
        private readonly uint _entryGeneration;
        private bool _disposed;

        internal AtlasResidencyLease(AtlasResidencyService service, string key, uint entryGeneration)
        {
            _service = service;
            _key = key;
            _entryGeneration = entryGeneration;
        }

        public string Key => _key;
        public AtlasResidencyStatus Status => _disposed ? AtlasResidencyStatus.Released : _service.GetStatus(_key, _entryGeneration);
        public Texture2D Texture => _disposed ? null : _service.GetTexture(_key, _entryGeneration);
        public bool IsReady => Status == AtlasResidencyStatus.Ready && Texture != null;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _service.ReleaseLease(_key, _entryGeneration);
        }
    }

    /// <summary>
    /// 图集异步驻留引用计数服务：
    /// 同一图集多角色共享单次加载，零引用立即释放，彻底杜绝过期回调或误卸载引发的显存泄漏。
    /// </summary>
    public sealed class AtlasResidencyService : IDisposable
    {
        private sealed class Entry
        {
            public uint Generation;
            public int RefCount;
            public AtlasResidencyStatus Status;
            public Texture2D Texture;
            public object Handle;
        }

        private readonly IAtlasTextureLoader _loader;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private uint _nextGeneration = 1u;
        private bool _disposed;

        public int TrackedCount => _entries.Count;

        public AtlasResidencyService(IAtlasTextureLoader loader)
        {
            _loader = loader ?? throw new ArgumentNullException(nameof(loader));
        }

        public AtlasResidencyLease Acquire(string key)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(AtlasResidencyService));
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("图集资源键不能为空。", nameof(key));
            }

            if (_entries.TryGetValue(key, out Entry existing))
            {
                existing.RefCount++;
                return new AtlasResidencyLease(this, key, existing.Generation);
            }

            uint gen = _nextGeneration++;
            if (gen == 0u) gen = _nextGeneration++;

            var entry = new Entry
            {
                Generation = gen,
                RefCount = 1,
                Status = AtlasResidencyStatus.Loading
            };
            _entries.Add(key, entry);

            try
            {
                entry.Handle = _loader.BeginLoad(key, (ok, tex) => OnLoadCompleted(key, gen, ok, tex));
            }
            catch
            {
                _entries.Remove(key);
                entry.Status = AtlasResidencyStatus.Failed;
                throw;
            }

            return new AtlasResidencyLease(this, key, gen);
        }

        public int GetRefCount(string key)
        {
            return key != null && _entries.TryGetValue(key, out Entry e) ? e.RefCount : 0;
        }

        internal AtlasResidencyStatus GetStatus(string key, uint generation)
        {
            if (_entries.TryGetValue(key, out Entry entry) && entry.Generation == generation)
            {
                return entry.Status;
            }

            return AtlasResidencyStatus.Released;
        }

        internal Texture2D GetTexture(string key, uint generation)
        {
            if (_entries.TryGetValue(key, out Entry entry) && entry.Generation == generation && entry.Status == AtlasResidencyStatus.Ready)
            {
                return entry.Texture;
            }

            return null;
        }

        internal void ReleaseLease(string key, uint generation)
        {
            if (!_entries.TryGetValue(key, out Entry entry) || entry.Generation != generation)
            {
                return;
            }

            entry.RefCount--;
            if (entry.RefCount > 0)
            {
                return;
            }

            _entries.Remove(key);
            entry.Status = AtlasResidencyStatus.Released;
            entry.Texture = null;
            if (entry.Handle != null)
            {
                _loader.Release(entry.Handle);
                entry.Handle = null;
            }
        }

        private void OnLoadCompleted(string key, uint generation, bool succeeded, Texture2D texture)
        {
            if (_disposed || !_entries.TryGetValue(key, out Entry entry) || entry.Generation != generation)
            {
                return;
            }

            if (succeeded && texture != null)
            {
                entry.Texture = texture;
                entry.Status = AtlasResidencyStatus.Ready;
            }
            else
            {
                entry.Texture = null;
                entry.Status = AtlasResidencyStatus.Failed;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (Entry entry in _entries.Values)
            {
                entry.Status = AtlasResidencyStatus.Released;
                entry.Texture = null;
                if (entry.Handle != null)
                {
                    _loader.Release(entry.Handle);
                    entry.Handle = null;
                }
            }

            _entries.Clear();
        }
    }
}
