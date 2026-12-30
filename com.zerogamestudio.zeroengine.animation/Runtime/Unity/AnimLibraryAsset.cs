using System;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>导入期烘焙的只读动作库资产（零 JSON 解析、零 GC 冷启动，支持多图集与 Addressables 地址）。</summary>
    public sealed class AnimLibraryAsset : ScriptableObject
    {
        [Serializable]
        public sealed class SecondaryTextureBinding
        {
            [SerializeField] private int _atlasIndex;
            [SerializeField] private AnimSecondaryMapKind _kind;
            [SerializeField] private Texture2D _texture;
            [SerializeField] private string _address;
            public int AtlasIndex => _atlasIndex;
            public AnimSecondaryMapKind Kind => _kind;
            public Texture2D Texture => _texture;
            public string Address => _address;
            public SecondaryTextureBinding(AnimSecondaryMapKind kind, Texture2D texture, string address, int atlasIndex = 0)
            { _atlasIndex = Math.Max(0, atlasIndex); _kind = kind; _texture = texture; _address = address ?? string.Empty; }
        }

        [SerializeField] private string _libraryId, _sourceHash, _sourceGeometryPath, _diffuseAddress;
        [SerializeField] private AnimLibraryBlob _blob;
        [SerializeField] private Texture2D[] _diffuseTextures = Array.Empty<Texture2D>();
        [SerializeField] private string[] _diffuseAddresses = Array.Empty<string>();
        [SerializeField] private SecondaryTextureBinding[] _secondaryTextures = Array.Empty<SecondaryTextureBinding>();
        [NonSerialized] private string _lastError;

        public string LibraryId => _libraryId;
        public string SourceHash => _sourceHash;
        public string SourceGeometryPath => _sourceGeometryPath;
        public string DiffuseAddress => GetDiffuseAddress(0);
        public Texture2D DiffuseTexture => GetDiffuseTexture(0);
        public Texture2D[] DiffuseTextures => _diffuseTextures;
        public SecondaryTextureBinding[] SecondaryTextures => _secondaryTextures;
        public string LastCompileError => _lastError;

        public Texture2D GetDiffuseTexture(int atlasIndex) => _diffuseTextures != null && (uint)atlasIndex < (uint)_diffuseTextures.Length ? _diffuseTextures[atlasIndex] : null;

        public string GetDiffuseAddress(int atlasIndex)
        {
            if (_diffuseAddresses != null && (uint)atlasIndex < (uint)_diffuseAddresses.Length && !string.IsNullOrWhiteSpace(_diffuseAddresses[atlasIndex]))
                return _diffuseAddresses[atlasIndex];
            return atlasIndex == 0 ? (_diffuseAddress ?? string.Empty) : string.Empty;
        }

        public Texture2D GetDirectSecondaryTexture(AnimSecondaryMapKind kind) => GetDirectSecondaryTexture(0, kind);

        public Texture2D GetDirectSecondaryTexture(int atlasIndex, AnimSecondaryMapKind kind)
        {
            if (_secondaryTextures == null) return null;
            Texture2D paletteFallback = null;
            for (int i = 0; i < _secondaryTextures.Length; i++)
            {
                SecondaryTextureBinding b = _secondaryTextures[i];
                if (b == null || b.Kind != kind) continue;
                if (b.AtlasIndex == atlasIndex) return b.Texture;
                if (kind == AnimSecondaryMapKind.Palette && b.AtlasIndex == 0 && paletteFallback == null) paletteFallback = b.Texture;
            }
            return paletteFallback;
        }

        public AnimLibraryBlob GetCompiled()
        {
            if (_blob != null && _blob.ClipCount > 0) { _blob.EnsureIndices(); _lastError = null; return _blob; }
            _lastError = "AnimLibraryAsset 尚未烘焙有效 AnimLibraryBlob。";
            return null;
        }

        public void InitializeImportedData(AnimLibraryBlob blob, Texture2D[] diffuseTextures, SecondaryTextureBinding[] secondaryTextures, string diffuseAddress = "", string[] diffuseAddresses = null)
        {
            _blob = blob; _libraryId = blob?.LibraryId.Raw ?? string.Empty; _sourceHash = blob?.SourceHash ?? string.Empty; _sourceGeometryPath = blob?.SourceGeometryPath ?? string.Empty;
            _diffuseTextures = diffuseTextures ?? Array.Empty<Texture2D>(); _secondaryTextures = secondaryTextures ?? Array.Empty<SecondaryTextureBinding>();
            _diffuseAddress = diffuseAddress ?? string.Empty;
            _diffuseAddresses = diffuseAddresses ?? (string.IsNullOrEmpty(_diffuseAddress) ? Array.Empty<string>() : new[] { _diffuseAddress });
            _lastError = null;
        }
    }
}
