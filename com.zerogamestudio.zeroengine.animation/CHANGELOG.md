# Changelog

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
