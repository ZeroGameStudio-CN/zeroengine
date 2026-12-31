# Changelog

## [2.2.2] - 2026-12-31

### Dual-Review (Astra + Neon API) Core & Unity Hardening
- **Deterministic Loop Boundaries, Cancel Windows & Marker Ordering (`AnimMath`, `AnimLibraryJsonCodec`, `AnimBlob`, `LayeredAnimPlayer`)**:
  - Unified `AnimMath.WrapTime` and `AnimMath.CollectMarkers` on the same `TimeEpsilon` wrap boundary, eliminating duplicate `t=0` markers on 60Hz/float-step loop boundaries.
  - Fixed `[0, 0]` loop-boundary cancel windows (`AnimMath.TryGetWindowOverlapTime`) and forwarded remaining `dt` across cancel-window transitions in `LayeredAnimPlayer.StepSlot` so single-step and multi-step execution match bit-for-bit.
  - Stable-sorted clip markers chronologically on import and in `AnimLibraryBlob.EnsureIndices`, and aligned `AnimMath` clip-end tolerance with `AnimLibraryValidator`'s `1e-6` tolerance so `(double)0.1f` final-frame markers never drop.
  - Enforced full direction coverage in `AnimLibraryValidator` (`RequireProductionReady`: `MISSING_REQUIRED_DIRECTION`), rejected actions missing playable tracks in `PlayAction`/`TryQueueCancelAction`, and aborted mid-action missing tracks with `AnimEndReason.Interrupted` instead of `Completed`.
  - Added optional per-track `MetersPerCycle` (`AnimTrackBlob`), switched `AdvanceDistance` to current direction track duration with phase preservation across direction switches, and re-sampled active `ExternalOverride` on `SetLibrary(..., resetState: false)`.
  - Eliminated per-frame `Enum.IsDefined` boxing in `LayeredAnimPlayer.SetDirection` and `RestoreSnapshot` (0 B/frame hot path).
- **Unity Host, GPU Crowd & Standalone Quad Fixes (`PixelAnimationPlayerBehaviour`, `CrowdGpuAnimBatcher`, `PixelSpriteQuadRenderer`, `ZeroCrowdGpuInstanced.shader`)**:
  - Prevented permanent hitstop freeze in single-arg `AdvanceDistance(meters)` (`allowHitstop: validFb` + distance-derived hitstop fallback decay).
  - Flushed pending `ActionEnded` notices before `_lifecycleGen` increment so re-entrant `ResetForPool()`/`SetLibraryRuntime(resetState:true)` inside final-frame markers never drops completion callbacks.
  - Added `AnimLibraryBlob.IsGpuLutCompatible` + `CrowdGpuAnimBatcher.TryBindGpuFrameLut` fail-closed guards against custom-rect or `>256`-frame libraries, bumped GPU LUT binary search to 10 steps, and added URP 17 `_SHADOWS_SOFT_LOW/MEDIUM/HIGH` + `_ADDITIONAL_LIGHT_SHADOWS` pragmas to `ZeroCrowdGpuInstanced.shader`.
  - Honored authored `PivotNormalized` (`FootRow`) in `PixelSpriteQuadRenderer` with clean offset cleanup.

## [2.2.1] - 2026-12-30

### Deep-Review Closure & Zero-GC / Edge-Case Hardening
- **Zero-GC `AnimMarkerDirective.TagSpan`**: Replaced eager `Substring` allocation in `AnimMarkerDirective.TryParse` with `(source, offset)` + `ReadOnlySpan<char> TagSpan` (lazy `.Tag`), and gated `PixelAnimationPlayerBehaviour.DispatchMarker` to local Juice/Hitstop IDs only.
- **Core Slimming Regression Fixes**: Restored re-entrant handle preservation in `LayeredAnimPlayer.TryQueueCancelAction`, finite guard in `AnimLibraryBlob.EvaluateClipCurve`, `NaN`/`Infinity` & full-period `startW == 0` wrap-around in `AnimMath.TryGetWindowOverlapTime`, and `PrimaryDurationSeconds` reference duration in `AdvanceDistance` for asymmetric directional tracks.
- **Unity Lifecycle, Pooling & Shader Hardening**:
  - Replaced `UnityEngine.Object` `?.`/`??=` with explicit `!= null`/`== null` checks in `PixelAnimationPlayerBehaviour`, `PixelSpriteQuadRenderer`, and `AnimLibAuditUtility`.
  - Added `_lifecycleGen` re-entrancy guards in `AdvanceCommon`/`DispatchExternalMarkers`, bounded `MaxAtlasSlots = 64` + non-negative index validation in `BindResidencyLeases`, `float.IsFinite` checks on Juice APIs, `MaxStepSeconds` clamping + `NaN`/`+Inf` fail-closed guards on `ConsumeHitstop`, Timeline external-marker hitstop isolation, and `ClearAppliedJuiceOffset()` in `PixelSpriteQuadRenderer`.
  - Fixed `ZeroCrowdGpuInstanced.shader` `IndexedR8` `paletteRow` parity in `ClipCrowdAlphaOnly`, punctual shadow bias (`_CASTING_PUNCTUAL_LIGHT_SHADOW`), and dummy fallback LUT buffers in `CrowdGpuAnimBatcher` when `useGpuFrameLut == false`.
  - Added `AnimSocketBlob` finiteness, `HasCustomRect` atlas-bounds, and `GPU_LUT_CUSTOM_RECT_UNSUPPORTED` validation rules.

## [2.2.0] - 2026-12-30

### Declarative Directives, Pluggable Time Domains & ~49% Codebase Slimming
- Added declarative `AnimMarkerDirective` (`juice.squash`, `juice.flash`, `juice.shake`, `hitstop`, `footstep`, `sfx.*`, `vfx.*`/`cue.*`) and `PixelAnimationPlayerBehaviour.AutoApplyJuiceMarkers` + built-in timed local `TriggerHitstop`.
- Added zero-dependency `PixelAnimationPlayerBehaviour.DeltaTimeProvider` hook for pluggable `ZeroEngine.Timing` `TimeDomainId` integration.
- Replaced dual Dictionary residency storage with O(1) array-backed `AtlasResidencyLease[]` and slimmed package source by ~28% vs 2.1.2 (~49% vs 1.0) while adding capabilities.

## [2.1.2] - 2026-12-30
- Fixed screen-space shadows (`_MAIN_LIGHT_SHADOWS_SCREEN`), synchronous residency failure handle release, Inspector custom-rect preview, frame box/curve validation, and finite Juice deltaTime guards.

## [2.1.0] - 2026-12-30

### Ultimate Hardening & Architecture Signoff (Neon Final Review Closure)
- **Standalone Out-of-the-Box Rendering**: Added zero-GC `PixelSpriteQuadRenderer` consuming `IPixelFramePoseSource` (`PixelAnimationPlayerBehaviour` / `PixelPaperDollLayer`) so standalone installs render immediately without custom URP RendererFeatures.
- **Future-Proof Data Contracts**: Added optional frame-level trimmed pixel rects (`rect`), frame Hitbox/Hurtbox `boxes` (auto-mirrored on `MirrorX`), and clip-level authored float `curves` (`EvaluateCurve`) with 0-GC runtime evaluation and full JSON round-trip.
- **Multi-Atlas Secondary Maps & Streaming (C5)**: `AnimLibScriptedImporter` (v3), `AnimLibraryAsset`, `AnimLibAuditUtility`, and `PixelAnimationPlayerBehaviour` now isolate and validate per-atlas secondary maps (`Normal`/`Emission`/`Mask`) and per-atlas `AtlasResidencyLease` bindings across `AtlasIndex 0..N`.
- **Locomotion + Action Concurrency (C4)**: `LayeredAnimPlayer.AdvanceDistance(meters, fallbackDeltaSeconds)` now advances active `Action` clips and non-stride `Enter` phases instead of freezing during movement.
- **Crowd GPU Instancing & Shader Production Fixes (I4/I5)**:
  - Fixed `ZeroCrowdGpuInstanced.shader` billboard normal orientation (`-s, 0.15, -c`), ShadowCaster `ApplyShadowBias` + `w`-scaled near clamp, DepthOnly `ColorMask 0`, DepthNormals `_GBUFFER_NORMALS_OCT`, unified `_PaletteSwapMode` (`IndexedR8` / `GradientLuminance`), and `Texture2DArray` support consuming `AnimGpuFrameEntry.AtlasIndex`.
  - Added zero-GC CPU frustum + distance culling (`BeginFrame(Camera, maxDistance)` / `TryAddInstance`) to `CrowdGpuAnimBatcher`.
- **Core, Timeline, Residency & Editor Hardening (I1/I2/I6/M2–M5)**:
  - Dynamic growth for `SpeedLease` and custom channels (hitstop never silently drops); causal marker cutoff on cancel-window entry; atomic index publication in `AnimLibraryBlob.EnsureIndices`; wrapped `Loop` clock in `RestoreSnapshot`; transitive `AnimStableId.Equals`.
  - `PixelAnimMixerBehaviour` emits markers on monotonic forward `PlayableDirector.Evaluate()` (Manual mode) and uses override direction for track duration.
  - `AtlasResidencyService` evicts failed async loads so retries succeed immediately; `AnimLibAsepriteAutoSync` matches `(CellCol, CellRow)` on Atlas 0 only with natural numeric key sorting, marker/window re-sync, and pre-write validation; `AnimLibInspectorEditor` clamps window edits and validates before disk writes; `AnimLibraryJsonCodec.Esc` escapes `\n`, `\r`, `\t`, and control chars.

## [2.0.0] - 2026-12-30
- Refactored core into flat SoA `AnimLibraryBlob` baked at import time (zero runtime JSON parsing, L1-cache-friendly value arrays, >50% codebase reduction).
- Unified Base/Action playback into a single `ClipSlot` state engine with 100% v1.0 deterministic guarantees preserved.
- Added multi-atlas (`additionalAtlases` + per-track `atlasIndex`) and `ExternalFlipXOverride` support.
- Added True GPU Frame-LUT (`_ZeroAnimTracks` / `_ZeroAnimFrames`) and GPU Palette Swap LUT (`_PaletteLutTex`) in `CrowdGpuAnimBatcher` and `ZeroCrowdGpuInstanced.shader`.
- Added built-in zero-GC Pixel Juice (`TriggerSquashStretch`, `TriggerShake`, `TriggerFlash`, `PaletteRow`) and `PixelPaperDollLayer` multi-layer synchronization.
- Added interactive `AnimLibInspectorEditor` (live playback, scrubbing, timeline bar, one-click `contact`/`footstep`/`window.cancel` authoring) and `AnimLibAsepriteAutoSync`.

## [1.0.0] - 2026-12-30
- Initial release of `com.zerogamestudio.zeroengine.animation`.
