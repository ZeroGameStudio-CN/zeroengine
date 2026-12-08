# ZeroEngine Settings (`com.zerogamestudio.zeroengine.settings`)

Transactional, versioned player settings suite for full-ZeroEngine games (Unity 6000.6+).

## What's New in 1.1.0

- **Integrated `com.zerogamestudio.zeroengine.display`**: `DisplaySettingsApplier` and `UnityDisplaySettingsDriver` now route through `ZeroEngine.Display.IDisplayService`, guaranteeing zero redundant `Screen.SetResolution` calls on VSync/FPS/Quality changes, DPI-aware windowed work-area clamping, exact refresh-rate ratio comparison, and mobile platform capability gating.
- **Turnkey full-ZE entry**: Drop `StandardSettingsBootstrap` with a `PlayerSettingsConfigAsset` (`Create > ZeroEngine > Services > Player Settings Config`) to initialize `IDisplayService`, `DisplayRuntimeHost`, and `ISettingsService` with a single display writer.
- **Hardened `SettingsBootstrap` lifecycle**: Sole persistent owner, awaitable `ReadyTask`, cancellation/destruction/generation guards, Domain-Reload-Disabled safety, and reference-checked `ServiceRegistry.Unregister` (destroying a duplicate bootstrap can never unregister the active owner).
- **Fixed `DisplayPreviewConfirmation`**: Monotonic deadline immune to `Time.timeScale` and backward OS clock jumps, propagated `Restore` failures, focus-regain timeout re-check, and mutual exclusion with `IDisplayService`.
- **Optional `StandardSettingIds.ConfineCursor`** and `StandardSettingsUiView.ApplyPlatformVisibility(DisplayCapabilities)`.

## Package Boundaries

- `com.zerogamestudio.zeroengine.settings` (`ZeroEngine.PlayerSettings` assembly) is the full-suite ZE settings package integrating `core`, `display`, `persistence`, `audio`, `input`, and `localization`.
- Consumers that only need multi-platform display or desktop wallpaper without the full settings suite should install `com.zerogamestudio.zeroengine.display` (and optionally `com.zerogamestudio.zeroengine.wallpaper`) directly.
