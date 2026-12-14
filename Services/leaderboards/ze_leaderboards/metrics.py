"""Zero-dependency thread-safe metrics & Prometheus exposition for leaderboard services.

Labels are strictly bounded low-cardinality enums (endpoint, method, status_class,
operation, outcome). Account IDs, tickets, tokens, and run IDs are never accepted.
"""
from __future__ import annotations

import math
import threading

DEFAULT_BUCKETS = (0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1.0, 2.5, 5.0, 10.0, 20.0)


def _escape_label(value: object) -> str:
    text = str(value)
    return text.replace("\\", "\\\\").replace("\n", "\\n").replace('"', '\\"')


def _format_labels(labels: dict[str, str] | None) -> str:
    if not labels:
        return ""
    parts = [f'{k}="{_escape_label(v)}"' for k, v in sorted(labels.items())]
    return "{" + ",".join(parts) + "}"


def _status_class(status_code: int) -> str:
    if 100 <= status_code < 600:
        return f"{status_code // 100}xx"
    return "other"


class LeaderboardMetrics:
    """In-memory bounded counters, gauges, and histograms with Prometheus text output."""

    def __init__(self, *, buckets: tuple[float, ...] = DEFAULT_BUCKETS):
        self._lock = threading.Lock()
        self._buckets = tuple(sorted(buckets))
        self._counters: dict[tuple[str, tuple[tuple[str, str], ...]], float] = {}
        self._gauges: dict[tuple[str, tuple[tuple[str, str], ...]], float] = {}
        # (metric_name, label_tuple) -> [bucket_counts..., count, sum]
        self._histograms: dict[tuple[str, tuple[tuple[str, str], ...]], list[float]] = {}
        self._help: dict[str, tuple[str, str]] = {
            "requests_total": ("counter", "Total HTTP requests processed."),
            "request_duration_seconds": ("histogram", "HTTP request end-to-end latency in seconds."),
            "request_stage_seconds": ("histogram", "Request stage timing in seconds (queue, limit, work, provider)."),
            "provider_calls_total": ("counter", "External provider API calls by operation and outcome."),
            "provider_duration_seconds": ("histogram", "External provider API call latency in seconds."),
            "provider_pool_events_total": ("counter", "HTTPS connection pool events (reused, created, discarded, retry_stale)."),
            "publication_outcomes_total": ("counter", "Run publication transitions and recovery outcomes."),
            "maintenance_runs_total": ("counter", "Maintenance and compaction executions."),
            "maintenance_events_deleted_total": ("counter", "Total intermediate events pruned."),
            "maintenance_limits_deleted_total": ("counter", "Total expired rate-limit rows pruned."),
            "ledger_runs": ("gauge", "Current run rows grouped by state."),
            "ledger_retryable_ready_runs": ("gauge", "Runs eligible for automatic publication recovery."),
            "ledger_oldest_retryable_ready_age_seconds": ("gauge", "Age in seconds of the oldest retryable ready run."),
            "ledger_writing_runs": ("gauge", "Runs currently in writing state."),
            "ledger_oldest_writing_age_seconds": ("gauge", "Age in seconds of the oldest writing run."),
            "ledger_unknown_runs": ("gauge", "Runs in unknown publication outcome state."),
            "ledger_review_runs": ("gauge", "Runs held for operator review."),
            "ledger_history_pending_runs": ("gauge", "Runs queued for intermediate event pruning."),
            "ledger_db_bytes": ("gauge", "SQLite main database file size in bytes."),
            "ledger_wal_bytes": ("gauge", "SQLite WAL sidecar size in bytes."),
            "ledger_freelist_bytes": ("gauge", "SQLite reclaimable freelist size in bytes."),
            "ledger_auto_vacuum": ("gauge", "SQLite PRAGMA auto_vacuum mode (0=none, 1=full, 2=incremental)."),
            "service_ranked_enabled": ("gauge", "Whether ranked admission/publication is enabled (1 or 0)."),
            "service_dynamic_policies": ("gauge", "Count of loaded board policies in memory."),
            "service_ready": ("gauge", "Whether the ledger readiness check succeeded (1 or 0)."),
        }

    @staticmethod
    def _key(name: str, labels: dict[str, str] | None) -> tuple[str, tuple[tuple[str, str], ...]]:
        if not labels:
            return name, ()
        return name, tuple(sorted((str(k), str(v)) for k, v in labels.items()))

    def inc(self, name: str, amount: float = 1.0, **labels: str) -> None:
        if not math.isfinite(amount) or amount < 0:
            return
        key = self._key(name, labels)
        with self._lock:
            self._counters[key] = self._counters.get(key, 0.0) + amount

    def set_gauge(self, name: str, value: float, **labels: str) -> None:
        if not math.isfinite(value):
            return
        key = self._key(name, labels)
        with self._lock:
            self._gauges[key] = float(value)

    def observe(self, name: str, value: float, **labels: str) -> None:
        if not math.isfinite(value) or value < 0:
            return
        key = self._key(name, labels)
        n = len(self._buckets)
        with self._lock:
            entry = self._histograms.get(key)
            if entry is None:
                entry = [0.0] * (n + 2)
                self._histograms[key] = entry
            for idx, bound in enumerate(self._buckets):
                if value <= bound:
                    entry[idx] += 1.0
            entry[n] += 1.0  # _count
            entry[n + 1] += float(value)  # _sum

    def observe_request(
        self,
        endpoint: str,
        method: str,
        status_code: int,
        elapsed_seconds: float,
        *,
        queue_seconds: float = 0.0,
        limit_seconds: float = 0.0,
        work_seconds: float = 0.0,
        provider_seconds: float = 0.0,
    ) -> None:
        sclass = _status_class(status_code)
        self.inc("requests_total", endpoint=endpoint, method=method, status_class=sclass)
        self.observe("request_duration_seconds", elapsed_seconds, endpoint=endpoint)
        if queue_seconds > 0:
            self.observe("request_stage_seconds", queue_seconds, stage="queue")
        if limit_seconds > 0:
            self.observe("request_stage_seconds", limit_seconds, stage="limit")
        if work_seconds > 0:
            self.observe("request_stage_seconds", work_seconds, stage="work")
        if provider_seconds > 0:
            self.observe("request_stage_seconds", provider_seconds, stage="provider")

    def observe_provider(self, operation: str, outcome: str, duration_seconds: float) -> None:
        self.inc("provider_calls_total", operation=operation, outcome=outcome)
        self.observe("provider_duration_seconds", duration_seconds, operation=operation)

    def inc_pool(self, event: str) -> None:
        self.inc("provider_pool_events_total", event=event)

    def inc_publication(self, outcome: str) -> None:
        self.inc("publication_outcomes_total", outcome=outcome)

    def snapshot(self) -> dict:
        with self._lock:
            return {
                "counters": {f"{n}{_format_labels(dict(lbls))}": v for (n, lbls), v in self._counters.items()},
                "gauges": {f"{n}{_format_labels(dict(lbls))}": v for (n, lbls), v in self._gauges.items()},
            }

    def render_prometheus(self, *, prefix: str = "ze_leaderboards", extra_labels: dict[str, str] | None = None) -> str:
        base_labels = dict(extra_labels or {})
        with self._lock:
            counters = list(self._counters.items())
            gauges = list(self._gauges.items())
            histograms = [(k, list(v)) for k, v in self._histograms.items()]
            buckets = self._buckets

        by_metric: dict[str, list[str]] = {}

        def _merge(label_tuple: tuple[tuple[str, str], ...], extra: dict[str, str] | None = None) -> str:
            merged = dict(base_labels)
            for k, v in label_tuple:
                merged[k] = v
            if extra:
                merged.update(extra)
            return _format_labels(merged)

        for (name, lbls), val in sorted(counters):
            full = f"{prefix}_{name}"
            by_metric.setdefault(name, []).append(f"{full}{_merge(lbls)} {val:g}")

        for (name, lbls), val in sorted(gauges):
            full = f"{prefix}_{name}"
            by_metric.setdefault(name, []).append(f"{full}{_merge(lbls)} {val:g}")

        n = len(buckets)
        for (name, lbls), entry in sorted(histograms):
            full = f"{prefix}_{name}"
            lines = by_metric.setdefault(name, [])
            for idx, bound in enumerate(buckets):
                lines.append(f"{full}_bucket{_merge(lbls, {'le': str(bound)})} {int(entry[idx])}")
            lines.append(f"{full}_bucket{_merge(lbls, {'le': '+Inf'})} {int(entry[n])}")
            lines.append(f"{full}_sum{_merge(lbls)} {entry[n + 1]:.6f}")
            lines.append(f"{full}_count{_merge(lbls)} {int(entry[n])}")

        output: list[str] = []
        for name in sorted(by_metric):
            full = f"{prefix}_{name}"
            mtype, help_text = self._help.get(name, ("gauge", name))
            output.append(f"# HELP {full} {help_text}")
            output.append(f"# TYPE {full} {mtype}")
            output.extend(by_metric[name])
        return "\n".join(output) + ("\n" if output else "")
