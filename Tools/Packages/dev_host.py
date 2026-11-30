"""Manage a single persistent local Unity DevHost and reversible consumer overrides."""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import sys
import uuid

from create_test_project import LANES, PREFIX, select_packages
from unity_baseline import EDITOR_VERSION, TEST_FRAMEWORK_VERSION, require_supported_editor

HOST_MARKER = ".ze-dev-host.json"
OVERRIDE_RECEIPT_REL = Path("Temp") / "ze-local-override.json"
DEFAULT_PIPELINE_VERSION = "1.0.1"
SCHEMA_VERSION = 1


def _sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _atomic_write_bytes(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(f".{path.name}.ze-{uuid.uuid4().hex}")
    try:
        tmp.write_bytes(data)
        os.replace(tmp, path)
    finally:
        if tmp.exists():
            tmp.unlink()


def _atomic_write_json(path: Path, payload: dict) -> bool:
    encoded = (json.dumps(payload, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    if path.is_file() and path.read_bytes() == encoded:
        return False
    _atomic_write_bytes(path, encoded)
    return True


def _file_uri(target_dir: Path, packages_dir: Path) -> str:
    target = target_dir.resolve()
    base = packages_dir.resolve()
    try:
        rel = os.path.relpath(target, base)
        return "file:" + Path(rel).as_posix()
    except ValueError:
        return "file:" + target.as_posix()


def _load_source_manifests(root: Path) -> dict[str, dict]:
    manifests = {
        path.parent.name: json.loads(path.read_text(encoding="utf-8-sig"))
        for path in sorted(root.glob("com.zerogamestudio.*/package.json"))
    }
    if not manifests:
        raise ValueError(f"No ZeroEngine packages found under: {root}")
    return manifests


def _select_explicit_packages(manifests: dict[str, dict], requested: list[str], editor_version: str):
    require_supported_editor(editor_version)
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
    return sorted(selected), {}


def _detect_host_editor_version(host: Path) -> str | None:
    pv = host / "ProjectSettings" / "ProjectVersion.txt"
    if not pv.is_file():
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


def sync_dev_host(
    root: Path,
    host: Path,
    *,
    lane: str = "modular",
    packages: list[str] | None = None,
    editor_version: str | None = None,
    test_framework: str = TEST_FRAMEWORK_VERSION,
    pipeline_version: str | None = DEFAULT_PIPELINE_VERSION,
) -> dict:
    """Create or update a persistent local Unity DevHost linking directly to ZE source packages."""
    root = root.resolve()
    host = host.resolve()
    if host == root or root.is_relative_to(host) or host.is_relative_to(root):
        raise ValueError("DevHost path must not overlap the ZeroEngine source repository")

    manifests = _load_source_manifests(root)
    marker_path = host / HOST_MARKER
    if host.exists() and any(host.iterdir()):
        if not marker_path.is_file():
            raise ValueError(
                f"Refusing to modify an existing non-ZE_DevHost directory (missing {HOST_MARKER}): {host}"
            )
        existing_marker = json.loads(marker_path.read_text(encoding="utf-8-sig"))
        if existing_marker.get("schemaVersion") != SCHEMA_VERSION:
            raise ValueError(f"Unsupported {HOST_MARKER} schemaVersion in: {host}")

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
    else:
        selected, excluded = select_packages(manifests, lane, resolved_editor)
        effective_lane = lane

    (host / "Assets").mkdir(parents=True, exist_ok=True)
    packages_dir = host / "Packages"
    packages_dir.mkdir(parents=True, exist_ok=True)
    (host / "ProjectSettings").mkdir(parents=True, exist_ok=True)

    dependencies: dict[str, str] = {"com.unity.test-framework": test_framework}
    if pipeline_version:
        dependencies["com.unity.pipeline"] = pipeline_version
    if effective_lane in ("interaction", "interaction-network"):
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
    manifest_changed = _atomic_write_json(packages_dir / "manifest.json", manifest_payload)

    pv_path = host / "ProjectSettings" / "ProjectVersion.txt"
    pv_text = f"m_EditorVersion: {resolved_editor}\n"
    if not pv_path.is_file() or not pv_path.read_text(encoding="utf-8", errors="replace").startswith(pv_text):
        _atomic_write_bytes(pv_path, pv_text.encode("utf-8"))

    selection_receipt = {
        "schemaVersion": SCHEMA_VERSION,
        "mode": "linked-dev-host",
        "sourceRoot": root.as_posix(),
        "editorVersion": resolved_editor,
        "lane": effective_lane,
        "selected": selected,
        "incompatible": excluded,
    }
    _atomic_write_json(host / "package-selection.json", selection_receipt)

    host_marker = {
        "schemaVersion": SCHEMA_VERSION,
        "managedBy": "Tools/Packages/dev_host.py",
        "sourceRoot": root.as_posix(),
        "editorVersion": resolved_editor,
        "lane": effective_lane,
        "packageCount": len(selected),
    }
    _atomic_write_json(marker_path, host_marker)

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
    host = host.resolve()
    marker_path = host / HOST_MARKER
    if not host.exists():
        return {"status": "absent", "host": host.as_posix()}
    if not marker_path.is_file():
        return {"status": "unmanaged", "host": host.as_posix()}
    marker = json.loads(marker_path.read_text(encoding="utf-8-sig"))
    manifest_path = host / "Packages" / "manifest.json"
    missing_links = []
    linked_count = 0
    if manifest_path.is_file():
        deps = json.loads(manifest_path.read_text(encoding="utf-8-sig")).get("dependencies", {})
        for name, uri in deps.items():
            if name.startswith("com.zerogamestudio.") and isinstance(uri, str) and uri.startswith("file:"):
                linked_count += 1
                raw = uri[5:]
                resolved = Path(raw) if Path(raw).is_absolute() else (host / "Packages" / raw).resolve()
                if not (resolved / "package.json").is_file():
                    missing_links.append(name)
    return {
        "status": "ready" if not missing_links else "broken-links",
        "host": host.as_posix(),
        "sourceRoot": marker.get("sourceRoot"),
        "editorVersion": _detect_host_editor_version(host) or marker.get("editorVersion"),
        "lane": marker.get("lane"),
        "linkedPackages": linked_count,
        "missingLinks": missing_links,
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
    root = root.resolve()
    project = project.resolve()
    manifest_path = project / "Packages" / "manifest.json"
    lock_path = project / "Packages" / "packages-lock.json"
    if not manifest_path.is_file():
        raise ValueError(f"Consumer project manifest not found: {manifest_path}")
    if (project / HOST_MARKER).is_file():
        raise ValueError("Target is ZE_DevHost itself; use `sync` instead of `override`")

    receipt_path = project / OVERRIDE_RECEIPT_REL
    if receipt_path.is_file():
        raise ValueError(
            f"A local ZE override is already active ({receipt_path}); run `restore` first"
        )

    source_manifests = _load_source_manifests(root)
    missing_source = [pkg for pkg in packages if pkg not in source_manifests]
    if missing_source:
        raise ValueError("Packages not found in ZE source root: " + ", ".join(sorted(missing_source)))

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

    lock_bytes = lock_path.read_bytes() if lock_path.is_file() else None
    receipt = {
        "schemaVersion": SCHEMA_VERSION,
        "project": project.as_posix(),
        "sourceRoot": root.as_posix(),
        "packages": list(packages),
        "originalEntries": original_entries,
        "appliedEntries": applied_entries,
        "manifestSha256": _sha256_bytes(original_manifest_bytes),
        "manifestOriginalB64": base64.b64encode(original_manifest_bytes).decode("ascii"),
        "lockSha256": _sha256_bytes(lock_bytes) if lock_bytes is not None else None,
        "lockOriginalB64": base64.b64encode(lock_bytes).decode("ascii") if lock_bytes is not None else None,
    }
    _atomic_write_json(receipt_path, receipt)
    _atomic_write_json(manifest_path, manifest)

    return {
        "status": "overridden",
        "project": project.as_posix(),
        "sourceRoot": root.as_posix(),
        "overridden": applied_entries,
        "receipt": receipt_path.as_posix(),
    }


def restore_consumer(project: Path, *, force: bool = False) -> dict:
    """Restore a consumer project's manifest and lock to exact pre-override bytes."""
    project = project.resolve()
    receipt_path = project / OVERRIDE_RECEIPT_REL
    if not receipt_path.is_file():
        raise ValueError(f"No active ZE local override receipt found: {receipt_path}")

    receipt = json.loads(receipt_path.read_text(encoding="utf-8-sig"))
    if receipt.get("schemaVersion") != SCHEMA_VERSION:
        raise ValueError(f"Unsupported override receipt schema in: {receipt_path}")

    manifest_path = project / "Packages" / "manifest.json"
    lock_path = project / "Packages" / "packages-lock.json"

    original_manifest_bytes = base64.b64decode(receipt["manifestOriginalB64"])
    if _sha256_bytes(original_manifest_bytes) != receipt["manifestSha256"]:
        raise ValueError("Override receipt manifest checksum mismatch; refusing to restore")

    if not force and manifest_path.is_file():
        current = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
        original = json.loads(original_manifest_bytes.decode("utf-8-sig"))
        cur_deps = dict(current.get("dependencies", {}))
        orig_deps = dict(original.get("dependencies", {}))
        for pkg in receipt.get("packages", []):
            cur_deps.pop(pkg, None)
            orig_deps.pop(pkg, None)
        if cur_deps != orig_deps:
            raise ValueError(
                "Unrelated manifest dependencies changed during local override; review or pass --force"
            )

    _atomic_write_bytes(manifest_path, original_manifest_bytes)
    if _sha256_bytes(manifest_path.read_bytes()) != receipt["manifestSha256"]:
        raise ValueError("Restored manifest readback mismatch")

    restored_lock = False
    if receipt.get("lockOriginalB64") is not None:
        original_lock_bytes = base64.b64decode(receipt["lockOriginalB64"])
        if _sha256_bytes(original_lock_bytes) != receipt["lockSha256"]:
            raise ValueError("Override receipt lock checksum mismatch")
        _atomic_write_bytes(lock_path, original_lock_bytes)
        restored_lock = True

    receipt_path.unlink()
    return {
        "status": "restored",
        "project": project.as_posix(),
        "packages": receipt.get("packages", []),
        "restoredLock": restored_lock,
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
    p_sync.add_argument("--test-framework", default=TEST_FRAMEWORK_VERSION)
    p_sync.add_argument("--pipeline-version", default=DEFAULT_PIPELINE_VERSION)
    p_sync.add_argument("--no-pipeline", action="store_true")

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
