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
