#!/usr/bin/env python3
"""Engine-neutral ZeroEngine Shared Contracts CLI (Python stdlib only).

Subcommands:
  - verify:             Verify CONTRACT_VERSION.json SHA-256, 6-domain layout,
                        engine-neutral hygiene, WCAG AA tokens, and all golden fixtures.
  - validate-animlib:   Strict standalone `.animlib` v1 validator matching Unity 2.2.2
                        & Godot `ZeroAnimValidator`.
  - sync-unity:         Copy read-only `contracts/` pack into `<unity-root>/Tools/Contracts/`
                        with SHA-256 parity verification (NEVER touches UPM packages).
  - check-pob-impact:   Inspect POB `archive-lock.json` read-only and classify a package as
                        `POB_ACTIVE_REQUIRED` or `UNITY_FROZEN_SKIP`.
  - migrate-lock-v2:    Convert legacy TOML schema=1, JSON schema=2, or lock v1 files into
                        validated `zgs.godot.lock.v2` output (`--dry-run` safe).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import re
import shutil
import sys
import tomllib
from pathlib import Path
from typing import Any

SCRIPT_DIR = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import zgs_config_compile as cfg_compile

EXPECTED_DOMAINS = (
    "analytics_feedback",
    "animation",
    "config",
    "crosslink",
    "dlc",
    "editor_ui",
)
FORBIDDEN_DOMAINS = frozenset({"persistence", "render", "console"})
FORBIDDEN_CONTRACT_SUFFIXES = frozenset({".gd", ".cs", ".uid", ".meta"})
MAX_FIXTURES_TOTAL_BYTES = 1 * 1024 * 1024  # 1 MB ceiling
DEFAULT_POB_LOCK = Path(r"D:\unity\projects\POB\Packages\ZEArchives\archive-lock.json")
DEFAULT_GODOT_BASELINE = "4.8.stable.official.6b1d9928d"
DEFAULT_GUT_BASELINE = "9.7.1"

SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
SEMVER_RE = re.compile(r"^[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$")
GODOT_V2_RE = re.compile(r"^4\.8\.[0-9A-Za-z._-]+$")
ADDON_NAME_RE = re.compile(r"^zero_[a-z0-9_]+$")
COMMIT_V2_RE = re.compile(r"^[0-9a-f]{40}(?:-dirty)?$")
SAFE_ID_RE = re.compile(r"^[A-Za-z0-9._-]{1,64}$")
PLUGIN_VERSION_RE = re.compile(r'(?m)^version\s*=\s*"([^"]+)"\s*$')

KNOWN_EDITOR_ONLY_ADDONS = frozenset({
    "zero_animation_editor",
    "zero_config_editor",
    "zero_editor_ui",
    "zero_hd2d_editor",
    "zero_narrative_editor",
    "zero_scene_pack",
})

KNOWN_ADDON_DEPENDENCIES: dict[str, tuple[str, ...]] = {
    "zero_agent": (),
    "zero_ai_utility": (),
    "zero_analytics": (),
    "zero_animation": (),
    "zero_animation_editor": ("zero_animation", "zero_editor_ui"),
    "zero_audio": (),
    "zero_audio_godot": ("zero_audio",),
    "zero_buffs": (),
    "zero_cinematic": (),
    "zero_config": (),
    "zero_config_editor": ("zero_config", "zero_editor_ui"),
    "zero_console": (),
    "zero_crosslink": ("zero_settings",),
    "zero_dlc": (),
    "zero_editor_ui": (),
    "zero_feedback": ("zero_analytics",),
    "zero_fsm": (),
    "zero_gameplay": (),
    "zero_hd2d": (),
    "zero_hd2d_editor": ("zero_hd2d", "zero_editor_ui"),
    "zero_input": (),
    "zero_items": (),
    "zero_localization": (),
    "zero_narrative": (),
    "zero_narrative_editor": ("zero_narrative", "zero_editor_ui"),
    "zero_online": (),
    "zero_online_enet": ("zero_online",),
    "zero_persistence": (),
    "zero_projectiles": ("zero_gameplay",),
    "zero_render": (),
    "zero_render_fx": (),
    "zero_scene_pack": (),
    "zero_settings": (),
    "zero_settings_ui": ("zero_settings", "zero_ui"),
    "zero_stats": (),
    "zero_tce": (),
    "zero_turn_combat": (),
    "zero_ui": (),
    "zero_world": (),
}

UNITY_PACKAGE_ALIASES: dict[str, str] = {
    "analytics": "com.zerogamestudio.analytics",
    "zero_analytics": "com.zerogamestudio.analytics",
    "crosslink": "com.zerogamestudio.zeroengine.game-modes",
    "zero_crosslink": "com.zerogamestudio.zeroengine.game-modes",
    "dlc": "com.zerogamestudio.zeroengine.game-modes",
    "zero_dlc": "com.zerogamestudio.zeroengine.game-modes",
    "game-modes": "com.zerogamestudio.zeroengine.game-modes",
    "game_modes": "com.zerogamestudio.zeroengine.game-modes",
    "config": "com.zerogamestudio.zeroengine.config-pipeline",
    "zero_config": "com.zerogamestudio.zeroengine.config-pipeline",
    "config-pipeline": "com.zerogamestudio.zeroengine.config-pipeline",
    "config_pipeline": "com.zerogamestudio.zeroengine.config-pipeline",
    "editor-ui": "com.zerogamestudio.zeroengine.editor-ui",
    "editor_ui": "com.zerogamestudio.zeroengine.editor-ui",
    "zero_editor_ui": "com.zerogamestudio.zeroengine.editor-ui",
    "zeroengine": "com.zerogamestudio.zeroengine",
}

ANIM_DIRECTIONS = {
    "south": 0,
    "southeast": 1,
    "east": 2,
    "northeast": 3,
    "north": 4,
    "northwest": 5,
    "west": 6,
    "southwest": 7,
}
ANIM_FOUR_REQUIRED = {0, 2, 4, 6}
ANIM_EIGHT_REQUIRED = set(range(8))
ANIM_LOOP_MODES = {"loop": 0, "once": 1, "holdlast": 2, "hold_last": 2}
ANIM_DIR_MODES = {"single": 0, "four": 1, "eight": 2}
ANIM_PHASE_CARRY = {"resettozero": 0, "reset_to_zero": 0, "carrynormalizedphase": 1, "carry_normalized_phase": 1}
ANIM_SEC_MAP_KINDS = {"diffuse": 0, "normal": 1, "emission": 2, "mask": 3, "palette": 4}
ANIM_BOX_KINDS = {"hitbox": 0, "hurtbox": 1, "pushbox": 2, "custom": 3}
ANIM_END_TIME_TOLERANCE = 1e-6
ANIM_MAX_GPU_LUT_FRAMES = 256


def default_contracts_dir() -> Path:
    return Path(__file__).resolve().parent.parent


def sha256_file(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def is_safe_crosslink_id(value: Any) -> bool:
    if not isinstance(value, str) or not value or value == "." or ".." in value:
        return False
    return SAFE_ID_RE.fullmatch(value) is not None


def _is_printable_ascii(value: Any, max_len: int) -> bool:
    if not isinstance(value, str) or not value or len(value) > max_len:
        return False
    return all(0x21 <= ord(ch) <= 0x7E for ch in value)


def _srgb_linear(channel: int) -> float:
    c = channel / 255.0
    return c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4


def _contrast_ratio(rgba_a: list[int], rgba_b: list[int]) -> float:
    lum_a = 0.2126 * _srgb_linear(rgba_a[0]) + 0.7152 * _srgb_linear(rgba_a[1]) + 0.0722 * _srgb_linear(rgba_a[2])
    lum_b = 0.2126 * _srgb_linear(rgba_b[0]) + 0.7152 * _srgb_linear(rgba_b[1]) + 0.0722 * _srgb_linear(rgba_b[2])
    hi, lo = max(lum_a, lum_b), min(lum_a, lum_b)
    return (hi + 0.05) / (lo + 0.05)


def compute_contract_pack_table(contracts_dir: Path) -> tuple[dict[str, str], str]:
    """Compute sorted relative path -> sha256 table for specs/ and fixtures/ plus pack SHA-256."""
    table: dict[str, str] = {}
    for sub in ("specs", "fixtures"):
        base = contracts_dir / sub
        if not base.is_dir():
            continue
        for path in sorted(base.rglob("*")):
            if path.is_file():
                rel = path.relative_to(contracts_dir).as_posix()
                table[rel] = sha256_file(path)
    ordered = {k: table[k] for k in sorted(table)}
    payload = "".join(f"{k}\t{v}\n" for k, v in ordered.items()).encode("utf-8")
    return ordered, hashlib.sha256(payload).hexdigest()


# ---------------------------------------------------------------------------
# Standalone Strict .animlib v1 Validator (1:1 Unity 2.2.2 & Godot parity)
# ---------------------------------------------------------------------------


def _parse_enum(raw: Any, table: dict[str, int], valid_ints: range) -> int:
    if isinstance(raw, int) and not isinstance(raw, bool):
        return raw if raw in valid_ints else -1
    if isinstance(raw, str):
        key = raw.strip().lower().replace("_", "").replace("-", "")
        if key in table:
            return table[key]
        raw_low = raw.strip().lower()
        return table.get(raw_low, -1)
    return -1


def validate_animlib_document(
    doc: Any,
    *,
    require_production_ready: bool = False,
    require_offensive_contact_marker: bool = False,
    require_gpu_lut_compatible: bool = False,
    required_clip_ids: list[str] | None = None,
) -> dict[str, Any]:
    issues: list[dict[str, str]] = []

    def add(severity: str, code: str, path: str, message: str) -> None:
        issues.append({"severity": severity, "code": code, "path": path, "message": message})

    if not isinstance(doc, dict):
        add("ERROR", "INVALID_ROOT", "$", "Root must be a JSON object.")
        return {"is_valid": False, "issues": issues}

    schema_ver = doc.get("schemaVersion", 0)
    if not isinstance(schema_ver, int) or isinstance(schema_ver, bool) or schema_ver != 1:
        add("ERROR", "UNSUPPORTED_SCHEMA_VERSION", "$.schemaVersion", f"Unsupported schemaVersion {schema_ver!r} (expected 1).")

    lib_id = doc.get("libraryId", "")
    if not isinstance(lib_id, str) or not lib_id.strip():
        add("ERROR", "MISSING_LIBRARY_ID", "$.libraryId", "libraryId is required.")

    atlases_raw: list[tuple[str, dict[str, Any]]] = []
    if doc.get("atlas") is None:
        add("ERROR", "MISSING_ATLAS", "$.atlas", "At least one atlas definition is required.")
    elif not isinstance(doc.get("atlas"), dict):
        add("ERROR", "INVALID_ATLAS", "$.atlas", "$.atlas must be a JSON object.")
    else:
        atlases_raw.append(("$.atlas", doc["atlas"]))

    extras = doc.get("additionalAtlases")
    if extras is not None:
        if not isinstance(extras, list):
            add("ERROR", "INVALID_ADDITIONAL_ATLASES", "$.additionalAtlases", "additionalAtlases must be an array.")
        else:
            for idx, item in enumerate(extras):
                if not isinstance(item, dict):
                    add("ERROR", "INVALID_ATLAS", f"$.additionalAtlases[{idx}]", "Atlas entry must be an object.")
                else:
                    atlases_raw.append((f"$.additionalAtlases[{idx}]", item))

    atlas_dims: list[tuple[int, int, int, int]] = []  # (cols, rows, tex_w, tex_h)
    for ap, atlas in atlases_raw:
        ppu = atlas.get("pixelsPerUnit", 0.0)
        cw = atlas.get("canvasWidth", 0)
        ch = atlas.get("canvasHeight", 0)
        cols = atlas.get("columns", 0)
        rows = atlas.get("rows", 0)
        foot = atlas.get("footRow", 0)
        if isinstance(ppu, bool) or not isinstance(ppu, (int, float)) or not math.isfinite(float(ppu)) or float(ppu) <= 0.0:
            add("ERROR", "INVALID_ATLAS_PPU", f"{ap}.pixelsPerUnit", "pixelsPerUnit must be finite and > 0.")
        if isinstance(cw, bool) or isinstance(ch, bool) or not isinstance(cw, int) or not isinstance(ch, int) or cw <= 0 or ch <= 0:
            add("ERROR", "INVALID_ATLAS_CANVAS", ap, "canvasWidth/canvasHeight must be > 0.")
            cw, ch = 0, 0
        if isinstance(cols, bool) or isinstance(rows, bool) or not isinstance(cols, int) or not isinstance(rows, int) or cols <= 0 or rows <= 0:
            add("ERROR", "INVALID_ATLAS_GRID", ap, "columns/rows must be > 0.")
            cols, rows = 0, 0
        if isinstance(foot, bool) or not isinstance(foot, int) or foot < 0 or (ch > 0 and foot >= ch):
            add("ERROR", "INVALID_FOOT_ROW", f"{ap}.footRow", f"footRow {foot!r} out of [0, {ch}).")

        exp_w = cw * cols
        exp_h = ch * rows
        atlas_dims.append((cols, rows, exp_w, exp_h))

        sec_maps = atlas.get("secondaryMaps")
        if sec_maps is not None:
            if not isinstance(sec_maps, list):
                add("ERROR", "INVALID_SECONDARY_MAPS", f"{ap}.secondaryMaps", "secondaryMaps must be an array.")
            else:
                for s_i, sm in enumerate(sec_maps):
                    sp = f"{ap}.secondaryMaps[{s_i}]"
                    if not isinstance(sm, dict):
                        add("ERROR", "INVALID_SECONDARY_MAP", sp, "Secondary map must be an object.")
                        continue
                    kind = _parse_enum(sm.get("kind", "Diffuse"), ANIM_SEC_MAP_KINDS, range(5))
                    if kind < 0:
                        add("ERROR", "INVALID_SECONDARY_MAP_KIND", f"{sp}.kind", f"Invalid secondary map kind: {sm.get('kind')!r}.")
                    spath = sm.get("assetPath", "")
                    if not isinstance(spath, str) or not spath.strip():
                        add("ERROR", "SECONDARY_MAP_EMPTY_PATH", sp, "Secondary map assetPath is empty.")
                    ew = sm.get("expectedWidth", 0)
                    eh = sm.get("expectedHeight", 0)
                    if not isinstance(ew, int) or isinstance(ew, bool):
                        ew = 0
                    if not isinstance(eh, int) or isinstance(eh, bool):
                        eh = 0
                    if kind != 4 and exp_w > 0 and exp_h > 0:
                        if (ew > 0 and ew != exp_w) or (eh > 0 and eh != exp_h):
                            add(
                                "ERROR",
                                "SECONDARY_MAP_SIZE_MISMATCH",
                                sp,
                                f"Secondary map size {ew}x{eh} disagrees with atlas {exp_w}x{exp_h}.",
                            )

    raw_clips = doc.get("clips")
    if not isinstance(raw_clips, list) or not raw_clips:
        add("ERROR", "MISSING_CLIPS", "$.clips", "At least one clip is required.")
        return {"is_valid": False, "issues": issues}

    clip_index: dict[str, int] = {}
    parsed_clips: list[dict[str, Any]] = []

    for c_idx, clip in enumerate(raw_clips):
        cp = f"$.clips[{c_idx}]"
        if not isinstance(clip, dict):
            add("ERROR", "INVALID_CLIP", cp, "Clip must be an object.")
            parsed_clips.append({})
            continue
        cid = clip.get("clipId", "")
        if not isinstance(cid, str) or not cid:
            add("ERROR", "MISSING_CLIP_ID", f"{cp}.clipId", "clipId is required.")
        elif cid in clip_index:
            add("ERROR", "DUPLICATE_CLIP_ID", f"{cp}.clipId", f"Duplicate clipId {cid!r}.")
        else:
            clip_index[cid] = c_idx

        loop_mode = _parse_enum(clip.get("loopMode", "Loop"), ANIM_LOOP_MODES, range(3))
        if loop_mode < 0:
            add("ERROR", "INVALID_LOOP_MODE", f"{cp}.loopMode", f"Invalid loopMode {clip.get('loopMode')!r}.")
        dir_mode = _parse_enum(clip.get("directionMode", "Single"), ANIM_DIR_MODES, range(3))
        if dir_mode < 0:
            add("ERROR", "INVALID_DIRECTION_MODE", f"{cp}.directionMode", f"Invalid directionMode {clip.get('directionMode')!r}.")
        phase_carry = _parse_enum(clip.get("phaseCarry", "ResetToZero"), ANIM_PHASE_CARRY, range(2))
        if phase_carry < 0:
            add("ERROR", "INVALID_PHASE_CARRY", f"{cp}.phaseCarry", f"Invalid phaseCarry {clip.get('phaseCarry')!r}.")

        if require_production_ready and bool(clip.get("isPlaceholder", False)):
            add("ERROR", "PLACEHOLDER_IN_PRODUCTION", f"{cp}.isPlaceholder", f"Placeholder clip {cid!r} blocked in production.")

        clip_stride = clip.get("metersPerCycle", 0.0)
        if isinstance(clip_stride, bool) or not isinstance(clip_stride, (int, float)) or not math.isfinite(float(clip_stride)) or float(clip_stride) < 0.0:
            add("ERROR", "INVALID_CLIP_STRIDE", f"{cp}.metersPerCycle", "metersPerCycle must be finite and >= 0.")

        tracks = clip.get("tracks")
        min_ms = None
        if not isinstance(tracks, list) or not tracks:
            add("ERROR", "MISSING_TRACKS", f"{cp}.tracks", f"Clip {cid!r} has no tracks.")
        else:
            if dir_mode == 0 and len(tracks) != 1:
                add("ERROR", "SINGLE_TRACK_COUNT", f"{cp}.tracks", f"Single-direction clip must have exactly 1 track (got {len(tracks)}).")
            seen_dirs: set[int] = set()
            for t_off, tr in enumerate(tracks):
                tp = f"{cp}.tracks[{t_off}]"
                if not isinstance(tr, dict):
                    add("ERROR", "INVALID_TRACK", tp, "Track must be an object.")
                    continue
                d_val = _parse_enum(tr.get("direction", "South"), ANIM_DIRECTIONS, range(8))
                if d_val < 0:
                    add("ERROR", "INVALID_TRACK_DIRECTION", f"{tp}.direction", f"Invalid direction {tr.get('direction')!r}.")
                elif d_val in seen_dirs:
                    add("ERROR", "DUPLICATE_TRACK_DIRECTION", f"{tp}.direction", f"Duplicate direction {tr.get('direction')!r}.")
                else:
                    seen_dirs.add(d_val)
                    if dir_mode == 1 and d_val not in ANIM_FOUR_REQUIRED:
                        add("ERROR", "NON_CARDINAL_IN_FOUR_MODE", f"{tp}.direction", f"Four-direction clip forbids diagonal {tr.get('direction')!r}.")

                a_idx = tr.get("atlasIndex", 0)
                if isinstance(a_idx, bool) or not isinstance(a_idx, int) or a_idx < 0 or a_idx >= len(atlas_dims):
                    add("ERROR", "INVALID_ATLAS_INDEX", f"{tp}.atlasIndex", f"atlasIndex {a_idx!r} out of bounds.")
                    cols, rows, tex_w, tex_h = 0, 0, 0, 0
                else:
                    cols, rows, tex_w, tex_h = atlas_dims[a_idx]

                tr_stride = tr.get("metersPerCycle", 0.0)
                if isinstance(tr_stride, bool) or not isinstance(tr_stride, (int, float)) or not math.isfinite(float(tr_stride)) or float(tr_stride) < 0.0:
                    add("ERROR", "INVALID_TRACK_STRIDE", f"{tp}.metersPerCycle", "Track metersPerCycle must be finite and >= 0.")

                frames = tr.get("frames")
                if not isinstance(frames, list) or not frames:
                    add("ERROR", "EMPTY_TRACK_FRAMES", f"{tp}.frames", "Track must have at least 1 frame.")
                    continue
                if len(frames) > ANIM_MAX_GPU_LUT_FRAMES:
                    sev = "ERROR" if require_gpu_lut_compatible else "WARNING"
                    add(sev, "GPU_LUT_FRAME_LIMIT", f"{tp}.frames", f"Track frame count {len(frames)} exceeds GPU LUT cap {ANIM_MAX_GPU_LUT_FRAMES}.")

                sum_ms = 0
                for f_off, fr in enumerate(frames):
                    fp = f"{tp}.frames[{f_off}]"
                    if not isinstance(fr, dict):
                        add("ERROR", "INVALID_FRAME", fp, "Frame must be an object.")
                        continue
                    dur_ms = fr.get("durationMs", 0)
                    if isinstance(dur_ms, bool) or not isinstance(dur_ms, int) or dur_ms <= 0:
                        add("ERROR", "INVALID_FRAME_DURATION", f"{fp}.durationMs", "durationMs must be > 0.")
                    else:
                        sum_ms += dur_ms
                    for rk in ("rootDeltaX", "rootDeltaY"):
                        rv = fr.get(rk, 0.0)
                        if isinstance(rv, bool) or not isinstance(rv, (int, float)) or not math.isfinite(float(rv)):
                            add("ERROR", "INVALID_ROOT_DELTA", fp, "rootDeltaX/rootDeltaY must be finite.")
                    rect = fr.get("rect")
                    if isinstance(rect, dict):
                        rx = rect.get("x", 0)
                        ry = rect.get("y", 0)
                        rw = rect.get("w", 0)
                        rh = rect.get("h", 0)
                        if (
                            any(isinstance(v, bool) or not isinstance(v, int) for v in (rx, ry, rw, rh))
                            or rw <= 0
                            or rh <= 0
                            or rx < 0
                            or ry < 0
                            or (tex_w > 0 and rx + rw > tex_w)
                            or (tex_h > 0 and ry + rh > tex_h)
                        ):
                            add("ERROR", "CUSTOM_RECT_OUT_OF_BOUNDS", f"{fp}.rect", f"Custom rect out of bounds for {tex_w}x{tex_h}.")
                        if require_gpu_lut_compatible:
                            add("ERROR", "GPU_LUT_CUSTOM_RECT_UNSUPPORTED", f"{fp}.rect", "Custom rect unsupported in GPU LUT mode.")
                    else:
                        col = fr.get("col", 0)
                        row = fr.get("row", 0)
                        if cols > 0 and (isinstance(col, bool) or not isinstance(col, int) or col < 0 or col >= cols):
                            add("ERROR", "FRAME_COL_OUT_OF_BOUNDS", f"{fp}.col", f"col {col!r} out of [0, {cols}).")
                        if rows > 0 and (isinstance(row, bool) or not isinstance(row, int) or row < 0 or row >= rows):
                            add("ERROR", "FRAME_ROW_OUT_OF_BOUNDS", f"{fp}.row", f"row {row!r} out of [0, {rows}).")
                    for s_i, sock in enumerate(fr.get("sockets") or []):
                        sp = f"{fp}.sockets[{s_i}]"
                        if not isinstance(sock, dict) or not isinstance(sock.get("socketId"), str) or not sock["socketId"].strip():
                            add("ERROR", "INVALID_SOCKET", sp, "Socket missing socketId.")
                        else:
                            for sk in ("x", "y", "rotationDeg"):
                                sv = sock.get(sk, 0.0)
                                if isinstance(sv, bool) or not isinstance(sv, (int, float)) or not math.isfinite(float(sv)):
                                    add("ERROR", "INVALID_SOCKET", sp, "Socket coordinates must be finite.")
                                    break
                    for b_i, bx in enumerate(fr.get("boxes") or []):
                        bp = f"{fp}.boxes[{b_i}]"
                        if not isinstance(bx, dict) or not isinstance(bx.get("boxId"), str) or not bx["boxId"].strip():
                            add("ERROR", "INVALID_BOX_ID", bp, "Box missing boxId.")
                            continue
                        if _parse_enum(bx.get("kind", "Hitbox"), ANIM_BOX_KINDS, range(4)) < 0:
                            add("ERROR", "INVALID_BOX_KIND", f"{bp}.kind", f"Invalid box kind {bx.get('kind')!r}.")
                        bvals = [bx.get(k, 0.0) for k in ("x", "y", "w", "h")]
                        if any(isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(float(v)) for v in bvals) or float(bvals[2]) <= 0.0 or float(bvals[3]) <= 0.0:
                            add("ERROR", "INVALID_BOX_BOUNDS", bp, "Box bounds must be finite with w > 0 and h > 0.")

                if min_ms is None or sum_ms < min_ms:
                    min_ms = sum_ms

            if require_production_ready:
                if dir_mode == 1:
                    for req_d in sorted(ANIM_FOUR_REQUIRED - seen_dirs):
                        add("ERROR", "MISSING_REQUIRED_DIRECTION", f"{cp}.tracks", f"Four-direction clip missing direction {req_d}.")
                elif dir_mode == 2:
                    for req_d in sorted(ANIM_EIGHT_REQUIRED - seen_dirs):
                        add("ERROR", "MISSING_REQUIRED_DIRECTION", f"{cp}.tracks", f"Eight-direction clip missing direction {req_d}.")

        min_dur = (min_ms / 1000.0) if (min_ms is not None and min_ms > 0) else 0.0
        has_contact = False
        for m_off, mk in enumerate(clip.get("markers") or []):
            mp = f"{cp}.markers[{m_off}]"
            if not isinstance(mk, dict):
                add("ERROR", "INVALID_MARKER", mp, "Marker must be an object.")
                continue
            mid = mk.get("markerId", "")
            if not isinstance(mid, str) or not mid.strip():
                add("ERROR", "MISSING_MARKER_ID", f"{mp}.markerId", "markerId is required.")
            elif mid == "contact":
                has_contact = True
            ts = float(mk["timeSeconds"]) if "timeSeconds" in mk else float(mk.get("timeMs", 0.0)) / 1000.0
            if not math.isfinite(ts) or ts < 0.0 or (min_dur > 0.0 and ts > min_dur + ANIM_END_TIME_TOLERANCE):
                add("ERROR", "MARKER_TIME_OUT_OF_RANGE", f"{mp}.timeSeconds", f"Marker time {ts:.6f} outside [0, {min_dur:.6f}].")

        if require_offensive_contact_marker and bool(clip.get("isOffensive", False)) and not has_contact:
            add("ERROR", "MISSING_OFFENSIVE_CONTACT", cp, f"Offensive clip {cid!r} missing 'contact' marker.")

        for w_off, win in enumerate(clip.get("windows") or []):
            wp = f"{cp}.windows[{w_off}]"
            if not isinstance(win, dict):
                add("ERROR", "INVALID_WINDOW", wp, "Window must be an object.")
                continue
            wid = win.get("windowId", "")
            if not isinstance(wid, str) or not wid.strip():
                add("ERROR", "MISSING_WINDOW_ID", f"{wp}.windowId", "windowId is required.")
            s_sec = float(win["startSeconds"]) if "startSeconds" in win else float(win.get("startMs", 0.0)) / 1000.0
            e_sec = float(win["endSeconds"]) if "endSeconds" in win else float(win.get("endMs", 0.0)) / 1000.0
            if not math.isfinite(s_sec) or not math.isfinite(e_sec) or s_sec < 0.0 or e_sec < s_sec:
                add("ERROR", "INVALID_WINDOW_RANGE", wp, f"Invalid window range [{s_sec:.6f}, {e_sec:.6f}].")
            elif min_dur > 0.0 and e_sec > min_dur + ANIM_END_TIME_TOLERANCE:
                add("ERROR", "WINDOW_OUT_OF_RANGE", wp, f"Window end {e_sec:.6f} exceeds clip min duration {min_dur:.6f}.")

        for cv_off, cv in enumerate(clip.get("curves") or []):
            cvp = f"{cp}.curves[{cv_off}]"
            if not isinstance(cv, dict) or not isinstance(cv.get("curveId"), str) or not cv["curveId"].strip():
                add("ERROR", "INVALID_CURVE_ID", f"{cvp}.curveId", "curveId is required.")
                continue
            keys = cv.get("keys")
            if not isinstance(keys, list) or not keys:
                add("ERROR", "CURVE_KEYS_EMPTY", f"{cvp}.keys", "Curve must have at least 1 key.")
                continue
            prev_t = -math.inf
            for k_off, kd in enumerate(keys):
                kp = f"{cvp}.keys[{k_off}]"
                if not isinstance(kd, dict):
                    add("ERROR", "INVALID_CURVE_KEY", kp, "Curve key must be an object.")
                    continue
                kt = kd.get("t", -1.0)
                kv = kd.get("v", 0.0)
                if (
                    isinstance(kt, bool)
                    or isinstance(kv, bool)
                    or not isinstance(kt, (int, float))
                    or not isinstance(kv, (int, float))
                    or not math.isfinite(float(kt))
                    or float(kt) < 0.0
                    or not math.isfinite(float(kv))
                ):
                    add("ERROR", "INVALID_CURVE_KEY", kp, "Invalid curve key.")
                elif float(kt) < prev_t:
                    add("ERROR", "CURVE_KEYS_UNSORTED", kp, f"Curve keys not sorted ascending ({kt} < {prev_t}).")
                else:
                    prev_t = float(kt)

        parsed_clips.append({
            "clip_id": cid,
            "loop_mode": loop_mode,
            "enter_clip_id": str(clip.get("enterClipId", "") or ""),
            "exit_clip_id": str(clip.get("exitClipId", "") or ""),
        })

    for c_idx, pc in enumerate(parsed_clips):
        if not pc:
            continue
        cp = f"$.clips[{c_idx}]"
        for field, tag in (("enter_clip_id", "ENTER"), ("exit_clip_id", "EXIT")):
            ref_id = pc[field]
            if not ref_id:
                continue
            path = f"{cp}.{'enterClipId' if tag == 'ENTER' else 'exitClipId'}"
            if ref_id not in clip_index:
                add("ERROR", f"MISSING_{tag}_CLIP", path, f"{tag} clip {ref_id!r} not found.")
                continue
            ref_idx = clip_index[ref_id]
            if ref_idx == c_idx:
                add("ERROR", "TRANSITION_SELF_CYCLE", path, f"Clip cannot reference itself as {tag} transition.")
                continue
            target = parsed_clips[ref_idx]
            if target["loop_mode"] == 0:
                add("ERROR", f"{tag}_CLIP_MUST_NOT_LOOP", path, f"{tag} transition clip {ref_id!r} must not loop.")
            if target["enter_clip_id"] or target["exit_clip_id"]:
                add("ERROR", "TRANSITION_CHAIN_DEPTH", path, f"{tag} transition clip {ref_id!r} cannot nest transitions.")

    for req_cid in required_clip_ids or []:
        clean = req_cid.strip()
        if clean and clean not in clip_index:
            add("ERROR", "MISSING_REQUIRED_CLIP", "$.clips", f"Required clip {clean!r} is missing.")

    is_valid = all(item["severity"] != "ERROR" for item in issues)
    return {"is_valid": is_valid, "issues": issues}


def validate_animlib_path(
    target: Path,
    *,
    require_production_ready: bool = False,
    require_offensive_contact_marker: bool = False,
    require_gpu_lut_compatible: bool = False,
) -> list[dict[str, Any]]:
    files: list[Path]
    if target.is_file():
        files = [target]
    elif target.is_dir():
        files = sorted(p for p in target.rglob("*.animlib") if p.is_file())
    else:
        raise FileNotFoundError(f"Path not found: {target}")

    results: list[dict[str, Any]] = []
    for path in files:
        raw_text = path.read_text(encoding="utf-8-sig")
        try:
            doc = json.loads(raw_text)
        except json.JSONDecodeError as exc:
            results.append({
                "path": str(path),
                "is_valid": False,
                "issues": [{"severity": "ERROR", "code": "JSON_PARSE_ERROR", "path": "$", "message": str(exc)}],
            })
            continue
        res = validate_animlib_document(
            doc,
            require_production_ready=require_production_ready,
            require_offensive_contact_marker=require_offensive_contact_marker,
            require_gpu_lut_compatible=require_gpu_lut_compatible,
        )
        results.append({"path": str(path), **res})
    return results


# ---------------------------------------------------------------------------
# Golden Verification (`verify`)
# ---------------------------------------------------------------------------


def _verify_crosslink_fixture(contracts_dir: Path, errors: list[str]) -> None:
    fx_path = contracts_dir / "fixtures" / "crosslink" / "wire_and_grant_vectors.v1.json"
    fx = json.loads(fx_path.read_text(encoding="utf-8-sig"))
    spec = json.loads((contracts_dir / "specs" / "crosslink" / "zerolink-protocol.v1.schema.json").read_text(encoding="utf-8-sig"))
    if fx["taxonomy"]["core_standard_events"] != spec["x-zgs-event-taxonomy"]["core_standard_events"]:
        errors.append("crosslink fixture core_standard_events drifted from spec")
    if fx["taxonomy"]["additive_optional_events"] != spec["x-zgs-event-taxonomy"]["additive_optional_events"]:
        errors.append("crosslink fixture additive_optional_events drifted from spec")
    for sg in fx["signed_grants"]:
        g = sg["grant"]
        clean_meta = {k: v for k, v in sorted(g.get("metadata", {}).items()) if isinstance(v, str)}
        meta_json = json.dumps(clean_meta, separators=(",", ":"), ensure_ascii=False, sort_keys=True)
        canonical = "\n".join([
            g["schema"], g["grant_id"], g["source_game"], g["target_game"],
            g["reward_id"], str(g["issued_at_unix"]), g["key_id"], meta_json,
        ])
        if canonical != sg["expected_canonical_signing_payload"]:
            errors.append(f"crosslink signed grant canonical mismatch for {sg['name']}")
    for bad in fx["invalid_cases"]:
        if bad["kind"] == "safe_id" and is_safe_crosslink_id(bad["value"]):
            errors.append(f"crosslink invalid safe_id unexpectedly accepted: {bad['name']}")


def _verify_dlc_fixture(contracts_dir: Path, errors: list[str]) -> None:
    fx = json.loads((contracts_dir / "fixtures" / "dlc" / "voucher_vectors.v1.json").read_text(encoding="utf-8-sig"))
    for entry in fx["valid_vouchers"]:
        v = entry["voucher"]
        norm_ents = sorted({e.strip() for e in v["entitlements"] if e.strip()})
        if norm_ents != entry["expected_normalized_entitlements"]:
            errors.append(f"dlc normalized entitlements mismatch for {entry['name']}")
        canonical = "\n".join([
            v["schema"], v["voucher_id"], v["issuer"], v["subject_hash"], v["source"], v["key_id"],
            str(v["issued_at"]), str(v.get("refresh_after", 0)), str(v.get("expires_at", 0)),
            ",".join(norm_ents),
        ])
        if canonical != entry["expected_canonical_payload"]:
            errors.append(f"dlc canonical signing payload mismatch for {entry['name']}")
        for field in ("voucher_id", "issuer", "subject_hash", "source", "key_id"):
            if not _is_printable_ascii(v[field], 128):
                errors.append(f"dlc field {field} invalid in {entry['name']}")


def _verify_analytics_feedback_fixture(contracts_dir: Path, errors: list[str]) -> None:
    fx = json.loads((contracts_dir / "fixtures" / "analytics_feedback" / "envelope_vectors.v1.json").read_text(encoding="utf-8-sig"))
    ev_spec = json.loads((contracts_dir / "specs" / "analytics" / "events.v1.schema.json").read_text(encoding="utf-8-sig"))
    fb_spec = json.loads((contracts_dir / "specs" / "feedback" / "bundle.v1.schema.json").read_text(encoding="utf-8-sig"))

    pii_keys = set(ev_spec["x-zgs-pii-forbidden-keys"])
    redact_subs = tuple(ev_spec["x-zgs-redaction-substrings"])
    valid_cats = set(fb_spec["properties"]["category"]["enum"])

    if fx["reserved_keys"] != ev_spec["x-zgs-reserved-keys"]:
        errors.append("analytics reserved_keys drifted from events.v1.schema.json")

    for ev in fx["valid_events"]:
        env = ev["envelope"]
        for req in ev_spec["required"]:
            if req not in env:
                errors.append(f"analytics valid_event {ev['name']} missing {req}")
        for pk in env.get("props", {}):
            if pk in pii_keys:
                errors.append(f"analytics valid_event {ev['name']} contains forbidden PII key {pk}")

    for bad in fx["pii_violation_cases"]:
        props = bad["envelope"].get("props", {})
        flagged = any(
            k in pii_keys or any(sub in k.lower() for sub in redact_subs)
            for k in props
        )
        if not flagged:
            errors.append(f"analytics pii_violation_case {bad['name']} was not flagged")

    for item in fx["valid_feedback_bundles"]:
        b = item["bundle"]
        if b.get("schema") != "zero.feedback.bundle.v1":
            errors.append(f"feedback bundle {item['name']} wrong schema")
        if b.get("category") not in valid_cats:
            errors.append(f"feedback bundle {item['name']} invalid category")
        for k, v in b.get("runtime_context", {}).items():
            if any(sub in k.lower() for sub in redact_subs) and v != "[REDACTED]":
                errors.append(f"feedback bundle {item['name']} leaked secret key {k}")


def _verify_config_fixtures(contracts_dir: Path, errors: list[str]) -> None:
    vec_path = contracts_dir / "fixtures" / "config" / "canonical_json_vectors.v1.json"
    vec = json.loads(vec_path.read_text(encoding="utf-8-sig"))
    for case in vec["canonical_cases"]:
        val = case["input"]
        if case.get("number_type") == "float32" and isinstance(val, dict):
            val = {k: cfg_compile.Float32Value(v) if isinstance(v, float) else v for k, v in val.items()}
        actual_bytes = cfg_compile.canonical_bytes(val)
        actual_text = actual_bytes.decode("utf-8")
        if actual_text != case["expected_canonical_text"]:
            errors.append(f"config canonical_json mismatch in {case['name']}: got {actual_text!r}")
        actual_sha = cfg_compile.sha256_bytes(actual_bytes)
        if actual_sha != case["expected_sha256"]:
            errors.append(f"config canonical_json sha256 mismatch in {case['name']}: {actual_sha} != {case['expected_sha256']}")

    rel_v2 = vec["release_v2_valid"]
    payload_bytes = cfg_compile.canonical_bytes(rel_v2["payload"])
    data_bytes = cfg_compile.canonical_bytes(rel_v2["payload"]["data"])
    manifest_bytes = cfg_compile.canonical_bytes(rel_v2["manifest"])
    if cfg_compile.sha256_bytes(data_bytes) != rel_v2["manifest"]["sourceHash"]:
        errors.append("config release_v2_valid sourceHash != sha256(CanonicalJson(data))")
    if cfg_compile.sha256_bytes(payload_bytes) != rel_v2["manifest"]["artifactHash"]:
        errors.append("config release_v2_valid artifactHash != sha256(data.ze2)")
    if cfg_compile.sha256_bytes(manifest_bytes) != rel_v2["expected_manifest_pin_sha256"]:
        errors.append("config release_v2_valid manifest pin sha256 mismatch")

    mid_dir = contracts_dir / "fixtures" / "config" / "minimal_item_drop"
    profile_path = mid_dir / "config-project.json"
    built_sets = cfg_compile.compile_project(profile_path, project_root=mid_dir, write_files=False)
    for built in built_sets:
        for tgt in built["targets"]:
            exp_json = mid_dir / tgt["jsonRel"]
            exp_man = mid_dir / tgt["manifestRel"]
            if not exp_json.is_file() or exp_json.read_bytes() != tgt["artifactBytes"]:
                errors.append(f"minimal_item_drop expected JSON drift: {tgt['jsonRel']}")
            if not exp_man.is_file() or exp_man.read_bytes() != tgt["manifestBytes"]:
                errors.append(f"minimal_item_drop expected Manifest drift: {tgt['manifestRel']}")
            m = tgt["manifest"]
            if not (m["sourceHash"] == m["baseSourceHash"] == m["artifactHash"]):
                errors.append("minimal_item_drop Manifest v1 violates Unity sourceHash == artifactHash invariant")


def _verify_animation_fixtures(contracts_dir: Path, errors: list[str]) -> None:
    anim_dir = contracts_dir / "fixtures" / "animation"
    hero_path = anim_dir / "valid_multi_atlas_hero.animlib"
    hero_doc = json.loads(hero_path.read_text(encoding="utf-8-sig"))
    res = validate_animlib_document(
        hero_doc,
        require_production_ready=True,
        require_offensive_contact_marker=True,
        require_gpu_lut_compatible=True,
    )
    if not res["is_valid"]:
        errors.append(f"valid_multi_atlas_hero.animlib failed strict validation: {res['issues']}")

    inv = json.loads((anim_dir / "invalid_cases.json").read_text(encoding="utf-8-sig"))
    for case in inv["cases"]:
        opts = case.get("options", {})
        vres = validate_animlib_document(
            case["document"],
            require_production_ready=bool(opts.get("require_production_ready", False)),
            require_offensive_contact_marker=bool(opts.get("require_offensive_contact_marker", False)),
            require_gpu_lut_compatible=bool(opts.get("require_gpu_lut_compatible", False)),
        )
        if vres["is_valid"]:
            errors.append(f"animation invalid case {case['name']} unexpectedly validated OK")
            continue
        actual_codes = {i["code"] for i in vres["issues"] if i["severity"] == "ERROR"}
        for exp_code in case["expected_error_codes"]:
            if exp_code not in actual_codes:
                errors.append(f"animation invalid case {case['name']} missing expected error {exp_code} (got {sorted(actual_codes)})")


def _verify_editor_ui_tokens(contracts_dir: Path, errors: list[str]) -> None:
    tokens_path = contracts_dir / "specs" / "editor-ui" / "design-tokens.v4.json"
    spec = json.loads(tokens_path.read_text(encoding="utf-8-sig"))
    min_text = float(spec["wcag"]["min_text_contrast"])
    min_border = float(spec["wcag"]["min_border_contrast"])
    for skin in ("dark", "light"):
        pal = spec["palettes"][skin]
        for fg, bg in spec["wcag"]["verified_text_pairs"]:
            ratio = _contrast_ratio(pal[fg]["rgba"], pal[bg]["rgba"])
            if ratio < min_text:
                errors.append(f"editor-ui WCAG text fail ({skin} {fg}/{bg}): {ratio:.2f} < {min_text}")
        for fg, bg in spec["wcag"]["verified_border_pairs"]:
            ratio = _contrast_ratio(pal[fg]["rgba"], pal[bg]["rgba"])
            if ratio < min_border:
                errors.append(f"editor-ui WCAG border fail ({skin} {fg}/{bg}): {ratio:.2f} < {min_border}")


def verify_contracts(contracts_dir: Path) -> list[str]:
    errors: list[str] = []
    if not contracts_dir.is_dir():
        return [f"Missing contracts directory: {contracts_dir}"]

    # 1. Engine-neutral hygiene & JSON parse checks
    for path in sorted(contracts_dir.rglob("*")):
        if not path.is_file():
            continue
        if "__pycache__" in path.parts or path.suffix.lower() in (".pyc", ".pyo"):
            continue
        rel = path.relative_to(contracts_dir).as_posix()
        suffix = path.suffix.lower()
        if suffix in FORBIDDEN_CONTRACT_SUFFIXES:
            errors.append(f"Forbidden engine file inside contracts/: {rel}")
        if suffix in (".json", ".animlib"):
            try:
                json.loads(path.read_text(encoding="utf-8-sig"))
            except Exception as exc:
                errors.append(f"Invalid JSON in {rel}: {exc}")

    # 2. Fixture total size budget (<= 1 MB)
    fixtures_dir = contracts_dir / "fixtures"
    if not fixtures_dir.is_dir():
        errors.append("Missing contracts/fixtures directory")
    else:
        total_fixture_bytes = sum(p.stat().st_size for p in fixtures_dir.rglob("*") if p.is_file())
        if total_fixture_bytes > MAX_FIXTURES_TOTAL_BYTES:
            errors.append(f"contracts/fixtures exceeds 1 MB budget: {total_fixture_bytes} bytes")

    # 3. CONTRACT_VERSION.json & deterministic SHA-256 verification
    version_path = contracts_dir / "CONTRACT_VERSION.json"
    if not version_path.is_file():
        errors.append("Missing contracts/CONTRACT_VERSION.json")
        return errors

    ver_doc = json.loads(version_path.read_text(encoding="utf-8-sig"))
    domains = ver_doc.get("domains", {})
    if sorted(domains.keys()) != sorted(EXPECTED_DOMAINS):
        errors.append(f"CONTRACT_VERSION.json domains must be exactly {list(EXPECTED_DOMAINS)}, got {sorted(domains.keys())}")
    for forbidden in FORBIDDEN_DOMAINS:
        if forbidden in domains or (contracts_dir / "specs" / forbidden).exists() or (contracts_dir / "fixtures" / forbidden).exists():
            errors.append(f"Forbidden non-cross-engine domain present in contracts/: {forbidden}")

    actual_files, actual_pack_sha = compute_contract_pack_table(contracts_dir)
    if ver_doc.get("files") != actual_files:
        errors.append("CONTRACT_VERSION.json 'files' digest table does not match specs/ and fixtures/ on disk")
    if ver_doc.get("contract_pack_sha256") != actual_pack_sha:
        errors.append(
            f"CONTRACT_VERSION.json contract_pack_sha256 mismatch: recorded={ver_doc.get('contract_pack_sha256')} actual={actual_pack_sha}"
        )

    # Check every registered spec/fixture path exists
    for dom_name, dom_meta in domains.items():
        for rel_list_key in ("specs", "fixtures"):
            for rel_p in dom_meta.get(rel_list_key, []):
                if not (contracts_dir / rel_p).exists():
                    errors.append(f"Domain {dom_name} references missing path: {rel_p}")

    for gov_p in ver_doc.get("shared_governance", {}).get("specs", []):
        if not (contracts_dir / gov_p).is_file():
            errors.append(f"shared_governance references missing spec: {gov_p}")

    if not (contracts_dir / "UNITY_FREEZE_POLICY.md").is_file():
        errors.append("Missing contracts/UNITY_FREEZE_POLICY.md")

    # 4. Domain-specific golden checks
    if not errors:
        _verify_crosslink_fixture(contracts_dir, errors)
        _verify_dlc_fixture(contracts_dir, errors)
        _verify_analytics_feedback_fixture(contracts_dir, errors)
        _verify_config_fixtures(contracts_dir, errors)
        _verify_animation_fixtures(contracts_dir, errors)
        _verify_editor_ui_tokens(contracts_dir, errors)

    return errors


# ---------------------------------------------------------------------------
# Sync Unity (`sync-unity`)
# ---------------------------------------------------------------------------


def sync_unity_contracts(contracts_dir: Path, unity_root: Path, *, check_only: bool = False) -> dict[str, Any]:
    unity_root = unity_root.resolve()
    if not unity_root.is_dir():
        raise FileNotFoundError(f"Unity root does not exist: {unity_root}")
    target_root = (unity_root / "Tools" / "Contracts").resolve()
    if not target_root.is_relative_to(unity_root):
        raise ValueError("Target escapes Unity root")
    for part in target_root.relative_to(unity_root).parts:
        if part.startswith("com.zerogamestudio."):
            raise ValueError("sync-unity must NEVER target any com.zerogamestudio.* UPM package folder")

    # Collect clean source files (CONTRACT_VERSION.json, UNITY_FREEZE_POLICY.md, specs/, fixtures/, cli/)
    source_files: dict[str, Path] = {}
    for top_file in ("CONTRACT_VERSION.json", "UNITY_FREEZE_POLICY.md"):
        p = contracts_dir / top_file
        if p.is_file():
            source_files[top_file] = p
    for sub in ("specs", "fixtures", "cli"):
        sub_dir = contracts_dir / sub
        if not sub_dir.is_dir():
            continue
        for p in sorted(sub_dir.rglob("*")):
            if not p.is_file():
                continue
            if "__pycache__" in p.parts or p.suffix.lower() in (".pyc", ".pyo"):
                continue
            if p.suffix.lower() in FORBIDDEN_CONTRACT_SUFFIXES:
                raise ValueError(f"Refusing to sync forbidden engine file: {p}")
            source_files[p.relative_to(contracts_dir).as_posix()] = p

    mismatches: list[str] = []
    if check_only:
        for rel, src in sorted(source_files.items()):
            dst = target_root / rel
            if not dst.is_file() or sha256_file(dst) != sha256_file(src):
                mismatches.append(rel)
        if target_root.is_dir():
            for dst in sorted(target_root.rglob("*")):
                if dst.is_file() and "__pycache__" not in dst.parts and dst.suffix.lower() not in (".pyc", ".pyo"):
                    rel = dst.relative_to(target_root).as_posix()
                    if rel not in source_files:
                        mismatches.append(f"EXTRA:{rel}")
        return {
            "ok": not mismatches,
            "target": str(target_root),
            "file_count": len(source_files),
            "mismatches": mismatches,
        }

    target_root.mkdir(parents=True, exist_ok=True)
    # Remove stale files inside Tools/Contracts only
    for existing in sorted(target_root.rglob("*"), reverse=True):
        if existing.is_file():
            rel = existing.relative_to(target_root).as_posix()
            if rel not in source_files:
                existing.unlink()
        elif existing.is_dir() and existing != target_root:
            try:
                existing.rmdir()
            except OSError:
                pass

    copied_hashes: dict[str, str] = {}
    for rel, src in sorted(source_files.items()):
        dst = target_root / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)
        src_sha = sha256_file(src)
        dst_sha = sha256_file(dst)
        if src_sha != dst_sha:
            raise RuntimeError(f"SHA-256 parity failure after copy for {rel}: {src_sha} != {dst_sha}")
        copied_hashes[rel] = dst_sha

    return {
        "ok": True,
        "target": str(target_root),
        "file_count": len(copied_hashes),
        "contract_pack_sha256": json.loads((target_root / "CONTRACT_VERSION.json").read_text(encoding="utf-8-sig"))["contract_pack_sha256"],
    }


# ---------------------------------------------------------------------------
# POB Impact Check (`check-pob-impact`)
# ---------------------------------------------------------------------------


def normalize_unity_package_name(raw: str) -> str:
    cleaned = raw.strip().lower()
    if cleaned.startswith("com.zerogamestudio."):
        return cleaned
    if cleaned in UNITY_PACKAGE_ALIASES:
        return UNITY_PACKAGE_ALIASES[cleaned]
    if cleaned.startswith("zero_"):
        cleaned = cleaned[len("zero_") :]
    cleaned = cleaned.replace("_", "-")
    if cleaned in UNITY_PACKAGE_ALIASES:
        return UNITY_PACKAGE_ALIASES[cleaned]
    return f"com.zerogamestudio.zeroengine.{cleaned}"


def check_pob_impact(package_query: str, pob_lock_path: Path = DEFAULT_POB_LOCK) -> dict[str, Any]:
    if not pob_lock_path.is_file():
        raise FileNotFoundError(f"POB archive-lock.json not found: {pob_lock_path}")
    lock_doc = json.loads(pob_lock_path.read_text(encoding="utf-8-sig"))
    packages = lock_doc.get("packages", {})
    if not isinstance(packages, dict) or not packages:
        raise ValueError(f"Invalid archive-lock.json packages map: {pob_lock_path}")

    resolved_pkg = normalize_unity_package_name(package_query)
    entry = packages.get(resolved_pkg)
    if entry is not None:
        return {
            "query": package_query,
            "package": resolved_pkg,
            "status": "POB_ACTIVE_REQUIRED",
            "pob_locked_version": entry.get("version"),
            "pob_source_commit": entry.get("sourceCommit"),
            "pob_locked_package_count": len(packages),
            "guidance": "Package is actively locked by POB. Port fix to Unity ONLY if a golden contract vector reproduces in Unity.",
        }
    return {
        "query": package_query,
        "package": resolved_pkg,
        "status": "UNITY_FROZEN_SKIP",
        "pob_locked_version": None,
        "pob_source_commit": None,
        "pob_locked_package_count": len(packages),
        "guidance": "Package is NOT locked by POB (Unity maintenance-only freeze). Skip Unity double-work; fix/evolve in Godot + shared contracts only.",
    }


# ---------------------------------------------------------------------------
# Lockfile v2 Migration (`migrate-lock-v2`)
# ---------------------------------------------------------------------------


def _addon_scope(addon: str) -> str:
    return "editor" if (addon in KNOWN_EDITOR_ONLY_ADDONS or addon.endswith("_editor")) else "runtime"


def _compute_addon_dir_fingerprint(addon_dir: Path) -> tuple[str | None, str | None]:
    """Read-only content_sha256 & version matching tools/export_addon.py."""
    if not addon_dir.is_dir():
        return None, None
    files: dict[str, bytes] = {}
    for p in sorted(addon_dir.rglob("*")):
        if p.is_file():
            files[p.relative_to(addon_dir).as_posix()] = p.read_bytes()
    cfg = files.get("plugin.cfg")
    if cfg is None:
        return None, None
    ver_m = PLUGIN_VERSION_RE.search(cfg.decode("utf-8-sig"))
    version = ver_m.group(1) if ver_m else None
    rows = "".join(f"{name}\t{hashlib.sha256(data).hexdigest()}\n" for name, data in sorted(files.items()))
    digest = hashlib.sha256(rows.encode("utf-8")).hexdigest()
    return version, digest


def validate_lock_v2(doc: dict[str, Any]) -> list[str]:
    errors: list[str] = []
    allowed_top = {"schema", "source_repo", "toolchain", "addons"}
    extra_top = set(doc.keys()) - allowed_top
    if extra_top:
        errors.append(f"Unexpected top-level lock-v2 keys: {sorted(extra_top)}")
    if doc.get("schema") != "zgs.godot.lock.v2":
        errors.append(f"schema must be 'zgs.godot.lock.v2', got {doc.get('schema')!r}")
    tc = doc.get("toolchain")
    if not isinstance(tc, dict) or set(tc.keys()) != {"godot", "gut"}:
        errors.append("toolchain must contain exactly 'godot' and 'gut'")
    else:
        if not isinstance(tc.get("godot"), str) or not GODOT_V2_RE.fullmatch(tc["godot"]):
            errors.append(f"Invalid toolchain.godot: {tc.get('godot')!r}")
        if not isinstance(tc.get("gut"), str) or not SEMVER_RE.fullmatch(tc["gut"]):
            errors.append(f"Invalid toolchain.gut: {tc.get('gut')!r}")
    addons = doc.get("addons")
    if not isinstance(addons, dict):
        errors.append("addons must be an object")
        return errors
    req_entry = {"scope", "version", "dependencies", "source_commit", "content_sha256"}
    for name, entry in addons.items():
        if not ADDON_NAME_RE.fullmatch(name):
            errors.append(f"Invalid addon name: {name!r}")
            continue
        if not isinstance(entry, dict) or set(entry.keys()) != req_entry:
            errors.append(f"Addon {name} keys must be exactly {sorted(req_entry)}")
            continue
        if entry["scope"] not in ("runtime", "editor"):
            errors.append(f"Addon {name} invalid scope: {entry['scope']!r}")
        if not isinstance(entry["version"], str) or not SEMVER_RE.fullmatch(entry["version"]):
            errors.append(f"Addon {name} invalid semver: {entry['version']!r}")
        deps = entry["dependencies"]
        if not isinstance(deps, list) or deps != sorted(set(deps)) or any(not isinstance(d, str) or not ADDON_NAME_RE.fullmatch(d) for d in deps):
            errors.append(f"Addon {name} dependencies must be a sorted unique array of zero_* names")
        if not isinstance(entry["source_commit"], str) or not COMMIT_V2_RE.fullmatch(entry["source_commit"]):
            errors.append(f"Addon {name} invalid source_commit: {entry['source_commit']!r}")
        if not isinstance(entry["content_sha256"], str) or not SHA256_RE.fullmatch(entry["content_sha256"]):
            errors.append(f"Addon {name} invalid content_sha256: {entry['content_sha256']!r}")
    return errors


def _godot_toolchain_from_toml(godot_entry: dict[str, Any] | None, override: str | None) -> str:
    if override:
        return override
    if godot_entry:
        ver = str(godot_entry.get("version", "")).strip()
        commit = str(godot_entry.get("commit", "")).strip().lower()
        if ver and len(commit) >= 9:
            candidate = f"{ver.replace('-', '.')}.official.{commit[:9]}"
            if GODOT_V2_RE.fullmatch(candidate):
                return candidate
    return DEFAULT_GODOT_BASELINE


def migrate_lock_to_v2(
    lock_file: Path,
    *,
    godot_version: str | None = None,
    gut_version: str | None = None,
    source_repo_override: str | None = None,
) -> dict[str, Any]:
    if not lock_file.is_file():
        raise FileNotFoundError(f"Lock file not found: {lock_file}")
    raw_text = lock_file.read_text(encoding="utf-8-sig")
    consumer_root = lock_file.resolve().parent
    addons_dir = consumer_root / "addons"

    # Auto-detect GUT version from consumer's addons/gut/plugin.cfg if present
    detected_gut = gut_version
    if not detected_gut and (addons_dir / "gut" / "plugin.cfg").is_file():
        m = PLUGIN_VERSION_RE.search((addons_dir / "gut" / "plugin.cfg").read_text(encoding="utf-8-sig"))
        if m and SEMVER_RE.fullmatch(m.group(1)):
            detected_gut = m.group(1)

    stripped = raw_text.lstrip()
    if stripped.startswith("{"):
        parsed = json.loads(raw_text)
        schema_val = parsed.get("schema")
        # Already v2
        if schema_val == "zgs.godot.lock.v2":
            normalized = {
                "schema": "zgs.godot.lock.v2",
                **({"source_repo": parsed["source_repo"]} if parsed.get("source_repo") else {}),
                "toolchain": parsed["toolchain"],
                "addons": {k: parsed["addons"][k] for k in sorted(parsed["addons"])},
            }
            errs = validate_lock_v2(normalized)
            if errs:
                raise ValueError(f"Invalid zgs.godot.lock.v2: {errs}")
            return normalized

        # Pet-style JSON schema: 2
        if schema_val == 2 and isinstance(parsed.get("zeroengine_godot"), dict):
            ze = parsed["zeroengine_godot"]
            base_rev = str(ze.get("base_revision", "")).strip().lower()
            raw_addons = ze.get("addons", {})
            out_addons: dict[str, dict[str, Any]] = {}
            for name in sorted(raw_addons):
                info = raw_addons[name]
                raw_deps = info.get("dependencies", {})
                dep_list = sorted(raw_deps.keys()) if isinstance(raw_deps, dict) else sorted(set(raw_deps))
                out_addons[name] = {
                    "scope": _addon_scope(name),
                    "version": str(info["version"]),
                    "dependencies": dep_list,
                    "source_commit": str(info.get("source_commit") or base_rev).lower(),
                    "content_sha256": str(info["content_sha256"]).lower(),
                }
            result: dict[str, Any] = {
                "schema": "zgs.godot.lock.v2",
                "source_repo": source_repo_override or "../../zeroengine-godot",
                "toolchain": {
                    "godot": godot_version or DEFAULT_GODOT_BASELINE,
                    "gut": detected_gut or DEFAULT_GUT_BASELINE,
                },
                "addons": out_addons,
            }
            errs = validate_lock_v2(result)
            if errs:
                raise ValueError(f"Migrated schema:2 lock failed v2 validation: {errs}")
            return result

        # Legacy zgs.zeroengine.lock.v1 JSON
        if schema_val == "zgs.zeroengine.lock.v1":
            top_commit = str(parsed.get("source_commit", "")).strip().lower()
            raw_addons = parsed.get("addons", {})
            out_addons = {}
            for name in sorted(raw_addons):
                info = raw_addons[name]
                raw_deps = info.get("dependencies", KNOWN_ADDON_DEPENDENCIES.get(name, ()))
                dep_list = sorted(raw_deps.keys()) if isinstance(raw_deps, dict) else sorted(set(raw_deps))
                out_addons[name] = {
                    "scope": str(info.get("scope") or _addon_scope(name)),
                    "version": str(info["version"]),
                    "dependencies": dep_list,
                    "source_commit": str(info.get("source_commit") or top_commit).lower(),
                    "content_sha256": str(info["content_sha256"]).lower(),
                }
            result = {
                "schema": "zgs.godot.lock.v2",
                "source_repo": source_repo_override or str(parsed.get("source_repo") or "../../zeroengine-godot"),
                "toolchain": {
                    "godot": godot_version or DEFAULT_GODOT_BASELINE,
                    "gut": detected_gut or DEFAULT_GUT_BASELINE,
                },
                "addons": out_addons,
            }
            errs = validate_lock_v2(result)
            if errs:
                raise ValueError(f"Migrated lock.v1 failed v2 validation: {errs}")
            return result

        raise ValueError(f"Unsupported JSON lockfile schema: {schema_val!r}")

    # TOML schema = 1 (e.g., zgs-godot-project-1)
    toml_doc = tomllib.loads(raw_text)
    if toml_doc.get("schema") != 1:
        raise ValueError(f"Unsupported TOML lockfile schema: {toml_doc.get('schema')!r}")
    deps = toml_doc.get("dependency", [])
    by_name = {str(d.get("name")): d for d in deps if isinstance(d, dict) and d.get("name")}
    godot_tc = _godot_toolchain_from_toml(by_name.get("godot"), godot_version)
    gut_tc = detected_gut or str((by_name.get("gut") or {}).get("version") or DEFAULT_GUT_BASELINE)

    ze_block = by_name.get("zeroengine-godot") or {}
    base_rev = str(ze_block.get("revision", "")).strip().lower()
    source_repo = source_repo_override or str(ze_block.get("source") or "../../zeroengine-godot")

    out_addons = {}
    for addon_name in ze_block.get("addons", []):
        name = str(addon_name)
        ver, digest = _compute_addon_dir_fingerprint(addons_dir / name)
        if not ver or not digest:
            raise ValueError(
                f"Cannot determine version/content_sha256 for TOML addon {name!r}: missing {addons_dir / name}"
            )
        out_addons[name] = {
            "scope": _addon_scope(name),
            "version": ver,
            "dependencies": sorted(KNOWN_ADDON_DEPENDENCIES.get(name, ())),
            "source_commit": base_rev,
            "content_sha256": digest,
        }

    # Include individually content-pinned zero_* entries
    for entry in deps:
        if not isinstance(entry, dict):
            continue
        name = str(entry.get("name", ""))
        if not ADDON_NAME_RE.fullmatch(name):
            continue
        ver = str(entry.get("version", ""))
        digest = str(entry.get("content_sha256", "")).lower()
        if not ver or not digest:
            d_ver, d_digest = _compute_addon_dir_fingerprint(addons_dir / name)
            ver = ver or (d_ver or "")
            digest = digest or (d_digest or "")
        out_addons[name] = {
            "scope": _addon_scope(name),
            "version": ver,
            "dependencies": sorted(KNOWN_ADDON_DEPENDENCIES.get(name, ())),
            "source_commit": str(entry.get("revision") or base_rev).lower(),
            "content_sha256": digest,
        }

    result = {
        "schema": "zgs.godot.lock.v2",
        "source_repo": source_repo,
        "toolchain": {
            "godot": godot_tc,
            "gut": gut_tc,
        },
        "addons": {k: out_addons[k] for k in sorted(out_addons)},
    }
    errs = validate_lock_v2(result)
    if errs:
        raise ValueError(f"Migrated TOML lock failed v2 validation: {errs}")
    return result


# ---------------------------------------------------------------------------
# CLI Entrypoint
# ---------------------------------------------------------------------------


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)

    p_verify = sub.add_parser("verify", help="Verify CONTRACT_VERSION.json SHA-256 and all golden contracts.")
    p_verify.add_argument("--contracts-dir", type=Path, default=default_contracts_dir())
    p_verify.add_argument("--json", action="store_true")

    p_anim = sub.add_parser("validate-animlib", help="Validate one .animlib file or directory of .animlib files.")
    p_anim.add_argument("target", type=Path)
    p_anim.add_argument("--production", action="store_true")
    p_anim.add_argument("--require-offensive-contact", action="store_true")
    p_anim.add_argument("--require-gpu-lut", action="store_true")
    p_anim.add_argument("--json", action="store_true")

    p_sync = sub.add_parser("sync-unity", help="Vendor read-only contracts/ into <unity-root>/Tools/Contracts/.")
    p_sync.add_argument("--unity-root", type=Path, required=True)
    p_sync.add_argument("--contracts-dir", type=Path, default=default_contracts_dir())
    p_sync.add_argument("--check", action="store_true")

    p_pob = sub.add_parser("check-pob-impact", help="Check whether a package is locked by POB or frozen/skipped.")
    p_pob.add_argument("--package", required=True)
    p_pob.add_argument("--pob-lock", type=Path, default=DEFAULT_POB_LOCK)
    p_pob.add_argument("--json", action="store_true")

    p_mig = sub.add_parser("migrate-lock-v2", help="Convert legacy DEPENDENCIES.lock into validated zgs.godot.lock.v2.")
    p_mig.add_argument("--lock-file", type=Path, required=True)
    p_mig.add_argument("--dry-run", action="store_true", help="Print migrated lock-v2 JSON without modifying files.")
    p_mig.add_argument("--output", type=Path, default=None, help="Write migrated lock-v2 JSON to this path.")
    p_mig.add_argument("--godot-version", default=None)
    p_mig.add_argument("--gut-version", default=None)
    p_mig.add_argument("--source-repo", default=None)

    return parser


def main(argv: list[str] | None = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)

    if args.command == "verify":
        contracts_dir = args.contracts_dir.resolve()
        errors = verify_contracts(contracts_dir)
        files_table, pack_sha = compute_contract_pack_table(contracts_dir)
        if args.json:
            print(json.dumps({
                "ok": not errors,
                "contracts_dir": str(contracts_dir),
                "file_count": len(files_table),
                "contract_pack_sha256": pack_sha,
                "errors": errors,
            }, ensure_ascii=False, indent=2))
        elif errors:
            print(f"CONTRACTS VERIFY FAILED ({len(errors)} error(s)):", file=sys.stderr)
            for err in errors:
                print(f"  - {err}", file=sys.stderr)
        else:
            print(
                f"CONTRACTS VERIFY PASSED: {contracts_dir} "
                f"(6 domains, {len(files_table)} files, sha256={pack_sha})"
            )
        return 1 if errors else 0

    if args.command == "validate-animlib":
        try:
            results = validate_animlib_path(
                args.target.resolve(),
                require_production_ready=args.production,
                require_offensive_contact_marker=args.require_offensive_contact,
                require_gpu_lut_compatible=args.require_gpu_lut,
            )
        except Exception as exc:
            print(f"ANIMLIB_VALIDATE_ERROR: {exc}", file=sys.stderr)
            return 2
        all_ok = bool(results) and all(r["is_valid"] for r in results)
        if args.json:
            print(json.dumps({"ok": all_ok, "results": results}, ensure_ascii=False, indent=2))
        else:
            for r in results:
                status = "PASS" if r["is_valid"] else "FAIL"
                print(f"[{status}] {r['path']} ({len(r['issues'])} issue(s))")
                for iss in r["issues"]:
                    print(f"  - [{iss['severity']}] {iss['code']} {iss['path']}: {iss['message']}")
        return 0 if all_ok else 1

    if args.command == "sync-unity":
        try:
            res = sync_unity_contracts(args.contracts_dir.resolve(), args.unity_root.resolve(), check_only=args.check)
        except Exception as exc:
            print(f"SYNC_UNITY_ERROR: {exc}", file=sys.stderr)
            return 2
        print(json.dumps(res, ensure_ascii=False, indent=2))
        return 0 if res["ok"] else 1

    if args.command == "check-pob-impact":
        try:
            res = check_pob_impact(args.package, args.pob_lock.resolve())
        except Exception as exc:
            print(f"POB_IMPACT_ERROR: {exc}", file=sys.stderr)
            return 2
        if args.json:
            print(json.dumps(res, ensure_ascii=False, indent=2))
        else:
            ver_part = f" (POB locked {res['pob_locked_version']} @ {str(res['pob_source_commit'])[:8]})" if res["pob_locked_version"] else ""
            print(f"{res['status']}: {res['package']}{ver_part} — {res['guidance']}")
        return 0

    if args.command == "migrate-lock-v2":
        try:
            migrated = migrate_lock_to_v2(
                args.lock_file.resolve(),
                godot_version=args.godot_version,
                gut_version=args.gut_version,
                source_repo_override=args.source_repo,
            )
        except Exception as exc:
            print(f"MIGRATE_LOCK_V2_ERROR: {exc}", file=sys.stderr)
            return 2
        rendered = json.dumps(migrated, ensure_ascii=False, indent=2) + "\n"
        if args.dry_run or args.output is None:
            print(rendered, end="")
        else:
            args.output.resolve().write_text(rendered, encoding="utf-8", newline="\n")
            print(f"Wrote validated zgs.godot.lock.v2 to {args.output.resolve()} ({len(migrated['addons'])} addons)")
        return 0

    return 2


if __name__ == "__main__":
    sys.exit(main())
