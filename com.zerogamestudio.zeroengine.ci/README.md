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
