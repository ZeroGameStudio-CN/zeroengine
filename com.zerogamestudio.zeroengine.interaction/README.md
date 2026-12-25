# ZeroEngine Interaction

Consolidated interaction and mini-activity suite: Interaction, Activity, Events, QTE, and Fishing.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.interaction -->

# ZeroEngine.Interaction

Game-independent interactions with one explicit world scope and one input session per actor.
Version 0.2.0 adds a shared offline/server authority receiver while preserving the
existing Core/Unity entry points and single-player gesture semantics. POB adoption and retirement of the older
`ZeroEngine.Gameplay/Interaction` implementation are separate follow-up work.

## Boundaries

- `ZeroEngine.Interaction.Core`: pure C#, no Unity, POB, other ZE package, inventory,
  input-system or network dependency.
- `ZeroEngine.Interaction.Unity`: optional MonoBehaviour lifetime and distance adapters;
  caller-owned input, scaled/unscaled or injected game clock.
- `Samples~/InteractionPlayground`: optional uGUI consumer. No game assets, saves,
  default gameplay registration or automatic scene bootstrap.

The new `.Core` and `.Unity` namespaces do not collide with the existing
`ZeroEngine.Interaction` types in Gameplay. Both packages can be installed during migration.

## Installation

Pin a tested source commit in the consumer manifest:

```json
{
  "dependencies": {
    "com.zerogamestudio.zeroengine.interaction": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.interaction#<tested-commit>"
  }
}
```

The runtime package has no sibling UPM dependencies. The optional playground needs
`com.unity.ugui` and the UI module. Its generated EventSystem uses StandaloneInputModule;
projects configured for new-input-only should supply their normal UI input module.
No runtime interaction component polls a keyboard or creates an input singleton.

## Action contract

1. Create a world and register each available target. Retain/dispose the returned
   activation lease. IDs must be nonempty and unique within that scope.
2. Give each actor a unique ID, subject, monotonic finite clock, spatial query and
   maximum distance. Focus is selected by priority, then squared distance, then stable ID.
3. Forward input to `Press`, `Release`, `Cancel`, and call `Tick` from the intended
   gameplay update. `Press` is latched until release. Hold and repeat use the injected
   clock; one Tick produces at most one repeat after a frame jump.
   `Press` reports input/request admission, not purchase success. Observe `Completed`
   for the settled outcome, especially for delayed confirmation.
4. Implement side-effect-free `Check`. A missing business provider must return Deny.
   A target can remain focused while denied, allowing its UI to explain the reason.
5. `Execute` receives an `InteractionRequest`. Complete immediately or retain it for
   confirmation. Apply business state through `request.TryCommit(() => ...)`.
   The handle rechecks actor/target lifetime, focus, current spatial admission and
   conditions before allowing the mutation once. Use `TryDeny` or `TryCancel` to settle
   without mutation. Use `Cancelled` to release an action-owned reservation.

All methods, callbacks and completions belong on the owning gameplay thread.
The authority entry described below receives inputs through authenticated actor
bindings; its transport adapter supplies the session and player identity.

Focus changes, target unregister/disable, actor disable/disposal, scope disposal, explicit
cancellation and backwards clock resets invalidate pending work. A pooled target receives
a new activation; callbacks from its old activation cannot commit to the new one.
Releasing a hold cancels an outstanding hold/repeat request. A pending tap confirmation
survives release but is cancelled when its focus/lifetime ends.

`TryCommit` prevents a second invocation; it cannot roll back arbitrary partial side effects
if a business callback throws. Such a callback reports Faulted and remains settled.
Consumers own atomic wallet/reward transactions and reservation commit/cancel semantics.
For a provider that returns business acceptance, use the separately named
`TryCommitResult(() => providerAccepted ? InteractionCheck.Permit : InteractionCheck.Deny(reason))`.
A false/rejected business result settles Denied once. Existing `TryCommit(Action)`
callers, including assignment/expression lambdas, keep their original semantics.
Neither path can undo arbitrary partial provider side effects.
When `TryCommit` returns false, release any action-owned reservation; the cancellation
event covers automatic cancellation, while a business denial/fault still belongs to its caller.
Observers should not throw; state is finalized before completion notifications.

## Independent content execution port (0.3)

`InteractionRequest` implements `IInteractionExecution`. An independently authored
module can keep its own interfaces; a thin project adapter maps them to this port.
No NPC host, catalog, scoring rule, UI framework, reward service or save format is
part of the interaction core. The optional aggregation/registry/lifecycle of a
particular content system stays with that system.

The port retains the existing guarded `TryCommit` / `TryCommitResult`, cancellation
and denial, and adds `TryFault`, a lazily allocated `LifetimeToken`, `Settled`, and
the immutable terminal `Outcome`. The captured token is cancelled for **every**
terminal status, including success, denial and faults. It ends after the business
callback and the agent's existing completion notification; it does not interrupt
an admitted transaction. `IsSettled` already prevents reentry before that callback.
Token cancellation denotes an ended lifetime; read `Outcome`/`Settled` to distinguish
successful completion from cancellation, denial or a fault.
Late subscribers read `Outcome`; notifications are not replayed. New token/Settled
observer failures are retained in `NotificationFailure`, with remaining observers
still notified and the business outcome unchanged. Existing `Cancelled`/agent
`Completed` observer behavior is preserved; those legacy observers should not throw.

Capture the exact execution in delayed work, use its token, and marshal completion
back to the owning gameplay thread. Cancellation tokens do not make the port thread
safe. Bind external slot/room/host generations and permission checks through the
project's `IInteractionTarget.Check` or cancel its admitted execution when that
context ends. An independent host may release its own content first, then perform
the final context check inside the guarded business callback before writing data.
Neither a terminal fault nor a rejected business callback rolls back arbitrary
partial external effects; the provider owns its transaction and recovery.

Authority outcome correlation retains the original request-to-action binding even
when cancellation cleanup immediately starts another interaction. It does not
infer the old action from a newer held or pending input.

Import **Independent Module Bridge** for a standard-library-only content assembly
and its separate thin adapter. See [its instructions](Samples~/ExternalModule/README.md)
for the standalone console checks. NPC activities and individual gameplay remain
outside this package; POB adoption still needs its consumer integration regressions.

## Unity usage

Add an `InteractionWorldBehaviour` scope, `InteractionTargetBehaviour` targets and
`InteractionAgentBehaviour` actors. Author stable IDs when persistence/network identity
is required; omitted IDs are runtime-instance identities only. Bind the target's
`Checking`/`Requested` callbacks by composition. Custom integrations can implement
the core target/range interfaces directly. An unbound action denies
interaction. Bind input via the actor's public methods. Configure a custom game clock
before starting an input session. No Physics, singleton search, scene-manager or UI
dependency is imposed on the runtime bridge.

## Offline and network authority

`Core.Authority.InteractionAuthority` runs the same `InteractionAgent` for local
calls and authenticated remote actor bindings. The core still has no sibling,
Unity, transport or networking SDK dependency. The optional
`com.zerogamestudio.zeroengine.interaction.multiplayer` module maps the existing
ZE `NetworkEntityKey` identities to this receiver and supplies an isolated
offline/host/client playground.

An authority owns one nonzero epoch. Its actor binding and target lease expose
activation identities; a command cannot select a receiver from a claimed actor
ID. The transport routes to its authenticated binding. `Press`, `Release`,
`Cancel` and optional `Confirm` commands carry positive, strictly increasing
64-bit sequences. A press's action ID is its first sequence. Sequences never
wrap or reset inside a binding; reconnect creates a new binding activation.
The authority evaluates hold/repeat on its supplied game clock and checks only
the requested target and activation. The direct local agent retains its
priority and distance selection. Caller focus changes send Cancel. Server range,
availability and conditions remain authoritative.

Matching retries of handled commands return a cached admission receipt with the
latest retained outcome. Reusing a sequence for a different command is rejected.
Evicted old commands remain stale. A protocol rejection reports its original
command scope and reason. The client's outcome mirror ignores that diagnostic
when updating the current action and receipt sequence. Receipt `Handled` and
`InputAdmitted` are not business success: observe the settled outcome and the
authority's domain state. Bounded outcome notifications are transient; older
state is recovered from domain snapshots, not by replaying gameplay.

Local input cancellation and authoritative settlement are separate. Cancel
before a deferred commit invalidates it; cancel after a completed commit never
undoes it. `InteractionOutcomeMirror` accepts a late valid success even after
local focus/input cancellation and ignores stale actor/epoch/revision data. It
never grants an item or charges a wallet on a client. A registered confirmation
callback belongs to the authority and must use the guarded request to commit.
Reservation refund/commit, shared versus personal loot and atomic reward/cost
transactions remain provider responsibilities.

These are live-session at-most-once guards, not durable distributed transactions.
Session restore, connection authentication, ordered/reliable delivery and POB's
FishNet/protocol mapping retain their existing owners. Scope or actor disposal
cancels pending work. A callback already committing still records its terminal
result on the original binding, even if it closes that binding during the
callback. Rebinding and pooled targets have their own request lifetimes.
All authority and business calls stay on the owning gameplay thread.
Commands received reentrantly during an input dispatch or authority Tick return
Busy without consuming their sequence. Queue those inputs until the current call returns.

## Playground and verification

Import **Interaction Playground** from Package Manager, then open the included
`InteractionPlayground.unity` scene. The example adds no global Editor menu. It covers:

- independent actor wallets and focus;
- tap-to-toggle door and tap-to-talk / hold-to-gift NPC;
- pickup once per activation, with explicit pooled respawn;
- delayed shop confirmation, revalidation and cancellation when leaving range.

The package requires Unity 6000.6 or newer. The included scene was authored in
Unity 6000.6.4f1. Its UI and interaction objects are created at runtime.

The repository's isolated `interaction` lane imports only this package and this sample:

```powershell
python Tools/Packages/create_test_project.py --destination <new-test-project> --lane interaction --unity-version 6000.6.4f1 --test-framework 1.8.0
```

Run `ZeroEngine.Interaction.Tests` EditMode contracts, Runtime lifecycle tests and
`ZeroEngine.Interaction.Samples.Tests` PlayMode example tests using the project's normal
Unity test route. Test projects are disposable and must not use production save paths.

The 0.1 baseline verification on Unity 6000.6.4f1 executed 33 EditMode contracts and 9 PlayMode
lifecycle/example cases with no failures or skipped cases. A composited 1280×900
Game View capture was inspected and PlayMode/background state was restored.
The isolated CI lane uses the same Unity 6000.6.4f1 baseline.

The 0.2 authority candidate was checked on Unity 6000.6.9f1 with 62 core EditMode
contracts, four optional replication-binding contracts and 12 PlayMode lifecycle/
sample cases. This includes the original 33 core and nine PlayMode cases,
gesture-trace comparison against the direct agent, explicit provider rejection,
reentrant-input protection and transport-worker cleanup. The independent .NET
example additionally exercises ten scenarios in separate host/client processes,
including server-clock pause/resume and release without a trailing tap. These
package checks leave POB's real consumer regression to its integration step.

## Existing interaction review and later migration

Audit baseline: ZeroEngine source `adb92428122ffbd4f35c9ede9df884e29fc5259a` and POB's
current `POBPickup` / `CoreComponents/Interaction` consumers. Findings describe code,
not an assertion that every issue is a currently observed player-visible failure.

| Existing boundary | Finding | New ownership / migration requirement |
| --- | --- | --- |
| Gameplay `InteractionManager` | One global focus target shared by detectors | Per-actor focus in an explicit scope |
| Gameplay `InteractionDetector` | Reads input and Unity time directly; no complete hold/repeat/cancel session | Caller input/clock ports and explicit session lifetime |
| Gameplay conditions | Item/quest conditions can default to true without their integration | Explicit check providers; absent required provider denies |
| Gameplay outline | `UpdateOutline` contains a placeholder | Keep presentation consumer-owned; provide no pretend outline capability |
| POB `Interaction` | Branches on NPC type to implement gift acceleration and dialogue fallback | Game-owned action policy layered on reusable gestures |
| POB `POBPickup` | Mixes prices, health costs, UI, room doors, physics and regional activity | Extract interaction mechanism; retain these gameplay/presentation adapters in POB |
| Pending purchase | Delayed actions need current-owner validation and cancellation | Activation-scoped request and guarded business commit |

Do not move POB's complete pickup hierarchy into the package. Before POB adoption,
map its local-player input, game clock, purchase reservations, NPC hold behavior,
room-transition completion and authoritative multiplayer contracts explicitly. Exercise
representative pickups in that consumer, preserve serialized identities and then retire
its replaced mechanism. Inventory legacy consumers before replacing old Gameplay types;
Tutorial and Command have separate ownership and are not removed by this package.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.activity -->

# ZeroEngine.Activity

Game-independent Full / Reduced / Dormant activity and per-world budgeted work.
Requires Unity 6000.6 or later. No POB or third-party package dependency.

- `ZeroEngine.Activity` has no Unity engine reference: policy, safe defaults,
  hysteresis, owner-scoped keep-alive handles, decision gating and a work queue.
- `ZeroEngine.Activity.Unity` supplies optional `ActivityWorldDriver`,
  `ActivityObserver` and `ActivityAgent` components. Create a driver explicitly
  for each gameplay world; configure participant clocks and safety callbacks.
- A game adapter decides which work may be reduced and how state is preserved.
  Never use this module to reset GameObjects, treat sleep as death, freeze
  gameplay clocks, or infer that a visually hidden entity cannot interact.

Preload assets asynchronously, then enqueue their synchronous creation under a
stable world-scoped key. Producers in the same world share one queue and budget.
Callbacks must remain bounded; a time budget prevents starting the next callback
but cannot interrupt an expensive one. Eligibility predicates are read-only.
Cancel stale work when its content lifetime ends. Resource loading, pooling,
save state and gameplay outcomes stay with their existing owners.

`ActivityController.Evaluate` accepts monotonic policy time. Decision ticks use
the caller's gameplay clock, not frame count. Missing observers or invalid
observations keep the entity fully active. Dormancy preserves instances and does
not imply memory release. Keep-alive handles must be disposed by their owner.
Adapter failures latch that participant at Full until a successful Configure.
Full-state application is retried on subsequent ticks when necessary, while the
error is reported once and other participants continue. IsFaulted exposes this
safe fallback; callers must not interpret a failed adapter as dormant or safe to
unload. World disable suspends its queue, and world destruction disposes it.

Install through UPM using
`https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.activity#<tested-commit>`.
Never copy this package into a consumer's Assets folder. Run the package's
`ZeroEngine.Activity.Tests.Editor` tests in Unity before pinning a release.

## Synchronous observer read batches (1.1)

`ActivityObservationSnapshot` is caller-owned reusable storage. Call
`ActivityWorldDriver.CaptureObservers(snapshot)` at the start of a synchronous
pure-read batch, then query `snapshot.TryGetDistance` with current participant
positions. Capture reads live membership, enabled state, positions and influence
radii once. Missing/invalid observers retain the existing full-activity fallback.

The caller must clear/recapture after any callback or observer mutation and at the
end of the batch. The snapshot has no frame TTL and never guarantees freshness
across physics, gameplay or rendering phases. Do not use it to delay wake-up.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.events -->

# ZeroEngine Events

Typed event delivery, scoped subscriptions, bounded queues and event diagnostics.

`ZeroEngine.Events` contains the engine-independent bus. `ZeroEngine.Events.Unity`
provides ScriptableObject event channels. The Editor assembly provides the bus
observatory; the core does not depend on that window or on a project singleton.

Create an `EventBus` for the scope that owns the events. Implement `IGameEvent`,
subscribe with `Subscribe<TEvent>`, and publish through that bus. Retain the returned
subscription token or assign an owner in `EventSubscriptionOptions`, then release
subscriptions with `Unsubscribe` or `UnsubscribeOwner` when that scope ends.

Publishing uses the bus's configured thread policy. `EventBusQueue` provides a
bounded handoff when producers cannot publish on that thread. Inspect the queue
and publish results instead of assuming every subscriber or enqueue succeeded.

Install through the official Git UPM repository, pinned to the same tested
commit as the other selected ZeroEngine packages:

```text
https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.events#<tested-commit>
```

Package tests cover event delivery, subscription lifetime, channels and
observability. Add the package to the consumer's `testables` list and run its
`ZeroEngine.Events.Tests.Editor` assembly in the supported Unity test environment.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.qte -->

# ZeroEngine.Qte

Timing-window and hold/release challenges with no Unity engine, UI, input-system,
persistence or game dependency. The runtime assembly is `ZeroEngine.Qte`.

The caller owns input, gameplay time, random sampling, difficulty resolution and
lifetime. Supply resolved `QteSettings` to `QteSession.Begin`, call `Press` for a
fresh action, and advance with the caller's delta and held state. A session freezes
its settings at Begin. Invalid/non-positive deltas do not advance it.

`Snapshot` is an immutable view value; a HUD never needs the session, scene or
game controller. Success/failure/cancellation is terminal until Reset/Begin.
Cancel preserves the cancelled outcome; Reset clears the session for reuse.
No global manager, event bus, automatic input binding or renderer is installed.

Use a game adapter for rewards, localized copy, difficulty profiles and a local UI
skin. An absent HUD must not silently change the chosen challenge mode.

Install through UPM from the official repository with a tested full commit:
`https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.qte#<tested-commit>`.
Run `ZeroEngine.Qte.Tests.QteSessionTests` before updating a consumer pin.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.fishing -->

# ZeroEngine.Fishing

Caller-clocked 2D / 2.5D fish movement, small-school steering, bait contact gates and continuous fish resistance. Runtime uses only `System` and `System.Numerics`; no Unity objects, global time, input, camera, UI, items, saves, networking or QTE dependency.

## Scope

- `FishMotion`: ordinary/reserved cruise, delayed attraction, accelerated approach, braking, stable long-mouth alignment, return and caller-guided catch presentation. Positions use XY for the swim plane; Z is an optional caller-owned depth channel.
- `FishPerception`: caller-supplied underwater/visibility/occlusion/noise and opaque lure tags drive interest. Explicit species threat roles add local avoidance without changing stock or rewards.
- `SchoolSteering`: computes separation/alignment/cohesion from a stable snapshot. `SelectCandidates` preserves the host-selected winner and invites nearby fish with a large-body cap.
- `BaitEncounter`: airborne → approaching → inspection → real mouth contact/nibble → ready-to-hook. A slow neighbour cannot hold a reachable encounter forever; an unreachable hook times out without granting a catch.
- `FishFight`: continuous warned bursts, fatigue/recovery, smoothed pull, line load and overload. The host chooses this continuous result authority or an optional higher-level QTE; do not grant two outcomes for one fish.

This package contains our implementation. Reference-game metadata/control-flow research remains outside the package. No reference-game code, sprites, animation, audio, data assets or tuned values are shipped.

## Host responsibilities

Keep species/food IDs, rarity rewards and stock selection in the game adapter. Supply fish bounds and corrected mouth anchors, an external gameplay delta, water-landing/contact observations, reel/slack input and the direction to the rod. Render snapshots and apply impulses through the host's own physics, line and animation systems. Pauses call with zero delta; cancellation resets owned state. Read snapshots without advancing a second clock.

Keep fish components local to the pond lifetime. Clear reservations and contacts on room exit/pool return. No runtime singleton or static mutable state exists.

## Consume after publication

Use the official Git UPM source, pinned to the tested commit. `file:` is only for temporary local verification; no local-path production reference is supplied by this candidate. The package currently has no other ZeroEngine package dependencies. Existing `ZeroEngine.Qte` integrations can remain in a host adapter.

## Verification

`Tests/Editor/FishingCoreTests.cs` contains synthetic behavior regressions. Add the package ID to `testables` only in the verification project's manifest. It uses the existing Unity Test Framework.

For the same pure-core cases without an Editor:

```powershell
pwsh -NoProfile -File ./Tools~/Test-FishingCore.ps1
```

The portable runner uses .NET 10 and NUnit 3; it is not a claim of Unity import, PlayMode, game feel or player-device performance. Unity/package and consumer-adapter results are recorded separately.
