using System;
using TMPro;
using UnityEngine;

namespace ZeroEngine.InputHints
{
    [CreateAssetMenu(menuName = "ZeroEngine/UI and Presentation/Input/Input Hint Style")]
    public sealed class InputHintStyle : ScriptableObject
    {
        [Serializable]
        private struct Glyph
        {
            public string controlId;
            public string variant;
            public Sprite sprite;
        }

        [SerializeField] private Sprite keycap;
        [SerializeField] private TMP_FontAsset font;
        [SerializeField] private Color darkInk = new(0.12f, 0.11f, 0.1f, 1f);
        [SerializeField] private Color lightInk = new(0.92f, 0.89f, 0.82f, 1f);
        [SerializeField] private Vector2 labelArea = new(0.8f, 0.75f);
        [SerializeField] private bool useOnlyThemeGlyphs;
        [SerializeField] private Glyph[] glyphs = Array.Empty<Glyph>();

        public Sprite Keycap => keycap;
        public TMP_FontAsset Font => font;
        internal bool UseOnlyThemeGlyphs => useOnlyThemeGlyphs;
        internal Vector2 LabelArea => new(Mathf.Clamp01(labelArea.x), Mathf.Clamp01(labelArea.y));

        public Sprite FindGlyph(InputHintBinding binding, string variant = null)
        {
            var controlId = binding.ControlId;
            if (controlId.Length == 0) return null;

            if (string.IsNullOrEmpty(variant) && binding.IsDevice("Gamepad"))
            {
                variant = binding.IsDevice("DualShockGamepad") ? "playstation"
                    : binding.IsDevice("SwitchProControllerHID") ? "nintendo" : "xbox";
            }

            Sprite common = null;
            foreach (var glyph in glyphs)
            {
                if (!glyph.sprite ||
                    !string.Equals(glyph.controlId, controlId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrEmpty(glyph.variant))
                    common = glyph.sprite;
                else if (string.Equals(glyph.variant, variant, StringComparison.OrdinalIgnoreCase))
                    return glyph.sprite;
            }

            return common;
        }

        internal Color ResolveInk(Color tint)
        {
            var brightness = 0.2126f * tint.r + 0.7152f * tint.g + 0.0722f * tint.b;
            var ink = brightness >= 0.45f ? darkInk : lightInk;
            ink.a *= tint.a;
            return ink;
        }
    }
}
