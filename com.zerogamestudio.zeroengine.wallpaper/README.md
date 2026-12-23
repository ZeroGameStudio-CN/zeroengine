# ZeroEngine Wallpaper (`com.zerogamestudio.zeroengine.wallpaper`)

Optional cross-platform desktop wallpaper service for Unity 6000.6+ built on `com.zerogamestudio.zeroengine.core` and `com.zerogamestudio.zeroengine.display`.

## Platform Support

- **Windows**: `WorkerW` desktop attachment with Win11 24H2+ bottom-most fallback, system tray icon/exit hook, desktop foreground input routing, 2-second WorkerW/monitor health check, and bounded 4-second post-restore geometry + `WM_SIZE` client sync. **Strictly 0 `Screen.SetResolution` calls** on Windows restore (`IDisplayService.NotifyNativeWindowRestored(observeOnly: true)`).
- **macOS**: Native `Plugins/macOS/WallpaperMacOS.bundle` (`OSXUniversal`) desktop-level `NSWindow` attachment, non-blocking fullscreen Space exit wait before attach, and explicit `IDisplayService.ReapplyDisplayAfterWallpaper()` on detach.
- **Linux / Steam Deck / Android / iOS**: Safe unsupported stub (`IsSupported == false`).

## Exclusivity & Cleanup

- Coordinates mutually exclusively with `IDisplayService` via `TryBeginExclusiveTransition("Wallpaper", suspendCursorConfinement: true)`.
- Any attach failure, cancellation, or application quit guarantees full cleanup of parent/style, tray icon, desktop input hook, cursor confinement suspension, and `Application.runInBackground`.

## Presentation Pacing, Visibility & Idle Sleep (1.1.0)

Reusable presentation helpers under `ZeroEngine.Wallpaper`:

- `WallpaperVisibilityEvaluator` & `WallpaperVisibilityContracts`: occlusion/minimize/fullscreen evaluation on Windows (`Win32WallpaperVisibilityMonitor`) and macOS (`WallpaperMacOS.mm`), reporting `VisibleFullQuality`, `OccludedLowRate`, and `InvisibleZeroScene` with immediate wake requests.
- `WallpaperFramePacer` & `WallpaperIdleSleepController`: native-FPS pacing (`OnDemandRendering.renderFrameInterval`) plus OS-interruptible low-CPU sleep (`MsgWaitForMultipleObjects` on Windows, `ManualResetEventSlim` non-Windows) preventing Unity busy-spin when throttled or invisible.
- `WallpaperCameraSuspensionScope`: reversible world camera suspension (preserving `AudioListener`) and invisible-tier scene camera/canvas suspension.
- `WallpaperCanvasVisibility`: UI Canvas / `CanvasGroup` / graphic visibility helpers (reusing the package's existing `UnityEngine.UI` dependency).
- `WallpaperVramBudgetEvaluator`: VRAM budget evaluation for static backdrop caching and optional safe-tier scaling.
