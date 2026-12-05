"""Unit tests for ze_leaderboards.catalog (isolation, strict JSON, immutability, dynamic boundaries)."""
from __future__ import annotations

import json
from pathlib import Path
import tempfile
import unittest

from ze_leaderboards.catalog import (
    CatalogIsolationPolicy,
    CatalogStore,
    ChannelDeploymentBinding,
    DynamicChannelSpec,
    InMemoryRateLimiter,
    build_public_catalogs,
    check_config_catalogs,
    is_single_entity_tag,
    load_json_strict,
    matches_etag,
)
from ze_leaderboards.common import Rejected


def make_shared_isolation() -> CatalogIsolationPolicy:
    # Mirrors POB where canary deny prefix intentionally covers test read prefix (C1).
    return CatalogIsolationPolicy.shared_backend(
        allowed_modes={"speedrun", "endless", "stages"},
        production_active_read_prefix="GAME_Trusted_v1_",
        test_active_read_prefix="GAME_TrustedCanary_test_v1_",
        test_submit_prefix="GAME_TestIn_v1_",
        production_forbidden_read_prefixes=("GAME_TrustedCanary",),
        production_forbidden_submit_boards={"GAME_CanaryInput_v1"},
    )


def make_shared_policies() -> dict[str, dict]:
    return {
        "S2_Endless": {
            "board": "S2_Endless",
            "targetBoard": "GAME_Trusted_v1_S2_Endless",
            "mode": "endless",
            "publish": True,
        },
        "S2_Speed": {
            "board": "S2_Speed",
            "targetBoard": "GAME_Trusted_v1_S2_Speed",
            "mode": "speedrun",
            "publish": False,
        },
        "GAME_TestIn_v1_S2_Endless": {
            "board": "GAME_TestIn_v1_S2_Endless",
            "targetBoard": "GAME_TrustedCanary_test_v1_S2_Endless",
            "mode": "endless",
            "publish": True,
        },
    }


def make_shared_config() -> dict:
    return {
        "enabled": True,
        "publicCatalog": {
            "ttlSeconds": 300,
            "production": {
                "acceptNewRuns": True,
                "collectEvidence": False,
                "noticeKey": "",
                "entries": [
                    {
                        "slot": "endless:current",
                        "mode": "endless",
                        "season": 2,
                        "logicalBoard": "S2_Endless",
                        "submitBoard": "S2_Endless",
                        "readBoard": "GAME_Trusted_v1_S2_Endless",
                        "descending": True,
                        "writable": True,
                        "readonlyArchive": False,
                    },
                    {
                        "slot": "archive:s1:endless",
                        "mode": "endless",
                        "season": 1,
                        "logicalBoard": "S1_Endless",
                        "submitBoard": "",
                        "readBoard": "S1_Endless",
                        "descending": True,
                        "writable": False,
                        "readonlyArchive": True,
                    },
                ],
            },
            "test": {
                "acceptNewRuns": True,
                "collectEvidence": True,
                "noticeKey": "",
                "entries": [
                    {
                        "slot": "endless:current",
                        "mode": "endless",
                        "season": 2,
                        "logicalBoard": "S2_Endless",
                        "submitBoard": "GAME_TestIn_v1_S2_Endless",
                        "readBoard": "GAME_TrustedCanary_test_v1_S2_Endless",
                        "descending": True,
                        "writable": True,
                        "readonlyArchive": False,
                    }
                ],
            },
        },
    }


class CatalogTests(unittest.TestCase):
    def test_shared_backend_allows_canary_deny_covering_test_read_prefix(self):
        isolation = make_shared_isolation()
        compiled = build_public_catalogs(make_shared_config(), make_shared_policies(), isolation)
        prod = compiled["production"]
        test = compiled["test"]
        self.assertEqual(prod.payload["channel"], "production")
        self.assertEqual(len(prod.payload["entries"]), 2)
        self.assertEqual(test.payload["channel"], "test")
        self.assertTrue(is_single_entity_tag(prod.etag))
        self.assertNotIn("meta", prod.payload)
        # Payload is deeply frozen against external mutation (I3).
        with self.assertRaises(TypeError):
            prod.payload["acceptNewRuns"] = False  # type: ignore[index]
        with self.assertRaises(TypeError):
            prod.payload["entries"][0]["writable"] = False  # type: ignore[index]

    def test_shared_backend_rejects_overlapping_active_prefixes_and_shadowed_prod(self):
        with self.assertRaises(ValueError):
            CatalogIsolationPolicy.shared_backend(
                allowed_modes={"endless"},
                production_active_read_prefix="GAME_Trusted_",
                test_active_read_prefix="GAME_Trusted_Test_",
                test_submit_prefix="GAME_TestIn_",
            )
        with self.assertRaises(ValueError):
            CatalogIsolationPolicy.shared_backend(
                allowed_modes={"endless"},
                production_active_read_prefix="GAME_Trusted_v1_",
                test_active_read_prefix="GAME_Canary_v1_",
                test_submit_prefix="GAME_TestIn_",
                production_forbidden_read_prefixes=("GAME_Trusted_",),
            )

    def test_shared_backend_enforces_non_empty_suffix_and_logical_board_uniqueness(self):
        isolation = make_shared_isolation()
        policies = make_shared_policies()
        policies["ExactPrefixOnly"] = {
            "board": "ExactPrefixOnly",
            "targetBoard": "GAME_Trusted_v1_",
            "mode": "endless",
            "publish": True,
        }
        cfg = make_shared_config()
        cfg["publicCatalog"]["production"]["entries"][0]["submitBoard"] = "ExactPrefixOnly"
        cfg["publicCatalog"]["production"]["entries"][0]["readBoard"] = "GAME_Trusted_v1_"
        with self.assertRaisesRegex(ValueError, "non-empty suffix"):
            build_public_catalogs(cfg, policies, isolation)

        # Ambiguous logicalBoard mapping to different readBoard or writability is rejected (I3).
        policies["S2_Endless_Alt"] = {
            "board": "S2_Endless_Alt",
            "targetBoard": "GAME_Trusted_v1_S2_Endless_Alt",
            "mode": "endless",
            "publish": True,
        }
        cfg2 = make_shared_config()
        cfg2["publicCatalog"]["production"]["entries"].append(
            {
                "slot": "endless:alias_conflict",
                "mode": "endless",
                "season": 2,
                "logicalBoard": "S2_Endless",
                "submitBoard": "S2_Endless_Alt",
                "readBoard": "GAME_Trusted_v1_S2_Endless_Alt",
                "descending": True,
                "writable": True,
                "readonlyArchive": False,
            }
        )
        with self.assertRaisesRegex(ValueError, "Ambiguous routing/writability"):
            build_public_catalogs(cfg2, policies, isolation)

    def test_shared_backend_rejects_canary_archive_in_prod_and_prod_archive_in_test(self):
        isolation = make_shared_isolation()
        policies = make_shared_policies()

        cfg_prod = make_shared_config()
        cfg_prod["publicCatalog"]["production"]["entries"][1]["readBoard"] = "GAME_TrustedCanary_S1_Endless"
        with self.assertRaises(ValueError):
            build_public_catalogs(cfg_prod, policies, isolation)

        cfg_test = make_shared_config()
        cfg_test["publicCatalog"]["test"]["entries"].append(
            {
                "slot": "archive:s1:bad",
                "mode": "endless",
                "season": 1,
                "logicalBoard": "S1_Endless",
                "submitBoard": "",
                "readBoard": "GAME_Trusted_v1_S1_Endless",
                "descending": True,
                "writable": False,
                "readonlyArchive": True,
            }
        )
        with self.assertRaises(ValueError):
            build_public_catalogs(cfg_test, policies, isolation)

    def test_dedicated_deployment_allows_same_board_names_only_with_distinct_targets(self):
        # Reject identical backend_namespace or identical origin across channels.
        with self.assertRaisesRegex(ValueError, "distinct backend_namespace"):
            CatalogIsolationPolicy.dedicated_deployment(
                deployment_id="stage-game",
                allowed_modes={"stages"},
                channel_bindings={
                    "production": ChannelDeploymentBinding("production", "https://prod.example.com/lb", "same-ns"),
                    "test": ChannelDeploymentBinding("test", "https://test.example.com/lb", "same-ns"),
                },
            )
        with self.assertRaisesRegex(ValueError, "distinct origin_base_path"):
            CatalogIsolationPolicy.dedicated_deployment(
                deployment_id="stage-game",
                allowed_modes={"stages"},
                channel_bindings={
                    "production": ChannelDeploymentBinding("production", "https://same.example.com/lb", "ns-prod"),
                    "test": ChannelDeploymentBinding("test", "https://same.example.com/lb", "ns-test"),
                },
            )

        # Valid isolated deployment allows identical board names across prod and test.
        iso = CatalogIsolationPolicy.dedicated_deployment(
            deployment_id="stage-game",
            allowed_modes={"stages"},
            channel_bindings={
                "production": ChannelDeploymentBinding("production", "https://prod.example.com/lb", "stage-prod-db"),
                "test": ChannelDeploymentBinding("test", "https://test.example.com/lb", "stage-test-db"),
            },
        )
        policies = {
            "SeasonOne": {"board": "SeasonOne", "targetBoard": "ranked.season1", "mode": "stages", "publish": True}
        }
        entry = {
            "slot": "stages:current",
            "mode": "stages",
            "season": 1,
            "logicalBoard": "SeasonOne",
            "submitBoard": "SeasonOne",
            "readBoard": "ranked.season1",
            "descending": True,
            "writable": True,
            "readonlyArchive": False,
            "meta": {"badge": "S1", "featured": True, "orderHint": 1},
        }
        cfg = {
            "enabled": True,
            "publicCatalog": {
                "ttlSeconds": 300,
                "production": {"entries": [entry]},
                "test": {"entries": [entry]},
            },
        }
        compiled = build_public_catalogs(cfg, policies, iso)
        self.assertEqual(compiled["production"].payload["entries"][0]["meta"]["badge"], "S1")
        self.assertEqual(compiled["test"].payload["entries"][0]["readBoard"], "ranked.season1")

        # Single-channel deployment rejects unconfigured channel in config and returns None from store.
        prod_only = CatalogIsolationPolicy.dedicated_deployment(
            deployment_id="stage-prod-only",
            allowed_modes={"stages"},
            channel_bindings={
                "production": ChannelDeploymentBinding("production", "https://prod.example.com/lb", "stage-prod-db"),
            },
        )
        with self.assertRaisesRegex(ValueError, "not permitted"):
            build_public_catalogs(cfg, policies, prod_only)
        prod_only_cfg = {"enabled": True, "publicCatalog": {"ttlSeconds": 300, "production": {"entries": [entry]}}}
        store = CatalogStore(prod_only_cfg, policies, prod_only)
        self.assertIsNotNone(store.get("production"))
        self.assertIsNone(store.get("test"))

    def test_strict_json_rejects_duplicate_keys_and_non_finite(self):
        with self.assertRaisesRegex(ValueError, "Duplicate JSON key"):
            load_json_strict('{"a":1,"a":2}')
        with self.assertRaisesRegex(ValueError, "Duplicate JSON key"):
            load_json_strict('{"a":1,"\\u0061":2}')
        with self.assertRaisesRegex(ValueError, "Non-finite"):
            load_json_strict('{"a":NaN}')
        with self.assertRaisesRegex(ValueError, "exceeds"):
            load_json_strict('{"a":"123456"}', max_bytes=4)

    def test_dynamic_provider_clamps_ttl_at_cycle_boundary_and_flips_cleanly(self):
        isolation = make_shared_isolation()
        now = [1000.0]
        boundary = 1020.0  # Only 20s remaining (< MIN_TTL_SECONDS=30)

        def provider(channel: str, ts: float):
            if channel != "production":
                return None
            if ts < boundary:
                board = "S2_Week1"
                target = "GAME_Trusted_v1_S2_Week1"
                until = boundary
            else:
                board = "S2_Week2"
                target = "GAME_Trusted_v1_S2_Week2"
                until = boundary + 600.0
            pols = {board: {"board": board, "targetBoard": target, "mode": "endless", "publish": True}}
            ch = {
                "acceptNewRuns": True,
                "entries": [
                    {
                        "slot": "weekly:current",
                        "mode": "endless",
                        "season": 2,
                        "logicalBoard": board,
                        "submitBoard": board,
                        "readBoard": target,
                        "descending": True,
                        "writable": True,
                        "readonlyArchive": False,
                    }
                ],
            }
            return DynamicChannelSpec(ch, pols, valid_until=until, ttl_seconds=300)

        store = CatalogStore({}, {}, isolation, dynamic_provider=provider, clock=lambda: now[0])
        # Sub-30s boundary must NOT round up write authorization: acceptNewRuns becomes False, max-age clamped <= 20.
        near = store.get("production")
        self.assertIsNotNone(near)
        self.assertFalse(near.payload["acceptNewRuns"])
        self.assertEqual(near.cache_control, "public, max-age=20")
        self.assertEqual(near.payload["entries"][0]["logicalBoard"], "S2_Week1")

        # After crossing boundary, snapshot & ETag flip atomically to Week2 with acceptNewRuns=True.
        now[0] = boundary + 1.0
        after = store.get("production")
        self.assertIsNotNone(after)
        self.assertTrue(after.payload["acceptNewRuns"])
        self.assertEqual(after.payload["entries"][0]["logicalBoard"], "S2_Week2")
        self.assertNotEqual(near.etag, after.etag)

    def test_etag_matching_rate_limiter_and_zero_write_check(self):
        self.assertTrue(is_single_entity_tag('"abc123"'))
        self.assertTrue(is_single_entity_tag('W/"abc123"'))
        self.assertFalse(is_single_entity_tag("*"))
        self.assertFalse(is_single_entity_tag('"a", "b"'))
        self.assertTrue(matches_etag('W/"abc123"', '"abc123"'))
        self.assertTrue(matches_etag("*", '"abc123"'))
        self.assertFalse(matches_etag('"other"', '"abc123"'))

        t = [0.0]
        limiter = InMemoryRateLimiter(limit=2, window_seconds=10.0, max_buckets=2, clock=lambda: t[0])
        limiter.check("ip1")
        limiter.check("ip1")
        with self.assertRaises(Rejected) as err:
            limiter.check("ip1")
        self.assertEqual(err.exception.status, 429)
        t[0] = 11.0
        limiter.check("ip1")

        with tempfile.TemporaryDirectory() as td:
            cfg_path = Path(td) / "policy.json"
            cfg_path.write_text(json.dumps(make_shared_config()), encoding="utf-8")
            checked = check_config_catalogs(cfg_path, lambda _c: make_shared_policies(), make_shared_isolation())
            self.assertEqual(set(checked.keys()), {"production", "test"})
            store = CatalogStore(make_shared_config(), make_shared_policies(), make_shared_isolation())
            exported = store.export_static(Path(td) / "out")
            self.assertEqual(exported["production"].read_bytes(), checked["production"].body)


if __name__ == "__main__":
    unittest.main()
