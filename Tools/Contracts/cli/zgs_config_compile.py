#!/usr/bin/env python3
"""Engine-neutral ZeroEngine Config Pipeline compiler (Python stdlib only).

Compiles `formatVersion: 1` `config-project.json` + `.xlsx` workbooks into
deterministic canonical UTF-8 LF JSON + Manifest v1 (+ optional SourceMap v1)
matching Unity `com.zerogamestudio.zeroengine.config-pipeline@2.5/2.7` and
Godot `addons/zero_config` exact `sourceHash` semantics:

  - `schemaHash`     == SHA-256(CanonicalJson(schema))
  - `sourceHash`     == SHA-256(CanonicalJson(scoped_normalized_root))
  - `baseSourceHash` == `sourceHash`
  - `artifactHash`   == SHA-256(artifact_utf8_bytes) == `sourceHash` (Manifest v1)
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import re
import struct
import sys
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path
from typing import Any

TOOL_VERSION = "zgs-contracts-config-compiler@1.0.0"
NS = {
    "m": "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
    "r": "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
}
REL_ID_ATTR = f"{{{NS['r']}}}id"
INTERNAL_SHEETS = {"_zgs_schema", "_zgs_meta", "_zgs_lists", "配置目录"}
INT32_MIN = -(1 << 31)
INT32_MAX = (1 << 31) - 1
INT64_MIN = -(1 << 63)
INT64_MAX = (1 << 63) - 1
COL_REF_RE = re.compile(r"^([A-Z]+)")
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
VALID_SCOPES = frozenset({"shared", "client", "server"})


class ConfigCompileError(RuntimeError):
    """Raised on schema, workbook, reference, or integrity validation failure."""


class Float32Value:
    """Explicit IEEE 754 single-precision numeric marker for canonical JSON output."""

    __slots__ = ("value",)

    def __init__(self, raw: float) -> None:
        if not math.isfinite(raw):
            raise ConfigCompileError(f"Non-finite float32 value: {raw!r}")
        try:
            packed = struct.pack("<f", raw)
        except OverflowError as exc:
            raise ConfigCompileError(f"Value overflows float32: {raw!r}") from exc
        unpacked = struct.unpack("<f", packed)[0]
        if not math.isfinite(unpacked):
            raise ConfigCompileError(f"Value overflows float32: {raw!r}")
        self.value = 0.0 if unpacked == 0.0 else unpacked


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _normalize_number_text(raw: str) -> str:
    normalized = raw.replace("E", "e")
    if "e" in normalized:
        mantissa, exponent = normalized.split("e", 1)
    else:
        mantissa, exponent = normalized, None
    if "." in mantissa:
        mantissa = mantissa.rstrip("0").rstrip(".")
    if mantissa == "-0":
        mantissa = "0"
    if exponent is None:
        return mantissa
    return f"{mantissa}e{int(exponent)}"


def format_canonical_float32(value: float) -> str:
    """Match Godot `canonical_json.gd` / `ZeroConfig.Cli` & Unity shortest float32 decimal."""
    if not math.isfinite(value):
        raise ConfigCompileError(f"Non-finite number cannot be serialized: {value!r}")
    target_bits = struct.pack("<f", value)
    unpacked = struct.unpack("<f", target_bits)[0]
    if unpacked == 0.0:
        return "0"
    if unpacked.is_integer() and abs(unpacked) < 1e7:
        return str(int(unpacked))
    candidates: list[str] = []
    for precision in range(1, 10):
        cand = _normalize_number_text(format(unpacked, f".{precision}g"))
        try:
            if struct.pack("<f", float(cand)) == target_bits:
                candidates.append(cand)
        except (ValueError, OverflowError):
            continue
    if not candidates:
        raise ConfigCompileError(f"Could not round-trip float32: {value!r}")
    candidates.sort(key=lambda s: (len(s), s))
    return candidates[0]


def format_canonical_float64(value: float) -> str:
    """Match Godot `canonical_json.gd` / `ZeroConfig.Cli` & Unity shortest float64 decimal."""
    if not math.isfinite(value):
        raise ConfigCompileError(f"Non-finite number cannot be serialized: {value!r}")
    if value == 0.0:
        return "0"
    if value.is_integer() and abs(value) < 1e15:
        return str(int(value))
    target_bits = struct.pack("<d", value)
    candidates: list[str] = []
    for precision in range(1, 18):
        cand = _normalize_number_text(format(value, f".{precision}g"))
        try:
            if struct.pack("<d", float(cand)) == target_bits:
                candidates.append(cand)
        except (ValueError, OverflowError):
            continue
    repr_cand = _normalize_number_text(repr(value))
    try:
        if struct.pack("<d", float(repr_cand)) == target_bits:
            candidates.append(repr_cand)
    except (ValueError, OverflowError):
        pass
    if not candidates:
        raise ConfigCompileError(f"Could not round-trip float64: {value!r}")
    candidates.sort(key=lambda s: (len(s), s))
    return candidates[0]


def _escape_canonical_string(value: str) -> str:
    out = ['"']
    for ch in value:
        code = ord(ch)
        if ch == '"':
            out.append('\\"')
        elif ch == "\\":
            out.append("\\\\")
        elif ch == "\b":
            out.append("\\b")
        elif ch == "\f":
            out.append("\\f")
        elif ch == "\n":
            out.append("\\n")
        elif ch == "\r":
            out.append("\\r")
        elif ch == "\t":
            out.append("\\t")
        elif code < 0x20:
            out.append(f"\\u{code:04x}")
        elif 0xD800 <= code <= 0xDFFF:
            raise ConfigCompileError("Strings cannot contain unpaired UTF-16 surrogates.")
        else:
            out.append(ch)
    out.append('"')
    return "".join(out)


def canonical_text(value: Any, indent: int = 0) -> str:
    """Serialize canonical JSON preserving key order, UTF-8, LF, and shortest numbers."""
    if value is None:
        return "null"
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, int):
        return str(value)
    if isinstance(value, Float32Value):
        return format_canonical_float32(value.value)
    if isinstance(value, float):
        return format_canonical_float64(value)
    if isinstance(value, str):
        return _escape_canonical_string(value)
    if isinstance(value, list):
        if not value:
            return "[]"
        pad = "  " * (indent + 1)
        lines = [pad + canonical_text(item, indent + 1) for item in value]
        return "[\n" + ",\n".join(lines) + "\n" + ("  " * indent) + "]"
    if isinstance(value, dict):
        if not value:
            return "{}"
        pad = "  " * (indent + 1)
        lines = [
            f"{pad}{_escape_canonical_string(str(key))}: {canonical_text(item, indent + 1)}"
            for key, item in value.items()
        ]
        return "{\n" + ",\n".join(lines) + "\n" + ("  " * indent) + "}"
    raise ConfigCompileError(f"Unsupported canonical JSON value type: {type(value).__name__}")


def canonical_bytes(value: Any) -> bytes:
    return (canonical_text(value) + "\n").encode("utf-8")


def _strict_object_pairs_hook(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    obj: dict[str, Any] = {}
    for key, val in pairs:
        if key in obj:
            raise ConfigCompileError(f"Duplicate JSON object key: {key!r}")
        obj[key] = val
    return obj


def _load_json_bytes(raw: bytes, label: str) -> Any:
    try:
        text = raw.decode("utf-8")
    except UnicodeDecodeError as exc:
        raise ConfigCompileError(f"Invalid UTF-8 in {label}: {exc}") from exc
    if text.startswith("\ufeff"):
        text = text[1:]
    try:
        return json.loads(text, object_pairs_hook=_strict_object_pairs_hook)
    except json.JSONDecodeError as exc:
        raise ConfigCompileError(f"Invalid JSON in {label}: {exc}") from exc


def _is_safe_relative_path(path: str) -> bool:
    if not path or not path.strip() or "\\" in path or path.startswith("/") or ":" in path or "//" in path:
        return False
    for seg in path.split("/"):
        if not seg or seg in (".", ".."):
            return False
    return True


def _col_to_idx(ref: str, location: str) -> int:
    match = COL_REF_RE.match(ref)
    if not match:
        raise ConfigCompileError(f"Invalid cell reference {ref!r} in {location}")
    idx = 0
    for ch in match.group(1):
        idx = idx * 26 + (ord(ch) - ord("A") + 1)
    return idx - 1


def _read_cell_text(cell: ET.Element, shared_strings: list[str], location: str) -> str:
    if cell.find("m:f", NS) is not None:
        raise ConfigCompileError(f"Formula cells are forbidden ({location})")
    ctype = cell.attrib.get("t")
    val_el = cell.find("m:v", NS)
    if ctype == "s":
        if val_el is None or val_el.text is None:
            return ""
        idx = int(val_el.text)
        if idx < 0 or idx >= len(shared_strings):
            raise ConfigCompileError(f"Invalid shared string index {idx} in {location}")
        return shared_strings[idx]
    if ctype == "inlineStr":
        return "".join(t.text or "" for t in cell.findall(".//m:t", NS))
    if val_el is not None and val_el.text is not None:
        return val_el.text
    return ""


def read_xlsx_workbook(
    xlsx_path: Path, rel_label: str
) -> tuple[dict[str, str], dict[str, list[tuple[int, dict[int, str]]]]]:
    if not xlsx_path.is_file():
        raise ConfigCompileError(f"Missing workbook: {rel_label}")
    with zipfile.ZipFile(xlsx_path, "r") as zf:
        names = set(zf.namelist())
        if any(n.lower().endswith("vbaproject.bin") for n in names):
            raise ConfigCompileError(f"Macro-enabled workbook is forbidden: {rel_label}")
        if any(n.lower().startswith("xl/externallinks/") for n in names):
            raise ConfigCompileError(f"External links in workbook are forbidden: {rel_label}")

        shared_strings: list[str] = []
        if "xl/sharedStrings.xml" in names:
            sst = ET.fromstring(zf.read("xl/sharedStrings.xml"))
            for si in sst.findall("m:si", NS):
                shared_strings.append("".join(t.text or "" for t in si.findall(".//m:t", NS)))

        wb_xml = ET.fromstring(zf.read("xl/workbook.xml"))
        rels_xml = ET.fromstring(zf.read("xl/_rels/workbook.xml.rels"))
        rel_map = {el.attrib["Id"]: el.attrib["Target"] for el in rels_xml}

        sheets: dict[str, list[tuple[int, dict[int, str]]]] = {}
        for sh in wb_xml.findall(".//m:sheet", NS):
            sheet_name = sh.attrib.get("name", "")
            rid = sh.attrib.get(REL_ID_ATTR, "")
            target = rel_map.get(rid, "").lstrip("/")
            if not target.startswith("xl/"):
                target = "xl/" + target
            ws_xml = ET.fromstring(zf.read(target))
            rows: list[tuple[int, dict[int, str]]] = []
            for row in ws_xml.findall(".//m:sheetData/m:row", NS):
                row_num = int(row.attrib.get("r", len(rows) + 1))
                cells: dict[int, str] = {}
                implicit_col = 0
                for cell in row.findall("m:c", NS):
                    ref = cell.attrib.get("r")
                    col_idx = _col_to_idx(ref, f"{rel_label}:{sheet_name}!{row_num}") if ref else implicit_col
                    implicit_col = col_idx + 1
                    cells[col_idx] = _read_cell_text(
                        cell, shared_strings, f"{rel_label}:{sheet_name}!{row_num}:{col_idx + 1}"
                    )
                rows.append((row_num, cells))
            sheets[sheet_name] = rows

    if "_zgs_meta" not in sheets:
        raise ConfigCompileError(f"Workbook {rel_label} is missing _zgs_meta sheet")
    meta: dict[str, str] = {}
    for row_num, cells in sheets["_zgs_meta"]:
        key = cells.get(0, "").strip()
        val = cells.get(1, "")
        if not key:
            continue
        if key in meta:
            raise ConfigCompileError(f"Duplicate _zgs_meta key {key!r} at row {row_num} in {rel_label}")
        meta[key] = val
    return meta, sheets


def _unwrap_num(value: Any) -> float:
    if isinstance(value, Float32Value):
        return value.value
    return float(value)


def _validate_value(value: Any, node: dict[str, Any], location: str) -> None:
    expected_type = node["type"]
    if expected_type == "string":
        if not isinstance(value, str):
            raise ConfigCompileError(f"Expected string at {location}, got {type(value).__name__}")
        if (node.get("x-zgs-primary-key") or node.get("x-zgs-localization-key")) and value == "":
            raise ConfigCompileError(f"Empty stable identifier at {location}")
        pattern = node.get("pattern")
        if pattern is not None and re.search(pattern, value) is None:
            raise ConfigCompileError(f"Value {value!r} fails pattern {pattern!r} at {location}")
    elif expected_type == "integer":
        if isinstance(value, bool) or not isinstance(value, int):
            raise ConfigCompileError(f"Expected integer at {location}, got {value!r}")
        nt = node.get("x-zgs-number-type")
        if nt == "int32" and not (INT32_MIN <= value <= INT32_MAX):
            raise ConfigCompileError(f"Integer {value} out of int32 range at {location}")
        if nt == "int64" and not (INT64_MIN <= value <= INT64_MAX):
            raise ConfigCompileError(f"Integer {value} out of int64 range at {location}")
    elif expected_type == "number":
        if isinstance(value, bool) or not isinstance(value, (int, float, Float32Value)):
            raise ConfigCompileError(f"Expected finite number at {location}, got {value!r}")
        if not math.isfinite(_unwrap_num(value)):
            raise ConfigCompileError(f"Expected finite number at {location}, got {value!r}")
    elif expected_type == "boolean":
        if not isinstance(value, bool):
            raise ConfigCompileError(f"Expected boolean at {location}, got {value!r}")

    if expected_type in ("integer", "number"):
        num = _unwrap_num(value)
        if "minimum" in node and num < float(node["minimum"]):
            raise ConfigCompileError(f"Value {num} < minimum {node['minimum']} at {location}")
        if "exclusiveMinimum" in node and num <= float(node["exclusiveMinimum"]):
            raise ConfigCompileError(f"Value {num} <= exclusiveMinimum {node['exclusiveMinimum']} at {location}")
        if "maximum" in node and num > float(node["maximum"]):
            raise ConfigCompileError(f"Value {num} > maximum {node['maximum']} at {location}")
        if "exclusiveMaximum" in node and num >= float(node["exclusiveMaximum"]):
            raise ConfigCompileError(f"Value {num} >= exclusiveMaximum {node['exclusiveMaximum']} at {location}")

    if "enum" in node:
        cmp_val = _unwrap_num(value) if isinstance(value, Float32Value) else value
        if cmp_val not in node["enum"]:
            raise ConfigCompileError(f"Value {cmp_val!r} not in enum {node['enum']!r} at {location}")


def _parse_cell_value(text: str, node: dict[str, Any], location: str) -> Any:
    expected_type = node["type"]
    if expected_type == "string":
        if text == "@empty":
            parsed: Any = ""
        elif text.startswith("@@"):
            parsed = text[1:]
        else:
            parsed = text
    elif expected_type == "integer":
        try:
            parsed = int(text)
        except ValueError:
            try:
                as_float = float(text)
            except ValueError as exc:
                raise ConfigCompileError(f"Invalid integer {text!r} at {location}") from exc
            if not math.isfinite(as_float) or not as_float.is_integer():
                raise ConfigCompileError(f"Invalid integer {text!r} at {location}")
            parsed = int(as_float)
    elif expected_type == "number":
        try:
            as_float = float(text)
        except ValueError as exc:
            raise ConfigCompileError(f"Invalid number {text!r} at {location}") from exc
        if not math.isfinite(as_float):
            raise ConfigCompileError(f"Non-finite number {text!r} at {location}")
        parsed = Float32Value(as_float) if node.get("x-zgs-number-type") == "float32" else as_float
    elif expected_type == "boolean":
        low = text.lower()
        if low in ("true", "1"):
            parsed = True
        elif low in ("false", "0"):
            parsed = False
        else:
            raise ConfigCompileError(f"Invalid boolean {text!r} at {location}")
    else:
        raise ConfigCompileError(f"Unsupported scalar column type {expected_type!r} at {location}")

    _validate_value(parsed, node, location)
    return parsed


def _get_primary_keys(item_schema: dict[str, Any]) -> list[str]:
    return [k for k, v in item_schema.get("properties", {}).items() if v.get("x-zgs-primary-key")]


def _collect_expected_sheets(arr_schema: dict[str, Any], out: list[str]) -> None:
    sheet = arr_schema.get("x-zgs-sheet")
    if not sheet:
        raise ConfigCompileError("Array table schema missing x-zgs-sheet")
    out.append(sheet)
    for prop in arr_schema["items"].get("properties", {}).values():
        if prop.get("type") == "array":
            _collect_expected_sheets(prop, out)


def _node_included_for_scope(node: dict[str, Any], target_scope: str) -> bool:
    if node.get("x-zgs-authoring-only", False):
        return False
    scope = node.get("x-zgs-scope", "shared")
    return scope == "shared" or scope == target_scope


def _filter_for_scope(node: dict[str, Any], value: Any, target_scope: str) -> Any:
    ntype = node.get("type")
    if ntype == "object" and isinstance(value, dict):
        filtered: dict[str, Any] = {}
        for prop_name, prop_schema in node.get("properties", {}).items():
            if prop_name in value and _node_included_for_scope(prop_schema, target_scope):
                filtered[prop_name] = _filter_for_scope(prop_schema, value[prop_name], target_scope)
        return filtered
    if ntype == "array" and isinstance(value, list):
        item_schema = node["items"]
        return [_filter_for_scope(item_schema, item, target_scope) for item in value]
    return value


def _validate_references(schema: dict[str, Any], compiled: dict[str, Any]) -> None:
    root_props = schema["properties"]
    pk_sets: dict[tuple[str, str], set[str]] = {}
    for table_name, table_schema in root_props.items():
        pks = _get_primary_keys(table_schema["items"])
        if len(pks) == 1:
            pk_field = pks[0]
            pk_sets[(table_name, pk_field)] = {str(row[pk_field]) for row in compiled.get(table_name, [])}

    def check_rows(arr_schema: dict[str, Any], rows: list[dict[str, Any]], path: str) -> None:
        props = arr_schema["items"].get("properties", {})
        for idx, row in enumerate(rows):
            for prop_name, prop_schema in props.items():
                if prop_schema.get("type") == "array":
                    if prop_name in row:
                        check_rows(prop_schema, row[prop_name], f"{path}[{idx}].{prop_name}")
                    continue
                ref = prop_schema.get("x-zgs-ref")
                if not ref:
                    continue
                val = row.get(prop_name, "")
                if val == "":
                    continue
                parts = ref.lstrip("#/").split("/")
                if len(parts) != 5 or parts[0] != "properties" or parts[2] != "items" or parts[3] != "properties":
                    raise ConfigCompileError(f"Unsupported x-zgs-ref pointer {ref!r} at {path}.{prop_name}")
                target_key = (parts[1], parts[4])
                if target_key not in pk_sets:
                    raise ConfigCompileError(f"Reference target {ref!r} not found in schema")
                if str(val) not in pk_sets[target_key]:
                    raise ConfigCompileError(
                        f"Broken reference {val!r} at {path}[{idx}].{prop_name} -> {ref}"
                    )

    for table_name, table_schema in root_props.items():
        check_rows(table_schema, compiled.get(table_name, []), table_name)


def _check_no_orphan_children(arr_schema: dict[str, Any], valid_parent_ids: set[str], get_sheet_rows) -> None:
    for prop_schema in arr_schema["items"].get("properties", {}).values():
        if prop_schema.get("type") != "array":
            continue
        child_sheet = str(prop_schema["x-zgs-sheet"])
        parent_key = prop_schema.get("x-zgs-parent-key")
        child_rows = get_sheet_rows(child_sheet, prop_schema["items"], parent_key)
        child_ids: set[str] = set()
        child_pks = _get_primary_keys(prop_schema["items"])
        for p_id, row_num, rdict in child_rows:
            if p_id not in valid_parent_ids:
                raise ConfigCompileError(
                    f"Orphan child row in {child_sheet} row {row_num}: unknown parent {p_id!r}"
                )
            if len(child_pks) == 1 and child_pks[0] in rdict:
                child_ids.add(str(rdict[child_pks[0]]))
        _check_no_orphan_children(prop_schema, child_ids, get_sheet_rows)


def resolve_project_root_for_profile(profile_path: Path, profile: dict[str, Any]) -> Path:
    """Resolve base root for relative paths declared in config-project.json."""
    config_sets = profile.get("configSets", [])
    if not isinstance(config_sets, list) or not config_sets:
        return profile_path.parent
    first_schema = str(config_sets[0].get("schema", "")).replace("\\", "/")
    candidate = profile_path.resolve().parent
    for _ in range(8):
        if first_schema and (candidate / first_schema).is_file():
            return candidate
        if candidate.parent == candidate:
            break
        candidate = candidate.parent
    return profile_path.resolve().parent


def compile_config_set(
    project_root: Path,
    config_set: dict[str, Any],
    *,
    tool_version: str = TOOL_VERSION,
) -> dict[str, Any]:
    config_set_id = str(config_set["configSetId"])
    schema_rel = str(config_set["schema"]).replace("\\", "/")
    if not _is_safe_relative_path(schema_rel):
        raise ConfigCompileError(f"Unsafe schema relative path: {schema_rel!r}")
    schema_abs = project_root / schema_rel
    if not schema_abs.is_file():
        raise ConfigCompileError(f"Missing schema file: {schema_rel}")

    schema_raw = schema_abs.read_bytes()
    schema_lf = schema_raw.replace(b"\r\n", b"\n")
    schema = _load_json_bytes(schema_lf, schema_rel)
    if not isinstance(schema, dict):
        raise ConfigCompileError(f"Schema root must be an object: {schema_rel}")

    schema_id = str(schema["$id"])
    schema_version = int(schema["x-zgs-schema-version"])
    schema_canonical = canonical_bytes(schema)
    schema_hash = sha256_bytes(schema_canonical)

    root_props: dict[str, Any] = schema["properties"]
    declared_tables: list[str] = []
    for wb in config_set["workbooks"]:
        declared_tables.extend(wb["tables"])
    if sorted(declared_tables) != sorted(root_props.keys()) or len(declared_tables) != len(set(declared_tables)):
        raise ConfigCompileError(
            f"Workbook table ownership mismatch for {config_set_id}: "
            f"declared={sorted(declared_tables)} schema={sorted(root_props.keys())}"
        )

    all_sheets: dict[str, tuple[str, list[tuple[int, dict[int, str]]]]] = {}
    base_hashes: set[str] = set()

    for wb in config_set["workbooks"]:
        wb_rel = str(wb["path"]).replace("\\", "/")
        if not _is_safe_relative_path(wb_rel):
            raise ConfigCompileError(f"Unsafe workbook relative path: {wb_rel!r}")
        wb_abs = project_root / wb_rel
        meta, sheets = read_xlsx_workbook(wb_abs, wb_rel)

        expected_meta = {
            "schemaId": schema_id,
            "schemaVersion": str(schema_version),
            "schemaHash": schema_hash,
            "configSetId": config_set_id,
        }
        for mk, mv in expected_meta.items():
            actual_mv = meta.get(mk)
            if actual_mv != mv:
                raise ConfigCompileError(
                    f"Workbook {wb_rel} _zgs_meta.{mk} mismatch: expected {mv!r}, got {actual_mv!r}"
                )
        wb_base = meta.get("workbookBaseHash", "")
        if not SHA256_RE.match(wb_base):
            raise ConfigCompileError(f"Workbook {wb_rel} has invalid workbookBaseHash: {wb_base!r}")
        base_hashes.add(wb_base)

        expected_wb_sheets: list[str] = []
        for root_tbl in wb["tables"]:
            _collect_expected_sheets(root_props[root_tbl], expected_wb_sheets)
        for sh_name in expected_wb_sheets:
            if sh_name not in sheets:
                raise ConfigCompileError(f"Workbook {wb_rel} is missing required sheet {sh_name!r}")
            if sh_name in all_sheets:
                raise ConfigCompileError(f"Duplicate data sheet {sh_name!r} across workbooks")
            all_sheets[sh_name] = (wb_rel, sheets[sh_name])

        extra_sheets = [
            s for s in sheets if s not in INTERNAL_SHEETS and s not in set(expected_wb_sheets)
        ]
        if extra_sheets:
            raise ConfigCompileError(f"Workbook {wb_rel} has undeclared sheets: {extra_sheets}")

    if len(base_hashes) != 1:
        raise ConfigCompileError(
            f"Workbooks in {config_set_id} do not share one workbookBaseHash: {sorted(base_hashes)}"
        )

    parsed_sheet_cache: dict[str, list[tuple[str | None, int, dict[str, Any]]]] = {}

    def get_sheet_rows(
        sheet_name: str, item_schema: dict[str, Any], parent_key: str | None
    ) -> list[tuple[str | None, int, dict[str, Any]]]:
        if sheet_name in parsed_sheet_cache:
            return parsed_sheet_cache[sheet_name]

        wb_rel, raw_rows = all_sheets[sheet_name]
        if len(raw_rows) < 2:
            raise ConfigCompileError(f"Sheet {wb_rel}:{sheet_name} needs machine header and title rows")

        props: dict[str, Any] = item_schema["properties"]
        expected_headers = ([parent_key] if parent_key else []) + [
            k for k, v in props.items() if v.get("type") != "array"
        ]
        hdr_cells = raw_rows[0][1]
        actual_headers = [hdr_cells.get(i, "") for i in range(len(expected_headers))]
        extra_header_cols = [
            (col_idx, text)
            for col_idx, text in hdr_cells.items()
            if col_idx >= len(expected_headers) and text != ""
        ]
        if actual_headers != expected_headers or extra_header_cols:
            raise ConfigCompileError(
                f"Header mismatch in {wb_rel}:{sheet_name}: "
                f"expected={expected_headers} actual={actual_headers} extra={extra_header_cols}"
            )

        rows_out: list[tuple[str | None, int, dict[str, Any]]] = []
        for row_num, cells in raw_rows[2:]:
            for col_idx, text in cells.items():
                if col_idx >= len(expected_headers) and text != "":
                    raise ConfigCompileError(
                        f"Data outside declared columns in {wb_rel}:{sheet_name}!{row_num}:{col_idx + 1}"
                    )
            vals = [cells.get(i, "") for i in range(len(expected_headers))]
            if all(v == "" for v in vals):
                continue

            p_id: str | None = None
            row_dict: dict[str, Any] = {}
            for idx, header in enumerate(expected_headers):
                raw_val = vals[idx]
                loc = f"{wb_rel}:{sheet_name}!{row_num}:{idx + 1}"
                if parent_key is not None and idx == 0:
                    if raw_val == "":
                        raise ConfigCompileError(f"Missing parent key {parent_key!r} at {loc}")
                    p_id = raw_val
                    continue
                if raw_val != "":
                    row_dict[header] = _parse_cell_value(raw_val, props[header], loc)
            rows_out.append((p_id, row_num, row_dict))

        parsed_sheet_cache[sheet_name] = rows_out
        return rows_out

    def build_array(
        arr_schema: dict[str, Any],
        parent_filter: str | None = None,
        preset_map: dict[str, dict[str, Any]] | None = None,
        preset_ref_field: str | None = None,
    ) -> list[dict[str, Any]]:
        sheet_name = str(arr_schema["x-zgs-sheet"])
        item_schema = arr_schema["items"]
        parent_key = arr_schema.get("x-zgs-parent-key")
        order_field = arr_schema.get("x-zgs-order-field")
        pks = _get_primary_keys(item_schema)
        if not pks:
            raise ConfigCompileError(f"Table {sheet_name} has no x-zgs-primary-key column")

        rows = get_sheet_rows(sheet_name, item_schema, parent_key)
        if parent_filter is not None:
            rows = [r for r in rows if r[0] == parent_filter]

        required_fields = set(item_schema.get("required", []))
        seen_pks: set[tuple[Any, ...]] = set()
        out_rows: list[dict[str, Any]] = []

        for _, row_num, rdict in rows:
            obj: dict[str, Any] = {}
            preset_row: dict[str, Any] | None = None
            if preset_map is not None and preset_ref_field and preset_ref_field in rdict:
                ref_id = str(rdict[preset_ref_field])
                if ref_id not in preset_map:
                    raise ConfigCompileError(f"Unknown preset {ref_id!r} in {sheet_name} row {row_num}")
                preset_row = preset_map[ref_id]

            row_pk_single = rdict.get(pks[0]) if len(pks) == 1 else None
            for prop_name, prop_schema in item_schema["properties"].items():
                pt = prop_schema["type"]
                if pt == "array":
                    if row_pk_single is None:
                        raise ConfigCompileError(
                            f"Parent row missing primary key {pks[0]!r} in {sheet_name} row {row_num}"
                        )
                    children = build_array(prop_schema, parent_filter=str(row_pk_single))
                    if prop_name in required_fields or children:
                        if "minItems" in prop_schema and len(children) < int(prop_schema["minItems"]):
                            raise ConfigCompileError(
                                f"Too few child items in {sheet_name}.{prop_name} row {row_num}"
                            )
                        if "maxItems" in prop_schema and len(children) > int(prop_schema["maxItems"]):
                            raise ConfigCompileError(
                                f"Too many child items in {sheet_name}.{prop_name} row {row_num}"
                            )
                        obj[prop_name] = children
                else:
                    if prop_name in rdict:
                        obj[prop_name] = rdict[prop_name]
                    elif preset_row is not None and prop_name in preset_row:
                        obj[prop_name] = preset_row[prop_name]
                    elif "default" in prop_schema:
                        default_val = prop_schema["default"]
                        if pt == "number" and prop_schema.get("x-zgs-number-type") == "float32":
                            obj[prop_name] = Float32Value(float(default_val))
                        else:
                            obj[prop_name] = default_val
                    elif prop_name in required_fields:
                        if pt == "string":
                            obj[prop_name] = ""
                        else:
                            raise ConfigCompileError(
                                f"Missing required field {sheet_name}.{prop_name} at row {row_num}"
                            )

            pk_tuple = tuple(obj.get(pk) for pk in pks)
            if any(v is None or v == "" for v in pk_tuple):
                raise ConfigCompileError(f"Empty primary key {pk_tuple!r} in {sheet_name} row {row_num}")
            if pk_tuple in seen_pks:
                raise ConfigCompileError(f"Duplicate primary key {pk_tuple!r} in {sheet_name} row {row_num}")
            seen_pks.add(pk_tuple)
            out_rows.append(obj)

        if order_field:
            out_rows.sort(key=lambda r: (int(r[order_field]), *(str(r[pk]) for pk in pks)))
        else:
            out_rows.sort(key=lambda r: tuple(str(r[pk]) for pk in pks))

        if parent_filter is None:
            valid_parent_ids = {str(r[pks[0]]) for r in out_rows} if len(pks) == 1 else set()
            _check_no_orphan_children(arr_schema, valid_parent_ids, get_sheet_rows)

        return out_rows

    compiled_root: dict[str, Any] = {}
    for prop_name, prop_schema in root_props.items():
        preset_map: dict[str, dict[str, Any]] | None = None
        preset_ref_field = prop_schema.get("x-zgs-preset-ref-field")
        preset_src = prop_schema.get("x-zgs-preset-source")
        if preset_src and isinstance(preset_src, str) and preset_src.startswith("#/properties/"):
            src_table = preset_src.split("/")[-1]
            if src_table not in compiled_root:
                raise ConfigCompileError(
                    f"Preset source table {src_table!r} must be compiled before {prop_name!r}"
                )
            src_pks = _get_primary_keys(root_props[src_table]["items"])
            preset_map = {str(r[src_pks[0]]): r for r in compiled_root[src_table]}
        compiled_root[prop_name] = build_array(
            prop_schema, preset_map=preset_map, preset_ref_field=preset_ref_field
        )

    _validate_references(schema, compiled_root)

    targets_out: list[dict[str, Any]] = []
    for target in config_set["targets"]:
        scope = str(target["scope"])
        if scope not in VALID_SCOPES:
            raise ConfigCompileError(f"Unsupported target scope: {scope!r}")
        json_rel = str(target["json"]).replace("\\", "/")
        manifest_rel = str(target["manifest"]).replace("\\", "/")
        if not _is_safe_relative_path(json_rel) or not _is_safe_relative_path(manifest_rel):
            raise ConfigCompileError(f"Unsafe target path in {config_set_id}: {json_rel!r}, {manifest_rel!r}")
        scoped_data = _filter_for_scope(schema, compiled_root, scope)
        art_bytes = canonical_bytes(scoped_data)
        # Exact Unity config-pipeline@2.5/2.7 ConfigArtifactGenerator semantics:
        # sourceHash == baseSourceHash == artifactHash == sha256(CanonicalJson(scoped_root))
        canonical_hash = sha256_bytes(art_bytes)
        manifest = {
            "formatVersion": 1,
            "configSetId": config_set_id,
            "schemaId": schema_id,
            "schemaVersion": schema_version,
            "toolVersion": tool_version,
            "schemaHash": schema_hash,
            "baseSourceHash": canonical_hash,
            "sourceHash": canonical_hash,
            "artifactHash": canonical_hash,
            "artifactPath": json_rel,
            "targetScope": scope,
        }
        targets_out.append(
            {
                "scope": scope,
                "jsonRel": json_rel,
                "manifestRel": manifest_rel,
                "artifactBytes": art_bytes,
                "manifestBytes": canonical_bytes(manifest),
                "manifest": manifest,
                "rootKeys": len(scoped_data),
            }
        )

    return {
        "configSetId": config_set_id,
        "schemaRel": schema_rel,
        "schemaId": schema_id,
        "schemaVersion": schema_version,
        "schemaHash": schema_hash,
        "targets": targets_out,
    }


def compile_project(
    profile_path: Path,
    *,
    project_root: Path | None = None,
    out_dir: Path | None = None,
    config_set_filter: str | None = None,
    tool_version: str = TOOL_VERSION,
    write_files: bool = True,
) -> list[dict[str, Any]]:
    profile_abs = profile_path.resolve()
    if not profile_abs.is_file():
        raise ConfigCompileError(f"Missing config-project.json: {profile_abs}")
    profile = _load_json_bytes(profile_abs.read_bytes().replace(b"\r\n", b"\n"), str(profile_abs))
    if not isinstance(profile, dict) or profile.get("formatVersion") != 1:
        raise ConfigCompileError(f"config-project.json must have formatVersion == 1: {profile_abs}")
    config_sets = profile.get("configSets")
    if not isinstance(config_sets, list) or not config_sets:
        raise ConfigCompileError(f"config-project.json has no configSets: {profile_abs}")

    if config_set_filter:
        config_sets = [cs for cs in config_sets if cs.get("configSetId") == config_set_filter]
        if not config_sets:
            raise ConfigCompileError(f"Config set not found: {config_set_filter}")

    resolved_root = project_root.resolve() if project_root else resolve_project_root_for_profile(profile_abs, profile)
    output_base = out_dir.resolve() if out_dir else resolved_root

    results: list[dict[str, Any]] = []
    for cs in config_sets:
        built = compile_config_set(resolved_root, cs, tool_version=tool_version)
        if write_files:
            for tgt in built["targets"]:
                json_abs = output_base / tgt["jsonRel"]
                man_abs = output_base / tgt["manifestRel"]
                json_abs.parent.mkdir(parents=True, exist_ok=True)
                man_abs.parent.mkdir(parents=True, exist_ok=True)
                json_abs.write_bytes(tgt["artifactBytes"])
                man_abs.write_bytes(tgt["manifestBytes"])
        results.append(built)
    return results


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, required=True, help="Path to formatVersion 1 config-project.json.")
    parser.add_argument("--project-root", type=Path, default=None, help="Optional base root for relative profile paths.")
    parser.add_argument("--out-dir", type=Path, default=None, help="Output directory (defaults to project root).")
    parser.add_argument("--config-set", default=None, help="Optional single configSetId to compile.")
    parser.add_argument("--tool-version", default=TOOL_VERSION, help="Override Manifest v1 toolVersion string.")
    parser.add_argument("--check", action="store_true", help="Verify existing artifacts under --out-dir/root without writing.")
    args = parser.parse_args(argv)

    try:
        built_sets = compile_project(
            args.project,
            project_root=args.project_root,
            out_dir=args.out_dir,
            config_set_filter=args.config_set,
            tool_version=args.tool_version,
            write_files=not args.check,
        )
        if args.check:
            profile = _load_json_bytes(args.project.read_bytes().replace(b"\r\n", b"\n"), str(args.project))
            base = args.out_dir.resolve() if args.out_dir else (
                args.project_root.resolve() if args.project_root else resolve_project_root_for_profile(args.project, profile)
            )
            errors: list[str] = []
            for built in built_sets:
                for tgt in built["targets"]:
                    j_path = base / tgt["jsonRel"]
                    m_path = base / tgt["manifestRel"]
                    if not j_path.is_file() or j_path.read_bytes() != tgt["artifactBytes"]:
                        errors.append(f"{tgt['jsonRel']}: missing or byte mismatch")
                    if not m_path.is_file() or m_path.read_bytes() != tgt["manifestBytes"]:
                        errors.append(f"{tgt['manifestRel']}: missing or byte mismatch")
            if errors:
                for err in errors:
                    print(f"CONFIG_COMPILE_CHECK_FAIL: {err}", file=sys.stderr)
                return 1
        summary = [
            {
                "configSetId": tgt["manifest"]["configSetId"],
                "schemaId": tgt["manifest"]["schemaId"],
                "schemaVersion": tgt["manifest"]["schemaVersion"],
                "schemaHash": tgt["manifest"]["schemaHash"],
                "sourceHash": tgt["manifest"]["sourceHash"],
                "artifactHash": tgt["manifest"]["artifactHash"],
                "artifactPath": tgt["manifest"]["artifactPath"],
                "bytes": len(tgt["artifactBytes"]),
            }
            for built in built_sets
            for tgt in built["targets"]
        ]
        print(json.dumps({"ok": True, "targets": summary}, ensure_ascii=False, indent=2))
        return 0
    except ConfigCompileError as exc:
        print(f"CONFIG_COMPILE_ERROR: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
