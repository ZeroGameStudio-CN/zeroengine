"""Generic liveness, readiness, and ledger health metric helpers for HTTP adapters.

Pure standard library (no FastAPI/Starlette dependency inside the ZeroEngine kernel).
"""
from __future__ import annotations

from pathlib import Path
import time

from .ledger import LedgerUnavailable
from .metrics import LeaderboardMetrics


def build_liveness(service_name: str, ranked_enabled: bool) -> dict:
    """Process liveness only; never blocks on Steam or database locks."""
    return {"service": service_name, "live": True, "ranked": bool(ranked_enabled)}


def build_readiness(ledger, service_name: str, ranked_enabled: bool, *, db_path: str | Path | None = None) -> tuple[bool, dict]:
    """Low-cost read-only ledger check; never touches Steam or acquires a write lock."""
    started = time.perf_counter()
    try:
        info = ledger.check_ready()
        elapsed_ms = round((time.perf_counter() - started) * 1000, 2)
        payload = {
            "service": service_name,
            "ready": True,
            "ranked": bool(ranked_enabled),
            "ledgerMs": elapsed_ms,
            **info,
        }
        if db_path is not None:
            p = Path(db_path)
            if p.is_file():
                payload["dbBytes"] = p.stat().st_size
                wal = Path(str(p) + "-wal")
                payload["walBytes"] = wal.stat().st_size if wal.is_file() else 0
        return True, payload
    except (LedgerUnavailable, OSError, RuntimeError) as error:
        elapsed_ms = round((time.perf_counter() - started) * 1000, 2)
        return False, {
            "service": service_name,
            "ready": False,
            "ranked": bool(ranked_enabled),
            "ledgerMs": elapsed_ms,
            "error": type(error).__name__,
        }


def collect_ledger_metrics(
    service,
    metrics: LeaderboardMetrics,
    now: float | None = None,
    *,
    db_path: str | Path | None = None,
    ready_grace_seconds: float = 15.0,
) -> dict:
    """Refresh read-only gauge metrics from the run ledger without taking write locks."""
    now_ts = time.time() if now is None else float(now)
    metrics.set_gauge("service_ranked_enabled", 1.0 if getattr(service, "enabled", False) else 0.0)
    policies = getattr(service, "policies", None)
    if policies is not None:
        metrics.set_gauge("service_dynamic_policies", float(len(policies)))

    summary: dict[str, object] = {"ready": False}
    try:
        with service.ledger.snapshot() as db:
            counts: dict[str, int] = {}
            for row in db.execute("SELECT state, COUNT(*) FROM runs GROUP BY state").fetchall():
                counts[str(row[0])] = int(row[1])
            for known in ("active", "ready", "writing", "published", "revoked", "review", "unknown", "not_published"):
                metrics.set_gauge("ledger_runs", float(counts.get(known, 0)), state=known)
            metrics.set_gauge("ledger_writing_runs", float(counts.get("writing", 0)))
            metrics.set_gauge("ledger_unknown_runs", float(counts.get("unknown", 0)))
            metrics.set_gauge("ledger_review_runs", float(counts.get("review", 0)))

            # Retryable ready runs (known unsent OR orphaned ready with no reason older than grace).
            unsent_reason = getattr(service, "write_not_sent_reason", "publisher_request_not_sent")
            ready_rows = db.execute(
                """
                SELECT r.id, r.reason, r.started, l.ready_at
                FROM runs r
                LEFT JOIN run_lifecycle l ON l.run_id = r.id
                WHERE r.state = 'ready' AND (r.reason = ? OR r.reason IS NULL OR r.reason = '')
                """,
                (unsent_reason,),
            ).fetchall()
            retryable_count = 0
            oldest_ready_age = 0.0
            for row in ready_rows:
                reason = row[1]
                ref_ts = row[3] if row[3] is not None else row[2]
                age = max(0.0, now_ts - float(ref_ts)) if ref_ts is not None else 0.0
                if reason == unsent_reason or age >= ready_grace_seconds:
                    retryable_count += 1
                    if age > oldest_ready_age:
                        oldest_ready_age = age
            metrics.set_gauge("ledger_retryable_ready_runs", float(retryable_count))
            metrics.set_gauge("ledger_oldest_retryable_ready_age_seconds", round(oldest_ready_age, 2))

            # Oldest writing age from run_lifecycle.dispatch_claimed_at (fallback Postgres dispatch_started: or started).
            writing_rows = db.execute(
                """
                SELECT r.started, r.reason, l.dispatch_claimed_at
                FROM runs r
                LEFT JOIN run_lifecycle l ON l.run_id = r.id
                WHERE r.state = 'writing'
                """
            ).fetchall()
            oldest_writing_age = 0.0
            for row in writing_rows:
                claimed = row[2]
                if claimed is None and isinstance(row[1], str) and row[1].startswith("dispatch_started:"):
                    try:
                        claimed = float(row[1].removeprefix("dispatch_started:"))
                    except ValueError:
                        claimed = None
                ref_ts = claimed if claimed is not None else row[0]
                age = max(0.0, now_ts - float(ref_ts)) if ref_ts is not None else 0.0
                if age > oldest_writing_age:
                    oldest_writing_age = age
            metrics.set_gauge("ledger_oldest_writing_age_seconds", round(oldest_writing_age, 2))

            pending_cnt = int(db.execute("SELECT COUNT(*) FROM history_pending").fetchone()[0])
            metrics.set_gauge("ledger_history_pending_runs", float(pending_cnt))

            if not getattr(service.ledger, "shared", False):
                page_size = int(db.execute("PRAGMA page_size").fetchone()[0])
                freelist = int(db.execute("PRAGMA freelist_count").fetchone()[0])
                auto_vacuum = int(db.execute("PRAGMA auto_vacuum").fetchone()[0])
                metrics.set_gauge("ledger_freelist_bytes", float(freelist * page_size))
                metrics.set_gauge("ledger_auto_vacuum", float(auto_vacuum))

        path = Path(db_path) if db_path is not None else (Path(service.db_path) if getattr(service, "db_path", None) else None)
        if path is not None and path.is_file():
            db_bytes = path.stat().st_size
            wal_path = Path(str(path) + "-wal")
            wal_bytes = wal_path.stat().st_size if wal_path.is_file() else 0
            metrics.set_gauge("ledger_db_bytes", float(db_bytes))
            metrics.set_gauge("ledger_wal_bytes", float(wal_bytes))

        metrics.set_gauge("service_ready", 1.0)
        summary = {
            "ready": True,
            "counts": counts,
            "retryableReady": retryable_count,
            "oldestRetryableReadyAgeSeconds": round(oldest_ready_age, 2),
            "oldestWritingAgeSeconds": round(oldest_writing_age, 2),
            "historyPending": pending_cnt,
        }
    except (LedgerUnavailable, OSError, RuntimeError) as error:
        metrics.set_gauge("service_ready", 0.0)
        summary = {"ready": False, "error": type(error).__name__}
    return summary
