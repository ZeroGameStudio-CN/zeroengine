# Zero-Allocation Hot-Path Contract

Encode performance boundaries in filenames, types, and calibrated tests rather
than prose reminders:

- **Filename & compiler boundary**: Put per-frame / per-hit / per-tick runtime
  logic in `*.Hot.cs` (`partial class` when keeping Unity-serialized
  `MonoBehaviour`/`ScriptableObject` filenames intact). Root `.editorconfig`
  marks `*.Hot.cs` with `zgs_hot_path = true` and promotes Unity `UAC2000`–
  `UAC2015` to compile errors.
- **Rules 1.3 zero-alloc TCE protocol** (`com.zerogamestudio.zeroengine.rules >= 1.3.0`):
  Implement `ITceViewCondition` / `ITceViewCondition<TFacts>` and
  `ITceSyncEffect` / `ITceSyncEffect<TFacts>` using stack-only `readonly ref struct`
  `TceEventView` and `TceExecutionScope`. Fall back to single-shot lazy
  `Materialize()` only when a legacy/async listener requires heap contexts.
- **Never pool publicly exposed mutable contexts**: Keep `TceEventContext`,
  `TceExecutionContext`, and consumer-facing mutable event/hit contexts
  non-pooled so retained references, async continuations, and callbacks cannot
  observe aliased mutations; eliminate their allocation on the hot path via
  stack views instead.
- **Calibrated allocation tests only**: `GC.GetAllocatedBytesForCurrentThread()`
  returns `0` on Unity 6 Mono and creates false-green tests. Use
  `ZeroEngine.Testing.Allocations.AllocationAssert.Zero` / `AtMost`
  (`com.zerogamestudio.zeroengine.core >= 2.22.0`, built-in `N`/`2N` positive
  and negative calibration) or `UnityEngine.TestTools.Constraints.Is.AllocatingGCMemory()`
  paired with `Is.Not.AllocatingGCMemory()`.
