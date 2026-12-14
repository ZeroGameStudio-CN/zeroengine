"""Unattended resilience, Keep-Alive pool, C2 publication recovery, metrics, and 400-day simulation tests."""
from __future__ import annotations

import http.client
import json
from pathlib import Path
import sqlite3
import tempfile
import unittest

from ze_leaderboards.common import ProviderUnavailable, WriteNotSent
from ze_leaderboards.core import RunService
from ze_leaderboards.http_ops import build_liveness, build_readiness, collect_ledger_metrics
from ze_leaderboards.ledger import LedgerBootstrapError, LedgerUnavailable, SQLiteLedger
from ze_leaderboards.maintenance import GRACE_SECONDS, compact_ledger, prune_history, prune_limits
from ze_leaderboards.metrics import LeaderboardMetrics
from ze_leaderboards.recovery import backup, run_recovery_drill
from ze_leaderboards.steam import SteamPublisher


class _StageGame(RunService):
    @staticmethod
    def validate_policies(config):
        return {p["board"]: dict(p) for p in config.get("profiles", [])}

    def _apply_progress(self, db, row, body, policy):
        kind = body["kind"]
        if kind == "revoke":
            return row["cleared"], "revoked", None, policy, {"findings": []}
        if kind == "finish":
            return 1, "ready", max(1, body["roomIndex"] * 10), policy, {"findings": [], "summary": {"findingCount": 0, "findings": []}}
        return (1 if kind == "clear" else 0), "active", None, policy, {"findings": []}


class _FakeSink:
    def __init__(self):
        self.writes = []
        self.failure = None

    def set_score(self, policy, subject, score):
        if self.failure is not None:
            err = self.failure
            if callable(err):
                err()
            else:
                raise err
        self.writes.append((policy["targetBoard"], subject, score))


class _FakeSocket:
    def __init__(self):
        self.timeouts = []

    def settimeout(self, t):
        self.timeouts.append(t)


class _FakeResponse:
    def __init__(self, status=200, payload=b"{}", will_close=False):
        self.status = status
        self._payload = payload
        self.will_close = will_close

    def read(self, limit=-1):
        if limit is None or limit < 0:
            return self._payload
        return self._payload[:limit]


class _FakeHTTPSConnection:
    def __init__(self, script, created_list):
        self.script = script
        self.timeout = None
        self.sock = _FakeSocket()
        self.closed = False
        self.requests = []
        created_list.append(self)

    def request(self, method, target, body=None, headers=None):
        self.requests.append((method, target, body, dict(headers or {})))
        self._next = self.script.pop(0)
        if isinstance(self._next, BaseException):
            raise self._next

    def getresponse(self):
        if callable(self._next):
            res = self._next()
            if isinstance(res, BaseException):
                raise res
            return res
        return self._next

    def close(self):
        self.closed = True
        self.sock = None


def _board_found_bytes(board_id=7, name="Trusted_Board", sort="Ascending"):
    return json.dumps({
        "result": {
            "result": 1,
            "leaderboard": {
                "leaderBoardID": board_id,
                "leaderboardName": name,
                "leaderBoardSortMethod": sort,
                "leaderBoardDisplayType": "Numeric",
                "onlytrustedwrites": True,
                "onlyfriendsreads": False,
            },
        }
    }).encode("utf-8")


class SteamKeepAlivePoolTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="ze-steam-pool-")
        self.addCleanup(self.temp.cleanup)
        self.key_path = Path(self.temp.name) / "key"
        self.key_path.write_text("a" * 32, encoding="ascii")
        self.metrics = LeaderboardMetrics()
        self.now = 100.0

    def _make_publisher(self, scripts, *, pool_size=4, reuse=True, publish_timeout=18.0):
        created = []
        scripts_iter = iter(scripts)

        def factory(host, timeout, context):
            return _FakeHTTPSConnection(next(scripts_iter), created)

        pub = SteamPublisher(
            str(self.key_path),
            app_id=480,
            ticket_identity="test-game-v1",
            descending_modes={"endless"},
            reuse_connections=reuse,
            pool_size=pool_size,
            publish_timeout=publish_timeout,
            metrics=self.metrics,
            connection_factory=factory,
            clock=lambda: self.now,
        )
        self.addCleanup(pub.close)
        return pub, created

    def test_verify_and_set_score_reuse_single_pooled_connection(self):
        ok_write = _FakeResponse(200, json.dumps({"result": {"result": 1}}).encode())
        pub, created = self._make_publisher([[_FakeResponse(200, _board_found_bytes()), ok_write]])
        policy = {"boardId": 7, "mode": "speedrun", "targetBoard": "Trusted_Board"}
        pub.set_score(policy, "76561198000000001", 120)
        # Single connection created and reused for both verify_board and SetLeaderboardScore.
        self.assertEqual(1, len(created))
        self.assertEqual(2, len(created[0].requests))
        self.assertFalse(created[0].closed)
        # Next call reuses the same idle pooled connection.
        created[0].script.extend([_FakeResponse(200, _board_found_bytes()), ok_write])
        pub.set_score(policy, "76561198000000001", 110)
        self.assertEqual(1, len(created))
        self.assertEqual(4, len(created[0].requests))

    def test_stale_pooled_connection_retries_once_on_find_board_only(self):
        # First request warms pool; second find_board hits RemoteDisconnected on stale pooled socket -> reconnects once.
        pub, created = self._make_publisher([
            [_FakeResponse(200, _board_found_bytes()), http.client.RemoteDisconnected("peer closed")],
            [_FakeResponse(200, _board_found_bytes())],
        ])
        info1 = pub.find_board("Trusted_Board")
        self.assertEqual(7, info1["id"])
        info2 = pub.find_board("Trusted_Board")
        self.assertEqual(7, info2["id"])
        self.assertEqual(2, len(created))
        self.assertTrue(created[0].closed)

    def test_broken_pipe_on_set_score_never_retries_and_is_unknown_not_unsent(self):
        pub, created = self._make_publisher([
            [_FakeResponse(200, _board_found_bytes()), BrokenPipeError("reset after write")],
            [_FakeResponse(200, json.dumps({"result": {"result": 1}}).encode())],
        ])
        policy = {"boardId": 7, "mode": "speedrun", "targetBoard": "Trusted_Board"}
        with self.assertRaises(ProviderUnavailable) as ctx:
            pub.set_score(policy, "76561198000000001", 99)
        self.assertNotIsInstance(ctx.exception, WriteNotSent)
        # Only 1 connection created; SetLeaderboardScore was NOT retried on a second connection.
        self.assertEqual(1, len(created))
        self.assertEqual(2, len(created[0].requests))
        self.assertTrue(created[0].closed)

    def test_non_200_oversized_and_will_close_discard_connection_without_slot_leak(self):
        pub, created = self._make_publisher([
            [_FakeResponse(503, b"service unavailable")],
            [_FakeResponse(200, b"x" * (2 * 1024 * 1024 + 10))],
            [_FakeResponse(200, b"not-json", will_close=True)],
            [_FakeResponse(200, _board_found_bytes())],
        ], pool_size=1)
        for _ in range(3):
            with self.assertRaises(ProviderUnavailable):
                pub.find_board("Trusted_Board")
        # Pool size is 1: if any slot leaked, this 4th call would hang/fail.
        self.assertEqual(7, pub.find_board("Trusted_Board")["id"])
        self.assertTrue(all(c.closed for c in created[:3]))


class PublicationRecoveryAndGuardTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="ze-pub-recovery-")
        self.addCleanup(self.temp.cleanup)
        self.clock = 1_700_000_000.0
        self.sink = _FakeSink()
        self.config = {
            "enabled": True,
            "profiles": [{
                "board": "S1_Speed",
                "targetBoard": "Trusted_S1_Speed",
                "boardId": 11,
                "mode": "speedrun",
                "maxAgeSeconds": 7 * 86400,
                "publish": True,
                "builds": ["1.0"],
                "rules": ["r1"],
                "content": ["c1"],
                "rooms": {"r1": True},
            }],
        }

    def _make_service(self, *, require_existing=False, db_name="runs.sqlite3"):
        return _StageGame(
            str(Path(self.temp.name) / db_name),
            b"unattended-test-signing-key-32-bytes!",
            self.config,
            self.sink,
            lambda: self.clock,
            authenticator=lambda t: "subj-1",
            require_existing_db=require_existing,
            sleep=lambda _: None,
        )

    def _start_and_finish(self, svc, run_hex):
        start = svc.start({
            "clientRunId": run_hex,
            "board": "S1_Speed",
            "build": "1.0",
            "rules": "r1",
            "content": "c1",
            "seed": "42",
            "ticket": "aa" + run_hex[:8],
        })
        ev1 = svc.event(start["runId"], start["token"], {
            "sequence": 1, "nonce": start["nonce"], "kind": "enter", "roomIndex": 1, "room": "r1", "battleMs": 1000,
        })
        return start, ev1

    def test_require_existing_db_fails_closed_on_missing_or_empty_file(self):
        with self.assertRaises(LedgerBootstrapError):
            self._make_service(require_existing=True, db_name="missing.sqlite3")
        empty = Path(self.temp.name) / "empty.sqlite3"
        empty.write_bytes(b"")
        with self.assertRaises(LedgerBootstrapError):
            self._make_service(require_existing=True, db_name="empty.sqlite3")
        # Create valid DB first, then require_existing=True succeeds.
        self._make_service(require_existing=False, db_name="valid.sqlite3")
        ok = self._make_service(require_existing=True, db_name="valid.sqlite3")
        ready, payload = build_readiness(ok.ledger, "stage-game", ok.enabled, db_path=ok.db_path)
        self.assertTrue(ready)
        self.assertTrue(payload["ready"])
        self.assertTrue(build_liveness("stage-game", ok.enabled)["live"])

    def test_orphaned_ready_and_unsent_ready_both_recover_with_grace(self):
        svc = self._make_service()
        # Run 1: orphaned ready (simulated crash between _record_event_locked and publish).
        s1, ev1 = self._start_and_finish(svc, "1" * 32)
        svc._record_event(s1["runId"], s1["token"], {
            "sequence": 2, "nonce": ev1["nonce"], "kind": "finish", "roomIndex": 1, "room": "r1", "battleMs": 2000,
        })
        # Within grace (15s): orphan is NOT raced yet.
        res0 = svc.retry_pending_publications(ready_grace_seconds=15.0)
        self.assertEqual([], res0["processed"])
        # Advance past grace: orphan is recovered and published once.
        self.clock += 20.0
        res1 = svc.retry_pending_publications(ready_grace_seconds=15.0)
        self.assertEqual(1, len(res1["processed"]))
        self.assertEqual("published", res1["processed"][0]["state"])
        self.assertTrue(res1["processed"][0]["wasOrphan"])
        self.assertEqual(1, len(self.sink.writes))

        # Run 2: WriteNotSent recovers immediately without waiting ready_grace.
        self.sink.failure = WriteNotSent("verify failed")
        s2, ev2 = self._start_and_finish(svc, "2" * 32)
        fin2 = svc.event(s2["runId"], s2["token"], {
            "sequence": 2, "nonce": ev2["nonce"], "kind": "finish", "roomIndex": 1, "room": "r1", "battleMs": 2500,
        })
        self.assertEqual("ready", fin2["state"])
        self.sink.failure = None
        res2 = svc.retry_pending_publications(ready_grace_seconds=60.0)
        self.assertEqual(1, len(res2["processed"]))
        self.assertEqual("published", res2["processed"][0]["state"])
        self.assertEqual(2, len(self.sink.writes))

    def test_local_commit_busy_retries_without_redispatching_publisher(self):
        svc = self._make_service()
        s1, ev1 = self._start_and_finish(svc, "3" * 32)
        svc._record_event(s1["runId"], s1["token"], {
            "sequence": 2, "nonce": ev1["nonce"], "kind": "finish", "roomIndex": 1, "room": "r1", "battleMs": 2000,
        })
        orig_db = svc._db
        call_count = {"n": 0}

        def flaky_db(lock_key=None):
            call_count["n"] += 1
            # 1st call is claim ('writing'), 2nd & 3rd calls fail local commit with SQLITE_BUSY, 4th succeeds.
            if call_count["n"] in (2, 3):
                raise LedgerUnavailable("busy")
            return orig_db(lock_key)

        svc._db = flaky_db
        result = svc.publish(s1["runId"])
        self.assertEqual("published", result["state"])
        # External publisher was called ONCE despite two local commit retries!
        self.assertEqual(1, len(self.sink.writes))

    def test_live_sqlite_stale_writing_converges_to_unknown_without_redispatch(self):
        svc = self._make_service()
        s1, ev1 = self._start_and_finish(svc, "4" * 32)
        svc._record_event(s1["runId"], s1["token"], {
            "sequence": 2, "nonce": ev1["nonce"], "kind": "finish", "roomIndex": 1, "room": "r1", "battleMs": 2000,
        })
        # Simulate crash right after claiming writing (before final update).
        with svc.ledger.transaction() as db:
            db.execute("UPDATE runs SET state='writing' WHERE id=?", (s1["runId"],))
            svc._upsert_lifecycle(db, s1["runId"], dispatch_claimed_at=self.clock)
        self.clock += 130.0
        converged = svc.converge_stale_writes()
        self.assertEqual(1, converged)
        self.assertEqual("unknown", svc.status(s1["runId"], s1["token"])["state"])
        self.assertEqual(0, len(self.sink.writes))

    def test_metrics_exposition_and_recovery_drill(self):
        svc = self._make_service()
        s1, ev1 = self._start_and_finish(svc, "5" * 32)
        svc.event(s1["runId"], s1["token"], {
            "sequence": 2, "nonce": ev1["nonce"], "kind": "finish", "roomIndex": 1, "room": "r1", "battleMs": 2000,
        })
        metrics = svc.metrics
        metrics.observe_request("start", "POST", 201, 0.42, limit_seconds=0.01, work_seconds=0.02, provider_seconds=0.39)
        summary = collect_ledger_metrics(svc, metrics, now=self.clock)
        self.assertTrue(summary["ready"])
        prom = metrics.render_prometheus(extra_labels={"game": "stage"})
        self.assertIn('ze_leaderboards_ledger_runs{game="stage",state="published"} 1', prom)
        self.assertIn('ze_leaderboards_requests_total{endpoint="start",game="stage",method="POST",status_class="2xx"} 1', prom)
        # Ensure no run IDs or subjects leak into metrics text.
        self.assertNotIn(s1["runId"], prom)
        self.assertNotIn("subj-1", prom)

        # Create recovery bundle and run isolated offline recovery drill.
        app_dir = Path(self.temp.name) / "app"
        app_dir.mkdir()
        (app_dir / "app.py").write_text("# stub\n", encoding="utf-8")
        (app_dir / "service.py").write_text("# stub\n", encoding="utf-8")
        cfg_dir = Path(self.temp.name) / "cfg"
        cfg_dir.mkdir()
        for name, body in (("policy", "{}"), ("signing-key", "k" * 32), ("publisher-key", "a" * 32)):
            (cfg_dir / name).write_text(body, encoding="utf-8")
        out_dir = Path(self.temp.name) / "backups"
        receipt = backup(
            {
                "ledger": svc.db_path,
                "app": str(app_dir),
                "policy": str(cfg_dir / "policy"),
                "signing-key": str(cfg_dir / "signing-key"),
                "publisher-key": str(cfg_dir / "publisher-key"),
            },
            out_dir,
            "20261214T000000Z",
            keep_sqlite_snapshot=False,
        )
        drill = run_recovery_drill(out_dir / receipt["bundle"])
        self.assertTrue(drill["ok"])
        self.assertEqual("ok", drill["quickCheck"])
        self.assertEqual(1, drill["runsCount"])


class UnifiedCompactionAndCapacitySimulationTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="ze-compact-sim-")
        self.addCleanup(self.temp.cleanup)
        self.db_path = Path(self.temp.name) / "runs.sqlite3"
        # Enable INCREMENTAL auto_vacuum on fresh DB as in production.
        con = sqlite3.connect(str(self.db_path))
        con.execute("PRAGMA auto_vacuum = INCREMENTAL")
        con.close()
        self.ledger = SQLiteLedger(str(self.db_path))
        self.ledger.initialize(False)

    def test_limits_period_index_and_out_of_band_prune(self):
        with self.ledger.transaction() as db:
            for i in range(10):
                db.execute("INSERT INTO limits VALUES(?,?,1)", (f"b{i}", 1000 + i * 60))
            db.execute("INSERT INTO limits VALUES('fresh',?,1)", (200_000,))
        with self.ledger.snapshot() as db:
            plan = " ".join(r[3] for r in db.execute(
                "EXPLAIN QUERY PLAN SELECT rowid FROM limits WHERE period < ? ORDER BY period LIMIT 512", (100_000,)
            ).fetchall())
        self.assertIn("limits_period", plan)
        res = prune_limits(self.ledger, 200_000, retention_seconds=86400)
        self.assertEqual(10, res["deleted"])
        with self.ledger.snapshot() as db:
            self.assertEqual(1, db.execute("SELECT COUNT(*) FROM limits").fetchone()[0])

    def test_400_day_unattended_compaction_keeps_events_strictly_bounded(self):
        """Simulate 400 days of published/revoked runs + daily compact_ledger and verify bounded growth."""
        day = 86400
        base = 1_700_000_000
        payload = json.dumps({"request": {"kind": "clear", "evidence": {"v": "x" * 200}}, "receivedAt": base})
        batch_payload = json.dumps({"batch": {"hash": "h", "receipt": {}}, "receivedAt": base})

        # Simulate 400 days (in 40x10-day batches to avoid 400 NTFS fsyncs in unit tests),
        # 3 runs/day x 12 events/run (= 1,200 runs, 14,400 events total created) + daily compact_ledger.
        for block in range(40):
            with self.ledger.transaction() as db:
                for offset in range(10):
                    d = block * 10 + offset
                    now = base + d * day
                    for k in range(3):
                        rid = f"d{d:03d}r{k}"
                        state = "published" if k != 2 else "revoked"
                        # Long expiry (14d) like Endless/SpeedRun to prove terminal_at pruning works BEFORE expiry!
                        db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", (
                            rid, "subj", rid, "h", rid, "{}", now, now + 14 * day,
                            state, 11, "nonce", 5, "r5", 1, 1000, 50, None,
                        ))
                        db.execute("INSERT INTO run_lifecycle(run_id, terminal_at, dispatch_claimed_at, ready_at) VALUES(?,?,NULL,NULL)", (rid, now))
                        for seq in range(12):
                            body = batch_payload if seq == 9 else payload
                            db.execute("INSERT INTO events VALUES(?,?,?,?)", (rid, seq, "h", body))
                    db.execute("INSERT INTO limits VALUES(?,?,1)", (f"ip-{d}", now))

            block_end_now = base + (block * 10 + 9) * day
            compact_ledger(self.ledger, block_end_now + 3600, terminal_grace_seconds=GRACE_SECONDS, incremental_vacuum_pages=500)

        # Verify dry_run reports 0 remaining expired candidates and total events are strictly bounded:
        # At most 3 retained events/run for 397 pruned days (~1191*3 = 3573) + full 12 events for last 4 days (~144).
        with self.ledger.snapshot() as db:
            total_events = db.execute("SELECT COUNT(*) FROM events").fetchone()[0]
            total_limits = db.execute("SELECT COUNT(*) FROM limits").fetchone()[0]
            mid_old = db.execute("""
                SELECT COUNT(*) FROM events e JOIN runs r ON r.id = e.run_id
                WHERE r.started < ? AND e.sequence > 0 AND e.sequence < r.sequence AND e.sequence <> 9
            """, (base + (399 - 4) * day,)).fetchone()[0]
        self.assertEqual(0, mid_old)
        self.assertLess(total_events, 4000)  # Down from 14,400 created events!
        self.assertLessEqual(total_limits, 5)
        dry = compact_ledger(self.ledger, base + 399 * day + 3600, dry_run=True)
        self.assertEqual([], dry["candidateRunIds"])


if __name__ == "__main__":
    unittest.main()
