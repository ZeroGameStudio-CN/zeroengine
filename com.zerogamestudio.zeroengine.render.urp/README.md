# ZeroEngine Render URP

Consolidated URP rendering suite: Render URP (`ZeroEngine.Render.Urp`) and World Shift (`ZeroEngine.WorldShift` / `ZeroEngine.WorldShift.URP`).

## 2.0.0 · Pure-GPU Entry shader slimming & full SRP-Batcher URP Palette shaders (Unity 6000.7 / URP 17.7)

- Requires `com.zerogamestudio.zeroengine.render` `2.0.0`, Unity `6000.7`, and URP `17.7.0`.
- Upgrades all 6 packaged `Hidden/ZeroEngine/Palette/{Sprite,SpriteLit,SpriteUnlit,ParticlesUnlit,ParticlesLit,Lit}` shaders (with pinned URP 17.7 `Palette*Input.hlsl` CBUFFER includes) to full SRP Batcher compatibility across all passes and adds `hasSpritePerDraw` non-SpriteRenderer fallback on `Palette/Sprite` while preserving implicit `SRPDefaultUnlit` compatibility for URP 2D/Forward/Deferred renderers.
- Slims `Hidden/ZeroEngine/SpriteEntryGather` (`ZeroEngineSpriteEntryGather.shader`) to pure-GPU procedural 232-quad shards with zero texture fetches and all 18 properties in `UnityPerMaterial`.

## 1.5.4 · Align cohort pin with ZeroEngine Render 1.5.4

- Requires `com.zerogamestudio.zeroengine.render` `1.5.4` (`BloodFormation` LRU mesh cache, merged drop rendering, fast `ContactField`/`GetNearestLookup`, analytical velocities, and 2-pass `BodyVisualSampler`).

## 1.5.3 · Align cohort pin & pixel-exact parity regression tests with ZeroEngine Render 1.5.3

- Requires `com.zerogamestudio.zeroengine.render` `1.5.3` (scoped geometry shortlists, 2D ground cache, lazy floor columns, dirty-rect trimming, and zero-LOH burst emitter pooling).
- Adds `BloodFluidTracksTests` regression coverage for nested/invalidated `QueryScope` parity and 24,576-pixel byte-for-byte floor impact equivalence.

## 1.5.2 · Align cohort pin with ZeroEngine Render 1.5.2

- Requires `com.zerogamestudio.zeroengine.render` `1.5.2` (lower-step `BloodGeometryProbe` caching & zero-allocation hot-path fix).

## 1.5.1 · Tight-fit `_InkUvRect` GPU projection & SRP-Batcher early-clip SurfaceBlood

- Requires `com.zerogamestudio.zeroengine.render` `1.5.1`.
- `Hidden/ZeroEngine/Blood/Pixel16` adds `_InkUvRect` UV sub-rect projection so tight-fit floor and wall volume cubes eliminate empty fragment overdraw with pixel-exact parity.
- `Hidden/ZeroEngine/Blood/Surface` moves per-material uniforms into `CBUFFER_START(UnityPerMaterial)` (SRP Batcher compatible) and hoists alpha cutoff clipping ahead of its 4 neighbor `_MainTex` texture fetches and feature hashes; `Hidden/ZeroEngine/Blood/Decal` drops unused fog/branch overhead.

## 1.5.0 · Depth-projected 3D blood/oil surface conformance & side-edge drips

- Requires `com.zerogamestudio.zeroengine.render` `1.5.0`.
- `Hidden/ZeroEngine/Blood/Pixel16` adds `kind == 6` URP scene-depth projection (`FragDepthProjected`, supporting both orthographic and perspective cameras without RT Y-flip issues) so floor, lower-step, and wall splatters conform to real 3D rubble/mesh geometry with deterministic vertical step-edge dripping (`_ProjParams`) and calibrated oil/blood pigment shading.
- Focused verification: `ZeroEngine.Render.Tests.BloodFluidTracksTests`.

## 1.4.0 · Global additive Volume preset host

- **`GlobalVolumePresetHost` (`ZeroEngine.Render.Urp`)**: self-managed persistent additive global URP `Volume` host for player-selectable visual style / color-grading presets. Uses `Volume.sharedProfile` and `HideFlags.DontSave` so serialized assets are never mutated, defers `GameObject` creation while inactive, self-heals on external host destruction, and disposes cleanly across Domain Reloads.
- Focused verification: `ZeroEngine.Render.Tests.GlobalVolumePresetHostTests`.

## 1.3.0 · Environment scene blending & cutaway renderer pipeline

- **URP environment transition blenders (`ZeroEngine.Render.Urp`)**:
  - `UrpVolumeTransitionBlender`: dual global `Volume` zero-weight-gap cross-fading, strict `VolumeProfile` ordered component/parameter override schema validation, ping-pong runtime `VolumeProfile` consolidation on mid-flight retargets, non-destructive `ColorAdjustments.postExposure` adaptation overlays, `DepthOfField` mode validation, and full `Snapshot` capture/restore + `Dispose` cleanup.
  - `ProceduralSkyboxValues` & `UrpSkyboxTransitionBlender`: non-destructive `Skybox/Procedural` parameter/keyword interpolation and offscreen 4-slot cubemap `RenderTexture` cross-fading via URP `SingleCameraRequest` on a separate Forward renderer index.
  - `UrpEnvironmentSceneBlender` (`EnvironmentSceneTargets`, `EnvironmentBlendParameters`, `EnvironmentBlendStyle`, `EnvironmentInheritedChannels`, `UrpEnvironmentSceneBindings`): unified project-agnostic skybox, backdrop, ambient, sun light, fog, and dual-Volume transition controller with full rollback and zero `WindZone` dependency.
- **URP cutaway renderer pipeline (`ZeroEngine.Render.Urp.Cutaway`)**:
  - `CutawayMaterialFactory`: clones URP Lit and optional pixel-lit channels/keywords onto runtime `CutawayShaderContract` fade materials.
  - `CutawayRendererPipeline`: validates visible/shadow-proxy material pairs (resolving `SurfaceWeatherMaterialSources`), caches deduplicated fade materials, animates dual `CutawayTransitionKernel` channels with forced terminal-frame opaque handoff, manages stencil read-mask toggling, and restores exact authored renderer/property-block/rendering-layer state on `Dispose`.
  - `CutawayRenderRegistry`: tracks active transition / depth-preserving cutaway states and emits `CutawayDepthPreservingDrawCommand` lists without scene scans.
- Focused verification: `ZeroEngine.Render.Tests.UrpEnvironmentSceneBlenderTests`, `ZeroEngine.Render.Tests.CutawayRendererPipelineTests`.

## 1.2.1 · Zero-allocation automatic surface weather hot path

- Requires `com.zerogamestudio.zeroengine.render` `1.3.0`.
- `SurfaceWeatherSceneProfileSO.CanOcclude` caches per-shader URP Lit classification and property IDs while preserving live `renderQueue` checks, eliminating per-frame `material.shader.name` string allocations.
- `SurfaceWeatherExposureCapture` reuses its `CommandBuffer`, per-map async readback delegates, shader property IDs, and allocation-free `SurfaceWeatherExposureFrame.Sample`; `SurfaceWeatherSceneRegistry.Entries` exposes the concrete `Dictionary.ValueCollection` struct enumerator.

---

<!-- Consolidated module: Render URP -->

# ZeroEngine Render URP

Pixel-art rim lighting for Unity 6.7 (URP 17.7).
Version 0.13.3 requires `com.zerogamestudio.zeroengine.render` 0.16.1 and `com.unity.modules.animation` 1.0.0,
and adds `SurfaceInfluenceMap` (2D XZ contact-AO / coverage removal-addition / HDR bounce-light
baker supporting both room anchors and dynamic placed decoration emitters) and
`SceneLookOverrideLease` (zero-residue reversible key-light, ambient, URP Volume,
and `SpriteRimLightingProfile` runtime override lease).
Gameplay classes, actor discovery, configuration and project assets stay in
the consumer. The underlying Render package remains independent of URP.

## Blood shader depth fade & unified stain response (0.13.2)

- `ZeroEngine/Blood/SurfaceBlood` unifies art-direction stain response on the proven Baseline silhouette shading so dark/lit characters avoid over-saturated neon red highlights across Linear and Gamma pipelines.
- `ZeroEngine/Blood/BloodDecal` consumes `_WallDepthParams.w` (`fadeEnd`, matching `BloodVisualContext.WallDepthFadeEnd`) for configurable 3D depth attenuation on far-Z wall splatters.

## Unified 16-PPU multi-fluid shaders (1.1.0)

- Requires `com.zerogamestudio.zeroengine.render` `1.1.0`.
- `ZeroEngine/Blood/BloodDecal` and `ZeroEngine/Blood/PixelBlood16` support multi-fluid tint/gloss/ink-immunity properties driven by `BloodFluidProfile`, `BloodFluidImpacts`, and `BloodFluidTracks` (covering flesh blood and mechanical oil without duplicate consumer shaders).

Focused verification: `ZeroEngine.Render.Tests.BloodFluidTracksTests`, `ZeroEngine.Render.Tests.BloodPresentationSuiteTests`.

## Idle Room & Wallpaper Presentation Pipeline (0.13.1)

Zero-C#-per-room URP presentation pipeline under `ZeroEngine.Render.Urp`:

- `UrpIdlePipelinePreset`: single-asset `ScriptableObject` preset for FPS targets, static backdrop cache, compact HDR Bloom, Low-quality post budget, runtime static batching, auxiliary camera pacing, and gated feature name tokens.
- `UrpIdleRoomPipeline`: camera/light/particle/animator/simulation lifecycle, demand-driven `_CameraDepthTexture`/`_CameraOpaqueTexture` gating, `UrpFeatureGateRule` registration, `HasRenderersOnLayers`, `CollectGlobalVolumes`, and `CaptureRenderTargetBudgetInputs`.
- `UrpIdleRoomHint`: optional per-room prefab override component (FPS override, static backdrop opt-out, extra feature tokens).
- `UrpLowQualityPostBudgetScope`: reversible Low-quality `DepthOfField=Off` + `Bloom=Quarter` Volume scope.
- `UrpCompactColorFormat`: selects `GraphicsFormat.B10G11R11_UFloatPack32` when supported for compact HDR Bloom intermediates.
- `FixedCameraStaticBackdropCache` & `StaticBackdropComposite.shader`: fixed-camera static backdrop reuse with live foreground preservation.
- `UrpIdleRenderOptimization`: reusable render-scale, auxiliary camera half-rate pacing, and runtime static batching helpers.

## Portable 2D Beam, Contact, Afterimage & Entry VFX Shaders

`VfxShaderResourcesLoader` loads six portable URP 2D shaders packaged under
`Runtime/Resources/ZeroEngine/VFX/`:

- `ZeroEngine/VFX/EnergyBeam2D` (`LoadEnergyBeam`) — premultiplied HDR energy beam with caller-clocked `_FlowTime`, surface-clipped endpoint thermal flare (`_StartHit`/`_EndHit`), ignition, and pinch extinguish (`_Extinguish`).
- `ZeroEngine/VFX/BeamContactFlare2D` (`LoadBeamContactFlare`) — multi-mode 2D beam contact flare (`0=SurfaceBurn`, `1=EntitySlice`, `2=CrossNode` interference diamond glint).
- `ZeroEngine/VFX/CrossCoreFlare2D` (`LoadCrossCoreFlare`) — collapsing lock-on charge ring (`_ChargeMode=1`) and compact active origin star glint (`_ChargeMode=0`).
- `ZeroEngine/VFX/PixelSpark2D` (`LoadPixelSpark`) — crisp premultiplied pixel-art square ember and stretched streak particle shader.
- `ZeroEngine/VFX/SpriteAfterimage2D` (`LoadSpriteAfterimage`) — silhouette-tinted sprite afterimage shader.
- `ZeroEngine/VFX/SpriteEntryGather` (`LoadSpriteEntryGather`, named pass `ENTRYGATHER`) — procedural zero-texture-sample URP 2D blood-condensation shader paired with `EntryGridBodyDriver` and `EntryGridShardView` (`_GridCondense` tiers `0=Off`, `1=Balanced`, `2=BloodSurge`; `_GridBoss`; `_EntryGridTiming`; per-camera screen-space neighbor clamping; optional `VisualPalette.hlsl` remapping with exact `3/256` linear blue-channel cap).

Focused verification: `ZeroEngine.Render.Tests.SpriteEntryGatherShaderTests`.

## Blood presentation

`BloodVisualResourcesLoader.Load(authoredSpray)` supplies surface, spatial,
decal and lens shaders for a caller-owned `BloodVisualContext`. The spray
template is optional and stays owned by the caller. Keep the default
`Baseline` style for existing scenes. See Render's blood presentation section
for choosing another style, room reuse and disposal.

## Sprite palette compatibility

Requires Unity 6000.7 / URP 17.7.0 (`PaletteLitInput.hlsl`, `PaletteParticlesLitInput.hlsl`, and `PaletteParticlesUnlitInput.hlsl` pin URP 17.7 `UnityPerMaterial` CBUFFER layouts for full SRP Batcher compatibility). In URP 17.7, the sprite, lit, normals, and unlit vertex paths initialize the instance ID before skinning so each sprite uses its own flip and tint, and `Palette/Sprite` guards non-SpriteRenderer draws via `hasSpritePerDraw`. Existing materials keep their shader names, properties, and GUIDs.

## Status lens

Include `Packages/com.zerogamestudio.zeroengine.render.urp/Runtime/Shaders/StatusLens.hlsl`
after URP Core. `ZEStatusLensUV` takes normalized screen coordinates, aspect, clock,
weight and sway. Pass the texture and sampler via `TEXTURE2D_ARGS` to
`ZEStatusLensColor`, together with the source scale/bias, aspect, blur radius,
echo vector and dispersion. The radius is a fraction of viewport height. Pass
`true` as the final `softFocus` argument for a nine-tap blur with diagonal samples.
Omitting it keeps the five-tap cross. Both paths use the same two echo samples.
`ZEThinFilm` exposes coverage, reflection, shadow and glint
for a rounded film at local radius one. The consumer selects its own colors, render
stage, trigger, lifetime and art direction.

## Enable

1. Add `SpriteRimRendererFeature` to each URP Renderer used by the game cameras.
2. Add `SpriteRimLighting` to an actor and call `Configure(renderers, profile)`.
   A null profile uses the reference-style color-dodge response on a one-art-cell
   contour with a faint inward transition. `ReferenceEdgeResponse` is enabled in the shared default;
   existing custom profiles retain their previous response until explicitly enabled.
3. Create a dedicated light with `GameObject > Light > 角色边缘点光` or
   `角色边缘聚光`; the Editor-only authoring assembly adds the native light and
   `SpriteRimLightSource` together, with ordinary Undo support. For an existing
   native Point/Spot, add `SpriteRimLightSource` explicitly.
   Its component checkbox enables or disables rim participation. Unmarked lights
   continue to illuminate source materials without creating an actor rim.
   URP visibility, culling masks and the camera frustum select up to four marked
   local lights per actor. Directional lights and sky illumination remain excluded.
   The reference response includes the light multiplier in RGB and coverage;
   the previous stronger-core style retains its separate hue/coverage mapping.

For authored 2D fields, create `SpriteRimLight` components and pass their explicit
array to `Configure(renderers, lights, profile)`. Both inputs use the same enhanced
composite. The old preview tint and reference MRT implementations are removed.

The default uses the already shaded scene color. Source textures supply alpha
coverage. Same-side marked native lights form one bounded field. The strongest
visible 2D center response selects the shifted art-cell mask, and Color Dodge
resolves the field once. Bright and dark art retain different responses. RGB
is bounded together in the multi-light field. A single visible lateral lamp
uses the reference field's per-channel clipping and restores the authored
hue from the added luminance. The response blends into the combined field
as another lamp becomes visible.

For a left and right lamp pair, both lamps use the single-lamp response over
the shaded sprite. The key keeps its contour and inward reflection. The fill
adds a limited amount of its own color on uncovered contours and where the
key's local contribution is faint. The weaker lamp gets an additional lift on
the outer contour facing its side. The lift preserves established luminance on
pale art and follows the lamp's visibility. The key weights crossfade the
contours and coverage as the dominant lamp changes.

For rear and grouped opposing lights, the key keeps its directional contour
and inner wrap.
The opposite field can strengthen recessed details on the far side in the
key's hue. A thin strand can also carry the key hue on its opposite-facing
contour when both fields overlap behind it. This contribution fades with the
visible fields and the rear angle measured along the camera axis. The fill
uses its own hue on uncovered broad edges and fades as key coverage grows
during a handoff. The strand contribution is softer on pale art.
Dark diagonal joints check the neighboring art cells at the edge and inside
the silhouette to retain a continuous contour.
Key selection uses unclamped
influence, a 20% challenger margin and a 0.15-second handoff. A dominant group
can steer the key, and occluded lamps drop out per art cell.

The native field follows the camera ray to each source's XY plane. Native
range, spot cone, front/back direction and shadow visibility still control
the contribution. A rear source near the projected center retains a key
side and weaker horizontal fill. Sources below the actor can illuminate
downward-facing edges.

An angled rear key carries its own hue into recessed details and one art
cell inside the far silhouette. This shares the inner-wrap strength and
the visible key field. The outer edge remains available for opposing fill.

The outer edge uses a definite alpha boundary. The shared default uses a
strength of 0.08 for the narrow inward wrap. The opposing fill gives dark
cloth a small colored reflection that fades with the source's falloff. HDR
limiting preserves existing emission and bounds added light by the available
RGB headroom.

The previous optional native core compares complete art cells along the light direction.
Near a rear light's projected center, it blends into the symmetric one-cell
backlight contour. Filtered inward wrap remains separate, so small islands,
inner leg gaps and clothing cutouts can brighten without filling the body.
The core uses the painted RGB in a bounded color-dodge response, preserving
dark cloth and pale highlights instead of adding a uniform colored line. A small
bounded visibility floor keeps black art readable; the older dark fill is reduced
while the clear core is enabled. These stronger-core controls remain available to
custom profiles with `ReferenceEdgeResponse=false`; they are not part of the new default.
Core strength controls the blend rather than reducing the input light energy.
The one-cell core applies native distance and shadow visibility once. The softer
shell keeps its separate response, so brighter edges do not raise body exposure.
It adds no new HDR emission and preserves existing HDR source energy. Multiple colors
blend at the strongest core contribution's peak. A gentler core-only color weight
keeps weaker colored lamps visible through the handoff without raising the inward
field. Identical lamps do not multiply brightness, and light order does not change
the result. Shadow visibility applies to the core and to the existing light response.

Consumers can enroll their Player/entity renderers at their normal enable and
renderer-replacement entry points. Disable the lighting component when the actor
is disabled; reconfigure when its renderer changes. Re-enabling rebuilds its owned
draws, making pooled reuse independent of the previous actor. No scene-wide actor
scan or per-frame light scan is needed.

## Rendering and ownership

The feature runs after opaque/alpha-clipped drawing. Depth prevents recoloring
occluded or dissolved pixels; transparent submeshes (`renderQueue > RenderQueue.GeometryLast`)
retain their own rendering and are skipped per submesh, so mixed-material actors such as Spine
skeletons with transparent VFX slots keep steady rim lighting on their opaque/cutout submeshes.
Transparent overlays render normally afterward.
The system does not replace shared materials or modify source property blocks.
Its own materials/masks are released on disable or target replacement.

The mask follows Sprite pixels-per-unit, pivot, flips and world transforms.
For enlarged textures or custom/unreadable meshes, configure `SpriteRimPixelGrid`.
Art cells retain point-sampled source color; only contour coverage is filtered.
Incoming HDR/emission is preserved, and the profile controls added highlight
limits and a weak inward light wrap. This is stylized depth-aware recoloring;
it does not add normal maps or independently reproduce shadow attenuation.

Only registered actors visible to a game base camera update their silhouette.
Scene lights are captured from that camera's URP culling results. Disabling an
actor or removing its light removes its contribution in the same camera render.

## Unified Silhouette Exterior Outline

Multi-part actors (such as Spine skeletons whose overlapping body parts share
per-region atlas alpha edges) can register an exterior silhouette outline via
`SpriteSilhouetteOutlineRegistry.SetOutline(renderer, color, pixelWidth, lit, colorScale)` and
clear it with `ClearOutline(renderer)`. `SpriteRimRendererFeature` executes an
independent pass at `AfterRenderingOpaques + 2` (only when `ActiveCount > 0`)
that merges all eligible opaque/cutout submeshes into one art-grid silhouette
mask, skips transparent VFX submeshes (`renderQueue > RenderQueue.GeometryLast`),
and draws only strictly exterior contour pixels with scene-depth occlusion —
preventing internal part-seam outlines without requiring rim lights to be active.
Passing `lit: true` with a caller-supplied `colorScale` (e.g. an existing shader's
outline thickness factor) shades the exterior contour with URP scene ambient SH,
main light, per-actor visible additional lights, shadows and fog to match
neighboring diffuse Lit outline shaders.
Both response styles use the same scene-color composite.

## Screen-space outlines for transparent effects

Use `RendererOutlinePass` for a sprite, mesh or particle effect whose coverage
depends on its own color pass. Create one pass per style, call `AddGroup` with
each live `List<Renderer>`, and enqueue the pass once on the intended camera.
Call `RemoveGroup` before recycling a list or its owner. Skip enqueueing when
`GroupCount` is zero. The consumer owns camera choice, material lifetime,
renderer discovery and any pool or scene callbacks.

The shared mask retains native color, alpha and compatible scene depth.
Overlapping groups in one pass form a single silhouette. The composite uses
material pass 0, with `_BlitTexture` bound to that mask. For a two-color edge,
include `Runtime/Shaders/RendererOutline.hlsl` after URP Core and Core Blit,
then call `ZeRendererOutline(uv, _Width, outerColor, innerColor)`. Use straight
alpha blending. `_Width` is the largest sample radius in pixels at 1080p.
Omit this property for a full-screen custom composite. Shaders without a
recognized forward, 2D or unlit color pass are skipped. Screen-space masks do
not reproduce effects generated entirely by a separate camera or post pass.

## Validation and consumption

Run `ZeroEngine.Render.Urp.Tests.Editor` for light selection and assembly ownership,
then `ZeroEngine.Render.Urp.Tests.Runtime` for real Render Graph output, native
local lights/culling and daylight exclusion, opposed lights, light wrap, pivots, flips, scaling, occlusion,
transparent sources and restoration. Consumer actor lifecycle and real entry
remain consumer tests. No packaged Player or device performance claim is implied.

A consumer's startup or quit save hooks can run even in package-only rendering
tests. Run these PlayMode cases through that consumer's whole-Play storage scope;
keep consumer-specific save adapters outside this package.

Use the official Git UPM URL pinned to the tested commit. A local `file:` URL is
for temporary verification only. Add this package to the consumer's `testables`
list when running the package tests.

## Body visual backend

The optional body visual resources are independent of rim-light registration.
`BodyVisualResourcesLoader.Load()` returns namespaced body/surface/speck shaders.
Authored sample/final variants keep their material property names and mask pass
indices. The backend depends on `ZeroEngine.Render` 0.3.0 and URP 17.6; there is
no POB, Buff, Addressables or third-party shader dependency.

Consumers may retain compatibility shader assets using the named `UsePass`
entries so existing material GUID references remain valid. Blood palette math
uses the render package's neutral `VisualPalette.hlsl` with caller-provided
material values, never a game-specific include or setting. Blood surface opacity follows source pixel and vertex alpha. For an authored Shader Graph legacy Simple Noise cutout, set `_StainDissolveScale` on the effect material to the source's object-XY noise scale and select its source shader through the Render package's dissolve tags. Fully visible and ordinary sprite poses skip the noise sampling. Original palette
mode is the default. Install this package and the render package from the same
tested commit. Local file paths are verification-only pins.

Version `0.4.7` depends on `ZeroEngine.Render` `0.7.0` for `VisualPaletteMaterials`,
additive palette capability, and blood dissolve tags. Use `UrpVisualPalette.AdapterName` when binding the standard Unity Sprite,
URP 2D Sprite, and URP Lit and Particle shaders through `VisualPaletteMaterials`.
The packaged ink shaders retain the source passes and convert additive light
to coverage in ink mode. Consumers can provide additional adapter names for
their own or third-party shaders.

Version `0.7.0` adds `SpriteRimLightFrame`, `SpriteRimProjectedReceiver` and `Runtime/Shaders/SpriteRimComposition.hlsl` (`ZeroApplyProjectedSpriteRim`) so custom projected-character URP passes can reuse the standard ZE rim light selection, silhouette mask, additional-light shadows and fallback occluders without replacing source materials.

Version `0.6.0` depends on `ZeroEngine.Render` `0.9.0`:
- `BodyVisualResourcesLoader.Load()` now populates the complete 7-shader `BodyVisualResources` bundle (`Body`, `Surface`, `Specks`, `VisibleStatus`, `MaskReduction`, `BleedSurface`, `BleedWorldDrops`) so any 2D or HD-2D URP project gets all finalized status effects out of the box from `BodyVisualHost`.
- `BleedWorldDrops.shader` adds `meta.x == 3` flat 3D horizontal ground blood puddles for `BleedWorldDrops.WorldSpaceMode.Billboard3D` while preserving `meta.x == 2` 2D side-view ground stains unchanged.

Version `0.5.0` depends on `ZeroEngine.Render` `0.8.0` and updates the bundled
16-PPU body status shaders (`EntityBodyVisual`, `EntityBodySurface`,
`EntityBodyStatusFinal`, `EntityBodySpecks`) while adding URP Resource shaders
exposed through `BodyVisualResourcesLoader`:
- `BodyMaskReduction` + `BodyVisibleRect.hlsl` (pure URP HLSL GPU silhouette bounds reduction for `BodyVisibleBounds`)
- `BodyVisibleStatus` (visible-bounds-anchored `Poisoned` skulls/bubbles, un-outlined `Weakened` chevrons, and exterior-safe `Resonating` acoustic ghost echo)
- `BleedSurface` + `BleedWounds.hlsl` and `BleedWorldDrops` (dual-palette bleed cuts and world-space terrain-probed droplet/splash/ground-stain rendering)
- `EntityIceFragments`, `PixelIceShard`, and `PixelIcePuddle` (Voronoi shell fracture and 16-PPU cel-shaded ice shatter/crumb shaders)

The package body tests cover caller-clocked playback, current-pose masks, fixed
pixel emission, source composition and borrowed asset cleanup. A consumer must
also check real game-camera output before adopting an extraction.

## Surface-footstep material wrapper

`Runtime/Shaders/SurfaceFootstep.shader` preserves POB's alpha blend and packed UV stream
contract: UV.xy, normalized age.z, stable random.w and vertex color. It delegates all eight
shape masks to ZeroEngine Render's portable include. Callers own a pooled emitter,
contact positions, motion, material instances/property blocks, audio and expiration.
The Godot counterpart is a native shader wrapper; Unity Prefabs/ParticleSystem modules
are not embedded or automatically translated by this package.

## Weather-aware ground wrapper

`Runtime/Shaders/WeatherSurface.shader` reads independent wetness and snow values
from its consumer. Wetness darkens the base and raises smoothness; snow blends an
upward-facing grain mask. The material keeps URP PBR lighting, main-light shadows
and fog. Up to eight caller-provided world-space roof bounds suppress exposure.
It has no WeatherManager, actor, cell, save, audio or pool dependency.

A consumer with an existing shader should integrate the neutral
`ZeroApplySurfaceWeather` layer and keep its own lighting/UV model.
The standalone wrapper supports opaque flat ground using base map/color, metallic
and smoothness. The consumer must preserve those properties and release its own
material instances. This is not an automatic conversion of arbitrary vendor
shaders, transparent water, normal maps, terrain layers or baked lightmaps.

Footstep style IDs are stable: 0 ripple, 1 splash, 2 dust, 3 spark, 4 leaf,
5 snow, 6 petal and 7 chip. Particle contact/motion, packed age/random streams and
expiration stay with the caller; a teleport resets the sampling/emitter origin
and retires live particles without resetting regional ground state. The generic
Render package contains no product audio, textures or extracted game assets.

## Automatic scene surface weather

`AutomaticSurfaceWeather` owns one project-level `SurfaceWeatherSceneProfileSO`.
Initialize the profile with `SceneWeatherLit`, `SceneWeatherTerrain` and
`Hidden/ZeroEngine/SurfaceWeatherExposure`, then feed `Field.DefaultValue` and
`Field.SetRegions` from the existing world-weather owner. Disabling/destroying
the component releases its scope. Ordinary placed, copied, moved and pooled
objects require no weather component, receiver list or per-instance material edit.

The adapter discovers MeshRenderers and Terrain from resident scenes and the
persistent scene. Initial/scene-load discovery and bounded periodic hierarchy
visits register new instances. Materials are borrowed once per shared source;
textures, UVs, normal maps, keywords, transparency and original material references
remain with their owners. Native shader families opt in through the hidden
`_ZeroSceneWeatherReceiver` property and `SceneSurfaceWeather.hlsl`; native hooks
must gate their weather branch on that per-material value. A consumer with a
separate appearance overlay can use `SurfaceWeatherMaterialSources.Resolve`.

The supplied Lit and Terrain wrappers adapt the URP 17.6.0 forward/deferred
surface fragments while retaining upstream vertex, lighting, splat, hole, depth
and shadow paths. Upstream source attribution/license accompanies these adapters
in `Runtime/Shaders/SceneWeather/UPSTREAM-LICENSE.md`. Other custom/vegetation
shader families require one family adapter; unsupported families retain their
original materials and are listed by `UnsupportedShaders`. Terrain trees/details
using their own shaders are not claimed as supported by the Terrain surface wrapper.

Exposure is rasterized from the real mesh geometry, including non-readable meshes,
and a bounded Terrain height proxy. Roof and indoor parts of a combined mesh are
sampled separately. Visually disabled cutaway renderers remain physical geometry;
inactive pooled objects and shadow-only actor proxies do not act as roofs. Texture
cutouts are respected. Transparent Lit glass can still block precipitation.
The profile can classify known liquid/effect shaders as non-receivers and generated
nonphysical backdrop materials as non-occluding, once for the project.

Two fixed-size, double-buffered exposure maps support the rain direction and
vertical snow. Each async result is copied in its completion callback, since a
readback's data expires after its serviced frame; both are published together.
There is no per-frame scene-wide search, unbounded material history, synchronous
per-frame readback or independent weather evolution. Discovery, object counts,
map resolution (64–1024) and rebuild interval are bounded by the profile. Exposure
precision depends on the resident geometry extent and configured resolution.
GPU capability/readback or capacity failure is exposed by `LastFailure` and does
not masquerade as complete coverage. Moving geometry has a bounded refresh latency.

The permanent contract fixtures are `SurfaceWeatherFieldTests` and
`AutomaticSurfaceWeatherTests`. Enable the two packages in a validation project's
testables, and run only these fixtures for this feature. A product must also inspect
actual game-camera output and verify its regional weather, cutaway, contact and
session/streaming adapters before adopting the candidate.

### Material recipe changes

Registered MeshRenderers react to `SurfaceWeatherMaterialSources.NotifyRendererMaterialsChanged(renderer)` synchronously. Only that tracked renderer is rebound through the existing material cache and released recipe; new objects keep the bounded discovery path. Registration budgets and authored shadow-proxy materials remain unchanged. Dispose removes the notification subscription.

## Marked native lights and dark contours

The previous custom response can use `SpriteRimLightSource.DarkEdgeFill` and
`SpriteRimLightingProfile.DarkEdgeBrightness`. Reference-style edges instead retain
the material-dependent dodge response without adding a fixed-color fill.
Marked point/spot lights use the available
URP additional-shadow atlas. An optional opaque `FallbackOccluder` supplies oriented
mesh bounds when realtime shadows cannot represent that light; it does not replace
scene physics, game visibility or the original sprite material.

The shared default uses a one-cell edge, zero silhouette scaling, an LDR maximum
of one and a 0.08 two-cell inner wrap. Projects can pass an explicit profile to `SpriteRimLighting.Configure` for
their own appearance. The body/weather backends and their package dependency remain
available independently of this rim-light extension.

Runtime body flames require the built-in `com.unity.modules.particlesystem` module,
now declared by the core Render package. Synthetic rendering tests create a temporary
URP pipeline if the host project has none and restore the previous quality override.

Native point and spot rim participation retains a symmetric rear contour at the projected actor center and stays continuous as the light crosses the center. Front-centered lights do not become rear silhouette lights. This preserves the POB fix from `8b06c811` on the consolidated package baseline.
Version 0.4.3 requires Render 0.4.4 at the same Git commit, including the existing blood-resource loader and shaders.
It also preserves `faafbd1f`'s thin rear and opposed-light contours, including the faint inward transition and continuous center projection.
The adopted `e54a5509` correction excludes occluded native lights from each art cell's directional style mix, preserving the visible light's contour and transition.

The 0.4.4 adapter consumes ZeroEngine.Render 0.5.0 from the same pinned Git commit; the surface-attachment extraction adds no URP-specific behavior.

## Character highlight guard

Version `0.4.6` adds `CharacterHighlightGuardRendererFeature`, `CharacterHighlightGuardRegistry`, `CharacterHighlightGuardBinding`, and the bundled resource shader `Runtime/Resources/ZeroEngine/CharacterHighlightGuard.shader` (`Hidden/ZeroEngine/CharacterHighlightGuard`).

1. Add `CharacterHighlightGuardRendererFeature` to each URP Renderer used by game cameras, after `SpriteRimRendererFeature` (`AfterRenderingOpaques + 1`) and before any post-process WorldUI `RenderObjects` feature (`AfterRenderingPostProcessing`).
2. Enroll actor renderers explicitly via `CharacterHighlightGuardRegistry.Register(renderer)` / `Unregister(renderer)` or attach `CharacterHighlightGuardBinding.Bind(renderer)`.
3. By default, all opaque/alpha-tested submeshes (`renderQueue <= RenderQueue.GeometryLast`) on registered renderers are guarded. To restrict guarding to specific shader families, configure `supportedShaderNames` on the feature or call `CharacterHighlightGuardRegistry.SetSupportedShaderNames(...)`.

The feature gates activation on active Bloom intensity (`minBloomIntensity` to `fullBloomIntensity`, defaulting to `1.5`–`3.0`), softly compresses neutral/white highlight peaks before Bloom while preserving chromatic glows and room neon Bloom, and optionally restores the subtracted brightness after PostProcessing with URP `PaniniProjection` and `LensDistortion` backward UV alignment. When restore is requested on unsupported hardware (missing `R16G16B16A16_SFloat` render/sample/linear support, `< 2` MRTs, or MSAA `> 1`), Guard and Restore skip as a pair to avoid dimming actors. Restore operates as a high-fidelity linear approximation after UberPost; transparent overlays drawn after opaque capture are not tracked in the pre-Bloom delta buffer. Run `ZeroEngine.Render.Tests.CharacterHighlightGuardTests` in `ZE_DevHost` to verify parameters, capability gating, shader allowlisting, generation-safe re-registration, and resource loading.

## Nano-hex barrier URP shader

Version `0.8.0` bundles the URP resource shader `Runtime/Resources/ZeroEngine/BodyVisuals/NanoHexBarrier.shader` (`ZeroEngine/BodyVisuals/NanoHexBarrier`) and exposes `BodyVisualResourcesLoader.NanoHexBarrierPath` / `BodyVisualResourcesLoader.LoadNanoHexBarrier()` for `ZeroEngine.Render.NanoHexBarrierVisual` (0.10.0). Run `ZeroEngine.Render.Tests.NanoHexBarrierShaderTests` in `ZE_DevHost` to verify shader compilation and default resolution.

---

<!-- Consolidated module: World Shift -->

# ZeroEngine World Shift

World-space visual transitions between two caller-selected visual layers. The
package owns transition progress, participants, shader properties and its render
backend. Projects own world identity, gameplay state, scene loading, collision,
save data and the decision to start a transition.

`WorldShiftTransitionController` supports material reveal and the URP stencil
renderer feature. World Shift 0.1.2 requires Unity 6000.6 and URP 17.6.0.
The separate URP assembly uses Unity 6 Render Graph for its stencil pass.

The package preserves the original public types, serialized fields and asset
GUIDs. POB's project-specific participants and orchestration live in
`com.zerogamestudio.pob.world-shift`.

After verification and publication, install through
`https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.world-shift#<tested-commit>`.
Keep related ZE package pins on the same tested commit. Temporary local package
references are for verification only.

Run `ZeroEngine.WorldShift.Tests.Editor` in an isolated project to verify the
controller and renderer contracts. Project transitions additionally require their
own scene and visual acceptance before adoption.

## 1.2.0 candidate · Threshold adaptation

DoorwayTransition, ThresholdFraming and ThresholdExposure model threshold intent, projection and luminance adaptation. ThresholdVolume applies an owned camera volume. Dispose borrowed camera state before the camera is destroyed. The host retains control of player motion and opaque doorway geometry.
