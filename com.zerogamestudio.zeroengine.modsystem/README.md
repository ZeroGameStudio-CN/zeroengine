# ZeroEngine ModSystem

ZeroEngine ModSystem provides project-neutral mod discovery, manifest reading, path safety, source registration, management projection, and safe importer orchestration.

Source discovery for production startup uses `IAsyncModSource` and
`ModLoadOrchestrator.LoadFromSourcesAsync`. Enabled sources start together and are
bounded by `ModLoadOptions.SourceQueryTimeout` (30 seconds by default). Results are
processed in source registration/input order and folder ordinal order, so callback
completion order cannot change load order. Timeout, cancellation, source failures, and
dependency import failures are reported with stable `ModLoadIssue.ReasonCode` values.

The callback member on `IModSource` and synchronous orchestrator methods are retained as
obsolete compatibility APIs for one package cycle. New integrations must implement
`IAsyncModSource`; projects must not use a later hot reload to compensate for incomplete
startup discovery.

## Assemblies

- `ZeroEngine.ModSystem`: neutral contracts for mod manifests, source discovery, safe path resolution, management projection/activation, and core loader orchestration with project-provided importers.
- `ZeroEngine.ModSystem.Steam`: optional, explicitly composed Steam Workshop client/source. It requires a project publish policy, a caller-supplied source ID and manifest filename, and never auto-registers itself.

- `ZeroEngine.ModSystem.UI`: optional runtime uGUI 2.x and TextMeshPro menu for add-ons and mods. The UI assembly is compiled only with uGUI installed.

## In-game content menu

Create a `ContentMenuView` under an owned modal `RectTransform`. Pass a `ContentMenuTheme` with the project font, palette and optional wash/hairline textures. Set `Embedded` to fit a 1280 x 636 content surface inside a host-driven device or use the standalone backdrop. The template supplies the tabs, scrolling rows, details, action controls, keyboard navigation and focus. The host can pass existing footer buttons and should forward Cancel to its own modal close route.

Call `Bind(snapshot, labels, focus: true)` on open and bind a new snapshot on availability or preference changes. Items carry stable IDs scoped by page. Use `ModManagementService.BuildSnapshot()` for mods. The host supplies DLC display state through its own entitlement provider and owns all textures, localization, catalog navigation and persistence. Only expose pages permitted by host policy. Keep activation distinct from DLC ownership and recheck permissions and IDs when processing each command. A failed preference write should refresh from the last confirmed state. Never reload content while viewing the menu.

Close by hiding the modal. Dispose the view when its host is retired. This optional assembly has no Steam SDK or gameplay assembly dependency.

## Legacy compatibility

The neutral package has no Editor UI or gameplay sibling dependency. Install the
legacy bundle separately when its older authoring/runtime integration is needed.

The older `$type` parser, singleton loader, hot reload, Lua hooks and legacy
editor tools have a single owner in the legacy `com.zerogamestudio.zeroengine`
bundle (3.0.0 or later), under `ZeroEngine.ModSystem.Legacy` and
`ZeroEngine.ModSystem.Editor`. Install that bundle only when those compatibility
APIs are required. This package no longer ships a second copy of those assets or
requires the `ZEROENGINE_MODSYSTEM_LEGACY` project define.

`ModManifest` belongs to this package. Its existing serialized fields and GUID
are retained, including the legacy name, version and content-path fields.

## Project Responsibilities

Projects own their content semantics. A project adapter decides how manifest-declared files map to cards, skills, weapons, quests, TCE graph IDs, localization tables, or runtime config.

ModSystem must not know project-specific concepts such as POB cards, weapons, buffs, rooms, save data, or text tables.

Projects implement `IModActivationStore` with atomic persistence: a `PersistenceFailed`
result must leave `DisabledModIds` unchanged. `ModManagementService` rebuilds read-only
snapshots only from the final startup report and that persisted store. Runtime source
changes set `IExternalModChangeSignal.RestartRequired`; they never hot-load content.

Steam publishing always requires an explicit `WorkshopVisibility` and an
`IModPublishPolicy`. A missing policy rejects every visibility. The adapter obtains its
App ID from Steam runtime or explicit constructor configuration and contains no project
App ID or project gate.


## Consolidation dependency correction

The 0.4.0 consolidation candidate explicitly declares Unity's built-in
JSON Serialize module (`com.unity.modules.jsonserialize`) for this package's
direct `JsonUtility` calls. Consumers no longer need an unrelated installed
package to supply that module. This candidate is not a published release.
