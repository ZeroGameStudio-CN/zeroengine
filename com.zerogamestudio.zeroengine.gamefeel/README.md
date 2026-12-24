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
