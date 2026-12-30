using System;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// 导入期烘焙的只读动作库资产：直接序列化扁平 AnimLibraryBlob，运行时 0 JSON 解析、0 GC 冷启动。
    /// </summary>
    public sealed class AnimLibraryAsset : ScriptableObject
    {
        [Serializable]
        public sealed class SecondaryTextureBinding
        {
            [SerializeField] private AnimSecondaryMapKind _kind;
            [SerializeField] private Texture2D _texture;
            [SerializeField] private string _address;
            public AnimSecondaryMapKind Kind => _kind;
            public Texture2D Texture => _texture;
            public string Address => _address;
            public SecondaryTextureBinding(AnimSecondaryMapKind kind, Texture2D texture, string address)
            { _kind = kind; _texture = texture; _address = address ?? string.Empty; }
        }

        [SerializeField] private string _libraryId;
        [SerializeField] private string _sourceHash;
        [SerializeField] private string _sourceGeometryPath;
        [SerializeField] private AnimLibraryBlob _blob;
        [SerializeField] private Texture2D[] _diffuseTextures = Array.Empty<Texture2D>();
        [SerializeField] private string _diffuseAddress;
        [SerializeField] private SecondaryTextureBinding[] _secondaryTextures = Array.Empty<SecondaryTextureBinding>();

        [NonSerialized] private string _lastError;

        public string LibraryId => _libraryId;
        public string SourceHash => _sourceHash;
        public string SourceGeometryPath => _sourceGeometryPath;
        public string DiffuseAddress => _diffuseAddress;
        public Texture2D DiffuseTexture => GetDiffuseTexture(0);
        public Texture2D[] DiffuseTextures => _diffuseTextures;
        public SecondaryTextureBinding[] SecondaryTextures => _secondaryTextures;
        public string LastCompileError => _lastError;

        public Texture2D GetDiffuseTexture(int atlasIndex)
            => _diffuseTextures != null && (uint)atlasIndex < (uint)_diffuseTextures.Length ? _diffuseTextures[atlasIndex] : null;

        public Texture2D GetDirectSecondaryTexture(AnimSecondaryMapKind kind)
        {
            if (_secondaryTextures == null) return null;
            for (int i = 0; i < _secondaryTextures.Length; i++)
                if (_secondaryTextures[i] != null && _secondaryTextures[i].Kind == kind) return _secondaryTextures[i].Texture;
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
            string diffuseAddress = "")
        {
            _blob = blob;
            _libraryId = blob != null ? blob.LibraryId.Raw : string.Empty;
            _sourceHash = blob != null ? blob.SourceHash : string.Empty;
            _sourceGeometryPath = blob != null ? blob.SourceGeometryPath : string.Empty;
            _diffuseTextures = diffuseTextures ?? Array.Empty<Texture2D>();
            _secondaryTextures = secondaryTextures ?? Array.Empty<SecondaryTextureBinding>();
            _diffuseAddress = diffuseAddress ?? string.Empty;
            _lastError = null;
        }
    }
}
