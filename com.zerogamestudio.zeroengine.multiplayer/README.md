# ZeroEngine.Multiplayer

Configurable room and multiplayer-session orchestration for ZeroEngine projects.

`ZeroEngine.Multiplayer.Core` owns public contracts and models, state transitions, compatibility checks, invite routing, reconnect policy, stable-seat validation, and the session coordinator. It has no Unity engine, networking SDK, or consumer-game dependency. `ZeroEngine.Multiplayer.Configuration` contains the optional Unity `ScriptableObject` configuration. Other optional assemblies provide LocalDirect rooms, FishNet transport control, Steam lobbies, editor validation, and a read-only presentation state.

## Status

Version `0.19.0` extends `TransportMode.Relay` support across `ZeroEngine.Multiplayer.Core` and `ZeroEngine.Multiplayer.FishNet`: fail-closed platform-authenticated relay identity resolution (`FishNetIdentityBridge.SetRelayUserIdResolver` + `IsPlatformAuthenticated`), `Multipass`-isolated route switching and endpoint forwarding (`FishNetConnectionDriver.UpdateConnectionEndpoint`, `HostConnectionOptions.ConnectionAddress`), and automatic `relocate` `RoomSnapshot.ConnectionAddress` adoption during `MultiplayerSessionCoordinator.ReconnectClientAsync` — with zero new mandatory UPM dependencies and full backward compatibility for `SteamP2P` and `LocalDirect`.

Version `0.18.0` adds transport-neutral multiplayer presence (`ZeroEngine.Multiplayer.Presence`: 32-seat MTU-safe pointer presence, sanitized/moderated chat & danmaku, slash commands, seat focus, and redacted diagnostics), cross-platform contracts (`DedicatedServer` topology, 6–8 char room codes, quick-join & latency estimation, avatar caching, 5-tuple host kick/disband moderation, Bot seats, and sender/per-recipient communication privileges), optional `ZeroEngine.Multiplayer.UI` presence binders (`ZE_MULTIPLAYER_HAS_UI_PRESENCE >= 2.17.0`), and the optional isolated `ZeroEngine.Multiplayer.UI.InputSystem` companion assembly — with zero new mandatory UPM dependencies and full binary/source compatibility for existing consumers pinned on `ZeroEngine.UI 2.13.x–2.16.x` or no-UI builds. It retains engine-free session orchestration, concurrent multi-peer reconnect restoration (up to 8 concurrent `RestorePeerAsync` recoveries), multi-seat arena match orchestration (`ArenaMatchRuleset`), adaptive visual/bandwidth budgeting (`MultiplayerPresentationBudgetPolicy`), resolved motion continuation, and all optional inter-package bridges. The shared
room/session foundation provides:

- `LocalDevelopmentRoomService` and a stable command-line descriptor for two-process development rooms.
- `FishNetConnectionDriver` for Tugboat LocalDirect or FishySteamworks SteamP2P, including selected-route control behind one FishNet `Multipass`, plus an identity bridge based on FishNet's authenticated connection event.
- the single-owner `SteamRuntimeOwner`, Steam lobby metadata/service, invitations, refresh, leave, and host-loss detection.
- host-owned room-state publishing for phase, joinability, and monotonic session generation, plus a fail-closed remote admission gate.
- pre-transport game preparation, post-connect local synchronization, server-side peer restore, and automatic client reconnect with configured retry/deadline limits.
- an authenticated game-channel start confirmation for development room services whose platform descriptor cannot receive cross-process metadata updates.
- Setup Validator, config inspector, local player launcher, and the importable **LocalDirect Room UI** sample.

LocalDirect identities are explicitly untrusted development identities. SteamP2P resolves the remote platform identity from FishySteamworks' authenticated server connection address.

This package is the preferred foundation for new ZeroEngine multiplayer work. The older `com.zerogamestudio.zeroengine.network` package remains a legacy NGO/UGS-specific wrapper; it is not a compatible runtime replacement and must not be installed as a second gameplay networking stack.

## Assembly boundaries

| Assembly | Responsibility | Hard dependency |
| --- | --- | --- |
| `ZeroEngine.Multiplayer.Core` | Contracts, session state, compatibility, reconnect, orchestration | None, including no Unity engine reference |
| `ZeroEngine.Multiplayer.Protocol` | Canonical UTF-8 FNV-1a/SHA-256 (`MultiplayerHash`), structured capability/content-fingerprint handshake (`StructuredHandshakeEvaluator`, `ContentFingerprintRegistry`) | None, including no Unity engine reference |
| `ZeroEngine.Multiplayer.Session` | Fail-closed `AuthenticatedSeatRegistry` (with `OccupancyGeneration`, Bot seats, `TryRevokeSeat`), `HostKickedPeerGuard`, `CompositeRemoteConnectionAuthorizer`, `RoomModerationAuthority`, 2PC `RoomTransitionSessionController`, stacked `CoopSessionPauseController` | Core, Protocol, Replication, Recovery (no Unity engine reference) |
| `ZeroEngine.Multiplayer.Presence` | Engine-free 32-seat MTU-safe pointer presence (`PointerPresenceAuthority`/`Mirror`), chat & danmaku (`ChatTextSanitizer`, `ChatCommandRegistry`, `ChatAuthorityService`, `ChatClientStore`), `SeatFocusRegistry`, and `PresenceDiagnostics` | Core, Replication (no Unity engine reference) |
| `ZeroEngine.Multiplayer.Configuration` | Unity `MultiplayerSessionConfig` asset | Core + Unity |
| `ZeroEngine.Multiplayer.Local` | LocalDirect development room service, cross-process `FileLocalRoomDirectoryStore`, `LocalLatencySimulator`, and launch descriptor | Core only |
| `ZeroEngine.Multiplayer.Presentation` | Engine-free read-only state, MVVM lobby/run/seat ViewModels, `SeatVisualPalette`, `OptimisticValueState`, and `OptimisticPendingSet` | Core, Replication (no Unity engine reference) |
| `ZeroEngine.Multiplayer.Recovery` | Active-player and transition gates, reconnect tickets, snapshot transfer, `RateLimitedSnapshotPump`, idempotent receipt recovery, and storage ports (`ICheckpointEnvelopeStore`, `IReceiptInboxStore`) | Core, Protocol, and Replication (no Unity engine reference) |
| `ZeroEngine.Multiplayer.FishNet` | FishNet connection (`ListenHost` + `DedicatedServer`), pluggable `IFishNetRemoteIdentityResolver`, `EpochSyncVarBinder<TState>`, `StructuredProtocolCompatibilityValidator`, authenticated 2PC/pause/snapshot/receipt & `FishNetPresenceChannel` (`IBroadcast`), `FishNetLatencyProvider`, `PresenceSupportBundleExtensions` | Enabled only when the supported FishNet package is present |
| `ZeroEngine.Multiplayer.Steam` | Single-owner Steam runtime, lobby/room-code/moderation service, and opt-in `ISteamPingApi` / `ISteamAvatarApi` / `ISteamTextFilterApi` adapters | Enabled for desktop standalone targets when the supported Steamworks.NET SDK is present |
| `ZeroEngine.Multiplayer.UI` | Optional Prefab-driven UGUI lobby/HUD/overhead binders (`ZE_MULTIPLAYER_HAS_UI >= 2.10.0`), offscreen teammates (`>= 2.12.0`), and pointer/chat/danmaku/avatar/hardware-cursor binders (`ZE_MULTIPLAYER_HAS_UI_PRESENCE >= 2.17.0`) | Enabled only when `com.zerogamestudio.zeroengine.ui >= 2.10.0` is present |
| `ZeroEngine.Multiplayer.UI.InputSystem` | Optional `InputSystemPointerSampler` and IME composition provider bridge | Enabled only when `com.zerogamestudio.zeroengine.ui >= 2.10.0`, `com.unity.inputsystem`, and `ENABLE_INPUT_SYSTEM` are present |
| `ZeroEngine.Multiplayer.Localization` | Optional `IMultiplayerTextResolver` adapter for `ZE.Localization` | Enabled only when `com.zerogamestudio.zeroengine.localization >= 2.1.0` is present |
| `ZeroEngine.Multiplayer.TcePresentation` | Optional `ReplicatedTceVisualChannel` bridging `EpochVersionedMirror` and `TceVisualFrame` | Enabled only when `com.zerogamestudio.zeroengine.tce.presentation >= 0.5.0` is present |
| `ZeroEngine.Multiplayer.GameFeel` | Optional engine-free `ReplicatedFeedbackGate` and `RemoteFeedbackPolicy` bridging `FeedbackCoordinator` | Enabled only when `com.zerogamestudio.zeroengine.gamefeel >= 0.14.0` is present |
| `ZeroEngine.Multiplayer.Preview` | Optional `MultiplayerFeatureGatePolicy` bridging `FeatureGateRuntime` | Enabled only when `com.zerogamestudio.zeroengine.preview >= 0.2.0` is present |
| `ZeroEngine.Multiplayer.Persistence` | Optional engine-free `AtomicCheckpointEnvelopeStore<T>` and `AtomicReceiptInboxStore<T>` bridging `ZeroEngine.Persistence.Core` | Enabled only when `com.zerogamestudio.zeroengine.persistence >= 2.3.0` is present |
| `ZeroEngine.Multiplayer.ModSystem` | Optional `ModManifestFingerprintProvider` feeding active mod digests into structured handshake | Enabled only when `com.zerogamestudio.zeroengine.modsystem >= 0.4.0` is present |
| `ZeroEngine.Multiplayer.Dlc` | Optional `DlcEntitlementFingerprintProvider` feeding DLC ownership/install digests into structured handshake | Enabled only when `com.zerogamestudio.zeroengine.dlc >= 2.0.0` is present |
| `ZeroEngine.Multiplayer.Audio` | Optional `ReplicatedAudioGate` deduplicating one-shot SFX and managing entity-scoped audio loops | Enabled only when `com.zerogamestudio.zeroengine.audio >= 2.3.0` is present |
| `ZeroEngine.Multiplayer.FogOfWar` | Optional engine-free `ReplicatedVisionFilter` enforcing per-seat or shared-team visibility admission | Enabled only when `com.zerogamestudio.zeroengine.fogofwar >= 0.3.0` is present |
| `ZeroEngine.Multiplayer.Achievement` | Optional `ReplicatedAchievementGate` enforcing seat-scoped idempotent achievement triggers | Enabled only when `com.zerogamestudio.zeroengine.achievement >= 1.0.0` is present |
| `ZeroEngine.Multiplayer.Combat` | Optional engine-free `CombatContinuousDescriptorBridge` and `CombatProjectileMotionBridge` projecting `BeamKernel`, `ProjectileKernel`, and `PartMotionKernel` into continuous replication descriptors | Enabled only when `com.zerogamestudio.zeroengine.combat >= 3.2.0` is present |
| `ZeroEngine.Multiplayer.Festival` | Optional engine-free `ReplicatedFestivalState` and `FestivalSessionSyncBridge` synchronizing host `FestivalService` snapshots with monotonic epoch/sequence admission and clean teardown restoration | Enabled only when `com.zerogamestudio.zeroengine.festival >= 0.4.0` is present |

`IdempotentReceiptLedger<TReceipt>` tracks pending, applied and acknowledged deliveries. The consumer validates the payload and supplies its stable ID, fingerprint and equality rule. After committing the reward, mark it applied. Use `CopyState` to save all three collections from one point in time and `Restore` to validate the complete snapshot before replacing live state.

Game-specific authority, entity replication, save/checkpoint state, content manifests, and UI remain in each consumer's `IMultiplayerGameAdapter`. The package does not claim to synchronize arbitrary gameplay automatically.

`CreateRoomAsync(CancellationToken)` uses the configured lobby defaults. The overload accepting a `RoomCreatePolicy` adds a copied set of game-owned lobby metadata and an optional `RoomPasswordAccess` descriptor. Creation retries retain that policy. A separate create call supplies a fresh policy. The Steam adapter rejects keys that collide with its prefixed session and access metadata and limits custom metadata values to 255 characters. The consumer's host authenticator checks `RoomSnapshot.PasswordAccess` before admitting a player.

`SteamRoomService` implements `IRoomDirectory` and `ILobbyReadinessService`. Public room queries match the compatibility descriptor and game-owned metadata filters. The result contains open seats and the password marker. Each lobby member can write its own Ready status with the service's metadata prefix and the suffix `ready_v1`. If the Steam data operation throws, the write reports `PlatformUnavailable` and preserves the member's last successful local value for that session. Leaving clears that value. `IsMemberReady` returns false when Steam cannot verify membership or read a remote member's value. The caller owns game-specific minimum player counts and start rules.

Use the original Steam service constructor for production defaults. An injected `ISteamLobbyApi` and `IOperationTimer` allow deterministic verification of room operations and their deadlines. The service owns the supplied lobby API and disposes it when closed.

## Presence, cross-platform contracts & compatibility boundaries

- **Capability negotiation**: Presence features reserve bits 32–38 (`PresenceCapabilities` in `Core`), leaving bits 0–31 for consumer games. After `StructuredHandshakeEvaluator` accepts a peer, `PresenceCapabilityNegotiator.ResolveEffective` computes the exact mutual intersection so 0.17.0 peers receive zero Presence wire broadcasts.
- **Cross-platform defaults**:
  - **DedicatedServer**: `IDedicatedServerConnectionDriver`, `SessionTopology.DedicatedServer`, empty-`HostId` safe `RoomSnapshot.IsHost`, `localSeatIndex = -1` in Presence/Session, and `ModerationActorKind.ServerAuthority`.
  - **Mobile / Console**: `NormalizedContentRect` + `SemanticTargetId`, touch multi-finger/focus-loss hide, per-recipient `ICommunicationPrivilegePolicy` with fail-closed `ITextModerationFilter`, `richText = false` untrusted TMP isolation, and opt-in desktop-only `MultiplayerHardwareCursorScope` (`#if UNITY_STANDALONE || UNITY_EDITOR`) that coexists cleanly with `ZeroEngine.Display 2.3.0`.
  - **Room codes, latency & avatars**: `RoomCodeUtility` (6–8 chars, `0/O/1/I` excluded, Turkish-`i` safe), `FileLocalRoomDirectoryStore` (cross-process no-Steam code discovery), `QuickJoinRoomSelector`, `IRoomLatencyEstimator` / `ISessionLatencyProvider`, and `IPlayerAvatarProvider` / `AvatarImageData` (`checked` <= `512x512`).
- **Backward compatibility**: All existing constructors (`RoomMember` 4p, `RoomListing` 5p, `RoomSnapshot` 17/18p, `SeatRecord` 10p / `With` 7p, `SteamRoomService` 5p, `MultiplayerSeatBadgeModel`, `IMultiplayerLobbyCommandHandler`, `MultiplayerLobbyViewBinder.Bind`) and enum numeric values are preserved unchanged. `ZeroEngine.Multiplayer.UI` gates 2.17 widgets strictly under `ZE_MULTIPLAYER_HAS_UI_PRESENCE` (`com.zerogamestudio.zeroengine.ui >= 2.17.0`) and never alters existing serialized fields on `MultiplayerLobbyViewBinder`.

## Optional dependency baseline

The package itself has no hard networking UPM dependency, so `Core`, `Configuration`, `Local`, `Presentation`, and editor tooling compile without a networking SDK. The FishNet and Steam sources use the same SDK guards as their assemblies.

The POB G1 SDK combination uses these pinned sources.

| Dependency | Version | Pinned source commit |
| --- | --- | --- |
| FishNet | 4.7.4 | `a2e2c3e12f5f4e18c96e402113e14030ae7849f0` |
| FishySteamworks | 4.1.1 | `21e858249249e2c322365fe9fefbe865f290b0d9` |
| Steamworks.NET | 2024.8.0 | `a2fc889ab2672981ec3e6225d551d86ce6923121` |

FishNet UPM uses the `[4.6.15,5.0.0)` version definition and references
`FishNet.Runtime`. Steamworks UPM uses `[2024.8.0,2025.0.0)` and the
`com.rlabrecque.steamworks.net` assembly on desktop Standalone targets.
Pin the SDK sources so consumers run the verified combination.

```json
"com.firstgeargames.fishnet": "https://github.com/FirstGearGames/FishNet.git?path=/Assets/FishNet#a2e2c3e12f5f4e18c96e402113e14030ae7849f0",
"com.rlabrecque.steamworks.net": "https://github.com/rlabrecque/Steamworks.NET.git?path=com.rlabrecque.steamworks.net#a2fc889ab2672981ec3e6225d551d86ce6923121"
```

The POB Assets route imports Steamworks.NET 2024.8.0 under
`Assets/com.rlabrecque.steamworks.net`. It uses that same assembly name
and the existing Standalone `STEAMWORKS_NET` opt-in. This opt-in applies
when Steamworks.NET is absent from the UPM graph. With a registered
Steamworks UPM package, the UPM version gate decides whether the Steam
adapter and its tests can compile. Use one Steamworks installation per
consumer.

FishySteamworks 4.1.1 uses its upstream release asset (SHA-256
`5698D16BD29B8B08D35E12A9B817CE69992F70D7C14B64810961691ECD9AFC57`)
on the POB Assets route. The upstream Git root omits the transport
source. The nested package does not define a Unity assembly.

Historical Unity 2022.3.62f3 verification used FishNet 4.7.2 at
`de19b5d66459f60400ffd0edc443c4da173a01e7` and the listed Steamworks
sources. It passed 75 package tests with the SDKs and 71 applicable
core and configuration tests without the SDKs. The current G1
gate uses Unity 6000.6 with the pinned sources above.

## Core flow

1. Construct `MultiplayerSessionCoordinator` with any `IMultiplayerSessionSettings`, an `IPlatformRoomService`, an `INetworkConnectionDriver`, and an `IMultiplayerGameAdapter`. Unity projects normally pass `MultiplayerSessionConfig`; pure tests and headless hosts may use a plain .NET implementation.
2. Initialize, create or join, and consume `MultiplayerSessionSnapshot` or `MultiplayerViewState` from project UI.
3. `PrepareSessionAsync` runs before the selected transport starts, so the project can load and register its network scene without racing the first connection. `SynchronizeLocalAsync` runs after the connection is established and must wait for the authoritative local snapshot before the client becomes `Ready` or returns to `InGame`.
4. A client may learn that the host started through platform room metadata. A project with a static development descriptor instead calls `ConfirmRemoteSessionStarted` from its authenticated server-to-client game message; the call is generation-checked and idempotent.
5. Server-side peer synchronization and restoration use `SynchronizePeerAsync` and `RestorePeerAsync`. An unexpected in-game client disconnect automatically refreshes the room, reconnects the same host/session/generation, and waits for `SynchronizeLocalAsync` before restoring `InGame`.
6. The package never reads game-specific state.

Use a `SessionOperationQueue<TKind>` alongside the coordinator for entry work owned
by a game adapter. `Start` claims an idle queue. `StopAsync` invalidates callbacks,
cancels and drains entry work, then runs transport stop and cleanup. A failed stop
keeps the start barrier until cleanup succeeds on retry.

Consumers can extend `ProtocolHandshakeAuthenticator` with an
`IProtocolHandshakeWire` mapping their existing FishNet broadcasts. Preserve the
concrete broadcast names and fields when migrating an existing wire contract.
The adapter supplies compatibility, seat authorization, and reconnect-ticket
policy. `FishNetNetworkSimulator` enables developer transport conditions in the
Editor and Development builds. `SessionSupportBundleWriter` exports redacted
diagnostics with a `SessionSupportEventRing` and typed extension fields. The writer uses Unity's built-in
`com.unity.modules.jsonserialize` module.

Host room services may implement `IRoomStatePublisher`; the coordinator then publishes `InRoom`, `Ready`, `Starting`, rollback, and `InGame` state without exposing platform APIs to UI or game code. A room service used by `MultiplayerBootstrap` as a FishNet host must implement `IRemoteConnectionAuthorizer`. The bootstrap wires this automatically: Steam re-reads current Lobby metadata and membership before admitting an authenticated FishySteamworks identity, while LocalDirect accepts only the explicitly configured development identity.

`MultiplayerSessionConfig` exposes room sizing, operation timeouts, compatibility metadata, transport defaults, logging, and reconnect limits without leaking Unity into Core. Existing serialized config assets migrate from the former Core assembly through `MovedFrom`. Its default reconnect schedule is three attempts with 0.5/1.5/3 second delays, four seconds per attempt, an 18 second client deadline, and a 20 second server seat grace period.

## Steam ownership

One `SteamRuntimeOwner` is the only component allowed to call `SteamAPI.Init`, `SteamAPI.RunCallbacks`, and `SteamAPI.Shutdown`. FishySteamworks only initializes relay access and remains subordinate to that runtime. Projects with an existing Steam manager must remove it or provide an explicit replacement runtime before enabling this path.

Run **Window > ZeroEngine > Multiplayer > Validate Setup** before testing. For a LocalDirect scene it checks the session config, NetworkManager, driver, Tugboat, and Build Settings. For Steam it additionally checks the unique runtime owner, FishySteamworks, legacy owners, and lifecycle call sites.

## LocalDirect sample and launcher

The local launcher uses Editor UI section titles. Its Dashboard route remains `multiplayer-local-launcher`.

Import **LocalDirect Room UI** from Package Manager, follow its README to create a blank FishNet scene, and build a player. Then open **Window > ZeroEngine > Multiplayer > Local Launcher**, select the executable, and launch Host, Client, or both. Each process receives an explicit room/session/compatibility descriptor and a unique log path. A successful blank synchronization emits `ZEROENGINE_M2_READY` in both logs.

Real Steam remains a manual two-account test: compile/setup validation and LocalDirect dual-process testing do not prove overlay, friend invitation, relay connectivity, or account entitlement.

The preceding `0.2.0` GalleryKeeper Unity 6000.3.10f1 integration recorded 67 package EditMode tests inside its 110-test integrated EditMode suite. Its Development Player dual-process smoke covered `Ready`, authoritative start, an unexpected client disconnect, reconnect, restored snapshot, full puzzle completion, and leave. Consumer projects must rerun their own integration gates before updating their pinned commit; this historical result does not replace current-Editor dependency validation or the real Steam matrix.

## Temporary local development

During package development only, add this package to a consumer project's `Packages/manifest.json` with a `file:` URL and add `com.zerogamestudio.zeroengine.multiplayer` to `testables` when package tests need to run.

Shared and production branches must instead use a tested commit:

```json
"com.zerogamestudio.zeroengine.multiplayer": "https://github.com/ZeroGameStudio-CN/zeroengine.git?path=com.zerogamestudio.zeroengine.multiplayer#<tested-commit>"
```


## Consolidation Editor entry

The 0.3.1 candidate places the local launcher and read-only setup validation in
`ZGS / 工作台 → 多人会话`. Dashboard remains optional: project tools may call
`LocalMultiplayerLauncher.Open()` and `MultiplayerSetupValidator.ValidateInstalledSetup()`
directly. Editor UI is an Editor-only dependency; the runtime core and Local,
FishNet and Steam contracts are unchanged.

## Resolved visual motion

`ZeroEngine.Multiplayer.Motion` is an optional engine-free assembly with no Core,
Unity, FishNet, TCE, or game dependency. It consumes `MotionSnapshot` descriptions
and evaluates display poses with `MotionPrediction`. `MotionCurve` preserves
weighted handles, step tangents, and clamp/loop/ping-pong wrapping.

Flight descriptions compose authoritative steering, speed curves, and delayed
gravity. Parabola and follow-anchor descriptions use their own resolved inputs.
Callers supply selected target/anchor poses, resolved speed, curve ages, the
original fixed step, and explicit physics/domain/velocity scales. The kernel
never searches for targets, reads physics, applies damage, or retires an entity.
Use a new snapshot for authority corrections and clock/phase changes; keep
admitted curve arrays immutable while a prediction is in use.

`Sample(seconds)` commits whole original steps and evaluates a fractional copy
for rendering. Continuation is bounded to three seconds. `Matches(next)` checks
whether a fresh authority snapshot needs a semantic revision; transport identity,
epoch/revision rejection, baselines, resource loading, and lifetime remain with
the existing replication and game adapters. `Follow(displayAnchor, facing)` lets
a consumer use its already interpolated anchor instead of stale network poses.

Run `ZeroEngine.Multiplayer.Tests.Motion.Editor` in Unity, or the same engine-free
cases with `dotnet test com.zerogamestudio.zeroengine.multiplayer/Tools~/Motion.Tests/Motion.Tests.csproj`.
A passing kernel run does not establish consumer integration or visual acceptance.

## Replication primitives

`ZeroEngine.Multiplayer.Replication` is an optional, engine-free assembly for
wrap-safe sequence/revision admission, 64-bit entity identities and pooled
generations, and bounded presentation lease ordering/baselines/tombstones.
It references neither Core session orchestration, Unity, FishNet nor a game.
Consumers validate their payloads and project policy before passing an identity
or `ReplicatedLeaseUpdate`. Resource loading, gameplay and rendering stay in adapters.

Consumers supply monotonically ordered instance IDs within an epoch; the
bounded retirement floor rejects late events for retired instances. Payload
validation and active/tombstone budgets belong to the consumer.
`SlidingWindowEventLedger` retains 64 recent event positions. `TrailingSequenceGate`
and `TickWindowValidator` validate relative input positions across wrap-around.
`SessionEpochTracker` scopes client lifetimes. `EpochVersionedMirror<TState>`
combines epoch, event, revision, and instance lifetime admission for consumer payloads.
Run `ZeroEngine.Multiplayer.Tests.Replication.Editor` for focused Unity cases.

`PredictionTimingLease` owns the temporary FishNet tick/physics, server-input
queue and replicate-state settings for a session. Consumers supply the tick
rate and input budget, then dispose the lease on session teardown.
`ISteamRuntime` lets an existing project Steam owner supply availability and
identity; `ISteamInviteRouter` shares invitation routing without creating a
second Steam initialization or callback pump.
