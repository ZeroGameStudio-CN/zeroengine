using System;
using UnityEngine;

namespace ZeroEngine.Localization.Tmp
{
    /// <summary>Automatically re-applies TMP locale font routing to a UI subtree on locale or font-config changes.</summary>
    public sealed class RuntimeLocalizationTmpSync : MonoBehaviour
    {
        [SerializeField] private TmpFontLocaleConfig _overrideConfig;
        [SerializeField] private bool _applyOnEnable = true;
        [NonSerialized] private bool _subscribed;

        public bool IsSubscribed => _subscribed;

        private void OnEnable() { Bind(); if (_applyOnEnable) ApplyNow(); }
        private void OnDisable() => Unbind();
        private void OnDestroy() => Unbind();

        public void Bind()
        {
            if (_subscribed) return;
            RuntimeLocalizationHub.ActiveLocaleChanged += OnLocaleChanged;
            TmpFontRouteRegistry.ConfigChanged += OnConfigChanged;
            _subscribed = true;
        }

        public void Unbind()
        {
            if (!_subscribed) return;
            RuntimeLocalizationHub.ActiveLocaleChanged -= OnLocaleChanged;
            TmpFontRouteRegistry.ConfigChanged -= OnConfigChanged;
            _subscribed = false;
        }

        public void ApplyNow()
        {
            var cfg = _overrideConfig != null ? _overrideConfig : TmpFontRouteRegistry.Current;
            if (cfg != null) LocalizedTmpFontRouter.ApplyTo(gameObject, cfg, RuntimeLocalizationHub.ActiveLocaleCode);
        }

        private void OnLocaleChanged(LocaleProfile prev, LocaleProfile cur) => ApplyIfAlive();
        private void OnConfigChanged() => ApplyIfAlive();
        private void ApplyIfAlive() { if (this == null) { Unbind(); return; } if (isActiveAndEnabled) ApplyNow(); }
    }
}
