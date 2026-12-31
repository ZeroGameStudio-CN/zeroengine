"""Verify vendored Tools/Contracts integrity, Unity Editor-UI Morandi v4 token parity + WCAG AA,
and Analytics reserved-key parity without touching any UPM runtime package."""

from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
CONTRACTS_DIR = ROOT / "Tools" / "Contracts"
EDITOR_UI_DIR = ROOT / "com.zerogamestudio.zeroengine.editor-ui"
ZE_TOKENS_USS = EDITOR_UI_DIR / "Editor" / "Toolkit" / "Styles" / "ZeTokens.uss"
ZE_THEME_CS = EDITOR_UI_DIR / "Editor" / "Toolkit" / "ZeTheme.cs"
ANALYTICS_SCHEMA_CS = ROOT / "com.zerogamestudio.analytics" / "Runtime" / "AnalyticsEventSchema.cs"

TOKEN_ORDER = [
    "bg_base", "bg_chrome", "bg_surface", "bg_hover", "bg_active", "bg_inset", "bg_row_alt",
    "border_frame", "border_subtle", "border_strong",
    "text_primary", "text_secondary", "text_muted", "text_on_accent",
    "accent", "accent_hover", "accent_pressed", "accent_soft", "accent_text", "focus_ring",
    "info", "info_soft", "success", "success_soft", "warning", "warning_soft", "danger", "danger_soft",
    "cat_general", "cat_timing", "cat_motion", "cat_media", "cat_resource", "cat_combat",
    "track_bg", "thumb_bg", "thumb_border",
]


def _sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _srgb_channel(c8: int) -> float:
    v = c8 / 255.0
    return v / 12.92 if v <= 0.03928 else ((v + 0.055) / 1.055) ** 2.4


def _relative_luminance(rgb: tuple[int, int, int]) -> float:
    r, g, b = (_srgb_channel(x) for x in rgb)
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def _contrast_ratio(fg: tuple[int, int, int], bg: tuple[int, int, int]) -> float:
    l1 = _relative_luminance(fg)
    l2 = _relative_luminance(bg)
    hi, lo = (l1, l2) if l1 >= l2 else (l2, l1)
    return (hi + 0.05) / (lo + 0.05)


def _extract_uss_block(uss_text: str, selector: str) -> str:
    pattern = re.compile(re.escape(selector) + r"\s*\{([^}]*)\}", re.S)
    m = pattern.search(uss_text)
    if not m:
        raise AssertionError(f"USS selector block not found: {selector}")
    return m.group(1)


def _parse_uss_rgb_vars(block: str) -> dict[str, tuple[int, int, int]]:
    out: dict[str, tuple[int, int, int]] = {}
    for m in re.finditer(r"--ze-([a-z0-9-]+)\s*:\s*rgb\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\)\s*;", block):
        key = m.group(1).replace("-", "_")
        out[key] = (int(m.group(2)), int(m.group(3)), int(m.group(4)))
    return out


def _parse_uss_px_vars(block: str) -> dict[str, int]:
    out: dict[str, int] = {}
    for m in re.finditer(r"--ze-([a-z0-9-]+)\s*:\s*(\d+)px\s*;", block):
        out[m.group(1).replace("-", "_")] = int(m.group(2))
    return out


def _parse_cs_palette(cs_text: str, field_name: str) -> list[tuple[int, int, int]]:
    m = re.search(rf"{re.escape(field_name)}\s*=\s*new\((.*?)\);\s*$", cs_text, re.S | re.M)
    if not m:
        raise AssertionError(f"ZeTheme.cs palette initializer not found: {field_name}")
    return [(int(r), int(g), int(b)) for r, g, b in re.findall(r"C\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*\)", m.group(1))]


def _parse_cs_enum_members(cs_text: str, enum_name: str) -> list[str]:
    m = re.search(rf"public\s+enum\s+{re.escape(enum_name)}\s*\{{([^}}]*)\}}", cs_text, re.S)
    if not m:
        raise AssertionError(f"ZeTheme.cs enum not found: {enum_name}")
    return re.findall(r"([A-Za-z_][A-Za-z0-9_]*)\s*=", m.group(1))


class SharedContractsTests(unittest.TestCase):
    def test_contract_version_manifest_and_sha256_integrity(self):
        version_file = CONTRACTS_DIR / "CONTRACT_VERSION.json"
        self.assertTrue(version_file.is_file(), f"Missing {version_file}")
        manifest = json.loads(version_file.read_text(encoding="utf-8"))
        self.assertEqual(manifest.get("pack_version"), "1.0.0")
        self.assertEqual(
            set(manifest["domains"].keys()),
            {"crosslink", "dlc", "analytics_feedback", "config", "animation", "editor_ui"},
        )

        # Verify every per-file SHA-256 and deterministic pack SHA-256
        files_map: dict[str, str] = manifest["files"]
        self.assertGreaterEqual(len(files_map), 20)
        lines: list[str] = []
        for rel, expected_sha in sorted(files_map.items()):
            path = CONTRACTS_DIR / rel
            self.assertTrue(path.is_file(), f"Missing vendored contract file: {rel}")
            actual_sha = _sha256_file(path)
            self.assertEqual(actual_sha, expected_sha, f"SHA-256 mismatch on {rel}")
            lines.append(f"{rel}\t{actual_sha}")

        recomputed_pack = hashlib.sha256(("\n".join(lines) + "\n").encode("utf-8")).hexdigest()
        self.assertEqual(recomputed_pack, manifest["contract_pack_sha256"])

        # Ensure zero engine-specific files inside Tools/Contracts
        forbidden_suffixes = {".gd", ".cs", ".uid", ".meta"}
        bad_files = [
            str(p.relative_to(CONTRACTS_DIR))
            for p in CONTRACTS_DIR.rglob("*")
            if p.is_file() and p.suffix.lower() in forbidden_suffixes
        ]
        self.assertEqual(bad_files, [], f"Forbidden engine files in Tools/Contracts: {bad_files}")

        # Run vendored CLI verify directly against Tools/Contracts
        cli = CONTRACTS_DIR / "cli" / "zgs_contracts.py"
        result = subprocess.run(
            [sys.executable, str(cli), "verify", "--contracts-dir", str(CONTRACTS_DIR), "--json"],
            cwd=ROOT,
            capture_output=True,
            text=True,
            encoding="utf-8",
            stdin=subprocess.DEVNULL,
            timeout=60,
            creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        payload = json.loads(result.stdout)
        self.assertTrue(payload.get("ok"), payload)
        self.assertEqual(payload.get("contract_pack_sha256"), manifest["contract_pack_sha256"])

    def test_editor_ui_uss_and_cs_exact_parity_with_design_tokens_v4_and_wcag_aa(self):
        spec = json.loads(
            (CONTRACTS_DIR / "specs" / "editor-ui" / "design-tokens.v4.json").read_text(encoding="utf-8")
        )
        uss_text = ZE_TOKENS_USS.read_text(encoding="utf-8")
        cs_text = ZE_THEME_CS.read_text(encoding="utf-8")

        dark_uss = _parse_uss_rgb_vars(_extract_uss_block(uss_text, ".ze-root"))
        light_uss = _parse_uss_rgb_vars(_extract_uss_block(uss_text, ".ze-root.ze-light"))
        dark_cs = _parse_cs_palette(cs_text, "DarkPalette")
        light_cs = _parse_cs_palette(cs_text, "LightPalette")

        self.assertEqual(len(dark_cs), len(TOKEN_ORDER), "DarkPalette color tuple count drift")
        self.assertEqual(len(light_cs), len(TOKEN_ORDER), "LightPalette color tuple count drift")

        min_text = float(spec["wcag"]["min_text_contrast"])
        min_border = float(spec["wcag"]["min_border_contrast"])

        for skin, uss_map, cs_list in (("dark", dark_uss, dark_cs), ("light", light_uss, light_cs)):
            spec_palette = spec["palettes"][skin]
            self.assertEqual(set(spec_palette.keys()), set(TOKEN_ORDER), f"{skin} spec keys mismatch")

            cs_map = dict(zip(TOKEN_ORDER, cs_list))
            for token in TOKEN_ORDER:
                expected_rgb = tuple(spec_palette[token]["rgba"][:3])
                self.assertIn(token, uss_map, f"Missing --ze-{token.replace('_', '-')} in ZeTokens.uss ({skin})")
                self.assertEqual(uss_map[token], expected_rgb, f"ZeTokens.uss mismatch on {skin}.{token}")
                self.assertEqual(cs_map[token], expected_rgb, f"ZeTheme.cs mismatch on {skin}.{token}")

            # Independent WCAG AA contrast verification on every verified text & border pair
            for fg_key, bg_key in spec["wcag"]["verified_text_pairs"]:
                ratio = _contrast_ratio(uss_map[fg_key], uss_map[bg_key])
                self.assertGreaterEqual(
                    ratio,
                    min_text,
                    f"WCAG AA text contrast fail on {skin}: {fg_key} on {bg_key} = {ratio:.2f} < {min_text}",
                )
            for fg_key, bg_key in spec["wcag"]["verified_border_pairs"]:
                ratio = _contrast_ratio(uss_map[fg_key], uss_map[bg_key])
                self.assertGreaterEqual(
                    ratio,
                    min_border,
                    f"WCAG AA border contrast fail on {skin}: {fg_key} on {bg_key} = {ratio:.2f} < {min_border}",
                )

        # Verify spacing / radius / font / size / breakpoint / enum tokens
        px_vars = _parse_uss_px_vars(_extract_uss_block(uss_text, ".ze-root"))
        for k in ("xs", "sm", "md", "lg"):
            self.assertEqual(px_vars[f"space_{k}"], spec["spacing"][k])
        for k, v in spec["radius"].items():
            self.assertEqual(px_vars[f"radius_{k}"], v)
        for k, v in spec["font_sizes"].items():
            self.assertEqual(px_vars[f"font_{k}"], v)
        self.assertEqual(px_vars["row_height"], spec["sizes"]["row_height"])
        self.assertEqual(px_vars["btn_height"], spec["sizes"]["btn_height"])

        narrow_m = re.search(r"NarrowMaxWidth\s*=\s*(\d+)f;", cs_text)
        medium_m = re.search(r"MediumMaxWidth\s*=\s*(\d+)f;", cs_text)
        self.assertIsNotNone(narrow_m)
        self.assertIsNotNone(medium_m)
        self.assertEqual(int(narrow_m.group(1)), spec["breakpoints"]["narrow"])
        self.assertEqual(int(medium_m.group(1)), spec["breakpoints"]["medium"])

        self.assertEqual(_parse_cs_enum_members(cs_text, "ZeTone"), spec["enums"]["Tone"])
        self.assertEqual(_parse_cs_enum_members(cs_text, "ZeCategory"), spec["enums"]["Category"])
        self.assertEqual(_parse_cs_enum_members(cs_text, "ZeButtonVariant"), spec["enums"]["ButtonVariant"])
        self.assertEqual(_parse_cs_enum_members(cs_text, "ZeBreakpoint"), spec["enums"]["Breakpoint"])

    def test_analytics_reserved_keys_match_contract_spec(self):
        vectors = json.loads(
            (CONTRACTS_DIR / "fixtures" / "analytics_feedback" / "envelope_vectors.v1.json").read_text(
                encoding="utf-8"
            )
        )
        cs_text = ANALYTICS_SCHEMA_CS.read_text(encoding="utf-8")
        m = re.search(r"HashSet<string>\s+Reserved\s*=\s*new\([^)]*\)\s*\{([^}]*)\}", cs_text, re.S)
        self.assertIsNotNone(m, "Reserved key set not found in AnalyticsEventSchema.cs")
        unity_reserved = set(re.findall(r'"([^"]+)"', m.group(1)))
        self.assertEqual(unity_reserved, set(vectors["reserved_keys"]))

    def test_check_pob_impact_cli_classification(self):
        cli = CONTRACTS_DIR / "cli" / "zgs_contracts.py"
        with tempfile.TemporaryDirectory() as td:
            lock_path = Path(td) / "archive-lock.json"
            lock_path.write_text(
                json.dumps(
                    {
                        "schemaVersion": 1,
                        "packages": {
                            "com.zerogamestudio.zeroengine.game-modes": {
                                "name": "com.zerogamestudio.zeroengine.game-modes",
                                "version": "1.2.0",
                                "sourceCommit": "0673917a",
                            }
                        },
                    }
                ),
                encoding="utf-8",
            )
            for pkg, expected in (("game-modes", "POB_ACTIVE_REQUIRED"), ("animation", "UNITY_FROZEN_SKIP")):
                res = subprocess.run(
                    [sys.executable, str(cli), "check-pob-impact", "--package", pkg, "--pob-lock", str(lock_path), "--json"],
                    cwd=ROOT,
                    capture_output=True,
                    text=True,
                    encoding="utf-8",
                    stdin=subprocess.DEVNULL,
                    timeout=30,
                    creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
                )
                self.assertEqual(res.returncode, 0, res.stdout + res.stderr)
                out = json.loads(res.stdout)
                self.assertEqual(out["status"], expected)


if __name__ == "__main__":
    unittest.main()
