using System.Globalization;
using UnityEngine;

namespace ZeroEngine.Display
{
    public static class DisplayDiagnostics
    {
        public static string FormatRect(RectInt rect) =>
            $"({rect.xMin},{rect.yMin},{rect.width}x{rect.height})";

        public static string FormatSnapshot(
            string stage,
            DisplayTransitionSource source,
            DisplayEffectiveState effective,
            DisplayObservedMetrics observed)
        {
            double hz = RefreshRateEquality.ToHertz(effective.RefreshRate);
            string hzText = hz > 0d ? hz.ToString("F2", CultureInfo.InvariantCulture) + "Hz" : "default";
            string core =
                $"[DisplayDiagnostics] stage={stage} source={source} " +
                $"preferred={effective.PreferredWidth}x{effective.PreferredHeight} " +
                $"effective={effective.EffectiveWidth}x{effective.EffectiveHeight}/{effective.FullScreenMode}@{hzText} " +
                $"vsync={effective.VSyncCount} fps={effective.EffectiveFrameRateLimit}(pref={effective.PreferredFrameRateLimit}) " +
                $"observed={observed.RenderWidth}x{observed.RenderHeight}/{observed.ObservedMode}";

            if (!observed.HasNativeWindowMetrics)
                return core + $" scale={observed.BackingScaleFactor.ToString("F2", CultureInfo.InvariantCulture)}";

            Vector2Int offset = observed.TitleBarOffset;
            return core +
                   $" windowRect={FormatRect(observed.WindowRect)} clientRect={FormatRect(observed.ClientRect)} " +
                   $"clientOrigin=({observed.ClientOrigin.x},{observed.ClientOrigin.y}) titleOffset=({offset.x},{offset.y}) " +
                   $"workArea={FormatRect(observed.WorkArea)} dpi={observed.Dpi} " +
                   $"style=0x{observed.Style:X} exStyle=0x{observed.ExStyle:X}";
        }

        internal static void LogEvent(
            bool enabled,
            string stage,
            DisplayTransitionSource source,
            DisplayEffectiveState effective,
            DisplayObservedMetrics observed,
            bool warning = false)
        {
            if (!enabled) return;
            string line = FormatSnapshot(stage, source, effective, observed);
            if (warning)
                Debug.LogWarning(line);
            else
                Debug.Log(line);
        }
    }
}
