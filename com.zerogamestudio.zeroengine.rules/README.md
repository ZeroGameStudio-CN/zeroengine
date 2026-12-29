# ZeroEngine Rules

Consolidated rules and simulation suite: Formula, TCE, Clock, Festival, and Director.

## 1.3.0 · Native synchronous zero-allocation TCE protocol

- Additive, 100% backward-compatible with `1.2.x` sealed contexts, public constructors, `ITceTrigger`/`ITceCondition`/`ITceEffect`, and `SerializeReference` identities.
- Adds stack-only `readonly ref struct` views and scopes (`TceEventView`, `TceEventView<TFacts>`, `TceExecutionScope`, `TceExecutionScope<TFacts>`), `TceCheckResult`, optional sync interfaces (`ITceViewTrigger`, `ITceViewCondition`, `ITceViewCondition<TFacts>`, `ITceSyncEffect`, `ITceSyncEffect<TFacts>`, `ITceViewExecutionAcceptedObserver`, `ITceViewExecutionObserver`), install-time `TceDispatchPlan`, and single-shot lazy `Materialize()` preserving exact `Id`/`RootId`/`CauseId`/`ParentExecutionId` without re-evaluating earlier conditions.
- Upgrades built-in TCE conditions (`CooldownCondition`, `ChanceCondition`, `ExecutionCountCondition`, `FlagCondition`, `NumericSourceCondition`) and `DebugLogEffect` to the zero-allocation view/sync path, removes LINQ from `TceRuntime.Install` via stable stack-indexed sorting, caches `TceExecutionContext` commit deferral delegates, and avoids temporary list allocation for 0/1-entry `TceContributionBatch.Complete`.
- **Non-pooling invariant & verification**: Publicly exposed mutable contexts (`TceEventContext`, `TceExecutionContext`) are intentionally never pooled so retained references/async continuations cannot alias; achieve 0 B hot paths through `TceEventView`/`TceExecutionScope` and verify with calibrated `ZeroEngine.Testing.Allocations.AllocationAssert.Zero`.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.formula -->

# ZeroEngine Formula

Reusable step-based formula evaluation for Unity projects.

This package provides a small formula runtime, structured diagnostics, provider
extension points, integer rounding helpers, an asset scanner, and a simple
Editor workbench. It intentionally does not include project-specific stat,
resource, buff, player, or scene providers.

## Installation

Install from the ZeroEngine repository with Unity Package Manager:

```json
"com.zerogamestudio.zeroengine.formula": "https://github.com/liuzqk/zeroengine.git?path=com.zerogamestudio.zeroengine.formula#<commit>"
```

Version 0.6.0 requires a direct pin for `com.zerogamestudio.zeroengine.editor-ui@1.4.0` at the same commit. Git UPM dependencies do not resolve same-repository sibling packages transitively. Use a pinned commit for production projects.

Formula Catalog and Formula Workbench are available as lazy workspace panels in `ZGS/工作台`; the compatibility window still shares `公式工作台` and `公式目录` pages. Fixed labels and actionable-control tooltips are Simplified Chinese; the original public open methods remain compatible.

## Runtime Formula

Use `FormulaRuntimeDefinition` when a formula is assembled by code:

```csharp
using ZeroEngine.Formula;

var formula = new FormulaRuntimeDefinition(
    "damage-bonus",
    10f,
    new[]
    {
        FormulaStep.Create(FormulaOperationType.Add, FormulaValueSource.Constant(5f)),
        FormulaStep.Create(FormulaOperationType.MultiplyFactor, FormulaValueSource.Constant(0.2f)),
    });

var success = FormulaEvaluator.TryEvaluate(
    formula,
    FormulaDictionaryEvaluationContext.Empty,
    FormulaProviderRegistry.Empty,
    out var value,
    out var report);
```

`value` is the evaluated result. `report` contains step traces and diagnostics.

## Injected Random Values

Random formula steps are explicit and require an injected source:

```csharp
var formula = new FormulaRuntimeDefinition(
    "random-reward",
    1f,
    new[]
    {
        FormulaStep.Create(
            FormulaOperationType.Multiply,
            FormulaValueSource.RandomInteger(10, 20)),
    });

var randomSource = new SystemFormulaRandomSource(new System.Random(1234));
FormulaEvaluator.TryEvaluate(
    formula,
    FormulaDictionaryEvaluationContext.Empty,
    FormulaProviderRegistry.Empty,
    randomSource,
    out var value,
    out var report);
```

Integer ranges include both bounds. `SystemFormulaRandomSource` maps `[a, b]`
to `System.Random.Next(a, b + 1)` and consumes one call when `a == b`.
Random formulas fail with a diagnostic when no source is supplied; they never
fall back to global Unity random state. Editor previews and scans use a fixed
seed for repeatable results.

## Provider Example

Projects own their provider ids and provider behavior:

```csharp
using ZeroEngine.Formula;

public sealed class LevelProvider : IFormulaValueProvider
{
    public string Id => "player.level";

    public bool TryGetValue(
        FormulaProviderRequest request,
        IFormulaEvaluationContext context,
        out float value,
        FormulaDiagnosticSink diagnostics)
    {
        value = context.TryGetValue("level", out var level) ? level : 1f;
        return true;
    }
}

var registry = new FormulaProviderRegistry();
registry.Register(new LevelProvider());

var context = FormulaDictionaryEvaluationContext.Empty;
context.SetValue("level", 12f);
```

Formula steps can then use:

```csharp
FormulaValueSource.Provider("player.level")
```

## Formula Assets

Create designer-authored assets through:

```text
Assets/Create/ZeroEngine/Data and Graphs/Formula/Formula Asset
```

Then evaluate the asset with `FormulaEvaluator.TryEvaluate`.

## Editor Tools

Open `ZGS > 工作台`, then use:

```text
内容创作 > 公式中心 > 目录
内容创作 > 公式中心 > 工作台
检查与调试 > 扫描公式资源（高级工具）
```

The scanner evaluates formula assets with an empty provider registry and reports
missing providers, invalid nested formulas, non-finite results, and other
structural issues.

The catalog window lists formula assets for the active profile, combines scan
issues with reference counts and catalog metadata, filters common governance
states, opens the shared Workbench, and can generate missing draft catalog
entries without changing formula math.

## Governance Tools

Project editor profiles can declare:

- a Formula Catalog asset path
- reference roots to scan for formula GUID usage
- excluded roots such as `Library`, `Temp`, or generated output

The editor package includes reusable governance primitives:

- `FormulaCatalogEntry` and `FormulaCatalogLookup` for content metadata
- `FormulaReferenceIndexer` for deterministic GUID reference matches
- `FormulaAssetScanReportExporter` for JSON and Markdown reports
- `FormulaRenamePlanner` for safe rename dry-runs before touching assets
- `FormulaWorkbenchWindow` / Formula Studio for profile-driven catalog review and formula previews

`FormulaCatalogWindow` remains only as a deprecated compatibility facade; supported callers should use `FormulaWorkbenchWindow.OpenCatalogWithProfile`.

These APIs are editor-only and do not change runtime formula evaluation.

## Debugging Workflows

Profiles can set `PlayModePreview` to evaluate the Inspector with live game data.
After the first preview, the Inspector refreshes while Play Mode is active.
Return `null` until the runtime context is ready. Enter sample values in the
Edit Mode Inspector or compare scenarios in the Workbench.

Formula preview debugging can be automated with:

- `FormulaPreviewCase` for named sets of preview input values
- `FormulaRuntimeSnapshot` for captured runtime context values
- `FormulaPreviewRunner` for evaluating multiple cases with one formula/profile
- `FormulaPreviewReportExporter` for JSON and Markdown summaries
- `FormulaPreviewCaseAsset` for designer-authored reusable sample inputs
- `FormulaCurvePreview` for x-axis sweep previews over one input key
- `FormulaWorkbenchSession` for Workbench batch preview and report export

These reports are designed for Workbench UI, CI artifacts, and agent-assisted
formula configuration.

## CI And Migration

Batchmode scanner entry:

```text
-executeMethod ZeroEngine.Formula.Editor.FormulaScannerCli.Run
```

Formula CLI flags:

```text
-formulaProfile <profileId>
-formulaReportJson <path>
-formulaReportMarkdown <path>
-formulaFailOnWarning
-formulaFailOnMissingCatalog
```

The CLI exits with `1` for scan errors, `2` for warnings when strict warning
mode is enabled, and `3` for missing catalog warnings when that gate is enabled.

Editor-only migration helpers support deterministic dry-run/apply for provider
id renames and parameter key renames. `FormulaMigrationReportExporter` emits
JSON and Markdown summaries for agent review.

## Package Boundary

Runtime code must stay free of project-specific dependencies:

- no `POB` namespace references
- no Odin/Sirenix references
- no `UnityEditor` references

Project integrations should live in project-specific packages or assemblies and
adapt their game data into `IFormulaValueProvider` implementations.

## ZeroEngine Dashboard

The optional Dashboard discovers Formula Catalog, Formula Workbench, and the read-only asset scan through the schema v2 descriptor and invokes this package's typed provider. This package does not depend on Dashboard.


## Consolidation dependency correction

The 0.6.1 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.tce -->

# ZeroEngine TCE

ZeroEngine TCE provides a generic Trigger -> Condition -> Effect runtime for gameplay rules. It is intended for abilities, equipment effects, card effects, passives, relics, and other rules that can be expressed as project-owned triggers, conditions, and effects.

## Boundary

Runtime code in this package must not reference:

- `POB.*`
- Odin / Sirenix
- DOTween
- Unity Input System
- MoreMountains Feedbacks
- PixelCrushers
- weapon, projectile, buff, room, inventory, card, save, session, or player-specific game domains

Game-specific projects should connect to the package through adapter assemblies. Project adapters own domain vocabulary, concrete resource systems, stat systems, event buses, and gameplay effects.

This package is synchronous. Delayed trigger scheduling belongs in a project scheduler adapter after the owning game can route callbacks through its gameplay clock.

## Scoped stat effects

**Lock Current Stat** supports fixed, upper-bound, lower-bound, and decrease-only modes. In
decrease-only mode, ordinary increases are blocked and explicit restoration is capped by the configured
value. **Redirect Stat Gain** lets each channel select increases, decreases, or both. The current
channel can exclude explicit restoration. The maximum channel can include modifiers already
present when the effect starts. A host supporting these options implements `ITceStatRuleOptionsTarget`
or supplies the extended `TceStatRuleBinding` delegates. A recipient exposes
`ITceStatRuleTarget` on its actor or native object. With ZeroEngine.Data 2.4.0, construct the
actor's binding with `new TceStatRuleBinding(stats.LockCurrent, stats.RedirectGain)` and call
`EndLifetime()` when the recipient despawns. Each effect installs once per recipient and releases
its own lease on uninstall. Version 0.4.1 adds the `Both` channel for redirects that share a source,
destination, and multiplier. One effect installs and releases both channels together. Use separate
effects for different destinations or multipliers. Stat IDs and resource-specific rules belong to
the actor adapter.

## Install

Use the package through Unity Package Manager as a package under:

Version 0.2.1 also requires a direct Git pin for `com.zerogamestudio.zeroengine.editor-ui@1.3.0` at the same ZeroEngine commit. It localizes Dashboard labels, tooltips, and the write confirmation to Simplified Chinese without changing menu paths. Git UPM dependencies do not resolve same-repository sibling packages transitively.

```text
Packages/com.zerogamestudio.zeroengine.tce
```

Downstream projects should pin a committed ZeroEngine package hash when consuming it through Git.

## Quick Start

```csharp
var graph = new TceGraph();
graph.AddTrigger(new OnInstallTriggerData());
graph.AddCondition(new NumericSourceConditionData
{
    RequiredValue = 1f,
    Comparison = TceComparison.GreaterThanOrEqualTo
});
graph.AddEffect(new DebugLogEffectData { Message = "accepted" });

var runtime = new TceRuntime();
runtime.Install(new NumericValueSource(1f), actor, graph);
```

The project supplies `ITceActor` and, when needed, `ITceClock`. If no clock is provided, `TceRuntime` uses `TceActorClock` and reads `actor.DomainTime`.

## Adapter Contract Smoke Test

Project adapter EditMode tests can reference `ZeroEngine.TCE.EditorTesting`, implement `ITceAdapterContractFixture`, and call:

```csharp
TceAdapterContractAssertions.AssertCoreAdapterContract(fixture);
```

This verifies the adapter's actor liveness, controllable clock behavior, runtime execution, dead-target blocking, and uninstall cleanup.

## Graph Validation

Use `TceGraphValidator.Validate(graph)` before saving or executing authored content. The validator reports structured `TceValidationIssue` values for missing triggers, missing effects, null component data, runtime type mismatches, invalid enum values, and component-specific field errors.

## Generic Components

### Host-owned execution state (0.3.0)

`ExecutionCountConditionData.StateKey` optionally binds the accepted count to an
`ITceStateSource` on the install source or actor. Its `ITceStateStore` exposes
runtime numbers/text only. The host owns stable identities, reset scope, capture,
restore and storage; TCE never calls a save API or depends on a Buff implementation.
An empty key keeps the existing installation-local counter. A nonempty key without
a state source fails explicitly. Accepted executions consume after all conditions
pass and before effects, including synchronous reentry; reinstalling does not reset
host-owned state. Future host adapters may back that contract with Buff state.

- `OnInstallTrigger`
- `NumericSourceCondition`
- `CooldownCondition`
- `ExecutionCountCondition`
- `FlagCondition`
- `ChanceCondition`
- `DebugLogEffect`

These components are intentionally small and project-agnostic. Add project-specific triggers, conditions, and effects in adapter packages.

## Component Catalog

The generated catalog lives at:

```text
Documentation~/component-catalog.md
```

Regenerate it from Unity by opening `ZGS > 工作台 > 数据与本地化`, enabling `高级工具`, and running:

```text
重新生成组件目录
```

Every concrete runtime component data type must declare `TceComponentDocAttribute`, and catalog determinism is covered by package tests.

## Samples

Import `Samples~/MinimalGraph` from Package Manager. Add `MinimalTceGraphExample` to an empty GameObject, enter Play Mode, and confirm the configured debug log message is emitted.

Import `Samples~/AuthoringMvp` for the package-manager guide that walks through creating a `TceGraphAsset`, editing it in the graph editor, validating it, and running the generic preview.

## Graph Assets

Create `TceGraphAsset` from `Assets > Create > ZeroEngine > Data and Graphs > TCE > Graph Asset`.
Graph assets store a runtime `TceGraph` and can be executed by `TceRuntime`.

## Graph Editor

Open `ZGS > 工作台 > 内容创作 > TCE 图编辑器` with a `TceGraphAsset` selected. The MVP
editor exposes Trigger, Condition, and Effect lanes, catalog-backed component
creation, validation, saving, and a generic preview route.

## P5 Adapter Boundary

P5 should implement actor, clock, adapter contract tests, and project-specific
bridge components only. It should not duplicate graph assets, catalog,
validation, or editor tooling.

## ZeroEngine Dashboard

The optional Dashboard discovers the graph editor and component-catalog generator through the schema v2 descriptor and invokes this package's typed provider. This package does not depend on Dashboard.

## Explicit execution contexts

`TceInstallationContext`, `TceEventContext` and `TceExecutionContext` separate an installed binding, captured event facts and one execution. Pass execution contexts explicitly across conditions, effects, async continuations and child rules. Each execution owns its transient values and commit notifications; completing or canceling a frame prevents new contributions. Events retain event/root/cause IDs, separate subject/target/instigator/emitter references and captured position/direction.

Admission costs use `TryReserveResource(owner, key, amount, available, consume)`: reservation never spends the resource, and requests for the same captured owner/key share a total. After every condition accepts, call `TryCommit(commitState)`; it rechecks all totals before any payment, applies the adapter's non-rejecting synchronous payments and ordinary state commits, then publishes deferred callbacks. A refused admission completes its context without committing. Availability callbacks must be pure, and payment adapters must defer lifecycle/event callbacks through the supplied sink so one payment cannot invalidate a later payment halfway through the batch. `Commit()` remains the throwing convenience for callers that do not expect resource refusal. Buff definitions, actual layer mutations and save policy remain host responsibilities.

Adapters implement `ITceObjectLifetime`. `TceObjectRef` compares identity, activation and world before resolving a native object. Identity validity and active/living policy are separate: the effect decides whether an inactive or dying object supports its operation. Never reconstruct a retained reference from a pooled object's new activation.

`TceAbilityGrantRegistry` shares an installed child among source owners and releases only the retiring source. It has no duration or charge counter; the host Buff/state system owns those. `TceEffectScope` owns replaceable per-recipient contributions. `TceContributionBatch` selects the strongest contribution in each group and closes before dispatch. `TceAreaGeometry` supplies circle/box segment clipping without a project physics dependency. `ITceVisualTargetReceiver` is an optional explicit target injection point for feedback adapters; it does not spawn or own visuals.

POB consumes these contracts from its existing AbilityHandler and supplies Core/projectile identity, Buff, motion, damage and resource adapters. No POB types or save backend are introduced into this package. The generic graph runtime and its host-owned `ITceStateStore` remain independently usable.

Grant installation reserves its receiver/definition/slot before invoking host code. Reentrant installation of that same key is refused; revocation, receiver recycling or clearing during installation releases the returned child instead of retaining an orphan. Clearing rejects grants from retiring children and attempts every disposal before reporting aggregated errors. Host adapters bind receiver-end events (including object-pool return) and keep the existing ability installer/uninstaller; the registry adds no projectile implementation, MonoBehaviour or duration timer.

Version `0.5.1` guards `TceRuntime.Install` and `Uninstall` against reentrant uninstall/reinstall during component lifecycle and trigger callbacks: each installation reserves an immutable generation handle before releasing the previous binding, skips superseded steps, unsubscribes stale trigger handlers, and aggregates cleanup exceptions when initialization fails.

## Installation Lifetime Snapshot & Optional Bridges (0.6.0)

- `ZeroEngine.TCE` remains zero-dependency (`references: []`) and adds `TceLifetimeSnapshot` (`IsActive`, `HasFiniteDuration`, `RemainingDuration`, `TotalDuration`, `Generation`, `Revision`) plus `ITceLifetimeProvider`. `TceInstallationContext`, `TceExecutionContext`, `TceComponentContext`, and `TceRuntime.Install` preserve all legacy overloads while accepting an explicit per-installation `ITceLifetimeProvider`. TCE reads snapshots without advancing host clocks.
- Optional condition-gated bridge assemblies (activated via `versionDefines` + `defineConstraints` without adding hard `package.json` dependencies):
  - `ZeroEngine.TCE.Data` (`com.zerogamestudio.zeroengine.data >= 2.8.0`, `ZE_TCE_HAS_DATA`): `BuffLifetimeProvider` (adapts `BuffHandler` to `ITceLifetimeProvider`, including sequential `RemoveOneStack` remaining calculation) and `TceStatRuleTargetAdapter` (adapts `Stats` to `ITceStatRuleOptionsTarget` with idempotent disposal).
  - `ZeroEngine.TCE.Timing` (`com.zerogamestudio.zeroengine.core >= 2.9.0`, `ZE_TCE_HAS_CORE`): `TceTimeScaleScope` (atomic multi-domain freeze/scale lease ownership with rollback on partial failure, detach-before-release safety, and `TceEffectScope` binding).

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.clock -->

# ZeroEngine Clock

Use one `IUtcClock` per application for real-world dates, reset windows and scheduled activities. The core assembly has no Unity references. The optional Unity adapter uses the built-in web request module. No game SDK, calendar, persistence framework, scene object or default server is required.

## Reading time

```csharp
using ZeroEngine.Clock;

// Inject a non-blocking SDK read. Return null when there is no server sample.
var clock = new TrustedUtcClock(platformUtc: ReadPlatformUtc, store: anchorStore);
var now = clock.UtcNow;
var reading = clock.GetReading();
if (clock.TryGetVerifiedUtc(out var utc)) ShowServerDate(utc);
```

Use the owning thread. The pure C# clock never starts a network request. Platform polling defaults to once a minute. Call `RefreshPlatform()` after reconnecting if no transport adapter is installed. A valid source establishes a UTC sample advanced by elapsed time. The default timer uses Stopwatch. On platforms where that timer pauses during sleep, supply an elapsed-time source that includes suspend time, e.g. `() => TimeSpan.FromSeconds(UnityEngine.Time.realtimeSinceStartupAsDouble)`. Use a monotonic game timer for cooldowns and animation.

| Reading | Typical consumer |
| --- | --- |
| Verified platform or HTTPS sample | Shared calendar, weekly cycle and time display |
| Unverified local time or expired estimate | Offline decoration or play allowed by the game |
| Suspicious reading | Skip date-based unlocks and wait for calibration |

`UtcReading.Source`, `Trust`, and `Reason` distinguish the paths. UTC samples expire after 24 hours by default. An expired estimate continues to advance without verified status. An offline cold start uses the device. A rollback against a persisted high-water mark or a device jump beyond the default ten-minute tolerance is suspicious. A real calibration can repair a future watermark. Local records never confer verified status on restart. Use server-side entitlement checks for valuable rewards. A client clock cannot prove eligibility or detect all offline edits.

## Unity integration

Create a `UnityUtcSynchronizer` once and share it through `IUtcClock`. The factory uses Unity real time, refreshes on foreground and disposes on quit. Dispose the instance in the owner's reset hook when domain reload is disabled. The package has no scene object, Update loop, predefined service address or account dependency.

```csharp
using ZeroEngine.Clock.Unity;

var time = UnityUtcSynchronizer.ForApplication(
    platformUtc: ReadPlatformUtc, store: anchorStore,
    endpoints: configuredHttpsUrls, requireNoStore: true);

var now = time.UtcNow;
var unixSeconds = time.UnixSeconds;
var cycleDate = await time.ReadUtcAsync();
```

The SDK delegate returns a nullable UTC sample. Return null on failure. Read from Unity's main thread. Reads start a due calibration in the background when the platform is unavailable. Calling `ReadUtcAsync()` waits up to one configured timeout for the first sample while other callers continue reading. Call `TryGetVerifiedUtc` for a decision requiring fresh time. Hosts already managing their own lifecycle can construct the adapter with a `TrustedUtcClock` and call `Resume` on focus. `Tick` is optional for applications that want a refresh without consuming a reading.

Configure one or more HTTPS endpoints accepting HEAD. The adapter tries them in order with redirects disabled, one request at a time. The default timeout is three seconds. An invalid Date, nonzero Age, slow reply or HTTP error cannot calibrate the clock. The optional strict policy also requires status 200 and a Cache-Control no-store directive. A fresh platform sample takes priority over any pending response. Successful network syncs are spaced 15 minutes apart under continuous use. A foreground transition can refresh a sample older than one minute. A failed round backs off from 30 seconds to five minutes, including across focus changes. No URLs means no network traffic. For a custom transport validate with `UtcHttpDate.TryRead`, `TryReadUncached`, or `TryReadUnixMilliseconds` and supply the result to `ApplyNetworkUtcCalibration`. Set `CompensateHttpDateRtt = true` on `UnityUtcSynchronizer` when you want validated HTTP `Date` headers compensated once by half of the observed round-trip time (default `false` to preserve raw `Date` semantics).

`UnityUtcSynchronizer.ForApplication` binds one shared monotonic elapsed timer to both `TrustedUtcClock` and network scheduling (Windows uses `GetTickCount64`, Android uses `android.os.SystemClock.elapsedRealtime`, other platforms use `Time.realtimeSinceStartupAsDouble`). Mobile hosts can forward `OnApplicationPause(false)` to `UnityUtcSynchronizer.OnApplicationPause(false)` (deduplicated with focus resume). On a runtime timer fault, the timeline remains continuous while existing verified holdover is invalidated for fresh recalibration.

Implement `IUtcAnchorStore` to persist the whole `UtcAnchor` atomically. The first reading, a corrective synchronization, and subsequent ten-minute checkpoints save the record. Its checksum helps detect corruption. Preserve the configured salt across upgrades. An unreadable record fails conservatively until recalibration. Without a store only the current session is protected.

The application decides calendar boundaries. Keep shared cycles in UTC or a fixed offset. Use local time only for local presentation. Festival 0.2 accepts the same `IUtcClock` via `FestivalRuntime.InitializeWithClock(catalog, time)`. Calendar overrides only affect the view.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.festival -->

# ZeroEngine.Festival

Game-independent festival calendar, priority arbitration, player preference, per-year claim ledger, on-demand standalone prefab mount points, and non-destructive Editor/PlayMode preview.

Requires Unity 6000.6 or later, ZeroEngine Clock 1.1.0 and Editor UI 1.6.0. The shared clock has no dependency on this festival package.

## Architecture

- **`ZeroEngine.Festival` (`Runtime/Core/`, `noEngineReferences: true`)**:
  - `ChineseLunarCalendarTable`: built-in 2020–2060 lunar table (zero reliance on `System.Globalization.ChineseLunisolarCalendar`, safe under IL2CPP stripping).
  - `IFestivalDateRule`: `FixedGregorianRule` (supports year wrap such as Dec 28–Jan 3), `ChineseLunarRule`, `NthWeekdayRule`, or custom host rules.
  - `TrustedFestivalClock` adapts a [shared UTC clock](../com.zerogamestudio.zeroengine.clock/README.md) to the selected calendar timezone. The legacy constructor, local anchor record and offline policies remain available.
  - `FestivalService`: priority arbitration (`PrimaryFestival` + coexisting `ActiveFestivals`), player preference (`Auto` / `Off` / `Force`), isolated debug overrides, `OnChanged` hot-refresh event, and `InspectYear(year)` schedule/conflict inspection.
  - `FestivalClaimLedger`: `PerFestivalYear`, `OnceEver`, and `Daily` claim scopes over host `IFestivalClaimStore`.
- **`ZeroEngine.Festival.Unity` (`Runtime/Unity/`)**:
  - `FestivalCatalogAsset` & `FestivalDefinitionAsset` with typed `ScriptableObject` extensions (`TryGetExtension<T>`), anti-tamper clock policy, and per-festival `RequireVerifiedClock`.
  - `UnityHttpFestivalTimeCalibrator` & `PlayerPrefsFestivalTimeAnchorStore`: zero-scene-object HTTPS `HEAD Date` calibration and default persistent time anchor.
  - `FestivalMountPoint`: mounts standalone decoration prefabs on demand via `IFestivalAssetLoader` (default direct prefab instantiator; hosts can plug in Addressables so off-season decorations keep zero memory footprint).
  - `FestivalActiveToggle`, `FestivalVisualSwap`, `FestivalUnityEventTrigger`, `FestivalEasterEggNode` (with optional `RequireVerifiedClock` guard).
- **`ZeroEngine.Festival.Editor` (`Editor/`)**:
  - Registers **节日氛围与预览** inside `ZGS > 工作台` via `ZeroEngineDashboardModule.json` (schema v2) and a compact SceneView Overlay (`节日预览`).
  - **EditMode non-destructive preview**: spawned mount-point previews carry `HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable`, and pre-save guards (`PrefabStage.prefabSaving`, `EditorSceneManager.sceneSaving`, `AssetModificationProcessor`) restore pristine scene/prefab state before saving.
  - **PlayMode hot-switch**: change active festival or simulated date without restarting PlayMode.

## Host Integration

1. Create a `FestivalCatalogAsset` and add `FestivalDefinitionAsset` entries.
2. Call `FestivalRuntime.Initialize(catalog, clock, preferenceStore, claimStore, assetLoader)` at startup (or drop `FestivalRuntimeHost` into your bootstrap scene for zero-code defaults).
3. Place `FestivalMountPoint` anchors in your hub/rooms and assign standalone prefabs or Addressables keys; attach `FestivalActiveToggle` to existing in-prefab seasonal nodes if any.
4. Optional: implement `IFestivalEditorPreviewHook` and `FestivalEditorExtensions.SetEditorPrefabResolver` in an Editor script so EditMode preview also renders Addressables-only mounts and game-specific lighting.

## Shared time in 0.2

Pass the application clock to the calendar, including when it is backed by the Unity synchronizer.

```csharp
FestivalRuntime.InitializeWithClock(catalog, utcClock, preferenceStore, claimStore, assetLoader);
```

The calendar reads the shared time, applies its timezone and offline policies and observes calibration notifications. It skips its own endpoint list and rejects attempts to calibrate through that shared view. A festival debug date stays scoped to the calendar. For pure C# use `TrustedFestivalClock.FromShared(utcClock, options)`.

To migrate existing festival anchors keep the previous storage keys and the configured salt (default `ZeroEngine.Festival.Clock.v1`). Only the application sets the shared sampling, rollback and freshness policy. Standalone initialization remains supported with the original constructor. The standalone Unity calibrator accepts HTTPS endpoints only and rejects redirects and error-page dates.

## Countdowns and claim safety in 0.3

- **Timezone-aware countdown queries**: `FestivalService` exposes `GetResolvedNow()`, `GetTimeUntilNextCalendarDay()`, `TryGetEndCountdown(...)`, `TryGetPeakCountdown(...)`, and `TryGetNextStartCountdown(...)` returning `FestivalCountdown` with DST-safe `DateTimeOffset` boundaries.
- **Second-level debug preview**: `SetDebugTimeOverride(DateTimeOffset simulatedNow, Func<TimeSpan> monotonicElapsed = null)` simulates exact timestamps (frozen or advancing) without modifying the shared UTC clock, anchors, or player preferences.
- **Midnight scheduling**: `FestivalRuntimeHost` aligns refreshes close to local/fixed-offset midnight and forwards mobile `OnApplicationPause(false)` notifications to `UnityUtcSynchronizer`.
- **Claim safety tightening (intentional behavior change)**: `FestivalClaimLedger` now formats `Daily` keys with `CultureInfo.InvariantCulture` (reading/clearing legacy current-culture keys for upgrade safety), requires storage write acceptance and immediate visibility (`IFestivalCheckedClaimStore.TrySetClaim` + post-write `HasClaim`), and blocks claim writes/resets under forced or debug preview snapshots. `FestivalEasterEggNode` reports `PreviewBlocked` / `ClaimFailed` without firing `OnClaimed`, while repeatable `claimOnce = false` toys retain preview interactivity.

## Remote authority override in 0.4

- **Multiplayer / server-authoritative sync**: `FestivalService` and `FestivalRuntime` expose `SetRemoteAuthoritySnapshot(FestivalSnapshot, bool respectLocalOffPreference = true)`, `ClearRemoteAuthoritySnapshot()`, `IsRemoteAuthorityActive`, and `RemoteAuthoritySnapshot`.
- While a remote authority snapshot is active, local calendar dates, forced preferences, debug overrides, and local countdowns pause in favor of the authoritative snapshot without modifying saved preferences. When `respectLocalOffPreference` is `true`, a local player who opted out via `FestivalPreferenceMode.Off` keeps festive presentation disabled and immediately restores the remote snapshot upon switching back to `Auto`.
- Pairs directly with the optional `ZeroEngine.Multiplayer.Festival` bridge (`FestivalSessionSyncBridge` + `ReplicatedFestivalState`) in `com.zerogamestudio.zeroengine.multiplayer >= 0.13.0` with zero reverse dependency on multiplayer.

---

<!-- Consolidated module: com.zerogamestudio.zeroengine.director -->

# ZeroEngine.Director

Game-independent pure-C# cross-module run director (`ZeroEngine.Director.Core`) and lightweight Editor inspection drawer (`ZeroEngine.Director.Editor`).

## Design Boundaries

- **Unified arbitration, domain execution**: Domain systems (card pools, forging, shops, rooms) remain the sole authority for eligibility, tier probability tables, pity guarantees, RNG streams, and persistence. `ZeroEngine.Director.Core` coordinates *whether* an extra bounded opportunity may be offered, prevents cross-module double-compensation, and records causal traces.
- **No base-rarity tampering**: `DirectorWeightHelper` only adjusts candidate weights *within* an already-selected tier (e.g. `<= 1.25x`), never modifying base tier probabilities `P(r)` or formal pity rules.
- **Pure C# core (`noEngineReferences: true`)**: Zero Unity engine dependencies in `ZeroEngine.Director.Core`, deterministic FNV-1a digests, zero RNG consumption in base arbitration, and causal-sequence replay (`Decide -> Reserve -> Reduce -> Replay`).
- **Default-off & fail-closed**: `DirectorExecutionMode.Disabled` and `ShadowOnly` never mutate production state or allocate reservations. Leaderboard, multiplayer, legacy-save, paid/reroll, fixed-reward, and already-frozen opportunities are rejected deterministically.

## Assemblies

- `ZeroEngine.Director.Core` (`Runtime/Core/`): Contracts, bounded utility scoring, rolling quota windows, built-in `WithinTierAffinityProposer`, `DirectorSession`, and deterministic A/B replay.
- `ZeroEngine.Director.Editor` (`Editor/`): Reusable `DirectorTimelineDrawer` IMGUI helpers for rendering decision timelines and A/B replay diffs inside any Dashboard or EditorWindow.
- `ZeroEngine.Director.Tests.Editor` (`Tests/Editor/`): Core arbitration, replay, receipt idempotency, and non-POB dual-proposer tests.

## Quick Flow

```csharp
var profile = DirectorProfile.CreateDefaultShadow("study.v1");
var session = new DirectorSession(profile);
session.RegisterProposer(new WithinTierAffinityProposer());

DirectorDecisionPlan plan = session.EvaluateOpportunity(snapshot, opportunity);
// In ShadowOnly: plan is recorded in session.Trace; production path stays unchanged.
// In ExecuteBounded: domain calls session.TryReserve(...) -> applies bounded weight once -> reports session.ApplyReceipt(...).
```

## Additions in 1.1.0

- **Post-Upgrade Protection-Window Observer (`ProtectionWindowTracker`)**: Pure-C# read-only tracker for up to 2 subsequent normal battle rooms after a committed runtime upgrade milestone. Filters out restore/mirror/uncommitted events, coalesces pre-combat upgrades, separates upgrade-room remainder from Room 1/Room 2, keeps shops/cutscenes outside battle quota while recording wait distance, and evaluates the 4-step diagnostic chain (`Opportunity -> Trigger -> Gain -> Perception`) without mutating enemy stats or waves.
- **Read-Only Build/Offer Value Advisor (`BuildAdviceEvaluator`)**: Pure-C# evaluator for synergy threshold crossings (main + deduplicated extra series with passive-block detection), side-effect-free ordered stat projections & cap/saturation warnings, and deterministic owned-item mechanic combos. Never consumes RNG or mutates offer weights/rarity/order.
- **Editor Drawer Extensions (`DirectorTimelineDrawer`)**: Added `DrawProtectionWindowSummary(...)` and `DrawBuildAdvicePreview(...)`.

## v1.2.0 — Pure-C# Rooms Core (`ZeroEngine.Rooms.Core`)

- Added engine-independent (`noEngineReferences: true`) deterministic room planner, profile planner, opportunity ledger, relative placement, cyclic continuation, and cold checkpoint archive (`ZeroEngine.Rooms`).
