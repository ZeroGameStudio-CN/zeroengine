"""Durable run delivery kernel. Game rules and verified identity/publication are adapters.

One deployment/ledger/signing key per game. No shared multi-tenant database.
"""
import hashlib
import hmac
import json
import math
import re
import secrets
import time

from .common import (Rejected, AuthenticationRejected, ProviderUnavailable, WriteNotSent,
                     canonical, digest, text, integer, fields)
from .ledger import LedgerUnavailable, SQLiteLedger
from .maintenance import prune_history
from .metrics import LeaderboardMetrics

NATIVE_ROOM_FLOW_VERSION = 2
DEFAULT_STALE_WRITE_SECONDS = 120.0
LOCAL_COMMIT_RETRY_DELAYS = (0.05, 0.15, 0.30)

class RunService:
    provider_unavailable_code = "provider_unavailable"
    write_not_sent_reason = "publisher_request_not_sent"

    def __init__(self, db_path, signing_key, config, publisher, clock=time.time,
                 *, recover_interrupted=True, ledger=None, authenticator=None,
                 metrics=None, require_existing_db=False, stale_write_seconds=DEFAULT_STALE_WRITE_SECONDS,
                 sleep=time.sleep):
        if len(signing_key) < 32:
            raise ValueError("Run signing key must have at least 256 bits")
        self.db_path, self._key, self.publisher, self.clock = db_path, signing_key, publisher, clock
        self.authenticator = authenticator
        self.metrics = metrics if metrics is not None else LeaderboardMetrics()
        self.stale_write_seconds = float(stale_write_seconds)
        self._sleep = sleep
        self.policies = self.validate_policies(config)
        self.enabled = config.get("enabled") is True
        self.auto_compatible = config.get("autoCompatible") is True
        self._next_history_prune = 0
        self.ledger = ledger if ledger is not None else SQLiteLedger(db_path, require_existing=require_existing_db)
        self.ledger.initialize(recover_interrupted)

    @staticmethod
    def validate_policies(config):
        raise NotImplementedError("The game adapter must validate its policies.")

    def _auto_template(self, board):
        return None

    def _prepare_template(self, policy, board):
        return policy

    def _is_public_test(self, policy):
        return False

    @staticmethod
    def _validate_ticket(ticket):
        return text(ticket, 8192)

    @staticmethod
    def _normalize_event(body):
        return dict(body)

    def _apply_progress(self, db, row, body, policy):
        raise NotImplementedError("The game adapter must validate progress and derive scores.")

    def _db(self, lock_key=None):
        return self.ledger.transaction(lock_key)

    def _token(self, run_id: str) -> str:
        return hmac.new(self._key, run_id.encode("ascii"), hashlib.sha256).hexdigest()

    def rate_limit(self, identity: str, limit: int, seconds: int = 60):
        now = int(self.clock())
        bucket, period = digest(identity), now // seconds * seconds
        with self._db("limit:" + bucket) as db:
            # Expired limit rows are cleaned out-of-band by maintenance.prune_limits.
            row = db.execute("SELECT count FROM limits WHERE bucket=? AND period=?", (bucket, period)).fetchone()
            if row and row[0] >= limit:
                raise Rejected("rate_limited", 429)
            db.execute("INSERT INTO limits VALUES(?,?,1) ON CONFLICT(bucket,period) DO UPDATE SET count=limits.count+1",
                       (bucket, period))

    def _result(self, row, include_token=False) -> dict:
        policy = json.loads(row["policy"])
        result = {"runId": row["id"], "sequence": row["sequence"], "nonce": row["nonce"],
                  "state": row["state"], "score": row["score"] or 0,
                  "targetBoard": policy["targetBoard"], "expiresAt": row["expires"], "evidenceVersion": 1,
                  "roomKinds": 1 if policy.get("_autoCompatible", self.auto_compatible) else 0, "batchVersion": 1}
        if include_token:
            result["token"] = self._token(row["id"])
        return result

    def start(self, body: dict, *, room_flow_version: int = 0) -> dict:
        required = {"clientRunId", "board", "build", "rules", "content", "seed", "ticket"}
        if not isinstance(body, dict) or set(body) not in (required, required | {"startedAt"}):
            raise Rejected("invalid_fields")
        room_flow = integer(room_flow_version, 0)
        if room_flow not in (0, NATIVE_ROOM_FLOW_VERSION):
            raise Rejected("unsupported_room_flow")
        if not self.enabled:
            raise Rejected("ranked_unavailable", 503)
        client_id = text(body["clientRunId"], 32)
        if not re.fullmatch(r"[0-9a-f]{32}", client_id):
            raise Rejected("invalid_run_id")
        board_name = text(body["board"])
        policy = self.policies.get(board_name)
        template_pair = self._auto_template(board_name) if (not policy and self.auto_compatible) else None
        if not policy and not template_pair:
            raise Rejected("board_unavailable", 403)
        if template_pair:
            template_pair = (self._prepare_template(template_pair[0], board_name), template_pair[1])
        for field in ("build", "rules", "content"):
            text(body[field], 128)
        seed = text(body["seed"], 64)
        now = self.clock()
        if policy and not self.auto_compatible:
            # A display version is client-reported, not an authenticity proof. For
            # explicitly approved test cohorts, permit version-only rebuilds while
            # retaining the exact rules/content pair and every identity/run guard.
            compatible = {"rules": body["rules"], "content": body["content"]} in policy.get("compatibleBuildCohorts", [])
            for field, allowlist in (("build", "builds"), ("rules", "rules"), ("content", "content")):
                if field == "build" and compatible:
                    continue
                if body[field] not in policy[allowlist]:
                    raise Rejected("unsupported_" + field, 403)
        if "startedAt" in body:
            integer(body["startedAt"], 1)
        start_hash = digest({k: v for k, v in body.items() if k != "ticket"})
        ticket = self._validate_ticket(body["ticket"])
        try:
            steam_id = self.authenticator(ticket) if self.authenticator is not None else self.publisher.authenticate(ticket)
        except AuthenticationRejected:
            raise Rejected("invalid_ticket", 401) from None
        except ProviderUnavailable:
            raise Rejected(self.provider_unavailable_code, 503) from None
        check_policy = policy if policy else template_pair[0]
        public_test = self._is_public_test(check_policy)
        if check_policy.get("testAccounts") and not public_test and steam_id not in check_policy["testAccounts"]:
            raise Rejected("canary_account_required", 403)
        self.rate_limit("account-start:" + steam_id, 30, 60)
        ticket_hash = hashlib.sha256(ticket.lower().encode()).hexdigest()

        def _check_existing_and_insert(db, active_policy):
            existing = db.execute("SELECT * FROM runs WHERE steam_id=? AND client_id=?", (steam_id, client_id)).fetchone()
            if existing:
                if existing["start_hash"] != start_hash:
                    raise Rejected("idempotency_conflict", 409)
                return self._result(existing, include_token=True)
            if active_policy.get("seeds") and seed not in active_policy["seeds"]:
                raise Rejected("seed_unavailable", 403)
            if now < active_policy.get("startsAt", 0) or now >= active_policy.get("endsAt", math.inf):
                raise Rejected("cycle_unavailable", 403)
            if db.execute("SELECT 1 FROM runs WHERE ticket_hash=?", (ticket_hash,)).fetchone():
                raise Rejected("ticket_reused", 409)
            # Another start must not cancel an earlier offline finish waiting for delivery.
            # Each independently authenticated run has its own expiry, nonce chain and terminal state.
            run_id, nonce = secrets.token_hex(16), secrets.token_hex(16)
            started = now
            if "startedAt" in body:
                claimed_start = integer(body["startedAt"], 1)
                started = min(now, max(now - active_policy["maxAgeSeconds"], claimed_start))
            frozen = self._freeze_policy(active_policy, room_flow)
            expires = now + frozen["maxAgeSeconds"]
            db.execute("INSERT INTO runs VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", (
                run_id, steam_id, client_id, start_hash, ticket_hash, canonical(frozen), started, expires,
                "active", 0, nonce, 0, "", 0, 0, None, None,
            ))
            row = db.execute("SELECT * FROM runs WHERE id=?", (run_id,)).fetchone()
            # Reserve sequence zero for reviewable start claims, excluding the authentication ticket/token.
            db.execute("INSERT INTO events VALUES(?,?,?,?)", (run_id, 0, start_hash, canonical({
                "request": {k: v for k, v in body.items() if k != "ticket"},
                "receivedAt": now, "receipt": self._result(row),
            })))
            return self._result(row, True)

        if policy is not None:
            # Hot path: single DB transaction for idempotent retry or new run registration.
            with self._db("start:" + steam_id) as db:
                return _check_existing_and_insert(db, policy)

        # Auto-provisioning path: verify idempotency & cycle gates before calling external find_or_create_board.
        with self._db("start:" + steam_id) as db:
            existing = db.execute("SELECT * FROM runs WHERE steam_id=? AND client_id=?", (steam_id, client_id)).fetchone()
            if existing:
                if existing["start_hash"] != start_hash:
                    raise Rejected("idempotency_conflict", 409)
                return self._result(existing, include_token=True)
        template, target_board = template_pair
        if template.get("seeds") and seed not in template["seeds"]:
            raise Rejected("seed_unavailable", 403)
        if now < template.get("startsAt", 0) or now >= template.get("endsAt", math.inf):
            raise Rejected("cycle_unavailable", 403)
        try:
            created = self.publisher.find_or_create_board(target_board, template["mode"])
        except ProviderUnavailable:
            raise Rejected(self.provider_unavailable_code, 503) from None
        policy = dict(template, board=board_name, targetBoard=target_board, boardId=int(created["id"]),
                      builds=[body["build"]], rules=[body["rules"]], content=[body["content"]])
        self.policies[board_name] = policy
        with self._db("start:" + steam_id) as db:
            return _check_existing_and_insert(db, policy)

    def _authorized(self, db, run_id: str, token: str):
        if not re.fullmatch(r"[0-9a-f]{32}", run_id) or not re.fullmatch(r"[0-9a-f]{64}", token or ""):
            raise Rejected("invalid_receipt", 401)
        if not hmac.compare_digest(self._token(run_id), token):
            raise Rejected("invalid_receipt", 401)
        row = db.execute("SELECT * FROM runs WHERE id=?", (run_id,)).fetchone()
        if not row:
            raise Rejected("invalid_receipt", 401)
        row = self._recover_stale_write(db, row)
        return row

    @staticmethod
    def _upsert_lifecycle(db, run_id: str, *, terminal_at=None, dispatch_claimed_at=None, ready_at=None):
        db.execute(
            """INSERT INTO run_lifecycle(run_id, terminal_at, dispatch_claimed_at, ready_at)
               VALUES(?, ?, ?, ?)
               ON CONFLICT(run_id) DO UPDATE SET
                 terminal_at = COALESCE(excluded.terminal_at, run_lifecycle.terminal_at),
                 dispatch_claimed_at = COALESCE(excluded.dispatch_claimed_at, run_lifecycle.dispatch_claimed_at),
                 ready_at = COALESCE(excluded.ready_at, run_lifecycle.ready_at)""",
            (run_id, terminal_at, dispatch_claimed_at, ready_at),
        )

    def _recover_stale_write(self, db, row):
        if row["state"] != "writing":
            return row
        lc = db.execute("SELECT dispatch_claimed_at FROM run_lifecycle WHERE run_id=?", (row["id"],)).fetchone()
        claimed = lc[0] if lc and lc[0] is not None else None
        if claimed is None and self.ledger.shared:
            reason = row["reason"] or ""
            try:
                claimed = float(reason.removeprefix("dispatch_started:"))
            except ValueError:
                claimed = -math.inf
        if claimed is None:
            return row
        # Publisher calls are bounded. A much longer hold becomes unknown,
        # never a lease that permits redispatch.
        if self.clock() - claimed >= self.stale_write_seconds:
            if self.ledger.shared:
                db.execute(
                    "UPDATE runs SET state='unknown',reason='interrupted_write' WHERE id=? AND state='writing' AND reason IS NOT DISTINCT FROM ?",
                    (row["id"], row["reason"]),
                )
            else:
                db.execute(
                    "UPDATE runs SET state='unknown',reason='interrupted_write' WHERE id=? AND state='writing'",
                    (row["id"],),
                )
            self.metrics.inc_publication("stale_writing_converged")
            row = db.execute("SELECT * FROM runs WHERE id=?", (row["id"],)).fetchone()
        return row

    def status(self, run_id: str, token: str) -> dict:
        with self._db("run:" + run_id) as db:
            result = self._result(self._authorized(db, run_id, token))
        return self.publish(run_id) if result["state"] == "ready" else result

    def event(self, run_id: str, token: str, body: dict) -> dict:
        if not self.enabled:
            raise Rejected("ranked_unavailable", 503)
        result = self._record_event(run_id, token, body)
        return self.publish(run_id) if result["state"] == "ready" else result

    MAX_BATCH_EVENTS = 16
    MAX_BATCH_BYTES = 16 * 1024

    def batch(self, run_id: str, token: str, body: dict) -> dict:
        if not self.enabled:
            raise Rejected("ranked_unavailable", 503)
        if not isinstance(body, dict) or set(body) != {"sequence", "nonce", "events"}:
            raise Rejected("invalid_fields")
        first = integer(body["sequence"], 1)
        nonce = text(body["nonce"], 32)
        events = body["events"]
        if not isinstance(events, list) or not 1 <= len(events) <= self.MAX_BATCH_EVENTS:
            raise Rejected("invalid_batch")
        if len(json.dumps(body, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")) > self.MAX_BATCH_BYTES:
            raise Rejected("body_too_large", 413)
        essential = []
        for i, event in enumerate(events):
            required = {"kind", "roomIndex", "room", "battleMs"}
            if not isinstance(event, dict) or not required <= set(event) or set(event) - required - {"roomKind", "evidence"}:
                raise Rejected("invalid_fields")
            if event["kind"] in {"finish", "revoke"} and i != len(events) - 1:
                raise Rejected("invalid_batch")
            # Observations retain the same first-acceptance semantics as v1 retries.
            normalized = self._normalize_event(event)
            essential.append({k: v for k, v in normalized.items() if k != "evidence"})
        identity = digest({"sequence": first, "nonce": nonce, "events": essential})
        with self._db("run:" + run_id) as db:
            row = self._authorized(db, run_id, token)
            saved = db.execute("SELECT response FROM events WHERE run_id=? AND sequence=?", (run_id, first)).fetchone()
            if saved:
                marker = json.loads(saved[0]).get("batch", {})
                if marker.get("hash") != identity:
                    raise Rejected("idempotency_conflict", 409)
                result = self._result(row) if events[-1]["kind"] in {"finish", "revoke"} else marker["receipt"]
            else:
                if first != row["sequence"] + 1 or nonce != row["nonce"]:
                    raise Rejected("sequence_mismatch", 409)
                for event in events:
                    result = self._record_event_locked(db, row, dict(event, sequence=row["sequence"] + 1, nonce=row["nonce"]))
                    row = db.execute("SELECT * FROM runs WHERE id=?", (run_id,)).fetchone()
                envelope = json.loads(db.execute("SELECT response FROM events WHERE run_id=? AND sequence=?", (run_id, first)).fetchone()[0])
                envelope["batch"] = {"hash": identity, "receipt": result}
                db.execute("UPDATE events SET response=? WHERE run_id=? AND sequence=?", (canonical(envelope), run_id, first))
        return self.publish(run_id) if result["state"] == "ready" else result

    def _record_event(self, run_id: str, token: str, body: dict) -> dict:
        with self._db("run:" + run_id) as db:
            return self._record_event_locked(db, self._authorized(db, run_id, token), body)

    def _record_event_locked(self, db, row, body: dict) -> dict:
        run_id = row["id"]
        expected = {"sequence", "nonce", "kind", "roomIndex", "room", "battleMs"}
        if not isinstance(body, dict) or not expected <= set(body) or set(body) - expected - {"evidence", "roomKind"}:
            raise Rejected("invalid_fields")
        body = self._normalize_event(body)
        sequence = integer(body["sequence"], 1)
        text(body["nonce"], 32)
        kind, room = text(body["kind"], 16), text(body["room"])
        room_index, battle_ms = integer(body["roomIndex"], 1), integer(body["battleMs"])
        # Optional observations are frozen on first acceptance. Their numeric
        # formatting/availability must not invalidate a legitimate progress retry.
        event_hash = digest({key: value for key, value in body.items() if key != "evidence"})
        if kind not in {"enter", "clear", "finish", "revoke"}:
            raise Rejected("invalid_event")
        previous = db.execute("SELECT hash,response FROM events WHERE run_id=? AND sequence=?", (run_id, sequence)).fetchone()
        if previous:
            saved = json.loads(previous["response"])
            original = saved.get("request")
            # Older receivers included observations in the stored hash.
            original_hash = digest({key: value for key, value in original.items() if key != "evidence"}) if original else previous["hash"]
            if original_hash != event_hash:
                raise Rejected("idempotency_conflict", 409)
            # Return the original nonce for replayed progress; finish exposes the current write outcome.
            return self._result(row) if kind == "finish" else saved.get("receipt", saved)
        if row["state"] != "active":
            raise Rejected("run_closed", 409)
        now = self.clock()
        if now >= row["expires"]:
            raise Rejected("run_expired", 403)
        if sequence != row["sequence"] + 1 or body["nonce"] != row["nonce"]:
            raise Rejected("sequence_mismatch", 409)
        policy = json.loads(row["policy"])
        cleared, state, score, policy, assessment = self._apply_progress(db, row, body, policy)
        expires = self._next_expiry(row, policy, state, now)
        if state == "active":
            self._prune_active_events_locked(db, run_id, sequence, policy)
        nonce = secrets.token_hex(16)
        db.execute("UPDATE runs SET state=?,sequence=?,nonce=?,room_index=?,room=?,cleared=?,battle_ms=?,score=?,policy=?,expires=? WHERE id=?",
                   (state, sequence, nonce, room_index, room, cleared, battle_ms, score, canonical(policy), expires, run_id))
        if state in ("published", "revoked"):
            self._upsert_lifecycle(db, run_id, terminal_at=now)
        elif state == "ready":
            self._upsert_lifecycle(db, run_id, ready_at=now)
        result = self._result(db.execute("SELECT * FROM runs WHERE id=?", (run_id,)).fetchone())
        db.execute("INSERT INTO events VALUES(?,?,?,?)", (run_id, sequence, event_hash, canonical({
            "request": body, "receivedAt": now, "receipt": result,
            "assessment": assessment,
        })))
        return result

    @staticmethod
    def _next_expiry(row, policy, state, now):
        expires = row["expires"]
        if state != "active":
            return expires
        sliding = policy.get("slidingInactivitySeconds")
        if type(sliding) not in (int, float) or not math.isfinite(sliding) or sliding <= 0:
            return expires
        total_cap = policy.get("maxTotalAgeSeconds", policy["maxAgeSeconds"])
        if type(total_cap) not in (int, float) or not math.isfinite(total_cap) or total_cap <= 0:
            return expires
        # Extend monotonically forward while still strictly ahead of maintenance's
        # grace watermark (now - GRACE_SECONDS), bounded by started + maxTotalAgeSeconds.
        return max(expires, min(row["started"] + total_cap, now + sliding))

    @classmethod
    def _prune_active_events_locked(cls, db, run_id, sequence, policy):
        retain = policy.get("maxActiveRetainedEvents")
        if type(retain) is not int or retain < 32 or sequence <= retain or sequence % 32 != 0:
            return
        cutoff = sequence - retain
        cursor = policy.get("_prunedThroughSeq")
        if type(cursor) is not int or cursor < 0:
            cursor = 0
        if cursor >= cutoff:
            return
        candidates = db.execute(
            "SELECT sequence,response FROM events WHERE run_id=? AND sequence>? AND sequence<=? ORDER BY sequence LIMIT 128",
            (run_id, cursor, cutoff),
        ).fetchall()
        if not candidates:
            policy["_prunedThroughSeq"] = cutoff
            return
        cleared = set(policy.get("_prunedCleared") or ())
        pruned_any = False
        last_scanned = cursor
        for seq, raw in candidates:
            last_scanned = seq
            envelope = json.loads(raw)
            if envelope.get("assessment", {}).get("findings"):
                continue
            request = envelope.get("request", {})
            if request.get("kind") == "clear" and request.get("room"):
                cleared.add(request["room"])
            db.execute("DELETE FROM events WHERE run_id=? AND sequence=?", (run_id, seq))
            pruned_any = True
        if pruned_any and cleared:
            policy["_prunedCleared"] = sorted(cleared)
        policy["_prunedThroughSeq"] = cutoff if len(candidates) < 128 else last_scanned

    @staticmethod
    def _history(db, run_id):
        # Endless runs may contain thousands of observations. Stream the ledger
        # and keep only a bounded decision summary, never the entire JSON history.
        run_row = db.execute("SELECT policy FROM runs WHERE id=?", (run_id,)).fetchone()
        run_policy = json.loads(run_row[0]) if run_row and isinstance(run_row[0], str) else {}
        result = {"start": {}, "cleared": set(run_policy.get("_prunedCleared") or ()), "findings": [], "findingCount": 0}
        for row in db.execute("SELECT sequence,response FROM events WHERE run_id=? AND sequence>=0 ORDER BY sequence", (run_id,)):
            envelope = json.loads(row[1])
            request = envelope.get("request", {})
            if row[0] == 0:
                result["start"] = request
            if request.get("kind") == "clear":
                result["cleared"].add(request.get("room"))
            findings = envelope.get("assessment", {}).get("findings", [])
            result["findingCount"] += len(findings)
            result["findings"].extend(findings[:max(0, 128 - len(result["findings"]))])
        return result

    def review_report(self, run_id=None, limit=100):
        """Private operator use only; no HTTP admin endpoint or auth secrets."""
        integer(limit, 1, 100)
        with self._db() as db:
            rows = db.execute("SELECT * FROM runs WHERE id=?" if run_id else
                              "SELECT * FROM runs WHERE state='review' ORDER BY started LIMIT ?",
                              (run_id,) if run_id else (limit,)).fetchall()
            result = []
            for row in rows:
                last = db.execute("SELECT response FROM events WHERE run_id=? AND sequence>=0 ORDER BY sequence DESC LIMIT 1", (row["id"],)).fetchone()
                summary = json.loads(last[0]).get("assessment", {}).get("summary") if last else None
                if summary is None:
                    history = self._history(db, row["id"])
                    summary = {key: history[key] for key in ("findings", "findingCount")}
                progress = []
                if run_id:
                    progress = [json.loads(r[0]).get("request", {}) for r in db.execute(
                        "SELECT response FROM events WHERE run_id=? AND sequence>=0 ORDER BY sequence DESC LIMIT 100", (row["id"],))]
                    progress.reverse()
                event_count = db.execute("SELECT count(*) FROM events WHERE run_id=? AND sequence>=0", (row["id"],)).fetchone()[0]
                result.append({"runId": row["id"], "account": "***" + row["steam_id"][-4:],
                               "state": row["state"], "score": row["score"],
                               "targetBoard": json.loads(row["policy"])["targetBoard"],
                               "findings": summary["findings"], "findingCount": summary["findingCount"],
                               "findingsTruncated": summary["findingCount"] > len(summary["findings"]),
                               "progress": progress, "eventCount": event_count,
                               "progressTruncated": event_count > len(progress),
                               "decisions": [json.loads(r[0]) for r in db.execute(
                                   "SELECT response FROM events WHERE run_id=? AND sequence<0 ORDER BY sequence DESC", (row["id"],))]})
            return result

    def decide_review(self, run_id, approve, actor, reason):
        """Explicit audited operator decision; never called by player routes."""
        if not self.enabled:
            raise Rejected("ranked_unavailable", 503)
        if type(approve) is not bool:
            raise Rejected("invalid_decision")
        for value, maximum in ((actor, 80), (reason, 500)):
            if not isinstance(value, str) or not value.strip() or len(value) > maximum or any(ord(c) < 32 for c in value):
                raise Rejected("review_reason_required")
        decision = {"approve": approve, "actor": actor, "reason": reason}
        with self._db("run:" + run_id) as db:
            row = db.execute("SELECT * FROM runs WHERE id=?", (run_id,)).fetchone()
            if not row:
                raise Rejected("run_not_found", 404)
            policy = json.loads(row["policy"])
            current = self.policies.get(policy["board"])
            if approve and row["state"] in {"review", "ready"} and (
                    not current or not current.get("publish", False) or current["boardId"] != policy["boardId"] or
                    current["targetBoard"] != policy["targetBoard"]):
                raise Rejected("publication_policy_changed", 409)
            previous = db.execute("SELECT hash FROM events WHERE run_id=? AND sequence=-1", (run_id,)).fetchone()
            if previous:
                if previous[0] != digest(decision):
                    raise Rejected("review_decision_conflict", 409)
            else:
                if row["state"] != "review":
                    raise Rejected("run_not_in_review", 409)
                state = "ready" if approve else "not_published"
                db.execute("UPDATE runs SET state=?,reason=? WHERE id=?", (state, "operator_review", run_id))
                now_ts = self.clock()
                if state == "ready":
                    self._upsert_lifecycle(db, run_id, ready_at=now_ts)
                db.execute("INSERT INTO events VALUES(?,?,?,?)", (run_id, -1, digest(decision), canonical({
                    "decision": decision, "receivedAt": now_ts, "state": state})))
            result = self._result(db.execute("SELECT * FROM runs WHERE id=?", (run_id,)).fetchone())
        # Review expiry never destroys a legitimate held result. Unknown/writing
        # remains terminal for retries; publish() only dispatches known ready.
        return self.publish(run_id) if result["state"] == "ready" else result

    def publish(self, run_id: str) -> dict:
        if not self.enabled:
            raise Rejected("ranked_unavailable", 503)
        with self._db("run:" + run_id) as db:
            row = db.execute("SELECT * FROM runs WHERE id=?", (run_id,)).fetchone()
            row = self._recover_stale_write(db, row)
            if row["state"] != "ready":
                return self._result(row)
            claimed_at = self.clock()
            claim = "dispatch_started:" + str(claimed_at) if self.ledger.shared else None
            db.execute("UPDATE runs SET state='writing',reason=? WHERE id=?", (claim, run_id))
            self._upsert_lifecycle(db, run_id, dispatch_claimed_at=claimed_at)
            policy, steam_id, score = json.loads(row["policy"]), row["steam_id"], row["score"]
        try:
            self.publisher.set_score(policy, steam_id, score)
            state, reason = "published", None
        except WriteNotSent:
            state, reason = "ready", self.write_not_sent_reason
        except Exception:
            # No key, ticket, token, response body or exception URL is logged.
            state, reason = "unknown", "publisher_outcome_unconfirmed"
        self.metrics.inc_publication(state if state != "ready" else "ready_unsent")
        # Retry ONLY the final local ledger commit on transient SQLITE_BUSY;
        # NEVER re-dispatch the external publisher call.
        for attempt in range(len(LOCAL_COMMIT_RETRY_DELAYS) + 1):
            try:
                with self._db("run:" + run_id) as db:
                    db.execute("UPDATE runs SET state=?,reason=? WHERE id=? AND state='writing'", (state, reason, run_id))
                    if state == "published":
                        self._upsert_lifecycle(db, run_id, terminal_at=self.clock())
                    return self._result(db.execute("SELECT * FROM runs WHERE id=?", (run_id,)).fetchone())
            except LedgerUnavailable:
                if attempt >= len(LOCAL_COMMIT_RETRY_DELAYS):
                    self.metrics.inc_publication("local_commit_failed")
                    raise
                self.metrics.inc_publication("local_commit_retried")
                self._sleep(LOCAL_COMMIT_RETRY_DELAYS[attempt])

    def converge_stale_writes(self, *, limit: int = 32) -> int:
        """Converge live writing claims that exceeded stale_write_seconds into unknown (never re-dispatch)."""
        converged = 0
        with self.ledger.snapshot() as db:
            rows = db.execute("SELECT id FROM runs WHERE state='writing' ORDER BY id LIMIT ?", (int(limit),)).fetchall()
        for item in rows:
            with self._db("run:" + item[0]) as db:
                row = db.execute("SELECT * FROM runs WHERE id=?", (item[0],)).fetchone()
                if row and row["state"] == "writing":
                    updated = self._recover_stale_write(db, row)
                    if updated["state"] == "unknown":
                        converged += 1
        return converged

    def retry_pending_publications(
        self,
        after_run_id: str = "",
        *,
        max_runs: int = 8,
        budget_seconds: float = 10.0,
        ready_grace_seconds: float = 15.0,
        can_retry=None,
    ) -> dict:
        """Bounded fair sweep over known-unsent and orphaned-ready runs (never replays unknown/review)."""
        if not self.enabled:
            return {"processed": [], "lastRunId": after_run_id, "staleConverged": 0, "stoppedByBudget": False}
        stale_converged = self.converge_stale_writes()
        deadline = time.monotonic() + float(budget_seconds)
        now = self.clock()
        processed = []
        cursor = after_run_id or ""
        stopped_by_budget = False

        with self.ledger.snapshot() as db:
            # Query after cursor first, then wrap around for fair starvation-free rotation.
            query = """
                SELECT r.id, r.reason, r.started, r.policy, l.ready_at
                FROM runs r
                LEFT JOIN run_lifecycle l ON l.run_id = r.id
                WHERE r.state = 'ready'
                  AND (r.reason = ? OR r.reason IS NULL OR r.reason = '')
                  AND r.id > ?
                ORDER BY r.id LIMIT ?
            """
            rows = list(db.execute(query, (self.write_not_sent_reason, cursor, int(max_runs) * 2)).fetchall())
            if len(rows) < int(max_runs) and cursor:
                wrap_query = """
                    SELECT r.id, r.reason, r.started, r.policy, l.ready_at
                    FROM runs r
                    LEFT JOIN run_lifecycle l ON l.run_id = r.id
                    WHERE r.state = 'ready'
                      AND (r.reason = ? OR r.reason IS NULL OR r.reason = '')
                      AND r.id <= ?
                    ORDER BY r.id LIMIT ?
                """
                rows.extend(db.execute(wrap_query, (self.write_not_sent_reason, cursor, int(max_runs) * 2)).fetchall())

        for row in rows:
            if len(processed) >= int(max_runs):
                break
            if time.monotonic() >= deadline:
                stopped_by_budget = True
                break
            run_id, reason, started, policy_raw, ready_at = row[0], row[1], row[2], row[3], row[4]
            # Orphaned ready rows (reason is None/'') wait ready_grace_seconds so an
            # in-flight request that just committed ready is not raced unnecessarily.
            if reason != self.write_not_sent_reason:
                ref_ts = ready_at if ready_at is not None else started
                if ref_ts is not None and (now - float(ref_ts)) < float(ready_grace_seconds):
                    continue
            if can_retry is not None and not can_retry(row):
                continue
            outcome = self.publish(run_id)
            cursor = run_id
            processed.append({"runId": run_id, "state": outcome["state"], "wasOrphan": reason != self.write_not_sent_reason})
            if outcome["state"] == "published":
                self.metrics.inc_publication("recovered_ready")
        return {
            "processed": processed,
            "lastRunId": cursor,
            "staleConverged": stale_converged,
            "stoppedByBudget": stopped_by_budget,
        }

    def prune_history(self):
        """Compatibility entrypoint; production invokes maintenance out of band."""
        now = self.clock()
        if now < self._next_history_prune:
            return
        self._next_history_prune = now + 600
        return prune_history(self.ledger, now)

    def _freeze_policy(self, policy, room_flow):
        return dict(policy, _autoCompatible=self.auto_compatible, _roomFlowVersion=room_flow)
