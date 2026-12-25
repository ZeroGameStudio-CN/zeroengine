using System.Globalization;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    public enum DescriptionDividerKind
    {
        Header = 0,
        Section = 1
    }

    /// <summary>
    /// Abstraction for emitting rich inline chrome (pills, inline icons, and horizontal dividers)
    /// without coupling ZeroEngine.Description.Unity to ZeroEngine.UI.
    /// </summary>
    public interface IDescriptionInlineWriter
    {
        string WritePill(string styleId, string content, float padEm = 0.36f, bool noBreak = true);
        string WriteIcon(string iconName);
        string WriteDivider(DescriptionDividerKind kind, int heightPercent = 0);
    }

    /// <summary>
    /// Zero-dependency TMP fallback writer used when ZeroEngine.UI is not installed.
    /// </summary>
    public sealed class PlainTmpInlineWriter : IDescriptionInlineWriter
    {
        public static readonly PlainTmpInlineWriter Shared = new PlainTmpInlineWriter();

        private readonly DescriptionThemeAsset _theme;

        public PlainTmpInlineWriter(DescriptionThemeAsset theme = null)
        {
            _theme = theme;
        }

        public string WritePill(string styleId, string content, float padEm = 0.36f, bool noBreak = true)
        {
            if (string.IsNullOrEmpty(content)) return string.Empty;
            var spec = (_theme ?? DescriptionThemeAsset.CreateRuntimeDefault()).ResolvePillStyle(styleId);
            string bgHex = ColorUtility.ToHtmlStringRGBA(spec.FillColor);
            string pad = padEm > 0.01f ? $"<space={padEm.ToString("0.##", CultureInfo.InvariantCulture)}em>" : string.Empty;
            string inner = $"<mark=#{bgHex}>{pad}{content}{pad}</mark>";
            return noBreak ? $"<nobr>{inner}</nobr>" : inner;
        }

        public string WriteIcon(string iconName) =>
            string.IsNullOrEmpty(iconName) ? string.Empty : $"<sprite name=\"{iconName}\">";

        public string WriteDivider(DescriptionDividerKind kind, int heightPercent = 0)
        {
            int size = heightPercent > 0 ? heightPercent : (kind == DescriptionDividerKind.Header ? 36 : 52);
            return $"<size={size}%><color=#FFFFFF28>────────────</color></size>";
        }
    }
}
