# Changelog

## [1.0.0] - 2026-12-08
- Initial standalone release of `com.zerogamestudio.zeroengine.wallpaper`.
- Unified `IDesktopWallpaperService` and `DesktopWallpaperService` covering Windows (`WorkerW` + Win11 fallback + tray + input), macOS (`WallpaperMacOS.bundle` + non-blocking fullscreen exit wait), and unsupported-platform stubs.
- Reuses narrow internal Win32 interop from `ZeroEngine.Display` and implements explicit Windows observe-only vs macOS reapply restore contracts.
