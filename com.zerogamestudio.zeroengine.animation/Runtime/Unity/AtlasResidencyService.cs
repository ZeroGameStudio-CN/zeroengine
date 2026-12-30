using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Animation
{
    public interface IAtlasTextureLoader
    {
        object LoadAsync(string key, Action<Texture2D> onCompleted);
        void Release(object loadHandle);
    }

    public sealed class AtlasResidencyLease : IDisposable
    {
        private AtlasResidencyService _owner;
        private readonly string _key;
        private readonly uint _entryGen;
        private bool _disposed;

        internal AtlasResidencyLease(AtlasResidencyService owner, string key, uint gen) { _owner = owner; _key = key; _entryGen = gen; }
        public string Key => _key;
        public bool IsValid => !_disposed && _owner != null;
        public bool IsReady => IsValid && _owner.TryGetTexture(_key, _entryGen, out Texture2D t) && t != null;
        public Texture2D Texture => IsValid && _owner.TryGetTexture(_key, _entryGen, out Texture2D t) ? t : null;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _owner?.ReleaseKey(_key, _entryGen);
            _owner = null;
        }
    }

    /// <summary>引用计数图集异步驻留服务（含代次防陈旧回写与同步异常自清理）。</summary>
    public sealed class AtlasResidencyService : IDisposable
    {
        private sealed class Entry { public uint Gen; public int RefCount; public object Handle; public Texture2D Tex; }
        private readonly IAtlasTextureLoader _loader;
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private uint _nextGen = 1u;
        private bool _disposed;

        public int ActiveEntryCount => _entries.Count;
        public AtlasResidencyService(IAtlasTextureLoader loader) => _loader = loader ?? throw new ArgumentNullException(nameof(loader));

        public AtlasResidencyLease Acquire(string key)
        {
            if (_disposed || string.IsNullOrWhiteSpace(key)) return null;
            if (_entries.TryGetValue(key, out Entry e)) { e.RefCount++; return new AtlasResidencyLease(this, key, e.Gen); }

            uint gen = ++_nextGen == 0u ? ++_nextGen : _nextGen;
            e = new Entry { Gen = gen, RefCount = 1 };
            _entries.Add(key, e);
            try
            {
                e.Handle = _loader.LoadAsync(key, tex =>
                {
                    if (_disposed || !_entries.TryGetValue(key, out Entry cur) || cur.Gen != gen || cur.RefCount <= 0) return;
                    cur.Tex = tex;
                });
            }
            catch
            {
                _entries.Remove(key);
                throw;
            }
            return new AtlasResidencyLease(this, key, gen);
        }

        public int GetRefCount(string key) => !string.IsNullOrWhiteSpace(key) && _entries.TryGetValue(key, out Entry e) ? e.RefCount : 0;

        internal bool TryGetTexture(string key, uint gen, out Texture2D tex)
        {
            if (!_disposed && _entries.TryGetValue(key, out Entry e) && e.Gen == gen && e.RefCount > 0) { tex = e.Tex; return true; }
            tex = null; return false;
        }

        internal void ReleaseKey(string key, uint gen)
        {
            if (_disposed || !_entries.TryGetValue(key, out Entry e) || e.Gen != gen) return;
            if (--e.RefCount > 0) return;
            _entries.Remove(key);
            if (e.Handle != null) _loader.Release(e.Handle);
            e.Tex = null; e.Handle = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (Entry e in _entries.Values) if (e.Handle != null) _loader.Release(e.Handle);
            _entries.Clear();
        }
    }
}
