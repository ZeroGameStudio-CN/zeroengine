using System;
using TMPro;
using UnityEngine;
using ZeroEngine.UI.Toast;

namespace ZeroEngine.UI.Hud
{
    /// <summary>
    /// Shared shader resource lookup and property IDs for ZeroEngine editorial HUD surfaces.
    /// </summary>
    public static class EditorialHudShader
    {
        public const string ResourcePath = "ZeroEngine/UI/EditorialHud";
        public const string ShaderName = "ZeroEngine/UI/EditorialHud";

        public const float ModeHudPlate = 0f;
        public const float ModeEmergencyBanner = 1f;
        public const float ModePortraitDiamondClip = 2f;

        public static readonly int PropMode = Shader.PropertyToID("_Mode");
        public static readonly int PropSize = Shader.PropertyToID("_Size");
        public static readonly int PropColorA = Shader.PropertyToID("_ColorA");
        public static readonly int PropColorB = Shader.PropertyToID("_ColorB");
        public static readonly int PropAccentTop = Shader.PropertyToID("_AccentTop");
        public static readonly int PropAccentBottom = Shader.PropertyToID("_AccentBottom");
        public static readonly int PropBorderColor = Shader.PropertyToID("_BorderColor");
        public static readonly int PropEdgeParams = Shader.PropertyToID("_EdgeParams");
        public static readonly int PropSignalParams = Shader.PropertyToID("_SignalParams");
        public static readonly int PropSweepParams = Shader.PropertyToID("_SweepParams");
        public static readonly int PropUvRect = Shader.PropertyToID("_UvRect");

        private static Shader cachedShader;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache() => cachedShader = null;

        public static Shader Load()
        {
            if (cachedShader) return cachedShader;
            cachedShader = Resources.Load<Shader>(ResourcePath);
            if (!cachedShader) cachedShader = Shader.Find(ShaderName);
            return cachedShader;
        }
    }

    /// <summary>
    /// Palette, layout clearances, and optional host hooks shared by editorial toasts and comms banners.
    /// Zero external dialogue or game-specific dependencies.
    /// </summary>
    public sealed class EditorialHudTheme
    {
        public Color32 InkSurface = new Color32(7, 8, 12, 236);
        public Color32 CommsRibbonInk = new Color32(7, 8, 12, 237);
        public Color32 InkIvory = new Color32(248, 246, 242, 255);
        public Color32 CommsNameIvory = new Color32(250, 248, 244, 255);
        public Color32 InkTelemetry = new Color32(220, 226, 236, 248);
        public Color32 Champagne = new Color32(232, 202, 146, 255);
        public Color32 InfoSilver = new Color32(190, 205, 224, 255);
        public Color32 WarningAmber = new Color32(226, 166, 74, 255);
        public Color32 CriticalRed = new Color32(218, 46, 70, 255);

        public int EditorialSortingOrder = 240;
        public int CommsSortingOrder = 245;
        public int CriticalSortingOrder = 305;

        public float DeferredFreshnessSeconds = 6f;
        public float DefaultTopDesktop = 68f;
        public float DefaultTopMobile = 244f;
        public float MobileTopRatio = 0.226f;
        public float SlotGapPx = 12f;
        public float CommsPiercingGapPx = 16f;
        public float CommsFallbackShiftDesktop = 148f;
        public float CommsFallbackShiftMobile = 156f;
        public float CommsDesktopMaxWidth = 864f;
        public float CommsMobileMaxWidth = 884f;
        public float CommsDesktopTextOnlyMaxWidth = 920f;

        /// <summary>Returns true when mobile HUD clearances and typography should be used.</summary>
        public Func<bool> IsMobile;

        /// <summary>Optional font applicator called whenever the presenter creates or updates a TMP label.</summary>
        public Action<TMP_Text> ApplyFont;

        /// <summary>Classifies a toast request as a centred dual-wing milestone rather than a callout.</summary>
        public Func<ToastRequest, bool> IsMilestoneRequest;

        /// <summary>Optional ambient top-centre occupancy check (e.g. transitions or cutscenes) that holds normal toasts.</summary>
        public Func<bool> IsAmbientTopCenterOccupied;

        /// <summary>Optional custom right edge screen X for TopRight telemetry (e.g. mobile touch-boundary avoidance).</summary>
        public Func<Rect, bool, float?> ResolveTopRightScreenX;

        /// <summary>Optional override for the live bottom screen Y of an active top comms banner.</summary>
        public Func<float?> ResolveActiveCommsBottomScreenY;

        public static EditorialHudTheme CreateDefault() => new EditorialHudTheme();

        internal bool EvaluateIsMobile() => IsMobile != null && IsMobile();

        internal float? ResolveCommsBottomY() =>
            ResolveActiveCommsBottomScreenY != null
                ? ResolveActiveCommsBottomScreenY()
                : EditorialHudCoord.ActiveCommsBottomScreenY;
    }

    /// <summary>
    /// Lightweight cross-surface layout coordination between comms banners and piercing error toasts.
    /// </summary>
    public static class EditorialHudCoord
    {
        private static float? activeCommsBottomScreenY;

        public static float? ActiveCommsBottomScreenY => activeCommsBottomScreenY;

        public static void ReportActiveCommsBottomScreenY(float? bottomScreenY) =>
            activeCommsBottomScreenY = bottomScreenY;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset() => activeCommsBottomScreenY = null;

        public static float ComputeTopCenterScreenY(Rect safe, bool mobile, bool shiftBelowComms, EditorialHudTheme theme = null)
        {
            float topDesktop = theme != null ? theme.DefaultTopDesktop : 68f;
            float topMobile = theme != null ? theme.DefaultTopMobile : 244f;
            float mobileRatio = theme != null ? theme.MobileTopRatio : 0.226f;
            float gap = theme != null ? theme.CommsPiercingGapPx : 16f;
            float fallbackMobile = theme != null ? theme.CommsFallbackShiftMobile : 156f;
            float fallbackDesktop = theme != null ? theme.CommsFallbackShiftDesktop : 148f;

            float baseY = safe.yMax - (mobile ? Mathf.Max(topMobile, safe.height * mobileRatio) : topDesktop);
            if (!shiftBelowComms) return baseY;
            float? liveCommsBottom = theme != null ? theme.ResolveCommsBottomY() : activeCommsBottomScreenY;
            if (liveCommsBottom.HasValue && liveCommsBottom.Value > 1f)
                return Mathf.Min(baseY, liveCommsBottom.Value - gap);
            return baseY - (mobile ? fallbackMobile : fallbackDesktop);
        }
    }
}
