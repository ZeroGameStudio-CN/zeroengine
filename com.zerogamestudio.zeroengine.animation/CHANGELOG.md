# Changelog

## [2.0.0] - 2026-12-30
- Refactored core into flat SoA `AnimLibraryBlob` baked at import time (zero runtime JSON parsing, L1-cache-friendly value arrays, >50% codebase reduction).
- Unified Base/Action playback into a single `ClipSlot` state engine with 100% v1.0 deterministic guarantees preserved.
- Added multi-atlas (`additionalAtlases` + per-track `atlasIndex`) and `ExternalFlipXOverride` support.
- Added True GPU Frame-LUT (`_ZeroAnimTracks` / `_ZeroAnimFrames`) and GPU Palette Swap LUT (`_PaletteLutTex`) in `CrowdGpuAnimBatcher` and `ZeroCrowdGpuInstanced.shader`.
- Added built-in zero-GC Pixel Juice (`TriggerSquashStretch`, `TriggerShake`, `TriggerFlash`, `PaletteRow`) and `PixelPaperDollLayer` multi-layer synchronization.
- Added interactive `AnimLibInspectorEditor` (live playback, scrubbing, timeline bar, one-click `contact`/`footstep`/`window.cancel` authoring) and `AnimLibAsepriteAutoSync`.

## [1.0.0] - 2026-12-30
- Initial release of `com.zerogamestudio.zeroengine.animation`.
