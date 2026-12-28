# ZeroEngine TCE Presentation

Consolidated visual presentation and cinematics suite: TCE Presentation and Cinematic.

## 1.1.0 · Presentation hot-path allocation cleanup

- `TcePresentationRunner` and `TcePresentationPlayer` cache the active runner instance and add `PlayDetached(...)` for fire-and-forget presentation effects without allocating unused handles or dispose closures; `TcePresentationEffect<TData>` caches its player instance and captures GameObject/Component snapshots without temporary wrapper objects.
- `TceRendererSnapshotSource.CopyMesh` reuses static `List<T>` scratch buffers (`GetVertices`/`GetTriangles`/`GetUVs`/`GetNormals`/`GetTangents`/`GetColors`) to eliminate duplicate native-to-managed mesh array copies.
- `TceVisualClock`, `TceVisualLight`, and `TceVisualProperty` implement `IEquatable<T>`, eliminating struct boxing in `TceVisualFrame.ControlsEqual`.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.tce.presentation -->

# ZeroEngine TCE Presentation

`com.zerogamestudio.zeroengine.tce.presentation` provides visual-only TCE presentation effects for renderer snapshots, afterimages, and soul ghost style echoes.

The package depends on `ZeroEngine.TCE`, Unity Timeline 6.6 and UnityEngine renderer APIs. It does not own project gameplay rules, save state, inventory, combat semantics, pooling policy, or project assets. POB adapters and other project adapters depend inward on this package and retain their domain behavior.

## Public Surface

- `ITcePresentationSource` lets a project expose custom visual capture.
- `ITcePresentationPlayer` and `TcePresentationHandle` play and dispose captured visuals.
- `TceVisualSnapshot`, `TceMeshSnapshot`, `TceSpriteSnapshot`, and `TceSpriteLayerSnapshot` are the supported snapshot models.
- `TcePresentationPlaybackSettings` controls style, tint, duration, fade window, alpha curve, material override, sprite sorting override, renderer tint property name, mesh texture property name, offset, direction, and texture copy policy.
- `SpawnSnapshotEffectData` and `SpawnSoulGhostEffectData` are catalog-visible TCE effects.
- `TceVisualPrefab` admits and reconstructs an authored visual-only hierarchy of particles, sprites, static meshes, lights, and trails. Mesh resources are shared without requiring readable CPU data.
- `TceVisualProjectionPolicy` declares source-only components, rendering data and generated-mesh adapters.
- `TceVisualDynamics` and `TceVisualFrame` capture resolved visual controls and continue display playback locally.
- `TceVisualDynamics.CreateSourceCapture(instance, authoredTemplate)` captures the live authored graph while excluding runtime-only UI/helper children. Authored node/component removal or reordering is refused. Keep the capture within that pooled activation and dispose it before the producer is reused.

## Authored visual projections

`TceVisualPrefab.TryCreate(prefab, policy, out recipe, out reason)` validates a bounded authored graph. `TceVisualProjectionPolicy` identifies source-only producers, approved pure rendering data and generated renderer adapters. Instantiation happens under an inactive parent; Animator controllers, PlayableDirectors, audio, opted-in source physics and producer scripts are removed before activation. Unknown components remain explicit failures. The host keeps source behaviour and lifetime.

`TceVisualDynamics` captures resolved animation/director clocks, light and material-property controls, trail emission and resolved 2D motion. A display uses the same authored graph and clips. Display clips are private copies with empty event arrays. A manual Playable graph targets an empty Animator with events disabled, including Sprite reference curves; no source Animator controller, StateMachineBehaviour, audio track, ITimeControl or source callback executes. Timeline supports internal Animation/Control bindings; external targets, control-prefab spawning and unknown tracks are diagnosed. Source physics is represented by resolved velocity/gravity, never a client Rigidbody. Timeline particle control exposes its resolved playback speed separately from Unity `isPlaying`, which is false during manual simulation.

Animation capture selects the dominant clip on layer zero. Timeline sampling supports visual clip curves and internal activation; it does not reproduce arbitrary Animator layer blending, track mixing or root-motion authority. Audit the consumer's actual content against this scope. Camera feedback, audio and source-script side effects require the consumer's own presentation contracts.

`TceVisualFrame` provides a bounded binary visual-control payload and validation. The host owns its network identity, source sampling cadence, transport, timebase, resource readiness and budget. `ControlsEqual` compares controls without resending ordinary continuous clock progress. `Receive` reanchors, and `Advance` continues locally with a 3-second bound. Dispose each dynamics player to release its event-free clip copies.

`recipe.Instantiate(parent)` returns an inactive display. The caller owns activation, pose, lifetime and destruction. `TceVisualVisibility` pairs whole-renderer/light suppression with exact restoration without changing authored enabled/playback states. The core has no project, physics authority, damage or network SDK dependency; renderer technology such as Spine is provided by the host's existing event-free adapter.

## Quick Integration

1. Add the Git UPM dependency `https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.tce.presentation#<tested-commit>` and its TCE dependency at the tested commit. Local paths are temporary trials.
2. Reference `ZeroEngine.TCE.Presentation` from the consuming runtime assembly.
3. Use `TceRendererSnapshotSource` for generic Unity renderers, or implement `ITcePresentationSource` for project-specific renderers.
4. Execute `SpawnSnapshotEffectData` or `SpawnSoulGhostEffectData` from a TCE graph, or call `ITcePresentationPlayer.Play` from a project adapter.

## Graduation Checks

Before publishing or pinning this package, run the release gates in `Documentation~/release-gates.md`. The minimum local gate is:

```powershell
Unity EditMode assembly_names=ZeroEngine.TCE.Presentation.Tests.Editor
Unity EditMode assembly_names=ZeroEngine.TCE.Tests.Editor
```

Both Unity test runs must report `total > 0` and `failed = 0`.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.cinematic -->

# ZeroEngine.Cinematic

Reusable cinematic runtime contracts and validation for Timeline-backed authored performances.

Version 2.3 adds explicit service-managed Timeline track bindings. Set
`CinematicBindingRequirement.ManagedByProjectService` through the three-argument
constructor when an integration owns a native track's binding. The track must
still exist in the sequence and pass normal authoring validation. The service
must bind it during `EnterCinematic`; playback checks the actual binding after
Enter and before start commands or graph playback, and aborts/returns entered
services if it is missing. Ordinary requirements keep registry binding behavior
and existing serialized assets default to ordinary mode. The base package has no
Cinemachine dependency.

`CinematicBindingRegistry.TryResolve(PropertyName, out Object)` resolves native
exposed-reference identity against stable registered names. `PropertyName.ToString()`
is diagnostic text and is not a round-trip stable key.

This package intentionally contains project-agnostic playback policy, sequence catalogs, binding resolution, watchdog timeout handling, and authoring validation. Downstream projects provide adapters for input, camera, lifecycle events, narrative commands, UI, save, battle, quest, and other business systems.

## Runtime Responsibilities

- `CinematicSequenceDefinition`: authored Timeline reference, binding requirements, command list, skip policy, input-lock policy, camera-restore policy, minimum playback time, and timeout policy.
- `CinematicSequenceCatalog`: reusable lookup and validation surface for authored sequences.
- `CinematicBindingRegistry` and `CinematicBindingSource`: project-agnostic binding registration, resolution, and live binding-key validation for Timeline tracks.
- `CinematicPlayableDirectorAdapter`: low-level PlayableDirector orchestration, lifecycle service entry/exit, command phase execution, binding application, timeout stop, and terminal cleanup.
- `CinematicPlaybackService`: sequence-resolving playback facade with active-playback state, interrupt policy, skip policy, tick-based completion, and timeout evaluation.
- `CinematicPlayResult`: normalized playback result with success classification for completed and skipped-completed terminal statuses.
- `CinematicStableId`: shared lowercase semantic stable-id rule for runtime and editor validation.
- `CinematicValidationKernel`: editor validation for missing timelines, invalid bindings, duplicate ids, empty command ids, invalid timing, and catalog integrity.

## Downstream Project Responsibilities

Projects using this package should keep all business-specific behavior outside the package:

- Input lock and restore implementations.
- Camera restore implementation.
- Event projection to project event buses.
- Narrative, quest, battle, save, UI, and analytics command execution.
- Scene, prefab, Addressables, or content-specific catalogs.

Project adapters should depend inward on `ZeroEngine.Cinematic` through `ICinematicProjectPlaybackService`, `ICinematicCommandExecutor`, and `ICinematicSequenceResolver`.

## Playback Flow

1. Resolve a `CinematicSequenceDefinition` by sequence id.
2. Build a `CinematicPlayRequest` from the resolved sequence so authored policies are authoritative.
3. Enter project playback services.
4. Execute `OnStart` commands.
5. Bind required Timeline tracks and start the `PlayableDirector`.
6. Tick the playback service until completion, timeout, skip, cancel, or abort.
7. Execute the matching terminal command phase and exit project playback services in reverse order.

`CinematicPlayableDirectorAdapter` rejects mismatched request and sequence ids to prevent lifecycle services from observing one sequence id while the director plays another sequence asset.

Stable ids are normalized at runtime: sequence ids, binding keys, request/source ids, result sequence ids, and command ids trim surrounding whitespace before lookup or command dispatch. Authoring validation and live binding-registry validation report invalid stable ids that are not lowercase ASCII semantic ids using `a-z`, `0-9`, `.`, `_`, and `-` with an alphanumeric first and last character.

`CinematicBindingSource.SetRegistry` lets downstream projects inject the intended `CinematicBindingRegistryBehaviour` before activating runtime prefab instances. The `OnEnable` scene lookup remains a compatibility fallback, not the preferred production wiring path for spawned content.

`CinematicSkipPolicy.Abort` treats an authored skip request as an aborted terminal path: it runs `OnAbort` commands and exits project playback services with `CinematicPlayStatus.Aborted`.

`CinematicSkipPolicy.Always` skips immediately and does not wait for `MinimumPlaybackSeconds`. Use `AllowAfterMinimumPlayback` only when authored content requires a protected opening window before skip completion.

Skipped-completed playback executes explicit `OnSkipped` commands when present. If no `OnSkipped` commands are authored, it falls back to `OnComplete` commands so generic completion side effects still run on skip completion.

Natural completion still respects `MinimumPlaybackSeconds`: if the `PlayableDirector` stops before the protected opening window has elapsed, `CinematicPlaybackService.Tick` keeps the playback active until the minimum duration is reached. A Timeline that reaches `PlayableDirector.duration` is also treated as naturally complete once the minimum window has elapsed, even if the director still reports `Playing`. `MinimumPlaybackSeconds` is clamped to at least `0.01f` so invalid authored values cannot complete a stopped Timeline in the same frame.

`CinematicCameraRestorePolicy.LeaveTimelineCamera` is an explicit no-restore authoring policy for Timeline-managed camera changes. Downstream camera services should capture and restore camera state only for `RestorePrevious`; `ApplyNamedState` remains unsupported by the generic validation kernel.

`CinematicSequenceCatalog.TryResolve` refuses duplicate sequence ids instead of selecting the first ambiguous asset. Run catalog validation during authoring to surface the duplicate id before play requests reach runtime.

## Verification

Run the package EditMode fixtures through Unity Test Runner or Unity MCP:

- `ZeroEngine.Cinematic.Tests.CinematicBindingRegistryTests`
- `ZeroEngine.Cinematic.Tests.CinematicPlayableDirectorAdapterTests`
- `ZeroEngine.Cinematic.Tests.CinematicPlaybackServiceTests`
- `ZeroEngine.Cinematic.Tests.CinematicPlaybackWatchdogTests`
- `ZeroEngine.Cinematic.Tests.CinematicPlayRequestTests`
- `ZeroEngine.Cinematic.Tests.CinematicPlayResultTests`
- `ZeroEngine.Cinematic.Tests.CinematicSequenceCatalogTests`
- `ZeroEngine.Cinematic.Tests.CinematicValidationKernelTests`

For MCP-based validation, confirm the selected Unity instance is the intended ZeroEngine editor and that each run reports `total > 0` with `failed=0`.


## Shared presentation timing

`CinematicPerformanceTimingPattern` describes ordered contacts, typed actor/audio cues and light pulse envelopes independently of gameplay results. `Validate()` rejects invalid duration, ordering, cue identities and pulse bounds; overlapping light pulses use the strongest envelope value. Consumers retain their rule authority and apply playback speed externally.

The serialized fields and numeric cue channels are stable for native Unity author assets. Product-specific rendering, accessibility settings, actor-light adapters and battle outcomes remain in consumer projects.

## Position ownership (2.2.0 candidate)

`CinematicPositionScope` borrows only world position. Its caller supplies the current owner/binding predicate; it does not depend on characters, turn scheduling, TCE, Buff, stats or equipment. `TrySetPosition` and `TryGetPosition` stop permanently after an observed placement, parent, activity or owner change. `TryRestore` supports Timeline sampling without closing the scope; `Dispose` restores only an owned placement and releases once.

Keep the predicate side-effect-free. Revoke its binding generation when a subject is disabled or rebound, including a disable/re-enable between samples. Ordinary playback cancellation can still restore its own placement: retire ownership only for a real handoff. Rotation, scale and parenting are never restored by this scope. No GameObject, global registry or update loop is created.

This is an additive API; existing Timeline assets, serialized IDs and playback contracts are unchanged. Remove the new callers before rolling back to 2.1.0. Package publication and consumer adoption are separate from local candidate verification.

## Terminal callback reentry

Completion, cancellation, skip and timeout finish one captured playback. Reentrant stop/timeout calls from its terminal commands or project-service exits return `None` and do not repeat cleanup. An interrupting play request made from that same terminal stack returns `AlreadyPlaying`; it cannot take over a Director that the old stack is still restoring. Start the next sequence after the terminal call has returned. Normal external interruption, later replay and failure results keep their existing contracts. This does not change cancellation during an initial Enter callback or add a request queue.

## Optional Cinemachine Integration (`ZeroEngine.Cinematic.Cinemachine`)

Merged from the former `com.zerogamestudio.zeroengine.cinematic.cinemachine` companion package in `2.4.0`. Gated via `versionDefines` (`com.unity.cinemachine` -> `ZEROENGINE_CINEMACHINE`) with original assembly names and GUIDs preserved.
