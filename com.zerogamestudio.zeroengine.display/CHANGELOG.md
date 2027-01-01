# Changelog

## [2.6.0] - 2027-01-01
- Added pure-C# `ZeroEngine.Description.AbilityMetadataProjector` (`AbilityMetadataSpec`, `AbilityCastConditionFlags`, `AbilityMetricItem`, `AbilityMetricMarkupStyle`) with 15-locale built-in ability cooldown, cost, and exceptional cast-condition labels (`Instant`, `ActionCancel`, `UsableWhileStunned`) and host `ITemplateSource` override precedence while preserving the existing 14-key Gate 4 `AllRequiredKeys` contract.
- Added `ZeroEngine.Description.Unity.AbilityCardRichTextComposer` (`AbilityCardSectionSpec`, `AbilityCardComposeInput`) for theme- and layout-driven V2 multi-section ability/class cards with numeric heading metrics, dedicated 9-slice cast-condition pill strips, hairline section dividers, and `DescriptionDetailMarkupFormatter` supplement/glossary delegation.
- Added default `semantic.ability.*` theme roles and `ability-meta` chip-group admission in full detail/inspector policies.

## [2.5.3] - 2027-01-01
- Rebuilt `Plugins/macOS/WallpaperMacOS.bundle` universal (`x86_64` + `arm64`) binary with `-mmacosx-version-min=12.0` (previously `26.0`), fixing `dlopen` load failures on macOS 12–15.

## [2.5.1] - 2026-12-31
- Prevented `CursorService.Tick` from invoking `SetCursor` while the hardware cursor is hidden (`CursorSemanticState.Hidden`, gamepad hide, or suspended state).
- Added in-flight particle sprite load deduplication (`_loadingParticleSpriteKey`) and stale lease release on failed replacement loads.
- Added finite-coordinate guards for headless `Screen.width <= 0` and `TriggerClickBurst` plus `nodeCount > nodes.Length` bounds validation in `CursorPixelTetherGraphic.SetPath`.

## [2.5.0] - 2026-12-31
- Added independent **`CursorService.AccessoryElasticityEnabled` / `SetAccessoryElasticityEnabled(bool, bool)`** toggle (`CursorPreferences.AccessoryElasticityEnabled`, `ICursorAccessoryPresenter.SetElasticityEnabled`, `CursorAccessoryOverlay.SetElasticityEnabled`) and localized `TabSettingTitle` / `ElasticitySettingTitle` on `CursorCatalogAsset` & `CursorService`.
- Hardened `CursorAccessoryOverlay` and `CursorPixelTetherGraphic` against pointer teleports and NaN/Infinity coordinates, capping Verlet cord mesh generation at 512 core pixels.
- Upgraded `CursorParticleOverlay` to a 64-particle zero-GC pool with circular radial scatter, pointer wake carryover, exponential velocity drag, micro-stardust scale variety, and eased sizing/fade curves.
- Deduplicated consecutive identical hardware cursor frames in `CursorService.Tick` (`_lastAppliedFrame`) so poised multi-frame spin loops skip redundant OS `SetCursor` calls during resting hold frames.

## [2.4.0] - 2026-12-29
- Added **zero-GC pixel-perfect Verlet physics tether (`CursorPixelTetherGraphic`)** inside `CursorAccessoryOverlay` and `CursorAccessoryProfile` (`TetherEnabled`, `TetherStartOffset`, `TetherHandOffset`, `TetherSegments`, `TetherSegmentLength`, `TetherGravity`, `TetherDamping`, `TetherRestPull`, `TetherCoreColor`, `TetherHighlightColor`, `TetherOutlineColor`, `ClickCooldownSeconds`):
  - Snaps every Bresenham cord segment and 1-art-pixel dark outline strictly onto the integer `PixelScale` grid in a single UI draw call.
  - Derives the accessory's anchored position directly from the terminal tether node so the cord endpoint stays mathematically locked to the accessory's exact hand pixel across every frame and pointer velocity.
  - Added follow-lag deadzone snapping and click cooldown debounce to prevent jitter on rapid clicks.
- Added optional **`CursorService.AnimationsEnabled` / `SetAnimationsEnabled(bool, bool)`** toggle persisted via `CursorPreferences` (`AnimationsEnabled`) and `PlayerPrefsCursorSettingsStore`, plus localized `CursorCatalogAsset.AnimationSettingTitle`:
  - Disabling animations pins multi-frame/idle hardware cursors to their base frame and locks accessories & tethers cleanly into their calm resting pose; re-enabling resumes animations immediately.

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
