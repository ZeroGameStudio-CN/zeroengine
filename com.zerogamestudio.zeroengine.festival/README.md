# ZeroEngine.Festival

Game-independent festival calendar, priority arbitration, player preference, per-year claim ledger, on-demand standalone prefab mount points, and non-destructive Editor/PlayMode preview.

Requires Unity 6000.6 or later, ZeroEngine Clock 1.1.0 and Editor UI 1.6.0. The shared clock has no dependency on this festival package.

## Architecture

- **`ZeroEngine.Festival` (`Runtime/Core/`, `noEngineReferences: true`)**:
  - `ChineseLunarCalendarTable`: built-in 2020–2060 lunar table (zero reliance on `System.Globalization.ChineseLunisolarCalendar`, safe under IL2CPP stripping).
  - `IFestivalDateRule`: `FixedGregorianRule` (supports year wrap such as Dec 28–Jan 3), `ChineseLunarRule`, `NthWeekdayRule`, or custom host rules.
  - `TrustedFestivalClock` adapts a [shared UTC clock](../com.zerogamestudio.zeroengine.clock/README.md) to the selected calendar timezone. The legacy constructor, local anchor record and offline policies remain available.
  - `FestivalService`: priority arbitration (`PrimaryFestival` + coexisting `ActiveFestivals`), player preference (`Auto` / `Off` / `Force`), isolated debug overrides, `OnChanged` hot-refresh event, and `InspectYear(year)` schedule/conflict inspection.
  - `FestivalClaimLedger`: `PerFestivalYear`, `OnceEver`, and `Daily` claim scopes over host `IFestivalClaimStore`.
- **`ZeroEngine.Festival.Unity` (`Runtime/Unity/`)**:
  - `FestivalCatalogAsset` & `FestivalDefinitionAsset` with typed `ScriptableObject` extensions (`TryGetExtension<T>`), anti-tamper clock policy, and per-festival `RequireVerifiedClock`.
  - `UnityHttpFestivalTimeCalibrator` & `PlayerPrefsFestivalTimeAnchorStore`: zero-scene-object HTTPS `HEAD Date` calibration and default persistent time anchor.
  - `FestivalMountPoint`: mounts standalone decoration prefabs on demand via `IFestivalAssetLoader` (default direct prefab instantiator; hosts can plug in Addressables so off-season decorations keep zero memory footprint).
  - `FestivalActiveToggle`, `FestivalVisualSwap`, `FestivalUnityEventTrigger`, `FestivalEasterEggNode` (with optional `RequireVerifiedClock` guard).
- **`ZeroEngine.Festival.Editor` (`Editor/`)**:
  - Registers **节日氛围与预览** inside `ZGS > 工作台` via `ZeroEngineDashboardModule.json` (schema v2) and a compact SceneView Overlay (`节日预览`).
  - **EditMode non-destructive preview**: spawned mount-point previews carry `HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild | HideFlags.NotEditable`, and pre-save guards (`PrefabStage.prefabSaving`, `EditorSceneManager.sceneSaving`, `AssetModificationProcessor`) restore pristine scene/prefab state before saving.
  - **PlayMode hot-switch**: change active festival or simulated date without restarting PlayMode.

## Host Integration

1. Create a `FestivalCatalogAsset` and add `FestivalDefinitionAsset` entries.
2. Call `FestivalRuntime.Initialize(catalog, clock, preferenceStore, claimStore, assetLoader)` at startup (or drop `FestivalRuntimeHost` into your bootstrap scene for zero-code defaults).
3. Place `FestivalMountPoint` anchors in your hub/rooms and assign standalone prefabs or Addressables keys; attach `FestivalActiveToggle` to existing in-prefab seasonal nodes if any.
4. Optional: implement `IFestivalEditorPreviewHook` and `FestivalEditorExtensions.SetEditorPrefabResolver` in an Editor script so EditMode preview also renders Addressables-only mounts and game-specific lighting.

## Shared time in 0.2

Pass the application clock to the calendar, including when it is backed by the Unity synchronizer.

```csharp
FestivalRuntime.InitializeWithClock(catalog, utcClock, preferenceStore, claimStore, assetLoader);
```

The calendar reads the shared time, applies its timezone and offline policies and observes calibration notifications. It skips its own endpoint list and rejects attempts to calibrate through that shared view. A festival debug date stays scoped to the calendar. For pure C# use `TrustedFestivalClock.FromShared(utcClock, options)`.

To migrate existing festival anchors keep the previous storage keys and the configured salt (default `ZeroEngine.Festival.Clock.v1`). Only the application sets the shared sampling, rollback and freshness policy. Standalone initialization remains supported with the original constructor. The standalone Unity calibrator accepts HTTPS endpoints only and rejects redirects and error-page dates.

## Countdowns and claim safety in 0.3

- **Timezone-aware countdown queries**: `FestivalService` exposes `GetResolvedNow()`, `GetTimeUntilNextCalendarDay()`, `TryGetEndCountdown(...)`, `TryGetPeakCountdown(...)`, and `TryGetNextStartCountdown(...)` returning `FestivalCountdown` with DST-safe `DateTimeOffset` boundaries.
- **Second-level debug preview**: `SetDebugTimeOverride(DateTimeOffset simulatedNow, Func<TimeSpan> monotonicElapsed = null)` simulates exact timestamps (frozen or advancing) without modifying the shared UTC clock, anchors, or player preferences.
- **Midnight scheduling**: `FestivalRuntimeHost` aligns refreshes close to local/fixed-offset midnight and forwards mobile `OnApplicationPause(false)` notifications to `UnityUtcSynchronizer`.
- **Claim safety tightening (intentional behavior change)**: `FestivalClaimLedger` now formats `Daily` keys with `CultureInfo.InvariantCulture` (reading/clearing legacy current-culture keys for upgrade safety), requires storage write acceptance and immediate visibility (`IFestivalCheckedClaimStore.TrySetClaim` + post-write `HasClaim`), and blocks claim writes/resets under forced or debug preview snapshots. `FestivalEasterEggNode` reports `PreviewBlocked` / `ClaimFailed` without firing `OnClaimed`, while repeatable `claimOnce = false` toys retain preview interactivity.

## Remote authority override in 0.4

- **Multiplayer / server-authoritative sync**: `FestivalService` and `FestivalRuntime` expose `SetRemoteAuthoritySnapshot(FestivalSnapshot, bool respectLocalOffPreference = true)`, `ClearRemoteAuthoritySnapshot()`, `IsRemoteAuthorityActive`, and `RemoteAuthoritySnapshot`.
- While a remote authority snapshot is active, local calendar dates, forced preferences, debug overrides, and local countdowns pause in favor of the authoritative snapshot without modifying saved preferences. When `respectLocalOffPreference` is `true`, a local player who opted out via `FestivalPreferenceMode.Off` keeps festive presentation disabled and immediately restores the remote snapshot upon switching back to `Auto`.
- Pairs directly with the optional `ZeroEngine.Multiplayer.Festival` bridge (`FestivalSessionSyncBridge` + `ReplicatedFestivalState`) in `com.zerogamestudio.zeroengine.multiplayer >= 0.13.0` with zero reverse dependency on multiplayer.
