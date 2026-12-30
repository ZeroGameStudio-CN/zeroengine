using System;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// 导入期烘焙的只读动作库资产（v2.1）：直接序列化扁平 AnimLibraryBlob、每图集独立次级贴图与每图集 Addressables 地址，
    /// 运行时 0 JSON 解析、0 GC 冷启动，全面支持多图集（AtlasIndex >= 0）法线/自发光/遮罩/调色板与流式加载。
    /// </summary>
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

        [SerializeField] private string _libraryId;
        [SerializeField] private string _sourceHash;
        [SerializeField] private string _sourceGeometryPath;
        [SerializeField] private AnimLibraryBlob _blob;
        [SerializeField] private Texture2D[] _diffuseTextures = Array.Empty<Texture2D>();
        [SerializeField] private string _diffuseAddress;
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

        public Texture2D GetDiffuseTexture(int atlasIndex)
            => _diffuseTextures != null && (uint)atlasIndex < (uint)_diffuseTextures.Length ? _diffuseTextures[atlasIndex] : null;

        public string GetDiffuseAddress(int atlasIndex)
        {
            if (_diffuseAddresses != null && (uint)atlasIndex < (uint)_diffuseAddresses.Length && !string.IsNullOrWhiteSpace(_diffuseAddresses[atlasIndex]))
                return _diffuseAddresses[atlasIndex];
            return atlasIndex == 0 ? (_diffuseAddress ?? string.Empty) : string.Empty;
        }

        public Texture2D GetDirectSecondaryTexture(AnimSecondaryMapKind kind) => GetDirectSecondaryTexture(0, kind);

        /// <summary>按图集索引精确查询配对次级贴图（严格隔离 AtlasIndex，绝不把 Atlas 0 法线错绑到附加图集）。</summary>
        public Texture2D GetDirectSecondaryTexture(int atlasIndex, AnimSecondaryMapKind kind)
        {
            if (_secondaryTextures == null) return null;
            for (int i = 0; i < _secondaryTextures.Length; i++)
            {
                SecondaryTextureBinding b = _secondaryTextures[i];
                if (b != null && b.AtlasIndex == atlasIndex && b.Kind == kind) return b.Texture;
            }
            // Palette LUT 属于角色级调色板，允许跨图集回落至图集 0 共享调色板
            if (kind == AnimSecondaryMapKind.Palette && atlasIndex != 0)
            {
                for (int i = 0; i < _secondaryTextures.Length; i++)
                {
                    SecondaryTextureBinding b = _secondaryTextures[i];
                    if (b != null && b.AtlasIndex == 0 && b.Kind == AnimSecondaryMapKind.Palette) return b.Texture;
                }
            }
            return null;
        }

        /// <summary>O(1) 返回导入期已烘焙的扁平 AnimLibraryBlob（零 JSON 解析）。</summary>
        public AnimLibraryBlob GetCompiled()
        {
            if (_blob != null && _blob.ClipCount > 0)
            {
                _blob.EnsureIndices();
                _lastError = null;
                return _blob;
            }
            _lastError = "AnimLibraryAsset 尚未烘焙有效 AnimLibraryBlob。";
            return null;
        }

        public void InitializeImportedData(
            AnimLibraryBlob blob,
            Texture2D[] diffuseTextures,
            SecondaryTextureBinding[] secondaryTextures,
            string diffuseAddress = "",
            string[] diffuseAddresses = null)
        {
            _blob = blob;
            _libraryId = blob != null ? blob.LibraryId.Raw : string.Empty;
            _sourceHash = blob != null ? blob.SourceHash : string.Empty;
            _sourceGeometryPath = blob != null ? blob.SourceGeometryPath : string.Empty;
            _diffuseTextures = diffuseTextures ?? Array.Empty<Texture2D>();
            _secondaryTextures = secondaryTextures ?? Array.Empty<SecondaryTextureBinding>();
            _diffuseAddress = diffuseAddress ?? string.Empty;
            _diffuseAddresses = diffuseAddresses ?? (string.IsNullOrEmpty(_diffuseAddress) ? Array.Empty<string>() : new[] { _diffuseAddress });
            _lastError = null;
        }
    }
}
