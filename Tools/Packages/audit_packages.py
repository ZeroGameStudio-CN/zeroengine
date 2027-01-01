"""Inspect a ZeroEngine package set without importing Unity or changing consumers."""

import argparse
import collections
import hashlib
import json
from pathlib import Path
import re
import struct
import subprocess
import sys
import xml.etree.ElementTree as ET

from unity_baseline import MINIMUM_UNITY, unity_version

_REGISTRY_PREVIEW_DIR = Path(__file__).resolve().parent / "registry-preview"
if str(_REGISTRY_PREVIEW_DIR) not in sys.path:
    sys.path.insert(0, str(_REGISTRY_PREVIEW_DIR))
import sign_release as _sign_release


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


_POSIX_IL2CPP_ENVS = (
    ("OSX", {"ENABLE_IL2CPP": True, "UNITY_STANDALONE_OSX": True}),
    ("Linux", {"ENABLE_IL2CPP": True, "UNITY_STANDALONE_LINUX": True}),
    ("Android", {"ENABLE_IL2CPP": True, "UNITY_ANDROID": True}),
    ("iOS", {"ENABLE_IL2CPP": True, "UNITY_IOS": True}),
)
_POSIX_IL2CPP_PROCESS_RE = re.compile(
    r"\b(?:System\.Diagnostics\.)?Process\s*\.\s*(?:GetProcessById|Start|GetProcesses|GetProcessesByName)\s*\("
    r"|\bnew\s+(?:System\.Diagnostics\.)?Process(?:\s*\(|\s*\{)"
    r"|\bGetCurrentProcess\s*\(\s*\)\s*\.\s*(?:Handle|Modules)\b"
    r"|\.(?:HasExited\b|WaitForExit\s*\()"
)
_IL2CPP_UNIMPLEMENTED_ICALL_RE = re.compile(
    r"\b(?:System\.)?GC\s*\.\s*GetAllocatedBytesForCurrentThread\s*\("
    r"|\b(?:System\.Threading\.)?Mutex\s*\.\s*(?:OpenExisting|TryOpenExisting)\s*\("
    r"|\b(?:System\.Threading\.)?Interlocked\s*\.\s*MemoryBarrierProcessWide\s*\("
    r"|\.(?:DuplicateAndClose|GetStackTraces)\s*\("
)
_CS_BLOCK_COMMENT_RE = re.compile(r"/\*[\s\S]*?\*/")
_CS_LINE_COMMENT_OR_STRING_RE = re.compile(r'//[^\r\n]*|@"(?:""|[^"])*"|"(?:\\.|[^"\\\r\n])*"|\'(?:\\.|[^\'\\\r\n])*\'')
_PP_DIRECTIVE_RE = re.compile(r"^\s*#\s*(if|elif|else|endif)\b(.*)$")
_MACOS_MAX_MINOS = (12, 0)


def _strip_cs_block_comments_preserve_lines(source):
    return _CS_BLOCK_COMMENT_RE.sub(lambda m: "\n" * m.group(0).count("\n"), source)


def _eval_pp_expr(expr, env):
    cleaned = expr.split("//", 1)[0].strip()
    parsed = _parse_define_constraint(cleaned)
    if parsed is None:
        return True  # fail-open on complex expressions (conservative)
    return _eval_define_ast(parsed[0], env)


def _iter_active_cs_lines(source, env):
    """Yield (1-based line_no, code_without_strings_or_comments) active under env."""
    stripped = _strip_cs_block_comments_preserve_lines(source)
    stack = []  # list of [parent_active, branch_taken, current_active]
    for line_no, raw_line in enumerate(stripped.splitlines(), 1):
        m = _PP_DIRECTIVE_RE.match(raw_line)
        if m:
            kind, rest = m.group(1), m.group(2)
            parent_active = stack[-1][2] if stack else True
            if kind == "if":
                cond = parent_active and _eval_pp_expr(rest, env)
                stack.append([parent_active, cond, cond])
            elif kind == "elif" and stack:
                p_act, taken, _ = stack[-1]
                cond = p_act and (not taken) and _eval_pp_expr(rest, env)
                stack[-1][1] = taken or cond
                stack[-1][2] = cond
            elif kind == "else" and stack:
                p_act, taken, _ = stack[-1]
                cond = p_act and (not taken)
                stack[-1][1] = True
                stack[-1][2] = cond
            elif kind == "endif" and stack:
                stack.pop()
            continue
        if not stack or stack[-1][2]:
            yield line_no, _CS_LINE_COMMENT_OR_STRING_RE.sub(" ", raw_line)


def _find_posix_il2cpp_hazards(source):
    """Return list of (code, detail) findings for unguarded POSIX IL2CPP Process or unimplemented icalls."""
    hits = []
    seen = set()
    for target_name, env in _POSIX_IL2CPP_ENVS:
        for line_no, code in _iter_active_cs_lines(source, env):
            m = _POSIX_IL2CPP_PROCESS_RE.search(code)
            if m and ("process", line_no) not in seen:
                seen.add(("process", line_no))
                hits.append((
                    "runtime.posix-il2cpp-process",
                    f"L{line_no} ({target_name} IL2CPP): '{m.group(0).strip()}' aborts in libil2cpp POSIX icalls (NativeMethods::GetExitCodeProcess/CloseProcess or CreateProcess_internal)",
                ))
            m2 = _IL2CPP_UNIMPLEMENTED_ICALL_RE.search(code)
            if m2 and ("icall", line_no) not in seen:
                seen.add(("icall", line_no))
                hits.append((
                    "runtime.il2cpp-unimplemented-icall",
                    f"L{line_no} ({target_name} IL2CPP): '{m2.group(0).strip()}' hits IL2CPP_NOT_IMPLEMENTED_ICALL",
                ))
    return hits


def _iter_macho_slices(data):
    if len(data) < 32:
        return ()
    if struct.unpack_from(">I", data, 0)[0] != 0xCAFEBABE:
        return (0,)
    nfat = struct.unpack_from(">I", data, 4)[0]
    if nfat > 32 or len(data) < 8 + nfat * 20:
        return ()
    slices = []
    for i in range(nfat):
        _, _, offset, size, _ = struct.unpack_from(">5I", data, 8 + i * 20)
        if offset + 32 <= len(data) and size >= 32:
            slices.append(offset)
    return slices


def _read_slice_macos_minos(data, off):
    magic_le = struct.unpack_from("<I", data, off)[0]
    header_specs = {
        0xFEEDFACE: ("<", 28),
        0xFEEDFACF: ("<", 32),
        0xCEFAEDFE: (">", 28),
        0xCFFAEDFE: (">", 32),
    }
    spec = header_specs.get(magic_le)
    if spec is None or off + spec[1] > len(data):
        return ()
    endian, hdr_size = spec
    cputype, _, _, ncmds, _, _ = struct.unpack_from(endian + "6I", data, off + 4)
    arch = {0x0100000C: "arm64", 0x01000007: "x86_64"}.get(cputype, hex(cputype))
    pos = off + hdr_size
    results = []
    for _ in range(ncmds):
        if pos + 8 > len(data):
            break
        cmd, cmdsize = struct.unpack_from(endian + "2I", data, pos)
        if cmdsize < 8 or pos + cmdsize > len(data):
            break
        if cmd == 0x32 and cmdsize >= 20:
            plat, minos = struct.unpack_from(endian + "2I", data, pos + 8)
            if plat == 1:
                results.append((arch, (minos >> 16, (minos >> 8) & 0xFF, minos & 0xFF)))
        elif cmd == 0x24 and cmdsize >= 16:
            ver = struct.unpack_from(endian + "I", data, pos + 8)[0]
            results.append((arch, (ver >> 16, (ver >> 8) & 0xFF, ver & 0xFF)))
        pos += cmdsize
    return results


def _inspect_macho_macos_minos(data):
    """Return list of (arch, (major, minor, patch)) for macOS slices inside a Mach-O or Fat binary."""
    out = []
    for off in _iter_macho_slices(data):
        out.extend(_read_slice_macos_minos(data, off))
    return out


_MACHO_MAGICS = (b"\xca\xfe\xba\xbe", b"\xcf\xfa\xed\xfe", b"\xce\xfa\xed\xfe", b"\xfe\xed\xfa\xcf", b"\xfe\xed\xfa\xce")
_NON_BINARY_PLUGIN_EXTS = frozenset({
    ".meta", ".cs", ".mm", ".m", ".h", ".c", ".cpp", ".java", ".plist", ".txt", ".md", ".json",
})


def _audit_macho_plugin_file(root, name, path, finding):
    try:
        with path.open("rb") as fh:
            if fh.read(4) not in _MACHO_MAGICS:
                return
        raw = path.read_bytes()
    except OSError:
        return
    slices = _inspect_macho_macos_minos(raw)
    if not slices:
        return
    rel = path.relative_to(root).as_posix()
    archs = set()
    for arch, (maj, mino, patch) in slices:
        archs.add(arch)
        if (maj, mino) > _MACOS_MAX_MINOS:
            finding(
                "plugin.macos-minos",
                name,
                rel,
                f"{arch} slice requires macOS {maj}.{mino}.{patch} (> {_MACOS_MAX_MINOS[0]}.{_MACOS_MAX_MINOS[1]} Unity 6 baseline)",
            )
    if "arm64" not in archs:
        finding(
            "plugin.macos-missing-arm64",
            name,
            rel,
            f"macOS plugin lacks arm64 slice (found: {sorted(archs)}); rebuild universal x86_64 + arm64",
        )


def _audit_package_il2cpp_and_macos_plugins(root, name, manifest, pkg_dir, files, finding):
    json_call_sites = []
    for path in files:
        parts = path.relative_to(pkg_dir).parts
        if path.suffix == ".cs" and parts and parts[0] in ("Runtime", "Editor") and "Tests" not in parts:
            code = path.read_text(encoding="utf-8-sig")
            if any(re.search(r"\bJsonUtility\.(?:ToJson|FromJson|FromJsonOverwrite)\b", line)
                   and not line.lstrip().startswith("//") for line in code.splitlines()):
                json_call_sites.append(path.relative_to(root).as_posix())
            if parts[0] == "Runtime" and "Editor" not in parts and "Samples~" not in parts:
                for code_id, detail in _find_posix_il2cpp_hazards(code):
                    finding(code_id, name, path.relative_to(root).as_posix(), detail)
            continue
        if "Plugins" not in parts or path.suffix.lower() in _NON_BINARY_PLUGIN_EXTS:
            continue
        _audit_macho_plugin_file(root, name, path, finding)
    if json_call_sites and "com.unity.modules.jsonserialize" not in manifest.get("dependencies", {}):
        finding("dependency.jsonserialize", name, f"{name}/package.json", json_call_sites)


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

        _audit_package_il2cpp_and_macos_plugins(root, name, manifest, manifest_path.parent, files, finding)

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

    # Explicit UPM package-level dependency cycle detection (independent of assembly graph).
    pkg_edges = {
        pkg_name: {
            dep for dep in pkg_info["manifest"].get("dependencies", {})
            if dep in packages
        }
        for pkg_name, pkg_info in packages.items()
    }
    pkg_cycles = set()
    pkg_visited = set()
    pkg_active = []

    def visit_pkg(pkg_name):
        if pkg_name in pkg_active:
            cycle = pkg_active[pkg_active.index(pkg_name):]
            rotations = [tuple(cycle[i:] + cycle[:i]) for i in range(len(cycle))]
            pkg_cycles.add(min(rotations))
            return
        if pkg_name in pkg_visited:
            return
        pkg_active.append(pkg_name)
        for dep in sorted(pkg_edges[pkg_name]):
            visit_pkg(dep)
        pkg_active.pop()
        pkg_visited.add(pkg_name)

    for pkg_name in sorted(packages):
        visit_pkg(pkg_name)
    for cycle in sorted(pkg_cycles):
        finding("dependency.package-cycle", None, None, list(cycle))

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


DELIVERY_ASSET_REF_EXTS = frozenset({
    ".prefab", ".unity", ".asset", ".mat", ".controller", ".overridecontroller",
    ".playable", ".timeline", ".uxml", ".uss",
})
_META_GUID_RE = re.compile(r"^guid:\s*([a-fA-F0-9]{32})\s*$", re.MULTILINE)
_INLINE_GUID_RE = re.compile(r"guid:\s*([a-fA-F0-9]{32})", re.IGNORECASE)


def _read_dir_files(folder):
    return {
        p.relative_to(folder).as_posix(): p.read_bytes()
        for p in sorted(folder.rglob("*"))
        if p.is_file()
    }


def _collect_meta_guids(files):
    guids = {}
    for rel, data in files.items():
        if not rel.endswith(".meta"):
            continue
        match = _META_GUID_RE.search(data.decode("utf-8-sig", errors="ignore"))
        if match:
            guids[match.group(1).lower()] = rel[:-5]
    return guids


def check_plan_testables(resolved, pending_packages, testables, catalog_packages=None, schema_version=3):
    """Validate consumer testable retention across both pending and reused (resolved-only) packages."""
    findings = []
    testable_set = set(testables or ())
    if not testable_set:
        return findings

    pending_packages = pending_packages or {}
    catalog_packages = catalog_packages or {}
    for name in sorted(testable_set):
        if name in pending_packages:
            info = pending_packages[name]
            profile = info.get("deliveryProfile", "full-v1") if schema_version == 3 else "full-v1"
            if profile != "full-v1" or (info.get("excludedFileCount", 0) or 0) != 0:
                findings.append(dict(
                    code="delivery.testable-missing",
                    package=name,
                    path=None,
                    detail=f"Testable package must deliver full-v1 complete Tests/ (profile={profile})",
                    severity="error",
                ))
        elif name in (resolved or {}):
            resolved_ver = resolved[name]
            admitted = catalog_packages.get(name, {}).get("versions", {}).get(resolved_ver)
            if admitted is None:
                findings.append(dict(
                    code="delivery.testable-missing",
                    package=name,
                    path=None,
                    detail=f"Reused testable package {name}@{resolved_ver} has no admitted catalog record to prove complete Tests/",
                    severity="error",
                ))
            else:
                admitted_profile = admitted.get("deliveryProfile")
                admitted_excluded = admitted.get("excludedFileCount", 0) or 0
                if admitted_profile == "consumer-v1" or admitted_excluded > 0:
                    findings.append(dict(
                        code="delivery.testable-missing",
                        package=name,
                        path=None,
                        detail=f"Reused testable package {name}@{resolved_ver} must deliver complete Tests/ "
                               f"(admitted profile={admitted_profile}, excludedFileCount={admitted_excluded})",
                        severity="error",
                    ))
        else:
            findings.append(dict(
                code="delivery.testable-outside-plan", package=name, path=None, severity="warning",
                detail=f"{name} is outside the release plan. Check the package name or include it in the selection.",
            ))
    return findings


def _load_reused_package_files(source_root, plan_commit, name, admitted, use_git_commit):
    """Load frozen raw source files for a reused (resolved-only) package fail-closed."""
    if not use_git_commit:
        src_dir = source_root / name
        if not src_dir.is_dir():
            return None, f"Missing source directory for reused package {name}: {src_dir}"
        return _read_dir_files(src_dir), None

    if admitted is None:
        return None, f"Reused package {name} has no admitted catalog record to locate frozen source"

    hist_commit = admitted.get("sourceCommit")
    expected_tree = admitted.get("sourceTree")

    # Prefer plan_commit when its git tree for this package matches the admitted sourceTree
    # (works identically on shallow clones and avoids unnecessary historical commit lookups).
    if expected_tree and plan_commit:
        tree_probe = subprocess.run(
            ["git", "-C", str(source_root), "rev-parse", f"{plan_commit}:{name}"],
            capture_output=True, text=True,
        )
        if tree_probe.returncode == 0 and tree_probe.stdout.strip() == expected_tree:
            try:
                return _sign_release.committed_files(source_root, plan_commit, name), None
            except Exception as plan_exc:
                return None, f"Failed to read reused package {name} from verified tree {plan_commit} ({plan_exc})"

    # Otherwise read from the admitted historical sourceCommit, verifying sourceTree when recorded.
    if hist_commit:
        if expected_tree:
            hist_probe = subprocess.run(
                ["git", "-C", str(source_root), "rev-parse", f"{hist_commit}:{name}"],
                capture_output=True, text=True,
            )
            if hist_probe.returncode != 0:
                return None, f"Failed to read frozen source for reused package {name} at {hist_commit} ({hist_probe.stderr.strip()}) and no sourceTree-verified fallback matched at {plan_commit}"
            if hist_probe.stdout.strip() != expected_tree:
                return None, f"Reused package {name} tree at {hist_commit} ({hist_probe.stdout.strip()}) differs from admitted sourceTree ({expected_tree})"
        try:
            return _sign_release.committed_files(source_root, hist_commit, name), None
        except Exception as hist_exc:
            return None, f"Failed to read frozen source for reused package {name} at {hist_commit} ({hist_exc}) and no sourceTree-verified fallback matched at {plan_commit}"

    return None, f"Reused package {name} catalog record is missing sourceCommit"


def inspect_delivery(
    prepared_root,
    source_root,
    signed_root=None,
    testables=(),
    use_git_commit=False,
    catalog_packages=None,
):
    """Audit a prepared (and optionally signed) ZE delivery cohort against frozen source and consumer testables."""
    prepared_root = Path(prepared_root).resolve()
    source_root = Path(source_root).resolve()
    plan_path = prepared_root / "release-input.json"
    findings = []

    def finding(code, package, path, detail, severity="error"):
        findings.append(dict(code=code, package=package, path=path, detail=detail, severity=severity))

    if not plan_path.is_file():
        finding("delivery.provenance", None, str(plan_path), "Missing release-input.json")
        return dict(schemaVersion=1, mode="delivery", testables=sorted(set(testables or ())), packages={}, findings=findings)

    plan = load_json(plan_path)
    try:
        _sign_release.validate_plan(plan)
    except ValueError as exc:
        finding("delivery.provenance", None, plan_path.name, str(exc))
        return dict(schemaVersion=1, mode="delivery", testables=sorted(set(testables or ())), packages={}, findings=findings)

    schema_version = plan.get("schemaVersion", 1)
    if schema_version not in (2, 3):
        finding("delivery.provenance", None, plan_path.name, f"Unsupported delivery schemaVersion: {schema_version}")
        return dict(schemaVersion=1, mode="delivery", testables=sorted(set(testables or ())), packages={}, findings=findings)

    if catalog_packages is None:
        default_catalog = source_root / "Tools" / "Packages" / "registry-preview" / "release-manifest.mjs"
        if default_catalog.is_file():
            try:
                catalog_packages = _sign_release.catalog_json(default_catalog).get("packages", {})
            except Exception:
                catalog_packages = {}
        else:
            catalog_packages = {}

    testable_set = set(testables or ())
    package_summaries = {}
    pkg_edges = {}

    # Phase 1: Validate each prepared package and build a COHORT-WIDE excluded & retained index
    # (covering BOTH newly prepared packages and reused resolved-only siblings) so bidirectional
    # cross-package references into another package's stripped Tests/ are caught reliably.
    retained_records = {}
    cohort_excluded_guids = {}       # guid -> (owner_pkg, rel_path)
    cohort_excluded_asm_names = {}   # asm_name -> owner_pkg
    cohort_excluded_asm_guids = {}   # asm_guid -> owner_pkg

    def index_excluded_files(owner_pkg, omitted_files):
        for g, rel_path in _collect_meta_guids(omitted_files).items():
            cohort_excluded_guids.setdefault(g, (owner_pkg, rel_path))
        for rel, data in omitted_files.items():
            if rel.endswith(".asmdef"):
                try:
                    ad = json.loads(data.decode("utf-8-sig"))
                    if ad.get("name"):
                        cohort_excluded_asm_names.setdefault(ad["name"], owner_pkg)
                except Exception:
                    pass
                meta_key = rel + ".meta"
                if meta_key in omitted_files:
                    m = _META_GUID_RE.search(omitted_files[meta_key].decode("utf-8-sig", errors="ignore"))
                    if m:
                        cohort_excluded_asm_guids.setdefault(m.group(1).lower(), owner_pkg)

    for name, info in sorted(plan["packages"].items()):
        profile = info.get("deliveryProfile", "full-v1") if schema_version == 3 else "full-v1"
        prep_dir = prepared_root / "source" / name
        if not prep_dir.is_dir():
            finding("delivery.provenance", name, str(prep_dir), "Missing prepared package directory")
            continue
        prep_files = _read_dir_files(prep_dir)
        prep_manifest = json.loads(prep_files["package.json"].decode("utf-8-sig")) if "package.json" in prep_files else {}
        pkg_edges[name] = {d for d in prep_manifest.get("dependencies", {}) if d in plan["resolved"]}

        if use_git_commit:
            raw_files = _sign_release.committed_files(source_root, plan["commit"], name)
        else:
            src_dir = source_root / name
            if not src_dir.is_dir():
                finding("delivery.provenance", name, str(src_dir), "Missing source package directory")
                continue
            raw_files = _read_dir_files(src_dir)

        # 1. Exclusion policy & testable protection
        raw_set = set(raw_files)
        prep_set = set(prep_files)
        omitted = sorted(raw_set - prep_set)
        extra = sorted(prep_set - raw_set)
        if extra:
            finding("delivery.exclusion-policy", name, None, dict(extraFiles=extra))
        unauthorized_omitted = [rel for rel in omitted if not _sign_release.is_excluded_for_profile(rel, profile)]
        if unauthorized_omitted:
            finding("delivery.exclusion-policy", name, None, dict(unauthorizedOmitted=unauthorized_omitted))
        leaked_excluded = [rel for rel in sorted(prep_set) if _sign_release.is_excluded_for_profile(rel, profile)]
        if leaked_excluded:
            finding("delivery.exclusion-policy", name, None, dict(leakedExcluded=leaked_excluded))

        if name in testable_set:
            if profile != "full-v1" or info.get("excludedFileCount", 0) != 0 or any(
                rel == "Tests.meta" or rel.startswith("Tests/") for rel in omitted
            ):
                finding("delivery.testable-missing", name, None, f"Testable package must deliver full-v1 complete Tests/ (profile={profile})")

        # 2. Provenance recomputation
        if _sign_release.tree_digest(prep_files) != info["sourceSha256"]:
            finding("delivery.provenance", name, "source/" + name, "Prepared tree digest differs from release-input.json")
        if schema_version == 3:
            _, calc_full_sha, calc_excl, calc_excl_sha = _sign_release.apply_delivery_profile(raw_files, profile)
            if calc_full_sha != info["fullSourceSha256"]:
                finding("delivery.provenance", name, "fullSourceSha256", "Full source digest differs from frozen source")
            if calc_excl_sha != info["excludedFilesSha256"] or len(calc_excl) != info["excludedFileCount"]:
                finding("delivery.provenance", name, "excludedFilesSha256", "Excluded inventory digest/count differs from frozen source")
            inv_path = prepared_root / "delivery" / f"{name}.excluded.json"
            if not inv_path.is_file():
                finding("delivery.provenance", name, str(inv_path), "Missing delivery excluded inventory file")
            else:
                inv = load_json(inv_path)
                if inv != calc_excl or _sign_release.excluded_inventory_digest(inv) != info["excludedFilesSha256"]:
                    finding("delivery.provenance", name, inv_path.name, "Excluded inventory file does not match recomputed exclusions")

        # 3. Orphan .meta check inside prepared package
        for rel, data in sorted(prep_files.items()):
            if not rel.endswith(".meta"):
                continue
            target_rel = rel[:-5]
            target = prep_dir / target_rel
            meta_txt = data.decode("utf-8-sig", errors="ignore")
            is_folder_meta = "folderAsset: yes" in meta_txt
            if is_folder_meta:
                if not target.is_dir() and any(o == target_rel or o.startswith(target_rel + "/") for o in omitted):
                    finding("delivery.orphan-meta", name, rel, "Folder metadata remained after directory was excluded")
            elif not target.exists():
                finding("delivery.orphan-meta", name, rel, "Metadata has no retained source file")

        # 4. Sample manifest directory integrity
        for sample in prep_manifest.get("samples", []):
            sample_rel = sample.get("path", "")
            target = (prep_dir / sample_rel).resolve()
            if not target.is_relative_to(prep_dir.resolve()) or not target.is_dir():
                finding("delivery.sample-reference", name, "package.json", f"Missing sample path: {sample_rel}")

        omitted_files = {rel: raw_files[rel] for rel in omitted}
        index_excluded_files(name, omitted_files)
        retained_records[name] = prep_files
        package_summaries[name] = dict(
            version=info["version"],
            deliveryProfile=profile,
            retainedFiles=len(prep_files),
            excludedFiles=len(omitted),
        )

    # Phase 1B: Audit reused (resolved-only) packages fail-closed for testable compliance AND
    # load both their excluded Tests/ AND retained files into the bidirectional Phase 2 scan.
    reused_names = [n for n in sorted((plan.get("resolved") or {})) if n not in plan["packages"]]
    # Pending packages already received the stricter file-level checks above.
    findings.extend(check_plan_testables(
        plan.get("resolved"), {}, testable_set.difference(plan["packages"]),
        catalog_packages=catalog_packages, schema_version=schema_version,
    ))
    for name in reused_names:
        resolved_ver = plan["resolved"][name]
        admitted = (catalog_packages or {}).get(name, {}).get("versions", {}).get(resolved_ver)
        reused_raw, load_err = _load_reused_package_files(
            source_root, plan.get("commit"), name, admitted, use_git_commit
        )
        if load_err is not None:
            finding("delivery.provenance", name, None, load_err)
            continue
        reused_profile = (admitted or {}).get("deliveryProfile") or "full-v1"
        if reused_profile not in _sign_release.DELIVERY_PROFILES:
            finding("delivery.provenance", name, None, f"Unsupported reused deliveryProfile: {reused_profile}")
            continue
        reused_kept, _, _, _ = _sign_release.apply_delivery_profile(reused_raw, reused_profile)
        reused_omitted = {rel: data for rel, data in reused_raw.items() if rel not in reused_kept}
        index_excluded_files(name, reused_omitted)
        retained_records[name] = reused_kept
        if "package.json" in reused_kept:
            reused_manifest = json.loads(reused_kept["package.json"].decode("utf-8-sig"))
            pkg_edges[name] = {d for d in reused_manifest.get("dependencies", {}) if d in plan["resolved"]}

    # Phase 2: Bidirectional cohort-wide production & sample reference checks across BOTH
    # newly prepared AND reused packages against all excluded assemblies / GUIDs.
    for name, prep_files in sorted(retained_records.items()):
        for rel, data in sorted(prep_files.items()):
            low = "/" + rel.lower()
            is_sample = "/samples~/" in low or "/samples/" in low
            ext = Path(rel).suffix.lower()
            if ext in (".asmdef", ".asmref"):
                try:
                    ad = json.loads(data.decode("utf-8-sig"))
                except Exception:
                    continue
                refs = list(ad.get("references") or [])
                if isinstance(ad.get("reference"), str):
                    refs.append(ad["reference"])
                for ref in refs:
                    owner = None
                    if isinstance(ref, str) and ref.startswith("GUID:"):
                        owner = cohort_excluded_asm_guids.get(ref[5:].lower())
                    elif ref in cohort_excluded_asm_names:
                        owner = cohort_excluded_asm_names[ref]
                    if owner is not None:
                        code = "delivery.sample-reference" if is_sample else "delivery.production-reference"
                        finding(
                            code,
                            name,
                            rel,
                            f"Retained assembly references excluded test assembly {ref} (from {owner})",
                        )
            if ext in DELIVERY_ASSET_REF_EXTS and cohort_excluded_guids:
                txt = data.decode("utf-8-sig", errors="ignore")
                bad_guids = sorted({g.lower() for g in _INLINE_GUID_RE.findall(txt)} & set(cohort_excluded_guids))
                if bad_guids:
                    code = "delivery.sample-reference" if is_sample else "delivery.asset-reference"
                    finding(
                        code,
                        name,
                        rel,
                        dict(excludedGuids={g: f"{cohort_excluded_guids[g][0]}/{cohort_excluded_guids[g][1]}" for g in bad_guids}),
                    )

    # 6. Package-level cycle check on delivered cohort
    pkg_cycles = set()
    visited = set()
    active = []

    def visit_dep(pkg_name):
        if pkg_name in active:
            cycle = active[active.index(pkg_name):]
            rotations = [tuple(cycle[i:] + cycle[:i]) for i in range(len(cycle))]
            pkg_cycles.add(min(rotations))
            return
        if pkg_name in visited:
            return
        active.append(pkg_name)
        for dep in sorted(pkg_edges.get(pkg_name, ())):
            visit_dep(dep)
        active.pop()
        visited.add(pkg_name)

    for pkg_name in sorted(pkg_edges):
        visit_dep(pkg_name)
    for cycle in sorted(pkg_cycles):
        finding("dependency.package-cycle", None, None, list(cycle))

    # 7. Optional signed archive verification (strict byte-for-byte via sign_release.run)
    if signed_root is not None:
        try:
            _sign_release.run(plan_path, Path(signed_root).resolve(), verify_only=True)
        except Exception as exc:
            finding("delivery.provenance", None, str(signed_root), str(exc))

    return dict(schemaVersion=1, mode="delivery", testables=sorted(testable_set), packages=package_summaries, findings=findings)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--check", action="store_true", help="Return nonzero when error findings remain")
    parser.add_argument("--delivery-prepared", type=Path, help="Audit a prepared release cohort directory instead of raw source")
    parser.add_argument("--delivery-signed", type=Path, help="Optionally verify signed archives alongside --delivery-prepared")
    parser.add_argument("--testable", action="append", default=[], metavar="NAME",
                        help="Consumer testable package that must receive full-v1 complete Tests/")
    parser.add_argument("--use-git-commit", action="store_true",
                        help="Load frozen raw source files from git at plan commit during delivery audit")
    arguments = parser.parse_args()
    if arguments.delivery_prepared:
        report = inspect_delivery(
            arguments.delivery_prepared,
            arguments.root,
            signed_root=arguments.delivery_signed,
            testables=arguments.testable,
            use_git_commit=arguments.use_git_commit,
        )
    else:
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
