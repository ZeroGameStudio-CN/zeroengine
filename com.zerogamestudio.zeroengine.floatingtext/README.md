# ZeroEngine Floating Text

Batched, layout-aware floating text and damage numbers for Unity. Displays are
authored as style assets with composable motion modules, built once per content
change by a shared TextMeshPro generator, animated in one pass and drawn through
`DynamicMeshBatch` (one MeshRenderer per material and sorting state). There is no
GameObject, TMP component or Mesh per display.

Merging, cadence, lifetimes and screen layout come from
`ZeroEngine.GameFeel`'s `FloatingTextPipeline` (pure System), so a different
renderer can replace this one without rewriting those rules.

## Installation

Pin the tested version together with its siblings:

```json
"com.zerogamestudio.zeroengine.floatingtext": "0.1.0",
"com.zerogamestudio.zeroengine.gamefeel": "0.16.0",
"com.zerogamestudio.zeroengine.render": "0.16.0"
```

Reference `ZeroEngine.FloatingText` (and `ZeroEngine.GameFeel` for contexts and
layout keys) from the consumer assembly. Requires `com.unity.ugui` 2.x (TextMeshPro).

## Usage

```csharp
var system = FloatingTextSystem.GetOrCreate();
system.ScaledClock = () => gameClock.Now;          // optional: follow gameplay pause
system.CaptureLifetime = target => Lifetime(target); // optional: pooled targets
system.IsLifetimeCurrent = (target, life) => Lifetime(target) == life;

var request = FloatingTextRequest.Number(damageStyle, anchorWorldPosition);
request.HasColor = true; request.Color = typeColor;
system.ShowNumber(target, new FloatingTextMergeStyle(typeId, critical ? 1 : 0), context,
    damage, window: .15f, refresh: 0f, request, new FloatingTextLayoutKey(targetId));

system.ShowText(FloatingTextRequest.ForText(popupStyle, position, "+15"), new FloatingTextLayoutKey(targetId));
```

- `FeedbackNumberContext` decides merging (Individual, Action, AdaptiveStream,
  Accumulate). `refresh` > 0 throttles visible total updates and enables the pulse;
  `MinPostMergeReadableSeconds` guarantees the final merged total stays readable.
- `FloatingTextLayoutKey.Group` groups displays of one target; `Priority` and
  `Protected` keep crits/important numbers at the focal spot and protect them from
  early retirement; optional `Direction` overrides the per-group alternating spray side.
- `FloatingTextRequest` can override colour, a four-corner gradient, scale, font
  (for example the active language font) and the deterministic variation seed.
- The system clears displays on scene unload (configurable) and accepts an
  authorable `FloatingTextProfile` asset (`ZeroEngine ▸ Floating Text ▸ Profile`)
  owning `Layout` (`Scatter` / `Fountain` / `VerticalStack`, `ScatterAssist`,
  `MaxPerGroup`, `CrowdStart`/`CrowdFull`, `FocusHoldSeconds`/`FocusHoldCrowdSeconds`,
  spacing, head-floor protection, clamping), `Crowd` hero-crown / compact-background
  scaling, `SafeMarginPixels`, default merge window, high-density coalescing
  thresholds (`HighDensityThreshold` defaults to `56`, `0` disables coalescing)
  and batch pool capacities, with live PlayMode hot-sync on Inspector edits.
- `FloatingTextRenderer.Draw` sorts live displays back-to-front (allocation-free)
  by priority, leaving state and creation recency so criticals and newest hits
  always read cleanly in front of aging displays.

## Style assets and modules

Create **ZeroEngine ▸ Floating Text ▸ Style**. A style holds font, material,
sprite asset, size, colour/gradient, scale, lifetime, clock, number format
(including 0-GC `K/M/B/T` shortening), optional orthographic/perspective camera
scaling, sorting and placement smoothing (defaults to `0` for strict zero-overlap),
plus a module list. One-click presets (`ActionFountain`, `CriticalImpact`,
`ParabolicArcade`, `CleanStack`, `GentleHeal`, `WorldPopup`) are available at the
top of the Inspector without overwriting Font/SpriteAsset/Sorting. Modules combine
order-independently (scale and alpha multiply, offsets and rotation add):

| Module | Effect |
| --- | --- |
| Fade In | Scale from a start value or overshoot `ScaleCurve`, with independent `AlphaDuration` |
| Impact | Anisotropic X/Y squash-and-stretch pop & merge pulse with crowd overshoot damping |
| Impact Tint | Zero-GC white hit-flash on text submesh (preserves `<sprite>` icons) |
| Depth | Read plateau followed by smooth late-life scale & alpha recession (hero stays crisp) |
| Fade Out | Normal leave after `Lifetime`: scale/alpha curves or DNP-compatible shake & stretch |
| Rise | Continuous or discrete-step rise; `UseAlternatingSide` fans along a fixed fountain arc |
| Velocity | Closed-form parabolic velocity with 8-lane fan dispersion, drag, gravity and automatic screen-edge inward deflection |
| Rotation | Birth impact tilt with quadratic snap-back to 0° and optional continuous spin |
| Shake | Continuous jitter or decaying impact shudder (`DecayDuration > 0` for crit slam) |
| Scale Over Time | Curve over lifetime + leave |
| Scale By Number | Scales by displayed total value (bounded by `MaxScale`, reserved in layout) |
| Color By Number | Maps numeric value onto a gradient at build time (explicit request colour wins) |
| Pulse | Short scale pulse when a merged total increases |
| Retire | Early exit when layout makes room (scale/alpha curves) |
| Affix | Rich-text prefix/suffix, for example `<sprite index=0 tint=0>` |

Custom modules derive from `FloatingTextModule` and appear in the Inspector's
**Add module** menu. Modules hold configuration only; per-display state stays in
the renderer's arrays.

The Inspector has a live preview using the same pipeline, layout and renderer:
play, pause, replay, scrub, layout mode toggle (`Fountain` / `VerticalStack`), and
scenarios for a number, a critical hit, a 20-hit rapid fountain stream, an
accumulating total, CJK text, six mixed seven-digit numbers and the right screen
edge. Preview resources are released when the Inspector closes; nothing is added
to the scene.

## Contracts

- Steady-state animation, layout and drawing allocate nothing; geometry rebuilds
  only when content, font or style changes. Capacity grows up to the configured
  maximum, after which new requests are rejected rather than stealing displays.
- Randomness uses a per-display hash seed and never reads or changes
  `UnityEngine.Random`.
- Different fonts or sprite materials draw in separate batches.
- `IFloatingTextDrawTarget` lets previews or tests capture geometry without
  touching `DynamicMeshBatch`.

## Verification

EditMode tests cover geometry building, number formatting, rebuild-on-change,
lifetime/leave/retire timing, stale handles, screen-pixel placement and
allocation-free drawing. Pipeline and layout contracts are tested in
`ZeroEngine.GameFeel`. Frame-time, GPU and readability acceptance belong to the
consumer's recorded scenarios.
