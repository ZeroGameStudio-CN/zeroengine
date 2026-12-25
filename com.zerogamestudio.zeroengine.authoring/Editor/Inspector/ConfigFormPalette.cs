using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Inspector
{
    /// <summary>
    /// Single-source Inspector palette delegating to <see cref="ZeTheme.GetPalette(bool)"/>
    /// so UI Toolkit surfaces, Painter2D widgets, and Odin IMGUI bridges stay visually unified.
    /// </summary>
    internal static class ConfigFormPalette
    {
        private static ZeThemePalette Pal => ZeTheme.GetPalette(EditorGUIUtility.isProSkin);

        internal static Color CommonBody => Pal.Surface;
        internal static Color CommonHeader => Pal.AccentSoft;
        internal static Color Accent => Pal.Accent;
        internal static Color Heading => Pal.TextPrimary;
        internal static Color Section => Pal.Surface;
        internal static Color SectionOpen => Pal.AccentSoft;
        internal static Color SectionBody => Pal.Base;
        internal static Color SectionRule => Pal.Track;
        internal static Color Divider => Pal.AxisLine;
        internal static Color PreviewTile => EditorGUIUtility.isProSkin
            ? new Color32(20, 21, 24, 255) : new Color32(234, 231, 224, 255);
        internal static Color PreviewEdge => Pal.Track;
        internal static Color SummaryBody => Pal.Surface;
        internal static Color SummaryDetail => Pal.AccentSoft;
        internal static Color SummaryCell => Pal.Inset;
        internal static Color SummaryCaption => Pal.TextSecondary;
        internal static Color ChartBody => Pal.Inset;
        internal static Color Grid => Pal.GridLine;
        internal static Color ShapeFill => Pal.AccentSoft;
        internal static Color AudioInk => Pal.Info;
        internal static Color WindowInk => Pal.Warning;

        internal static void Apply(VisualElement root)
        {
            ZeTheme.Attach(root);
        }
    }
}
