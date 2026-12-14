"""Fixed-purpose Steam publisher transport. Never expose a generic proxy."""
from __future__ import annotations

from contextlib import contextmanager
from contextvars import ContextVar
import http.client
import json
import logging
import os
from pathlib import Path
import queue
import re
import ssl
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

log = logging.getLogger("zeroengine.leaderboards")

from .common import (AuthenticationRejected as InvalidTicket,
                     ProviderUnavailable as SteamUnavailable, WriteNotSent as SteamWriteNotSent)

STEAM_HOST = "partner.steam-api.com"
MAX_RESPONSE_BYTES = 2 * 1024 * 1024
DEFAULT_REQUEST_TIMEOUT = 10.0
DEFAULT_PUBLISH_TIMEOUT = 18.0
DEFAULT_POOL_SIZE = 4
DEFAULT_IDLE_TTL = 30.0

_active_scope: ContextVar["_TransportScope | None"] = ContextVar("ze_steam_transport_scope", default=None)


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class _TransportScope:
    __slots__ = ("deadline", "conn", "from_pool", "retry_stale", "operation")

    def __init__(self, deadline: float, operation: str, retry_stale: bool = False):
        self.deadline = deadline
        self.conn: http.client.HTTPSConnection | None = None
        self.from_pool = False
        self.retry_stale = retry_stale
        self.operation = operation


class _HTTPSConnectionPool:
    """Bounded thread-safe stdlib HTTPS Keep-Alive pool (no proxy, no redirects)."""

    def __init__(
        self,
        host: str = STEAM_HOST,
        *,
        max_size: int = DEFAULT_POOL_SIZE,
        idle_ttl: float = DEFAULT_IDLE_TTL,
        ssl_context: ssl.SSLContext | None = None,
        connection_factory=None,
        clock=time.monotonic,
        metrics=None,
    ):
        self.host = host
        self.max_size = max(1, int(max_size))
        self.idle_ttl = max(1.0, float(idle_ttl))
        self._ssl_context = ssl_context if ssl_context is not None else ssl.create_default_context()
        self._connection_factory = connection_factory
        self._clock = clock
        self._metrics = metrics
        self._idle: queue.LifoQueue[tuple[http.client.HTTPSConnection, float]] = queue.LifoQueue(maxsize=self.max_size)
        self._slots = threading.BoundedSemaphore(self.max_size)
        self._closed = False
        self._lock = threading.Lock()

    def _new_connection(self, timeout: float) -> http.client.HTTPSConnection:
        if self._connection_factory is not None:
            conn = self._connection_factory(self.host, timeout=timeout, context=self._ssl_context)
        else:
            conn = http.client.HTTPSConnection(self.host, port=443, timeout=timeout, context=self._ssl_context)
        if self._metrics is not None:
            self._metrics.inc_pool("created")
        return conn

    @staticmethod
    def _close_quietly(conn: http.client.HTTPSConnection | None) -> None:
        if conn is not None:
            try:
                conn.close()
            except Exception:
                pass

    def acquire(self, deadline: float) -> tuple[http.client.HTTPSConnection, bool]:
        remaining = deadline - self._clock()
        if remaining <= 0:
            raise TimeoutError("Steam request deadline exceeded before acquiring pool slot")
        if not self._slots.acquire(timeout=remaining):
            if self._metrics is not None:
                self._metrics.inc_pool("pool_timeout")
            raise TimeoutError("Steam connection pool exhausted")
        try:
            now = self._clock()
            while True:
                try:
                    conn, returned_at = self._idle.get_nowait()
                except queue.Empty:
                    break
                if self._closed or (now - returned_at) > self.idle_ttl or getattr(conn, "sock", None) is None:
                    self._close_quietly(conn)
                    if self._metrics is not None:
                        self._metrics.inc_pool("discarded")
                    continue
                rem = deadline - self._clock()
                if rem <= 0:
                    self._close_quietly(conn)
                    raise TimeoutError("Steam request deadline exceeded")
                conn.timeout = rem
                try:
                    conn.sock.settimeout(rem)
                except OSError:
                    self._close_quietly(conn)
                    if self._metrics is not None:
                        self._metrics.inc_pool("discarded")
                    continue
                if self._metrics is not None:
                    self._metrics.inc_pool("reused")
                return conn, True

            rem = deadline - self._clock()
            if rem <= 0:
                raise TimeoutError("Steam request deadline exceeded")
            return self._new_connection(rem), False
        except BaseException:
            self._slots.release()
            raise

    def release(self, conn: http.client.HTTPSConnection | None, *, reusable: bool) -> None:
        try:
            if not reusable or self._closed or conn is None or getattr(conn, "sock", None) is None:
                self._close_quietly(conn)
                if conn is not None and self._metrics is not None:
                    self._metrics.inc_pool("discarded")
                return
            try:
                self._idle.put_nowait((conn, self._clock()))
            except queue.Full:
                self._close_quietly(conn)
                if self._metrics is not None:
                    self._metrics.inc_pool("discarded")
        finally:
            self._slots.release()

    def replace(self, bad_conn: http.client.HTTPSConnection | None, deadline: float) -> http.client.HTTPSConnection:
        self._close_quietly(bad_conn)
        if self._metrics is not None:
            self._metrics.inc_pool("discarded")
        rem = deadline - self._clock()
        if rem <= 0:
            raise TimeoutError("Steam request deadline exceeded before reconnect")
        return self._new_connection(rem)

    def close(self) -> None:
        with self._lock:
            self._closed = True
        while True:
            try:
                conn, _ = self._idle.get_nowait()
            except queue.Empty:
                break
            self._close_quietly(conn)


def _env_bool(name: str, default: bool) -> bool:
    raw = os.environ.get(name, "").strip().lower()
    if not raw:
        return default
    return raw in {"1", "true", "yes", "on"}


class SteamPublisher:
    # Class-level defaults preserve compatibility for test doubles that override
    # __init__ or use object.__new__(SteamPublisher) without calling super().__init__.
    _request_timeout: float = DEFAULT_REQUEST_TIMEOUT
    _publish_timeout: float = DEFAULT_PUBLISH_TIMEOUT
    _clock = staticmethod(time.monotonic)
    _pool: _HTTPSConnectionPool | None = None
    _metrics = None
    reuse_connections: bool = False
    _default_http = None
    _http = None

    def __init__(
        self,
        key_path: str,
        *,
        app_id: int,
        ticket_identity: str,
        descending_modes=(),
        logger=None,
        reuse_connections: bool | None = None,
        pool_size: int = DEFAULT_POOL_SIZE,
        idle_ttl: float = DEFAULT_IDLE_TTL,
        request_timeout: float = DEFAULT_REQUEST_TIMEOUT,
        publish_timeout: float = DEFAULT_PUBLISH_TIMEOUT,
        metrics=None,
        connection_factory=None,
        clock=time.monotonic,
    ):
        if type(app_id) is not int or not 0 < app_id <= 0xffffffff or not ticket_identity:
            raise ValueError("Explicit Steam application and ticket identity required")
        self.app_id, self.ticket_identity = app_id, ticket_identity
        self.descending_modes = frozenset(descending_modes)
        self.log = logger if logger is not None else log
        key = Path(key_path).read_text(encoding="ascii").strip()
        if not re.fullmatch(r"[0-9a-fA-F]{32}", key):
            raise ValueError("Invalid publisher credential file")
        self._key = key
        self._clock = clock
        self._metrics = metrics
        self._request_timeout = float(request_timeout)
        self._publish_timeout = float(publish_timeout)
        if reuse_connections is None:
            reuse_connections = _env_bool("ZE_STEAM_REUSE_CONNECTIONS", True)
        self.reuse_connections = bool(reuse_connections)
        # Do not inherit ambient proxies or forward credentials through redirects.
        self._default_http = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
        self._http = self._default_http
        self._pool = _HTTPSConnectionPool(
            STEAM_HOST,
            max_size=pool_size,
            idle_ttl=idle_ttl,
            connection_factory=connection_factory,
            clock=clock,
            metrics=metrics,
        )

    def close(self) -> None:
        if self._pool is not None:
            self._pool.close()

    @contextmanager
    def _transport_scope(self, operation: str, total_timeout: float, *, retry_stale: bool = False):
        parent = _active_scope.get()
        if parent is not None:
            prev_op, prev_retry = parent.operation, parent.retry_stale
            parent.operation = operation
            parent.retry_stale = retry_stale
            try:
                yield parent
            finally:
                parent.operation, parent.retry_stale = prev_op, prev_retry
            return

        scope = _TransportScope(self._clock() + float(total_timeout), operation, retry_stale=retry_stale)
        token = _active_scope.set(scope)
        reusable = False
        try:
            yield scope
            reusable = scope.conn is not None
        finally:
            _active_scope.reset(token)
            if scope.conn is not None and self._pool is not None:
                self._pool.release(scope.conn, reusable=reusable)
                scope.conn = None

    def _pooled_request(self, path: str, encoded: bytes, post: bool, scope: _TransportScope) -> dict:
        target = path if post else path + "?" + encoded.decode("ascii")
        headers = {
            "x-webapi-key": self._key,
            "Content-Type": "application/x-www-form-urlencoded",
            "Connection": "keep-alive",
        }
        method = "POST" if post else "GET"

        if scope.conn is None:
            scope.conn, scope.from_pool = self._pool.acquire(scope.deadline)

        attempt = 0
        while True:
            conn = scope.conn
            rem = scope.deadline - self._clock()
            if rem <= 0:
                self._pool.release(conn, reusable=False)
                scope.conn = None
                raise TimeoutError("Steam request deadline exceeded")
            conn.timeout = rem
            if getattr(conn, "sock", None) is not None:
                try:
                    conn.sock.settimeout(rem)
                except OSError:
                    pass
            try:
                conn.request(method, target, body=encoded if post else None, headers=headers)
                response = conn.getresponse()
                raw = response.read(MAX_RESPONSE_BYTES + 1)
                status = response.status
                will_close = bool(getattr(response, "will_close", False))
                oversized = len(raw) > MAX_RESPONSE_BYTES
                if oversized or status != 200:
                    # Drain/discard connection on any non-200 or oversized body.
                    self._pool.release(conn, reusable=False)
                    scope.conn = None
                    raise SteamUnavailable("Steam request unavailable")
                if will_close:
                    self._pool.release(conn, reusable=False)
                    scope.conn = None
                value = json.loads(raw)
                if not isinstance(value, dict):
                    if scope.conn is not None:
                        self._pool.release(scope.conn, reusable=False)
                        scope.conn = None
                    raise SteamUnavailable("Steam request unavailable")
                return value
            except SteamUnavailable:
                raise
            except (http.client.HTTPException, OSError, ValueError) as error:
                # Only an idempotent read (find_board createifnotfound=false) that borrowed
                # an idle pooled connection may retry once on a fresh connection within budget.
                can_retry_stale = (
                    attempt == 0
                    and scope.retry_stale
                    and scope.from_pool
                    and not isinstance(error, ValueError)
                )
                if can_retry_stale:
                    attempt += 1
                    if self._metrics is not None:
                        self._metrics.inc_pool("retry_stale")
                    scope.conn = self._pool.replace(conn, scope.deadline)
                    scope.from_pool = False
                    continue
                if scope.conn is not None:
                    self._pool.release(scope.conn, reusable=False)
                    scope.conn = None
                raise SteamUnavailable("Steam request unavailable") from None

    def _urllib_request(self, path: str, encoded: bytes, post: bool, timeout: float) -> dict:
        url = "https://" + STEAM_HOST + path
        request = urllib.request.Request(
            url if post else url + "?" + encoded.decode("ascii"),
            data=encoded if post else None,
            headers={"x-webapi-key": self._key, "Content-Type": "application/x-www-form-urlencoded"},
            method="POST" if post else "GET",
        )
        try:
            with self._http.open(request, timeout=timeout) as response:
                raw = response.read(MAX_RESPONSE_BYTES + 1)
                if len(raw) > MAX_RESPONSE_BYTES:
                    raise SteamUnavailable()
                value = json.loads(raw)
                if not isinstance(value, dict):
                    raise SteamUnavailable()
                return value
        except (OSError, ValueError, urllib.error.HTTPError):
            # urllib exceptions can contain the authentication-ticket URL.
            raise SteamUnavailable("Steam request unavailable") from None

    def _request(self, path: str, params: dict, post: bool = False) -> dict:
        encoded = urllib.parse.urlencode({"appid": self.app_id, **params}).encode("ascii")
        scope = _active_scope.get()
        operation = scope.operation if scope is not None else "request"
        started = self._clock()
        outcome = "ok"
        try:
            use_pool = self.reuse_connections and self._pool is not None and (self._http is self._default_http)
            if use_pool:
                if scope is not None:
                    return self._pooled_request(path, encoded, post, scope)
                with self._transport_scope(operation, self._request_timeout, retry_stale=False) as local_scope:
                    return self._pooled_request(path, encoded, post, local_scope)
            timeout = max(0.1, scope.deadline - self._clock()) if scope is not None else self._request_timeout
            return self._urllib_request(path, encoded, post, timeout)
        except SteamUnavailable:
            outcome = "unavailable"
            raise
        except TimeoutError:
            outcome = "timeout"
            raise SteamUnavailable("Steam request unavailable") from None
        finally:
            if self._metrics is not None:
                self._metrics.observe_provider(operation, outcome, max(0.0, self._clock() - started))

    def authenticate(self, ticket: str) -> str:
        with self._transport_scope("authenticate", self._request_timeout, retry_stale=False):
            response = self._request("/ISteamUserAuth/AuthenticateUserTicket/v1/", {
                "ticket": ticket, "identity": self.ticket_identity,
            }).get("response", {})
        result = response.get("params", {})
        steam_id = str(result.get("steamid", ""))
        if (result.get("result") != "OK" or not re.fullmatch(r"[0-9]{17,20}", steam_id) or
                not 0 < int(steam_id) <= 0xFFFFFFFFFFFFFFFF):
            # Steam's numeric reason only; never the ticket, account or response text.
            error = response.get("error")
            code = error.get("errorcode") if isinstance(error, dict) else None
            self.log.warning("leaderboard_ticket_rejected reason=not_ok errorcode=%s", code if type(code) is int else "none")
            raise InvalidTicket()
        if result.get("vacbanned") is True or result.get("publisherbanned") is True:
            self.log.warning("leaderboard_ticket_rejected reason=%s errorcode=none",
                        "vac_banned" if result.get("vacbanned") is True else "publisher_banned")
            raise InvalidTicket()
        return steam_id

    def find_board(self, name: str) -> dict:
        # The GET board list can be cached for an hour. This POST is a lookup
        # only: never create a missing board or supply metadata to change it.
        with self._transport_scope("find_board", self._request_timeout, retry_stale=True):
            result = self._request("/ISteamLeaderboards/FindOrCreateLeaderboard/v2/", {
                "name": name, "createifnotfound": "false",
            }, post=True).get("result", {})
        board = result.get("leaderboard")
        if result.get("result") != 1 or not isinstance(board, dict):
            raise SteamUnavailable("Configured leaderboard not found")
        return {"id": board.get("leaderBoardID"), "name": board.get("leaderboardName"),
                "entries": board.get("leaderBoardEntries"), "sortmethod": board.get("leaderBoardSortMethod"),
                "displaytype": board.get("leaderBoardDisplayType"), "onlytrustedwrites": board.get("onlytrustedwrites"),
                "onlyfriendsreads": board.get("onlyfriendsreads")}

    def find_or_create_board(self, name: str, mode: str) -> dict:
        expected_sort = "Descending" if mode in self.descending_modes else "Ascending"
        with self._transport_scope("find_or_create_board", self._request_timeout, retry_stale=False):
            result = self._request("/ISteamLeaderboards/FindOrCreateLeaderboard/v2/", {
                "name": name, "sortmethod": expected_sort, "displaytype": "Numeric",
                "createifnotfound": "true", "onlytrustedwrites": "true", "onlyfriendsreads": "false",
            }, post=True).get("result", {})
        board = result.get("leaderboard")
        if result.get("result") != 1 or not isinstance(board, dict):
            raise SteamUnavailable("Trusted leaderboard provisioning failed")
        info = {"id": board.get("leaderBoardID"), "name": board.get("leaderboardName"),
                "entries": board.get("leaderBoardEntries"), "sortmethod": board.get("leaderBoardSortMethod"),
                "displaytype": board.get("leaderBoardDisplayType"), "onlytrustedwrites": board.get("onlytrustedwrites"),
                "onlyfriendsreads": board.get("onlyfriendsreads")}
        if (not str(info.get("id", "")).isdigit() or int(info["id"]) <= 0 or info.get("name") != name or
                info.get("onlytrustedwrites") not in (True, 1) or info.get("sortmethod") != expected_sort or
                info.get("displaytype") != "Numeric"):
            raise SteamUnavailable("Provisioned leaderboard metadata mismatch")
        return info

    def verify_board(self, policy: dict) -> None:
        board = self.find_board(policy["targetBoard"])
        # Publisher v2 returns these as strings, unlike the native SDK enums.
        expected_sort = "Descending" if policy["mode"] in self.descending_modes else "Ascending"
        if (str(board.get("id")) != str(policy["boardId"]) or board.get("name") != policy["targetBoard"] or
                board.get("onlytrustedwrites") not in (True, 1) or
                board.get("sortmethod") != expected_sort or board.get("displaytype") != "Numeric"):
            raise SteamUnavailable("Configured leaderboard is not the expected Trusted board")

    def set_score(self, policy: dict, steam_id: str, score: int) -> None:
        # Share one checked-out HTTPS connection & total monotonic budget across
        # verify_board and SetLeaderboardScore so verification stays per-write
        # while avoiding a second TCP+TLS handshake.
        with self._transport_scope("set_score", self._publish_timeout, retry_stale=False) as scope:
            try:
                self.verify_board(policy)
            except SteamUnavailable:
                raise SteamWriteNotSent("Steam score request was not sent") from None
            if scope.deadline - self._clock() <= 0:
                raise SteamWriteNotSent("Steam score request deadline exceeded before dispatch")
            scope.operation = "set_score"
            scope.retry_stale = False
            result = self._request("/ISteamLeaderboards/SetLeaderboardScore/v1/", {
                "leaderboardid": policy["boardId"], "steamid": steam_id,
                "score": score, "scoremethod": "KeepBest",
            }, post=True)
            if result.get("result", {}).get("result") != 1:
                # An unexpected response is ambiguous; never silently replay it.
                raise SteamUnavailable("Steam write outcome unconfirmed")
