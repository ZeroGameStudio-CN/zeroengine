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
