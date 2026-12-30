# ZeroEngine CI (`com.zerogamestudio.zeroengine.ci`)

Editor-only, zero-game-dependency CI Quality Gate runtime for Unity 6+ projects.

## Capabilities

- **Single-process Quality Gate Runner (`CiQualityGateRunner`)**: Executes declarative EditMode test layers configured via `Tools/CI/quality-gate.config.json`, streams live `progress.ndjson` for stall watchdogs, tracks per-assembly duration inventory and full discovery coverage, separates test failures (`FAIL`, `canContinue=true`) from infra aborts (`INFRA_FAIL`, `canContinue=false`), and atomically writes `quality-gate.json`.
- **Graphics Capability Routing & Probe (`CiGraphicsCapabilityProbe`)**: Verifies `SystemInfo.graphicsDeviceType != Null`, real `RenderTexture` + `ReadPixels`, and `PreviewRenderUtility` rendering in-process before running `ZGS.RequiresGraphics` GPU lanes; fails closed if hardware graphics are unavailable.
- **Read-Only Asset Hygiene Guard (`CiReadOnlyAssetHygieneGuard` + `CiQualitySettingsScope`)**: Active strictly when `Application.isBatchMode` and `ZGS_CI_QUALITY_GATE_READONLY=1`. Blocks dynamic `TMP_FontAsset` glyph-cache persistence via reflection (no hard TMP dependency) only when structural/material/fallback/faceInfo/creationSettings fingerprint and on-disk bytes strictly match pre-run baseline; clears no-op `QualitySettings.asset` dirty flags only when serialized state and disk bytes match baseline.
- **Batchmode UVCS Guard (`CiBatchUvcsGuard`)**: Disables and shuts down `Unity.PlasticSCM.Editor.UVCSPlugin` during CI batchmode runs so workspace hygiene and file locks are not disturbed, restoring `EditorPrefs` on exit.
- **Disjoint Layer Partitioner (`CiLayerPartitioner`)**: Enforces exact disjoint partitioning across `{Source, Core, Extended, ExtendedGpu}` (plus legacy `Fast`/`Slow`), configurable assembly prefixes, and deterministic FNV-1a fixture sharding.

## Integration

Create a thin Editor entrypoint in your project that constructs a `CiQualityGateAdapterConfig` (project ID, category names, optional `ICiQualityGateReadinessProvider`) and delegates to `CiQualityGateRunner.Run(adapter)`.

## v0.2.0 — Configurable Progress Recorder Stems & Immediate Flush

- Added optional `customStemResolver` and `autoFlushEachEvent` parameters to `CiTestProgressRecorder` for project-specific layer stem aliases and crash-tail per-line flush guarantees.

## v0.3.0 — Zero-Macro Build Governance Primitives (`Editor/Build`)

- **Temporary Build Info Asset Scope (`CiBuildInfoAssetScope`)**: Deterministically writes canonical `distributionChannel` / `flags` JSON into `Assets/Resources/<name>.json` before `BuildPipeline.BuildPlayer` and restores or removes the temporary file (and empty parent directory) on `Dispose()`.
- **Declarative Leaf-Assembly Build Filter (`CiFilteredAssemblyBuildRegistry` + `CiAssemblyFilterRule`)**: Built-in `IFilterBuildAssemblies` hook that physically strips registered diagnostic/QA/offline-audit `.dll` assemblies from default Release builds while preserving them in Development builds (when configured) or inside explicit `BeginIncludeScope(scopeKey, true)` scopes.
- **Channel Define Ratchet (`CiChannelDefineRatchet`)**: Provides `StripConvergedDefines(...)` to sanitize legacy `-extraScriptingDefines` before Player builds and `ScanSourceForForbiddenDefines(...)` for CI EditMode tests preventing global channel `#if` directives from creeping back into production source.

## v0.4.0 — Unified Edition Build Scope & Content Guard (`Editor/Build`)

- Extended `CiBuildInfoAssetScope` with `CiBuildEditionOptions`, `SerializeEditionMetadataJson(...)`, and `CreateEditionProjectResource(...)` to bake fail-closed `ZeroEngineBuildInfo.json` edition slicing fields (`editionId`, `buildSurface`, `profileId`, `experienceProfileAddress`, `storageNamespace`, `allowedContentPacks`, `restrictContentPacks`, `storefrontTarget`) consumed by `ZeroEngine.Build.BuildEditionProfile`.
- Added `CiEditionContentGuard` (`Evaluate(...)`) to audit declared `(ContentId, ContentTier, ContentPackId)` entries against `BuildSurface` and edition content-pack allowlists before `BuildPipeline.BuildPlayer`.
