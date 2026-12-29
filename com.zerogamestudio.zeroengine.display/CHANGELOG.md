# Changelog

## [2.3.0] - 2026-12-29
- Upgraded `ZeroEngine.Display` cursor architecture to **3 independent layers**:
  1. **Pointer Body (`CursorStyleEntry`)**: Added stationary pointer idle/AFK animation (`IdleFrameAssetKeys`, `DirectIdleFrames`, `IdleDelaySeconds`, `IdleFrameInterval`) driven by `CursorService.Tick(float, CursorPointerSample)` with automatic snap-back on movement or primary click.
  2. **Independent Pixel-Perfect Accessory (`CursorAccessoryEntry` / `CursorAccessoryProfile` / `CursorAccessoryOverlay`)**: Added `ICursorAccessoryPresenter`, `CursorAccessoryMotionState` (`Active`, `Idle`, `Click`), `CursorLoadedSpritesResult`, and zero-GC `ZeroEngine.Display.UI.CursorAccessoryOverlay` (`sortingOrder = 32010`, built-in `1920x1080` `CanvasScaler`, integer `PixelScale`, pixel-snapped anchoring, follow lag/sway, idle breathing/frame loop, and click bounce/frame reaction). Works independently alongside both custom styles and `SystemDefault`.
  3. **Independent Particle Overlay (`CursorParticleOverlay`)**: Added built-in `1920x1080 ScaleWithScreenSize CanvasScaler` to `CursorParticleOverlay` and wired `CursorAccessoryOverlay` directly into `CursorHostBehaviour`.
- Extended `CursorPreferences`, `PlayerPrefsCursorSettingsStore`, `ICursorUnlockEvaluator`, and `ICursorAssetProvider` with backward-compatible 3-layer accessory persistence, unlock evaluation, and async multi-frame sprite loading.
- Extended `CursorCatalogAsset` (`RequirePixelPerfect`, `Accessories`, `DefaultAccessoryId`, `AccessorySettingTitle`) and `CursorCatalogValidator` (idle frame validation, accessory sequence validation, and strict `FilterMode.Point` + uncompressed pixel-perfect enforcement).

## [2.2.0] - 2026-12-28
- Added cursor presentation under `ZeroEngine.Display`: independent cursor style & particle preset catalog (`CursorCatalogAsset`), `CursorService`, priority semantic state stack (`CursorStateStack`), generic unlock evaluation (`ICursorUnlockEvaluator`), settings persistence contract (`ICursorSettingsStore`), async asset lease provider (`ICursorAssetProvider`), desktop-gated hardware cursor backend (`UnityHardwareCursorBackend`), and inline localization (`CursorLocalizedText`).
- Added `ZeroEngine.Display.UI` cursor presentation: zero-GC sprite-capable `CursorParticleOverlay` (with velocity-modulated emission, idle scaling, and radial click burst) and optional `CursorHostBehaviour`.
- Added `ZeroEngine.Display.Editor.CursorCatalogValidator` and EditMode unit test coverage (`CursorServiceTests`, `CursorParticleOverlayTests`).

## Unreleased

- Move display policy validation into the read-only Dashboard workspace panel. Editor scripts can still invoke the validator directly.

## [1.0.0] - 2026-12-08
- Initial standalone release of `com.zerogamestudio.zeroengine.display`.
- Added three-state `IDisplayService` / `DisplayService`, `DisplayPolicyAsset`, platform display backend abstraction, narrow internal Win32 window interop, `CursorConfinementService`, `DisplayDiagnostics`, `MobileScreenInsetsProvider`, and `SafeAreaGeometry`.
- Added pure uGUI `ZeroEngine.Display.UI` (`SafeAreaAdapter`, `CornerGuardAdapter`, `ResponsiveCanvasScaler`, `TouchKeyboardAvoidance`).
- Added Editor validation and preview utilities plus EditMode test suite.
