"""P0 baseline, consumer delivery estimator, and merge-map simulator for ZeroEngine slimming.

Read-only analysis tool with zero side effects on packages or consumer projects.
"""
from __future__ import annotations

import argparse
import collections
import gzip
import io
import json
from pathlib import Path
import re
import subprocess
import tarfile

AUTO_HOOK_MARKERS = (
    "RuntimeInitializeOnLoadMethod",
    "InitializeOnLoad",
    "CustomEditor(",
    "CustomPropertyDrawer(",
)
PUBLIC_TYPE_RE = re.compile(
    r"\bpublic\s+(?:static\s+|abstract\s+|sealed\s+|partial\s+|readonly\s+|ref\s+)*"
    r"(?:class|struct|interface|enum|record)\s+([A-Za-z0-9_]+)"
)
OBSOLETE_RE = re.compile(r"\[(?:System\.)?Obsolete\b")
GUID_RE = re.compile(r"^guid:\s*([0-9a-fA-F]{32})\s*$", re.MULTILINE)
INLINE_GUID_RE = re.compile(r"guid:\s*([0-9a-fA-F]{32})")
PKG_PATH_RE = re.compile(r"Packages/(com\.zerogamestudio\.[a-zA-Z0-9._-]+)")
LARGE_NON_CS_MIN_BYTES = 50 * 1024
CONSUMER_YAML_EXTS = frozenset({
    ".prefab", ".unity", ".asset", ".mat", ".controller", ".overridecontroller",
    ".playable", ".timeline", ".uxml", ".uss", ".shadergraph", ".shadersubgraph", ".vfx",
})


def load_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def find_graph_cycles(edges: dict[str, set[str]]) -> list[list[str]]:
    cycles: set[tuple[str, ...]] = set()
    visited: set[str] = set()
    active: list[str] = []

    def visit(node: str):
        if node in active:
            cycle = active[active.index(node):]
            rotations = [tuple(cycle[i:] + cycle[:i]) for i in range(len(cycle))]
            cycles.add(min(rotations))
            return
        if node in visited:
            return
        active.append(node)
        for nxt in sorted(edges.get(node, ())):
            if nxt in edges:
                visit(nxt)
        active.pop()
        visited.add(node)

    for node in sorted(edges):
        visit(node)
    return [list(c) for c in sorted(cycles)]


def topological_layers(nodes: set[str], deps: dict[str, set[str]]) -> tuple[list[list[str]], list[list[str]]]:
    """Return (layers, cycles) where layer 0 has zero internal dependencies."""
    filtered = {n: {d for d in deps.get(n, set()) if d in nodes and d != n} for n in nodes}
    cycles = find_graph_cycles(filtered)
    if cycles:
        return [], cycles
    remaining = {n: set(ds) for n, ds in filtered.items()}
    layers: list[list[str]] = []
    while remaining:
        ready = sorted(n for n, ds in remaining.items() if not ds)
        if not ready:
            break
        layers.append(ready)
        for n in ready:
            remaining.pop(n)
        ready_set = set(ready)
        for ds in remaining.values():
            ds -= ready_set
    return layers, []


def _is_preset_or_font_asset_meta(rel_lower: str) -> bool:
    if not rel_lower.endswith(".meta"):
        return False
    return (
        "runtime/presets/" in rel_lower
        or "samples~/presetstyles/" in rel_lower
        or ("fonts/" in rel_lower and (rel_lower.endswith("sdf.asset.meta") or rel_lower.endswith(".ttf.meta") or rel_lower.endswith(".otf.meta")))
    )


def _classify_asmdef(rel_posix: str, definition: dict) -> str:
    low = "/" + rel_posix.lower()
    plats = definition.get("includePlatforms") or []
    opt_refs = definition.get("optionalUnityReferences") or []
    name_low = str(definition.get("name", "")).lower()
    if "/samples~/" in low or "/samples/" in low:
        return "sample"
    if "TestAssemblies" in opt_refs or "/tests/" in low or "/test/" in low or ".tests" in name_low:
        return "test"
    if "Editor" in plats or "/editor/" in low:
        return "editor"
    return "runtime"


def inspect_repo(root: Path) -> dict:
    root = root.resolve()
    packages: dict[str, dict] = {}
    pkg_edges: dict[str, set[str]] = {}
    editor_ui_rt_refs: list[dict] = []

    for manifest_path in sorted(root.glob("com.zerogamestudio.*/package.json")):
        pkg_dir = manifest_path.parent
        name = pkg_dir.name
        manifest = load_json(manifest_path)
        raw_deps = manifest.get("dependencies") or {}
        ze_deps = sorted(d for d in raw_deps if d.startswith("com.zerogamestudio."))
        ext_deps = sorted(d for d in raw_deps if not d.startswith("com.zerogamestudio.") and not d.startswith("com.unity.modules."))
        builtin_deps = sorted(d for d in raw_deps if d.startswith("com.unity.modules."))
        pkg_edges[name] = set(ze_deps)

        total_bytes = 0
        file_count = 0
        cs_counts = {"runtime": 0, "editor": 0, "test": 0, "sample": 0}
        cs_lines = {"runtime": 0, "editor": 0, "test": 0, "sample": 0}
        asm_counts = {"runtime": 0, "editor": 0, "test": 0, "sample": 0}
        asm_entries: list[dict] = []
        auto_hooks: dict[str, list[str]] = collections.defaultdict(list)
        large_assets: list[dict] = []
        public_types: set[str] = set()
        obsolete_count = 0
        hardcoded_pkg_paths: set[str] = set()
        preset_font_guids: dict[str, str] = {}

        for path in sorted(p for p in pkg_dir.rglob("*") if p.is_file()):
            rel = path.relative_to(pkg_dir).as_posix()
            low = "/" + rel.lower()
            sz = path.stat().st_size
            file_count += 1
            total_bytes += sz

            is_sample = "/samples~/" in low or "/samples/" in low
            is_test = "/tests/" in low or "/test/" in low
            is_editor = "/editor/" in low
            cat = "sample" if is_sample else ("test" if is_test else ("editor" if is_editor else "runtime"))

            ext = path.suffix.lower()
            if ext == ".asmdef":
                ad = load_json(path)
                acat = _classify_asmdef(rel, ad)
                asm_counts[acat] += 1
                refs = ad.get("references") or []
                asm_entries.append({
                    "name": ad.get("name", ""),
                    "path": rel,
                    "category": acat,
                    "defineConstraints": ad.get("defineConstraints") or [],
                    "versionDefines": ad.get("versionDefines") or [],
                })
                if acat == "runtime" and any("EditorUI" in str(r) for r in refs):
                    editor_ui_rt_refs.append({"package": name, "path": rel, "assembly": ad.get("name", "")})
            elif ext == ".cs":
                text = path.read_text(encoding="utf-8-sig", errors="ignore")
                cs_counts[cat] += 1
                cs_lines[cat] += len(text.splitlines())
                if not is_test and not is_sample:
                    for marker in AUTO_HOOK_MARKERS:
                        if marker in text:
                            auto_hooks[marker].append(rel)
                    public_types.update(PUBLIC_TYPE_RE.findall(text))
                    obsolete_count += len(OBSOLETE_RE.findall(text))
                for match in PKG_PATH_RE.findall(text):
                    hardcoded_pkg_paths.add(match)
            elif ext in (".shader", ".hlsl", ".cginc", ".uxml", ".uss"):
                text = path.read_text(encoding="utf-8-sig", errors="ignore")
                for match in PKG_PATH_RE.findall(text):
                    hardcoded_pkg_paths.add(match)
            elif ext == ".meta":
                if _is_preset_or_font_asset_meta(low):
                    meta_txt = path.read_text(encoding="utf-8-sig", errors="ignore")
                    gm = GUID_RE.search(meta_txt)
                    if gm:
                        preset_font_guids[gm.group(1).lower()] = rel[:-5]
            elif sz >= LARGE_NON_CS_MIN_BYTES:
                large_assets.append({"path": rel, "bytes": sz})

        packages[name] = {
            "version": manifest.get("version", ""),
            "unity": manifest.get("unity", ""),
            "files": file_count,
            "bytes": total_bytes,
            "csCounts": cs_counts,
            "csLines": cs_lines,
            "asmCounts": asm_counts,
            "asmTotal": sum(asm_counts.values()),
            "assemblies": asm_entries,
            "zeDependencies": ze_deps,
            "externalDependencies": ext_deps,
            "builtinModules": builtin_deps,
            "autoHooks": {k: sorted(v) for k, v in sorted(auto_hooks.items())},
            "largeNonCsAssets": sorted(large_assets, key=lambda x: x["bytes"], reverse=True),
            "publicTypeCount": len(public_types),
            "obsoleteCount": obsolete_count,
            "hardcodedPackagePaths": sorted(hardcoded_pkg_paths),
            "presetFontGuids": preset_font_guids,
        }

    # Filter edges to known packages for cycle check
    known_edges = {k: {d for d in ds if d in packages} for k, ds in pkg_edges.items()}
    pkg_cycles = find_graph_cycles(known_edges)

    totals = {
        "packages": len(packages),
        "files": sum(p["files"] for p in packages.values()),
        "bytes": sum(p["bytes"] for p in packages.values()),
        "csFiles": sum(sum(p["csCounts"].values()) for p in packages.values()),
        "csLines": sum(sum(p["csLines"].values()) for p in packages.values()),
        "rtCsLines": sum(p["csLines"]["runtime"] for p in packages.values()),
        "edCsLines": sum(p["csLines"]["editor"] for p in packages.values()),
        "testCsLines": sum(p["csLines"]["test"] for p in packages.values()),
        "asmdefs": sum(p["asmTotal"] for p in packages.values()),
        "publicTypes": sum(p["publicTypeCount"] for p in packages.values()),
        "obsoleteCount": sum(p["obsoleteCount"] for p in packages.values()),
        "editorUiRuntimeRefCount": len(editor_ui_rt_refs),
        "packageCycleCount": len(pkg_cycles),
    }

    rev = subprocess.run(["git", "-C", str(root), "rev-parse", "HEAD"], capture_output=True, text=True)
    return {
        "root": str(root),
        "sourceRevision": rev.stdout.strip() if rev.returncode == 0 else None,
        "totals": totals,
        "packageCycles": pkg_cycles,
        "editorUiRuntimeRefs": editor_ui_rt_refs,
        "packages": packages,
    }


def _repack_consumer_v1_metrics(tgz_path: Path, keep_tests: bool) -> dict:
    orig_tgz = tgz_path.stat().st_size
    orig_unc = 0
    kept_unc = 0
    orig_asm = 0
    kept_asm = 0
    excluded_files = 0
    asmdef_names: set[str] = set()
    asmdef_guids: set[str] = set()
    font_guids: dict[str, str] = {}

    buf = io.BytesIO()
    with tarfile.open(tgz_path, "r:gz") as src, tarfile.open(fileobj=buf, mode="w") as dst:
        for member in src.getmembers():
            rel = member.name.replace("\\", "/")
            sub = rel[len("package/"):] if rel.startswith("package/") else rel
            is_root_test = sub == "Tests" or sub == "Tests.meta" or sub.startswith("Tests/")
            if member.isfile():
                orig_unc += member.size
                data = src.extractfile(member).read()
                low = sub.lower()
                if low.endswith(".asmdef"):
                    orig_asm += 1
                    try:
                        ad = json.loads(data.decode("utf-8-sig", errors="ignore"))
                        if ad.get("name"):
                            asmdef_names.add(ad["name"])
                    except Exception:
                        pass
                elif low.endswith(".meta"):
                    meta_txt = data.decode("utf-8-sig", errors="ignore")
                    gm = GUID_RE.search(meta_txt)
                    if gm:
                        g = gm.group(1).lower()
                        if low.endswith(".asmdef.meta"):
                            asmdef_guids.add(g)
                        if _is_preset_or_font_asset_meta(low):
                            font_guids[g] = sub[:-5]
                if is_root_test and not keep_tests:
                    excluded_files += 1
                    continue
                kept_unc += len(data)
                if low.endswith(".asmdef"):
                    kept_asm += 1
                info = tarfile.TarInfo(member.name)
                info.size = len(data)
                info.mode = member.mode
                dst.addfile(info, io.BytesIO(data))
    packed = gzip.compress(buf.getvalue(), compresslevel=6, mtime=0) if not keep_tests else tgz_path.read_bytes()
    return {
        "origTgzBytes": orig_tgz,
        "consumerV1TgzBytes": len(packed),
        "origUncBytes": orig_unc,
        "consumerV1UncBytes": kept_unc,
        "origAsmdefs": orig_asm,
        "consumerV1Asmdefs": kept_asm,
        "excludedFileCount": excluded_files,
        "asmdefNames": sorted(asmdef_names),
        "asmdefGuids": sorted(asmdef_guids),
        "fontGuids": font_guids,
    }


def inspect_consumer(name: str, project_root: Path, scan_assets: bool = True) -> dict:
    project_root = project_root.resolve()
    manifest_path = project_root / "Packages" / "manifest.json"
    if not manifest_path.is_file():
        raise FileNotFoundError(f"Missing Packages/manifest.json under {project_root}")
    manifest = load_json(manifest_path)
    lock_path = project_root / "Packages" / "packages-lock.json"
    lock = load_json(lock_path) if lock_path.is_file() else {"dependencies": {}}
    deps = manifest.get("dependencies") or {}
    testables = sorted(manifest.get("testables") or [])
    ze_testables = [t for t in testables if t.startswith("com.zerogamestudio.")]
    testable_set = set(ze_testables)

    ze_packages: dict[str, dict] = {}
    asm_name_to_pkg: dict[str, str] = {}
    asm_guid_to_pkg: dict[str, str] = {}
    all_font_guids: dict[str, tuple[str, str]] = {}

    for pkg_id, spec in sorted(deps.items()):
        if not pkg_id.startswith("com.zerogamestudio."):
            continue
        source_kind = lock.get("dependencies", {}).get(pkg_id, {}).get("source", "unknown")
        entry = {
            "spec": spec,
            "source": source_kind,
            "isTestable": pkg_id in testable_set,
        }
        if isinstance(spec, str) and spec.startswith("file:") and spec.endswith(".tgz"):
            tgz = project_root / "Packages" / spec[len("file:"):]
            if tgz.is_file():
                metrics = _repack_consumer_v1_metrics(tgz, keep_tests=pkg_id in testable_set)
                entry.update({k: v for k, v in metrics.items() if k not in ("asmdefNames", "asmdefGuids", "fontGuids")})
                for an in metrics["asmdefNames"]:
                    asm_name_to_pkg[an] = pkg_id
                for ag in metrics["asmdefGuids"]:
                    asm_guid_to_pkg[ag] = pkg_id
                for fg, fpath in metrics["fontGuids"].items():
                    all_font_guids[fg] = (pkg_id, fpath)
        ze_packages[pkg_id] = entry

    # Optional consumer scan for asmdef references and preset font GUID usage
    asm_ref_counts: dict[str, int] = collections.Counter()
    font_guid_hits: list[dict] = []
    if scan_assets and (asm_name_to_pkg or all_font_guids):
        scan_roots = [project_root / "Assets"]
        pkg_dir = project_root / "Packages"
        if pkg_dir.is_dir():
            for child in pkg_dir.iterdir():
                if child.is_dir() and child.name.startswith("com.zerogamestudio.pob."):
                    scan_roots.append(child)
        for sroot in scan_roots:
            if not sroot.is_dir():
                continue
            for p in sroot.rglob("*.asmdef"):
                try:
                    ad = load_json(p)
                except Exception:
                    continue
                for ref in ad.get("references") or []:
                    target = None
                    if isinstance(ref, str) and ref.startswith("GUID:"):
                        target = asm_guid_to_pkg.get(ref[5:].lower())
                    elif isinstance(ref, str):
                        target = asm_name_to_pkg.get(ref)
                    if target:
                        asm_ref_counts[target] += 1
            if all_font_guids:
                for p in sroot.rglob("*"):
                    if not p.is_file() or p.suffix.lower() not in CONSUMER_YAML_EXTS:
                        continue
                    if p.stat().st_size > 20 * 1024 * 1024:
                        continue
                    txt = p.read_text(encoding="utf-8", errors="ignore")
                    for g in set(INLINE_GUID_RE.findall(txt)):
                        gl = g.lower()
                        if gl in all_font_guids:
                            pkg_id, fpath = all_font_guids[gl]
                            font_guid_hits.append({
                                "consumerAsset": p.relative_to(project_root).as_posix(),
                                "package": pkg_id,
                                "fontPath": fpath,
                                "guid": gl,
                            })

    archive_pkgs = [v for v in ze_packages.values() if "origTgzBytes" in v]
    orig_tgz = sum(v["origTgzBytes"] for v in archive_pkgs)
    v1_tgz = sum(v["consumerV1TgzBytes"] for v in archive_pkgs)
    orig_unc = sum(v["origUncBytes"] for v in archive_pkgs)
    v1_unc = sum(v["consumerV1UncBytes"] for v in archive_pkgs)
    orig_asm = sum(v["origAsmdefs"] for v in archive_pkgs)
    v1_asm = sum(v["consumerV1Asmdefs"] for v in archive_pkgs)

    for pkg_id, entry in ze_packages.items():
        entry["directConsumerAsmdefRefs"] = asm_ref_counts.get(pkg_id, 0)

    return {
        "name": name,
        "root": str(project_root),
        "zePackageCount": len(ze_packages),
        "zeArchivePackageCount": len(archive_pkgs),
        "zeTestables": ze_testables,
        "deliverySimulation": {
            "origTgzBytes": orig_tgz,
            "consumerV1TgzBytes": v1_tgz,
            "tgzDeltaPct": round((v1_tgz - orig_tgz) / orig_tgz * 100, 2) if orig_tgz else 0.0,
            "origUncBytes": orig_unc,
            "consumerV1UncBytes": v1_unc,
            "uncDeltaPct": round((v1_unc - orig_unc) / orig_unc * 100, 2) if orig_unc else 0.0,
            "origAsmdefs": orig_asm,
            "consumerV1Asmdefs": v1_asm,
            "asmDeltaPct": round((v1_asm - orig_asm) / orig_asm * 100, 2) if orig_asm else 0.0,
        },
        "presetFontGuidHits": font_guid_hits,
        "packages": ze_packages,
    }


def simulate_merge(repo_report: dict, merge_map: dict, consumers: dict[str, dict] | None = None) -> dict:
    repo_pkgs = repo_report["packages"]
    targets = merge_map.get("targets") or {}
    legacy_pkg = merge_map.get("legacyPackage")

    errors: list[str] = []
    source_to_target: dict[str, str] = {}
    for target_id, spec in targets.items():
        sources = spec.get("sources") or []
        if not sources:
            errors.append(f"Target has no sources: {target_id}")
        for src in sources:
            if src in source_to_target:
                errors.append(f"Duplicate source {src} in {source_to_target[src]} and {target_id}")
            source_to_target[src] = target_id
            if src not in repo_pkgs:
                errors.append(f"Unknown source package not in repo: {src}")

    missing_sources = sorted(set(repo_pkgs) - set(source_to_target))
    if missing_sources:
        errors.append(f"Unmapped repo packages: {missing_sources}")

    # Build merged ZE internal deps & external deps
    merged_deps: dict[str, set[str]] = {}
    merged_ext_deps: dict[str, set[str]] = {}
    hook_warnings: list[dict] = []
    sdk_leaks: list[dict] = []

    for target_id, spec in sorted(targets.items()):
        sources = [s for s in spec.get("sources", []) if s in repo_pkgs]
        opt_ext = spec.get("optionalExternalModules") or {}
        zdeps: set[str] = set()
        edeps: set[str] = set()
        hooked_sources: list[dict] = []
        for s in sources:
            p = repo_pkgs[s]
            for d in p["zeDependencies"]:
                if d in source_to_target:
                    mapped = source_to_target[d]
                    if mapped != target_id:
                        zdeps.add(mapped)
            for ed in p["externalDependencies"]:
                if s in opt_ext.get(ed, []):
                    continue
                edeps.add(ed)
            if p["autoHooks"]:
                hooked_sources.append({"source": s, "hooks": list(p["autoHooks"].keys())})
        merged_deps[target_id] = zdeps
        merged_ext_deps[target_id] = edeps
        if len(sources) > 1 and hooked_sources:
            hook_warnings.append({
                "target": target_id,
                "sourceCount": len(sources),
                "hookedSources": hooked_sources,
                "gates": spec.get("gates", []),
            })
        if target_id != legacy_pkg and legacy_pkg and legacy_pkg in zdeps:
            errors.append(f"Non-legacy target depends on legacy bundle: {target_id}")

    non_legacy_nodes = {t for t in targets if t != legacy_pkg}
    layers, cycles = topological_layers(non_legacy_nodes, merged_deps)
    if cycles:
        errors.append(f"Merged package graph contains cycles: {cycles}")

    # Compute transitive external dependency closures before vs after merge
    def closure_ext(nodes_deps: dict[str, set[str]], nodes_ext: dict[str, set[str]], start: str) -> set[str]:
        seen = {start}
        stack = [start]
        out: set[str] = set()
        while stack:
            cur = stack.pop()
            out.update(nodes_ext.get(cur, ()))
            for nxt in nodes_deps.get(cur, ()):
                if nxt not in seen:
                    seen.add(nxt)
                    stack.append(nxt)
        return out

    orig_ze_deps = {k: set(v["zeDependencies"]) for k, v in repo_pkgs.items()}
    orig_ext_deps = {k: set(v["externalDependencies"]) for k, v in repo_pkgs.items()}
    for src, target_id in sorted(source_to_target.items()):
        if src not in repo_pkgs or src == legacy_pkg:
            continue
        before = closure_ext(orig_ze_deps, orig_ext_deps, src)
        after = closure_ext(merged_deps, merged_ext_deps, target_id)
        added = sorted(after - before)
        if added:
            sdk_leaks.append({"source": src, "target": target_id, "addedExternalDeps": added})

    consumer_impacts: dict[str, dict] = {}
    for cname, creport in sorted((consumers or {}).items()):
        installed_ze = {p for p in creport["packages"] if p in source_to_target}
        mapped_targets = sorted({source_to_target[p] for p in installed_ze})
        # Also include transitive merged targets required by mapped_targets
        needed_targets = set(mapped_targets)
        stack = list(mapped_targets)
        while stack:
            cur = stack.pop()
            for dep in merged_deps.get(cur, ()):
                if dep not in needed_targets:
                    needed_targets.add(dep)
                    stack.append(dep)
        delivered_sources = sorted({s for t in needed_targets for s in targets[t]["sources"] if s in repo_pkgs})
        added_modules = sorted(set(delivered_sources) - installed_ze)
        added_bytes = sum(repo_pkgs[m]["bytes"] for m in added_modules)
        added_asm = sum(repo_pkgs[m]["asmTotal"] for m in added_modules)
        consumer_impacts[cname] = {
            "beforePackages": len(installed_ze),
            "afterPackages": len(needed_targets),
            "packageDeltaPct": round((len(needed_targets) - len(installed_ze)) / len(installed_ze) * 100, 2) if installed_ze else 0.0,
            "deliveredSourceModules": len(delivered_sources),
            "addedModules": added_modules,
            "addedModuleBytes": added_bytes,
            "addedModuleAsmdefs": added_asm,
        }

    return {
        "schemaVersion": 1,
        "mapName": merge_map.get("name", ""),
        "valid": not errors and not sdk_leaks,
        "errors": errors,
        "summary": {
            "beforePackages": len(repo_pkgs),
            "afterPackages": len(targets),
            "packageDeltaPct": round((len(targets) - len(repo_pkgs)) / len(repo_pkgs) * 100, 2) if repo_pkgs else 0.0,
            "nonLegacyLayers": len(layers),
            "internalDependencyEdges": sum(len(ds) for t, ds in merged_deps.items() if t != legacy_pkg),
            "sdkLeakCount": len(sdk_leaks),
            "autoHookCollisionGroups": len(hook_warnings),
        },
        "topologicalLayers": layers,
        "cycles": cycles,
        "sdkLeaks": sdk_leaks,
        "autoHookCollisionWarnings": hook_warnings,
        "consumerImpacts": consumer_impacts,
    }


def _parse_consumers(items: list[str]) -> list[tuple[str, Path]]:
    out = []
    for raw in items:
        if "=" not in raw:
            raise ValueError(f"Consumer must use NAME=PATH format: {raw}")
        cname, cpath = raw.split("=", 1)
        out.append((cname.strip(), Path(cpath.strip())))
    return out


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)

    p_base = sub.add_parser("baseline", help="Generate P0 ZeroEngine & consumer baseline metrics")
    p_base.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    p_base.add_argument("--consumer", action="append", default=[], metavar="NAME=PATH")
    p_base.add_argument("--no-asset-scan", action="store_true")
    p_base.add_argument("--output", type=Path, required=True)

    p_sim = sub.add_parser("simulate-merge", help="Validate a package consolidation map against repo & consumers")
    p_sim.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    p_sim.add_argument("--map", type=Path, required=True)
    p_sim.add_argument("--consumer", action="append", default=[], metavar="NAME=PATH")
    p_sim.add_argument("--output", type=Path, required=True)
    p_sim.add_argument("--check", action="store_true", help="Exit nonzero on structural errors or cycles")

    args = parser.parse_args()
    repo_report = inspect_repo(args.root)
    scan_assets = (args.command == "baseline") and not getattr(args, "no_asset_scan", False)
    consumers = {}
    for cname, cpath in _parse_consumers(args.consumer):
        consumers[cname] = inspect_consumer(cname, cpath, scan_assets=scan_assets)

    if args.command == "baseline":
        result = {"schemaVersion": 1, "repo": repo_report, "consumers": consumers}
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(json.dumps({"totals": repo_report["totals"], "consumers": {k: v["deliverySimulation"] for k, v in consumers.items()}, "output": str(args.output)}))
        return 0

    merge_map = load_json(args.map)
    sim = simulate_merge(repo_report, merge_map, consumers)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(sim, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"valid": sim["valid"], "summary": sim["summary"], "consumerImpacts": sim["consumerImpacts"], "output": str(args.output)}))
    return 1 if args.check and not sim["valid"] else 0


if __name__ == "__main__":
    raise SystemExit(main())
