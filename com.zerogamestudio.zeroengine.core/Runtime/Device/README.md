# Device capabilities

Device capabilities ship with ZeroEngine Core. Capture the capabilities Unity reports, evaluate a game-owned performance profile, and pass the result to gameplay or presentation. The scoring assembly also accepts caller-supplied capability snapshots for platform SDKs, previews, and tests.

## Capture and score

Create a **ZeroEngine / Device / Performance Profile** asset. A profile maps platform, device, CPU and GPU labels and integer capabilities to three normalized scores for CPU, GPU and memory. Each rule matches all its conditions. The first matching rule for each axis wins. Put exact model and device ID rules before broader prefix rules. A rule with no conditions serves as an explicit default.

Use project-calibrated scores between zero and one. The combined score is the weighted average across the enabled axes. A missing axis contributes `UnknownScore` with its configured weight. A weight of zero excludes the axis. Read the nullable `Matched*Score` properties when the caller needs to distinguish a match from fallback. Optional tiers select the greatest minimum score reached by the device. A tier sets `Factor`, and the continuous combined score supplies the factor when no tier matches.

```csharp
using ZeroEngine.Device.Unity;

var capabilities = UnityDeviceCapabilities.Capture();
var rating = profileAsset.Evaluate(capabilities);
```

Capture on the Unity main thread. Unity reports the current graphics adapter and graphics API. Availability varies with platform and API. The adapter omits missing identifiers, invalid numeric reports and GPU measurements in a headless run. A metric condition requires a reported value. Compute shader and instancing metrics use zero for false and one for true. The project supplies measured scores, aliases, platform-specific detections and run lifetime. For a GPU-only profile, set CPU and memory weights to zero.

## Optional Formula integration

Install ZeroEngine Formula 0.6.0 or later to enable the `ZeroEngine.Device.Formula` assembly. Register its providers with the registry used by the game, and attach a rating to the context for each evaluation. Reuse the same captured rating for a run when device-based values should be fixed.

```csharp
using ZeroEngine.Device.Formula;
using ZeroEngine.Formula;

var registry = FormulaProviderRegistry.Empty;
DeviceFormulaInputs.Register(registry);
var context = FormulaDictionaryEvaluationContext.Empty;
DeviceFormulaInputs.SetRating(context, rating);
var factor = FormulaValueSource.Provider(DeviceFormulaInputs.PerformanceFactor);
```

The provider IDs are `device.cpuScore`, `device.gpuScore`, `device.memoryScore`, `device.performanceScore`, and `device.performanceFactor`. The host supplies a rating for runtime and preview contexts. Missing context produces a Formula diagnostic so the caller can apply its usual fallback.
