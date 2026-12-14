# ZeroEngine Preview

## Read-only session card

In an Editor assembly reference ZeroEngine.Preview.Editor and call PreviewSessionView.Build(declaration)
with the existing descriptor. It takes a snapshot, checks registered metadata and shows session state
and the production default. It never scans project assets, locates providers, registers a gate, or writes
a setting. Rebuild it after an explicit session change. To see it in the three-package trial, open
Tools → ZeroEngine → Inspector → 开始使用. Runtime builds do not include the card.

Portable control of default-off declarative feature gates, development previews and build-isolation audits. Runtime code contains no project types or player-storage APIs. The Editor panel is an adapter-driven view hosted by ZeroEngine Editor UI.

## Declarative feature gates (trunk-based staged delivery)

Every new feature, prototype or major rework starts **default-off** behind an independent feature gate so teams can commit small, compilable slices directly to `/main` without hoarding thousands of local pending files or contending on a single central registry file:

- `FeatureReleaseStage`:
  - `InDevelopment` (default): active staged development; hard-locked off in Release Player builds, opt-in per Editor preview session.
  - `DisabledByDefault`: ready/soaking dark-launch gate; stays off by default until explicitly promoted.
  - `Released`: explicitly promoted to production (`ProductionEnabled == true`), retained until temporary preview hooks are removed per `PreviewAdoptionPlan`.
- Declare each gate inside its own feature file or folder (zero shared-file merge conflicts):
  - `[FeatureGate(id, title, stage, DevelopmentAssetRoots = ...)]` on a feature type or static field,
  - `IFeatureGateProvider` for strongly-typed multi-gate modules, or
  - `FeatureGateAsset` (`Create > ZeroEngine > Preview > Feature Gate`) stored inside the feature's isolated folder.
- `FeatureGateRuntime.IsEnabled(id)` is fail-closed (`false` when unregistered, without mutating runtime defaults). `FeatureGateRuntime.Gate(descriptor)` and `FeatureGateRuntime.CreateToggleRegistration(descriptor)` share the same underlying `PreviewRuntime.Feature` toggle and session-reset semantics.
- `FeatureGateDiscovery.DiscoverAll()` discovers attributes, providers and `FeatureGateAsset` assets via `TypeCache` / `AssetDatabase` (skipping test assemblies by default) and `BuildRegistrations(...)` merges them cleanly with custom host `PreviewRegistration` adapters (such as parameterized `Selection` previews).
- `FeatureGateIsolationAudit.Evaluate(descriptors, shippedPaths)` and `FeatureGateBuildGuard.EvaluateCurrentBuild(...)` verify read-only that unreleased gates (`Stage != Released`) never leak declared `DevelopmentAssetRoots` into enabled `EditorBuildSettings.scenes`, `Resources/`, or caller-supplied Addressables/build paths. Call `FeatureGateBuildGuard.AssertClean(report)` in build preprocessors or CI checks.

## Preview controller and adapters

Each `PreviewRegistration` combines one stable `PreviewDefinition` and one `IPreviewAdapter`. Definitions distinguish toggles, parameterized selections and informational entry points. A `PreviewController` validates requests, rejects production mutations, serializes pending operations and resets adapters on failure. `PreviewEditorLifetime` ends project operations before PlayMode exit and assembly reload. Supply its `IsTransitioning` to the host context so entering and leaving PlayMode both reject new mutations. Lifecycle reset on world teardown can differ from a live-session failure/disposal reset; the latter should restore any replaced runtime selection. Adapters restore only state and resources they own; reset must be idempotent. A reset while an async start is pending blocks replacement starts until that original operation completes and is cleaned.

`PreviewRuntime.Feature(id, productionEnabled)` supplies an explicit production default and an Editor-only session override. Defaults remain authoritative in Player. Runtime subsystem registration clears session overrides and event listeners for fast Play; hosts rebind their listeners after entering Play. Project wrappers should expose primitive values so consumers need not acquire an Editor dependency.

`PreviewControlsPanel` reads the same registrations used by command adapters, rendering a top-level read-only `FeatureGateInventory` summary strip (counts of `InDevelopment`, `DisabledByDefault`, `Released`, session-active gates and legacy previews) with one-click stage/group filter pills, live search, and a responsive master-detail split (scrollable status-badged feature list on the left; release stage, declared `DevelopmentAssetRoots`, controls and adoption plan on the right). `PreviewController.SummarizeFeatureGates()` and `ExecuteAsync("status", "all")` surface the same read-only counts for console and CI queries. Selection previews require a unique candidate ID; merely viewing or querying never selects candidates, writes preferences or edits production content. A host may offer an explicit Dashboard-only startup preference through its adapter. That preference is separate from Console/session overrides and player saves.

The panel derives any number of preview groups from `PreviewDefinition.Group`. A host may use names such as `开发中`, `正式版` or `下个版本` to organize a development batch and pass an initial group to `PreviewControlsPanel(controller, initialGroup)`. Filtering keeps the original controller, adapters and independent feature controls; it never starts a group or changes release status. Use the content registry for actual version targets and release evidence.

Development progress, target version, actual release and production activation remain separate. Use the existing Development Content package for the content registry and version plan. `PreviewAdoptionPlan` reports each feature's release stage, production binding, permanent resources, development-only integration and required checks. It does not adopt a feature, change a release status or delete arbitrary source files. An unregistered binding is reported as incomplete, never inferred from a `Preview` filename.

Preview IDs are stable, lowercase identifiers; `all` is reserved for read-only group queries. Undefined capability values are rejected at declaration. Controllers and adapters run on the Unity main thread. Async adapters must bound their work and settle pending tasks during reset; the controller fences late completions instead of starting an overlapping replacement.

## Host integration

1. Declare per-feature gates inside each feature's own file (`[FeatureGate]`, `IFeatureGateProvider` or `FeatureGateAsset`), keeping unreleased assets under isolated `DevelopmentAssetRoots`.
2. Merge `FeatureGateDiscovery.DiscoverAll()` with any project-specific custom adapters via `FeatureGateDiscovery.BuildRegistrations(...)` in the host composition root.
3. Supply an honest development/play/transition context and attach one `PreviewEditorLifetime` to the controller.
4. Run `FeatureGateBuildGuard.EvaluateCurrentBuild(...)` in build preprocessors / CI to catch leaked unreleased development assets early.
5. Declare adoption/cleanup boundaries before promoting a gate from `InDevelopment` / `DisabledByDefault` to `Released`. Finish candidate validation and target-specific runtime checks before changing production references.

Package tests use synthetic adapters and in-memory assets; they cover identity, invalid queries, production rejection, candidate selection, async reset races, failed starts, cleanup failures, declarative discovery, fail-closed defaults, build isolation leak checks and read-only adoption reports. They never edit project/user configuration.

## Installation

Consumers should install via ZE Registry or signed ZE Archives (or pin `https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.preview#<tested-commit>` for legacy Git consumers), and declare its Editor UI dependency explicitly. A local `file:` dependency is for temporary validation only.

To run package tests, include `com.zerogamestudio.zeroengine.preview` in the consumer manifest's `testables` array and run `ZeroEngine.Preview.Tests.PreviewContractTests` and `ZeroEngine.Preview.Tests.FeatureGateContractTests`. See [Unity package testing](https://docs.unity3d.com/cn/current/Manual/cus-tests.html).

## Inspect a session / 只读预览清单

FeatureGateInventory.Summarize returns an observation. WasEnabled(id),
the session total and FormatClosedList use the captured state in the
summarizer, even if someone changes a switch later. Take another snapshot
for a live answer. The legacy three-argument constructor keeps its supplied
count. An observed session override grants no production change.

预览面板保留原有启用和重置规则。窄窗切换到下拉筛选，分组不再挤压搜索框。
自动化可读取清单说明范围，禁止把本次会话已开启当作生产已开放。
