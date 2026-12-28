# Changelog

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
