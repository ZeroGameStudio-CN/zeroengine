# ZeroEngine Player Routing (`com.zerogamestudio.zeroengine.player-routing`)

Dual-entry (direct + edge) player service route selection, process-wide Unity hub, zero-GC network lifecycle observer, and unified HTTP failover executor shared by Analytics, Feedback/Crash Upload, and Leaderboards.

## Assemblies

- **`ZeroEngine.PlayerRouting` (`Runtime/`, `noEngineReferences: true`)**: Pure C# route selection, `PlayerRouteEndpoints` allowlist authority rewriting, `PlayerRouteRegionHeuristic` (explicit override > reliable ISO `CN` > Simplified Chinese + UTC+8 weak fallback > Edge), `PlayerRouteEnvironment` (`environment:service` isolation), `PlayerRouteBudgetPolicy` (second-hop timeout reserve), and `PlayerRouteHttpOutcomeClassifier`.
- **`ZeroEngine.PlayerRouting.Unity` (`Runtime/Unity/`, zero UniTask)**:
  - `ZeroEnginePlayerRoutingConfig`: Single `Resources/ZeroEnginePlayerRoutingConfig.asset` owning physical `directOrigin` / `edgeOrigin` and allowlisted logical origins.
  - `PlayerRoutingHub`: Single process-wide `PlayerRouteSelector`, legacy config read-only migration & conflict detection, automation isolation, and `SubsystemRegistration` Domain Reload reset.
  - `PlayerRoutingLifecycleObserver`: Single hidden `DontDestroyOnLoad` observer polling `Application.internetReachability` (1s, zero GC) + pause/focus resume with 1s stability window and 5s cooldown -> `NotifyNetworkChanged()`.
  - `PlayerRoutingMainThreadDispatcher`: Strict Unity main-thread affinity, teardown cleanup on quit/PlayMode exit/reload, and zero-GC active stall watchdog ticks.
  - `BoundedByteDownloadHandler` & `UnityPlayerRouteHttpExecutor`: Single `Task`-based HTTP executor supporting `Routed` and `ExactSignedUrl` (COS presigned URLs never rewritten or counted against lane health), `redirectLimit = 0`, bounded streaming downloads, and monotonic deadline with second-hop budget reserve.
  - `link.xml`: Protects routing assemblies under IL2CPP High stripping.
- **`ZeroEngine.PlayerRouting.Editor` (`Editor/`)**:
  - `Tools/ZeroEngine/Player Services/Setup` (`PlayerServicesSetupWindow` + `PlayerServicesSetupService`): Imports zero-secret server descriptors rendered by `zero-os` (`infra/zgs/services/player-services/player-services.py`) and idempotently generates/updates `ZeroEnginePlayerRoutingConfig.asset`, `ZGSAnalyticsConfig.asset`, and `LeaderboardTrust.json`.
  - `PlayerServicesValidator` & `PlayerServicesBuildGuard` (`IPreprocessBuildWithReport`): Shared hard gate blocking duplicate assets, invalid/placeholder origins or credentials, legacy origin conflicts, COS bucket mismatches, missing IL2CPP `link.xml` or identity auth adapters, packaged server secrets, and unsupported platforms (WebGL/Console).
