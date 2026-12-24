"""Manage a single persistent local Unity DevHost and reversible consumer overrides."""
from __future__ import annotations

import argparse
import base64
import contextlib
import datetime
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import sys
import time
import uuid

from create_test_project import LANES, PREFIX, select_packages
from unity_baseline import (
    EDITOR_VERSION,
    TEST_FRAMEWORK_VERSION,
    require_supported_editor,
    unity_version,
)

HOST_MARKER = ".ze-dev-host.json"
HOST_LOCK_FILE = ".ze-dev-host.lock"
MANAGED_BY = "Tools/Packages/dev_host.py"
OVERRIDE_RECEIPT_REL = Path("UserSettings") / "ze-local-override.json"
LEGACY_OVERRIDE_RECEIPT_REL = Path("Temp") / "ze-local-override.json"
OVERRIDE_LOCK_REL = Path("UserSettings") / ".ze-local-override.lock"
DEFAULT_PIPELINE_VERSION = "1.0.1"
DEFAULT_PIPELINE_VERSION_6000_7 = "1.1.0"
TEST_FRAMEWORK_VERSION_6000_6 = "1.8.0"
TEST_FRAMEWORK_VERSION_6000_7 = TEST_FRAMEWORK_VERSION
PIPELINE_PORT_REL = Path("Library") / "Pipeline" / ".unity-pipeline-port"
LIVE_PORT_FRESH_SECONDS = 120.0
_AUTO_VERSION = object()
SCHEMA_VERSION = 1
_WIN_REPARSE_ATTR = 0x400
_SEMVER_RE = re.compile(r"^(\d+)\.(\d+)(?:\.(\d+))?")


def _sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _is_link_or_reparse(path: Path) -> bool:
    try:
        info = path.lstat()
    except FileNotFoundError:
        return False
    return stat.S_ISLNK(info.st_mode) or bool(getattr(info, "st_file_attributes", 0) & _WIN_REPARSE_ATTR)


def _assert_not_link(path: Path, label: str = "path") -> None:
    if _is_link_or_reparse(path):
        raise ValueError(f"Refusing linked/reparse {label}: {path}")


def _assert_confined_path(base: Path, target: Path, *, label: str = "path") -> Path:
    """Reject symlinks/junctions along target relative to base and verify containment."""
    _assert_not_link(base, "root")
    resolved_base = base.resolve()
    rel = target.relative_to(base) if target.is_relative_to(base) else None
    if rel is None:
        raise ValueError(f"Managed {label} escapes root {base}: {target}")
    current = base
    for part in rel.parts:
        current = current / part
        _assert_not_link(current, label)
    resolved_target = target.resolve(strict=False)
    if not resolved_target.is_relative_to(resolved_base):
        raise ValueError(f"Resolved {label} escapes root {resolved_base}: {resolved_target}")
    return resolved_target


@contextlib.contextmanager
def _exclusive_lock(base: Path, lock_rel: Path):
    """Acquire a non-blocking exclusive per-project lock file confined under base."""
    lock_path = base / lock_rel
    _assert_confined_path(base, lock_path, label="lock")
    lock_path.parent.mkdir(parents=True, exist_ok=True)
    _assert_confined_path(base, lock_path.parent, label="lock directory")
    _assert_not_link(lock_path, "lock")
    flags = os.O_CREAT | os.O_RDWR
    if hasattr(os, "O_NOFOLLOW"):
        flags |= os.O_NOFOLLOW
    fd = os.open(str(lock_path), flags, 0o600)
    locked = False
    try:
        if os.name == "nt":
            import msvcrt

            os.lseek(fd, 0, os.SEEK_SET)
            try:
                msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
                locked = True
            except OSError as exc:
                raise ValueError(f"Another dev_host operation holds the lock: {lock_path}") from exc
        else:
            import fcntl

            try:
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                locked = True
            except OSError as exc:
                raise ValueError(f"Another dev_host operation holds the lock: {lock_path}") from exc
        yield lock_path
    finally:
        if locked:
            try:
                if os.name == "nt":
                    import msvcrt

                    os.lseek(fd, 0, os.SEEK_SET)
                    msvcrt.locking(fd, msvcrt.LK_UNLCK, 1)
                else:
                    import fcntl

                    fcntl.flock(fd, fcntl.LOCK_UN)
            except OSError:
                pass
        os.close(fd)


def _atomic_write_bytes(base: Path, path: Path, data: bytes) -> None:
    _assert_confined_path(base, path, label="target file")
    path.parent.mkdir(parents=True, exist_ok=True)
    _assert_confined_path(base, path.parent, label="target directory")
    _assert_not_link(path, "target file")
    tmp = path.with_name(f".{path.name}.ze-{uuid.uuid4().hex}")
    try:
        flags = os.O_CREAT | os.O_EXCL | os.O_WRONLY
        if hasattr(os, "O_BINARY"):
            flags |= os.O_BINARY
        fd = os.open(str(tmp), flags, 0o644)
        try:
            os.write(fd, data)
            os.fsync(fd)
        finally:
            os.close(fd)
        os.replace(tmp, path)
    finally:
        if tmp.exists():
            tmp.unlink()


def _encode_json(payload: dict) -> bytes:
    return (json.dumps(payload, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def _atomic_write_json(base: Path, path: Path, payload: dict) -> tuple[bool, bytes]:
    encoded = _encode_json(payload)
    _assert_confined_path(base, path, label="json file")
    if path.is_file() and path.read_bytes() == encoded:
        return False, encoded
    _atomic_write_bytes(base, path, encoded)
    return True, encoded


def _file_uri(target_dir: Path, packages_dir: Path) -> str:
    target = target_dir.resolve()
    base = packages_dir.resolve()
    try:
        rel = os.path.relpath(target, base)
        return "file:" + Path(rel).as_posix()
    except ValueError:
        return "file:" + target.as_posix()


def _load_source_manifests(root: Path) -> dict[str, dict]:
    _assert_not_link(root, "source repository")
    resolved_root = root.resolve()
    manifests: dict[str, dict] = {}
    for path in sorted(root.glob("com.zerogamestudio.*/package.json")):
        pkg_dir = path.parent
        _assert_not_link(pkg_dir, f"source package {pkg_dir.name}")
        _assert_not_link(path, f"package manifest {pkg_dir.name}")
        if not pkg_dir.resolve().is_relative_to(resolved_root):
            raise ValueError(f"Source package escapes repository root: {pkg_dir}")
        manifests[pkg_dir.name] = json.loads(path.read_text(encoding="utf-8-sig"))
    if not manifests:
        raise ValueError(f"No ZeroEngine packages found under: {root}")
    return manifests


def _compute_compatible_packages(manifests: dict[str, dict], editor_version: str) -> tuple[set[str], dict[str, str]]:
    require_supported_editor(editor_version)
    target = unity_version(editor_version)
    compatible = {
        name for name, manifest in manifests.items()
        if "unity" not in manifest or unity_version(manifest["unity"]) <= target
    }
    excluded = {
        name: "requires Unity " + manifest["unity"]
        for name, manifest in manifests.items()
        if name not in compatible
    }
    while True:
        removed = {}
        for name in sorted(compatible):
            for dependency in manifests[name].get("dependencies", {}):
                if dependency.startswith("com.zerogamestudio.") and dependency not in compatible:
                    removed[name] = "requires unavailable sibling " + dependency
                    break
        if not removed:
            break
        compatible.difference_update(removed)
        excluded.update(removed)
    return compatible, excluded


def _select_explicit_packages(manifests: dict[str, dict], requested: list[str], editor_version: str):
    compatible, excluded = _compute_compatible_packages(manifests, editor_version)
    missing = [name for name in requested if name not in manifests]
    if missing:
        raise ValueError("Unknown ZeroEngine packages: " + ", ".join(sorted(missing)))
    selected = set(requested)
    pending = list(requested)
    while pending:
        current = pending.pop()
        for dep in manifests[current].get("dependencies", {}):
            if dep in manifests and dep not in selected:
                selected.add(dep)
                pending.append(dep)
    incompatible = sorted(name for name in selected if name not in compatible)
    if incompatible:
        reasons = ", ".join(f"{name} ({excluded.get(name, 'incompatible')})" for name in incompatible)
        raise ValueError(f"Selected package closure incompatible with Unity {editor_version}: {reasons}")
    return sorted(selected), excluded


def _parse_semver(value: object) -> tuple[int, int, int] | None:
    if not isinstance(value, str):
        return None
    m = _SEMVER_RE.match(value.strip())
    if not m:
        return None
    return tuple(int(part or 0) for part in m.groups())


def _default_host_package_versions(editor_version: str) -> tuple[str, str]:
    if unity_version(editor_version) >= (6000, 7, 0):
        return DEFAULT_PIPELINE_VERSION_6000_7, TEST_FRAMEWORK_VERSION_6000_7
    return DEFAULT_PIPELINE_VERSION, TEST_FRAMEWORK_VERSION_6000_6


def _detect_host_manifest_versions(host: Path) -> tuple[str | None, str | None]:
    manifest_path = host / "Packages" / "manifest.json"
    if not manifest_path.is_file() or _is_link_or_reparse(manifest_path):
        return None, None
    try:
        deps = json.loads(manifest_path.read_text(encoding="utf-8-sig")).get("dependencies", {})
    except (OSError, ValueError):
        return None, None
    if not isinstance(deps, dict):
        return None, None
    pipe = deps.get("com.unity.pipeline") if _parse_semver(deps.get("com.unity.pipeline")) else None
    tf = deps.get("com.unity.test-framework") if _parse_semver(deps.get("com.unity.test-framework")) else None
    return pipe, tf


def _pick_higher_version(default_ver: str, existing_ver: str | None) -> str:
    if existing_ver and (_parse_semver(existing_ver) or (0, 0, 0)) >= (_parse_semver(default_ver) or (0, 0, 0)):
        return existing_ver
    return default_ver


def _live_editor_pid(host: Path, *, now: float | None = None) -> int | None:
    port_path = host / PIPELINE_PORT_REL
    if not port_path.is_file() or _is_link_or_reparse(port_path):
        return None
    try:
        desc = json.loads(port_path.read_text(encoding="utf-8-sig"))
        pid = desc.get("pid") if isinstance(desc, dict) else None
        hb_raw = desc.get("lastHeartbeat") if isinstance(desc, dict) else None
        if type(pid) is not int or pid <= 0 or not isinstance(hb_raw, str):
            return None
        hb = datetime.datetime.fromisoformat(hb_raw.replace("Z", "+00:00"))
        if hb.tzinfo is None:
            return None
        now_ts = time.time() if now is None else now
        if -5.0 <= now_ts - hb.timestamp() <= LIVE_PORT_FRESH_SECONDS:
            return pid
    except (OSError, ValueError, TypeError):
        return None
    return None


def _ensure_both_input_backends(host: Path) -> bool:
    ps_path = host / "ProjectSettings" / "ProjectSettings.asset"
    if not ps_path.is_file() or _is_link_or_reparse(ps_path):
        return False
    _assert_confined_path(host, ps_path, label="ProjectSettings.asset")
    raw = ps_path.read_bytes()
    updated = re.sub(rb"(?m)^(\s*activeInputHandler:\s*)0(\r?)$", rb"\g<1>2\g<2>", raw, count=1)
    if updated == raw:
        return False
    _atomic_write_bytes(host, ps_path, updated)
    return True


def _detect_host_editor_version(host: Path) -> str | None:
    pv = host / "ProjectSettings" / "ProjectVersion.txt"
    if not pv.exists():
        return None
    _assert_not_link(pv, "ProjectVersion.txt")
    if not pv.is_file():
        raise ValueError(f"Host ProjectVersion.txt is not a regular file: {pv}")
    for line in pv.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        stripped = line.strip()
        if stripped.startswith("m_EditorVersion:"):
            version = stripped.split(":", 1)[1].strip()
            unity_version(version)
            return version
    raise ValueError(f"Unparseable m_EditorVersion in host ProjectVersion.txt: {pv}")


def _compute_package_graph_hashes(root: Path, selected: list[str], manifest_bytes: bytes) -> tuple[dict[str, str], str]:
    pkg_hashes: dict[str, str] = {}
    graph = hashlib.sha256()
    graph.update(b"manifest\x00" + _sha256_bytes(manifest_bytes).encode("ascii") + b"\n")
    for name in sorted(selected):
        pj = root / name / "package.json"
        _assert_not_link(pj, f"package manifest {name}")
        digest = _sha256_bytes(pj.read_bytes())
        pkg_hashes[name] = digest
        graph.update(f"pkg:{name}\x00{digest}\n".encode("utf-8"))
    return pkg_hashes, graph.hexdigest()


def _validate_host_lockfile(host: Path, linked_targets: dict[str, Path], manifest_deps: dict[str, str]) -> list[str]:
    """Validate Packages/packages-lock.json when present: reject corrupt JSON, null entries, stale URIs or child deps."""
    lock_path = host / "Packages" / "packages-lock.json"
    if not lock_path.exists():
        return []
    if _is_link_or_reparse(lock_path) or not lock_path.is_file():
        return ["lock-invalid-link"]
    try:
        doc = json.loads(lock_path.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError):
        return ["lock-invalid-json"]
    if not isinstance(doc, dict) or not isinstance(doc.get("dependencies"), dict):
        return ["lock-missing-dependencies"]
    lock_deps = doc["dependencies"]
    issues: list[str] = []
    for key, entry in sorted(lock_deps.items()):
        if not isinstance(entry, dict):
            issues.append(f"lock-null-or-malformed:{key}")
    for name, pkg_dir in sorted(linked_targets.items()):
        entry = lock_deps.get(name)
        if not isinstance(entry, dict):
            issues.append(f"lock-missing-linked:{name}")
            continue
        expected_uri = manifest_deps.get(name)
        if isinstance(expected_uri, str) and expected_uri.startswith("file:"):
            if entry.get("version") != expected_uri:
                issues.append(f"lock-stale-uri:{name}")
        pj = pkg_dir / "package.json"
        if not pj.is_file():
            continue
        try:
            src_manifest = json.loads(pj.read_text(encoding="utf-8-sig"))
        except (OSError, ValueError):
            issues.append(f"source-manifest-unreadable:{name}")
            continue
        src_deps = src_manifest.get("dependencies")
        expected_deps = dict(src_deps) if isinstance(src_deps, dict) else {}
        entry_deps_raw = entry.get("dependencies")
        actual_deps = dict(entry_deps_raw) if isinstance(entry_deps_raw, dict) else {}
        if expected_deps != actual_deps:
            issues.append(f"lock-stale-pkg-deps:{name}")
    return issues


def default_host_path(root: Path) -> Path:
    env_host = os.environ.get("ZE_DEV_HOST", "").strip()
    if env_host:
        return Path(env_host)
    unity_projects = Path("D:/unity/projects")
    if unity_projects.is_dir():
        return unity_projects / "ZE_DevHost"
    return root.resolve().parent / "ZE_DevHost"


def _validate_existing_host(host: Path, root: Path, *, rebind: bool, ignore_lock: bool = False) -> dict | None:
    marker_path = host / HOST_MARKER
    if not host.exists():
        return None
    _assert_not_link(host, "DevHost directory")
    entries = [p.name for p in host.iterdir() if not (ignore_lock and p.name == HOST_LOCK_FILE)]
    if not entries:
        return None
    if not marker_path.is_file() or _is_link_or_reparse(marker_path):
        raise ValueError(
            f"Refusing to modify an existing non-ZE_DevHost directory (missing {HOST_MARKER}): {host}"
        )
    existing_marker = json.loads(marker_path.read_text(encoding="utf-8-sig"))
    if existing_marker.get("schemaVersion") != SCHEMA_VERSION:
        raise ValueError(f"Unsupported {HOST_MARKER} schemaVersion in: {host}")
    if existing_marker.get("managedBy") != MANAGED_BY:
        raise ValueError(f"Unmanaged {HOST_MARKER} owner in: {host}")
    prev_source = existing_marker.get("sourceRoot")
    if prev_source and Path(prev_source).resolve() != root.resolve():
        if not rebind:
            raise ValueError(
                f"ZE_DevHost is bound to another source checkout ({prev_source}); "
                "ensure no test/Editor job is using it and pass --rebind to switch, or pass a separate --host"
            )
        if live_pid := _live_editor_pid(host):
            raise ValueError(
                f"Active Unity Editor (PID {live_pid}) is running on {host}; "
                "refusing --rebind while open — pass a separate --host <ZE_DevHost_<topic>> for another worktree"
            )
    return existing_marker


def sync_dev_host(
    root: Path,
    host: Path,
    *,
    lane: str = "modular",
    packages: list[str] | None = None,
    editor_version: str | None = None,
    test_framework: str | None = None,
    pipeline_version: object = _AUTO_VERSION,
    rebind: bool = False,
) -> dict:
    """Create or update a persistent local Unity DevHost linking directly to ZE source packages."""
    _assert_not_link(root, "ZeroEngine source root")
    _assert_not_link(host, "DevHost path")
    root = root.resolve()
    host = host.resolve()
    if host == root or root.is_relative_to(host) or host.is_relative_to(root):
        raise ValueError("DevHost path must not overlap the ZeroEngine source repository")

    manifests = _load_source_manifests(root)
    # Pre-check before creating directory or acquiring lock so unmanaged dirs stay untouched.
    _validate_existing_host(host, root, rebind=rebind)
    host.mkdir(parents=True, exist_ok=True)

    with _exclusive_lock(host, Path(HOST_LOCK_FILE)):
        existing_marker = _validate_existing_host(host, root, rebind=rebind, ignore_lock=True)
        marker_path = host / HOST_MARKER
        if not marker_path.exists():
            # Publish recoverable initialization marker before creating child directories.
            _atomic_write_json(
                host,
                marker_path,
                {
                    "schemaVersion": SCHEMA_VERSION,
                    "managedBy": MANAGED_BY,
                    "sourceRoot": root.as_posix(),
                    "initializing": True,
                },
            )

        resolved_editor = (
            editor_version
            or _detect_host_editor_version(host)
            or os.environ.get("ZE_DEV_EDITOR_VERSION", "").strip()
            or EDITOR_VERSION
        )
        require_supported_editor(resolved_editor)

        if packages:
            selected, excluded = _select_explicit_packages(manifests, list(packages), resolved_editor)
            effective_lane = "custom"
            if (
                existing_marker
                and existing_marker.get("lane") == "modular"
                and (existing_marker.get("packageCount") or 0) > len(selected)
                and (live_pid := _live_editor_pid(host))
            ):
                raise ValueError(
                    f"Active Unity Editor (PID {live_pid}) is running on persistent modular host {host}; "
                    "pass a separate --host <ZE_DevHost_<topic>> instead of shrinking the live host"
                )
        else:
            selected, excluded = select_packages(manifests, lane, resolved_editor)
            effective_lane = lane
        if not selected:
            raise ValueError(
                f"No compatible ZeroEngine packages selected for lane '{effective_lane}' and Unity {resolved_editor}"
            )

        default_pipe, default_tf = _default_host_package_versions(resolved_editor)
        existing_pipe, existing_tf = _detect_host_manifest_versions(host)
        resolved_tf = test_framework or _pick_higher_version(default_tf, existing_tf)
        resolved_pipe = (
            _pick_higher_version(default_pipe, existing_pipe)
            if pipeline_version is _AUTO_VERSION
            else pipeline_version
        )

        for sub in ("Assets", "Packages", "ProjectSettings"):
            sub_dir = host / sub
            _assert_confined_path(host, sub_dir, label=f"{sub} directory")
            sub_dir.mkdir(parents=True, exist_ok=True)
            _assert_confined_path(host, sub_dir, label=f"{sub} directory")

        packages_dir = host / "Packages"
        dependencies: dict[str, str] = {"com.unity.test-framework": resolved_tf}
        if resolved_pipe:
            dependencies["com.unity.pipeline"] = str(resolved_pipe)
        needs_ui = (
            effective_lane in ("interaction", "interaction-network")
            or (PREFIX + ".interaction") in selected
            or (PREFIX + ".interaction.multiplayer") in selected
        )
        if needs_ui:
            dependencies["com.unity.ugui"] = "1.0.0"
            dependencies["com.unity.modules.ui"] = "1.0.0"

        for name in selected:
            dependencies[name] = _file_uri(root / name, packages_dir)

        testables = (
            [name for name in selected if name in (PREFIX + ".interaction", PREFIX + ".interaction.multiplayer")]
            if effective_lane == "interaction-network"
            else selected
        )
        manifest_payload = {"dependencies": dependencies, "testables": testables}
        manifest_changed, manifest_bytes = _atomic_write_json(host, packages_dir / "manifest.json", manifest_payload)

        pv_path = host / "ProjectSettings" / "ProjectVersion.txt"
        pv_text = f"m_EditorVersion: {resolved_editor}\n"
        _assert_confined_path(host, pv_path, label="ProjectVersion.txt")
        if not pv_path.is_file() or not pv_path.read_text(encoding="utf-8-sig", errors="replace").startswith(pv_text):
            _atomic_write_bytes(host, pv_path, pv_text.encode("utf-8"))
        _ensure_both_input_backends(host)

        pkg_manifest_hashes, pkg_graph_sha = _compute_package_graph_hashes(root, selected, manifest_bytes)
        selection_receipt = {
            "schemaVersion": SCHEMA_VERSION,
            "mode": "linked-dev-host",
            "sourceRoot": root.as_posix(),
            "editorVersion": resolved_editor,
            "lane": effective_lane,
            "selected": selected,
            "incompatible": excluded,
            "manifestSha256": _sha256_bytes(manifest_bytes),
            "packageManifestSha256": pkg_manifest_hashes,
            "packageGraphSha256": pkg_graph_sha,
        }
        _atomic_write_json(host, host / "package-selection.json", selection_receipt)

        host_marker = {
            "schemaVersion": SCHEMA_VERSION,
            "managedBy": MANAGED_BY,
            "sourceRoot": root.as_posix(),
            "editorVersion": resolved_editor,
            "lane": effective_lane,
            "packageCount": len(selected),
            "packageGraphSha256": pkg_graph_sha,
            "initializing": False,
        }
        _atomic_write_json(host, marker_path, host_marker)

        return {
            "status": "synced",
            "host": host.as_posix(),
            "sourceRoot": root.as_posix(),
            "editorVersion": resolved_editor,
            "lane": effective_lane,
            "selected": len(selected),
            "incompatible": excluded,
            "libraryWarm": (host / "Library").is_dir(),
            "manifestChanged": manifest_changed,
            "packageGraphSha256": pkg_graph_sha,
        }


def host_status(host: Path) -> dict:
    if _is_link_or_reparse(host):
        return {"status": "invalid-link", "host": str(host)}
    host = host.resolve()
    marker_path = host / HOST_MARKER
    if not host.exists():
        return {"status": "absent", "host": host.as_posix()}
    if not marker_path.is_file() or _is_link_or_reparse(marker_path):
        return {"status": "unmanaged", "host": host.as_posix()}
    marker = json.loads(marker_path.read_text(encoding="utf-8-sig"))
    if marker.get("schemaVersion") != SCHEMA_VERSION or marker.get("managedBy") != MANAGED_BY:
        return {"status": "unmanaged", "host": host.as_posix()}
    if marker.get("initializing"):
        return {
            "status": "interrupted-init",
            "host": host.as_posix(),
            "sourceRoot": marker.get("sourceRoot"),
        }

    manifest_path = host / "Packages" / "manifest.json"
    selection_path = host / "package-selection.json"
    source_root_str = marker.get("sourceRoot")
    source_root = Path(source_root_str).resolve() if source_root_str else None

    if not manifest_path.is_file() or _is_link_or_reparse(manifest_path):
        return {
            "status": "incomplete",
            "host": host.as_posix(),
            "sourceRoot": source_root_str,
            "linkedPackages": 0,
            "missingLinks": [],
            "wrongSourceLinks": [],
            "libraryWarm": (host / "Library").is_dir(),
        }

    manifest_bytes = manifest_path.read_bytes()
    deps = json.loads(manifest_bytes.decode("utf-8-sig")).get("dependencies", {})
    linked_names: list[str] = []
    linked_targets: dict[str, Path] = {}
    missing_links: list[str] = []
    wrong_source_links: list[str] = []
    for name, uri in deps.items():
        if name.startswith("com.zerogamestudio.") and isinstance(uri, str) and uri.startswith("file:"):
            linked_names.append(name)
            raw = uri[5:]
            resolved = Path(raw).resolve() if Path(raw).is_absolute() else (host / "Packages" / raw).resolve()
            if not (resolved / "package.json").is_file():
                missing_links.append(name)
            elif source_root is not None and not resolved.is_relative_to(source_root):
                wrong_source_links.append(name)
            else:
                linked_targets[name] = resolved

    selection_drift = False
    graph_drift = False
    drifted_packages: list[str] = []
    if selection_path.is_file() and not _is_link_or_reparse(selection_path):
        selection = json.loads(selection_path.read_text(encoding="utf-8-sig"))
        expected_ids = sorted(selection.get("selected", []))
        expected_hash = selection.get("manifestSha256")
        if sorted(linked_names) != expected_ids or (expected_hash and _sha256_bytes(manifest_bytes) != expected_hash):
            selection_drift = True
        expected_pkg_hashes = selection.get("packageManifestSha256")
        expected_graph_sha = selection.get("packageGraphSha256")
        if not missing_links and not wrong_source_links and source_root is not None:
            cur_pkg_hashes, cur_graph_sha = _compute_package_graph_hashes(source_root, sorted(linked_names), manifest_bytes)
            if isinstance(expected_pkg_hashes, dict):
                for pkg_name in sorted(set(expected_pkg_hashes) | set(cur_pkg_hashes)):
                    if expected_pkg_hashes.get(pkg_name) != cur_pkg_hashes.get(pkg_name):
                        drifted_packages.append(pkg_name)
                if drifted_packages:
                    graph_drift = True
            if expected_graph_sha and cur_graph_sha != expected_graph_sha:
                graph_drift = True
            elif expected_graph_sha is None:
                graph_drift = True
    else:
        selection_drift = True

    lock_issues = _validate_host_lockfile(host, linked_targets, deps) if (not missing_links and not wrong_source_links) else []

    editor_error: str | None = None
    detected_editor: str | None = None
    try:
        detected_editor = _detect_host_editor_version(host)
    except ValueError as exc:
        editor_error = str(exc)

    lane = marker.get("lane")
    eff_editor = detected_editor or marker.get("editorVersion")
    if (
        not editor_error
        and not missing_links
        and not wrong_source_links
        and source_root is not None
        and source_root.is_dir()
        and isinstance(lane, str)
        and lane in LANES
        and isinstance(eff_editor, str)
    ):
        try:
            src_manifests = _load_source_manifests(source_root)
            expected_lane_pkgs, _ = select_packages(src_manifests, lane, eff_editor)
            if sorted(linked_names) != sorted(expected_lane_pkgs):
                selection_drift = True
        except (OSError, ValueError):
            selection_drift = True

    if not linked_names:
        status = "incomplete"
    elif editor_error:
        status = "invalid-editor-version"
    elif missing_links:
        status = "broken-links"
    elif wrong_source_links:
        status = "source-mismatch"
    elif selection_drift:
        status = "manifest-drift"
    elif graph_drift:
        status = "graph-drift"
    elif lock_issues:
        status = "lock-drift"
    else:
        status = "ready"

    return {
        "status": status,
        "host": host.as_posix(),
        "sourceRoot": source_root_str,
        "editorVersion": detected_editor or marker.get("editorVersion"),
        "lane": marker.get("lane"),
        "linkedPackages": len(linked_names),
        "missingLinks": missing_links,
        "wrongSourceLinks": wrong_source_links,
        "driftedPackages": drifted_packages,
        "lockIssues": lock_issues,
        "libraryWarm": (host / "Library").is_dir(),
    }


def override_consumer(
    root: Path,
    project: Path,
    packages: list[str],
    *,
    allow_add: bool = False,
) -> dict:
    """Temporarily point selected ZE packages in a consumer project to local ZE source."""
    _assert_not_link(root, "ZeroEngine source root")
    _assert_not_link(project, "consumer project")
    root = root.resolve()
    project = project.resolve()
    manifest_path = project / "Packages" / "manifest.json"
    lock_path = project / "Packages" / "packages-lock.json"
    _assert_confined_path(project, manifest_path, label="consumer manifest")
    _assert_confined_path(project, lock_path, label="consumer lock")
    if not manifest_path.is_file():
        raise ValueError(f"Consumer project manifest not found: {manifest_path}")
    if (project / HOST_MARKER).is_file():
        raise ValueError("Target is ZE_DevHost itself; use `sync` instead of `override`")

    source_manifests = _load_source_manifests(root)
    missing_source = [pkg for pkg in packages if pkg not in source_manifests]
    if missing_source:
        raise ValueError("Packages not found in ZE source root: " + ", ".join(sorted(missing_source)))

    with _exclusive_lock(project, OVERRIDE_LOCK_REL):
        receipt_path = project / OVERRIDE_RECEIPT_REL
        legacy_receipt_path = project / LEGACY_OVERRIDE_RECEIPT_REL
        _assert_confined_path(project, receipt_path, label="override receipt")
        if receipt_path.exists():
            raise ValueError(
                f"A local ZE override is already active ({receipt_path}); run `restore` first"
            )
        if legacy_receipt_path.exists():
            raise ValueError(
                f"A legacy local ZE override is already active ({legacy_receipt_path}); run `restore` first"
            )

        _assert_confined_path(project, manifest_path, label="consumer manifest")
        _assert_confined_path(project, lock_path, label="consumer lock")
        original_manifest_bytes = manifest_path.read_bytes()
        manifest = json.loads(original_manifest_bytes.decode("utf-8-sig"))
        deps = manifest.get("dependencies")
        if not isinstance(deps, dict):
            raise ValueError(f"Invalid dependencies object in: {manifest_path}")

        if not allow_add:
            not_installed = [pkg for pkg in packages if pkg not in deps]
            if not_installed:
                raise ValueError(
                    "Package(s) not currently in consumer manifest (pass --allow-add to add): "
                    + ", ".join(sorted(not_installed))
                )

        original_entries = {pkg: deps.get(pkg) for pkg in packages}
        applied_entries = {}
        for pkg in packages:
            uri = _file_uri(root / pkg, project / "Packages")
            deps[pkg] = uri
            applied_entries[pkg] = uri

        override_closure: set[str] = set(packages)
        pending_deps = list(packages)
        while pending_deps:
            cur_pkg = pending_deps.pop()
            for dep_name in (source_manifests.get(cur_pkg, {}).get("dependencies") or {}):
                if dep_name not in override_closure:
                    override_closure.add(dep_name)
                    if dep_name in source_manifests:
                        pending_deps.append(dep_name)

        applied_manifest_bytes = _encode_json(manifest)
        lock_existed = lock_path.is_file()
        lock_bytes = lock_path.read_bytes() if lock_existed else None
        receipt = {
            "schemaVersion": SCHEMA_VERSION,
            "phase": "applying",
            "project": project.as_posix(),
            "sourceRoot": root.as_posix(),
            "packages": list(packages),
            "overrideClosure": sorted(override_closure),
            "originalEntries": original_entries,
            "appliedEntries": applied_entries,
            "manifestSha256": _sha256_bytes(original_manifest_bytes),
            "appliedManifestSha256": _sha256_bytes(applied_manifest_bytes),
            "manifestOriginalB64": base64.b64encode(original_manifest_bytes).decode("ascii"),
            "lockExisted": lock_existed,
            "lockSha256": _sha256_bytes(lock_bytes) if lock_bytes is not None else None,
            "lockOriginalB64": base64.b64encode(lock_bytes).decode("ascii") if lock_bytes is not None else None,
        }
        _atomic_write_json(project, receipt_path, receipt)
        _atomic_write_bytes(project, manifest_path, applied_manifest_bytes)
        if _sha256_bytes(manifest_path.read_bytes()) != receipt["appliedManifestSha256"]:
            raise ValueError("Applied override manifest readback mismatch")
        receipt["phase"] = "active"
        _atomic_write_json(project, receipt_path, receipt)

        return {
            "status": "overridden",
            "project": project.as_posix(),
            "sourceRoot": root.as_posix(),
            "overridden": applied_entries,
            "receipt": receipt_path.as_posix(),
        }


def _find_active_receipt(project: Path) -> Path:
    primary = project / OVERRIDE_RECEIPT_REL
    if primary.exists():
        _assert_confined_path(project, primary, label="override receipt")
        if not primary.is_file():
            raise ValueError(f"Override receipt is not a regular file: {primary}")
        return primary
    legacy = project / LEGACY_OVERRIDE_RECEIPT_REL
    if legacy.exists():
        _assert_confined_path(project, legacy, label="legacy override receipt")
        if not legacy.is_file():
            raise ValueError(f"Legacy override receipt is not a regular file: {legacy}")
        return legacy
    raise ValueError(f"No active ZE local override receipt found: {primary}")


def restore_consumer(project: Path, *, force: bool = False) -> dict:
    """Restore a consumer project's manifest and lock to exact pre-override state."""
    _assert_not_link(project, "consumer project")
    project = project.resolve()
    manifest_path = project / "Packages" / "manifest.json"
    lock_path = project / "Packages" / "packages-lock.json"

    with _exclusive_lock(project, OVERRIDE_LOCK_REL):
        receipt_path = _find_active_receipt(project)
        _assert_confined_path(project, manifest_path, label="consumer manifest")
        _assert_confined_path(project, lock_path, label="consumer lock")

        receipt = json.loads(receipt_path.read_text(encoding="utf-8-sig"))
        if receipt.get("schemaVersion") != SCHEMA_VERSION:
            raise ValueError(f"Unsupported override receipt schema in: {receipt_path}")

        receipt_project = receipt.get("project")
        if not isinstance(receipt_project, str) or Path(receipt_project).resolve() != project:
            raise ValueError(
                f"Override receipt belongs to a different project ({receipt_project}), refusing to restore {project}"
            )

        # Validate BOTH manifest and lock snapshots BEFORE mutating any file on disk.
        original_manifest_bytes = base64.b64decode(receipt["manifestOriginalB64"])
        if _sha256_bytes(original_manifest_bytes) != receipt.get("manifestSha256"):
            raise ValueError("Override receipt manifest checksum mismatch; refusing to restore")

        lock_b64 = receipt.get("lockOriginalB64")
        lock_existed = receipt.get("lockExisted", lock_b64 is not None)
        original_lock_bytes: bytes | None = None
        if lock_existed:
            if not isinstance(lock_b64, str):
                raise ValueError("Override receipt missing saved lock payload; refusing to restore")
            original_lock_bytes = base64.b64decode(lock_b64)
            if _sha256_bytes(original_lock_bytes) != receipt.get("lockSha256"):
                raise ValueError("Override receipt lock checksum mismatch; refusing to restore")
        elif lock_b64 is not None:
            raise ValueError("Override receipt lock metadata is inconsistent; refusing to restore")

        if not force:
            if not manifest_path.is_file():
                raise ValueError(
                    f"Consumer manifest is missing during restore ({manifest_path}); inspect or pass --force"
                )
            current_bytes = manifest_path.read_bytes()
            current_sha = _sha256_bytes(current_bytes)
            expected_sha = receipt.get("appliedManifestSha256")
            original_sha = receipt.get("manifestSha256")
            if expected_sha and current_sha == expected_sha:
                pass
            elif original_sha and current_sha == original_sha:
                pass
            else:
                current_doc = json.loads(current_bytes.decode("utf-8-sig"))
                expected_doc = json.loads(original_manifest_bytes.decode("utf-8-sig"))
                expected_deps = dict(expected_doc.get("dependencies", {}))
                for pkg, uri in receipt.get("appliedEntries", {}).items():
                    expected_deps[pkg] = uri
                expected_doc["dependencies"] = expected_deps
                if current_doc != expected_doc:
                    raise ValueError(
                        "Consumer manifest drifted during local override (dependencies or top-level fields changed); "
                        "review or pass --force"
                    )

            allowed_lock_pkgs = set(receipt.get("overrideClosure") or receipt.get("packages") or [])
            if lock_existed and original_lock_bytes is not None:
                if not lock_path.is_file():
                    raise ValueError(
                        f"Consumer packages-lock.json is missing during restore ({lock_path}); inspect or pass --force"
                    )
                cur_lock_bytes = lock_path.read_bytes()
                if _sha256_bytes(cur_lock_bytes) != receipt.get("lockSha256"):
                    try:
                        cur_lock_doc = json.loads(cur_lock_bytes.decode("utf-8-sig"))
                        orig_lock_doc = json.loads(original_lock_bytes.decode("utf-8-sig"))
                    except (OSError, ValueError) as exc:
                        raise ValueError(
                            "Consumer packages-lock.json is unreadable/corrupt during restore; review or pass --force"
                        ) from exc
                    if not isinstance(cur_lock_doc, dict) or not isinstance(orig_lock_doc, dict):
                        raise ValueError("Consumer packages-lock.json drifted during local override; review or pass --force")
                    if set(cur_lock_doc.keys()) != set(orig_lock_doc.keys()) or any(
                        cur_lock_doc[k] != orig_lock_doc[k] for k in cur_lock_doc if k != "dependencies"
                    ):
                        raise ValueError("Consumer packages-lock.json top-level fields drifted; review or pass --force")
                    cur_ldeps = cur_lock_doc.get("dependencies")
                    orig_ldeps = orig_lock_doc.get("dependencies")
                    if not isinstance(cur_ldeps, dict) or not isinstance(orig_ldeps, dict):
                        raise ValueError("Consumer packages-lock.json dependencies drifted; review or pass --force")
                    unrelated_drifted = [
                        k for k, v in orig_ldeps.items()
                        if k not in allowed_lock_pkgs and cur_ldeps.get(k) != v
                    ] + [
                        k for k in cur_ldeps
                        if k not in orig_ldeps and k not in allowed_lock_pkgs
                    ]
                    if unrelated_drifted:
                        raise ValueError(
                            "Consumer packages-lock.json drifted on unrelated package(s): "
                            + ", ".join(sorted(unrelated_drifted)[:6])
                            + "; review or pass --force"
                        )
            elif lock_path.exists():
                try:
                    cur_lock_doc = json.loads(lock_path.read_text(encoding="utf-8-sig"))
                except (OSError, ValueError) as exc:
                    raise ValueError(
                        "Consumer packages-lock.json created during override is unreadable; review or pass --force"
                    ) from exc
                if not isinstance(cur_lock_doc, dict) or not isinstance(cur_lock_doc.get("dependencies"), dict):
                    raise ValueError("Consumer packages-lock.json has unexpected structure; review or pass --force")
                orig_manifest_deps = set((json.loads(original_manifest_bytes.decode("utf-8-sig")).get("dependencies") or {}).keys())
                expected_new_lock_keys = orig_manifest_deps | allowed_lock_pkgs
                unexpected_keys = [
                    k for k, v in cur_lock_doc["dependencies"].items()
                    if not isinstance(v, dict) or (k not in expected_new_lock_keys and not k.startswith("com.unity."))
                ]
                if unexpected_keys:
                    raise ValueError(
                        "Consumer packages-lock.json contains unexpected entries: "
                        + ", ".join(sorted(unexpected_keys)[:6])
                        + "; review or pass --force"
                    )

        receipt["phase"] = "restoring"
        _atomic_write_json(project, receipt_path, receipt)

        if not manifest_path.is_file() or _sha256_bytes(manifest_path.read_bytes()) != receipt["manifestSha256"]:
            _atomic_write_bytes(project, manifest_path, original_manifest_bytes)
            if _sha256_bytes(manifest_path.read_bytes()) != receipt["manifestSha256"]:
                raise ValueError("Restored manifest readback mismatch")

        restored_lock = False
        removed_lock = False
        if lock_existed and original_lock_bytes is not None:
            if not lock_path.is_file() or _sha256_bytes(lock_path.read_bytes()) != receipt["lockSha256"]:
                _atomic_write_bytes(project, lock_path, original_lock_bytes)
                if _sha256_bytes(lock_path.read_bytes()) != receipt["lockSha256"]:
                    raise ValueError("Restored lock readback mismatch")
            restored_lock = True
        elif lock_path.exists():
            _assert_not_link(lock_path, "consumer lock")
            lock_path.unlink()
            if lock_path.exists():
                raise ValueError("Failed to remove lock created during local override")
            removed_lock = True

        receipt_path.unlink()
        return {
            "status": "restored",
            "project": project.as_posix(),
            "packages": receipt.get("packages", []),
            "restoredLock": restored_lock,
            "removedLock": removed_lock,
        }


def main(argv: list[str] | None = None) -> int:
    default_root = Path(__file__).resolve().parents[2]
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)

    p_sync = sub.add_parser("sync", help="Create or update the persistent local ZE_DevHost.")
    p_sync.add_argument("--root", type=Path, default=default_root)
    p_sync.add_argument("--host", type=Path, default=None)
    p_sync.add_argument("--lane", choices=LANES, default="modular")
    p_sync.add_argument("--package", action="append", dest="packages", help="Explicit ZE package(s) + sibling closure")
    p_sync.add_argument("--unity-version", default=None)
    p_sync.add_argument("--test-framework", default=None)
    p_sync.add_argument("--pipeline-version", default=_AUTO_VERSION)
    p_sync.add_argument("--no-pipeline", action="store_true")
    p_sync.add_argument("--rebind", action="store_true", help="Explicitly rebind an idle DevHost to a different ZE checkout")

    p_status = sub.add_parser("status", help="Inspect the persistent local ZE_DevHost.")
    p_status.add_argument("--root", type=Path, default=default_root)
    p_status.add_argument("--host", type=Path, default=None)

    p_ov = sub.add_parser("override", help="Temporarily link local ZE package(s) into a consumer project.")
    p_ov.add_argument("--root", type=Path, default=default_root)
    p_ov.add_argument("--project", type=Path, required=True)
    p_ov.add_argument("--package", action="append", dest="packages", required=True)
    p_ov.add_argument("--allow-add", action="store_true")

    p_res = sub.add_parser("restore", help="Restore a consumer project back to its pre-override pins.")
    p_res.add_argument("--project", type=Path, required=True)
    p_res.add_argument("--force", action="store_true")

    args = parser.parse_args(argv)
    try:
        if args.command == "sync":
            host = args.host or default_host_path(args.root)
            result = sync_dev_host(
                args.root,
                host,
                lane=args.lane,
                packages=args.packages,
                editor_version=args.unity_version,
                test_framework=args.test_framework,
                pipeline_version=None if args.no_pipeline else args.pipeline_version,
                rebind=args.rebind,
            )
        elif args.command == "status":
            host = args.host or default_host_path(args.root)
            result = host_status(host)
        elif args.command == "override":
            result = override_consumer(args.root, args.project, args.packages, allow_add=args.allow_add)
        else:
            result = restore_consumer(args.project, force=args.force)
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0
    except (ValueError, OSError) as exc:
        print(json.dumps({"status": "error", "reason": str(exc)}, ensure_ascii=False), file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
