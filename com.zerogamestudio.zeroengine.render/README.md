# ZeroEngine Render

The package includes Render, GameFeel, Haptics and FloatingText.

## 2.0.0 · Pure-GPU single-generation entry & SRP-Batcher VisualPalette header guard

- **Breaking (`ZeroEngine.Render.Entry`)**: Retires legacy CPU entry reconstruction (`SpriteEntryFragments`, `MeshEntryReconstruction`, `MeshPoseProjection`) and unused shader IDs (`MainTex`, `Fade`) in favor of pure-GPU `EntryGridBodyDriver` + shared 232-quad `EntryGridShardView` + `EntryGridReconstruction.hlsl`.
- `EntryGridBodyDriver` deduplicates overlapping drivers on the same renderer with LIFO `MaterialPropertyBlock` restoration (`beginContextRendering -> endContextRendering`) and isolates PlayMode host lifetime (`DontSaveInBuild`).
- `VisualPaletteMaterial.hlsl` adds a backwards-compatible `#ifndef ZEROENGINE_VISUAL_PALETTE_IN_CBUFFER` guard so URP palette shaders can declare `_VisualPaletteMode`/`_VisualPaletteInk` inside `CBUFFER_START(UnityPerMaterial)` for full SRP Batcher compatibility.

## 1.5.4 · BloodFormation LRU mesh cache, merged drop rendering, fast contact field & zero-List sampling

- `BloodFormation.SurfaceCache` / `FormationSurface` replace full-clear eviction (`>8` meshes / `>=24` templates) with bounded LRU retention (48 meshes / 64 templates), precompute per-cell surface shading/seam terms, cache renderer/material state via `Shader.PropertyToID`, and upload via `Mesh.SetColors`.
- `BloodFormation.Scatter` merges refined heavy+fine drops into one `ParticleSystem` (suppressing empty `Spray`/`Strands` renderers and `SetParticles` uploads), replaces per-swing `280x128` retarget scans with session-cached `16x16` opaque-pixel LUTs (`GetNearestLookup`), optimizes `ContactField` with sorted early-break + squared-distance rejection, uses analytical derivative velocities and zero-alloc `FastRandom`, and adds `Pose.Read(renderer, includePropertyBlock)` + `Pose.CopyFrom`.
- `BodyVisualSampler` replaces growing `List<T>` + `ToArray()` with 2-pass exact-size allocation, pools sample-center buffers via `ArrayPool<float>`, and uses `GetRawTextureData<Color32>()` for readable `RGBA32` async crops.
- Verified with `BloodFormationTests` + `BodyVisualSamplerTests` (25/25) and `BloodFormationPlayModeTests` (1/1).

## 1.5.3 · Scoped blood geometry shortlists, 2D ground cache, lazy floor columns & zero-LOH burst pooling

- `BloodGeometryProbe` adds re-entrant `QueryScope` frame snapshots with flat-float AABBs, lazy `floorDecks`/`lowerStepDecks`/`occluderDecks` spatial shortlists, a 512-entry exact `Check2D` ground-raycast cache, single-pass cached `ScanRoom` transform/material filtering, and `EnsureBound`.
- `BloodFloorImpacts` / `BloodWallImpacts` add lazy column probing (`BeginLazySupportColumns`) and dirty-rect clear/trim/patch scans; `BloodFluidTracks` wraps `EmitSpray`/`StepActor` in `QueryScope`, caches probe delegates (zero closures), and uses `GetRawTextureData<Color32>()` texture copies; `BloodBurstView` pools `GroundEmitter` particle buffers (eliminating per-death ~132 KB LOH allocations) and scopes ground-landing queries; `BloodWorldSplatterPool.Init` reuses bound room caches via `EnsureBound`.
- Verified pixel-exact parity on `NPCFightRoom` (`143.8ms` -> `0.75ms` steady avg / `1.06ms` max, `pair2` `1.22ms`, `500lower` `54.7ms` -> `0.31ms`) and all `ZeroEngine.Render.Tests` blood suites.

## 1.5.2 · Lower-step blood geometry probe cache & allocation-free hot path

- `BloodGeometryProbe` precomputes colliderless lower-deck name eligibility (`LowerNameAllowed`), indexes lower-step candidates in `lowerDeckIndices`, refreshes non-virtual deck bounds at most once per frame, filters by cached float AABB before native `IsLiveDeck`/`Col3D` calls, and avoids redundant `IsCombinedStaticChunk` scans.
- Verified against `RoomFight_Quarry_001` elevated oil-robot deaths (`EmitHot[1..5]`: `370–482ms` -> `6.8–10.3ms`, `IsLowerStepPixelSupported(500)`: `674.5ms` -> `3.2ms`, `TryProbeLowerStepSurface(200)`: `154.2ms` -> `1.1ms`) and `ZeroEngine.Render.Tests.Editor.Blood*` (36/36).

## 1.5.1 · Organic multi-lobe splatter math, tight-fit GPU volumes, and zero-GC hot paths

- Replaced uniform stratified floor/debris scatter with Box-Muller 2D elliptical Gaussian-mixture multi-lobe splatter, log-normal radial reach, Pareto droplet sizing, uncorrelated 360° golden-angle debris azimuths, and SplitMix32+Gaussian clustered grounded Z (`BloodFluidImpacts`, `BloodBurstView`).
- Shrunk `BloodFluidTracks` floor & wall depth-projected cubes tightly to actual painted bounds via `_InkUvRect`, bounded wall trimming to painted pixels, eliminated per-death/per-room/per-frame `GetComponent` & array GC allocations across `BloodFluidTracks`, `BloodGeometryProbe`, `BloodResidueStore`, `BloodBurstView`, `BloodImpactView`, and `BloodFormation.Scatter`, and skipped redundant empty air-mesh uploads.

## 1.5.0 · Wide-Z 3D blood/oil projection, oil sub-emitter guard, and debris physics/TTL

- `BloodFluidTracks` / `BloodFloorImpacts` / `BloodGeometryProbe` upgrade floor & wall impact receivers to unified 3D depth-projected volumes (`kind == 6`) spanning real 3D floor decks and lower step tiers across both blood and oil fluids, with `BloodFluidContacts.Mute2DPuddleSubEmitters` reversibly suppressing legacy delayed 2D collision/death puddle sub-emitters without retiring host particles.
- `BloodBurstView` spreads grounded authored particles and debris across the full 3D deck Z span, separates flesh vs bone bounce restitution/rolling/settle interpolation, and `BloodVisualContext.ResidueHoldSeconds` (default `7.5s`) + `BloodResidueStore.Advance(float)` sink and pixel-dissolve settled chunks cleanly.

## 1.4.0 · Converged body blood stains and fade acceleration

- `BloodStainMask.AccelerateFade(float)` exits remaining hold without a visual pop and accelerates fade within the target remaining budget (auto-resetting on new `Deposit`/`ResetForPool`). `BloodSurface` adds `DisplayFade`, `LookupTexture`, `AccelerateFade(float)`, and static per-renderer convergence helpers (`TryGetActiveStain`, `AccelerateActiveFadeForRenderer`, `SetOverlaySuppressionPredicate`) so post-process visibility/highlight passes can composite active body stains in a single pass across local and replicated actors while suppressing redundant overlays.

## 1.3.0 · Exposure sampling and FloatingText prewarm telemetry

- `SurfaceWeatherExposureFrame.Sample(in SurfaceWeatherProjection, float[], Vector3)` exposes allocation-free CPU depth exposure sampling shared by `SurfaceWeatherExposureFrame` and the URP capture backend.
- `FloatingTextRenderer` adds `EnsureCapacity(int, bool)` prewarming plus `GeometryHashSkips` and `CapacityGrowths` counters; `FloatingTextSystem` exposes `Prewarm(int)` and matching telemetry properties.

## 1.2.2 · Dynamic meshes and ribbons

Mesh and ribbon batches share buffer growth, upload, driver lifetime and idle pruning.
Each batch keeps its own submitters, execution order and UV layout. Optional channels
are allocated on first use. Introducing a channel partway through a batch fills earlier
vertices with their defaults, including when the UV input format changes.
Mesh groups retain their existing rollback boundary.

Ice fragments and bleed drops use the same nearest-surface query with independent
buffers. The two effects retain their original wall distance cutoffs and custom probes.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.render -->

# ZeroEngine Render

Small UnityEngine-only rendering primitives. No TCE, gameplay, pooling service,
project asset or third-party plugin dependency.

## Automatic scene surface weather contracts

`Weather/SurfaceWeatherField` is a read-only world-space projection of a consumer's
existing wetness/snow state. It has no weather clock, camera target or save format.
Up to 32 stable XZ regions blend with normalized weights; equal-priority neighbours
do not introduce a dry strip. Higher priorities override lower priorities. Invalid
replacement leaves the previous field intact.

`SurfaceWeatherProjection` and `SurfaceWeatherExposureFrame` share the same bounded
projection, surface bias and four-tap exposure sampling as `SceneSurfaceWeather.hlsl`.
The URP adapter publishes its CPU pixels and GPU textures as one generation. Callers
sample actual contact positions, including any product-owned visual-ground offset.
`SurfaceWeatherExposure.Current` exposes the one scoped geometry publisher to
contacts and precipitation without giving those readers a rendering dependency.

The consumer retains world state and artistic choices. `SurfaceWeatherMaterialSources`
lets another presentation layer identify an original material behind a temporary
weather borrow; the URP owner unregisters that mapping when releasing the borrow.
There is no dependency on a product scene, actor, material library or content name.

## Blood presentation in 0.11.0

Create a `BloodVisualContext` per visual session. The default
`BloodArtDirection.Baseline` keeps the existing effects. To opt into puddles,
drips, footprints and the lens overlay, supply decal and lens shaders, set
`ResidueParent` to the live room and call `SetArtDirection`. Configure
`TerrainMask`, `ExcludedWallMask`, `ViewCamera` and the optional host callbacks
before emitting effects. Tilemap and UI modules allow wall detection to check
painted cells and ignore renderers below a Canvas.

Call `ClearScope()` before reusing a room and `Dispose()` when the session ends.
Switching back to `Baseline` clears the extra decals and lens. The existing
three-argument resource constructor remains available. The URP loader in
`com.zerogamestudio.zeroengine.render.urp` 0.10.0 supplies all four shaders.

## StatusVisualTrack

A single track follows a held visual strength and two one-shot signals.
Call `Advance(delta, target, smoothTime)` with the host clock. `Normalize(count, maximum)`
maps a bounded count to a strength. Use `Emphasize()` for a confirmed action, including a
renewal at the cap, and `Relieve()` for an explicit interruption. Retargeting alone
never plays either signal. A zero target cancels the accent and permits a relief tail.
`Accent` and `Relief` return progress and opacity, with an independent `Variation`
per accent. Release the host binding when its subject is released. The track has no
subscriptions, static registries or dependency on TCE or a particular shader.

## SpritePoseHistory

Construct with distinct, caller-owned `SpriteRenderer` targets. `TryCapture`
freezes a non-null sprite's frame, world TRS, flips, color and sorting into one
fixed-capacity record. Only Simple draw-mode sprites are supported; sliced/tiled
renderers are rejected. Duration and tint are per-capture inputs. A full buffer
returns false unless `replaceOldest` is explicitly true. Invalid capture leaves
the old playback unchanged; passing a target as source is rejected.

Call `Advance(delta, intensity)` with the owner's clock. Zero, negative or nonfinite
delta does not advance age. Intensity is clamped and changes visibility only.
Expiry and `Clear` disable targets and release borrowed sprite references, without
destroying renderers, textures or materials. Source reuse/destruction cannot alter
an existing record. Capture/playback after construction has no managed allocation.
TRS does not promise exact shear reconstruction. Material choice stays with targets.

POB keeps its serialized sampling component and delegates just snapshot playback.
Existing TCE Presentation owns one-shot mesh/layered/ghost graph effects; this
high-frequency fixed-capacity path does not replace that runner or duplicate a TCE
effect system.

## FlowPattern.hlsl

Include `Runtime/Shaders/FlowPattern.hlsl`. Scalar functions use the same source and
GPU vectors as Godot `zero_render/flow_pattern.gdshaderinc`. Distances/periods share
the caller's spatial unit and phase is in cycles. Closed periods fit an integer
number of repetitions; wrapped dash distance treats both ends and the loop seam
equally. Tracer, open-line dash and chevron functions preserve POB's current math.
Inputs must be finite. Geometry, AA footprint, style, material and time are supplied
by the caller; the include never reads engine time or scene resources.

## Verification

Run the `ZeroEngine.Render.Tests.Editor` assembly, plus affected consumer tests.
It checks bounded lifetime/overflow, snapshot independence, cleanup, invalid input,
managed allocations and actual GPU results against `render_flow_vectors.json`.
Those vectors must match the Godot fixture byte-for-byte. Actual gameplay camera
checks are additionally required for visible consumer changes. Package tests do
not prove platform/export or human visual acceptance.

Consume through the official ZeroEngine Git UPM URL pinned to a tested commit.
Local file references are temporary verification only, never shared-project pins.

2026-09-12 Windows verification (Unity 2022.3.62f3, URP 14.0.12): package EditMode
8/8 including 20 GPU vectors and allocation checks; POB blade/telegraph regression
85/85; isolated real-entry PlayMode 1/1 (Intro, base, three warning shapes, stop and
cleanup). Actual game-camera captures were inspected. The test kept 94 monitored
configuration/material/settings files unchanged; its temporary fixture was removed.
Godot counterparts passed their own 468 tests and 20 GPU vectors, and the independent
game's pinned adoption passed 292 tests after its separate naming/asset cleanup.
These results do not qualify other render pipelines, platforms or exported Players.

## Caller-clocked body visuals

`BodyVisual` renders a borrowed Sprite/Mesh/SkinnedMesh pose supplied through
`IRenderPoseSource`. `RenderPoseSnapshot` owns copied meshes, while sprites,
textures and authored materials remain borrowed. `RenderPoseRenderer` owns only
its overlay views. The current body plane is XY; this API does not promise an
arbitrary 3D skin-surface effect.

`BodyVisualHost` merges appearances by kind while retaining independent source
leases and clock functions. Call `Advance` after the pose producer; dispose a
lease when its logical source ends. Timed views, retirement tails, shared small
particle budgets and resource-retain callbacks use the supplied clocks. The
host has no Buff/Core/Addressables/Spine SDK or wall-time dependency. A frozen
actor may supply an independent gameplay-domain clock for its ice appearance.
`SetStatusEffectsVisible` gates all status kinds uniformly (`Frozen`,
`FrozenSolid`, `Burning`, `Poisoned`, `Bleeding`, `Electrified`, `Weakened` and
`Resonating`) while leaving `ShadowPulse` and `Glow` unaffected.

Version `0.9.0` adds out-of-the-box `BodyVisualHost` integration and 3D / HD-2D billboard support:
- `BodyVisualResources` now optionally carries `VisibleStatus`, `MaskReduction`, `BleedSurface` and `BleedWorldDrops` alongside `Body`, `Surface` and `Specks` (backward-compatible 3-arg constructor retained).
- `BodyVisualHost` automatically selects `VisibleStatus` + advances an owned GPU `BodyVisibleBounds` for `Poisoned`, `Weakened` and `Resonating`, and automatically selects `BleedSurface` + drives an owned `BleedWorldDrops` for `Bleeding` (with `SetExternalBleedDropsManaged(true)` for callers using custom Spine pinned-wound views).
- HD-2D / 3D support: `BodyVisual` aligns silhouette masks, atmosphere quads and specks to rotated billboard planes (so Y-rotated billboards never collapse), `BodyVisualHost.SetDepthOffset(float)` prevents 3D perspective Z-fighting, `BodyVisualHost.ConfigureTerrain3D(...)` enables 3D `Physics.Raycast` ground probes and flat-on-ground 3D pixel blood puddles (`BleedWorldDrops.WorldSpaceMode.Billboard3D` + `Advance3D`), and `IceShellFragments.Capture3D(...)` shatters rotated billboards in their facing plane with 3D ground bounces.

Version `0.8.0` adds three pipeline-agnostic body-status primitives under
`Runtime/BodyVisuals/`:
- `BodyVisibleBounds`: reduces a posed `_BodyMask` RenderTexture on the GPU into
  a 1×1 `_BodyVisibleBoundsTex` using a caller-supplied reduction shader.
- `BleedWorldDrops`: caller-clocked world-space 16-PPU onset spurts, gravity
  droplets, bounce splashes and real 2D terrain-probed ground stains with
  `VisualPalette` support, decoupled from gameplay and buff systems.
- `IceShellFragments`: bounded, caller-clocked Voronoi fracture of a copied
  `RenderPoseSnapshot` with deterministic floor/slope/wall/ledge collisions and
  floor-space downward crumble melt.

`BodyVisualSettings` and `VisualPalette` describe appearance only; they never
apply damage, freeze controls, stats or save settings. Pipeline shaders are
supplied by `BodyVisualResources`. The URP package provides ready-made resources.
Authoring presets and game-specific lifetime/loading adapters remain consumers.

Use `VisualPalette.Remap` for colours calculated in C# and `VisualPalette.hlsl`
for shader colours. `VisualPaletteMaterials` caches ink variants per authored
material and binds them to consumer-selected renderers and particle trails.
Call `SetInk` with the shader-space colour, apply the binding on palette changes,
and restore it on disable. Clearing the cache restores live renderers and
invalidates old bindings so pooled effects can bind again in the next session.
The consumer owns the setting and decides which renderers participate.

`BodyVisualSampler.ReadSprite` samples the cropped sprite texture with its atlas
UVs. It preserves row-major output and the original triangle order where
triangles overlap. The generic overload converts each retained sample in that
same order.

## Sprite formation and dispersal in 0.12.0

Use `BodyVisualSampler.ReadSpriteAsync` on Unity's main thread for a single
sprite. It snapshots geometry before dispatching the raster work. Readable
textures use a cropped CPU copy. Non-readable textures use an asynchronous
GPU readback with no synchronous fallback. Unsupported readback, an empty
sprite or a crop exceeding the pixel budget returns an empty array. Cancelled
requests do not publish samples. Await the task without blocking Unity's thread.
The existing synchronous overloads retain their conversion and ordering rules.

For a sequence of poses, use `BodyVisualSampleCache`. Request the anticipated
frames, prioritize the displayed one with `Request(sprite, true)`, and call
`Pump(Time.frameCount)` once per game frame. The default allows three outstanding
reads and one fresh dispatch per frame. It keeps up to 256 ready sprites and
262144 samples with LRU eviction (`TryGetValue` and `Request(sprite, true)`
refresh recency) and skips destroyed queued sprites without burning the frame's
dispatch slot. The cache owns the arrays it publishes. Treat them as read-only.
Leave the native view visible while a contour is missing or empty. Clear the
cache when replacing its assets and dispose it when its session ends.

`BloodFormation` owns a session's particles, materials and meshes. The caller
supplies a shader, flow and mist textures, a palette mapping if needed, poses
and elapsed time in seconds. The shader uses `_Mode` values 0 for cells, 2 for
beads and 3 for filaments, plus `_NoiseTex`, `_CloudTex`, `_Clock`,
`_LiquidSurface` and `_ZTest`. The caller retains ownership of these assets.

1. During loading, call `AdvanceWarmup()` on successive frames until it
   returns true. It exercises the display and overlapping particle paths with
   a hidden placeholder. It needs no equipped sprite. Keep that scene alive
   through the steps and dispose the session if loading is cancelled.
2. Use `CreateCache()` per independently animated layer. Read the renderer into
   a reusable `BloodFormation.Pose` and check `BloodFormation.Supports(pose)`.
   Use `BloodFormation.Outline.Measure(samples)` for the starting shape.
3. Pass the pose, ordered samples, seed, origin and profile to `Gather`.
   Call the returned arrival's `Draw` with normalized progress and elapsed time.
   The profile controls arrival, colour return, film opacity and peeling.
   Dispose the arrival at handoff and restore any caller-owned visibility.
4. Use `GatherDrops` for standalone droplet-only gather without a coating
   surface (such as compact projectiles), and `Disperse` for independent
   outward tails. Drive dispersal tails with `Draw(now - Started)` and dispose
   them at `Duration`. Clear the layer cache on a rebind. Disposing the session
   releases its outstanding effects, parked displays and batches.

The package has no automatic startup, input bindings, equipment rules or
project-specific palette state. See `Tests/Editor/BloodFormationTests.cs` for
lifecycle, pooling and GPU sampling checks.

## Portable footstep fragment math

`Runtime/Shaders/SurfaceFootstepMath.glslinc` implements `zero.render.surface_footstep.v1`,
adapted from POB's owned WaterFootstep implementation. It provides ripple, splash, dust,
spark, leaf, snow, petal and chip masks from caller UV, normalized age, stable random
and profile uniforms. It does not read engine time or scene textures. Engine-specific
wrappers own shader aliases, blend state, vertex streams, clocks, particle motion and
budgets; no engine nodes or particle modules are automatically translated. This is an extraction of our implementation,
not Octopath game code/assets.

## Optional wetness / snow layer

`Runtime/Shaders/SurfaceWeatherMath.hlsl` provides `ZeroApplySurfaceWeather`.
It accepts base color, smoothness, world position/normal, independent wetness/snow
and at most eight roof bounds, returning color plus smoothness. Zero state is
identity. The caller retains UV mapping, pixel style, lighting, cutaway, alpha
and resource lifetime. This layer does not replace a consumer's authored shader.
Upward-facing snow blends continuously; vertical faces and sheltered ground do
not receive coverage. The URP package also offers a plain opaque PBR wrapper.

`SurfaceWeatherField` and `SceneSurfaceWeather.hlsl` use the same region weights.
Overlapping regions at the highest participating priority are normalized together.
When their total coverage is below one, the remaining coverage uses `DefaultValue`;
an isolated region therefore fades into the background through its outer feather.
Zero feather retains an explicit hard edge. The field owns no weather clock or save data.

### Presentation-owner material changes

After replacing a renderer material recipe, call `SurfaceWeatherMaterialSources.NotifyRendererMaterialsChanged(renderer)`. Active adapters can immediately rebind renderers they already track. This notification does not discover new objects or mutate materials by itself. Resolve borrowed weather materials before retaining an authored source; never retain a temporary weather instance as another owner's restoration source.

The consolidated baseline retains the POB-consumed blood views, surfaces, residue and upload coordination, body-bounds cache and renderer-opacity bindings from `8b06c811`. Existing `ZeroEngine.Render` APIs and asset GUIDs are preserved.
BloodSurface reads the authored `_Fade` value only for source shaders explicitly selected by the effect material's `BloodDissolveSource` or `BloodDissolveSourceAlt` override tags. Set those tags before binding a surface. Per-material property blocks take precedence over the renderer block and shared material.
Spatial impact and death strands share a stepped taper with strand-local shading. Settled puddle meshes carry a darker pixel edge and irregular interior shading through vertex colors.
The built-in dependencies are Audio, Particle System, Physics, Physics 2D, Tilemap and UI. Blood collision queries and removal of borrowed spray colliders/audio must also compile in a clean consumer without unrelated gameplay packages.

## Caller-clocked surface attachments

ZeroEngine.Render.Attachments provides the shared XY-plane attachment algorithms:

- SurfaceAttachmentPose keeps a supplied local tip pinned to a moving or mirrored reference and evaluates the elastic landing from caller time. Apply returns true once settled; the host owns stopping, reset and lifetime.
- SurfaceAttachmentPose.SampleCounterRecoil returns a normalized first swing and a shorter, smaller opposite swing. Pass elapsed phase after seating, with 1 at the first return through the incoming angle, then scale the result by the peak angle. The host chooses the phase rate, peak angle and when to use the response.
- SurfaceAttachmentPlacement.Resolve finds a bounded geometric contact inside the authoritative hit region. TryFindVisibleContact separately follows the current opaque renderer surface, adapting probes to local scale/rotation while leaving the hit unchanged. Reach and minimum exposed span come from the moving visual, rather than a monster profile.
- EmbeddedSpriteAttachment borrows a sprite and target renderer, crops the configured hidden tip span, aligns the visible endpoint across camera depth and restores sprite, local position and prior rendering visibility on release. Call UpdateDepth before applying the attachment pose, then SetContactVisibility after the target's current animation/mesh update. Restore ends the visual lease.

The host supplies hiddenTipLength in sprite-local units, a finite depth offset, the local tip, contact, target region and clock. POB keeps its existing art values and serialized component types; its TCE recall Effect continues through the native projectile owner. Runtime types have no TCE, Core, damage, recall, pooling, save, Spine SDK, or project-asset dependency. Other TCE effects or state machines call these primitives through their own lifetime adapter; extraction needs no duplicate graph Effect.

Supported coverage sources are Simple SpriteRenderers and readable triangle MeshRenderers with one atlas (_MainTex or _BaseMap). UV coverage is cached within 16 MiB total and 4 MiB per atlas, using readable pixels or one asynchronous GPU readback. Unknown/unavailable coverage reports no proven visual contact. Mesh limits are 8192 vertices / 24576 indices. Cropping supports unpacked sprites; packed assets retain the borrowed sprite. Materials and source textures remain borrowed. Generated crop sprites are session caches reset on subsystem registration.

The APIs run synchronously on the Unity main thread and are not thread-safe. They preserve the current XY contract rather than promising arbitrary 3D skin attachment. Target lifetime, extraction damage, restore-before-pool behavior and gameplay registration remain host responsibilities.

Focused verification: ZeroEngine.Render.Tests.SurfaceAttachmentTests, then consumer projectile recall/embedding checks and real gameplay capture. Package-only tests do not establish player release or human visual acceptance.

For projectile flight-to-contact transitions, `SurfaceImpactMotion` takes the incoming direction, speed, spin and a stable visual sequence. It carries entry motion while applying angular recoil with the tip fixed, and supports different clearance and rebound weights for geometry and moving bodies. Keep contact detection, surface selection and gameplay stop decisions in the host.

For a resolved hit that already has an authored contact anchor, add `RetainedProjectileSprite` to the presentation sprite. Call `Begin` with the contact, incoming orientation and a target-lifetime predicate. It follows the anchored point in 2D or 3D and applies the shared counter-recoil before fading. Pass a pool-return callback; each visual expires independently. Call `End` on invalidation or teardown. The package owns visual playback and lease cleanup. The game passes the contact only after its resolved projectile comes to a stop and chooses which hits should keep a mark.

## Caller-clocked two-layer nano-hex barrier

`NanoHexBarrierVisual` renders a self-contained two-layer depth-sorted shield around any target `Renderer` (`sortingOrder - 1` back quad and `sortingOrder + 3` front quad) using caller-supplied `centerProvider`, `sizeProvider` and `clockProvider` delegates. Call `NanoHexBarrierVisual.Show(...)` to activate, `TriggerHit(direction)` to pulse directional impact cells at the current caller clock, and `Hide()` (or disable/destroy the host) to deactivate and clean up owned quads. Supply an explicit `Shader` or let the component resolve `Resources.Load<Shader>("ZeroEngine/BodyVisuals/NanoHexBarrier")` provided by `ZeroEngine.Render.Urp`. The component has no gameplay, buff, pooling, URP or third-party dependencies.

## Dynamic runtime batching in 0.13.0

`ZeroEngine.Render.Batching` provides reusable per-frame CPU-merged mesh and ribbon batchers plus a shared `BodyVisualBatchRenderer` for high-frequency combat visuals without altering shader look, sorting order, or lifecycle semantics:

- `DynamicMeshBatch`: merges dynamic meshes (such as pooled floating damage text or quad/submesh emitters) grouped by `(material, layer, sortingLayerID, sortingOrder)`. Supports automatic `IndexFormat.UInt32` when vertex counts exceed 65,535 (when hardware supports 32-bit index buffers), transactional `BeginGroup()`/`EndGroup(bool commit)` atomic rollback so multi-pass/multi-submesh callers can cleanly fall back to native renderers if any submission is rejected, idle bucket pruning, and `RegisterSubmitter` lifecycle revival across `DisposeAll()` and scene unloads.
- `DynamicRibbonBatch`: merges camera-facing dynamic polylines (`SubmitPolyline`, `SubmitLinearPolyline`) with consistent UV orientation, cumulative 3D arc-length interpolation, per-segment sorting keys, and zero-allocation scratch buffers.
- `BodyVisualBatchRenderer`: batches `BodyVisualHost` / `BodyStatusSpecks` overlays sharing a material and sorting state while preserving native per-host visuals and bounds.

Mesh and ribbon submissions use separate pools with shared chunk selection and
cleanup rules. Submissions reuse the first eligible chunk, including after a
rollback or a frame flush. Disposing one batcher leaves the other intact.

Focused verification: `ZeroEngine.Render.Tests.Editor.DynamicBatchingTests`.

## Shared one-shot particle burst pooling in 0.14.0–0.14.5

- `SharedParticleBurstPool`: consolidates eligible one-shot world-space `ParticleSystem` prefabs into shared emitter instances via `ParticleSystem.Emit(EmitParams, int)`, preserving world-space position/rotation/scale, color, start size, burst schedules, and `SubSystemRegistration` cleanup without per-shot GameObject pool churn or extra draw calls.
- 0.14.2 adds fixed-rotation host bucketing (Identity / Z180 / Y180) for `Local`-space renderers and linear local velocity/force modules, `playbackSpeed` bucketed `TryEmit` overload, non-emitting container root skipping, `SharedParticleBurstPool.EmissionCountScale` (multi-particle scaling floor 1), and `BodyVisual` quantized relative-UV silhouette caching with configurable `BodyVisual.DefaultSilhouetteResolution`.
- 0.14.3–0.14.5 extends `SharedParticleBurstPool` eligibility to `PerParticle` trails (`sizeAffectsWidth` + `dieWithParticles`, forcing `trails.worldSpace = true` and scaling `minVertexDistance` by effective local-to-world scale while rejecting `Ribbon`, unscaled local width, and outliving trails) and `High`-quality `World` collisions without collision messages; compensates `LimitVelocityOverLifetime` and `NoiseModule` (`Constant`/`TwoConstants`/`Curve`/`TwoCurves` + frequency) respecting `ScalingMode` (`Local`/`Hierarchy`/`Shape`) and rejecting zero/non-uniform scale on `Local`→`World` conversion, keeps emission-disabled hosts looping (honoring `host.Paused`) so `ps.time` never stalls after `main.duration`, and ignores disabled `ParticleSystemRenderer` alignment.

Focused verification: `ZeroEngine.Render.Tests.Editor.SharedParticleBurstPoolTests`, `ZeroEngine.Render.Tests.Editor.BodyVisualSilhouetteCacheTests`, `ZeroEngine.Render.Tests.Runtime.SharedParticleBurstPoolPlayModeTests`.

## Pure-GPU Entry Grid Presentation

`ZeroEngine.Render.Entry` provides pipeline-agnostic, zero-gameplay-dependency pure-GPU entry presentation primitives for sprites, Spine meshes, and skinned meshes:

- `EntryPresentationShaderIds`: canonical shader property IDs and material-driven contract readers (`SupportsGpuEntryStyle`, `SupportsGpuEntryGrid`, `UsesGpuEntryGrid`, `ReadGridCondenseTier`, `UsesGridCondense`, `ReadGpuGridTiming`, `ReadGpuGridColors`, `ApplyPaletteWithBlueCap`, `ReadDuration`) with linear blue-channel capping (`EntryBlueCap = 0.01171875`).
- `EntryGridBodyDriver`: locks 48-PPU art-pixel cell geometry against live renderer bounds and applies `_EntryGrid*` uniforms non-destructively inside a single URP render window (`beginContextRendering -> endContextRendering`) so Outline, HitFlash, and Spine per-submesh `MaterialPropertyBlock` state and SRP Batcher compatibility are restored immediately.
- `EntryGridShardView`: shares one static 232-quad (`200` Beat-1 blood droplets + `32` Beat-2 arterial band droplets) GPU mesh per actor (1 draw call, zero CPU cutting, zero texture reads), disables rendering after `ShardCutoff` while remaining a screen-space neighbor occluder through `SettleAt`, and performs camera-isolated pairwise horizontal clamping.
- `Runtime/Shaders/EntryGridReconstruction.hlsl`: portable 8-band entry grid alpha/color HLSL contract consumed by custom URP ShaderGraph character shaders.
- `VisualPalette.Apply(MaterialPropertyBlock)`: binds `_VisualPaletteMode` and `_VisualPaletteInk` directly onto renderer property blocks without mutating shared materials.

Focused verification: `ZeroEngine.Render.Tests.Editor.EntryPresentationTests` and `ZeroEngine.Render.Tests.SpriteEntryGatherShaderTests`.



## Portable budgeted shader/SVC/PSO warmup in 0.16.0

- `ZeroEngine.Render.Warmup.ShaderWarmupScheduler<TJob>`, `WarmupBudget`, `WarmupProgress`: zero-Unity pure C# budgeted scheduler handling variant key deduplication, first-frame/boot-preload gating (`CanDispatch`), fair SVC/material interleaving (`ShouldStepCollection`), in-flight async head retention, explicit SVC failure terminal state (`WarmupCollectionStatus.Failed`), and isolated boot vs runtime batch drain state.
- `ZeroEngine.Render.Warmup.RuntimeShaderPrewarmer` and `GraphicsStateWarmupBackend`: Unity main-thread executor and Unity 6000.x `GraphicsStateCollection` parallel PSO backend with declaration-order async shader drain, automatic full-pass offscreen 4x4 LDR/HDR fallback on PSO failure, consumer hook injection (no Addressables/URP dependency), and safe `JobHandle.Complete()` before resource disposal on reset.

Focused verification: `ZeroEngine.Render.Tests.Editor.ShaderWarmupSchedulerTests`, `ZeroEngine.Render.Tests.Editor.RuntimeShaderPrewarmerTests`.

## Blood impact tuning, stain retention and 3D depth spread in 0.16.1

- `BloodStainMask.ConfigureRetention(holdSeconds, fadeSeconds)` and `BloodSurface` forwarding (`HasPending`) let consumers set distinct hold and fade timings per actor role without coupling to gameplay code.
- `BloodImpactTuning` and the 11-parameter `BloodImpactView.Play(..., in BloodImpactTuning tuning)` overload add compact low-intensity hit droplets, depth-spread and arc-jitter tuning, and zero-spray skip while preserving the legacy 10-parameter `Play(...)` signature.
- `BloodVisualContext` adds configurable `WallProbeMaxDistance`, `WallDepthFadeEnd`, `WallProbeFallbackOffsets`, `DeathWallSplatterCount`, and `FloorDepthSpread` consumed by `BloodWorldSplatterPool` for deeper 3D wall detection, twin death wall splatters, and Z-spread floor satellite puddles.
- `BloodBurstView` and `BloodImpactView` guard `Finish()` and lease replacement against re-entrant `Play`/`Dispose` callbacks so shared body-visual leases are never released twice.

Focused verification: `ZeroEngine.Render.Tests.Blood.BloodStainMaskTests`, `ZeroEngine.Render.Tests.Blood.BloodPresentationSuiteTests`.

## Unified 16-PPU multi-fluid impacts, footprints and geometry probes in 1.1.0

- `BloodFluidProfile` defines caller-configured multi-fluid appearance and physics (`BloodFluidProfile.FleshBlood` and `BloodFluidProfile.Oil`, plus palette-remap opt-out `RespectVisualPalette` so non-gore fluids such as mechanical oil stay immune to ink-black gore filters).
- `BloodGeometryProbe` validates real 3D/2D floors and walls against actual geometry/collider coverage (`ProbeFloor` / `ProbeWall` with overhang rejection and per-room static cache invalidation) so puddles and wall splatters never float past real surfaces.
- `BloodFluidImpacts` runs 3D gravity droplets, directional floor splats, wall splatters, and shoe splashes with per-fluid `BloodFluidProfile` tinting, bounded pools, and zero-allocation updates.
- `BloodFluidTracks` manages sole fluid wetness carry, bounded distance/time-decaying 16-PPU footprints (with per-fluid pitch/volume footstep cues), wet-zone transfer, and explicit room-exit rebase (`ClearScene` / `RebaseSoleCarry`) without gameplay dependencies.
- `BloodVisualContext.DeathFloorPuddleEnabled` lets consumers disable legacy double-layered death floor puddles when `BloodFluidImpacts` owns 3D depth floor pools, and `BodyVisualHost.ClearBleedWorldDrops()` clears owned world bleed drops on room exit or in-room warp.

Focused verification: `ZeroEngine.Render.Tests.BloodFluidTracksTests`, `ZeroEngine.Render.Tests.BloodPresentationSuiteTests`, `ZeroEngine.Render.Tests.BloodStainMaskTests`.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.gamefeel -->

# ZeroEngine Game Feel

An optional, pure-System feedback coordinator with reusable channel policies.
The same attack can produce one global camera/stop contribution, separate local
reactions on each target, and a richer audio batch for multiple distinct contacts.
Duplicate collision callbacks do not become additional hits.

The runtime has no Unity or package dependencies (`noEngineReferences: true`).
It does not change damage, gameplay events, time scale, assets or devices. This is
unrelated to `ZeroEngine.Feedback`, the player issue-reporting package.

## Installation

Use the official UPM repository and a commit validated with the consumer:

```json
"com.zerogamestudio.zeroengine.gamefeel": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=/com.zerogamestudio.zeroengine.gamefeel#<tested-commit>"
```

Reference `ZeroEngine.GameFeel` from the consumer assembly. A local `file:` pin is
only a temporary integration tool; restore a tested Git pin before handoff. Add
the package to a Unity project's `testables` to discover its NUnit contracts.

## Choose identity and scope once

```csharp
var global = new FeedbackKey(attackId, pulseId);
var contact = new FeedbackKey(attackId, pulseId, targetLifetimeId);
```

- An attack/pulse identifies the actual event, not a physics callback. Distinct
  attacks and successful continuous-damage pulses get distinct IDs.
- A coordinator instance owns a channel and scope (view, target, audio batch or
  device). Channels never spend each other's admission or share an ambient cooldown.
- Use the two-argument key for an attack's global output. Use a nonzero `ScopeId`
  when one shared batch must distinguish target contacts. All three fields retain
  their full width; scope is not squeezed into a hash of the other fields.
- `FeedbackScopeIds<T>` is an optional weak object/lifecycle adapter. Call
  `Release(target)` on pool disable and `Reset()` on world/session exit. Subsequent
  lifetimes get new IDs, including across registry instances and target types.

The project still maps gameplay semantics and authored resources. Existing event
duration, amplitude, pitch, clips and time domains remain meaningful. The package
provides default coordination policies, not automatic artistic authoring.

## Reusable sensory policies

| Policy | Behavior | Output adapter's responsibility |
| --- | --- | --- |
| `FeedbackDeadlineCoordinator` | Preserve an isolated authored hold; anchor same-group upgrades to the first event; combine dense stronger requests within a bounded burst; recover according to actual occupancy | Apply the returned absolute deadline through an owned stop/time source |
| `FeedbackSignalCoordinator<TSignal>` + `FeedbackMixing` | Suppress repeated signals; preserve an upgraded group's phase; promote explicit output over fallback; apply additive/replace/strongest rules and amplitude budget | Signal identity/liveness, waveform, direction, output and cancellation |
| `FeedbackPeakCoordinator` | Bound local active groups and pending contributions; pair each hit's base with its own final multiplier; keep the peak without replaying the animation | Animation seed, pose, clock and exact group completion |
| `FeedbackBatchCounter` + `FeedbackAudioLayers` | Count distinct contacts inside an existing batch; distinguish single versus clustered output; calculate bounded pulses, cluster/weight layers, volume and pitch | Clip selection, spatialization, pooled voices and the original batch's flush point |
| `FeedbackGroupGate` | Same-group duplicate/stronger admission with commit after successful output | Existing haptic/device priority, energy budget, pause/focus/disconnect safety |
| `FeedbackReservationCoordinator<TVariant>` + `FeedbackScaleState` | Reserve before nested output; bound per-frame counts; retain per-target/prefab identity; compose profile and coordinated scale once | Spawn/pool, variant meaning, critical exemptions and restoring the actual transform |

`FeedbackDefaults` supplies stop recovery/burst/retention and model capacities.
Override a channel's constructor policy when necessary, rather than putting a
cooldown on every weapon or event. Recovery and capacity budgets remain explicit;
removing a blind cooldown does not remove safety or resource limits.

### Global stop and independent local contacts

```csharp
if (effectiveStopSeconds > 0 &&
    stop.TryRequest(global, effectiveStopSeconds, important, extraRest, now, out var deadline))
    ownedTimeSource.RequestUntil(deadline);

// One counter per existing clip batch, with its original flush deadline.
bool newContact = batch.Observe(contact, resolvedVolume, now, flushAt);
if (newContact) distinctContacts++;
var layers = FeedbackAudioLayers.Evaluate(distinctContacts, peakVolume, basePitch,
    flushAt - startedAt, audioSettings, clusterClipAvailable, weightClipAvailable);
```

The output methods are project/sink APIs. Do not introduce a new audio window,
serialize unrelated effects into a queue, or use contact deduplication to suppress
damage. A zero configured stop creates no request and receives no hidden minimum.
Two-argument `FeedbackKey` construction and the existing ledger/reservation APIs
remain available.

### Layered contacts and protected onsets

For distinct contact samples, configure independent detail and weight thresholds.
The seven-argument profile suppresses repeat pulses. The original five-argument
profile keeps its existing behavior.

```csharp
var mix = new FeedbackAudioSettings(1, 1, .86f, .9f, 8, detailAt: 2, weightAt: 5);
var lane = new FeedbackAudioBatch(mix, .025, rapidIntervalSeconds: .18,
    rapidGain: .89f, previousGain: .62f);
```

Keep a lane for each independent family of sounds. When a contact falls outside
`Contains(now)`, flush pending accents and call `Begin(now, pitch)`. Call
`Add(contact, now, gain)` for each contact. Start the main voice immediately
when `Count > 0 && !MainPlayed`. Scale its gain by `MainGain` and apply
`PreviousGain` only to a still-owned previous tail. Commit using `AdmitMain()`
on success. At the end of the frame use `Layers(hasDetail, hasWeight)` and
commit only successful accents with `AdmitDetail()` and `AdmitWeight()`.
A duplicate can raise the peak without adding to density. Reset on world exit.
For a complete mixer, implement `IFeedbackAudioOutput<TClip, TVoice>` and construct
`FeedbackAudioMixer<TClip, TVoice>` with the seven-argument profile. Supply an
optional listener-relative horizontal coordinate to `TryPlay` and call `Flush`
at the end of each frame. Use the shared lane for one contact family and keyed
lanes for distinct material sounds. If all material lanes are busy, `TryPlay`
returns false before starting any output. Choose an explicit fallback in the sink.
The sink owns voice priority, mixer routing, clip availability and lifetime.
It must return null when playback fails and check that a pooled voice still
belongs to the supplied clip and part before updating it.

`FeedbackAudioPan` uses the extreme positions of distinct contacts in the
batch. The main sound tracks their midpoint, the detail follows the outer
edge and the weight stays near the listener. A single location has zero
width regardless of hit count. A missing direction stays centered. Preload
`FeedbackAudioSamples.Accent` and `StereoTexture` to supply mono and wide
versions of the same detail. The wide clip adds a complementary side signal
that cancels in mono. Each accent consumes at most one voice per batch.
The consumer supplies the sound data.

For protected local cues, call `FeedbackOnsetGate.TryBegin` with a valid
action key before starting the voice. Use `Cancel` only for a failed start.
One gate owns each role. Invalid keys pass through without a reservation.
The constructor capacity is a warm size. New simultaneous peaks grow storage
geometrically. The gate retains the high-water capacity and expires keys at
their original deadlines. Other coordinators retain their fixed capacities.

`FeedbackContactGroups` maps distinct local contacts to an attack or pulse.
Use `Scale` with a consumer-authored step and ceiling for bounded camera and
haptic upgrades. Existing device and amplitude budgets still apply.

### Dense contacts and secondary effects (0.12.0)

Set a mixer's optional `Focus` to a new `FeedbackAudioFocus` per listener.
Call `Protect(now, horizontal)` after a local cue successfully starts. Use
the mixer's monotonic clock and a listener-relative horizontal direction in
[-1, 1]. The default rolling threshold is 16 distinct contacts in 200 ms.
Pressure persists for 450 ms after the last dense window. During pressure,
the first 100 ms of each protected cue have extra headroom followed by a
120 ms release. New impacts retain more low-frequency weight than attack
energy. Opposing contacts keep their full width while the focus biases
the midpoint. One-sided hits stay on their actual side.

Opting in also prevents a stale flush from starting late accents or a
different clip on a shared lane from replacing authored layers. Do not
share a focus between mixers. Reset the mixer on session changes. Leave
`Focus` null for the original cadence and gains.

For optional secondary sounds use `SecondaryGain(now)` at onset. Use a
`FeedbackRepeatWindow<TKey>` for repeated cosmetic outputs. Query
`Contains` before spawning, then `Record` only a successful start. Use a
value key containing the effect and its location or object lifetime. Keys
expire independently on fixed deadlines. Rewind clears history and
capacity pressure forgets the oldest key. Never gate gameplay with it.

### Shared sounds and dense number streams (0.13.0)

`FeedbackSecondaryChannel` admits one transient per explicit sound identity.
Use the same nonzero ID at each opted-in call site and a single listener clock.
Pass the original pitch, the effective user gain and the intended pan to
`TryBegin`. Start only on `Decision.Start` and cancel the returned onset when
the sink fails. Merged events do not postpone the next onset. Keep ordinary
audio and distinct protected actions outside this channel. The adapter owns
the choice of eligible sounds and the shared focus lifetime.

Call `FeedbackNumberDensity.Observe` with the active display count. The separate
entry and exit thresholds avoid switching on every new or expired number.
`Resolve` can promote a mergeable adaptive stream to short accumulation.
Route its returned context and durations through the existing number merger.
Important, anonymous, individual and action displays are unchanged. The
consumer still supplies the target lifetime and the style, including whether
a hit is critical. Reset density at view or session teardown.

### Signal and model adapters

Implement the small `IFeedbackSignal` interface and equality using exact owned
output identity. `IsPlaying` must reject missing, completed, cancelled or pooled
outputs; `Cancel()` must check that ownership before touching the output. Attempt
actual output, then call `Commit`; a failed sink must not spend the identity.
For upgrades, retain the prior signal's phase/envelope and replace its contribution,
rather than replaying the full amplitude additively.

For a local model, call `FeedbackPeakCoordinator.TryBegin` with a unique nonzero
hit ID, then resolve that hit with its own final multiplier. Render `Strength(group)`;
call `FinalizeUnresolved` before rendering and `End` on natural completion. A
failed newly created output uses `CancelGroup`, not `End`. Reset on target disable
or a new lifecycle. Tokens from old lifetimes cannot retune or cancel fresh groups.

The policies intentionally accept external clocks and do not depend on a specific
Cinemachine, tween, audio or haptics package. This keeps the same coordination code
usable with different Unity versions and output backends. A concrete consumer
only binds its identities, clock, resources, playback and lifecycle hooks.

## Storage, timing and failure contracts

- The low-level ledger uses preallocated indexed lookup, a bounded expiry heap
  and reusable slots. Duplicate lookups are expected O(1); expiry/retention changes
  cost O(log capacity). No valid ledger operation allocates per request. Indexed
  storage uses more constructor memory than the old linear array; small-capacity
  high-churn traffic can be slower. Measure the relevant workload.
- Reservation variant storage is created on first use and retained for reuse
  across expiry/reset; pending slots are reused. First use of a new target or
  variant may allocate. Warming, retained capacity and per-request GC are separate.
- Retention is a bounded deduplication deadline, not effect duration. Equal/weaker
  copies do not renew it. After expiry a key may play again; producers must not
  reuse permanent IDs indefinitely and expect permanent deduplication.
- Ledger `Evaluate` is a single-use synchronous proposal. Attempt output and
  `Commit` without reentry or clock advance. Reservation APIs support the documented
  nested-output path; complete the exact reservation after the output attempt.
- Full ledger capacity rejects new keys rather than evicting a live identity.
  Reservation capacity fallback, important-request budget exemptions and output
  limits are explicit per-channel rules, not a universal strength score.
- Invalid input and backwards clocks follow each API's contract. `Reset` begins
  a new lifecycle and invalidates old proposals/handles. Actual playback, foreign
  pause tokens and device safety remain with their original owners.

## Verification

Package NUnit tests use synthetic data for single/multiple contacts, anchored
deadlines, output upgrades, nested peak resolution, expiry/cancellation, retained
storage and warmed allocation contracts. The same contracts can run against the
pure-System runtime outside Unity; Unity consumers also need their focused adapter
checks and comparable recordings. Microbenchmarks do not establish Player FPS,
GPU cost or physical haptic feel.

The consolidated baseline retains the POB-consumed adaptive feedback, channel coordination, visual-effect leases/budgets and coalescing APIs from `7ba1d752`. Their original `ZeroEngine.GameFeel` contracts and regression tests are preserved.

## Damage number intent and adaptive streams

For new renderers, decide before creating a number:

```csharp
var request = numbers.Prepare(target, style, context, value, now, windowSeconds, unscaled);
if (request.Merge.Merged)
    sink.SetTotal(request.Merge.Display, request.Merge.Total);
else
{
    var display = sink.TrySpawn(value);
    if (display != null) numbers.Commit(request, display, display.Activation);
}
```

`sink` is the consumer's formatting/pool/rendering adapter. A merged request creates
no emitter or text mesh. Failed output needs no commit; stale, repeated or reentrant
commits cannot replace newer output. Default/untracked requests still require an
individual output. `EndsAt` is the tracked first-request deadline, so a consumer may
throttle intermediate refreshes while flushing the final total by that deadline.
Existing `Add` overloads retain their post-spawn compatibility behavior.

`FeedbackNumberMode.Accumulate` is explicit short-window accumulation for a
producer-declared group. It needs no cadence inference: the consumer chooses which
events belong to that group, ends it on release, and starts a fresh ID on restart.
It shares the existing source/owner/target/style and lifetime protections, preserves
important output, and never extends a window after its first event. The package
does not identify weapons, author gameplay events, own pools or delay damage.

Pass a captured FeedbackNumberContext to FeedbackNumberMerger.Add. Individual
and Important requests always retain their own output. Action requests aggregate
only within the same owner, source, action/beat, target lifetime and style. Use a
new group ID for each authored beat or shotgun volley. AdaptiveStream requests
share a captured firing/buff session: sparse hits stay individual, dense hits
accumulate with separate entry/exit thresholds. A projectile inherits its source
session at launch; do not use each projectile as a new stream or query the current
weapon at impact. New sessions never absorb old in-flight projectiles.

The first hit is immediate. Windows anchor to that hit, retain their duration
when density changes, and are capped by FeedbackNumberPolicy.MaximumWindow.
Style remains consumer-owned (for example damage type and critical state).
HitCount and Total cover exactly the merged contributions; important individual
hits do not also enter an ordinary accumulator. Unknown intent falls back to
individual output. Existing callers without context retain the legacy API.

Per-target storage is bounded and recycles expired or invalid display groups.
Full live capacity falls back to individual output instead of stealing a group
or dropping damage. Clocks, pooled target/display lifetimes, formatting, rendering
and per-hit gameplay callbacks remain consumer-owned. Rendering random draws must
not silently change the gameplay random sequence during consumer optimization.

Set BeatId for a semantic shot or tick. Fragments of that beat can share its
number while stream cadence samples only distinct beats, so a slow shotgun is
not mistaken for a rapid-fire weapon. A successful continuous pulse supplies a
new beat; group/session ownership remains unchanged.

## Multi-layer camera shake (0.15.0)

`CameraShakeMixer` (`ZeroEngine.GameFeel`, pure System) provides an allocation-free,
engine-agnostic multi-layer camera-shake synthesizer with fixed layer pools
(`Impact`, `Action`, `Presentation`), smooth `DominanceWeight` + `SoftCompress`
mixing, same-group `FeedbackKey` deduplication and `Fallback` → `Normal`
in-place promotion, directional primary-kick onset with anti-cancellation,
deterministic seeded micro-tremor, hit-stop pacing, and pause freeze/resume
ramping.

- **Viewport-normalized amplitudes**: `CameraShakeSpec.Amplitude` is expressed
  as a fraction of camera viewport height so the same spec scales consistently
  across perspective FOV/distance and orthographic camera sizes.
- **No cross-layer starvation**: `Action` (`Replace` / `Additive`) never steals
  `Impact` slots or blocks same-frame hits regardless of submission order;
  multi-target hits sharing a `FeedbackKey` avoid amplitude explosion while
  adding bounded micro-tremor richness.
- **Multiplayer cues**: `CameraShakeCue` (`Version = 1`) carries transport-friendly
  `Action` (`Play` / `Stop` / `Upgrade`), `ResourceKey`, `EventId`, `Seed`,
  `Layer`, `Role` (authoritative `Normal` / `Fallback` / `Owned`),
  `IntensityScale`, world position (`CameraShakeCueFlags.Positional` separates
  world origin from global shakes), world direction (projected by consumer onto
  camera plane), `FeedbackKey`, and `CameraShakeCueFlags` with zero networking
  or Unity types. Clients feed the deterministic `Seed` and local accessibility
  multiplier into their own `CameraShakeMixer`.

## Floating text pipeline and layout (0.16.0)

`FloatingTextPipeline<TTarget, TStyle, TLifetime, TSpec>` (pure System) turns number
and text requests into readable on-screen displays without owning any rendering:

```csharp
var pipeline = new FloatingTextPipeline<object, MyStyle, long, MySpec>(sink, settings,
    target => CaptureLifetime(target), (target, life) => IsCurrent(target, life));
var handle = pipeline.SubmitNumber(target, style, context, value, now, window, refresh,
    unscaled, spec, new FloatingTextLayoutKey(groupId, priority));
pipeline.SubmitText(textSpec, new FloatingTextLayoutKey(groupId), now);
pipeline.Tick(now, unscaledNow, FloatingTextScreen.FromViewport(width, height, 24f));
```

- **Merging** reuses `FeedbackNumberMerger`: one commit per successful display;
  merged requests update the existing display (`TryUpdateNumber`) with no new
  geometry. `refresh` throttles intermediate totals, and the final total is always
  flushed by the merge deadline. Expired or retired displays stop accepting totals,
  so later hits start a new display instead of updating a fading one.
- **Sink contract** (`IFloatingTextSink<TSpec>`): `TryCreate` (receiving a fixed
  per-group `FloatingTextSpawnHint` with ordinal and alternating/directional `SideSign`),
  `TryUpdateNumber`, `TrySample` (`Pending` / `Ready` / `Expired`, exact rotated
  screen-pixel bounds plus optional target head `FloorY`), `ApplyPlacement`,
  `Retire` and idempotent `Release`. Handles carry a reuse generation; stale handles
  never address a newer display. Pending displays are skipped by layout until ready.
- **Layout** (`FloatingTextLayout`, deterministic, allocation-free after warm-up):
  supports `Scatter` (free 2D parabolic/burst trajectories with per-item screen
  clamping and overflow retirement, no vertical stacking), `Fountain` (2D staggered
  spray with same-side outward nudge), and `VerticalStack` (strict column) modes.
  In `Fountain` / `VerticalStack`, a fixed-order monotone fixed-point solver keeps
  high-priority criticals at the focal spot with zero intra-group overlap,
  compressible spacing (`SpacingPixels` → `MinSpacingPixels`), and
  `TargetHeadPaddingPixels` head-floor clearance. Pixel values use a 1080p reference.
- Text requests share the same groups and layout but never merge or count as
  numbers. Density policies (for example `FeedbackNumberDensity`) stay with the
  caller, which resolves the context before `SubmitNumber`.

`com.zerogamestudio.zeroengine.floatingtext` provides the Unity renderer, style
assets and editor preview built on this contract.

## Unity impact playback

Reference `ZeroEngine.GameFeel.Unity` to play the same response through Unity renderers and cameras. `ImpactEnvelopes` exposes normalized direction, color, screen-shake, peak-hold solid flash (`SolidFlashWeight`), smooth `tanh` soft-saturation (`SoftCompress` / `SoftCompressVector`) and active-envelope dominance (`DominanceWeight`) curves from `ZeroEngine.GameFeel`; these accept the caller's measured impact progress and do not fix the game's clock, damage rules or palette.

Use `FeedbackFlashFatigue<TKey>` for bounded, per-target anti-strobe attenuation on sustained high-frequency impacts: the first hit and first strict priority upgrade keep full `1.0` gain, repeated hits within the recovery window (including bursts spaced slightly beyond individual flash duration or alternating lower/higher priorities) attenuate smoothly toward `MinGain`, and `Clear(key)` resets pooled targets.

Use `SolidHitFlashChannel` (`ZeroEngine.GameFeel.Unity`) to drive dedicated solid-silhouette flash color/amount `MaterialPropertyBlock` properties across synchronized renderers with peak-hold + cubic decay, priority replacement, honest material property checks, bounded hit-stop hold, pause freezing, optional external overlap attenuation (`IsOverlapActive`), and built-in `FeedbackFlashFatigue<Renderer>`.

Use `ImpactTransformOffset` for temporary motion of an actor's visual child. Evaluate `DirectionalRecoil`, scale the observed impact direction, and release the offset when the visual binding ends. It leaves the pose of a rebound or reparented view with its new owner. `RendererFlashPulse` takes the color property IDs a material supports. Call `Begin`, include the active renderers, track the returned generation through `Sample` and release with `Clear`. The pulse restores the prior colors of its channels and leaves unrelated properties in the current property block.

Add `CameraShakeHost` to an output `Camera` to drive `CameraShakeMixer` through render-context pose borrowing (`RenderPipelineManager.beginContextRendering` / `endContextRendering` on SRP/URP, or `Camera.onPreCull` / `onPostRender` on Built-in RP). It requires no Cinemachine dependency, preserves `CleanPosition` / `CleanRotation` for gameplay queries, supports optional `ReferenceDistanceProvider`, `WorldOffsetClampProvider` (for room/confiner edge clamping), `IsPausedProvider`, and `IsHitStopActiveProvider`, caches baked `AnimationCurve` decay LUTs via `BakeDecayCurve`, and handles nested render passes safely. `CameraImpactShake` is deprecated (`[Obsolete]`) and forwards its legacy API to `CameraShakeHost`.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.haptics -->

# ZeroEngine Haptics

`ZeroEngine.Haptics` turns unbounded gameplay intent into conservative dual-motor pulses. It contains no device, Input System, mobile SDK, or project-specific dependency.

## Safety baseline

- Low-frequency motor: `0..0.40`
- High-frequency motor: `0..0.36`
- Pulse duration: `0..0.18` seconds
- Minimum playable perceived strength: `0.03`
- Arbitration: 60 ms cooldown, overlap protection, stronger-pulse replacement, and a rolling energy budget

The response is monotonic and soft-saturating. Non-finite requests and timestamps are rejected before they can enter arbitration state.

## Usage

```csharp
using ZeroEngine.Haptics;

var request = new HapticRequest(
    intensity: authoredImpact,
    sharpness: authoredFrequency,
    sourceDuration: authoredDuration,
    gain: playerStrength * projectHapticScale);

if (HapticResponseResolver.TryResolve(request, out var resolved)
    && arbiter.TryAccept(resolved, unscaledMonotonicTime, out var pulse))
{
    device.SetMotors(pulse.LowFrequencyMotor, pulse.HighFrequencyMotor);
    ScheduleStop(pulse.Duration);
}
```

Call `HapticArbiter.Reset()` whenever the owning gameplay lifecycle restarts or haptics are disabled. Device output and stop scheduling belong to the consuming project.

## Unity Input System output

When Input System 1.7 or newer is present, reference `ZeroEngine.Haptics.Unity`. Add `GamepadImpactFeedback` to the object that owns the feedback lifetime, then call `Play(gamepad, request)` at the confirmed input or impact event. The component resolves and bounds the pulse, plays the two motors, and stops its device when paused, unfocused or disabled. Use `Stop()` when the owning session or input route ends. Advanced consumers with their own scheduler can drive `GamepadHapticOutput` with monotonic timestamps, including its bounded stop retries.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.floatingtext -->

# ZeroEngine Floating Text

Batched, layout-aware floating text and damage numbers for Unity. Displays are
authored as style assets with composable motion modules, built once per content
change by a shared TextMeshPro generator, animated in one pass and drawn through
`DynamicMeshBatch` (one MeshRenderer per material and sorting state). There is no
GameObject, TMP component or Mesh per display.

Merging, cadence, lifetimes and screen layout come from
`ZeroEngine.GameFeel`'s `FloatingTextPipeline` (pure System), so a different
renderer can replace this one without rewriting those rules.

## Installation

Pin the tested version together with its siblings:

```json
"com.zerogamestudio.zeroengine.floatingtext": "0.1.0",
"com.zerogamestudio.zeroengine.gamefeel": "0.16.0",
"com.zerogamestudio.zeroengine.render": "0.16.0"
```

Reference `ZeroEngine.FloatingText` (and `ZeroEngine.GameFeel` for contexts and
layout keys) from the consumer assembly. Requires `com.unity.ugui` 2.x (TextMeshPro).

## Usage

```csharp
var system = FloatingTextSystem.GetOrCreate();
system.ScaledClock = () => gameClock.Now;          // optional: follow gameplay pause
system.CaptureLifetime = target => Lifetime(target); // optional: pooled targets
system.IsLifetimeCurrent = (target, life) => Lifetime(target) == life;

var request = FloatingTextRequest.Number(damageStyle, anchorWorldPosition);
request.HasColor = true; request.Color = typeColor;
system.ShowNumber(target, new FloatingTextMergeStyle(typeId, critical ? 1 : 0), context,
    damage, window: .15f, refresh: 0f, request, new FloatingTextLayoutKey(targetId));

system.ShowText(FloatingTextRequest.ForText(popupStyle, position, "+15"), new FloatingTextLayoutKey(targetId));
```

- `FeedbackNumberContext` decides merging (Individual, Action, AdaptiveStream,
  Accumulate). `refresh` > 0 throttles visible total updates and enables the pulse;
  `MinPostMergeReadableSeconds` guarantees the final merged total stays readable.
- `FloatingTextLayoutKey.Group` groups displays of one target; `Priority` and
  `Protected` keep crits/important numbers at the focal spot and protect them from
  early retirement; optional `Direction` overrides the per-group alternating spray side.
- `FloatingTextRequest` can override colour, a four-corner gradient, scale, font
  (for example the active language font) and the deterministic variation seed.
- The system clears displays on scene unload (configurable) and accepts an
  authorable `FloatingTextProfile` asset (`ZeroEngine ▸ Floating Text ▸ Profile`)
  owning `Layout` (`Scatter` / `Fountain` / `VerticalStack`, `ScatterAssist`,
  `MaxPerGroup`, `CrowdStart`/`CrowdFull`, `FocusHoldSeconds`/`FocusHoldCrowdSeconds`,
  spacing, head-floor protection, clamping), `Crowd` hero-crown / compact-background
  scaling, `SafeMarginPixels`, default merge window, high-density coalescing
  thresholds (`HighDensityThreshold` defaults to `56`, `0` disables coalescing)
  and batch pool capacities, with live PlayMode hot-sync on Inspector edits.
- `FloatingTextRenderer.Draw` sorts live displays back-to-front (allocation-free)
  by priority, leaving state and creation recency so criticals and newest hits
  always read cleanly in front of aging displays.

## Style assets and modules

Create **ZeroEngine ▸ Floating Text ▸ Style**. A style holds font, material,
sprite asset, size, colour/gradient, scale, lifetime, clock, number format
(including 0-GC `K/M/B/T` shortening), optional orthographic/perspective camera
scaling, sorting and placement smoothing (defaults to `0` for strict zero-overlap),
plus a module list. One-click presets (`ActionFountain`, `CriticalImpact`,
`ParabolicArcade`, `CleanStack`, `GentleHeal`, `WorldPopup`) are available at the
top of the Inspector without overwriting Font/SpriteAsset/Sorting. Modules combine
order-independently (scale and alpha multiply, offsets and rotation add):

| Module | Effect |
| --- | --- |
| Fade In | Scale from a start value or overshoot `ScaleCurve`, with independent `AlphaDuration` |
| Impact | Anisotropic X/Y squash-and-stretch pop & merge pulse with crowd overshoot damping |
| Impact Tint | Zero-GC white hit-flash on text submesh (preserves `<sprite>` icons) |
| Depth | Read plateau followed by smooth late-life scale & alpha recession (hero stays crisp) |
| Fade Out | Normal leave after `Lifetime`: scale/alpha curves or DNP-compatible shake & stretch |
| Rise | Continuous or discrete-step rise; `UseAlternatingSide` fans along a fixed fountain arc |
| Velocity | Closed-form parabolic velocity with 8-lane fan dispersion, drag, gravity and automatic screen-edge inward deflection |
| Rotation | Birth impact tilt with quadratic snap-back to 0° and optional continuous spin |
| Shake | Continuous jitter or decaying impact shudder (`DecayDuration > 0` for crit slam) |
| Scale Over Time | Curve over lifetime + leave |
| Scale By Number | Scales by displayed total value (bounded by `MaxScale`, reserved in layout) |
| Color By Number | Maps numeric value onto a gradient at build time (explicit request colour wins) |
| Pulse | Short scale pulse when a merged total increases |
| Retire | Early exit when layout makes room (scale/alpha curves) |
| Affix | Rich-text prefix/suffix, for example `<sprite index=0 tint=0>` |

Custom modules derive from `FloatingTextModule` and appear in the Inspector's
**Add module** menu. Modules hold configuration only; per-display state stays in
the renderer's arrays.

The Inspector has a live preview using the same pipeline, layout and renderer:
play, pause, replay, scrub, layout mode toggle (`Fountain` / `VerticalStack`), and
scenarios for a number, a critical hit, a 20-hit rapid fountain stream, an
accumulating total, CJK text, six mixed seven-digit numbers and the right screen
edge. Preview resources are released when the Inspector closes; nothing is added
to the scene.

## Contracts

- Steady-state animation, layout and drawing allocate nothing; geometry rebuilds
  only when content, font or style changes. Capacity grows up to the configured
  maximum, after which new requests are rejected rather than stealing displays.
- Randomness uses a per-display hash seed and never reads or changes
  `UnityEngine.Random`.
- Different fonts or sprite materials draw in separate batches.
- `IFloatingTextDrawTarget` lets previews or tests capture geometry without
  touching `DynamicMeshBatch`.

## Verification

EditMode tests cover geometry building, number formatting, rebuild-on-change,
lifetime/leave/retire timing, stale handles, screen-pixel placement and
allocation-free drawing. Pipeline and layout contracts are tested in
`ZeroEngine.GameFeel`. Frame-time, GPU and readability acceptance belong to the
consumer's recorded scenarios.
