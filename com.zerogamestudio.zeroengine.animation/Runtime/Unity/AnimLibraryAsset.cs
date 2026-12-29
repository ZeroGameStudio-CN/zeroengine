using System;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation
{
    /// <summary>
    /// 由 .animlib ScriptedImporter 自动生成的只读动作库资产（唯一真源为对应的 .animlib JSON 文件）。
    /// 零外部包依赖：同时支持直接贴图引用与字符串地址键（可由 Addressables 或自定义加载器解析）。
    /// </summary>
    public sealed class AnimLibraryAsset : ScriptableObject
    {
        [Serializable]
        public sealed class SecondaryTextureBinding
        {
            [SerializeField, InspectorName("贴图语义")] private AnimSecondaryMapKind _kind;
            [SerializeField, InspectorName("直接贴图（可选）")] private Texture2D _texture;
            [SerializeField, InspectorName("资源地址键（可选）")] private string _address;

            public AnimSecondaryMapKind Kind => _kind;
            public Texture2D Texture => _texture;
            public string Address => _address;

            public SecondaryTextureBinding(AnimSecondaryMapKind kind, Texture2D texture, string address)
            {
                _kind = kind;
                _texture = texture;
                _address = address ?? string.Empty;
            }
        }

        [Header("来源校验（由 ScriptedImporter 自动写入，请勿手工修改）")]
        [SerializeField, InspectorName("动作库 ID")] private string _libraryId;
        [SerializeField, InspectorName("来源 SHA-256 哈希")] private string _sourceHash;
        [SerializeField, InspectorName("上游几何路径")] private string _sourceGeometryPath;
        [SerializeField, HideInInspector] private string _canonicalJson;

        [Header("配对贴图绑定")]
        [SerializeField, InspectorName("漫反射图集（直接引用）")] private Texture2D _diffuseTexture;
        [SerializeField, InspectorName("漫反射资源地址键（可选）")] private string _diffuseAddressKey;
        [SerializeField, InspectorName("配对附加贴图列表")] private SecondaryTextureBinding[] _secondaryTextures = Array.Empty<SecondaryTextureBinding>();

        [NonSerialized] private AnimLibraryDef _compiled;
        [NonSerialized] private string _compileError;

        public string LibraryId => _libraryId;
        public string SourceHash => _sourceHash;
        public string SourceGeometryPath => _sourceGeometryPath;
        public string CanonicalJson => _canonicalJson;
        public Texture2D DiffuseTexture => _diffuseTexture;
        public string DiffuseAddressKey => _diffuseAddressKey;
        public SecondaryTextureBinding[] SecondaryTextures => _secondaryTextures;
        public string LastCompileError => _compileError;

        public AnimLibraryDef GetCompiled()
        {
            if (_compiled != null)
            {
                return _compiled;
            }

            if (string.IsNullOrEmpty(_canonicalJson))
            {
                _compileError = "AnimLibraryAsset 缺少 canonical JSON 载荷。";
                return null;
            }

            if (AnimLibraryJsonParser.TryParse(_canonicalJson, out AnimLibraryDef parsed, out string error))
            {
                _compiled = parsed;
                _compileError = null;
                return _compiled;
            }

            _compileError = error;
            return null;
        }

        public Texture2D GetDirectSecondaryTexture(AnimSecondaryMapKind kind)
        {
            if (_secondaryTextures == null)
            {
                return null;
            }

            for (int i = 0; i < _secondaryTextures.Length; i++)
            {
                SecondaryTextureBinding binding = _secondaryTextures[i];
                if (binding != null && binding.Kind == kind)
                {
                    return binding.Texture;
                }
            }

            return null;
        }

        public void InitializeImportedData(
            string libraryId,
            string sourceHash,
            string sourceGeometryPath,
            string canonicalJson,
            Texture2D diffuseTexture,
            SecondaryTextureBinding[] secondaryTextures,
            string diffuseAddressKey = "")
        {
            _libraryId = libraryId ?? string.Empty;
            _sourceHash = sourceHash ?? string.Empty;
            _sourceGeometryPath = sourceGeometryPath ?? string.Empty;
            _canonicalJson = canonicalJson ?? string.Empty;
            _diffuseTexture = diffuseTexture;
            _diffuseAddressKey = diffuseAddressKey ?? string.Empty;
            _secondaryTextures = secondaryTextures ?? Array.Empty<SecondaryTextureBinding>();
            _compiled = null;
            _compileError = null;
        }
    }
}
