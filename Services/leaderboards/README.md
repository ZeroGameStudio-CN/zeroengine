# ZeroEngine leaderboard server kernel

This is a Python server library, not a Unity UPM package. Its source
home is `Services/leaderboards/` in the ZeroEngine repository. Do not ship it,
publisher credentials, or signing keys in a game client.

The kernel owns authenticated run identity, signed receipts, nonce/sequence
ordering, idempotent delivery, atomic event batches, publication state and
bounded history retention. It contains no POB board naming, weekly seed,
content catalogue, combat simulation or anti-cheat rules.

## Game boundary

Use a separate service instance, ledger/database and signing key per game.
Share the machine and library, not player credentials or a writable ledger.
There is no tenant router, central account service or shared admin interface.

A game subclasses `ze_leaderboards.core.RunService` and supplies:

- `validate_policies(config)`: admit only explicit server-owned boards/rules.
- `_apply_progress(db, row, body, policy)`: validate gameplay observations and
  derive `(cleared, state, score, policy, assessment)`; never accept a final
  client-selected score as proof of play.
- An `authenticator(ticket)` that verifies the platform credential and returns
  a stable subject, or raises `AuthenticationRejected`/`ProviderUnavailable`.
- A publisher's `set_score(policy, subject, score)` for the actual destination.
  If authentication is not separately supplied, the existing combined adapter's
  `authenticate(ticket)` remains supported.

Optional template and normalization hooks are for actual game rules. Unknown
boards stay rejected unless the game explicitly supplies an approved template.
The authentication token is opaque to the kernel. A mobile game can verify its
own platform ticket and use another publisher without importing the Steam SDK.
This is an extension boundary, not a shipped mobile identity provider or a
cross-platform leaderboard storage/query API.

`steam.SteamPublisher` is an optional adapter. It requires an explicit AppID,
ticket identity, private key file and descending-mode set. It only calls the
fixed Steam publisher host; a client request cannot select the AppID or host.

## Compatibility and delivery

The existing v1 run JSON, event/batch wire format, legacy room-flow version and
SQLite schema are retained. The historical `steam_id` column stores the verified
subject; it does not require a Steam identity when using another authenticator.
Do not point another game at an existing POB database to reuse that schema.

An ambiguous publisher response remains `unknown` and is not blindly retried.
Only `WriteNotSent` means that no score request was dispatched and allows the
existing safe publication retry path. Publishers must bound their calls; the
shared stale-publication grace must exceed that bound.

POB keeps its own `service.py` rules, `steam_api.py` identity defaults and
`app.py` deployment/HTTP adapter. Its current credentials, API, policies and
database need no migration. A future POB release must include the exact pinned
`ze_leaderboards` package snapshot alongside these adapters and record its source
revision/hash. No service deployment or restart is part of source extraction.

For a standalone source bundle, run
`python -B Services/leaderboards/export_snapshot.py --revision <tested-commit> --output <new-directory>`
from the repository. Review `zeroengine-source.json` and consume those exact
files; deployment never downloads floating source or a developer's checkout.
For a separately installed Python package, pin the repository commit and
`subdirectory=Services/leaderboards`. Neither path changes Unity package pins.

## Public read-only catalog (`ze_leaderboards.catalog`)

`ze_leaderboards.catalog` compiles curated, read-only public catalog snapshots per
channel (`production` / `test`) with deterministic strong `ETag`s, strict duplicate-key
JSON parsing (`load_json_strict`), bounded in-memory IP throttling (`InMemoryRateLimiter`),
and zero-write config preflight (`check_config_catalogs`). Raw policies (seeds,
`testAccounts`, room tables, integrity rules) are never serialized.

Each game adapter supplies an explicit `CatalogIsolationPolicy`:
- **`shared_backend`**: for games sharing a single platform namespace (e.g., one Steam
  AppID). `production` and `test` active prefixes must be disjoint and require non-empty
  suffixes; `production_forbidden_read_prefixes` may cover `test_active_read_prefix`.
- **`dedicated_deployment`**: for games with physically isolated backends and distinct
  HTTPS origins per channel. Identical board names across channels are admitted only
  when both `origin_base_path` and `backend_namespace` are explicitly distinct.

Static `publicCatalog.entries` should only manage stable seasonal/permanent slots and
readonly archives. Rolling cycle-based boards (e.g., auto-provisioned weekly cycles)
either remain unmanaged by static entries or supply a side-effect-free `DynamicCatalogProvider`
that shares selectors with run admission and clamps `Cache-Control` / write TTL to the
cycle boundary (never rounding sub-30s remaining validity up to 30s).

Graceful config reloads under `systemd` (`LoadCredential=policy:...`) require restarting
the service with an explicit drain window: keep publisher HTTP timeouts plus settlement
headroom strictly below `uvicorn --timeout-graceful-shutdown`, and keep that below
`TimeoutStopSec`. Verify loopback origin `revision` and conditional `304` before probing CDN.

## Maintenance, unattended resilience and recovery

The HTTP adapter must not call history pruning after admitting a run. Schedule
`maintenance.prune_history(ledger, now)` (periodic) and
`maintenance.compact_ledger(ledger, now)` (daily) separately. Both share the
persistent `events` expiry cursor, the `terminal_events` cursor backed by the
additive `run_lifecycle` table, bounded `prune_limits(ledger, now)` (using the
`limits_period` index rather than per-request `DELETE`), and short bounded
delete transactions. They preserve start/final/last-batch receipts, operator
review decisions (`sequence < 0`), run identities and held publication/review
states without adding columns to `runs` (preserving rollback compatibility).
`compact_ledger(..., dry_run=True)` previews candidate run IDs for safe cutover
and uses bounded `PRAGMA incremental_vacuum` (never online full `VACUUM`).

For unattended production operation:

- Pass `require_existing_db=True` (via `SQLiteLedger` / `RunService`) on
  existing production deployments so a missing or unmounted ledger fails closed
  at startup instead of silently creating an empty database.
- Expose internal-only `/livez`, `/readyz`, and `/metrics` endpoints via
  `ze_leaderboards.http_ops` (`build_liveness`, `build_readiness`,
  `collect_ledger_metrics`) and `ze_leaderboards.metrics.LeaderboardMetrics`
  (zero PII/account/runId labels). Exempt `/health` and `/livez` from DB-backed
  rate limits.
- Run a periodic bounded recovery worker calling
  `service.retry_pending_publications(cursor, max_runs=8, budget_seconds=10.0)`
  so both `WriteNotSent` failures and orphaned `ready` runs (process exit
  between commit and `publish`) recover automatically, while live stale
  `writing` claims converge safely to `unknown` without ever re-dispatching an
  uncertain external write. Local SQLite `BUSY` on final status updates retries
  the local commit only.
- `SteamPublisher` uses a zero-dependency stdlib `http.client.HTTPSConnection`
  Keep-Alive pool (`reuse_connections=True` by default, override via
  `ZE_STEAM_REUSE_CONNECTIONS=0` for rollback) sharing a single checked-out
  connection and monotonic timeout budget across `verify_board` +
  `SetLeaderboardScore`. Only read-only `find_board(createifnotfound=false)`
  may retry once on a stale pooled socket; score writes never auto-retry.

`recovery.backup(layout, output, timestamp)` makes an online SQLite snapshot,
includes the pinned runtime package and source manifest, streams both archive
creation and verification, and rotates one database and three bundles by default.
Use `recovery.run_recovery_drill(bundle_path)` for automated isolated offline
cold-restore verification (`PRAGMA quick_check = ok`, zero live publisher access).
An adapter that has verified a restore from the archive can pass
`keep_sqlite_snapshot=False` to retain only the three bundles. The temporary
SQLite snapshot is still used to create and verify each bundle. Previous raw
snapshots are retired only after the verified archive is sealed. Keep bundles
private because they contain keys. Game adapters own layout paths, CLI defaults
and systemd units. Offsite replication and mobile ranking storage remain
separate planned work.

### Bounded online backup

WAL databases use one read transaction across all copy steps. The read mark
is released before the integrity check or compression. Copying aborts on a
restart, a five-minute deadline or 128 MiB of additional WAL. At admission,
allow 2.1 times the ledger size plus WAL headroom and leave 20% free on the
backup volume. Keep the service-level I/O limits and overall timeout in the
host unit. A failed copy does not rotate any sealed bundles.

On POSIX the writer takes a nonblocking lock on the private output directory.
It reserves one scratch pair, `.ze-ledger.partial` (and SQLite sidecars)
and `.ze-bundle.partial`. Only these owned files are reclaimed after an
interruption. Keep operator holds and unrelated files outside this namespace.

## Verification

Run `python -B -m unittest discover -s tests` here. The independent synthetic
stage game verifies non-Steam subjects, server-derived scores, separate game
ledgers/keys, replay safety and ambiguous publication. POB's existing service
suite must also pass against the same library before POB adopts a snapshot.
