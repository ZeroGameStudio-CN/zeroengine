using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    public interface IDisplayService
    {
        DisplayPolicy Policy { get; }
        DisplayCapabilities Capabilities { get; }
        DisplayRequest Requested { get; }
        DisplayEffectiveState Effective { get; }
        DisplayObservedMetrics Observed { get; }
        bool HasPendingTransition { get; }
        bool IsExclusiveTransitionActive { get; }
        string ExclusiveTransitionOwner { get; }

        event Action<DisplayStateChangedEvent> StateChanged;

        DisplayRequest CaptureCurrent();
        DisplayApplyResult Apply(DisplayRequest request, DisplayTransitionSource source = DisplayTransitionSource.UserRequest);
        DisplayApplyResult ApplyFrameRateAndVSync(int vSyncCount, int frameRateLimit, DisplayTransitionSource source = DisplayTransitionSource.UserRequest);
        DisplayApplyResult ApplyQuality(string qualityName, DisplayTransitionSource source = DisplayTransitionSource.UserRequest);

        void SetCursorConfinement(bool enabled);
        void NotifyApplicationFocus(bool focused);
        void NotifyApplicationQuit();

        bool PollExternalWindowChanges();
        bool TryBeginExclusiveTransition(string owner, out IDisposable lease, bool suspendCursorConfinement = false);
        IDisposable BeginExclusiveTransition(string owner, bool suspendCursorConfinement = false);

        /// <summary>
        /// Windows wallpaper restore contract: observes restored native window geometry and logs diagnostics
        /// while guaranteeing strictly 0 Screen.SetResolution calls.
        /// </summary>
        void NotifyNativeWindowRestored(bool observeOnly = true);

        /// <summary>
        /// macOS wallpaper restore contract: explicitly reapplies committed display mode and resolution.
        /// </summary>
        DisplayApplyResult ReapplyDisplayAfterWallpaper();

        /// <summary>
        /// Bounded one-shot startup windowed geometry repair on Windows Players.
        /// </summary>
        DisplayApplyResult TryStartupWindowRepair();

        IReadOnlyList<Resolution> GetSupportedResolutions(FullScreenMode? targetMode = null);
    }
}
