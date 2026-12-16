# Changelog

## [0.5.0]

- Added `ZeroEngine.Leaderboards.Trusted` (pure C#, `noEngineReferences: true`, zero UniTask, zero Steam): complete trusted leaderboard run delivery kernel (`TrustedLeaderboardDeliveryClient`), platform-neutral identity auth (`ILeaderboardIdentityAuthProvider` / `ILeaderboardAuthTicket`), atomic journal file store (`AtomicLeaderboardRunFileStore` with `.pending`/`.next` atomic commits and 90-day terminal pruning), pure-C# historical POB-compatible JSON wire/journal codec (`TrustedLeaderboardJson`), and C1 origin/business rejection classifier (`TrustedLeaderboardRequestRejected` enforcing `X-ZGS-Leaderboard-Origin: v1` and non-origin HTML guards).
- Added `UnityTrustedLeaderboardHttpTransport` and `link.xml` in `ZeroEngine.Leaderboards.Unity` backed by `UnityPlayerRouteHttpExecutor` and `PlayerRoutingHub`.

## [0.4.0]

- Converged `UnityWebRequestCatalogTransport` onto `UnityPlayerRouteHttpExecutor` and `PlayerRoutingHub` (`com.zerogamestudio.zeroengine.player-routing@0.2.0`), with `X-ZGS-Leaderboard-Origin: v1` classification.

## [0.3.0]

- Added `ZeroEngine.Leaderboards.Delivery` (pure .NET Standard 2.1): reusable `LeaderboardDeliveryBatchScheduler` (monotonic time-window + event/byte threshold coalescing with immediate terminal/frozen bypass), `LeaderboardRetryPolicy` (internal timeout vs outer cancellation classification, exponential/Retry-After failure backoff, progressive status-poll backoff, jittered auth-ticket cooldown), `LeaderboardCatalogEvidencePolicy` (catalog-gated evidence freezing + `AllProgress`/`ClearOnly`/`Disabled` sampling), and `LeaderboardPageWindow` (zero-allocation local pagination for large leaderboard views).
- Preserved all `0.2.0` catalog, Unity, and Steamworks.NET APIs without breaking changes.

## [0.2.0]

- Added `ZeroEngine.Leaderboards.Catalog` (pure .NET Standard 2.1): explicit channel isolation policies (`SharedBackend` and `DedicatedDeployment`), immutable catalog snapshots, strict zero-dependency JSON parser/serializer with bounded optional `meta` extension, atomic validation, disk cache store, TTL/ETag-304 single-flight cache, explicit `CatalogRouteResolution` (`Resolved`/`NoDecision`/`Denied`), and frozen-route validation.
- Added optional `ZeroEngine.Leaderboards.Unity` assembly with `UnityWebRequestCatalogTransport` (32 KiB streaming cap, no redirects, unauthenticated, single-owner main-thread lifecycle & domain-reload teardown) and `UnityCatalogMainThreadDispatcher`.
- Preserved all `0.1.0` core contracts and `ZeroEngine.Leaderboards.Steam` APIs without breaking changes.

## [0.1.0]

- Added platform-neutral Top N, current-player rank, and score submission contracts.
- Added an optional desktop Steamworks.NET adapter with session cancellation and shared native request lanes.
