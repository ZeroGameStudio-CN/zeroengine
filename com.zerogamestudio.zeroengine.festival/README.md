# ZeroEngine.Festival

Game-independent festival calendar, priority arbitration, player preference, per-year claim ledger, on-demand standalone prefab mount points, and non-destructive Editor/PlayMode preview.

Requires Unity 6000.6 or later and `com.zerogamestudio.zeroengine.editor-ui` 1.5.0+. No POB, Odin, Addressables, URP, or Console dependency.

## Architecture

- **`ZeroEngine.Festival` (`Runtime/Core/`, `noEngineReferences: true`)**:
  - `ChineseLunarCalendarTable`: built-in 2020–2060 lunar table (zero reliance on `System.Globalization.ChineseLunisolarCalendar`, safe under IL2CPP stripping).
  - `IFestivalDateRule`: `FixedGregorianRule` (supports year wrap such as Dec 28–Jan 3), `ChineseLunarRule`, `NthWeekdayRule`, or custom host rules.
  - `TrustedFestivalClock`: cross-platform 3-tier anti-tamper clock (`IFestivalPlatformTimeProvider` → asynchronous HTTP `Date` + monotonic `Stopwatch` → SHA-256 signed high-water-mark anti-rollback & in-session OS jump detection), with configurable `OfflinePolicy` (`AllowOfflineWithAntiTamper` / `RequireVerifiedOnly`) and `TimezonePolicy` (`LocalTime` / `FixedUtcOffset`).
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
