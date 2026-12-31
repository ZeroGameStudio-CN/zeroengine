# ZeroEngine.Gameplay

General gameplay systems.

## Modules

- **Interaction** - Interactable objects with conditions
- **Tutorial** - Tutorial sequence system
- **Command** - Command pattern with undo/redo

## Dependencies

- `com.zerogamestudio.zeroengine.core` - Core utilities
- `com.zerogamestudio.zeroengine.persistence` - Save/Load support

## Version

2.0.0 - Initial modular release (split from ZeroEngine v1.17.0)

## Request-scoped relationship conditions (2.1 candidate)

Pass `IInteractionRelationshipQuery` in the interaction context for the requesting
actor. `RelationshipCondition` requires that query to resolve the configured stable
NPC id; missing/unknown facts and invalid thresholds refuse the action. It has no
Social package reference, compile-symbol shortcut or global relationship fallback.
The existing three-argument context constructor remains available for interactions
that do not use relationship conditions. Consumer composition supplies its domain
query adapter and localization for failure presentation.

### Explicit reward recipients

`RewardRequest` carries optional stable `RecipientId` independently of `SourceId` and `PayloadId`. The original five-argument constructor remains available to compiled consumers and delegates to a separate six-argument recipient overload. Existing calls retain an empty recipient; shared inventory or party-wide rewards can keep that meaning. An actor-specific consumer validates the explicit recipient against its current roster and request context, refusing missing, ambiguous or obsolete targets. Recipient selection, project definitions and persistent one-shot ledgers stay with consumers.

## Tutorial graph simulation and debugging (2.10.0)

Double-click a Tutorial Sequence. **模拟运行** rehearses the sequence with a
private clock and test signals. **实时调试** follows that exact asset in Play
Mode, including runs already in progress. The highlighted step, current target,
expected result and recent signals share the original node editor. Both tools
are opt-in and Editor-only. See the [walkthrough](Runtime/Tutorial/README.md#graph-tools).

## Tutorial graph and guided actions (2.9.0)

Double-click a Tutorial Sequence, or use **打开节点编辑器** in its Inspector.
The Gameplay package includes the GraphView editor and needs no umbrella package.
Create a Tutorial Action once, then add it from **添加步骤 → 引导操作** in any
sequence. Ordered hints follow the available controls while only an explicit
context signal advances the step. The [authoring guide](Runtime/Tutorial/README.md)
covers bindings, retry, per-step values and the non-saving rehearsal option.

## Tutorial guidance (2.1.0)

In 2.3.0, corner coaching automatically avoids a focus step's designated UI controls. `WaitQuestStep` can wait on counted objectives using the game's existing quest state provider. See the [tutorial authoring guide](Runtime/Tutorial/README.md).


Scoped UI/world targets, multi-target masks, native click/hold/drag, context signals and CG/video/Timeline presentation are documented in [Tutorial](Runtime/Tutorial/README.md). Import Guidance Playground from Samples for an independent consumer example.

## Build tags and reward selection (2.2)

Project data defines stable IDs through BuildTagCatalog. Construct a BuildTagSnapshot
from the requesting player's committed choices. Each BuildTagSource supplies a
stable source ID and its tags. Duplicate source IDs contribute at most once. Call
GetMultiplier with the candidate's tags, the per-source bonus and the cap. The
default is 1x, 1.5x, or up to 2x. This scoring has no inventory or RNG dependency.

RewardSelection accepts eligible candidates in stable order. SelectDistinct draws
without replacement using the caller's random stream. TrySelectTiered lets the
caller apply ZeroEngine.Core's WeightedSelection.LuckMultiplier to tier weights
before drawing an item inside that tier. TryRedistributeTierWeights keeps the
existing tier totals for a consumer that draws from a single combined pool.
Projects own eligibility, content tags, random streams, player state and tuning.
ZeroEngine.Core 2.2.2 or newer supplies the shared weighted draw and luck curve.

### Content group bindings (2.5)

BuildTagResolver indexes optional project bindings from stable group keys to
catalog tag IDs. Use Resolve on committed choices and candidates before passing
their tags to BuildTagSnapshot or RewardSelection. Direct tags also resolve
when they predate the catalog. Tags resolve once per item, while the optional
origin callback reports each distinct group and direct assignment for Inspector
display. A null group in that callback identifies a direct assignment.

### Multi-slot tiered offers, progression weights and simulation (2.6)

`RewardSelection.SelectTieredOffers` composes multi-slot two-stage tier-then-candidate
draws without replacement using the caller's RNG stream. Each slot evaluates eligible
tiers before drawing a tier, decoupling tier probabilities from pool size. Optional
`TieredOfferOptions<T, TTier>` supports soft per-slot limits (relaxed globally only
when exhausted), hard mutual exclusion between slots, guaranteed-first-slot tier
filtering with fallback reporting (`GuaranteeFulfilled` / `GuaranteeFellBack`),
post-draw display shuffling when guaranteed, and explicit zero-weight fallback toggles.
`TierLuckCurve` validates logarithmic luck parameters over `ZeroEngine.WeightedSelection.LuckMultiplier`
while keeping zero-weighted tiers disabled and failing closed on invalid inputs.
`RewardSelection.InterpolateTierWeight` / `InterpolateTierWeights` and `NormalizeProgress`
blend start/end tier weights along a caller-evaluated `[0, 1]` progression curve (such as
an authored `AnimationCurve` or linear card-count ramp). `RewardSelection.SimulateTieredOffers`
runs deterministic multi-step Monte Carlo batches over `SelectTieredOffers` (or a custom
drawer for baseline/director A/B comparisons) to inspect per-step tier distributions,
cumulative picks, extra build metrics, and pity trigger rates.

### Joint exponential-family tier progression (2.7)

`TierProgressionCurve` provides a single-parameter exponential-family Softmax tier tilt
combining caller-evaluated `[0, 1]` progression and logarithmic luck inside a shared
hyperbolic-tangent saturation ceiling (`theta = C * tanh((A * x + B * sgn(L) * ln(1 + |L| / S)) / C)`,
`w_r = a_r * exp((r - center) * theta)`). This prevents unbounded `progression * luck`
compounding while keeping zero-luck late-game progression responsive and strictly monotonic.
`TierProgressionCurve.ComputeStrictOrderCeiling` computes the exact upper bound on `C`
(`min_r ln(a_r / a_{r+1})`) that guarantees descending rarity order for all finite positive luck.
Do not stack `TierLuckCurve.Apply` on top of `TierProgressionCurve.ApplyWeight`.

### Decoupled anchor tier progression and soft-capped luck (2.8)

`AnchorTierLuckCurve` decouples run progression from luck using designer-authored start/late
anchor tables and a rank-count-invariant Michaelis-Menten Softmax luck tilt:
`u_r = 2 * r / (R - 1) - 1` (`[-1, +1]`), `w_base,r = interpolate(w_start,r, w_late,r, p)`
(`TierAnchorInterpolationMode.Geometric` by default, with a zero-anchor unlock ramp so tiers
starting at `0` can open cleanly, or `Linear`), `theta(L) = MaxLuckTilt * L / (|L| + HalfLuck)`,
and `w_r = w_base,r * exp(u_r * theta(L))`.

Progression establishes the zero-luck baseline without consuming luck headroom; luck requires
only two orthogonal parameters (`HalfLuck` and `MaxLuckTilt`), works consistently across any
tier count `R`, supports negative luck symmetrically, keeps zero-weighted tiers disabled, and
caps extreme luck without extinguishing lower/middle synergy tiers. Use
`AnchorTierLuckCurve.SolveMaxTiltForTopTierCap` and
`AnchorTierLuckCurve.SolveHalfLuckForTargetShare` to calibrate `MaxLuckTilt` and `HalfLuck`
directly from human-readable top-tier probability targets. Do not stack `TierLuckCurve.Apply`
on top of `AnchorTierLuckCurve.ApplyWeight`.
