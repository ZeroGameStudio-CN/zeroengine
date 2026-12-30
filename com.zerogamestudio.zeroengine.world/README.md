# ZeroEngine.World

World and environment systems.

## Modules

- **WorldGraph** - Unified multi-map `WorldGraphSO`, cell streaming, seamless cross-graph handoff, cross-graph fast travel routing, and multi-map graduation/workbench tools
- **Map** - World map discovery, markers, minimap camera/chart presentation, circular input, and pin layout
- **Environment** - Weather state, time-of-day clock, and surface wetness/snow evolution
- **Calendar** - Lightweight `Season`, `GameDate`, and `GameTime` value types
- **Navigation** - Ground passage envelope and bounded travel search
- **Presentation** - Engine-agnostic camera, environment, interior occupancy, and visibility arbitration contracts

## 3.1.0 · Live minimap options

Pass a validated `MinimapViewOptions` value to `MinimapSurface.ApplyOptions`
when a profile changes. This updates layout on the existing material and
keeps the active target, filter and temporary marker. Live cameras apply
zoom bounds and orientation at their next draw. Changing the initial zoom
resets the live zoom. Other changes keep the current zoom within the new
bounds. A borrowed chart keeps its own range, rotation and initial zoom.
The wheel step is in world units per notch. Existing surfaces that never
call this API keep their authored behavior.

## 3.0.0 · Multi-map unification & 50% slimming

- **Removed legacy modules**: retired legacy `Runtime/Minimap` (replaced by `Runtime/Map`), `CalendarManager` and calendar event runtime, `LightingManager`, `DefaultWeatherPresentationAdapter`, `IWeatherFollowTargetAdapter`, `DayNightPresetSO`, `WorldCellPresentationStabilityResult` / `IWorldCellPresentationStabilityService`, and legacy `AreaAuthoring*` validators (retaining minimal `AreaAuthoringIssue` + YAML component scanner for `WorldGraph` validators).
- **Consolidated contracts & services**: unified anchor/travel helpers on `WorldGraphSO`, merged fragmented DTO/request/lease files, and slimmed `Runtime/WorldGraph`, `Runtime/Presentation`, `Runtime/Map`, `Runtime/Environment`, and `Editor/WorldGraph` by ~50%.
- **Multi-map runtime & editor upgrades**:
  - `WorldGraphConnectionNetworkSO`: added `GetConnectionsFrom`, `TryFindByTargetGraph`, `GetReferencedGraphIds`, and `TryResolveFastTravel` (`WorldGraphFastTravelRoute`) supporting both same-graph and cross-graph fast travel routing.
  - `WorldGraphGraduationRunner.ValidateAll`: batch-validates multi-map graduation profiles with cross-map uniqueness checks (`worldGraphId`, `cellId`, `sceneAddress`) and full connection-network validation.
  - `WorldGraphWorkbenchSession` / `WorldGraphWorkbenchWindow`: upgraded to manage multiple `WorldGraphGraduationProfile` entries with map switching, `RunAllMapsValidation`, and cross-graph connection inspection while preserving single-profile overloads.

## Minimap marker layout (2.8)

Use `MinimapMarkerBatch.BeginFrame(state)` once before submitting live positions.
Add only visible actors with stable IDs, then call `Detach()` when the view
leaves. The batch clears on the next frame and stops reporting positions from
an earlier cell. The caller decides which actors are visible and supplies their
priorities. A presentation can also use regular scene markers.

Override `MinimapSurface.PinLayout` or set `MinimapPresentation.PinLayout` for a
standalone map. A `MinimapPinLayout` controls one category. Selected and fixed
pins reserve space first. The configured category uses priority to distinguish
emphasized markers, leaves room for the viewer and higher priority markers,
and caps ordinary pins. All radii use the dial radius as one unit. Symbols stay
at their projected coordinates. Filtering and snapshot identities are unchanged.

Skins can read `_MapPinStyles[32]` alongside `_MapPins[32]`. X holds the reserved
radius and Y is 1 for emphasized markers. Use `PinStyle(index)` for the CPU value.
`Suppressed` counts layout exclusions and `Overflow` reports capacity pressure.
The default layout retains the existing marker order and capacity rules.

## Minimap display preferences (2.7)

Choose a per-surface `MinimapNavigation.DisplayMode`. The default `Automatic`
retains the original behavior below. In `Persistent`, keep the map visible even
without a target. A nearby target can also display an in-world cue. In `Hidden`,
a target never opens the map automatically. `ToggleMap()` toggles details in
both fixed modes and temporarily shows the dial when hidden.

After `Evaluate`, bind the surface to `MapVisible` and the in-world hint to
`WorldCueVisible`. Both are true for `MapAndWorld`. Bind optional information
to `DetailsVisible`. On loss of focus call `Suspend()` and disable the surface.
On return refresh before processing input. Suspension and cell changes clear
temporary details but retain the mode. The host stores the preference in its
settings service, independently of player saves.

## Circular input and navigation (2.5)

Use `MinimapDial.TryScreenPoint` with the map rectangle and its event camera for
wheel input and pin gestures. Pass null for a screen-space overlay. The optional
radius fraction is relative to the shorter side of the rectangle and must match
the artwork. `MinimapSurface.TryWorldPoint` converts the signed result to the
rendered XZ plane, including yaw. It rejects hidden maps and off-disc points.
The host still owns control bindings and UI focus.

Set the surface's serialized zoom speed to 0.2 for a two-unit wheel step.
`ZoomSeconds` is zero by default for compatibility. Positive values ease the
camera and pins together using unscaled time. Further notches accumulate toward
a clamped goal. Direct zoom changes interrupt the transition.

Create one optional `MinimapNavigation(surface, waypointId)` per host and reserve
a unique stable marker ID. Call `Refresh(viewer, arrivalRadius, rank)` on session
or marker changes and at a suitable cadence for moving targets, including when
the map is folded. Rank only supplies game priorities (positive values opt in).
The selected marker has priority over a local pin and ranked markers. Registry
filters, discovery and current graph/cell always apply. A temporary pin is
removed on a second `TogglePin`, arrival, a context change, reset or disposal.
It never changes discovery or save data.

Call `ToggleMap` on input and `Evaluate` with the target's camera viewport point
and safe rectangle each frame. Enable the surface for `MinimapCue.Map`, show
only the world label for `World`, and hide both for `Hidden`. A missing camera
can supply a zero viewport point. Use `Suspend` when another UI takes focus,
`Reset` on load and `Dispose` when the owner goes away. The caller supplies
the skin and localizes the chosen marker. Existing chart and camera consumers
do not need to construct navigation or change their shaders.

## Minimap adapters (2.4)

Subclass `MinimapCameraSource` to bind the current session's projected state, marker
provider and tracked pose. Call `ResetSession` when that session changes. A source
serves one enabled surface at a time and turns its dedicated camera off on detach.
`MinimapSurface` owns binding, selection, category filters, scrolling, visibility
and the draw loop. Implement only the UI output, source lookup and input hooks.
Chart views borrow a presentation and texture via `BindChart`. Keep both alive until
the chart closes. No additional UI, input or gameplay package is required.

`MinimapSceneMarker` reads an optional sibling `IMinimapAnchor` without reflection.
Register enabled markers in a session or scene's `MinimapMarkerSet<T>` and unregister
on disable. Use `InvalidateIdentity` after editing a live anchor. `MinimapWorldProjection`
copies discovery and active cell data into a separate state with a caller-supplied
anchor policy. Refresh it on location, discovery or save changes. Dispose on exit.

## Minimap presentation (2.3)

`ZeroEngine.World.Map.MinimapPresentation` shares one viewport and marker pipeline across a
square live orthographic camera and a world-space chart. Register session providers with
`WorldMapState.MarkerRegistry`. Pass the actual graph id, or leave it empty for graph-agnostic
inputs. Bind an authored material and a borrowed texture. Supply XZ bounds only for a static
chart. `MinimapChart` rasterizes a rectangular layout once. A HUD implementing `IMinimapSurface`
can swap its input without adding a second renderer or a UI dependency.

Update `SetPose` (XZ heading, clockwise yaw in degrees), `Scroll` and `Viewport.SelectMarker`
before `ApplyCamera` and `Draw`. Bind the presentation's private material to the view.
The shader receives `_MapRegion` (UV center, radii), `_MapPose` (heading, chart cosine/sine),
`_MapOpacity`, `_MapPinCount` and `float4 _MapPins[32]` (signed XY, category, 0 ordinary,
1 selected, 2 edge pointer). Filtered markers never generate pointers. Larger priorities
draw last, with ordinal IDs breaking ties and selection reserved. Check `Overflow` and
`LastError` for truncation and invalid frames. Only explicit snapshots retain a copy.
Disable the feed with `Visible = false` and `ApplyCamera`, detach the material, then dispose.
The caller retains its texture and camera. No second scene camera is needed for chart input.

## Presentation Contracts

Camera and environment each own an independent request set. They share priority and FIFO selection. Releasing a winning lease can restore the displaced winner or promote its immediate equal-priority successor directly. A gap or a priority change can require a scan. Snapshots reference immutable request data and stay valid after the lease ends.

- Camera requests carry stable composition, follow/look target, blend profile, scope, source, and priority identifiers. `SourceId` identifies the stable owner; the lease is the unique request lifetime. A P5 lifecycle bridge owns and releases the lease for its scope, while the adapter/profile resolver maps blend identifiers to engine-specific behavior.
- Environment requests arbitrate profile and blend intent by priority with a stable FIFO tie-break. Their coordinator is bound to its construction thread so project adapters fail closed instead of mutating presentation state from a worker thread.
- Interior occupancy requests arbitrate independently per subject and restore the previous winning interior when a lease ends.
- Visibility requests combine the minimum value within each channel and multiply values across channels, allowing independent cutaway and occlusion owners to release precisely.
- Cell presentation stability is an explicit post-readiness contract and does not change world-cell loading or readiness semantics.

Presentation coordinators are not thread-safe and must be called serially by the owning presentation loop. Unity adapters must marshal calls to the main thread. Change-event handlers must not throw or re-enter coordinator mutation.

## Dependencies

- `com.zerogamestudio.zeroengine.core` - Core utilities
- `com.zerogamestudio.zeroengine.persistence` - Save/Load support

## Version

2.0.0 - Initial modular release (split from ZeroEngine v1.17.0)

## Surface wetness and snow

`SurfaceWeatherEvolution` is `zero.environment.surface_weather.v1`: immutable bounded
wetness/snow state, six explicit rates, rain/snow intensity, exposure and clock delta.
Rain wets exposed terrain, snow accumulates, clear weather dries/melts, and rain melting
can add moisture. Covered regions do not accumulate precipitation; they can still dry
or melt existing coverage. Invalid inputs preserve state; delta zero freezes it.

This contains no engine clock, material, physics sampler, camera or weather singleton.
Consumers own region identity, unloaded-time history, thermal/rate policy, serialization
and whether a surface can carry snow. Camera relocation clears transient particles; it
never implicitly resets this independent ground state.

## 2.2.0 candidate · Travel, presence and optional connections

Road chunk staging, two-stop travel, boundary tests and visibility bands are reusable independently. `WorldTravelTimeline` publishes the host clock in the same units as authored routes. `WorldDoorwaySample` publishes signed depth, lateral offset, aperture and frame delta. Optional assemblies connect a timeline with AI 2.7+ NpcJourneys, and a doorway with Audio 2.4+ InteriorAcoustics, when Core 2.19+ is available. No new required AI or Audio dependency. Offer the objects to the same ModuleConnections after startup. Release providers before disposing their owners. Normal code can still use each source alone.

## 2.6.0 Ground navigation

The navigation assembly runs independently and preserves World 2.5.0 minimap input, zoom and navigation.

For an explicitly authored narrow passage, `PassageBody` bounds the pace and turn rate between `PassageKnot` poses. Sweep the center and shoulder volumes against the host's actual collision scene in both directions. Rotational sweeps account for arc deviation. A denied access check or occupied hands blocks the maneuver. Keep the normal travel envelope elsewhere and verify the original standing space at each handoff.

Reference `ZeroEngine.World.Navigation` without AI. Supply one immutable set of directed `TravelLink` entries, with a separate node per surface and one link per service. All times and fares are integral. A link has one FIFO departure schedule, clearance and access constraints. Waiting is permitted at nodes.

Reuse a bounded `TravelSearch` per request in flight. Begin with a departure, inclusive arrival deadline and total fare cap, then call Step with a positive work budget until completion. Copy a found quote into a caller buffer. Validate each leg with StillValid before committing separately held capacity, payment or movement. CapacityExceeded is inconclusive, never NoRoute. A graph change interrupts a pending search. Published quotes for unrelated legs can still be validated individually.

`PassageQueue` serializes opposing traffic in bounded batches, accepts a confirmed Leave only after actual exit and retains an incumbent when clearance changes. The host provides actor geometry and owns physical sweeps, ticketing and fallback on missed schedules. No engine physics or scene dependency is introduced into the search.
