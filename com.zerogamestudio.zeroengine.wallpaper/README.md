# ZeroEngine Wallpaper (`com.zerogamestudio.zeroengine.wallpaper`)

Optional cross-platform desktop wallpaper service for Unity 6000.6+ built on `com.zerogamestudio.zeroengine.core` and `com.zerogamestudio.zeroengine.display`.

## Platform Support

- **Windows**: `WorkerW` desktop attachment with Win11 24H2+ bottom-most fallback, system tray icon/exit hook, desktop foreground input routing, 2-second WorkerW/monitor health check, and bounded 4-second post-restore geometry + `WM_SIZE` client sync. **Strictly 0 `Screen.SetResolution` calls** on Windows restore (`IDisplayService.NotifyNativeWindowRestored(observeOnly: true)`).
- **macOS**: Native `Plugins/macOS/WallpaperMacOS.bundle` (`OSXUniversal`) desktop-level `NSWindow` attachment, non-blocking fullscreen Space exit wait before attach, and explicit `IDisplayService.ReapplyDisplayAfterWallpaper()` on detach.
- **Linux / Steam Deck / Android / iOS**: Safe unsupported stub (`IsSupported == false`).

## Exclusivity & Cleanup

- Coordinates mutually exclusively with `IDisplayService` via `TryBeginExclusiveTransition("Wallpaper", suspendCursorConfinement: true)`.
- Any attach failure, cancellation, or application quit guarantees full cleanup of parent/style, tray icon, desktop input hook, cursor confinement suspension, and `Application.runInBackground`.
