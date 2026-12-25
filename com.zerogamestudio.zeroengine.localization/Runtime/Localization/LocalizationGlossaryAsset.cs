using System;
using UnityEngine;

namespace ZeroEngine.Localization
{
    /// <summary>Unity asset holding canonical terminology glossary JSON for manifests, Editor/CI audits, and Description {term:} lookup.</summary>
    [CreateAssetMenu(fileName = "LocalizationGlossary", menuName = "ZeroEngine/Localization/Localization Glossary Asset")]
    public sealed class LocalizationGlossaryAsset : ScriptableObject
    {
        [SerializeField] private string _sourceJsonPath = string.Empty;
        [SerializeField, TextArea(8, 24)] private string _glossaryJson = "{\"schemaVersion\":1,\"terms\":[]}";
        [NonSerialized] private LocalizationGlossary _cached;

        public string SourceJsonPath { get => _sourceJsonPath; set => _sourceJsonPath = value ?? ""; }
        public string GlossaryJson => _glossaryJson;
        private void OnEnable() => _cached = null;

        public LocalizationGlossary ToGlossary() =>
            _cached ??= string.IsNullOrWhiteSpace(_glossaryJson) ? LocalizationGlossary.Empty : LocalizationGlossaryCodec.FromJson(_glossaryJson);

        public void SetFromGlossary(LocalizationGlossary glossary) { _cached = glossary ?? LocalizationGlossary.Empty; _glossaryJson = LocalizationGlossaryCodec.ToJson(_cached, true); }
        public void SetRawJson(string json) { _glossaryJson = json ?? ""; _cached = null; }
    }
}
