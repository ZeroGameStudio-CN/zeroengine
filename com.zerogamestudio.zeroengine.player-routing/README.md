# ZeroEngine Player Routing (`com.zerogamestudio.zeroengine.player-routing`)

Zero-dependency pure C# (`noEngineReferences: true`) dual-entry route selection contract for ZeroEngine player services (leaderboards, analytics, feedback/crash ingestion).

## Scope (v1 Frozen Contract)

- **No Unity, Steam, HTTP client, queue, or auth dependencies**: Analytics, Leaderboards, and game transports each consume this package independently.
- **Logical identity stays unchanged**: Callers keep canonical logical URLs (`zerogamestudio.com`, `upload.zerogamestudio.com`), journal keys, board IDs, channels, and `clientRunId` intact; only the final HTTP send layer rewrites the HTTPS authority via `PlayerRouteEndpoints.TryRewriteUri`.
- **Fail-closed authority rewrite**: Only explicitly allowlisted HTTPS origins on port 443 may be rewritten. Presigned storage URLs (such as Tencent COS v2) and external hosts are refused.
- **Deterministic zero-probe startup**: `RegionInfo.CurrentRegion.TwoLetterISORegionName == "CN"` selects `Direct`; all other regions or lookup errors select `Edge`. No startup probes, no Steam wait, no remote route manifest.
- **Per-service monotonic cooldown + single recovery probe**: Preferred lane failures enter a 60-second monotonic cooldown per `(service, networkGeneration)`. When cooldown expires, exactly one live business request probes the preferred lane while concurrent requests stay on the healthy backup lane. `NotifyNetworkChanged()` advances the generation and resets cooldown state cleanly.
- **Bounded single failover within shared budget**: `TryFailover` permits at most 2 physical attempts per round within `remainingBudget`, never fails over on `429`, `413`, business rejection, origin/unknown `5xx`, or cancellation, and refuses immediate failover on ambiguous timeouts for `NonIdempotentOrUnknown` writes.

## Core API

- `PlayerRouteEndpoints`: Validates `DirectOrigin`, `EdgeOrigin`, and optional `allowedLogicalOrigins`, and exposes `TryRewriteUri` / `RewriteUri`.
- `PlayerRouteSelector`:
  - `Select(service, operation, replayPolicy)`
  - `Report(attempt, outcome)`
  - `TryFailover(attempt, outcome, remainingBudget, out failoverSelection)`
  - `NotifyNetworkChanged()`
  - `TryRewriteUri(requestUri, selection, out rewrittenUri)`
