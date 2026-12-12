# Changelog

## Unreleased

- Move display policy validation into the read-only Dashboard workspace panel. Editor scripts can still invoke the validator directly.

## [1.0.0] - 2026-12-08
- Initial standalone release of `com.zerogamestudio.zeroengine.display`.
- Added three-state `IDisplayService` / `DisplayService`, `DisplayPolicyAsset`, platform display backend abstraction, narrow internal Win32 window interop, `CursorConfinementService`, `DisplayDiagnostics`, `MobileScreenInsetsProvider`, and `SafeAreaGeometry`.
- Added pure uGUI `ZeroEngine.Display.UI` (`SafeAreaAdapter`, `CornerGuardAdapter`, `ResponsiveCanvasScaler`, `TouchKeyboardAvoidance`).
- Added Editor validation and preview utilities plus EditMode test suite.
