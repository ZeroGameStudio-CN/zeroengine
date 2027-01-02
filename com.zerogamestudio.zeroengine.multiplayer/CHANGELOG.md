# Changelog

## [0.20.0] - 2027-01-01
### Added
- **ZeroEngine.Multiplayer.Protocol** (engine-free):
  - `DeterministicRngStream`, `DeterministicSeedScope`, and `DeterministicRngState` (SHA-256 + PCG32 order-independent sub-stream derivation by `(SessionSeed, RoomEpoch, Domain, LocalKey)` with weighted picks, shuffles, and state snapshot/restore).
- **ZeroEngine.Multiplayer.Replication** (engine-free):
  - `ReplicatedRoomPropRegistry`, `RoomPropState`, `RoomPropRole`, and `RoomCueEvent` (lightweight room-scoped prop/ally/destructible/scenery/timeline state and monotonic cue replication with late-join baselines and terminal immutability).
- **ZeroEngine.Multiplayer.Session** (engine-free):
  - `EncounterAuthorityController` (`RoomPrimary` and `NestedSubEncounter` lifecycle `Idle -> Gated -> Active -> Settled[Cleared | FailedTimeout | FailedObjective | Aborted | Skipped]`, sub-phase replication, and exit/reward settlement flags).
  - `SynchronizedEncounterTimer` (session-pause-aware authoritative countdown/stopwatch integrated with `CoopSessionPauseController`, party-wide synced `TimeScale`, and bounded client extrapolation).
  - `PartyPresenceGate` (`AllActiveSeats`, `Quorum`, `AnySeatWithCountdown` region readiness gate with automatic disconnect/dormant/downed re-evaluation).
  - `SessionAuthorityScope` and `MultiplayerSideEffectGuard` (generalized fail-closed `LocalOwned / HostAuthoritative / GuestPending / GuestReadOnly` session authority lock).
- **ZeroEngine.Multiplayer.Recovery** (engine-free):
  - `OrderedRecoveryPipeline`, `RecoveryPipelineStage` (`SessionMetaAndRoute -> RoomCommit -> RoomStateBaseline -> PlayerState -> PostRestoreCatchup`), `IRecoverySnapshotParticipant`, `IRoomStateSnapshotParticipant`, and `RecoverySectionEnvelopeCodec` (SHA-256 verified multi-section recovery bundles enforcing strict stage barriers).
- **ZeroEngine.Multiplayer.Persistence** (engine-free, `ZE_MULTIPLAYER_HAS_PERSISTENCE`):
  - `MultiplayerSaveSlotIsolationGate` (session-scoped solo save slot write/delete isolation orthogonal to corruption locks).
- **ZeroEngine.Multiplayer.Narrative** (new optional engine-free assembly gated by `ZE_MULTIPLAYER_HAS_NARRATIVE`):
  - `NarrativeSessionPolicyGate` (`AllowedLocal / HostAuthoritativeOnly / PerSeatReadOnly / BlockedInMultiplayer` policy evaluation isolating solo narrative saves and remote conversation boundaries).
- **ZeroEngine.Multiplayer.FishNet** (`ZEROENGINE_MULTIPLAYER_FISHNET`):
  - `FishNetFacilityTransactionChannel` and `RoomChannelWireBounds` (session-level `IBroadcast` channels for modal facility transactions, interactive object claims/deltas, encounters, timers, room props, and room cues).

## [0.19.0] - 2026-12-31
### Added
- **ZeroEngine.Multiplayer.Core** (engine-free):
  - `RoomSnapshot.WithConnectionAddress(string)` additive helper preserving password access and snapshot metadata.
  - Additive 4-parameter `HostConnectionOptions(RoomId, SessionId, long, string connectionAddress)` constructor and `ConnectionAddress` property (preserving legacy 3-parameter constructor); `MultiplayerSessionCoordinator.CreateRoomAsync` now forwards `_room.ConnectionAddress`.
- **ZeroEngine.Multiplayer.FishNet**:
  - `FishNetIdentityBridge.SetRelayUserIdResolver(Func<NetworkConnection, string>)` for explicit fail-closed `TransportMode.Relay` identity resolution, plus `IsPlatformAuthenticated` returning `true` for `TransportMode.Relay` (preserving `SteamP2P`, `LocalDirect`, and `IFishNetRemoteIdentityResolver` override semantics).
  - `FishNetConnectionDriver.UpdateConnectionEndpoint(string address, ushort? selectedPort = null)` for clean endpoint updates across `relocate` without re-wiring component references.
- **ZeroEngine.Multiplayer.Editor**:
  - `MultiplayerSetupValidator` accepts any loaded `FishNet.Transporting.Transport` subclass for `TransportMode.Relay` instead of falsely requiring `Tugboat` or `SteamRuntimeOwner`.
### Fixed
- **ZeroEngine.Multiplayer.Core**: Adopt updated non-empty `RoomSnapshot.ConnectionAddress` in `MultiplayerSessionCoordinator.ReconnectClientAsync` (including lagging-generation refreshes) and preserve active `ConnectionAddress` across partial room snapshots in `MergeConnectionPhases`, enabling seamless Relay `relocate` node failover during client reconnect.
- **ZeroEngine.Multiplayer.FishNet**:
  - Fail closed with `MultiplayerErrorCode.IdentityRejected` when `TransportMode.Relay` has no resolver or resolver returns blank/throws (never falling back to untrusted `LocalDirect` identities), and clear stale resolvers on `FishNetIdentityBridge.Configure(...)` route switches.
  - Filter `FishNetConnectionDriver` `Multipass` connection state callbacks by selected `TransportIndex`, synchronize `Multipass.SetClientTransport` on start/stop, forward `HostConnectionOptions.ConnectionAddress` in `TransportMode.Relay`, and clear all transient client/server state on `Configure`/`Start*`/`Stop*` so dual-track `Multipass` route switches and disconnect/relocate/reconnect cycles leave zero state residue.

## [0.18.0] - 2026-12-29
### Added
- **ZeroEngine.Multiplayer.Presence** (new engine-free assembly; references ONLY `Core` and `Replication`):
  - **Pointer Presence**: `PointerPresenceModels`, `PointerWorldBounds`, `PointerQuantizer` (16-bit normalized and bounded World2D/World3D quantization rejecting `NaN`/`Inf`/zero-extent/OOB), `PointerPresenceBudgetConfig` (tiered 1–4P / 5–8P / 9–16P / 17–32P Hz and MTU-safe `<=1024B` budgets), `PointerPresenceAuthority` (ListenHost + DedicatedServer `localSeatIndex = -1`, monotonic `GateGeneration`, per-seat `MessageSequenceGate` ingress guard before `LatestPoseSlot[32]`, per-seat token-bucket rate limiter, fair round-robin MTU-safe batched pose pump), and `PointerPresenceMirror` (wrap-safe `uint` sequence skipping `0u`, cross-channel `Hide`/`GateGeneration`/`Baseline` watermarks, revoked-occupancy floor, first-frame snap, adaptive distance-boost exponential smoothing, Touch/VirtualCursor idle fade-out).
  - **Chat & Danmaku**: `ChatModels`, `ChatTextSanitizer` (`netstandard2.1` `StringInfo` grapheme + UTF-8 dual truncation without `System.Text.Rune`, stripping BOM/C0/C1/Bidi/lone surrogates and capping Zalgo combining marks), `ChatCommandRegistry` (quoted args, `#seat` targets, non-leaking unknown `/cmd`, built-in `/help`, server-authoritative idempotent `/roll [NdM]`, `/kick` hook), `ChatAuthorityService` (sliding-window rate limit, sync/bounded-async fail-closed `ITextModerationFilter` with pending caps and `(Epoch, OccupancyGeneration)` re-checks, per-recipient `ICommunicationPrivilegePolicy` filtering, single authoritative `(Epoch, MessageId)` Chat + Danmaku source, server-originated system messages/danmaku), and `ChatClientStore` (count + UTF-8 byte-capped channel rings, dedup, unread tracking, `ClearChannel` `All` rebuild, Up/Down input history).
  - **Focus & Diagnostics**: `SeatFocusRegistry` (keyed by `(ObserverSeat, ObserverOccGen, TargetSeat, TargetOccGen)`, bidirectional cleanup on observer/target revoke and seat reuse, multi-watcher `GetWatcherCount`/`GetWatchersOf`, visibility filter, monotonic baseline snapshots) and `PresenceDiagnostics` (thread-safe redacted numeric metrics).
- **ZeroEngine.Multiplayer.Core** (engine-free):
  - `PresenceCoreContracts` (`PresenceCapabilities` reserved bits 32–38, `PresenceCapabilityNegotiator`, `RoomSeatKind`, `RoomClosedReason`, `SessionTopology`, `AuthorityRole`, `ModerationActorKind`, `UserIdentityKey`, `RoomSnapshotMetadata`, `SeatCapacitySummary`, `KickTargetDescriptor`, `IRoomModerationService`, `IBotSeatController`).
  - `RoomCodeUtility` (6–8 char `RandomNumberGenerator` codes excluding `0/O/1/I`, ASCII Turkish-`i`-safe normalization), `IRoomCodeDirectory`, `QuickJoinRoomSelector` + `DirectoryQueryGenerationGate`.
  - `CommunicationPolicyContracts` (`ICommunicationPrivilegePolicy`, `ConfigurableCommunicationPrivilegePolicy`, `ITextModerationFilter`, `ICommunicationReportSink`).
  - `LatencyAndAvatarContracts` (`IRoomLatencyEstimator`, `ISessionLatencyProvider`, `RoomLatencyEstimate`, `SessionPeerLatency`, `IPlayerAvatarProvider`, `AvatarImageData` with `checked(w*h*4)` <= `512x512` immutable copy & `TopDownRowOrder`).
  - `DedicatedServerContracts` (`IDedicatedServerConnectionDriver`, `DedicatedServerConnectionOptions`) and `MultiplayerSessionCoordinator.StartDedicatedServerAsync` / `DisbandRoomAsync` / per-peer `RestorePeerAsync` cancellation / authoritative terminal `KickedByHost` & `RoomDisbanded` convergence across all session phases.
- **ZeroEngine.Multiplayer.Protocol & Session** (engine-free):
  - Tail-appended `HandshakeRejectionCode.KickedByHost` and `RoomDisbanded`.
  - `AuthenticatedSeatRegistry` `OccupancyGeneration`, `TryBindBotSeat`/`TryReleaseBotSeat`, `TryRevokeSeat` (handling both `Connected` and `DisconnectedGrace`), and `GetCapacitySummary()`.
  - `HostKickedPeerGuard`, `CompositeRemoteConnectionAuthorizer`, and `RoomModerationAuthority`.
- **ZeroEngine.Multiplayer.Presentation** (engine-free):
  - `SeatVisualPalette` (32 unique colors + 8 rotating `SeatSymbolShape` + `"P1".."P32"` badges), `OptimisticValueState` (Mode A `AckSequence` & Mode B `SingleInFlightRefresh`), `OptimisticPendingSet`, and bot/DedicatedServer/room-code/moderation extensions on `MultiplayerLobbyViewModel` & `MultiplayerViewState`.
- **ZeroEngine.Multiplayer.Local** (engine-free):
  - `ILocalRoomDirectoryStore`, cross-process atomic `FileLocalRoomDirectoryStore`, `LocalLatencySimulator`, and `IRoomCodeDirectory`/`IBotSeatController`/`IRoomModerationService` implementations on `LocalDevelopmentRoomService` (plus fixing `RebuildSnapshot` to preserve `PasswordAccess` and `RoomSnapshotMetadata`).
- **ZeroEngine.Multiplayer.Steam**:
  - Opt-in versioned lobby metadata (`<prefix>code_v1`, `<prefix>ploc_v1`, `<prefix>close_reason_v1`) with 255-char safety & 13+ guest `FormatSeats` pre-check, server-side `code_v1` search (`IRoomCodeDirectory`), `ISteamPingApi`/`SteamPingLocationEstimator` (`factor=1.0f`, relay-ready re-publish, self-host `0ms`), `ISteamAvatarApi`/`SteamAvatarProvider`, and `ISteamTextFilterApi`/`SteamTextModerationFilter` sharing the single `SteamRuntimeOwner`.
- **ZeroEngine.Multiplayer.FishNet**:
  - `FishNetPresenceChannel` (transport-neutral `RegisterBroadcast` bridge for Pointer/Chat/Danmaku/Focus/Kick/Disband with capability gating, ListenHost single-delivery, DedicatedServer support, and isolated pose pump), `FishNetLatencyProvider`, `PresenceSupportBundleExtensions`, `IFishNetRemoteIdentityResolver`, `IDedicatedServerConnectionDriver` support, and `HostKickedPeerGuard` wired into both `CompositeRemoteConnectionAuthorizer` and `ProtocolHandshakeAuthenticator.AdmitPeer`.
- **ZeroEngine.Multiplayer.UI & ZeroEngine.Multiplayer.UI.InputSystem** (`ZE_MULTIPLAYER_HAS_UI_PRESENCE >= 2.17.0`):
  - `MultiplayerPointerOverlayBinder`, `MultiplayerChatAndDanmakuBinder` (`richText = false` untrusted fields, IME/mobile submit guard, console free-text gating, single Chat+Danmaku stream), `MultiplayerAvatarCache` (ref-counted LRU + `SubsystemRegistration` reset), opt-in `MultiplayerHardwareCursorScope` (`#if UNITY_STANDALONE || UNITY_EDITOR`), `IPointerInputSampler` + `LegacyPointerInputSampler`, additive `IMultiplayerLobbyPresenceCommandHandler` / `BindPresenceCommands`, and isolated companion `ZeroEngine.Multiplayer.UI.InputSystem` assembly (`InputSystemPointerSampler`).
### Fixed
- **ZeroEngine.Multiplayer.Core**: Fix `RoomSnapshot.IsHost` empty-`HostId` bug on DedicatedServer (`!HostId.IsEmpty && HostId == userId`), prevent `OperationCanceledException` from clobbering terminal `KickedByHost`/`RoomDisbanded` reasons, and ensure `NeedsHostLeaveConfirmation` checks `HumanMemberCount > 1` (excluding Bots).
- **ZeroEngine.Multiplayer.Steam**: Allow post-start authoritative seat removal and disband in `PublishRoomState` while rejecting newcomer swaps with `SeatClaimed`; preserve Bot seats in `ProjectSeats` instead of flipping them to `Disconnected`.
### Compatibility
- Zero new UPM `dependencies`; all legacy constructors (`RoomMember` 4p, `RoomListing` 5p, `RoomSnapshot` 17/18p, `SeatRecord` 10p / `With` 7p, `SteamRoomService` 5p, `MultiplayerSeatBadgeModel`, `IMultiplayerLobbyCommandHandler`, `MultiplayerLobbyViewBinder.Bind`) and enum numeric values are preserved strictly additive/append-only.

## [0.17.0] - 2026-12-29
### Added
- **ZeroEngine.Multiplayer.Combat** (engine-free):
  - `ArenaMatchRuleset`, `ArenaMatchMode`, `ArenaMatchPhase`, `ArenaSeatLoadoutSelection`, `ArenaSeatSnapshot`: transport-neutral, zero-allocation-per-tick multi-seat arena match state machine supporting 2–8 seats (`Duel1v1`, `TeamDeathmatch` 2v2/3v3/4v4, `FreeForAll` 3–8P), an authoritative `Preparation` weapon/class loadout locking phase (early start on all locked or auto-lock on timeout), BO1/BO3/BO5 rounds, simultaneous multi-KO draw resolution, non-blocking disconnect elimination for 3–8P arenas, and mutual rematch returning cleanly to `Preparation`.
- **ZeroEngine.Multiplayer.Replication** (engine-free):
  - `MultiplayerPresentationBudgetPolicy`, `MultiplayerPresentationBudgetTier`, `MultiplayerPresentationCueImportance`, `MultiplayerPresentationBudgetSnapshot`: deterministic 1–8+ player adaptive visual/bandwidth scaler (`Standard` 1–4P, `Crowd` 5–6P, `LargeCrowd` 7–8P) that throttles and spatially culls remote secondary/cosmetic cues while unconditionally preserving local player feedback and gameplay/critical cues.
### Changed
- **ZeroEngine.Multiplayer.Core**: Raise `MultiplayerSessionCoordinator.MaxConcurrentPeerRestores` from 4 to 8 so up to 8 simultaneous peer recoveries complete concurrently without cascading timeouts.

## [0.16.3] - 2026-12-28
### Fixed
- **ZeroEngine.Multiplayer.Steam**: Publish host-authoritative seat assignments (`<prefix>seats`) in Steam lobby metadata so 3–4 player Steam lobbies converge on identical `SeatIndex` across Host, existing guests, and late-joining guests (fixing split-brain `InvalidSessionIdentity` handshake rejection when smaller SteamIDs join or earlier seats depart); allow cold/uncached lobbies to complete `JoinLobby` before metadata validation (`OnLobbyEntered` -> `BuildSnapshot` still rejects and leaves invalid lobbies); surface `RoomEventType.HostLeft` on silent lobby owner migration; detect `ConnectionPhase` changes in `SyncCurrentRoomMembers`.
- **ZeroEngine.Multiplayer.Core**: Handle `RoomEventType.HostLeft` for the active room even when guest `SessionGeneration` leads cached Steam metadata.
- **ZeroEngine.Multiplayer.FishNet**: Fail closed in `FishNetIdentityBridge.ResolveRemoteUser` when a custom `LocalDirect` resolver returns empty instead of misattributing to the fallback user ID.
- **ZeroEngine.Multiplayer.Combat**: Add `ReplicatedBeamMirror.ClearAtSequence(epoch, clearSequence)` so reliable clear paths prune active beams while advancing the sequence watermark (preventing delayed unreliable packets from resurrecting ghost beams).
- **ZeroEngine.Multiplayer.RenderUrp**: Add `ReplicatedSilhouetteOutlineDriver.HasActiveOutline(Renderer)` and `Reapply()` so per-layer weapon material blocks can coordinate cleanly with active silhouette outlines.

## [0.16.2] - 2026-12-27
### Fixed
- **ZeroEngine.Multiplayer.RenderUrp**: Short-circuit `ReplicatedSilhouetteOutlineDriver.BindRenderers` when the bound body/weapon renderer lists are unchanged and diff-clear only removed renderers, eliminating per-frame `SpriteRimSilhouette` `RenderTexture` destruction/reallocation and `MaterialPropertyBlock` churn on outlined remote actors.
- **ZeroEngine.Multiplayer.Steam**: Keep `SeatIndex` stable in `SteamRoomService.ProjectSeats` for already-seated open-lobby members (assigning newcomers to the smallest free positive seat) so 3–4 player Steam lobbies never reshuffle seats when smaller SteamIDs join or earlier guests leave; add `SyncCurrentRoomMembers()`, `RequestLobbyMetadata(RoomId)`, and `LobbyMetadataUpdated`.
- **ZeroEngine.Multiplayer.Core / FishNet**: Emit `ConnectionEventType.PeerRejected` instead of `ConnectionEventType.Failed` when rejecting an individual remote peer in `FishNetConnectionDriver.ProcessAuthenticatedConnection` (preventing a single unauthorized/half-open peer from tearing down an active host session), avoid firing false `PeerDisconnected` while another active connection maps to the same `PlatformUserId`, and add optional `Func<NetworkConnection, string>` local-development user-ID resolver support on `FishNetIdentityBridge` for 3–4 player `LocalDirect` testing.

## [0.16.0] - 2026-12-26
### Added
- **ZeroEngine.Multiplayer.Replication** (engine-free):
  - `ReplicatedAudioSessionLedger<TKey>`: transport- and audio-backend-neutral epoch/one-shot sliding-window deduplication and multi-entity ref-counted loop ledger (consumed by `ReplicatedAudioGate` and custom project audio managers without requiring `com.zerogamestudio.zeroengine.audio`).
  - `ReplicatedVisualContracts` & `CompactVisualCodec`: compact StateDerived / Cue visual contracts and codecs — 12B `ReplicatedBloodStainState` (tier-preserving quantization at 0.28/0.65), 24B `ReplicatedBloodWorldCue` + `BloodWorldCueBudgeter` (20Hz, <=2 cues/batch, 1360B/s/observer cap, spatial coalescing, DeathBurst priority), 24B `ReplicatedBloodFloorResidueState` + 8-puddle `ReplicatedFloorResidueLedger`, 2–22B full 10-bit `ReplicatedBodyVisualState` + `BodyVisualSourceSet` matching `BodyVisualHost` merge semantics, 4B `ReplicatedAfterImageCue`, 1B `ReplicatedWeaponBloodState`, and 2B `ReplicatedOutlineState` + priority-ordered `ReplicatedOutlineArbiter`.
- **ZeroEngine.Multiplayer.Render** (`ZE_MULTIPLAYER_HAS_RENDER_VISUALS >= 1.1.1`, `ZE_MULTIPLAYER_HAS_RENDER_FLOOR_RESIDUE >= 1.2.0`):
  - `ReplicatedBloodStainDriver` (deterministic `BloodSurface` reconstruction with mandatory `FlushPending` & local drips), `ReplicatedBloodWorldPlayer` (hit/death/puddle/wet-zone playback, independent per-actor `BloodSole` footsteps, and persistent floor puddle baseline reconciliation), `ReplicatedWeaponBloodDriver` (`BloodFormation`), `ReplicatedBodyVisualDriver` (unified player/enemy `BodyVisualHost` diffing with 0.65s freeze reconnect pre-advance), and `ReplicatedAfterImageDriver` (`SpritePoseHistory`).
- **ZeroEngine.Multiplayer.RenderUrp** (new optional asmdef, `ZE_MULTIPLAYER_HAS_RENDER_URP >= 1.1.0`):
  - `LocalProxyRimLightingBinder` (zero-network `SpriteRimLighting` binding for remote proxies/enemies) and `ReplicatedSilhouetteOutlineDriver` (2B priority-arbitrated outline driver supporting both `SpriteSilhouetteOutlineRegistry` and pluggable `IReplicatedOutlineApplier` for transparent-queue single-sprite shaders).
- **ZeroEngine.Multiplayer.FishNet**: Transport-only `VisualBloodWorldBatchBroadcast`, `VisualFloorResidueBaselineBroadcast`, and `VisualAfterImageCueBroadcast` (zero Render/URP dependencies).
### Fixed
- **ZeroEngine.Multiplayer.Core**: Allow up to 4 concurrent `RestorePeerAsync` peer recoveries per session (scoped per `PlatformUserId` instead of holding the global single-slot operation lock) so simultaneous 3–4 player reconnects no longer serialize into cascading 15s timeouts, while still fencing against global session lifecycle transitions (`LeaveAsync`/`DisposeAsync`) and serializing room-snapshot phase publishes.

## [0.14.0] - 2026-12-25
### Added
- **ZeroEngine.Multiplayer.Motion** (engine-free):
  - `ActionInputEdge`, `ActionInputEdgeQueue`, `AuthorityActionEdgeDeduplicator`: multi-edge rising-edge action input queue with K-edge wire window and sliding 64-sequence idempotent server deduplication (eliminating 1-command-per-RTT combo lockouts under 50–150ms latency).
  - `SessionTimingProfile`: real-seconds-to-ticks timing contract (`Create30HzLegacy`, `Create50HzAction`) with FNV-1a protocol compatibility fingerprint.
  - `OwnerPresentationSmoother`: exponential damped owner presentation smoother that tracks true `VisibleSnapCount` separately from state mismatches.
- **ZeroEngine.Multiplayer.Combat** (engine-free):
  - `HurtboxHistoryBuffer2D`: read-only 16-sample 2D hurtbox ring buffer with bounded `<=150ms` lag-compensation rewind supporting instant melee AABB, hitscan rays, time-aligned swept straight-line projectiles, multi-part entities `(EntityId, SpawnGeneration, PartId)`, and dodge/invulnerability immunity.
  - `DuelMatchRuleset`: transport-neutral 1v1 duel state machine (BO1/BO3/BO5, countdown, round timer, simultaneous double-KO, timeout HP tiebreak, disconnect grace/forfeit, `DuelSeatReconnectSnapshot`, surrender, and atomic mutual rematch vote).
- **ZeroEngine.Multiplayer.GameFeel** (engine-free):
  - `OptimisticHitConfirmReconciler`: 3-tier causal-ID optimistic hit-confirmation deduplicator preventing double sparks/hitstop/SFX while expiring unconfirmed predictions.
### Fixed
- **ZeroEngine.Multiplayer.Audio**: `ReplicatedAudioGate` now reference-counts shared loop `AudioEventId`s across multiple entities so stopping Entity A's loop never mutes Entity B's active loop.

## [0.11.0] - 2026-12-22
### Added
- **ZeroEngine.Multiplayer.UI**: Add `MultiplayerOffscreenTeammateMarker` and `MultiplayerOffscreenTeammateBridge` (`Submit` + zero-allocation `BindSharedOverlay` lease) linking remote living/downed teammates directly onto `ZeroEngine.UI.Offscreen.OffscreenMarkerOverlay` (`Teammate` & `TeammateDowned` semantics on `ZE.UI >= 2.12.0`, graceful color-override fallback on `2.10–2.11`).

## [0.10.1] - 2026-12-21
### Fixed
- **ZeroEngine.Multiplayer.Render**: Relax `com.zerogamestudio.zeroengine.render` optional `versionDefines` floor from `0.15.0` to `0.14.0` so consumers pinned on `render@0.14.6+` (which already ships `SharedParticleBurstPool.TryEmit`) enable `ZE_MULTIPLAYER_HAS_RENDER` without requiring an unrelated Render upgrade.

## [0.10.0] - 2026-12-21

- Expand `ZeroEngine.Multiplayer.Presentation` (engine-free) with transport-neutral world presentation replication (`WorldPresentationContracts`, `WorldPresentationDiagnostics`, `WorldPresentationPredictionTracker`, `WorldPresentationReplicator`): separates StateDerived / fire-and-forget Cues (split Reliable/Unreliable channels, priority budget eviction, never replayed in baselines) from persistent Leases (Begin/Change/End, per-instance revision ordering, late-join baseline recovery, newer-delta protection, anchor wait queue, and fine-grained per-reason telemetry).
- Expand `ZeroEngine.Multiplayer.TcePresentation` with `ReplicatedTceVisualLeaseRegistry` for independent multi-instance concurrent TCE visual leases and per-lease delta deduplication.
- Add optional version-gated `ZeroEngine.Multiplayer.Render` bridge (`ZE.Render >= 0.15.0`, zero new mandatory UPM dependencies) with `ReplicatedParticleBurstPlayer` connecting `WorldPresentationCue` directly to `SharedParticleBurstPool`, plus deterministic seed derivation and prefab metadata inspection.

## [0.8.0] - Unreleased

- Add `ZeroEngine.Multiplayer.Protocol` (engine-free): canonical UTF-8 `MultiplayerHash` (FNV-1a 32/64, `Fnv1a64Builder`, SHA-256), structured capability & content-fingerprint negotiation (`StructuredHandshakeDescriptor`, `StructuredHandshakeEvaluator`, `ContentFingerprintRegistry`).
- Add `ZeroEngine.Multiplayer.Session` (engine-free): fail-closed `AuthenticatedSeatRegistry` (no unbound seat guessing, reconnect grace window), deadline-aware 2PC `RoomTransitionSessionController`, and stacked `CoopSessionPauseController`.
- Expand `ZeroEngine.Multiplayer.Recovery` (engine-free): single-version `CheckpointEnvelope<T>` / `ICheckpointEnvelopeStore<T>` / `IReceiptInboxStore<T>` storage ports and byte-throttled `RateLimitedSnapshotPump`.
- Expand `ZeroEngine.Multiplayer.Presentation` (engine-free) with event-driven `MultiplayerLobbyViewModel`, `MultiplayerRunHudViewModel`, `MultiplayerSeatBadgeModel`, and canonical `MultiplayerLocalizationKeys` / `IMultiplayerTextResolver`.
- Expand `ZeroEngine.Multiplayer.FishNet`: ILPostProcessor-safe `EpochSyncVarBinder<TState>`, `StructuredProtocolCompatibilityValidator`, authenticated 2PC/pause/snapshot/receipt channels (`FishNetRoomTransitionChannel`, `FishNetRateLimitedSnapshotChannel`, `FishNetReceiptDeliveryChannel`), and concrete `SyncVar`/`SyncList` composition synchronizers (`FishNetSeatRosterSynchronizer`, `FishNetEntityStatusSynchronizer` with unbuffered terminal `ObserversRpc`).
- Add 11 optional version-gated inter-package linkage assemblies (zero new mandatory UPM dependencies):
  - `ZeroEngine.Multiplayer.UI` (`ZE.UI >= 2.10.0`)
  - `ZeroEngine.Multiplayer.Localization` (`ZE.Localization >= 2.1.0`)
  - `ZeroEngine.Multiplayer.TcePresentation` (`ZE.TCE.Presentation >= 0.5.0`)
  - `ZeroEngine.Multiplayer.GameFeel` (`ZE.GameFeel >= 0.14.0`, engine-free)
  - `ZeroEngine.Multiplayer.Preview` (`ZE.Preview >= 0.2.0`)
  - `ZeroEngine.Multiplayer.Persistence` (`ZE.Persistence >= 2.3.0`, engine-free)
  - `ZeroEngine.Multiplayer.ModSystem` (`ZE.ModSystem >= 0.4.0`)
  - `ZeroEngine.Multiplayer.Dlc` (`ZE.Dlc >= 2.0.0`)
  - `ZeroEngine.Multiplayer.Audio` (`ZE.Audio >= 2.3.0`)
  - `ZeroEngine.Multiplayer.FogOfWar` (`ZE.FogOfWar >= 0.3.0`, engine-free)
  - `ZeroEngine.Multiplayer.Achievement` (`ZE.Achievement >= 1.0.0`)

## [0.3.0] - Unreleased

- Isolate `MultiplayerSessionConfig` in `ZeroEngine.Multiplayer.Configuration` and preserve existing serialized assets with `MovedFrom` metadata.
- Make `ZeroEngine.Multiplayer.Core`, `.Local`, and `.Presentation` free of Unity engine references.
- Add `IMultiplayerSessionSettings` so session orchestration and presentation rules can run with plain .NET configuration objects.
- Reject invalid room-visibility and build-match enum values supplied by custom settings implementations.
- Add permanent package-boundary tests for consumer-project, Unity, FishNet, Steamworks, NGO, and UGS dependency leaks.
- Keep FishNet and Steamworks integrations version-gated and optional at package install time.
- Do not report host room creation complete until the host client has authenticated and completed local synchronization.
- Preserve remote FishNet authentication callbacks that arrive while the host's local client identity is still starting, then synchronize those peers after host room creation reaches a stable phase.
- Keep failed transport/platform cleanup visible and retryable instead of returning to an apparently clean idle state.
- Validate 75/75 EditMode tests with the pinned FishNet/Steamworks dependencies and 71/71 applicable tests in a networking-SDK-free Unity 2022.3.62f3 project.

## [0.2.0] - Unreleased

- Add LocalDirect room descriptors, command-line parsing, and connection-driven member snapshots.
- Add optional FishNet 4.6.15 connection driver, authenticated identity bridge, and fail-closed remote admission gate for Tugboat and FishySteamworks.
- Add optional Steamworks.NET 2024.8.0 runtime ownership, lobby metadata, room lifecycle, invitation, host-loss handling, cancellation-safe native operations, and live Lobby membership authorization.
- Publish host phase, joinability, and monotonic session-generation changes through platform-neutral room-state contracts.
- Add setup validation, configuration inspector, local two-process launcher, and LocalDirect Room UI sample.

## [0.1.0]

- Add platform-neutral room, connection, and game-adapter contracts.
- Add configurable session, compatibility, invite, reconnect, and stable-seat rules.
- Add a serialized multiplayer session coordinator and read-only presentation state.
- Add fake-backed EditMode coverage for the M1 core package.
