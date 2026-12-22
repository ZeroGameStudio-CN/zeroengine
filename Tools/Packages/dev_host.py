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
    if not pv.is_file() or _is_link_or_reparse(pv):
        return None
    for line in pv.read_text(encoding="utf-8", errors="replace").splitlines():
        if line.startswith("m_EditorVersion:"):
            return line.split(":", 1)[1].strip()
    return None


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
        if not pv_path.is_file() or not pv_path.read_text(encoding="utf-8", errors="replace").startswith(pv_text):
            _atomic_write_bytes(host, pv_path, pv_text.encode("utf-8"))
        _ensure_both_input_backends(host)

        selection_receipt = {
            "schemaVersion": SCHEMA_VERSION,
            "mode": "linked-dev-host",
            "sourceRoot": root.as_posix(),
            "editorVersion": resolved_editor,
            "lane": effective_lane,
            "selected": selected,
            "incompatible": excluded,
            "manifestSha256": _sha256_bytes(manifest_bytes),
        }
        _atomic_write_json(host, host / "package-selection.json", selection_receipt)

        host_marker = {
            "schemaVersion": SCHEMA_VERSION,
            "managedBy": MANAGED_BY,
            "sourceRoot": root.as_posix(),
            "editorVersion": resolved_editor,
            "lane": effective_lane,
            "packageCount": len(selected),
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

    selection_drift = False
    if selection_path.is_file() and not _is_link_or_reparse(selection_path):
        selection = json.loads(selection_path.read_text(encoding="utf-8-sig"))
        expected_ids = sorted(selection.get("selected", []))
        expected_hash = selection.get("manifestSha256")
        if sorted(linked_names) != expected_ids or (expected_hash and _sha256_bytes(manifest_bytes) != expected_hash):
            selection_drift = True
    else:
        selection_drift = True

    if not linked_names:
        status = "incomplete"
    elif missing_links:
        status = "broken-links"
    elif wrong_source_links:
        status = "source-mismatch"
    elif selection_drift:
        status = "manifest-drift"
    else:
        status = "ready"

    return {
        "status": status,
        "host": host.as_posix(),
        "sourceRoot": source_root_str,
        "editorVersion": _detect_host_editor_version(host) or marker.get("editorVersion"),
        "lane": marker.get("lane"),
        "linkedPackages": len(linked_names),
        "missingLinks": missing_links,
        "wrongSourceLinks": wrong_source_links,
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

        applied_manifest_bytes = _encode_json(manifest)
        lock_existed = lock_path.is_file()
        lock_bytes = lock_path.read_bytes() if lock_existed else None
        receipt = {
            "schemaVersion": SCHEMA_VERSION,
            "project": project.as_posix(),
            "sourceRoot": root.as_posix(),
            "packages": list(packages),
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
            expected_sha = receipt.get("appliedManifestSha256")
            if expected_sha and _sha256_bytes(current_bytes) == expected_sha:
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

        _atomic_write_bytes(project, manifest_path, original_manifest_bytes)
        if _sha256_bytes(manifest_path.read_bytes()) != receipt["manifestSha256"]:
            raise ValueError("Restored manifest readback mismatch")

        restored_lock = False
        removed_lock = False
        if lock_existed and original_lock_bytes is not None:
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
