# ZeroEngine Animation (`com.zerogamestudio.zeroengine.animation`)

Deterministic, AI-friendly, zero-GC 3-layer frame-by-frame animation framework for HD-2D / pixel / stylized games in Unity 6, built with a DOTS-style flat Blob architecture to replace heavy `AnimatorController` state graphs while keeping Unity Timeline, Cinemachine, and custom URP renderers first-class.

## Architecture (v2.2.1 Lean & Production-Hardened)

1. **Pure C# Deterministic Flat-Blob Core (`ZeroEngine.Animation.Core`, `noEngineReferences: true`)**
   - Zero Unity or third-party DLL dependencies (runs in Unity, headless servers, CI, and `.NET` portable tests).
   - **Flat `[Serializable]` `AnimLibraryBlob`**: Baked once at import time (`AnimLibScriptedImporter` v3) directly into `AnimLibraryAsset` -> **0 ms runtime JSON parsing and 0 GC cold-start**. Supports trimmed `rect`, frame Hitbox/Hurtbox `boxes`, clip float `curves`, and zero-GC declarative `AnimMarkerDirective` (`TagSpan`).
   - **Multi-Atlas Support**: Primary atlas plus `additionalAtlases[]` and per-frame `atlasIndex` for multi-sheet characters without runtime repacking.
   - **Unified `ClipSlot` 3-Layer Arbitration (`LayeredAnimPlayer`)**: `Base < Action < ExternalOverrideLease` (with owner-liveness probe, `double` wrapped clocks, non-uniform per-frame durations, `dt` sanitization, strict half-open `(prevTime, currTime]` marker collection with `maxLoops` burst cap, `Enter/Loop/Exit` phase transitions, combo cancel windows, distance-driven `MetersPerCycle` locomotion + `CarryNormalizedPhase`, `MirrorX` socket/rootDelta/normal-tangent flip, `AnimSpeedLease` hitstop, `ResetForPool()`, and `CaptureSnapshot()`/`RestoreSnapshot()`).
   - **Symmetric Zero-Dependency Codec (`AnimLibraryJsonCodec`)**: Canonical `.animlib` JSON reader + serializer + SHA-256 `SourceHash` + Aseprite JSON geometry parser.
   - **GPU Frame-LUT Export (`AnimLibraryBlob.BuildGpuFrameLut()`)**: Packs all tracks and cumulative frame tables into compact GPU structs for O(1) CPU crowd rendering.

2. **Pluggable Unity Runtime (`ZeroEngine.Animation`)**
   - Thin narrow contracts: `IActorAnimationDriver`, `IPixelFramePoseSource`, `PixelFramePose`, `PixelJuiceState`.
   - `PixelAnimationPlayerBehaviour`: Hero runtime host with pluggable `DeltaTimeProvider`, `AutoApplyJuiceMarkers` + timed local `TriggerHitstop`, `ExternalFlipXOverride`, built-in zero-GC **Pixel Juice** (`TriggerSquashStretch`, `TriggerShake`, `TriggerFlash`, `PaletteRow`), O(1) multi-atlas residency leases, and **Paper-Doll multi-layer sync** (`PixelPaperDollLayer`).
   - `PixelSpriteQuadRenderer`: Standalone out-of-the-box zero-GC renderer for projects without custom URP RendererFeatures.
   - `AnimLibraryAsset`: Read-only imported asset storing baked `AnimLibraryBlob`, `SourceHash`, and paired primary/additional diffuse & normal textures.
   - `AtlasResidencyService` & `IAtlasTextureLoader`: Reference-counted async texture residency with generation-guarded stale-completion discard.
   - `CrowdGpuAnimBatcher` + `ZeroCrowdGpuInstanced.shader`:
     - **True GPU Frame-LUT Mode (`BindGpuFrameLut` + `AddGpuLutInstance`)**: Uploads tracks & frames once to `StructuredBuffer`, evaluates non-uniform frame binary search on GPU (8 unrolled steps) -> zero per-agent CPU frame sampling.
     - **GPU Palette Swap LUT (`_PaletteLutTex` + `paletteRow`)**: 1-pixel row color ramp remapping for instant faction/costume variants in the same instanced draw call.
     - 4-pass URP 17 shader (`UniversalForwardOnly`, `ShadowCaster`, `DepthOnly`, `DepthNormalsOnly`) with 4×4 Bayer dithered AlphaClip.

3. **Optional Adapters (Auto-Enabled via `versionDefines`, Zero Hard Dependencies)**
   - `ZeroEngine.Animation.Timeline` (active when `com.unity.timeline >= 1.0.0`): `PixelAnimTrack`, `PixelAnimPlayableAsset`, `PixelAnimMixerBehaviour` using `ExternalOverrideLease`.
   - `ZeroEngine.Animation.Addressables` (active when `com.unity.addressables >= 1.0.0`): `AddressablesAtlasTextureLoader`.

4. **Single-Source Editor Workflow (`ZeroEngine.Animation.Editor`)**
   - `AnimLibScriptedImporter` (`[ScriptedImporter(3, "animlib")]`): Bakes `AnimLibraryBlob`, validates SHA-256, multi-atlas primary/secondary textures (Atlas `0..N`), and optional Aseprite JSON geometry.
   - `AnimLibInspectorEditor`: Interactive `.animlib` Inspector with live sprite preview, Play/Pause/Scrub timeline, FPS control, and one-click `contact` marker & `window.cancel` authoring.
   - `AnimLibAsepriteAutoSync`: `AssetPostprocessor` automatically syncing frame durations/rects from updated `.aseprite.json` files while preserving authored `markers`, `windows`, and `sockets`.
   - `AnimLibAuditUtility`: Project-wide `.animlib` schema, hash, and strict production gate audit.

## Dependencies

- Required UPM dependencies: **none** (`dependencies: {}`).
- Optional integrations enabled automatically when present:
  - `com.unity.timeline` (`ZEROENGINE_TIMELINE`)
  - `com.unity.addressables` (`ZEROENGINE_ADDRESSABLES`)

## Verification

- **L0 Package Audit**:
  `python -B Tools/Packages/audit_packages.py --root . --output <report.json> --check`
- **L0 Portable .NET Core Tests**:
  `dotnet test com.zerogamestudio.zeroengine.animation/Tools~/PortableTests/Animation.Tests.csproj`
- **L1 Unity DevHost Tests**:
  `python -B Tools/Packages/dev_host.py sync --package com.zerogamestudio.zeroengine.animation` and run EditMode tests for `ZeroEngine.Animation.Tests.Core` and `ZeroEngine.Animation.Tests.Editor`.
