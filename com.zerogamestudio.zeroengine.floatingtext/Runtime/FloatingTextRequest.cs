using TMPro;
using UnityEngine;

namespace ZeroEngine.FloatingText
{
    public enum FloatingTextContent : byte { Number, Text }

    /// <summary>One display request. Value-type; strings are only read during geometry building.</summary>
    public struct FloatingTextRequest
    {
        public FloatingTextStyle Style;
        public Vector3 WorldPosition;
        public FloatingTextContent Content;
        /// <summary>Text content (rich text allowed) when <see cref="Content"/> is Text.</summary>
        public string Text;
        public bool HasColor;
        public Color32 Color;
        /// <summary>Optional four-corner vertex gradient (overrides Color and the style gradient).</summary>
        public bool HasGradient;
        public VertexGradient Gradient;
        /// <summary>Multiplier on the style scale; zero is treated as one.</summary>
        public float Scale;
        /// <summary>Optional font (for example the active language font).</summary>
        public TMP_FontAsset FontOverride;
        /// <summary>Deterministic variation seed; zero derives one from the display order.</summary>
        public uint Seed;
        /// <summary>Readable lifetime override in seconds; zero or less uses the style lifetime.</summary>
        public float Lifetime;

        public static FloatingTextRequest Number(FloatingTextStyle style, Vector3 position) =>
            new() { Style = style, WorldPosition = position, Content = FloatingTextContent.Number };

        public static FloatingTextRequest ForText(FloatingTextStyle style, Vector3 position, string text) =>
            new() { Style = style, WorldPosition = position, Content = FloatingTextContent.Text, Text = text };
    }
}
