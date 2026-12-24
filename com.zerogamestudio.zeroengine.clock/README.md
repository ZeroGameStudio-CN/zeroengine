# ZeroEngine Clock

Use one `IUtcClock` per application for real-world dates, reset windows and scheduled activities. The core assembly has no Unity references. The optional Unity adapter uses the built-in web request module. No game SDK, calendar, persistence framework, scene object or default server is required.

## Reading time

```csharp
using ZeroEngine.Clock;

// Inject a non-blocking SDK read. Return null when there is no server sample.
var clock = new TrustedUtcClock(platformUtc: ReadPlatformUtc, store: anchorStore);
var now = clock.UtcNow;
var reading = clock.GetReading();
if (clock.TryGetVerifiedUtc(out var utc)) ShowServerDate(utc);
```

Use the owning thread. The pure C# clock never starts a network request. Platform polling defaults to once a minute. Call `RefreshPlatform()` after reconnecting if no transport adapter is installed. A valid source establishes a UTC sample advanced by elapsed time. The default timer uses Stopwatch. On platforms where that timer pauses during sleep, supply an elapsed-time source that includes suspend time, e.g. `() => TimeSpan.FromSeconds(UnityEngine.Time.realtimeSinceStartupAsDouble)`. Use a monotonic game timer for cooldowns and animation.

| Reading | Typical consumer |
| --- | --- |
| Verified platform or HTTPS sample | Shared calendar, weekly cycle and time display |
| Unverified local time or expired estimate | Offline decoration or play allowed by the game |
| Suspicious reading | Skip date-based unlocks and wait for calibration |

`UtcReading.Source`, `Trust`, and `Reason` distinguish the paths. UTC samples expire after 24 hours by default. An expired estimate continues to advance without verified status. An offline cold start uses the device. A rollback against a persisted high-water mark or a device jump beyond the default ten-minute tolerance is suspicious. A real calibration can repair a future watermark. Local records never confer verified status on restart. Use server-side entitlement checks for valuable rewards. A client clock cannot prove eligibility or detect all offline edits.

## Unity integration

Create a `UnityUtcSynchronizer` once and share it through `IUtcClock`. The factory uses Unity real time, refreshes on foreground and disposes on quit. Dispose the instance in the owner's reset hook when domain reload is disabled. The package has no scene object, Update loop, predefined service address or account dependency.

```csharp
using ZeroEngine.Clock.Unity;

var time = UnityUtcSynchronizer.ForApplication(
    platformUtc: ReadPlatformUtc, store: anchorStore,
    endpoints: configuredHttpsUrls, requireNoStore: true);

var now = time.UtcNow;
var unixSeconds = time.UnixSeconds;
var cycleDate = await time.ReadUtcAsync();
```

The SDK delegate returns a nullable UTC sample. Return null on failure. Read from Unity's main thread. Reads start a due calibration in the background when the platform is unavailable. Calling `ReadUtcAsync()` waits up to one configured timeout for the first sample while other callers continue reading. Call `TryGetVerifiedUtc` for a decision requiring fresh time. Hosts already managing their own lifecycle can construct the adapter with a `TrustedUtcClock` and call `Resume` on focus. `Tick` is optional for applications that want a refresh without consuming a reading.

Configure one or more HTTPS endpoints accepting HEAD. The adapter tries them in order with redirects disabled, one request at a time. The default timeout is three seconds. An invalid Date, nonzero Age, slow reply or HTTP error cannot calibrate the clock. The optional strict policy also requires status 200 and a Cache-Control no-store directive. A fresh platform sample takes priority over any pending response. Successful network syncs are spaced 15 minutes apart under continuous use. A foreground transition can refresh a sample older than one minute. A failed round backs off from 30 seconds to five minutes, including across focus changes. No URLs means no network traffic. For a custom transport validate with `UtcHttpDate.TryRead`, `TryReadUncached`, or `TryReadUnixMilliseconds` and supply the result to `ApplyNetworkUtcCalibration`. Set `CompensateHttpDateRtt = true` on `UnityUtcSynchronizer` when you want validated HTTP `Date` headers compensated once by half of the observed round-trip time (default `false` to preserve raw `Date` semantics).

`UnityUtcSynchronizer.ForApplication` binds one shared monotonic elapsed timer to both `TrustedUtcClock` and network scheduling (Windows uses `GetTickCount64`, Android uses `android.os.SystemClock.elapsedRealtime`, other platforms use `Time.realtimeSinceStartupAsDouble`). Mobile hosts can forward `OnApplicationPause(false)` to `UnityUtcSynchronizer.OnApplicationPause(false)` (deduplicated with focus resume). On a runtime timer fault, the timeline remains continuous while existing verified holdover is invalidated for fresh recalibration.

Implement `IUtcAnchorStore` to persist the whole `UtcAnchor` atomically. The first reading, a corrective synchronization, and subsequent ten-minute checkpoints save the record. Its checksum helps detect corruption. Preserve the configured salt across upgrades. An unreadable record fails conservatively until recalibration. Without a store only the current session is protected.

The application decides calendar boundaries. Keep shared cycles in UTC or a fixed offset. Use local time only for local presentation. Festival 0.2 accepts the same `IUtcClock` via `FestivalRuntime.InitializeWithClock(catalog, time)`. Calendar overrides only affect the view.
