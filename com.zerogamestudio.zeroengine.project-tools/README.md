# ZeroEngine Project Tools

Consolidated project governance and playtest suite: Development Content, Project Atlas, and Playtest.

---

<!-- Consolidated module: Development Content -->

# ZeroEngine Development Content

Development-content and version planning shared by games, applications and tools.
Development progress, target version and actual user availability remain independent.
The package never enables content, publishes a release, creates execution tasks or
automatically registers assets.

## Install

Use the official Git UPM URL, pinned to a tested commit:

```text
https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.development-content#<tested-commit>
```

Also pin `com.zerogamestudio.zeroengine.editor-ui` to the same commit. The package
requires Editor UI 1.5.0 and `com.unity.nuget.newtonsoft-json` 3.2.1 or later.
Add this package to the consumer manifest's `testables` list to run its tests.

## Ownership and integration

- `ZeroEngine.DevelopmentContent` is a .NET Standard-compatible assembly with no
  Unity references. It owns records, release references, inventory merging,
  validation and guarded JSON storage. Non-Unity adapters can use these sources
  with Newtonsoft.Json without the Editor assembly.
- `ZeroEngine.DevelopmentContent.Editor` supplies an IMGUI workspace panel using
  `ZeroEngine.EditorUI`. It does not depend on Dashboard or any consumer project.
- A project supplies a stable project ID, absolute project root and
  project-relative registry path. Keep records, commands and release evidence
  in that project. An optional inventory adds discoverable trial entrances.

Embed the panel in an existing workspace provider:

```csharp
return new DevelopmentContentPlanPanel(new DevelopmentContentPanelOptions(
    "sample-app", projectRoot, "planning/development-content.json"));
```

For a project with a separate entry catalog, pass an `IDevelopmentContentInventory`
with `Refresh()`, `Entries` and `Error`. Inventory keys are stable bindings and
links are project-relative. Opening the panel reads the registry and optional
inventory. An optional session prefix preserves a migrating adapter's UI state.
By default sessions are isolated by project ID and root.

## Data contract

Schema version 1 stores `projectId`, `currentReleaseId`, `releases` and `records`.
Each record has a stable ID, title, optional inventory binding, stage, target
release, availability, responsible chat, next action, entrance/resource paths,
source revision and release evidence. An empty target means unplanned; `later`
means deferred without a selected release. Changing the current release never
rewrites old targets or marks content released. Internal tools remain outside
the user-release backlog; released and abandoned history stays searchable.

`Previewable` and `DevelopmentOnly` are generic API names. Existing JSON tokens
`Playable` and `EditorOnly` remain the serialized values; both spellings are
accepted on input. Schema 1 preserves project-defined JSON fields on the plan,
each version and each content record. Editing a record through the panel retains
the stored record's extension fields. Shared fields still use the same validation
rules. Future schema versions are refused and released records require actual
release evidence.

Always load before modifying. `DevelopmentContentPlanStore.Save` validates,
checks the loaded byte revision under a path-scoped process mutex and atomically
replaces the full file. Stale saves fail while retaining the caller's draft.
The panel binds session drafts to the registry revision. After a conflicting
update, copy the draft and merge it into the latest record before saving. The
local JSON store is for projects that own their registry file.

## Verification

Package-local EditMode tests cover stable identity, concurrent saves, invalid
schemas, release evidence, version rollover, inventory/orphans, legacy wire
values, non-game projects and read-only panel activation. All writable fixtures
live in OS temporary storage; no consumer registry is edited by tests.

---

<!-- Consolidated module: Playtest -->

# ZeroEngine Playtest

Engine-agnostic `Playtest Protocol v1` reference runtime for Unity 6000.6 or newer.
Pure C# runtime with only `com.unity.nuget.newtonsoft-json` as a dependency (no
`UniTask`, no gameplay AI package, and no `UnityEngine` coupling in the core assembly).

## Responsibilities

- **Protocol v1 DTOs (`PlaytestProtocolV1.cs`)**: `PlayerEvidence`, `PlaytestPlanManifest`,
  `IsolationProof`, `EventHitchWindow`, `PositiveWitness`, `CoverageSummary`,
  `PlaytestRuntimeErrorRecord`, and `PlaytestErrorSummaryEntry`.
- **Session Orchestration (`PlaytestSessionRunner`)**: Executes declarative manifest
  steps sequentially, preserves all failed/inconclusive attempts without masking
  deterministic failures, enforces fail-closed `IIsolationProvider` verification, and
  emits `player-evidence.json` only (final `RunReport` adjudication belongs exclusively
  to the external host after process exit).
- **Low-Allocation Telemetry (`PlaytestTelemetryRecorder`)**: Tracks frame percentiles
  (`p50`/`p95`/`p99`/`max`, `>100/250/500/1000ms`), pre/post ring-buffer event hitch
  windows, synchronous save flush attribution, and real-fidelity shortcut invalidation.
- **Watchdog & Heartbeat (`PlaytestWatchdog`)**: Escalates AI stalls cleanly
  (`Replan` -> `SwitchStrategy` -> `AbortStalled`) while pausing during cutscenes/loads,
  and writes concrete `[Serializable]` `PlaytestHeartbeatRecord` snapshots safe under
  IL2CPP stripping.
- **Deduplicated Error Journal (`PlaytestRuntimeErrorJournal`)**: Thread-safe,
  IL2CPP-safe `runtime-errors.jsonl` writer that groups errors by deterministic
  `(type, message, top-stack-frame)` signatures with step/location attribution,
  preventing single-error update-loop floods from dropping later unique errors.
- **Independent Coverage Denominator (`PlaytestCapabilityRegistry`)**: Compares
  authored game capabilities against registered providers so newly added modes without
  playtest coverage automatically surface as `coverage_missing`.

## Game Adapter Boundary

Each consuming game implements thin adapters over:
- `IIsolationProvider` (code-enforced save/analytics/platform isolation)
- `IScenarioProvider` + `IPlaytestScenario` (legitimate gameplay & UI flows)
- `IScenarioDriver` (game-specific autopilot / turn-based AI / idle controller)
- `IMetricProvider` (steady-state metrics and positive trigger witnesses)

Add `com.zerogamestudio.zeroengine.playtest` to `testables` to run
`ZeroEngine.Playtest.Tests.Editor.PlaytestProtocolAndCoreTests`.

---

<!-- Consolidated module: Project Atlas -->

# ZeroEngine Project Atlas

Project Atlas 1.2 是可选的跨项目项目导航包，提供 Unity Editor 面板与共享模型的离线读取工具。工作台中的“项目功能”只面向项目人员，按消费项目定义的领域和功能说明用途、可完成工作、适用岗位、配置状态和可用入口。程序与 Agent 使用的系统目录、引用覆盖、生成索引和改动合同继续保留在代码、JSON、Markdown 与自动门中，不复制到普通功能界面。

功能工作区保留工作领域、功能列表、功能说明三栏。切换功能时三栏位置和导航滚动保持稳定，详情从当前功能的标题和配置入口开始。窗口变窄时导航栏按可用宽度同步收缩，长标题显示省略号并通过 Tooltip 提供完整名称和说明。三栏在宿主为其保留的局部绘制区域内布局，只有窄于三栏可读下限时才启用横向滚动。

## 功能目录合同

- 根清单固定为 `docs/project/feature-map.json`，片段由根清单从 `docs/project/features/*.json` 显式引用；不支持 glob、绝对路径或 `..`。
- 领域、功能、岗位、能力和可见文案由消费项目拥有；包不包含 P5、POB 或其他项目的功能分类。
- JSON action 只引用稳定 `routeId`。项目通过 Editor-only `IProjectFeatureRouteProvider` 把 route 绑定到 typed workspace route；JSON 不能执行菜单、方法、Shell、URL 或任意反射入口。
- configurable 功能必须有唯一可用配置入口；明确没有配置入口的功能使用 `none` 并说明原因。未知、重复或缺失 route 会 fail closed，但不阻断其他功能浏览。
- 普通加载、搜索、岗位筛选、导航和返回只读。目标 owner panel 自己继续负责 project-write / destructive 确认。

## 项目合同（schema 1；schema 2 见后文）

- 根清单固定为 `docs/architecture/project-atlas.json`。
- 领域碎片固定放在 `docs/architecture/project-atlas/*.json`，由根清单逐项显式引用；不支持 glob、绝对路径或 `..`。
- 确定性投影固定写入 `docs/architecture/system-routing-index.md`。
- 技术目录的加载、搜索和导航只读；生成索引由消费项目自己的受控维护命令调用 `ProjectAtlasProjectWriter`，普通“项目功能”界面不提供写入动作。
- 项目通过 Editor-only 的 resolver 与 coverage provider 接入自己的权威源；包不包含 P5、POB 或其他项目特判。

## 安装

在消费项目中把 Project Atlas、Dashboard 和 editor-ui 直接 pin 到同一个经过验证的 ZeroEngine Git commit。Git UPM 依赖不会为同仓包自动解析全部依赖，因此同仓包应保持一致 pin。

安装后从 `ZGS > 工作台` 打开“项目功能”。面板使用与 Data Manager 一致的“项目领域 → 具体功能 → 功能详情与入口”三栏结构；领域和功能统一使用居中的标准选择按钮，保留明确的底板、边框、悬停与选中反馈，配置状态只在右侧详情中展示，避免把按钮拆成左右信息栏而造成视觉偏斜。岗位说明自动换行；窄窗口通过横向滚动保留三栏，不把领域或功能折叠为下拉。项目尚未创建功能根清单时，面板只显示接入说明，不创建文件；技术目录仍按原 Project Atlas 合同独立验证。

## 安全边界

目录 JSON 不包含菜单、方法、Shell、URL 执行或任意反射入口。所有路径在 resolver 运行前验证为项目根内的相对路径；resolver 异常隔离为诊断，不影响其他引用类型或 Dashboard。

## 1.2 opt-in module sources / headless reading

Existing schema-1 projects keep their explicit sources and tracked output unchanged.
Migrated projects use root schemaVersion 2 with sourceDirectories, for example:

```json
{"schemaVersion":2,"project":{"id":"example","displayName":"Example","summary":"Project","rootAgentRule":"rules.agents"},"sourceDirectories":["docs/architecture/project-atlas/contracts","docs/architecture/project-atlas/modules"],"coverageExclusions":[]}
```

Only *.atlas.json below those exact roots is discovered. Root paths are validated,
links and traversal rejected, files sorted and duplicate definitions fail closed.
Fragments retain schemaVersion 1 and references/systems. They may additionally
contain contributions with unique id, systemId and append-only entryRefs,
structureRefs, verificationRefs and dataFlow arrays. Contributions cannot replace
system ownership or policy. Keep module additions in their own file, not a shared
array; never split by developer/task name.

The schema-2 index is local output: .zeroengine/project-atlas/system-routing-index.md.
Ignore this cache in Git/Plastic. Do not merge it or submit it. Use the command below
to load fresh sources, validate authored structure, atomically refresh output and
print it. A failed read exits nonzero; callers must not fall back to an old index.
Requires .NET SDK 8 or newer; builds use the package's ignored Tools~/bin/obj dirs.
No Unity Editor process is needed. The CLI uses the same C# sources as the Editor.

```text
dotnet run --project <package>/Tools~/Atlas.Cli -- read <absolute-project-root>
dotnet run --project <package>/Tools~/Atlas.Cli -- check <absolute-project-root>
dotnet test <package>/Tools~/Atlas.Tests/Atlas.Tests.csproj
python <package>/Tools~/prepare_migration.py --project <root> --output <new-external-dir>
```

`check` validates authoring only; it does not run consumer resolver/coverage plugins.
Keep full ProjectAtlasCatalogLoader.LoadProject coverage gates in Unity. Rendering
in schema 2 describes authored routes consistently, while live diagnostics remain
in the full graph. LoadAuthoringProject is the shared no-Editor API.

Migration is explicit per project: review the external candidate, switch the root
and sources, update Agent read entrypoints/tests/ignore rules, remove the tracked
projection, and pin the tested released package. A package upgrade alone does not
migrate other projects. See ../../docs/specs/2026-09-25-project-atlas-module-sources.md.


The 1.2.1 consolidation candidate rejects Windows drive-qualified paths on every
host OS, including Linux CI. Project-relative path validation does not depend on
the current machine interpreting a foreign absolute path format.

---

<!-- Sub-assembly: ZeroEngine.Playtest.Numerics (1.1.0) -->

## ZeroEngine.Playtest.Numerics (1.1.0)

Pure-C# (`noEngineReferences: true`, `autoReferenced: false`, zero dependencies) paired experiment and balance numerics sub-assembly under `Runtime/Playtest/Numerics/`:

- **`PairPlan` & `DeterministicRng64`**: Fixed SplitMix64 + Xoshiro256** (`xoshiro256ss.v1`) trial-seed scheduler with `AlternatingAbBa`, `FixedAb`, and `SeededBalanced` arm ordering and stable `PairKey` identity (excluding `CandidateId`). Never touches Unity or game RNG.
- **`PairCollector`**: Enforces finite values, duplicate/missing-arm checks, and platform/content metadata matching while preserving failed/timed-out/died arms in exact denominators.
- **`PairedStats`**: Nonparametric `B - A` median, P10/P90, seed-clustered bootstrap 95% CI, zero-baseline relative-% guard, direction-aware worst/best pair indexing, A/A noise check (`EvaluateNoiseCheck`, default `5%` threshold), and 4-arm synergy interaction delta `Y(AB) - Y(A) - Y(B) + Y(Base)` (`ComputeInteractionDelta`).
- **`PressureBaseline`**: Offline encounter pressure scanner around configurable reference ratios (default `1.30x` above effective player DPS) for designer benchmarking only; never scales enemy stats at runtime.

## v1.2.0 — Unified Fail-Closed Playtest Verdict Evaluator

- Added `ZeroEngine.Playtest.PlaytestVerdictEvaluator` (`PlaytestSessionVerdict`) ensuring `Completed == true` with invalid isolation, unsatisfied required witnesses, coverage invalidation, or runtime errors always fails closed.
