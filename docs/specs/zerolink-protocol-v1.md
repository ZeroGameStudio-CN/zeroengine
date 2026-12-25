# ZeroLink Inter-Game Protocol v1 (v1.1 Additive Extensions)

Engine-agnostic cross-game contract shared by Unity (`ZeroEngine.CrossLink` in `com.zerogamestudio.zeroengine.game-modes`) and Godot (`addons/zero_crosslink`).

## 1. Shared Directory Root
- Windows: `%LOCALAPPDATA%/ZeroGameStudio/ZeroLink/`
- macOS / Linux: `~/.zerogamestudio/ZeroLink/`
- Layout:
  - `snapshots/<game_id>.v1.json`: atomic read-only game progress snapshot (never mutates target save files).
  - `runtime/<game_id>.endpoint.json`: active loopback TCP endpoint + 32-hex session token.
  - `grants/<target_game_id>/<source_game_id>__<grant_id>.v1.json`: claimable cross-game reward receipt (optional `key_id` + `signature` over canonical payload for anti-tamper verification).
  - `claimed/<target_game_id>.v1.json`: idempotent persistent ledger of claimed `<source_game>:<grant_id>` receipt keys.

## 2. Canonical Event Taxonomy
`session.started`, `session.victory`, `session.defeat`, `boss.entered`, `boss.defeated`, `achievement.unlocked`, `character.changed`, `milestone.reached`, `grant.issued`.

## 3. Loopback Transport (`ndjson_tcp_v1`)
- Binds strictly `127.0.0.1` on an OS-assigned ephemeral port; max line `65536` bytes.
- Client sends `{"schema":"zerolink.hello.v1","client_game":"<id>","token":"<32-hex>","subscribe_events":["*"]}` (`subscribe_events` supports exact names or prefix wildcards like `"boss.*"`).
- Host replies `{"schema":"zerolink.hello_ack.v1","accepted":true,"host_game":"<id>"}`; supports `zerolink.ping.v1` / `zerolink.pong.v1` keepalive.
- Event envelope (`zerolink.event.v1`): `source_game`, `seq`, `ts_unix_ms`, `event_type`, `semantic_tags`, and full nested JSON `payload`.

## 4. Anti-Piracy & Security Boundaries
- Local snapshots and events NEVER grant paid DLC entitlements. Paid entitlements require live platform verification (e.g. Steam `BIsSubscribedApp` / server `ISteamUserAuth/AuthenticateUserTicket` + `ISteamUser/CheckAppOwnership/v4`) or asymmetric signed offline vouchers (`zeroengine.entitlement.voucher.v1`).
- Cross-game grants support optional cryptographic signature verification (`canonical = schema\ngrant_id\nsource_game\ntarget_game\nreward_id\nissued_at_unix\nkey_id\nsorted_metadata_json`) and optional source-game ownership checks before claiming.
