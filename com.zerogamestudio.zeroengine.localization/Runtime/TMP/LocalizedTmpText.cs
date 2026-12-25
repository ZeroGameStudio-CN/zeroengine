using System;
using TMPro;
using UnityEngine;

namespace ZeroEngine.Localization.Tmp
{
    /// <summary>Drop-in zero-glue TMP text binder driven by <see cref="RuntimeLocalizationHub"/> and <see cref="LocalizedTmpFontRouter"/>.</summary>
    [DisallowMultipleComponent]
    public sealed class LocalizedTmpText : MonoBehaviour
    {
        [SerializeField] private TMP_Text _targetText;
        [SerializeField] private string _tableId = string.Empty;
        [SerializeField] private string _entryKey = string.Empty;
        [SerializeField] private bool _autoRouteFont = true;
        [SerializeField] private TmpFontLocaleConfig _overrideFontConfig;

        [NonSerialized] private object[] _arguments;
        [NonSerialized] private bool _subscribed;

        public LocKey Key => new LocKey(_tableId, _entryKey);
        public TMP_Text TargetText => _targetText != null ? _targetText : (_targetText = GetComponent<TMP_Text>());
        public bool IsSubscribed => _subscribed;

        private void OnEnable() { Bind(); Refresh(); }
        private void OnDisable() => Unbind();
        private void OnDestroy() => Unbind();

        public void Bind()
        {
            if (_subscribed) return;
            RuntimeLocalizationHub.ActiveLocaleChanged += OnLocaleChanged;
            RuntimeLocalizationHub.CatalogChanged += OnCatalogChanged;
            TmpFontRouteRegistry.ConfigChanged += OnFontConfigChanged;
            _subscribed = true;
        }

        public void Unbind()
        {
            if (!_subscribed) return;
            RuntimeLocalizationHub.ActiveLocaleChanged -= OnLocaleChanged;
            RuntimeLocalizationHub.CatalogChanged -= OnCatalogChanged;
            TmpFontRouteRegistry.ConfigChanged -= OnFontConfigChanged;
            _subscribed = false;
        }

        public void SetKey(LocKey key, params object[] arguments) { _tableId = key.TableId; _entryKey = key.EntryKey; _arguments = arguments != null && arguments.Length > 0 ? arguments : null; Refresh(); }
        public void SetKey(string tableId, string entryKey, params object[] arguments) => SetKey(new LocKey(tableId, entryKey), arguments);
        public void SetArguments(params object[] arguments) { _arguments = arguments != null && arguments.Length > 0 ? arguments : null; Refresh(); }

        public void Refresh()
        {
            var text = TargetText;
            if (text == null) return;
            if (_autoRouteFont)
            {
                var cfg = _overrideFontConfig != null ? _overrideFontConfig : TmpFontRouteRegistry.Current;
                if (cfg != null) LocalizedTmpFontRouter.ApplyToText(text, cfg, RuntimeLocalizationHub.ActiveLocaleCode);
            }
            var key = Key;
            if (!key.IsValid) return;
            text.text = (_arguments != null && _arguments.Length > 0)
                ? RuntimeLocalizationHub.GetFormattedOrFallback(key, _arguments)
                : RuntimeLocalizationHub.GetOrFallback(key);
        }

        private void OnLocaleChanged(LocaleProfile prev, LocaleProfile cur) => RefreshIfAlive();
        private void OnCatalogChanged(ILocalizationCatalog cat) => RefreshIfAlive();
        private void OnFontConfigChanged() => RefreshIfAlive();
        private void RefreshIfAlive() { if (this == null) { Unbind(); return; } if (isActiveAndEnabled) Refresh(); }
    }
}
