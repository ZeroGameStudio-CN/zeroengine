"""Inspect a ZeroEngine package set without importing Unity or changing consumers."""

import argparse
import collections
import json
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET

from unity_baseline import MINIMUM_UNITY, unity_version


CANONICAL_REPOSITORY = "https://github.com/ZeroGameStudio-CN/zeroengine.git"

EXTERNAL_ASSEMBLY_PACKAGES = {
    "Unity.Addressables": ("com.unity.addressables",),
    "Unity.ResourceManager": ("com.unity.addressables", "com.unity.localization"),
    "Unity.Burst": ("com.unity.burst",),
    "Unity.Cinemachine": ("com.unity.cinemachine",),
    "Unity.Collections": ("com.unity.collections",),
    "Unity.InputSystem": ("com.unity.inputsystem",),
    "Unity.InputSystem.TestFramework": ("com.unity.inputsystem",),
    "Unity.Localization": ("com.unity.localization",),
    "Unity.Localization.Editor": ("com.unity.localization",),
    "Unity.Mathematics": (
        "com.unity.mathematics",
        "com.unity.cinemachine",
        "com.unity.burst",
        "com.unity.collections",
        "com.unity.render-pipelines.universal",
    ),
    "Unity.Netcode.Runtime": ("com.unity.netcode.gameobjects",),
    "Unity.Netcode.Editor": ("com.unity.netcode.gameobjects",),
    "Unity.Newtonsoft.Json": ("com.unity.nuget.newtonsoft-json",),
    "Unity.Pipeline.Attributes": ("com.unity.pipeline",),
    "Unity.RenderPipelines.Core.Runtime": (
        "com.unity.render-pipelines.universal",
        "com.unity.render-pipelines.high-definition",
        "com.unity.render-pipelines.core",
    ),
    "Unity.RenderPipelines.HighDefinition.Runtime": ("com.unity.render-pipelines.high-definition",),
    "Unity.RenderPipelines.Universal.Runtime": ("com.unity.render-pipelines.universal",),
    "Unity.RenderPipelines.Universal.Editor": ("com.unity.render-pipelines.universal",),
    "Unity.Splines": ("com.unity.splines", "com.unity.cinemachine"),
    "Unity.TextMeshPro": ("com.unity.ugui", "com.unity.textmeshpro"),
    "Unity.Timeline": ("com.unity.timeline",),
    "Unity.ugui": ("com.unity.ugui",),
    "UnityEngine.UI": ("com.unity.ugui",),
}

_BUILTIN_DEFINE_PREFIXES = ("UNITY_", "ENABLE_", "NET_", "NETSTANDARD", "CSHARP_")
_BUILTIN_DEFINE_EXACT = frozenset({"DEVELOPMENT_BUILD", "DEBUG", "TRACE", "EDITOR"})
_DEFINE_LEX_RE = re.compile(r"\s*(?:(&&|\|\||!|\(|\)|[A-Za-z_][A-Za-z0-9_]*)|(\S))")


def _is_builtin_symbol(sym):
    return sym in _BUILTIN_DEFINE_EXACT or sym.startswith(_BUILTIN_DEFINE_PREFIXES)


def _parse_define_constraint(expr):
    """Parse Unity defineConstraint boolean expression (!, &&, ||, (), identifiers); return (ast, symbols) or None."""
    tokens = []
    for m in _DEFINE_LEX_RE.finditer(str(expr or "")):
        if m.group(2) is not None:
            return None
        tokens.append(m.group(1))
    if not tokens:
        return None
    pos = [0]
    syms = set()

    def parse_or():
        node = parse_and()
        if node is None:
            return None
        while pos[0] < len(tokens) and tokens[pos[0]] == "||":
            pos[0] += 1
            rhs = parse_and()
            if rhs is None:
                return None
            node = ("or", node, rhs)
        return node

    def parse_and():
        node = parse_not()
        if node is None:
            return None
        while pos[0] < len(tokens) and tokens[pos[0]] == "&&":
            pos[0] += 1
            rhs = parse_not()
            if rhs is None:
                return None
            node = ("and", node, rhs)
        return node

    def parse_not():
        if pos[0] < len(tokens) and tokens[pos[0]] == "!":
            pos[0] += 1
            sub = parse_not()
            return ("not", sub) if sub is not None else None
        if pos[0] < len(tokens) and tokens[pos[0]] == "(":
            pos[0] += 1
            inner = parse_or()
            if inner is None or pos[0] >= len(tokens) or tokens[pos[0]] != ")":
                return None
            pos[0] += 1
            return inner
        if pos[0] < len(tokens) and tokens[pos[0]] not in ("&&", "||", ")", "!"):
            tok = tokens[pos[0]]
            pos[0] += 1
            syms.add(tok)
            return ("sym", tok)
        return None

    ast = parse_or()
    if ast is None or pos[0] != len(tokens):
        return None
    return ast, syms


def _eval_define_ast(node, env):
    op = node[0]
    if op == "sym":
        return bool(env.get(node[1], False))
    if op == "not":
        return not _eval_define_ast(node[1], env)
    if op == "and":
        return _eval_define_ast(node[1], env) and _eval_define_ast(node[2], env)
    return _eval_define_ast(node[1], env) or _eval_define_ast(node[2], env)


def _constraint_requires_custom_define(expr):
    """Return True iff expr is False for EVERY builtin assignment when all custom defines are False."""
    parsed = _parse_define_constraint(expr)
    if parsed is None:
        return False
    ast, syms = parsed
    customs = [s for s in syms if not _is_builtin_symbol(s)]
    if not customs:
        return False
    builtins = sorted(s for s in syms if _is_builtin_symbol(s))
    if len(builtins) > 10:
        return False
    for mask in range(1 << len(builtins)):
        env = {b: bool((mask >> i) & 1) for i, b in enumerate(builtins)}
        if _eval_define_ast(ast, env):
            return False
    return True


def _has_optional_define_constraint(definition):
    constraints = definition.get("defineConstraints") or []
    return any(_constraint_requires_custom_define(expr) for expr in constraints)


def all_dependency_closure(seed_names, packages):
    found = set()
    pending = list(seed_names)
    while pending:
        current = pending.pop()
        if current not in packages:
            continue
        for dependency in packages[current]["manifest"].get("dependencies", {}):
            if dependency not in found:
                found.add(dependency)
                if dependency in packages:
                    pending.append(dependency)
    return found


def load_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def dependency_closure(name, packages):
    found = set()
    pending = [name]
    while pending:
        current = pending.pop()
        for dependency in packages[current]["manifest"].get("dependencies", {}):
            if dependency in packages and dependency not in found:
                found.add(dependency)
                pending.append(dependency)
    return found


def inspect(root):
    root = root.resolve()
    packages = {}
    findings = []
    assemblies = collections.defaultdict(list)
    assembly_directories = collections.defaultdict(list)
    assembly_guids = collections.defaultdict(list)
    asset_guids = collections.defaultdict(list)

    def finding(code, package, path, detail, severity="error"):
        findings.append(dict(code=code, package=package, path=path, detail=detail, severity=severity))

    for manifest_path in sorted(root.glob("com.zerogamestudio.*/package.json")):
        name = manifest_path.parent.name
        manifest = load_json(manifest_path)
        files = sorted(p for p in manifest_path.parent.rglob("*") if p.is_file())
        paths = [p.relative_to(root).as_posix() for p in files]
        packages[name] = dict(
            manifest=manifest,
            path=manifest_path.relative_to(root).as_posix(),
            runtimeSources=sum("/Runtime/" in p and p.endswith(".cs") for p in paths),
            editorSources=sum("/Editor/" in p and "/Tests/" not in p and p.endswith(".cs") for p in paths),
            testSources=sum("/Tests/" in p and p.endswith(".cs") for p in paths),
            assemblies=[],
        )
        for key in ("name", "version", "displayName", "description", "unity", "author", "license", "repository"):
            if not manifest.get(key):
                finding("metadata.missing", name, packages[name]["path"], key)
        if manifest.get("name") != name:
            finding("metadata.name", name, packages[name]["path"], manifest.get("name"))
        if manifest.get("unity"):
            try:
                if unity_version(manifest["unity"]) < MINIMUM_UNITY:
                    finding("metadata.unity-baseline", name, packages[name]["path"], "Requires Unity 6000.6 or newer")
            except (ValueError, TypeError):
                finding("metadata.unity-baseline", name, packages[name]["path"], "Invalid Unity minimum")
        repository = manifest.get("repository", {})
        if repository.get("url") != CANONICAL_REPOSITORY:
            finding("metadata.repository", name, packages[name]["path"], repository.get("url"))
        if repository.get("directory") != name:
            finding("metadata.directory", name, packages[name]["path"], repository.get("directory"))
        if not (manifest_path.parent / "README.md").is_file():
            finding("documentation.readme", name, packages[name]["path"], "Missing package README")
        for sample in manifest.get("samples", []):
            target = (manifest_path.parent / sample["path"]).resolve()
            if not target.is_relative_to(manifest_path.parent.resolve()) or not target.is_dir():
                finding("sample.path", name, packages[name]["path"], sample["path"])

        json_call_sites = []
        for source in files:
            parts = source.relative_to(manifest_path.parent).parts
            if source.suffix != ".cs" or not parts or parts[0] not in ("Runtime", "Editor") or "Tests" in parts:
                continue
            code = source.read_text(encoding="utf-8-sig")
            if any(re.search(r"\bJsonUtility\.(?:ToJson|FromJson|FromJsonOverwrite)\b", line)
                   and not line.lstrip().startswith("//") for line in code.splitlines()):
                json_call_sites.append(source.relative_to(root).as_posix())
        if json_call_sites and "com.unity.modules.jsonserialize" not in manifest.get("dependencies", {}):
            finding("dependency.jsonserialize", name, packages[name]["path"], json_call_sites)

        for path in files:
            relative = path.relative_to(root).as_posix()
            if path.suffix == ".meta":
                metadata = path.read_text(encoding="utf-8-sig")
                if not path.with_suffix("").exists() and "folderAsset: yes" not in metadata:
                    finding("asset.orphan-meta", name, relative, "Metadata has no source asset")
                match = re.search(r"^guid:\s*([a-fA-F0-9]{32})\s*$", metadata, re.MULTILINE)
                if match:
                    asset_guids[match[1].lower()].append(relative)
            if path.suffix != ".asmdef":
                continue
            assembly = load_json(path)
            entry = dict(package=name, path=relative, definition=assembly)
            assemblies[assembly["name"]].append(entry)
            assembly_directories[str(path.parent.relative_to(root))].append(relative)
            references = assembly.get("references", [])
            if (any(reference in ("UnityEditor.TestRunner", "UnityEngine.TestRunner") for reference in references)
                    and "/Tests/" not in relative
                    and "UNITY_INCLUDE_TESTS" not in assembly.get("defineConstraints", [])
                    and "com.unity.test-framework" not in manifest.get("dependencies", {})):
                finding("dependency.test-framework", name, relative, "Production assembly directly references Unity Test Framework")
            duplicate_references = [reference for reference, count in collections.Counter(references).items() if count > 1]
            if duplicate_references:
                finding("assembly.duplicate-reference", name, relative, duplicate_references)
            packages[name]["assemblies"].append(assembly["name"])
            meta = path.with_name(path.name + ".meta")
            if meta.is_file():
                match = re.search(r"^guid:\s*(\w+)", meta.read_text(encoding="utf-8-sig"), re.MULTILINE)
                if match:
                    assembly_guids[match[1].lower()].append(entry)

    for name, entries in assemblies.items():
        if len(entries) > 1:
            finding("assembly.duplicate", None, None, dict(name=name, paths=[x["path"] for x in entries]))
    for directory, paths in assembly_directories.items():
        if len(paths) > 1:
            finding("assembly.multiple-definitions", None, directory, paths)
    for guid, paths in asset_guids.items():
        if len(paths) > 1:
            finding("asset.duplicate-guid", None, None, dict(guid=guid, paths=paths))

    edges = collections.defaultdict(set)
    for name, package in packages.items():
        closure = dependency_closure(name, packages)
        full_closure = all_dependency_closure([name], packages)
        for dependency in package["manifest"].get("dependencies", {}):
            if dependency.startswith("com.zerogamestudio.") and dependency not in packages:
                finding("dependency.missing-package", name, package["path"], dependency)
        for assembly_name in package["assemblies"]:
            for entry in assemblies[assembly_name]:
                if entry["package"] != name:
                    continue
                definition = entry["definition"]
                has_optional_guard = _has_optional_define_constraint(definition)
                vd_packages = {
                    vd.get("name")
                    for vd in (definition.get("versionDefines") or [])
                    if isinstance(vd, dict) and isinstance(vd.get("name"), str) and vd.get("name")
                }
                eff_ext_closure = full_closure | vd_packages | all_dependency_closure(vd_packages, packages)
                for reference in definition.get("references", []):
                    targets = assembly_guids.get(reference[5:].lower(), []) if reference.startswith("GUID:") else assemblies.get(reference, [])
                    if not targets:
                        if reference.startswith("ZeroEngine") or reference.startswith("GUID:"):
                            finding("assembly.unresolved-internal", name, entry["path"], reference)
                        elif reference in EXTERNAL_ASSEMBLY_PACKAGES and "/Samples~/" not in entry["path"]:
                            allowed = EXTERNAL_ASSEMBLY_PACKAGES[reference]
                            if not any(pkg_id in eff_ext_closure for pkg_id in allowed):
                                code = "dependency.external-optional-undeclared" if has_optional_guard else "dependency.external-undeclared"
                                severity = "warning" if has_optional_guard else "error"
                                finding(
                                    code,
                                    name,
                                    entry["path"],
                                    dict(assembly=reference, packages=list(allowed), constraints=definition.get("defineConstraints", [])),
                                    severity,
                                )
                        continue
                    if len(targets) != 1:
                        continue
                    target = targets[0]
                    edges[assembly_name].add(target["definition"]["name"])
                    if target["package"] != name and target["package"] not in closure:
                        finding(
                            "dependency.optional-undeclared" if has_optional_guard else "dependency.undeclared",
                            name,
                            entry["path"],
                            dict(assembly=reference, package=target["package"], constraints=definition.get("defineConstraints", [])),
                            "warning" if has_optional_guard else "error",
                        )
                    target_platforms = target["definition"].get("includePlatforms", [])
                    editor_only = "Editor" in definition.get("includePlatforms", []) or "UNITY_EDITOR" in definition.get("defineConstraints", [])
                    if "Editor" in target_platforms and not editor_only:
                        finding("assembly.runtime-to-editor", name, entry["path"], reference)

    cycles = set()
    visited = set()
    active = []

    def visit(name):
        if name in active:
            cycle = active[active.index(name):]
            rotations = [tuple(cycle[i:] + cycle[:i]) for i in range(len(cycle))]
            cycles.add(min(rotations))
            return
        if name in visited:
            return
        active.append(name)
        for target in sorted(edges[name]):
            visit(target)
        active.pop()
        visited.add(name)

    for name in sorted(assemblies):
        visit(name)
    for cycle in sorted(cycles):
        finding("assembly.cycle", None, None, list(cycle))

    # Guard Portable .NET core/test csproj contracts against .asmdef drift and direct-runtime test compiles.
    for manifest_path in sorted(root.glob("com.zerogamestudio.*/package.json")):
        pkg_dir = manifest_path.parent
        pkg_name = pkg_dir.name
        tools_dir = pkg_dir / "Tools~"
        if not tools_dir.is_dir():
            continue
        pkg_asmdefs = {}
        for af in sorted((pkg_dir / "Runtime").rglob("*.asmdef")) if (pkg_dir / "Runtime").is_dir() else ():
            ad = load_json(af)
            if ad.get("name"):
                pkg_asmdefs[ad["name"]] = af
        for csproj in sorted(tools_dir.rglob("*.csproj")):
            rel = csproj.relative_to(root).as_posix()
            is_core = "/Tools~/PortableCore/" in f"/{rel}"
            is_test = "/Tools~/PortableTests/" in f"/{rel}" or "Motion.Tests" in rel
            if not is_core and not is_test:
                continue
            try:
                xml_root = ET.fromstring(csproj.read_text(encoding="utf-8-sig"))
            except ET.ParseError as exc:
                finding("portable.invalid-csproj", pkg_name, rel, str(exc))
                continue
            tfms = [e.text.strip() for e in xml_root.findall(".//TargetFramework") if e.text and e.text.strip()]
            lang = next((e.text.strip() for e in xml_root.findall(".//LangVersion") if e.text and e.text.strip()), None)
            asm_name = next((e.text.strip() for e in xml_root.findall(".//AssemblyName") if e.text and e.text.strip()), csproj.stem)
            compiles = [e.attrib["Include"].replace("\\", "/") for e in xml_root.findall(".//Compile") if e.attrib.get("Include")]
            proj_refs = [e.attrib["Include"].replace("\\", "/") for e in xml_root.findall(".//ProjectReference") if e.attrib.get("Include")]
            for ref in proj_refs:
                if not (csproj.parent / ref).resolve().is_file():
                    finding("portable.missing-project-ref", pkg_name, rel, ref)
            if is_test:
                direct_rt = [c for c in compiles if "/runtime/" in f"/{c.lower()}" or c.lower().startswith("../runtime/")]
                if direct_rt and not proj_refs:
                    finding("portable.test-direct-runtime", pkg_name, rel, direct_rt)
            if is_core:
                if "netstandard2.1" not in tfms:
                    finding("portable.core-target", pkg_name, rel, tfms)
                if lang and lang not in ("9.0", "9", "8.0", "8", "7.3"):
                    finding("portable.core-langversion", pkg_name, rel, lang)
                if asm_name in pkg_asmdefs:
                    af = pkg_asmdefs[asm_name]
                    child_roots = {p.parent.resolve() for p in af.parent.rglob("*.asmdef") if p.resolve() != af.resolve()}
                    owned = {
                        c.resolve() for c in af.parent.rglob("*.cs")
                        if not any(c.parent.resolve() == cr or cr in c.parent.resolve().parents for cr in child_roots)
                    }
                    actual = set()
                    for pat in compiles:
                        parts = pat.split("/")
                        up = 0
                        while up < len(parts) and parts[up] == "..":
                            up += 1
                        anchor = csproj.parent
                        for _ in range(up):
                            anchor = anchor.parent
                        rem = "/".join(parts[up:])
                        if not rem:
                            continue
                        matches = list(anchor.glob(rem)) if any(ch in rem for ch in "*?[") else ([anchor / rem] if (anchor / rem).is_file() else [])
                        for m in matches:
                            if m.is_file() and m.suffix.lower() == ".cs":
                                actual.add(m.resolve())
                    if owned != actual:
                        finding("portable.core-asmdef-drift", pkg_name, rel, dict(missing=len(owned - actual), extra=len(actual - owned)))
    return dict(schemaVersion=1, packages=packages, findings=findings)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--check", action="store_true", help="Return nonzero when error findings remain")
    arguments = parser.parse_args()
    report = inspect(arguments.root)
    revision = subprocess.run(["git", "-C", str(arguments.root), "rev-parse", "HEAD"], capture_output=True, text=True)
    report["sourceRevision"] = revision.stdout.strip() if revision.returncode == 0 else None
    report["scope"] = "Static package health; not proof of runtime behavior or consumer adoption"
    arguments.output.parent.mkdir(parents=True, exist_ok=True)
    arguments.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    counts = dict(collections.Counter(x["code"] for x in report["findings"]))
    print(json.dumps(dict(packages=len(report["packages"]), findings=counts, output=str(arguments.output))))
    return 1 if arguments.check and any(x["severity"] == "error" for x in report["findings"]) else 0


if __name__ == "__main__":
    raise SystemExit(main())
