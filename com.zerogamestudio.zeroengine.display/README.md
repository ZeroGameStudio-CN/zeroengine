# ZeroEngine Display (`com.zerogamestudio.zeroengine.display`)

Multi-platform display controller, policy model, windowed work-area/DPI safeguards, cursor confinement, and pure uGUI safe-area / responsive layout adapters for Unity 6000.6+.

## Assemblies

- `ZeroEngine.Display`: Core runtime (`IDisplayService`, `DisplayService`, `DisplayPolicy`, `DisplayPolicyAsset`, `CursorConfinementService`, `MobileScreenInsetsProvider`, `SafeAreaGeometry`, narrow internal Win32 window interop). Zero TMP, Odin, Audio, Localization, or Input System references.
- `ZeroEngine.Display.UI`: Pure uGUI adapters (`SafeAreaAdapter`, `CornerGuardAdapter`, `ResponsiveCanvasScaler`, `TouchKeyboardAvoidanceAdapter`). Zero TMP references.
- `ZeroEngine.Display.Editor`: `DisplayPolicyAsset` validation and non-persistent Editor GameView preview utilities.
- `ZeroEngine.Display.Tests.Editor`: EditMode unit and contract tests.

## Validate display policies

With Dashboard installed, open `ZGS > 工作台 > 质量与性能 > 显示策略检查`
and select **检查显示策略资源** in Edit Mode. The Console lists warnings and a
summary. Display uses the shared Editor UI package for this read-only panel.
Without Dashboard, Editor scripts can still call
`ZeroEngine.Display.Editor.DisplayPolicyAssetValidator.ValidateAllProjectAssets()`.

## Core Guarantees

- **Single display writer**: Serializes display transitions and coordinates mutual exclusion with desktop wallpaper mode, preview confirmation, and startup sync.
- **Three-state model**: Separates `Requested`, `Pending/Effective`, and `Observed` metrics while preserving user preferred resolution and frame-rate cap independently from runtime clamps (such as windowed work-area fallback or VSync override).
- **Zero redundant mode switches**: VSync, frame-rate cap (outside exclusive fullscreen), quality level, and cursor confinement updates never call `Screen.SetResolution`.
- **Multi-platform safe**:
  - **Windows**: Per-Monitor DPI v2 aware work-area bounds (including negative secondary-monitor origins), bounded one-shot post-settle startup sync, and observe-only wallpaper restore hook (`0` `Screen.SetResolution` calls).
  - **macOS**: Uses display visible work area and supports explicit post-wallpaper display reapply.
  - **Linux / Steam Deck**: Never fabricates resolutions or loops on untrusted Wayland work areas; handheld detection is explicitly injected rather than inferred from aspect ratio.
  - **Android / iOS**: Skips desktop mode switching, queries Android API 31+ rounded corners on the UI thread with safe fallback, avoids SafeArea double-deduction, and computes reachable mobile frame-rate caps.
