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
