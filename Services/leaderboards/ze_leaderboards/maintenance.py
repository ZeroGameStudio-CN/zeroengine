"""Incremental expiry & terminal maintenance, limit cleanup, and bounded SQLite compaction.

No publisher, credential, or gameplay changes. Preserves start/final/last-batch
receipts, operator review decisions (sequence < 0), active/held runs, and the
legacy runs column layout.
"""
from __future__ import annotations

import json
import math
import sqlite3
import time

from .ledger import LedgerUnavailable

GRACE_SECONDS = 3 * 86400
PRUNABLE = frozenset(("published", "revoked", "active"))
TERMINAL_PRUNABLE = frozenset(("published", "revoked"))


def _terminal_timestamp(last_response: str | None, started: float) -> float:
    if last_response:
        try:
            payload = json.loads(last_response)
            received = payload.get("receivedAt")
            if isinstance(received, (int, float)) and math.isfinite(received) and received > 0:
                return float(received)
        except (ValueError, TypeError):
            pass
    return float(started)


def prune_limits(ledger, now, *, retention_seconds: int = 86400, max_rows: int = 4096, budget_seconds: float = 1.0) -> dict:
    """Bounded out-of-request cleanup for expired rate-limit buckets."""
    if not 60 <= retention_seconds <= 30 * 86400 or not 1 <= max_rows <= 50000 or not 0 < budget_seconds <= 10:
        raise ValueError("Limit maintenance budget out of range")
    cutoff = int(now) - int(retention_seconds)
    deleted = 0
    busy = False
    deadline = time.monotonic() + budget_seconds
    try:
        while time.monotonic() < deadline and deleted < max_rows:
            chunk = min(512, max_rows - deleted)
            with ledger.transaction("limits-prune", timeout=0) as db:
                if getattr(ledger, "shared", False):
                    rows = db.execute(
                        "SELECT bucket, period FROM limits WHERE period < ? ORDER BY period LIMIT ?",
                        (cutoff, chunk),
                    ).fetchall()
                    if not rows:
                        break
                    for row in rows:
                        db.execute("DELETE FROM limits WHERE bucket=? AND period=?", (row[0], row[1]))
                    removed = len(rows)
                else:
                    removed = db.execute(
                        "DELETE FROM limits WHERE rowid IN (SELECT rowid FROM limits WHERE period < ? ORDER BY period LIMIT ?)",
                        (cutoff, chunk),
                    ).rowcount
            deleted += removed
            if removed < chunk:
                break
    except LedgerUnavailable:
        busy = True
    return {"deleted": deleted, "busy": busy}


def prune_history(
    ledger,
    now,
    *,
    max_runs: int = 256,
    max_events: int = 128,
    budget_seconds: float = 2,
    terminal_grace_seconds: int = GRACE_SECONDS,
    include_terminal: bool = True,
    prune_expired_limits: bool = True,
    dry_run: bool = False,
) -> dict:
    """Retain start/final/last-batch replay; leave live and held runs untouched.

    Schedules two indexed cursors:
      1. `events` cursor: runs whose `expires < now - GRACE_SECONDS` (legacy + abandoned active runs).
      2. `terminal_events` cursor (when `include_terminal=True`): runs with an explicit
         `run_lifecycle.terminal_at < now - terminal_grace_seconds` (published/revoked runs).
    Runs without a `run_lifecycle.terminal_at` row safely fall back to the `events` expiry cursor.
    """
    if not 1 <= max_runs <= 256 or not 1 <= max_events <= 128 or not 0 < budget_seconds <= 2:
        raise ValueError("Maintenance budget out of range")
    if not 60 <= terminal_grace_seconds <= 90 * 86400:
        raise ValueError("Terminal grace out of range")
    deadline = time.monotonic() + budget_seconds
    result = {
        "queued": 0,
        "terminalQueued": 0,
        "processed": 0,
        "deleted": 0,
        "deferred": 0,
        "limitsDeleted": 0,
        "busy": False,
        "dryRun": bool(dry_run),
    }

    if dry_run:
        with ledger.snapshot() as db:
            cursor = db.execute("SELECT expires,run_id FROM history_cursor WHERE name='events'").fetchone()
            after = (cursor[0], cursor[1]) if cursor else (-1, "")
            exp_rows = db.execute(
                """SELECT id FROM runs WHERE expires<? AND (expires,id)>(?,?)
                   ORDER BY expires,id LIMIT ?""",
                (now - GRACE_SECONDS, *after, max_runs),
            ).fetchall()
            term_rows = []
            if include_terminal:
                tcur = db.execute("SELECT expires,run_id FROM history_cursor WHERE name='terminal_events'").fetchone()
                tafter = (tcur[0], tcur[1]) if tcur else (-1, "")
                term_rows = db.execute(
                    """SELECT l.run_id FROM run_lifecycle l
                       JOIN runs r ON r.id = l.run_id
                       WHERE l.terminal_at IS NOT NULL AND l.terminal_at<? AND (l.terminal_at, l.run_id)>(?,?)
                         AND r.state IN ('published', 'revoked')
                       ORDER BY l.terminal_at, l.run_id LIMIT ?""",
                    (now - terminal_grace_seconds, *tafter, max_runs),
                ).fetchall()
            pending = db.execute(
                "SELECT run_id FROM history_pending WHERE due<=? ORDER BY due,run_id LIMIT ?",
                (now, max_runs),
            ).fetchall()
            result["queued"] = len(exp_rows)
            result["terminalQueued"] = len(term_rows)
            result["candidateRunIds"] = sorted({r[0] for r in exp_rows} | {r[0] for r in term_rows} | {r[0] for r in pending})
        return result

    try:
        with ledger.transaction("history-prune", timeout=0) as db:
            cursor = db.execute("SELECT expires,run_id FROM history_cursor WHERE name='events'").fetchone()
            after = (cursor[0], cursor[1]) if cursor else (-1, "")
            rows = db.execute(
                """SELECT id,expires FROM runs WHERE expires<? AND (expires,id)>(?,?)
                   ORDER BY expires,id LIMIT ?""",
                (now - GRACE_SECONDS, *after, max_runs),
            ).fetchall()
            for row in rows:
                db.execute("INSERT INTO history_pending VALUES(?,?) ON CONFLICT(run_id) DO NOTHING", (row[0], now))
            if rows:
                db.execute(
                    """INSERT INTO history_cursor VALUES('events',?,?) ON CONFLICT(name)
                       DO UPDATE SET expires=excluded.expires,run_id=excluded.run_id""",
                    (rows[-1][1], rows[-1][0]),
                )
            result["queued"] = len(rows)

            if include_terminal:
                tcur = db.execute("SELECT expires,run_id FROM history_cursor WHERE name='terminal_events'").fetchone()
                tafter = (tcur[0], tcur[1]) if tcur else (-1, "")
                trows = db.execute(
                    """SELECT l.run_id, l.terminal_at FROM run_lifecycle l
                       JOIN runs r ON r.id = l.run_id
                       WHERE l.terminal_at IS NOT NULL AND l.terminal_at<? AND (l.terminal_at, l.run_id)>(?,?)
                         AND r.state IN ('published', 'revoked')
                       ORDER BY l.terminal_at, l.run_id LIMIT ?""",
                    (now - terminal_grace_seconds, *tafter, max_runs),
                ).fetchall()
                for row in trows:
                    db.execute("INSERT INTO history_pending VALUES(?,?) ON CONFLICT(run_id) DO NOTHING", (row[0], now))
                if trows:
                    db.execute(
                        """INSERT INTO history_cursor VALUES('terminal_events',?,?) ON CONFLICT(name)
                           DO UPDATE SET expires=excluded.expires,run_id=excluded.run_id""",
                        (trows[-1][1], trows[-1][0]),
                    )
                result["terminalQueued"] = len(trows)

        for _ in range(max_runs):
            if time.monotonic() >= deadline:
                break
            with ledger.snapshot() as db:
                pending = db.execute(
                    """SELECT p.run_id,r.sequence,r.state FROM history_pending p
                       LEFT JOIN runs r ON r.id=p.run_id WHERE p.due<=? ORDER BY p.due,p.run_id LIMIT 1""",
                    (now,),
                ).fetchone()
                if not pending:
                    break
                run_id, sequence, state = pending[0], pending[1], pending[2]
                marker = 0
                if state in PRUNABLE:
                    batch = db.execute(
                        """SELECT sequence FROM events WHERE run_id=? AND sequence>0
                           AND response LIKE ? ORDER BY sequence DESC LIMIT 1""",
                        (run_id, '%"batch":%'),
                    ).fetchone()
                    marker = batch[0] if batch else 0
            if time.monotonic() >= deadline:
                break
            with ledger.transaction("history-prune", timeout=0) as db:
                current = db.execute(
                    """SELECT r.sequence, r.state, r.expires, l.terminal_at
                       FROM runs r LEFT JOIN run_lifecycle l ON l.run_id = r.id
                       WHERE r.id=?""",
                    (run_id,),
                ).fetchone()
                if not current:
                    db.execute("DELETE FROM history_pending WHERE run_id=?", (run_id,))
                else:
                    cur_seq, cur_state, cur_expires, cur_terminal = current[0], current[1], current[2], current[3]
                    expiry_eligible = cur_state in PRUNABLE and cur_expires < now - GRACE_SECONDS
                    terminal_eligible = (
                        include_terminal
                        and cur_state in TERMINAL_PRUNABLE
                        and cur_terminal is not None
                        and cur_terminal < now - terminal_grace_seconds
                    )
                    if not (expiry_eligible or terminal_eligible):
                        next_due = max(now + 3600, cur_expires + GRACE_SECONDS + 1)
                        if include_terminal and cur_state in TERMINAL_PRUNABLE and cur_terminal is not None:
                            next_due = min(next_due, max(now + 3600, cur_terminal + terminal_grace_seconds + 1))
                        db.execute("UPDATE history_pending SET due=? WHERE run_id=?", (next_due, run_id))
                        result["deferred"] += 1
                    elif cur_seq == sequence and state in PRUNABLE:
                        deleted = db.execute(
                            """DELETE FROM events WHERE run_id=? AND sequence IN
                               (SELECT sequence FROM events WHERE run_id=? AND sequence>0 AND sequence<?
                                AND sequence<>? ORDER BY sequence LIMIT ?)""",
                            (run_id, run_id, sequence, marker, max_events),
                        ).rowcount
                        result["deleted"] += deleted
                        remaining = db.execute(
                            """SELECT 1 FROM events WHERE run_id=? AND sequence>0
                               AND sequence<? AND sequence<>? LIMIT 1""",
                            (run_id, sequence, marker),
                        ).fetchone()
                        if not remaining:
                            db.execute("DELETE FROM history_pending WHERE run_id=?", (run_id,))
                    else:
                        # A concurrent review changed the snapshot. Re-read next run.
                        db.execute("UPDATE history_pending SET due=? WHERE run_id=?", (now + 1, run_id))
                result["processed"] += 1

        if prune_expired_limits and time.monotonic() < deadline:
            lim = prune_limits(ledger, now, budget_seconds=max(0.1, deadline - time.monotonic()))
            result["limitsDeleted"] = lim["deleted"]
            if lim["busy"]:
                result["busy"] = True
    except LedgerUnavailable:
        # Maintenance yields to gameplay. API transactions map the same error
        # to 503; neither path revokes a run nor retries an external publication.
        result["busy"] = True
    return result


def compact_ledger(
    ledger,
    now: float | None = None,
    *,
    terminal_grace_seconds: int = GRACE_SECONDS,
    delete_batch_size: int = 500,
    max_runs: int = 1024,
    budget_seconds: float = 30.0,
    incremental_vacuum_pages: int = 4000,
    wal_checkpoint: bool = True,
    quick_check: bool = True,
    backfill_legacy_terminal: bool = True,
    dry_run: bool = False,
    sleep_seconds: float = 0.0,
) -> dict:
    """Repo-owned daily bounded compaction replacing ad-hoc host compaction scripts.

    1. Runs bounded expiry + terminal_at history pruning and expired limit cleanup.
    2. Optionally backfills legacy terminal runs (published/revoked without a
       `run_lifecycle.terminal_at` row) using their final event `receivedAt`,
       preserving the exact safety boundary (sequence<=0, sequence=runs.sequence,
       and latest `%"batch":%` marker survive; holds untouched).
    3. On SQLite, runs bounded `PRAGMA incremental_vacuum(N)` (never full online VACUUM),
       `PRAGMA wal_checkpoint(TRUNCATE)` (or PASSIVE when busy), and `PRAGMA quick_check`.
    """
    now_ts = time.time() if now is None else float(now)
    cutoff = now_ts - int(terminal_grace_seconds)
    deadline = time.monotonic() + float(budget_seconds)

    summary: dict[str, object] = {
        "dryRun": bool(dry_run),
        "runsScanned": 0,
        "runsPruned": 0,
        "runsDeferredGrace": 0,
        "eventsDeleted": 0,
        "limitsDeleted": 0,
        "busy": False,
        "incrementalVacuumPages": 0,
    }

    # Phase 1: run regular indexed maintenance first (in chunks up to budget/3).
    if dry_run:
        p = prune_history(ledger, now_ts, terminal_grace_seconds=terminal_grace_seconds, dry_run=True)
        candidates = set(p.get("candidateRunIds", []))
        if backfill_legacy_terminal:
            with ledger.snapshot() as db:
                rows = db.execute(
                    """SELECT r.id, r.sequence, r.started
                       FROM runs r
                       LEFT JOIN run_lifecycle l ON l.run_id = r.id
                       WHERE r.state IN ('published', 'revoked')
                         AND (l.terminal_at IS NULL)
                         AND EXISTS (
                             SELECT 1 FROM events e
                             WHERE e.run_id = r.id AND e.sequence > 0 AND e.sequence < r.sequence
                         )
                       LIMIT ?""",
                    (max_runs,),
                ).fetchall()
                for run_id, sequence, started in rows:
                    last_row = db.execute(
                        "SELECT response FROM events WHERE run_id=? AND sequence=?",
                        (run_id, sequence),
                    ).fetchone()
                    ts = _terminal_timestamp(last_row[0] if last_row else None, started)
                    if ts < cutoff:
                        candidates.add(run_id)
                    else:
                        summary["runsDeferredGrace"] = int(summary["runsDeferredGrace"]) + 1
        summary["runsScanned"] = len(candidates) + int(summary["runsDeferredGrace"])
        summary["candidateRunIds"] = sorted(candidates)
        return summary

    # Execute regular maintenance slices.
    while time.monotonic() < deadline:
        slice_budget = min(2.0, max(0.1, deadline - time.monotonic()))
        res = prune_history(
            ledger,
            now_ts,
            max_runs=256,
            max_events=128,
            budget_seconds=slice_budget,
            terminal_grace_seconds=terminal_grace_seconds,
            include_terminal=True,
            prune_expired_limits=True,
        )
        summary["eventsDeleted"] = int(summary["eventsDeleted"]) + int(res["deleted"])
        summary["limitsDeleted"] = int(summary["limitsDeleted"]) + int(res["limitsDeleted"])
        summary["runsPruned"] = int(summary["runsPruned"]) + int(res["processed"])
        if res["busy"]:
            summary["busy"] = True
            break
        if res["queued"] == 0 and res["terminalQueued"] == 0 and res["processed"] == 0 and res["limitsDeleted"] == 0:
            break

    # Phase 2: bounded backfill for pre-lifecycle legacy terminal runs.
    if backfill_legacy_terminal and not summary["busy"] and time.monotonic() < deadline:
        try:
            with ledger.snapshot() as db:
                legacy_rows = db.execute(
                    """SELECT r.id, r.sequence, r.started
                       FROM runs r
                       LEFT JOIN run_lifecycle l ON l.run_id = r.id
                       WHERE r.state IN ('published', 'revoked')
                         AND l.terminal_at IS NULL
                         AND EXISTS (
                             SELECT 1 FROM events e
                             WHERE e.run_id = r.id AND e.sequence > 0 AND e.sequence < r.sequence
                         )
                       LIMIT ?""",
                    (max_runs,),
                ).fetchall()
            summary["runsScanned"] = len(legacy_rows)
            for run_id, sequence, started in legacy_rows:
                if time.monotonic() >= deadline:
                    break
                with ledger.snapshot() as db:
                    last_row = db.execute(
                        "SELECT response FROM events WHERE run_id=? AND sequence=?",
                        (run_id, sequence),
                    ).fetchone()
                    terminal_ts = _terminal_timestamp(last_row[0] if last_row else None, started)
                    if terminal_ts >= cutoff:
                        summary["runsDeferredGrace"] = int(summary["runsDeferredGrace"]) + 1
                        continue
                    batch_row = db.execute(
                        """SELECT sequence FROM events
                           WHERE run_id=? AND sequence>0 AND response LIKE ?
                           ORDER BY sequence DESC LIMIT 1""",
                        (run_id, '%"batch":%'),
                    ).fetchone()
                    marker = int(batch_row[0]) if batch_row else 0

                pruned_this = 0
                while time.monotonic() < deadline:
                    with ledger.transaction("compact-legacy", timeout=0) as db:
                        cur = db.execute("SELECT state, sequence FROM runs WHERE id=?", (run_id,)).fetchone()
                        if cur is None or cur[0] not in TERMINAL_PRUNABLE or int(cur[1]) != int(sequence):
                            break
                        deleted = db.execute(
                            """DELETE FROM events WHERE run_id=? AND sequence IN (
                                SELECT sequence FROM events
                                WHERE run_id=? AND sequence>0 AND sequence<? AND sequence<>?
                                ORDER BY sequence LIMIT ?
                            )""",
                            (run_id, run_id, sequence, marker, delete_batch_size),
                        ).rowcount
                        if deleted < delete_batch_size:
                            # Persist terminal_at so future scans skip this run in O(1).
                            db.execute(
                                """INSERT INTO run_lifecycle(run_id, terminal_at, dispatch_claimed_at)
                                   VALUES(?, ?, NULL)
                                   ON CONFLICT(run_id) DO UPDATE SET terminal_at=COALESCE(run_lifecycle.terminal_at, excluded.terminal_at)""",
                                (run_id, terminal_ts),
                            )
                    pruned_this += deleted
                    summary["eventsDeleted"] = int(summary["eventsDeleted"]) + deleted
                    if deleted < delete_batch_size:
                        break
                    if sleep_seconds > 0:
                        time.sleep(sleep_seconds)
                if pruned_this > 0:
                    summary["runsPruned"] = int(summary["runsPruned"]) + 1
        except LedgerUnavailable:
            summary["busy"] = True

    # Phase 3: bounded SQLite page reclamation & health check (never full online VACUUM).
    if not getattr(ledger, "shared", False):
        conn = sqlite3.connect(str(ledger.path), timeout=5)
        try:
            conn.execute("PRAGMA busy_timeout=5000")
            auto_vacuum = int(conn.execute("PRAGMA auto_vacuum").fetchone()[0])
            freelist_before = int(conn.execute("PRAGMA freelist_count").fetchone()[0])
            page_size = int(conn.execute("PRAGMA page_size").fetchone()[0])
            if auto_vacuum == 2 and freelist_before > 0 and incremental_vacuum_pages > 0:
                pages = min(freelist_before, int(incremental_vacuum_pages))
                conn.execute(f"PRAGMA incremental_vacuum({pages})")
                summary["incrementalVacuumPages"] = pages
            if wal_checkpoint:
                try:
                    conn.execute("PRAGMA wal_checkpoint(TRUNCATE)")
                except sqlite3.OperationalError:
                    conn.execute("PRAGMA wal_checkpoint(PASSIVE)")
            freelist_after = int(conn.execute("PRAGMA freelist_count").fetchone()[0])
            page_count = int(conn.execute("PRAGMA page_count").fetchone()[0])
            summary.update(
                autoVacuum=auto_vacuum,
                pageSize=page_size,
                freelistBefore=freelist_before,
                freelistAfter=freelist_after,
                pageCountAfter=page_count,
            )
            if quick_check:
                qc = conn.execute("PRAGMA quick_check").fetchone()[0]
                summary["quickCheck"] = qc
                if qc != "ok":
                    raise RuntimeError(f"SQLite quick_check failed: {qc}")
        except sqlite3.OperationalError as error:
            if getattr(error, "sqlite_errorcode", 0) & 0xFF in (sqlite3.SQLITE_BUSY, sqlite3.SQLITE_LOCKED):
                summary["busy"] = True
            else:
                raise
        finally:
            conn.close()

    return summary
