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

Focused verification: `ZeroEngine.Render.Tests.Editor.DynamicBatchingTests`.

## Shared one-shot particle burst pooling in 0.14.0–0.14.5

- `SharedParticleBurstPool`: consolidates eligible one-shot world-space `ParticleSystem` prefabs into shared emitter instances via `ParticleSystem.Emit(EmitParams, int)`, preserving world-space position/rotation/scale, color, start size, burst schedules, and `SubSystemRegistration` cleanup without per-shot GameObject pool churn or extra draw calls.
- 0.14.2 adds fixed-rotation host bucketing (Identity / Z180 / Y180) for `Local`-space renderers and linear local velocity/force modules, `playbackSpeed` bucketed `TryEmit` overload, non-emitting container root skipping, `SharedParticleBurstPool.EmissionCountScale` (multi-particle scaling floor 1), and `BodyVisual` quantized relative-UV silhouette caching with configurable `BodyVisual.DefaultSilhouetteResolution`.
- 0.14.3–0.14.5 extends `SharedParticleBurstPool` eligibility to `PerParticle` trails (`sizeAffectsWidth` + `dieWithParticles`, forcing `trails.worldSpace = true` and scaling `minVertexDistance` by effective local-to-world scale while rejecting `Ribbon`, unscaled local width, and outliving trails) and `High`-quality `World` collisions without collision messages; compensates `LimitVelocityOverLifetime` and `NoiseModule` (`Constant`/`TwoConstants`/`Curve`/`TwoCurves` + frequency) respecting `ScalingMode` (`Local`/`Hierarchy`/`Shape`) and rejecting zero/non-uniform scale on `Local`→`World` conversion, keeps emission-disabled hosts looping (honoring `host.Paused`) so `ps.time` never stalls after `main.duration`, and ignores disabled `ParticleSystemRenderer` alignment.

Focused verification: `ZeroEngine.Render.Tests.Editor.SharedParticleBurstPoolTests`, `ZeroEngine.Render.Tests.Editor.BodyVisualSilhouetteCacheTests`, `ZeroEngine.Render.Tests.Runtime.SharedParticleBurstPoolPlayModeTests`.

## Portable Sprite & Mesh Entry Presentation in 0.15.0

`ZeroEngine.Render.Entry` provides pipeline-agnostic, zero-gameplay-dependency entry presentation primitives for sprites, Spine meshes, and skinned meshes:

- `EntryPresentationShaderIds`: canonical shader property IDs and material-driven contract readers (`ReadEntryMode`, `UsesFastBodyReveal`, `ReadBodyRevealAt`, `ReadSettleAt`, `ReadDuration`). No hardcoded reveal timings or project palette names.
- `SpriteEntryFragments`: builds and caches clipped sprite fragment meshes for `Simple` `SpriteRenderer`s with optional pooled retention via `ISpriteEntryFragmentHost` and `VisualPalette` property-block binding. In fast-reveal mode (`_EntryMode > 0`), skips per-frame CPU `OverrideGeometry` uploads and native sprite cloning, revealing the authored lit/fogged sprite directly at `_BodyRevealAt` with foreground sorting (`sortingOrder + 1`) and `SetDepthOffset(float)`.
- `MeshPoseProjection`: captures `MeshRenderer`/`SkinnedMeshRenderer` poses onto an orthographic `SpriteRenderer` projection with optional GPU `CopyTexture` fast path, isolated `_ProjectionParams`/`unity_OrthoParams` and global `FOG_LINEAR`/`FOG_EXP`/`FOG_EXP2` state restoration, `WorldBounds`, and `ComputeForegroundDepthOffset`.
- `MeshEntryReconstruction`: reveals live mesh/skinned-mesh bodies using their original materials. Fast-reveal mode (`prepareCellCut: false`) skips triangle cell-cutting and per-frame CPU vertex uploads completely, revealing the authored mesh directly at `revealAt` while keeping lazy cell-cut fallback for legacy scan or front-driven animations (`ApplyCellFront`, `ApplyCoverage`).
- `VisualPalette.Apply(MaterialPropertyBlock)`: binds `_VisualPaletteMode` and `_VisualPaletteInk` directly onto renderer property blocks without mutating shared materials.

Focused verification: `ZeroEngine.Render.Tests.Editor.EntryPresentationTests`.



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
