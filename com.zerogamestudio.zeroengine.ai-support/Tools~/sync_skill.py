"""Preview or explicitly synchronize guidance from actual registered UPM packages or verified locked artifacts."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import tarfile
import tempfile
import uuid

PACKAGE = "com.zerogamestudio.zeroengine.ai-support"
TOOL_VERSION = "0.2.7"
SCHEMA = 1
RECEIPT = ".zeroengine-sync.json"
MAX_BYTES = 8 * 1024 * 1024
GUIDANCE_TEXT_SUFFIXES = {".md", ".json", ".yaml", ".yml", ".py"}


class Conflict(ValueError):
    pass


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def guidance_bytes(name: str, data: bytes) -> bytes:
    if PurePosixPath(name).suffix.lower() in GUIDANCE_TEXT_SUFFIXES:
        return data.replace(b"\r\n", b"\n")
    return data


def matches_checkout_digest(name: str, data: bytes, checksum: str | None) -> bool:
    if digest(data) == checksum:
        return True
    if PurePosixPath(name).suffix.lower() not in GUIDANCE_TEXT_SUFFIXES:
        return False
    normalized = guidance_bytes(name, data)
    # A receipt can contain a hash captured on a checkout with different line endings.
    return checksum in (digest(normalized), digest(normalized.replace(b"\n", b"\r\n")))


def encode(value) -> bytes:
    return (json.dumps(value, ensure_ascii=False, indent=2, sort_keys=True) + "\n").encode("utf-8")


def plain(path: Path) -> Path:
    path = path.absolute()
    for parent in (path, *path.parents):
        if parent.is_symlink() or (hasattr(parent, "is_junction") and parent.is_junction()):
            raise Conflict("Preserve linked paths: " + str(path))
        if parent.exists() and getattr(parent.stat(), "st_file_attributes", 0) & 0x400:
            raise Conflict("Preserve reparse paths: " + str(path))
    return path


def read(path: Path, maximum=MAX_BYTES) -> bytes:
    path = plain(path)
    if not path.is_file() or path.stat().st_size > maximum:
        raise Conflict("Require a bounded regular file: " + str(path))
    data = path.read_bytes()
    if len(data) > maximum:
        raise Conflict("Input grew beyond its bound")
    return data


def _loads_unique(raw: bytes):
    def unique(pairs):
        value = {}
        for key, item in pairs:
            if key in value:
                raise Conflict("Duplicate JSON key: " + key)
            value[key] = item
        return value
    return json.loads(raw.decode("utf-8-sig"), object_pairs_hook=unique)


def load(path: Path):
    return _loads_unique(read(path))


def relative(value: str) -> str:
    path = PurePosixPath(value)
    if path.is_absolute() or ".." in path.parts or "\\" in value or ":" in value or not path.parts:
        raise Conflict("Invalid managed relative path")
    return path.as_posix()


def version(value: str):
    match = re.fullmatch(r"(\d+)\.(\d+)\.(\d+)", value or "")
    if not match:
        raise Conflict("Cannot order this tool version: " + str(value))
    return tuple(map(int, match.groups()))


def _verified_archive_records(project: Path, manifest: dict, lock: dict, *, registered=None) -> dict[str, dict]:
    """Verify only the ZE archives distributed with the consumer project and return verified records."""
    directory = plain(project / "Packages/ZEArchives")
    prefix = "file:ZEArchives/"

    def managed(uri):
        if not isinstance(uri, str) or not uri.startswith("file:"):
            return False
        location = uri[5:].replace("\\", "/").removeprefix("./")
        return location.casefold().startswith("zearchives/")

    direct = {name: uri for name, uri in manifest.get("dependencies", {}).items() if managed(uri)}
    locked = {name: row for name, row in lock.get("dependencies", {}).items()
              if isinstance(row, dict) and managed(row.get("version"))}
    if not directory.exists() and not direct and not locked:
        return {}
    if not directory.is_dir():
        raise Conflict("Require the managed Packages/ZEArchives directory")

    index = load(directory / "archive-lock.json")
    records = index.get("packages")
    if index.get("schemaVersion") != 1 or not isinstance(records, dict):
        raise Conflict("Invalid ZE archive-lock.json inventory")
    expected = {}
    verified = {}
    for name, record in records.items():
        asset = record["asset"]
        if (record["name"] != name or asset != f'{name}-{record["version"]}.tgz'
                or relative(asset) != asset or "/" in asset or asset in expected):
            raise Conflict("Invalid ZE archive identity: " + name)
        node = locked.get(name, {})
        if (direct.get(name) != prefix + asset or node.get("version") != prefix + asset
                or node.get("source") != "local-tarball"):
            raise Conflict("ZE archive pin differs between manifest, UPM lock and archive-lock.json: " + name)
        if registered is not None:
            package = registered.get(name, {})
            if package.get("version") != record["version"] or package.get("source", "").lower() != "localtarball":
                raise Conflict(f"Unity has not registered the pinned ZE archive: {name}@{record['version']}")
        expected[asset] = record
        verified[name] = record
    unlisted = (direct.keys() | locked.keys()) - records.keys()
    if unlisted:
        raise Conflict("ZE archive pins missing from archive-lock.json: " + ", ".join(sorted(unlisted)))

    actual = {path.relative_to(directory).as_posix() for path in directory.rglob("*") if path.suffix.casefold() == ".tgz"}
    if actual - expected.keys():
        raise Conflict("Unused ZE archives: " + ", ".join(sorted(actual - expected.keys())))
    if expected.keys() - actual:
        raise Conflict("Missing ZE archives: " + ", ".join(sorted(expected.keys() - actual)))
    for asset, record in expected.items():
        path = plain(directory / asset)
        if not path.is_file() or path.stat().st_size != record["bytes"]:
            raise Conflict("ZE archive size differs: " + asset)
        checksum = hashlib.sha256()
        with path.open("rb") as stream:
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                checksum.update(chunk)
        if checksum.hexdigest() != record["sha256"]:
            raise Conflict("ZE archive SHA-256 differs: " + asset)
    return verified


def check_archive_delivery(project: Path, manifest: dict, lock: dict, *, registered=None) -> int:
    """Verify only the ZE archives distributed with the consumer project."""
    return len(_verified_archive_records(project, manifest, lock, registered=registered))


class _DirSource:
    def __init__(self, root: Path):
        self.root = plain(root)

    def read_file(self, rel_path: str, maximum=MAX_BYTES) -> bytes | None:
        leaf = self.root / relative(rel_path)
        if not leaf.exists():
            return None
        return read(leaf, maximum)

    def list_tree(self, rel_dir: str, maximum=MAX_BYTES) -> dict[str, bytes]:
        base = plain(self.root / relative(rel_dir))
        if not base.is_dir():
            return {}
        out = {}
        for path in sorted(base.rglob("*")):
            plain(path)
            if path.is_file():
                out[relative(path.relative_to(base).as_posix())] = read(path, maximum)
        return out


class _TarballSource:
    """Lazy tarball reader: validates member paths & rejects links without loading unrelated >8 MiB assets."""

    def __init__(self, tgz_path: Path):
        self.tgz_path = plain(tgz_path)
        self._index: dict[str, tuple[str, int]] = {}
        with tarfile.open(self.tgz_path, "r:*") as tf:
            for member in tf.getmembers():
                path = PurePosixPath(member.name)
                if path.is_absolute() or ".." in path.parts or not path.parts or path.parts[0] != "package":
                    raise Conflict("Unexpected archive member path: " + member.name)
                if member.isdir():
                    continue
                if not member.isfile():
                    raise Conflict("Archive links and special files are not admitted: " + member.name)
                rel = PurePosixPath(*path.parts[1:]).as_posix()
                if rel:
                    norm = relative(rel)
                    if norm in self._index:
                        raise Conflict("Duplicate archive member: " + norm)
                    self._index[norm] = (member.name, member.size)

    def read_file(self, rel_path: str, maximum=MAX_BYTES) -> bytes | None:
        key = relative(rel_path)
        entry = self._index.get(key)
        if entry is None:
            return None
        member_name, size = entry
        if size > maximum:
            raise Conflict("Archive member exceeds bound: " + key)
        with tarfile.open(self.tgz_path, "r:*") as tf:
            extracted = tf.extractfile(member_name)
            if extracted is None:
                return None
            data = extracted.read(maximum + 1)
            if len(data) > maximum:
                raise Conflict("Archive member grew beyond its bound: " + key)
            return data

    def list_tree(self, rel_dir: str, maximum=MAX_BYTES) -> dict[str, bytes]:
        prefix = relative(rel_dir).rstrip("/") + "/"
        wanted = {key: entry for key, entry in sorted(self._index.items()) if key.startswith(prefix)}
        if not wanted:
            return {}
        out = {}
        with tarfile.open(self.tgz_path, "r:*") as tf:
            for key, (member_name, size) in wanted.items():
                if size > maximum:
                    raise Conflict("Archive member exceeds bound: " + key)
                extracted = tf.extractfile(member_name)
                if extracted is not None:
                    data = extracted.read(maximum + 1)
                    if len(data) > maximum:
                        raise Conflict("Archive member grew beyond its bound: " + key)
                    out[relative(key[len(prefix):])] = data
        return out


def collect_from_snapshot(project: Path, snapshot_path: Path, *, include_local_trials=False):
    """Collect registered ZE packages from a Unity PackageInfo snapshot (classic path)."""
    project = plain(project.resolve())
    snapshot = load(snapshot_path)
    if snapshot.get("schemaVersion") != SCHEMA or Path(snapshot.get("projectPath", "")).resolve() != project:
        raise Conflict("Snapshot schema or project identity differs")
    manifest_path = project / "Packages/manifest.json"
    lock_path = project / "Packages/packages-lock.json"
    manifest_data, lock_data = read(manifest_path), read(lock_path)
    if digest(manifest_data) != snapshot.get("manifestSha256") or digest(lock_data) != snapshot.get("lockSha256"):
        raise Conflict("Package snapshot is stale; export actual PackageInfo again")
    manifest, lock = load(manifest_path), load(lock_path)
    packages = snapshot.get("packages", [])
    if not isinstance(packages, list) or not 1 <= len(packages) <= 256:
        raise Conflict("Invalid registered-package inventory")
    # Verify any Packages/ZEArchives inventory up front so signed archives are recognized as first-class.
    verified_archives = _verified_archive_records(project, manifest, lock)
    indexed, sources = {}, {}
    for package in packages:
        name = package.get("name", "")
        if not re.fullmatch(r"com\.zerogamestudio\.[a-z0-9.-]+", name) or name in indexed:
            raise Conflict("Duplicate or invalid package identity")
        resolved = Path(package["resolvedPath"])
        if not resolved.is_absolute():
            raise Conflict("PackageInfo requires an absolute resolved path")
        root = plain(resolved)
        metadata = load(root / "package.json")
        if metadata.get("name") != name or metadata.get("version") != package.get("version"):
            raise Conflict("Resolved package metadata differs: " + name)
        node = lock.get("dependencies", {}).get(name)
        if not isinstance(node, dict):
            raise Conflict("Registered package is absent from lock: " + name)
        source = package.get("source", "").lower()
        commit = package.get("gitHash") or ""
        repository = ""
        if source == "git":
            if not re.fullmatch(r"[a-fA-F0-9]{40}", commit) or node.get("source") != "git" or node.get("hash", "").lower() != commit.lower():
                raise Conflict("PackageInfo and locked Git commit differ: " + name)
            direct = manifest.get("dependencies", {}).get(name)
            if direct is not None and (not isinstance(direct, str) or direct.rsplit("#", 1)[-1].lower() != commit.lower()):
                raise Conflict("Direct Git dependency is not pinned to this exact commit: " + name)
            locator = node.get("version") or direct or metadata.get("repository", {}).get("url", "")
            if not isinstance(locator, str) or not locator:
                raise Conflict("Git repository identity is unavailable: " + name)
            repository = locator.split("#", 1)[0].split("?", 1)[0].rstrip("/").removesuffix(".git").lower()
            verification = "installed-source-only"
        elif source == "registry":
            if node.get("source") != "registry" or node.get("version") != package["version"]:
                raise Conflict("Registry version differs: " + name)
            verification = "installed-source-only"
        elif source == "localtarball" and name in verified_archives:
            verification = "signed-archive"
        elif not include_local_trials:
            raise Conflict("Existing local trial requires --include-local-trials: " + name)
        else:
            verification = "local-trial-unverified"
        indexed[name] = {
            "name": name,
            "version": package["version"],
            "source": package["source"],
            "gitHash": commit.lower(),
            "assetPath": f"Packages/{name}",
            "repository": repository,
            "verification": verification,
        }
        sources[name] = _DirSource(root)
    check_archive_delivery(project, manifest, lock, registered=indexed)
    return {
        "project": project,
        "manifest_path": manifest_path,
        "manifest_data": manifest_data,
        "manifest_sha256": snapshot["manifestSha256"],
        "lock_path": lock_path,
        "lock_data": lock_data,
        "lock_sha256": snapshot["lockSha256"],
        "indexed": indexed,
        "sources": sources,
    }


def _locate_locked_package_source(project: Path, name: str, node: dict, direct_spec, verified_archives: dict,
                                  cache_dirs: tuple[Path, ...], source_dirs: tuple[Path, ...]):
    """Locate a package's deterministic source (signed tarball, PackageCache dir, embedded dir, or cache)."""
    src_kind = str(node.get("source") or "").lower()
    if src_kind == "local-tarball" and name in verified_archives:
        asset = verified_archives[name]["asset"]
        return _TarballSource(project / "Packages/ZEArchives" / asset), "LocalTarball", "signed-archive"
    if isinstance(direct_spec, str) and direct_spec.startswith("file:"):
        rel = direct_spec[5:].replace("\\", "/").removeprefix("./")
        cand = (project / "Packages" / rel).resolve(strict=False)
        if cand.is_file() and cand.suffix.lower() == ".tgz":
            return _TarballSource(cand), "LocalTarball", "local-trial-unverified"
        if cand.is_dir():
            return _DirSource(cand), "Local", "local-trial-unverified"
    embedded = project / "Packages" / name
    if embedded.is_dir() and (embedded / "package.json").is_file():
        return _DirSource(embedded), "Embedded", "local-trial-unverified"
    ver = str(node.get("version") or "")
    git_hash = str(node.get("hash") or "").lower()
    pcache = project / "Library/PackageCache"
    if pcache.is_dir():
        if src_kind == "git" and len(git_hash) >= 10:
            for child in sorted(pcache.glob(f"{name}@*")):
                if child.is_dir() and (child / "package.json").is_file():
                    suffix = child.name.split("@", 1)[1].lower()
                    if git_hash.startswith(suffix) or suffix == git_hash:
                        meta = load(child / "package.json")
                        if meta.get("name") == name:
                            return _DirSource(child), "Git", "installed-source-only"
        exact = pcache / f"{name}@{ver}"
        if src_kind == "registry" and exact.is_dir() and (exact / "package.json").is_file():
            return _DirSource(exact), "Registry", "installed-source-only"
        for child in sorted(pcache.glob(f"{name}@*")):
            if child.is_dir() and (child / "package.json").is_file():
                meta = load(child / "package.json")
                if meta.get("name") == name and (src_kind == "registry" and meta.get("version") == ver):
                    return _DirSource(child), "Registry", "installed-source-only"
    for cdir in (*cache_dirs, *source_dirs):
        if not cdir.is_dir():
            continue
        if ver:
            tgz = cdir / f"{name}-{ver}.tgz"
            if tgz.is_file():
                return _TarballSource(tgz), ("Registry" if src_kind == "registry" else "LocalTarball"), "installed-source-only"
        sub = cdir / name
        if sub.is_dir() and (sub / "package.json").is_file():
            return _DirSource(sub), ("Registry" if src_kind == "registry" else "Git"), "installed-source-only"
    raise Conflict(f"Cannot locate locked artifact source without Unity for: {name}")


def collect_from_locked_artifacts(
    project: Path,
    *,
    cache_dirs: tuple[Path, ...] = (),
    source_dirs: tuple[Path, ...] = (),
    include_local_trials: bool = False,
):
    """Collect ZE packages deterministically from locked artifacts without launching Unity."""
    project = plain(project.resolve())
    manifest_path = project / "Packages/manifest.json"
    lock_path = project / "Packages/packages-lock.json"
    manifest_data, lock_data = read(manifest_path), read(lock_path)
    manifest, lock = load(manifest_path), load(lock_path)
    verified_archives = _verified_archive_records(project, manifest, lock)
    lock_deps = lock.get("dependencies", {})
    if not isinstance(lock_deps, dict):
        raise Conflict("Invalid packages-lock.json dependencies inventory")
    manifest_deps = manifest.get("dependencies", {})
    ze_names = sorted(name for name in lock_deps if re.fullmatch(r"com\.zerogamestudio\.[a-z0-9.-]+", name))
    if not 1 <= len(ze_names) <= 256:
        raise Conflict("Invalid locked ZeroEngine package inventory")
    indexed, sources = {}, {}
    for name in ze_names:
        node = lock_deps[name]
        if not isinstance(node, dict):
            raise Conflict("Invalid lock entry: " + name)
        direct = manifest_deps.get(name)
        src_obj, source_label, verification = _locate_locked_package_source(
            project, name, node, direct, verified_archives, cache_dirs, source_dirs
        )
        pkg_raw = src_obj.read_file("package.json")
        if pkg_raw is None:
            raise Conflict("Locked package artifact is missing package.json: " + name)
        metadata = _loads_unique(pkg_raw)
        pkg_version = metadata.get("version", "")
        if metadata.get("name") != name or not pkg_version:
            raise Conflict("Locked package metadata differs: " + name)
        src_kind = str(node.get("source") or "").lower()
        commit = ""
        repository = ""
        if src_kind == "git":
            commit = str(node.get("hash") or "")
            if not re.fullmatch(r"[a-fA-F0-9]{40}", commit):
                raise Conflict("Invalid locked Git commit: " + name)
            if direct is not None and (not isinstance(direct, str) or direct.rsplit("#", 1)[-1].lower() != commit.lower()):
                raise Conflict("Direct Git dependency is not pinned to this exact commit: " + name)
            locator = node.get("version") or direct or metadata.get("repository", {}).get("url", "")
            if not isinstance(locator, str) or not locator:
                raise Conflict("Git repository identity is unavailable: " + name)
            repository = locator.split("#", 1)[0].split("?", 1)[0].rstrip("/").removesuffix(".git").lower()
        elif src_kind == "registry":
            if node.get("version") != pkg_version:
                raise Conflict("Registry version differs: " + name)
        elif src_kind == "local-tarball" and name in verified_archives:
            if verified_archives[name]["version"] != pkg_version:
                raise Conflict("Signed archive metadata version differs from archive-lock.json: " + name)
        elif not include_local_trials:
            raise Conflict("Existing local trial requires --include-local-trials: " + name)
        indexed[name] = {
            "name": name,
            "version": pkg_version,
            "source": source_label,
            "gitHash": commit.lower(),
            "assetPath": f"Packages/{name}",
            "repository": repository,
            "verification": verification,
        }
        sources[name] = src_obj
    check_archive_delivery(project, manifest, lock, registered=indexed)
    return {
        "project": project,
        "manifest_path": manifest_path,
        "manifest_data": manifest_data,
        "manifest_sha256": digest(manifest_data),
        "lock_path": lock_path,
        "lock_data": lock_data,
        "lock_sha256": digest(lock_data),
        "indexed": indexed,
        "sources": sources,
    }


def render_guidance(
    collected: dict,
    *,
    allow_version_split: bool = False,
    accept_current_commit: bool = False,
    check_self_bytes: bool = True,
):
    """Pure deterministic renderer shared by Unity-snapshot and zero-Unity locked-artifact modes."""
    project = collected["project"]
    manifest_path = collected["manifest_path"]
    manifest_data = collected["manifest_data"]
    manifest_sha256 = collected["manifest_sha256"]
    lock_path = collected["lock_path"]
    lock_data = collected["lock_data"]
    lock_sha256 = collected["lock_sha256"]
    indexed = collected["indexed"]
    sources = collected["sources"]

    if PACKAGE not in indexed:
        raise Conflict("AI Support is not actually installed")
    tool = indexed[PACKAGE]
    if check_self_bytes and tool["version"] != TOOL_VERSION:
        raise Conflict("Run the synchronizer shipped with the installed AI Support version")
    repositories = {}
    for package in indexed.values():
        if package["gitHash"]:
            repositories.setdefault(package["repository"], set()).add(package["gitHash"])
    version_split = any(len(commits) > 1 for commits in repositories.values())
    if version_split and not allow_version_split:
        raise Conflict("Mixed Git pins require explicit --allow-version-split; no pin was changed")
    agent_source = sources[PACKAGE]
    if check_self_bytes:
        shipped_tool = agent_source.read_file("Tools~/sync_skill.py")
        if shipped_tool != Path(__file__).read_bytes():
            raise Conflict("This script is older or modified; run the installed package's Tools~/sync_skill.py")
    desired = agent_source.list_tree("Skills~/zeroengine")
    if "SKILL.md" not in desired:
        raise Conflict("Installed Skill template is missing")
    lines = ["# Installed package sources", "", "Generated from registered PackageInfo and the matching manifest/lock.",
             "These versions identify installed source; they do not establish compatibility, release or acceptance.", "",
             "| Package | Version | Commit / source | Module README |", "| --- | --- | --- | --- |"]
    for name, package in sorted(indexed.items()):
        readme = sources[name].read_file("README.md", 1024 * 1024)
        link = "Read installed source"
        if readme is not None:
            target_ref = "references/packages/" + name + ".md"
            desired[target_ref] = readme
            link = "[README](packages/" + name + ".md)"
        provenance = package["gitHash"] or package["source"]
        lines.append(f"| {name} | {package['version']} | `{provenance}` | {link} |")
    desired["references/installed-packages.md"] = ("\n".join(lines) + "\n").encode("utf-8")
    desired["references/installed-packages.json"] = encode({"schemaVersion": SCHEMA, "packages": indexed})
    desired = {name: guidance_bytes(name, data) for name, data in desired.items()}
    if sum(map(len, desired.values())) > MAX_BYTES or len(desired) > 512:
        raise Conflict("Generated guidance exceeds its bounded size")
    target = plain(project / ".agents/skills/zeroengine")
    previous = None
    if target.exists():
        if not target.is_dir() or not (target / RECEIPT).is_file():
            raise Conflict("Preserve existing unowned project guidance")
        previous = load(target / RECEIPT)
        if previous.get("schemaVersion") != SCHEMA:
            raise Conflict("Preserve unknown Skill receipt schema")
        if version(previous.get("toolVersion")) > version(tool["version"]):
            raise Conflict("Preserve guidance from a newer AI Support version")
        if (previous.get("toolVersion") == tool["version"] and previous.get("toolGitHash") and
                previous["toolGitHash"] != tool["gitHash"] and not accept_current_commit):
            raise Conflict("Review this installed same-version commit, then use --accept-current-commit")
        for path, checksum in previous.get("files", {}).items():
            leaf = target / relative(path)
            if not leaf.is_file() or not matches_checkout_digest(path, read(leaf), checksum):
                raise Conflict("Preserve locally modified managed guidance: " + path)
    owned = set(previous.get("files", {})) if previous else set()
    for name in desired:
        if (target / name).exists() and name not in owned:
            raise Conflict("Preserve an unowned file at a generated path: " + name)
    receipt = dict(previous or {})
    for path, data, field, snap_sha in (
        (manifest_path, manifest_data, "manifestSha256", manifest_sha256),
        (lock_path, lock_data, "lockSha256", lock_sha256),
    ):
        if not matches_checkout_digest(path.name, data, receipt.get(field)):
            receipt[field] = snap_sha
    receipt.update({
        "schemaVersion": SCHEMA,
        "toolVersion": tool["version"],
        "toolGitHash": tool["gitHash"],
        "packageCount": len(indexed),
        "versionSplit": version_split,
        "files": {name: digest(data) for name, data in sorted(desired.items())},
    })
    desired[RECEIPT] = encode(receipt)
    touched = sorted(set(desired) | owned)
    before = {name: read(target / name) if (target / name).is_file() else None for name in touched}
    for name, data in desired.items():
        existing = before[name]
        if existing is not None and guidance_bytes(name, existing) == data:
            desired[name] = existing
    changed = [name for name in touched if before[name] != desired.get(name)]
    return {
        "target": target,
        "desired": desired,
        "before": before,
        "changed": changed,
        "packages": len(indexed),
        "versionSplit": version_split,
        "inputs": {manifest_path: manifest_sha256, lock_path: lock_sha256},
        "archiveProject": project,
    }


def prepare(project: Path, snapshot_path: Path, *, allow_version_split=False,
            include_local_trials=False, accept_current_commit=False):
    collected = collect_from_snapshot(project, snapshot_path, include_local_trials=include_local_trials)
    return render_guidance(
        collected,
        allow_version_split=allow_version_split,
        accept_current_commit=accept_current_commit,
    )


def prepare_from_locked_artifacts(
    project: Path,
    *,
    cache_dirs: tuple[Path, ...] = (),
    source_dirs: tuple[Path, ...] = (),
    allow_version_split: bool = False,
    include_local_trials: bool = False,
    accept_current_commit: bool = False,
    check_self_bytes: bool = True,
):
    collected = collect_from_locked_artifacts(
        project,
        cache_dirs=cache_dirs,
        source_dirs=source_dirs,
        include_local_trials=include_local_trials,
    )
    return render_guidance(
        collected,
        allow_version_split=allow_version_split,
        accept_current_commit=accept_current_commit,
        check_self_bytes=check_self_bytes,
    )


def prepare_remove(project: Path):
    target = plain(project.resolve() / ".agents/skills/zeroengine")
    empty = {"target": target, "desired": {}, "before": {}, "changed": [],
             "packages": 0, "versionSplit": False, "inputs": {}}
    if not target.exists():
        return empty
    receipt_path = target / RECEIPT
    if not receipt_path.is_file():
        raise Conflict("Preserve existing unowned project guidance")
    receipt = load(receipt_path)
    if receipt.get("schemaVersion") != SCHEMA:
        raise Conflict("Preserve unknown Skill receipt schema")
    if version(receipt.get("toolVersion")) > version(TOOL_VERSION):
        raise Conflict("Preserve guidance from a newer ZE Agent version")
    files = receipt.get("files")
    if not isinstance(files, dict) or not 1 <= len(files) <= 512 or "SKILL.md" not in files:
        raise Conflict("Preserve an incomplete managed-file receipt")
    before = {}
    for name, checksum in files.items():
        name = relative(name)
        if name == RECEIPT or not re.fullmatch(r"[a-f0-9]{64}", checksum or ""):
            raise Conflict("Preserve an invalid managed-file receipt")
        data = read(target / name)
        if not matches_checkout_digest(name, data, checksum):
            raise Conflict("Preserve locally modified managed guidance: " + name)
        before[name] = data
    if sum(map(len, before.values())) > MAX_BYTES:
        raise Conflict("Managed guidance exceeds its bounded size")
    before[RECEIPT] = read(receipt_path)
    return {**empty, "before": before, "changed": sorted(before),
            "inputs": {receipt_path: digest(before[RECEIPT])}}


def prune_empty_guidance_directories(plan):
    target = plan["target"]
    for name in sorted(plan["changed"], key=lambda value: value.count("/"), reverse=True):
        directory = (target / name).parent
        while directory == target or target in directory.parents:
            try:
                plain(directory).rmdir()
            except OSError:
                break
            directory = directory.parent


def replace(path: Path, data: bytes):
    plain(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_name("." + path.name + ".zeroengine-" + uuid.uuid4().hex)
    try:
        with temporary.open("xb") as stream:
            stream.write(data)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        if temporary.exists():
            temporary.unlink()


def apply(plan):
    target, desired, before = plan["target"], plan["desired"], plan["before"]
    if not plan["changed"]:
        return
    recovery = Path(tempfile.mkdtemp(prefix="zeroengine-skill-recovery-"))
    for name, data in before.items():
        if data is not None:
            leaf = recovery / name
            leaf.parent.mkdir(parents=True, exist_ok=True)
            leaf.write_bytes(data)
    (recovery / "transaction.json").write_bytes(encode({"target": str(target), "files": plan["changed"]}))
    written = []
    keep_recovery = False
    target_existed = target.exists()
    try:
        for path, checksum in plan["inputs"].items():
            if digest(read(path)) != checksum:
                raise Conflict("Package inputs changed after preview")
        project = plan.get("archiveProject")
        if project is not None:
            check_archive_delivery(project, load(project / "Packages/manifest.json"), load(project / "Packages/packages-lock.json"))
        for name in plan["changed"]:
            leaf = target / name
            current = read(leaf) if leaf.is_file() else None
            if current != before[name]:
                raise Conflict("Guidance changed after preview: " + name)
        # Receipt is last; interrupted transactions cannot impersonate a clean sync.
        for name in sorted(plan["changed"], key=lambda name: (name == RECEIPT, name)):
            leaf = target / name
            if (read(leaf) if leaf.is_file() else None) != before[name]:
                raise Conflict("Preserve a concurrent guidance write: " + name)
            if name in desired:
                replace(leaf, desired[name])
            else:
                plain(leaf).unlink()
            written.append(name)
        for name, data in desired.items():
            if read(target / name) != data:
                raise Conflict("Guidance readback changed: " + name)
    except BaseException:
        for name in reversed(written):
            leaf = target / name
            current = read(leaf) if leaf.is_file() else None
            if current != desired.get(name):
                keep_recovery = True
                continue
            try:
                if before[name] is None:
                    if leaf.exists():
                        leaf.unlink()
                else:
                    replace(leaf, before[name])
            except BaseException:
                keep_recovery = True
        if not target_existed:
            for name in sorted(plan["changed"], key=lambda name: name.count("/"), reverse=True):
                directory = (target / name).parent
                while directory == target or target in directory.parents:
                    try:
                        directory.rmdir()
                    except OSError:
                        break
                    directory = directory.parent
        if keep_recovery:
            raise Conflict("Preserved a concurrent write; recovery preimages: " + str(recovery))
        raise
    finally:
        if not keep_recovery:
            resolved = plain(recovery.resolve())
            if resolved.parent != Path(tempfile.gettempdir()).resolve() or not resolved.name.startswith("zeroengine-skill-recovery-"):
                raise Conflict("Preserve an unexpected recovery path")
            shutil.rmtree(resolved)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, required=True)
    parser.add_argument("--snapshot", type=Path)
    parser.add_argument("--from-locked-artifacts", action="store_true",
                        help="Collect package guidance directly from verified locked artifacts without launching Unity.")
    parser.add_argument("--cache-dir", type=Path, action="append", default=[],
                        help="Optional tarball/artifact cache directory for --from-locked-artifacts.")
    parser.add_argument("--source-dir", type=Path, action="append", default=[],
                        help="Optional package source directory for --from-locked-artifacts.")
    parser.add_argument("--remove", action="store_true", help="Remove only unchanged generated Skill files; does not uninstall UPM packages.")
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--apply", action="store_true")
    action.add_argument("--check", action="store_true")
    parser.add_argument("--allow-version-split", action="store_true")
    parser.add_argument("--include-local-trials", action="store_true")
    parser.add_argument("--accept-current-commit", action="store_true")
    args = parser.parse_args()
    try:
        if args.remove:
            if (args.snapshot or args.from_locked_artifacts or args.allow_version_split
                    or args.include_local_trials or args.accept_current_commit):
                raise Conflict("Removal uses the managed-file receipt, not synchronization flags")
            plan = prepare_remove(args.project)
            if args.apply and plain(Path(__file__).resolve()).is_relative_to(plan["target"]):
                raise Conflict("Run the installed ZE Agent Tools~/sync_skill.py before removing its generated Skill; do not delete the running copy")
        elif args.from_locked_artifacts:
            if args.snapshot is not None:
                raise Conflict("Choose either --snapshot or --from-locked-artifacts, not both")
            plan = prepare_from_locked_artifacts(
                args.project,
                cache_dirs=tuple(p.resolve() for p in args.cache_dir),
                source_dirs=tuple(p.resolve() for p in args.source_dir),
                allow_version_split=args.allow_version_split,
                include_local_trials=args.include_local_trials,
                accept_current_commit=args.accept_current_commit,
            )
        else:
            if args.snapshot is None:
                raise Conflict("Synchronization requires --snapshot or --from-locked-artifacts")
            plan = prepare(args.project, args.snapshot, allow_version_split=args.allow_version_split,
                           include_local_trials=args.include_local_trials, accept_current_commit=args.accept_current_commit)
        if args.apply:
            apply(plan)
            if args.remove:
                prune_empty_guidance_directories(plan)
        status = ("removed" if args.apply else "removal-available" if plan["changed"] else "absent") if args.remove else ("synchronized" if args.apply else "update-available" if plan["changed"] else "current")
        print(json.dumps({"status": status,
                          "target": str(plan["target"]), "changed": plan["changed"],
                          "packages": plan["packages"], "versionSplit": plan["versionSplit"]}, ensure_ascii=False))
        return 3 if args.check and plan["changed"] else 0
    except (Conflict, OSError, ValueError, KeyError, TypeError) as error:
        print(json.dumps({"status": "conflict", "reason": str(error)}, ensure_ascii=False))
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
