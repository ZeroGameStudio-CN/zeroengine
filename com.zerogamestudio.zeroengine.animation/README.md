# ZeroEngine Animation (`com.zerogamestudio.zeroengine.animation`)

Deterministic, AI-friendly, zero-GC 3-layer frame-by-frame animation framework for HD-2D / pixel / stylized games in Unity 6, designed to replace heavy `AnimatorController` state graphs while keeping Unity Timeline, Cinemachine, and custom URP renderers first-class.

## Architecture

1. **Pure C# Deterministic Core (`ZeroEngine.Animation.Core`, `noEngineReferences: true`)**
   - Zero Unity or third-party DLL dependencies (runs in Unity, headless servers, CI, and `.NET` portable tests).
   - 3-layer arbitration: `Base < Action < ExternalOverrideLease` (with optional owner-liveness probe for deferred PlayableGraph teardown).
   - `double` wrapped clocks, non-uniform per-frame durations (e.g. 85ms blink), `dt` sanitization, strict half-open `(prevTime, currTime]` marker collection with `maxLoops` burst cap, `Enter/Loop/Exit` phase transitions, combo cancel windows, distance-driven `MetersPerCycle` locomotion + `CarryNormalizedPhase`, `MirrorX` socket/rootDelta/normal-tangent flip, multiplicative `AnimSpeedLease` (including `0` hitstop), `ResetForPool()`, and `CaptureSnapshot()`/`RestoreSnapshot()`.
   - Zero-dependency `.animlib` (UTF-8 JSON Schema v1) parser, SHA-256 `SourceHash`, and static validator (`RequireProductionReady`, `RequireOffensiveContactMarker`).

2. **Pluggable Unity Runtime (`ZeroEngine.Animation`)**
   - Thin narrow contracts: `IActorAnimationDriver`, `IPixelFramePoseSource`, `PixelFramePose` (also compatible with future Spine or 3D `PlayableGraph` adapters).
   - `PixelAnimationPlayerBehaviour`: Hero runtime host with optional `SpriteRenderer` flip mirror.
   - `AnimLibraryAsset`: read-only imported asset storing canonical JSON, `SourceHash`, and paired textures.
   - `AtlasResidencyService` & `IAtlasTextureLoader`: reference-counted async texture residency with stale-completion discard.
   - `CrowdGpuAnimBatcher` + `ZeroCrowdGpuInstanced.shader`: 64-byte `CrowdGpuAnimInstance` + CPU frustum culling + `StructuredBuffer` + `Graphics.RenderMeshPrimitives` + 4-pass URP shader (`UniversalForwardOnly`, `ShadowCaster`, `DepthOnly`, `DepthNormalsOnly`) with 4×4 Bayer dithered AlphaClip.

3. **Optional Adapters (Auto-Enabled via `versionDefines`, Zero Hard Dependencies)**
   - `ZeroEngine.Animation.Timeline` (active when `com.unity.timeline >= 1.0.0` is installed): `PixelAnimTrack`, `PixelAnimPlayableAsset`, `PixelAnimMixerBehaviour` using `ExternalOverrideLease`.
   - `ZeroEngine.Animation.Addressables` (active when `com.unity.addressables >= 1.0.0` is installed): `AddressablesAtlasTextureLoader`.

4. **Single-Source Editor Importer & Audit (`ZeroEngine.Animation.Editor`)**
   - `AnimLibScriptedImporter` (`[ScriptedImporter(1, "animlib")]`): imports `.animlib` directly into read-only `AnimLibraryAsset`, validating SHA-256, optional upstream Aseprite JSON geometry (`ctx.DependsOnSourceAsset`), and paired texture dimensions.
   - `AnimLibAuditUtility`: project-wide `.animlib` schema, hash, and strict production gate audit.

## Dependencies

- Required UPM dependencies: **none** (`dependencies: {}`).
- Optional integrations enabled automatically when present:
  - `com.unity.timeline` (`ZEROENGINE_TIMELINE`)
  - `com.unity.addressables` (`ZEROENGINE_ADDRESSABLES`)

## Downstream Integration & Migration Notes

- **TCE / Combat Integration**: Gameplay systems (e.g. `ZeroEngine.Combat` / `ZeroEngine.RPG` / `TceVisualDynamics`) should depend only on `IActorAnimationDriver` and await both `MarkerTriggered` (`contact`) and `ActionEnded(handle, reason)` so high-priority Break/Defeat preemption or pooling never deadlocks turn flow.
- **Custom URP Renderers**: Read `PixelFramePose` via `IPixelFramePoseSource` to obtain `DiffuseTexture`, `NormalTexture`, `UvRect`, `FlipX`, and `InvertNormalTangentX` directly without requiring `SpriteRenderer.sprite`.

## Verification

- **L0 Package Audit**:
  `python -B Tools/Packages/audit_packages.py --root . --output <report.json> --check`
- **L0 Portable .NET Core Tests**:
  `dotnet test com.zerogamestudio.zeroengine.animation/Tools~/PortableTests/Animation.Tests.csproj`
- **L1 Unity DevHost Tests**:
  `python -B Tools/Packages/dev_host.py sync --package com.zerogamestudio.zeroengine.animation` and run EditMode tests for `ZeroEngine.Animation.Tests.Core` and `ZeroEngine.Animation.Tests.Editor`.
