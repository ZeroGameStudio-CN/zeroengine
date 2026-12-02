"""Curated, read-only public leaderboard catalog builder, validator and static exporter.

Pure Python standard library; no game, Unity, Steam SDK or ASGI framework dependency.
Never serializes raw server policies (which hold testAccounts, room maps, seeds and
integrity thresholds). Public entries are strictly allowlisted from config['publicCatalog']
and cross-validated against live board policies using an explicit game isolation policy.
"""
from __future__ import annotations

from collections import deque
from dataclasses import dataclass, field
import hashlib
import json
from pathlib import Path
import threading
import time
from types import MappingProxyType
from typing import Any, Callable, Mapping

from .common import Rejected

SCHEMA_VERSION = 1
MAX_CATALOG_BYTES = 16 * 1024
MAX_ENTRIES = 128
MAX_META_KEYS = 16
MAX_META_KEY_BYTES = 32
MAX_META_VALUE_BYTES = 128
DEFAULT_TTL_SECONDS = 300
MIN_TTL_SECONDS = 30
MAX_TTL_SECONDS = 3600
EDGE_CACHE_MAX_AGE_SECONDS = 60

ALLOWED_CHANNELS = ("production", "test")
ISOLATION_SHARED_BACKEND = "shared_backend"
ISOLATION_DEDICATED_DEPLOYMENT = "dedicated_deployment"

ENTRY_REQUIRED_FIELDS = frozenset({
    "slot",
    "mode",
    "season",
    "logicalBoard",
    "submitBoard",
    "readBoard",
    "descending",
    "writable",
    "readonlyArchive",
})
ENTRY_OPTIONAL_FIELDS = frozenset({"meta"})
ENTRY_ALL_FIELDS = ENTRY_REQUIRED_FIELDS | ENTRY_OPTIONAL_FIELDS

CHANNEL_FIELDS = frozenset({"acceptNewRuns", "collectEvidence", "noticeKey", "entries", "meta"})
ROOT_FIELDS = frozenset({"ttlSeconds", "production", "test"})


def _ascii_printable(value: Any, name: str, max_len: int, *, allow_empty: bool = False) -> str:
    if not isinstance(value, str):
        raise ValueError(f"{name} must be a string")
    if not allow_empty and not value:
        raise ValueError(f"{name} must be non-empty")
    if len(value.encode("utf-8")) > max_len:
        raise ValueError(f"{name} exceeds {max_len} bytes")
    if any(ord(ch) < 32 or ord(ch) > 126 for ch in value):
        raise ValueError(f"{name} must be printable ASCII")
    return value


def _strict_bool(value: Any, name: str) -> bool:
    if type(value) is not bool:
        raise ValueError(f"{name} must be a boolean")
    return value


def _strict_int(value: Any, name: str, minimum: int, maximum: int) -> int:
    if type(value) is not int or not minimum <= value <= maximum:
        raise ValueError(f"{name} must be an integer in [{minimum}, {maximum}]")
    return value


def _validate_meta(raw: Any, name: str) -> dict[str, Any]:
    if not isinstance(raw, dict):
        raise ValueError(f"{name} must be an object")
    if len(raw) > MAX_META_KEYS:
        raise ValueError(f"{name} exceeds {MAX_META_KEYS} keys")
    cleaned: dict[str, Any] = {}
    for k, v in raw.items():
        key = _ascii_printable(k, f"{name} key", MAX_META_KEY_BYTES)
        if type(v) is bool:
            cleaned[key] = v
        elif type(v) is int:
            if not -2_147_483_648 <= v <= 2_147_483_647:
                raise ValueError(f"{name}.{key} integer out of 32-bit range")
            cleaned[key] = v
        elif isinstance(v, str):
            cleaned[key] = _ascii_printable(v, f"{name}.{key}", MAX_META_VALUE_BYTES, allow_empty=True)
        else:
            raise ValueError(f"{name}.{key} must be a printable ASCII string, 32-bit int, or boolean")
    return cleaned


def _reject_duplicate_pairs(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    obj: dict[str, Any] = {}
    for key, val in pairs:
        if key in obj:
            raise ValueError(f"Duplicate JSON key '{key}'")
        obj[key] = val
    return obj


def _reject_non_finite(token: str) -> Any:
    raise ValueError(f"Non-finite JSON constant '{token}' is not allowed")


def load_json_strict(raw: bytes | str, *, max_bytes: int | None = None) -> Any:
    """Parse JSON while rejecting duplicate object keys, invalid UTF-8 and NaN/Infinity."""
    if isinstance(raw, bytes):
        if max_bytes is not None and len(raw) > max_bytes:
            raise ValueError(f"JSON input exceeds {max_bytes} bytes")
        text = raw.decode("utf-8")
    elif isinstance(raw, str):
        if max_bytes is not None and len(raw.encode("utf-8")) > max_bytes:
            raise ValueError(f"JSON input exceeds {max_bytes} bytes")
        text = raw
    else:
        raise ValueError("JSON input must be bytes or str")
    return json.loads(text, object_pairs_hook=_reject_duplicate_pairs, parse_constant=_reject_non_finite)


def _freeze_value(value: Any) -> Any:
    if isinstance(value, dict):
        return MappingProxyType({k: _freeze_value(v) for k, v in value.items()})
    if isinstance(value, list):
        return tuple(_freeze_value(item) for item in value)
    return value


def _normalize_origin_base(value: str, name: str) -> str:
    cleaned = _ascii_printable(value, name, 256).rstrip("/")
    if not cleaned.startswith("https://") or len(cleaned) <= len("https://"):
        raise ValueError(f"{name} must be an https:// origin/base URL")
    if "?" in cleaned or "#" in cleaned or "@" in cleaned:
        raise ValueError(f"{name} must not include userinfo, query or fragment")
    return cleaned


@dataclass(frozen=True)
class ChannelDeploymentBinding:
    """Explicit trusted deployment binding for dedicated_deployment channel isolation."""

    channel: str
    origin_base_path: str
    backend_namespace: str

    def __post_init__(self) -> None:
        if self.channel not in ALLOWED_CHANNELS:
            raise ValueError(f"Unsupported channel '{self.channel}'")
        object.__setattr__(
            self,
            "origin_base_path",
            _normalize_origin_base(self.origin_base_path, f"binding[{self.channel}].origin_base_path"),
        )
        _ascii_printable(self.backend_namespace, f"binding[{self.channel}].backend_namespace", 128)


@dataclass(frozen=True)
class CatalogIsolationPolicy:
    """Explicit game-supplied channel isolation and mode allowlist policy."""

    mode: str
    allowed_modes: frozenset[str]
    require_publish_for_production_writable: bool = True
    # Shared backend namespace parameters (e.g., single Steam AppID with board prefixes).
    production_active_read_prefix: str = ""
    test_active_read_prefix: str = ""
    test_submit_prefix: str = ""
    production_forbidden_read_prefixes: tuple[str, ...] = ()
    production_forbidden_submit_prefixes: tuple[str, ...] = ()
    production_forbidden_submit_boards: frozenset[str] = frozenset()
    # Dedicated deployment parameters (distinct origin + physically isolated backend namespace).
    deployment_id: str = ""
    channel_bindings: Mapping[str, ChannelDeploymentBinding] = field(default_factory=lambda: MappingProxyType({}))
    # Optional custom limits (clamped to protocol safety ceilings).
    max_catalog_bytes: int = MAX_CATALOG_BYTES
    max_entries: int = MAX_ENTRIES
    edge_cache_max_age_seconds: int = EDGE_CACHE_MAX_AGE_SECONDS

    def __post_init__(self) -> None:
        if self.mode not in (ISOLATION_SHARED_BACKEND, ISOLATION_DEDICATED_DEPLOYMENT):
            raise ValueError(f"Unsupported isolation mode '{self.mode}'")
        if not self.allowed_modes:
            raise ValueError("allowed_modes must be non-empty")
        normalized_modes = frozenset(_ascii_printable(m, "allowed_modes item", 32) for m in self.allowed_modes)
        object.__setattr__(self, "allowed_modes", normalized_modes)
        _strict_bool(self.require_publish_for_production_writable, "require_publish_for_production_writable")
        _strict_int(self.max_catalog_bytes, "max_catalog_bytes", 512, MAX_CATALOG_BYTES)
        _strict_int(self.max_entries, "max_entries", 1, MAX_ENTRIES)
        _strict_int(self.edge_cache_max_age_seconds, "edge_cache_max_age_seconds", 0, MAX_TTL_SECONDS)

        for board in self.production_forbidden_submit_boards:
            _ascii_printable(board, "production_forbidden_submit_boards item", 95)

        if self.mode == ISOLATION_SHARED_BACKEND:
            prod_r = _ascii_printable(self.production_active_read_prefix, "production_active_read_prefix", 64)
            test_r = _ascii_printable(self.test_active_read_prefix, "test_active_read_prefix", 64)
            test_s = _ascii_printable(self.test_submit_prefix, "test_submit_prefix", 64)
            if prod_r.startswith(test_r) or test_r.startswith(prod_r):
                raise ValueError("production_active_read_prefix and test_active_read_prefix must be disjoint")

            forbid_r = tuple(
                dict.fromkeys(
                    [_ascii_printable(p, "production_forbidden_read_prefixes item", 64) for p in self.production_forbidden_read_prefixes]
                    + [test_r]
                )
            )
            for p in forbid_r:
                if prod_r.startswith(p):
                    raise ValueError(
                        f"production_active_read_prefix '{prod_r}' is shadowed by production_forbidden_read_prefix '{p}'"
                    )
            object.__setattr__(self, "production_forbidden_read_prefixes", forbid_r)

            forbid_s = tuple(
                dict.fromkeys(
                    [_ascii_printable(p, "production_forbidden_submit_prefixes item", 64) for p in self.production_forbidden_submit_prefixes]
                    + [test_s]
                )
            )
            object.__setattr__(self, "production_forbidden_submit_prefixes", forbid_s)
            object.__setattr__(self, "channel_bindings", MappingProxyType({}))
        else:
            _ascii_printable(self.deployment_id, "deployment_id", 64)
            if not self.channel_bindings:
                raise ValueError("dedicated_deployment requires at least one channel binding")
            frozen_bindings: dict[str, ChannelDeploymentBinding] = {}
            for ch, binding in self.channel_bindings.items():
                if ch not in ALLOWED_CHANNELS or not isinstance(binding, ChannelDeploymentBinding) or binding.channel != ch:
                    raise ValueError(f"Invalid channel binding for '{ch}'")
                frozen_bindings[ch] = binding
            if "production" in frozen_bindings and "test" in frozen_bindings:
                prod_b = frozen_bindings["production"]
                test_b = frozen_bindings["test"]
                if prod_b.backend_namespace == test_b.backend_namespace:
                    raise ValueError("dedicated_deployment requires distinct backend_namespace for production and test")
                if prod_b.origin_base_path == test_b.origin_base_path:
                    raise ValueError("dedicated_deployment requires distinct origin_base_path for production and test")
            object.__setattr__(self, "channel_bindings", MappingProxyType(frozen_bindings))

    @classmethod
    def shared_backend(
        cls,
        *,
        allowed_modes: frozenset[str] | set[str] | tuple[str, ...],
        production_active_read_prefix: str,
        test_active_read_prefix: str,
        test_submit_prefix: str,
        production_forbidden_read_prefixes: tuple[str, ...] = (),
        production_forbidden_submit_prefixes: tuple[str, ...] = (),
        production_forbidden_submit_boards: frozenset[str] | set[str] | tuple[str, ...] = frozenset(),
        require_publish_for_production_writable: bool = True,
        max_catalog_bytes: int = MAX_CATALOG_BYTES,
        max_entries: int = MAX_ENTRIES,
        edge_cache_max_age_seconds: int = EDGE_CACHE_MAX_AGE_SECONDS,
    ) -> CatalogIsolationPolicy:
        return cls(
            mode=ISOLATION_SHARED_BACKEND,
            allowed_modes=frozenset(allowed_modes),
            require_publish_for_production_writable=require_publish_for_production_writable,
            production_active_read_prefix=production_active_read_prefix,
            test_active_read_prefix=test_active_read_prefix,
            test_submit_prefix=test_submit_prefix,
            production_forbidden_read_prefixes=tuple(production_forbidden_read_prefixes),
            production_forbidden_submit_prefixes=tuple(production_forbidden_submit_prefixes),
            production_forbidden_submit_boards=frozenset(production_forbidden_submit_boards),
            max_catalog_bytes=max_catalog_bytes,
            max_entries=max_entries,
            edge_cache_max_age_seconds=edge_cache_max_age_seconds,
        )

    @classmethod
    def dedicated_deployment(
        cls,
        *,
        deployment_id: str,
        allowed_modes: frozenset[str] | set[str] | tuple[str, ...],
        channel_bindings: Mapping[str, ChannelDeploymentBinding],
        production_forbidden_submit_boards: frozenset[str] | set[str] | tuple[str, ...] = frozenset(),
        require_publish_for_production_writable: bool = True,
        max_catalog_bytes: int = MAX_CATALOG_BYTES,
        max_entries: int = MAX_ENTRIES,
        edge_cache_max_age_seconds: int = EDGE_CACHE_MAX_AGE_SECONDS,
    ) -> CatalogIsolationPolicy:
        return cls(
            mode=ISOLATION_DEDICATED_DEPLOYMENT,
            allowed_modes=frozenset(allowed_modes),
            require_publish_for_production_writable=require_publish_for_production_writable,
            deployment_id=deployment_id,
            channel_bindings=dict(channel_bindings),
            production_forbidden_submit_boards=frozenset(production_forbidden_submit_boards),
            max_catalog_bytes=max_catalog_bytes,
            max_entries=max_entries,
            edge_cache_max_age_seconds=edge_cache_max_age_seconds,
        )

    def allows_channel(self, channel: str) -> bool:
        if channel not in ALLOWED_CHANNELS:
            return False
        if self.mode == ISOLATION_DEDICATED_DEPLOYMENT:
            return channel in self.channel_bindings
        return True

    def validate_entry_channel_rules(
        self,
        *,
        channel: str,
        slot: str,
        submit_board: str,
        read_board: str,
        readonly_archive: bool,
    ) -> None:
        if not self.allows_channel(channel):
            raise ValueError(f"Channel '{channel}' is not bound in isolation policy")

        if self.mode == ISOLATION_DEDICATED_DEPLOYMENT:
            if not readonly_archive and channel == "production" and submit_board in self.production_forbidden_submit_boards:
                raise ValueError(f"Production slot '{slot}' cannot use forbidden submitBoard '{submit_board}'")
            return

        if readonly_archive:
            if channel == "production":
                if any(read_board.startswith(p) for p in self.production_forbidden_read_prefixes):
                    raise ValueError(f"Production archive slot '{slot}' cannot reference forbidden/canary board")
            else:
                if read_board.startswith(self.production_active_read_prefix):
                    raise ValueError(f"Test archive slot '{slot}' cannot reference production trusted board")
            return

        if channel == "production":
            if submit_board in self.production_forbidden_submit_boards or any(
                submit_board.startswith(p) for p in self.production_forbidden_submit_prefixes
            ):
                raise ValueError(f"Production slot '{slot}' cannot use test/forbidden submitBoard")
            if (
                not read_board.startswith(self.production_active_read_prefix)
                or len(read_board) <= len(self.production_active_read_prefix)
                or any(read_board.startswith(p) for p in self.production_forbidden_read_prefixes)
            ):
                raise ValueError(f"Production slot '{slot}' readBoard must use production trusted prefix with non-empty suffix")
        else:
            if not submit_board.startswith(self.test_submit_prefix) or len(submit_board) <= len(self.test_submit_prefix):
                raise ValueError(f"Test slot '{slot}' submitBoard must use test submit prefix with non-empty suffix")
            if not read_board.startswith(self.test_active_read_prefix) or len(read_board) <= len(self.test_active_read_prefix):
                raise ValueError(f"Test slot '{slot}' readBoard must use test read prefix with non-empty suffix")


def _validate_entry(
    channel: str,
    raw: Any,
    policies: Mapping[str, Mapping[str, Any]],
    isolation: CatalogIsolationPolicy,
    seen_slots: set[str],
) -> dict[str, Any]:
    if not isinstance(raw, dict):
        raise ValueError("Catalog entry must be an object")
    keys = set(raw)
    missing = ENTRY_REQUIRED_FIELDS - keys
    extra = keys - ENTRY_ALL_FIELDS
    if extra or missing:
        raise ValueError(f"Catalog entry fields mismatch (missing={sorted(missing)}, extra={sorted(extra)})")

    slot = _ascii_printable(raw["slot"], "slot", 64)
    if slot in seen_slots:
        raise ValueError(f"Duplicate catalog slot '{slot}' in channel '{channel}'")
    seen_slots.add(slot)

    mode = _ascii_printable(raw["mode"], "mode", 32)
    if mode not in isolation.allowed_modes:
        raise ValueError(f"Unsupported catalog mode '{mode}'")

    season = _strict_int(raw["season"], "season", 0, 10000)
    logical_board = _ascii_printable(raw["logicalBoard"], "logicalBoard", 95)
    descending = _strict_bool(raw["descending"], "descending")
    writable = _strict_bool(raw["writable"], "writable")
    readonly_archive = _strict_bool(raw["readonlyArchive"], "readonlyArchive")
    read_board = _ascii_printable(raw["readBoard"], "readBoard", 127)
    submit_board = _ascii_printable(raw["submitBoard"], "submitBoard", 95, allow_empty=readonly_archive or not writable)

    if readonly_archive:
        if writable:
            raise ValueError(f"Readonly archive slot '{slot}' cannot be writable")
        if submit_board:
            raise ValueError(f"Readonly archive slot '{slot}' must not declare submitBoard")
        isolation.validate_entry_channel_rules(
            channel=channel,
            slot=slot,
            submit_board=submit_board,
            read_board=read_board,
            readonly_archive=True,
        )
    else:
        if not submit_board:
            raise ValueError(f"Active slot '{slot}' requires submitBoard")
        isolation.validate_entry_channel_rules(
            channel=channel,
            slot=slot,
            submit_board=submit_board,
            read_board=read_board,
            readonly_archive=False,
        )
        policy = policies.get(submit_board)
        if policy is None:
            raise ValueError(f"Catalog slot '{slot}' references unconfigured policy '{submit_board}'")
        if policy.get("mode") != mode:
            raise ValueError(f"Catalog slot '{slot}' mode '{mode}' does not match policy mode '{policy.get('mode')}'")
        if policy.get("targetBoard") != read_board:
            raise ValueError(f"Catalog slot '{slot}' readBoard does not match policy targetBoard")
        if (
            channel == "production"
            and writable
            and isolation.require_publish_for_production_writable
            and policy.get("publish") is not True
        ):
            raise ValueError(f"Production writable slot '{slot}' requires publish=true policy")

    result: dict[str, Any] = {
        "slot": slot,
        "mode": mode,
        "season": season,
        "logicalBoard": logical_board,
        "submitBoard": submit_board,
        "readBoard": read_board,
        "descending": descending,
        "writable": writable,
        "readonlyArchive": readonly_archive,
    }
    if "meta" in raw:
        meta = _validate_meta(raw["meta"], f"entry[{slot}].meta")
        if meta:
            result["meta"] = meta
    return result


class CompiledCatalog:
    """Immutable pre-serialized JSON catalog snapshot and matching strong ETag."""

    __slots__ = ("channel", "_payload", "body", "etag", "revision", "cache_control", "valid_until")

    def __init__(
        self,
        channel: str,
        payload: dict[str, Any],
        *,
        max_age: int = EDGE_CACHE_MAX_AGE_SECONDS,
        max_catalog_bytes: int = MAX_CATALOG_BYTES,
        valid_until: float | None = None,
    ):
        body_for_rev = json.dumps(payload, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode("utf-8")
        revision = hashlib.sha256(body_for_rev).hexdigest()[:16]
        final_payload = dict(payload, revision=revision)
        body = json.dumps(final_payload, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode("utf-8")
        if len(body) > max_catalog_bytes:
            raise ValueError(f"Public catalog for '{channel}' exceeds {max_catalog_bytes} bytes ({len(body)})")
        etag = '"' + hashlib.sha256(body).hexdigest()[:16] + '"'
        self.channel = channel
        self._payload = _freeze_value(final_payload)
        self.body = body
        self.etag = etag
        self.revision = revision
        self.cache_control = f"public, max-age={max(0, int(max_age))}"
        self.valid_until = valid_until

    @property
    def payload(self) -> Mapping[str, Any]:
        return self._payload


def _compile_channel_catalog(
    channel: str,
    raw_ch: Any,
    policies: Mapping[str, Mapping[str, Any]],
    isolation: CatalogIsolationPolicy,
    *,
    ttl: int,
    service_enabled: bool,
    max_age: int | None = None,
    valid_until: float | None = None,
) -> CompiledCatalog:
    if raw_ch is None:
        raw_ch = {}
    if not isinstance(raw_ch, dict):
        raise ValueError(f"publicCatalog.{channel} must be an object")
    extra_ch = set(raw_ch) - CHANNEL_FIELDS
    if extra_ch:
        raise ValueError(f"Unsupported publicCatalog.{channel} keys: {sorted(extra_ch)}")

    accept_new = _strict_bool(raw_ch.get("acceptNewRuns", True), f"publicCatalog.{channel}.acceptNewRuns")
    collect_evidence = _strict_bool(raw_ch.get("collectEvidence", False), f"publicCatalog.{channel}.collectEvidence")
    notice_key = _ascii_printable(raw_ch.get("noticeKey", ""), f"publicCatalog.{channel}.noticeKey", 64, allow_empty=True)
    raw_entries = raw_ch.get("entries", [])
    if not isinstance(raw_entries, list) or len(raw_entries) > isolation.max_entries:
        raise ValueError(f"publicCatalog.{channel}.entries must be a list of at most {isolation.max_entries} entries")

    seen_slots: set[str] = set()
    submit_to_read: dict[str, str] = {}
    read_to_descending: dict[str, bool] = {}
    logical_to_spec: dict[str, tuple[str, str, bool, bool, bool]] = {}
    entries: list[dict[str, Any]] = []
    for raw_entry in raw_entries:
        entry = _validate_entry(channel, raw_entry, policies, isolation, seen_slots)
        if entry["submitBoard"]:
            prev_read = submit_to_read.get(entry["submitBoard"])
            if prev_read is not None and prev_read != entry["readBoard"]:
                raise ValueError(f"Conflicting readBoard for submitBoard '{entry['submitBoard']}'")
            submit_to_read[entry["submitBoard"]] = entry["readBoard"]
        prev_desc = read_to_descending.get(entry["readBoard"])
        if prev_desc is not None and prev_desc != entry["descending"]:
            raise ValueError(f"Conflicting sort direction for readBoard '{entry['readBoard']}'")
        read_to_descending[entry["readBoard"]] = entry["descending"]
        spec = (
            entry["submitBoard"],
            entry["readBoard"],
            entry["descending"],
            entry["writable"],
            entry["readonlyArchive"],
        )
        prev_spec = logical_to_spec.get(entry["logicalBoard"])
        if prev_spec is not None and prev_spec != spec:
            raise ValueError(f"Ambiguous routing/writability for logicalBoard '{entry['logicalBoard']}'")
        logical_to_spec[entry["logicalBoard"]] = spec
        entries.append(entry)

    payload: dict[str, Any] = {
        "schemaVersion": SCHEMA_VERSION,
        "channel": channel,
        "acceptNewRuns": bool(service_enabled) and accept_new,
        "collectEvidence": collect_evidence,
        "ttlSeconds": ttl,
        "noticeKey": notice_key,
        "entries": entries,
    }
    if "meta" in raw_ch:
        meta = _validate_meta(raw_ch["meta"], f"publicCatalog.{channel}.meta")
        if meta:
            payload["meta"] = meta

    edge_max_age = isolation.edge_cache_max_age_seconds if max_age is None else max_age
    return CompiledCatalog(
        channel,
        payload,
        max_age=edge_max_age,
        max_catalog_bytes=isolation.max_catalog_bytes,
        valid_until=valid_until,
    )


def build_public_catalogs(
    config: Mapping[str, Any] | None,
    policies: Mapping[str, Mapping[str, Any]] | None,
    isolation: CatalogIsolationPolicy,
    *,
    service_enabled: bool = True,
) -> dict[str, CompiledCatalog]:
    """Validate and compile curated public catalogs for every channel allowed by isolation."""
    if not isinstance(isolation, CatalogIsolationPolicy):
        raise TypeError("isolation must be a CatalogIsolationPolicy instance")
    raw_root = (config or {}).get("publicCatalog")
    live_policies = policies or {}
    if raw_root is None:
        raw_root = {}
    if not isinstance(raw_root, dict):
        raise ValueError("publicCatalog must be an object")
    extra_root = set(raw_root) - ROOT_FIELDS
    if extra_root:
        raise ValueError(f"Unsupported publicCatalog keys: {sorted(extra_root)}")

    ttl = _strict_int(raw_root.get("ttlSeconds", DEFAULT_TTL_SECONDS), "publicCatalog.ttlSeconds", MIN_TTL_SECONDS, MAX_TTL_SECONDS)

    compiled: dict[str, CompiledCatalog] = {}
    for channel in ALLOWED_CHANNELS:
        if not isolation.allows_channel(channel):
            if channel in raw_root and raw_root[channel] is not None:
                raise ValueError(f"publicCatalog.{channel} is not permitted by isolation policy")
            continue
        compiled[channel] = _compile_channel_catalog(
            channel,
            raw_root.get(channel),
            live_policies,
            isolation,
            ttl=ttl,
            service_enabled=service_enabled,
        )
    return compiled


def is_single_entity_tag(value: str | None) -> bool:
    """Validate a single RFC 9110 strong or weak entity-tag (never '*' or comma lists)."""
    if not isinstance(value, str) or not value or len(value) > 128:
        return False
    tag = value[2:] if value.startswith("W/") else value
    if len(tag) < 2 or not (tag.startswith('"') and tag.endswith('"')):
        return False
    inner = tag[1:-1]
    for ch in inner:
        code = ord(ch)
        if code < 32 or code > 126 or ch in ('"', "\\", ","):
            return False
    return True


def matches_etag(if_none_match: str | None, etag: str) -> bool:
    """RFC 9110 weak/exact ETag comparison for GET conditional requests."""
    if not if_none_match or len(if_none_match) > 256:
        return False
    target = etag.strip()
    if target.startswith("W/"):
        target = target[2:].strip()
    for candidate in if_none_match.split(","):
        token = candidate.strip()
        if token == "*":
            return True
        if token.startswith("W/"):
            token = token[2:].strip()
        if token == target:
            return True
    return False


class InMemoryRateLimiter:
    """Bounded per-IP sliding window limiter so public catalog GETs never contend on SQLite."""

    def __init__(self, limit: int = 120, window_seconds: float = 60.0, max_buckets: int = 4096, clock=None):
        self._limit = limit
        self._window = window_seconds
        self._max_buckets = max_buckets
        self._clock = time.monotonic if clock is None else clock
        self._lock = threading.Lock()
        self._buckets: dict[str, deque[float]] = {}

    def check(self, key: str) -> None:
        now = self._clock()
        cutoff = now - self._window
        with self._lock:
            bucket = self._buckets.get(key)
            if bucket is None:
                if len(self._buckets) >= self._max_buckets:
                    self._evict_locked(cutoff)
                bucket = deque()
                self._buckets[key] = bucket
            while bucket and bucket[0] <= cutoff:
                bucket.popleft()
            if len(bucket) >= self._limit:
                raise Rejected("rate_limited", 429)
            bucket.append(now)

    def _evict_locked(self, cutoff: float) -> None:
        stale = [k for k, q in self._buckets.items() if not q or q[-1] <= cutoff]
        for k in stale:
            del self._buckets[k]
        if len(self._buckets) >= self._max_buckets:
            oldest = next(iter(self._buckets))
            del self._buckets[oldest]


@dataclass(frozen=True)
class DynamicChannelSpec:
    """Optional side-effect-free dynamic catalog projection returned by a game provider."""

    channel_config: Mapping[str, Any]
    policies: Mapping[str, Mapping[str, Any]]
    valid_until: float | None = None
    ttl_seconds: int = DEFAULT_TTL_SECONDS


DynamicCatalogProvider = Callable[[str, float], DynamicChannelSpec | None]


class CatalogStore:
    """Thread-safe container serving precompiled or cycle-bounded dynamic catalogs per channel."""

    def __init__(
        self,
        config: Mapping[str, Any] | None,
        policies: Mapping[str, Mapping[str, Any]] | None,
        isolation: CatalogIsolationPolicy,
        *,
        service_enabled: bool = True,
        dynamic_provider: DynamicCatalogProvider | None = None,
        clock: Callable[[], float] = time.time,
    ):
        self._isolation = isolation
        self._service_enabled = bool(service_enabled)
        self._dynamic_provider = dynamic_provider
        self._clock = clock
        self._lock = threading.Lock()
        self._catalogs = build_public_catalogs(config, policies, isolation, service_enabled=self._service_enabled)
        self._dynamic_cache: dict[str, CompiledCatalog] = {}

    def get(self, channel: str) -> CompiledCatalog | None:
        if not self._isolation.allows_channel(channel):
            return None
        if self._dynamic_provider is None:
            return self._catalogs.get(channel)

        now = self._clock()
        with self._lock:
            cached = self._dynamic_cache.get(channel)
            if cached is not None and (cached.valid_until is None or now < cached.valid_until):
                return cached
            spec = self._dynamic_provider(channel, now)
            if spec is None:
                return self._catalogs.get(channel)
            ttl = _strict_int(spec.ttl_seconds, "dynamic.ttl_seconds", MIN_TTL_SECONDS, MAX_TTL_SECONDS)
            edge_max_age = self._isolation.edge_cache_max_age_seconds
            ch_cfg = dict(spec.channel_config)
            if spec.valid_until is not None:
                remaining = int(spec.valid_until - now)
                if remaining < MIN_TTL_SECONDS:
                    # Never round sub-30s boundary validity up into a 30s write authorization.
                    ch_cfg["acceptNewRuns"] = False
                    ttl = MIN_TTL_SECONDS
                    edge_max_age = max(0, min(edge_max_age, remaining))
                else:
                    ttl = min(ttl, remaining)
                    edge_max_age = min(edge_max_age, remaining)
            compiled = _compile_channel_catalog(
                channel,
                ch_cfg,
                spec.policies,
                self._isolation,
                ttl=ttl,
                service_enabled=self._service_enabled,
                max_age=edge_max_age,
                valid_until=spec.valid_until,
            )
            self._dynamic_cache[channel] = compiled
            return compiled

    def export_static(self, output_dir: Path) -> dict[str, Path]:
        output_dir.mkdir(parents=True, exist_ok=True)
        written: dict[str, Path] = {}
        for channel, item in self._catalogs.items():
            target = output_dir / f"{channel}.json"
            temp = output_dir / f".{channel}.json.tmp"
            temp.write_bytes(item.body)
            temp.replace(target)
            written[channel] = target
        return written


def check_config_catalogs(
    config_path: Path,
    validate_policies_fn: Callable[[dict[str, Any]], Mapping[str, Mapping[str, Any]]],
    isolation: CatalogIsolationPolicy,
) -> dict[str, CompiledCatalog]:
    """Zero-write strict validation of a config file + publicCatalog for CI and reload preflight."""
    raw_bytes = config_path.read_bytes()
    config = load_json_strict(raw_bytes)
    if not isinstance(config, dict):
        raise ValueError("Server config root must be a JSON object")
    policies = validate_policies_fn(config)
    return build_public_catalogs(
        config,
        policies,
        isolation,
        service_enabled=config.get("enabled") is True,
    )
