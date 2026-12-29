#!/usr/bin/env python3
"""ZeroEngine L0 static preflight (.zgs-lint.json protocol).

Enforces:
1. allocation-counter: bans uncalibrated GC.GetAllocatedBytesForCurrentThread() in Unity-compiled
   C# across com.zerogamestudio.* packages (allowed only in AllocationProbe.cs or inside explicit
   non-Unity portable #if !UNITY_5_3_OR_NEWER / #if UNITY_5_3_OR_NEWER ... #else blocks).
2. hotpath: enforces zero-alloc rules on *.Hot.cs files (and any file marked zgs_hot_path = true)
   with actionable Fix instructions.
3. editorconfig-ssot: validates root .editorconfig preserves *.Hot.cs zgs_hot_path = true and
   UAC2000-UAC2015 = error rules.
"""
from __future__ import annotations

import argparse
import json
import re
import sys
import time
from pathlib import Path

ALLOC_PROBE_ALLOWLIST = frozenset({
    "com.zerogamestudio.zeroengine.core/Runtime/Testing/Allocations/AllocationProbe.cs",
})

RULE_SELF_PATHS = frozenset({
    ".editorconfig",
    ".zgs-lint.json",
    "Tools/Lint/ze_lint.py",
})

GET_ALLOC_RE = re.compile(r"\b(?:System\.)?GC\.GetAllocatedBytesForCurrentThread\s*\(")

HOT_FILE_FORBIDDEN: tuple[tuple[str, re.Pattern[str], str], ...] = (
    (
        "using System.Linq",
        re.compile(r"\busing\s+System\.Linq\s*;"),
        "Replace LINQ with explicit for-loops over arrays/lists to guarantee 0 B managed allocation.",
    ),
    (
        "Enum.IsDefined",
        re.compile(r"\b(?:System\.)?Enum\.IsDefined\s*\("),
        "Enum.IsDefined(Type, object) boxes every call. Precompute a static HashSet<int> or bool[] lookup table once.",
    ),
    (
        "GetComponents*",
        re.compile(r"\bGetComponents(?:InChildren|InParent)?\s*(?:<[^>]+>)?\s*\("),
        "Avoid allocating GetComponents arrays on hot paths; cache component references or pass a reusable List<T> buffer.",
    ),
    (
        "FindObjectOfType*",
        re.compile(r"\bFind(?:First|Any)?Objects?(?:OfType|ByType)\s*(?:<[^>]+>)?\s*\("),
        "Never scan scenes on hot paths; cache references at initialization or inject via constructor/registry.",
    ),
    (
        "Physics2D.*All",
        re.compile(r"\bPhysics2D\.[A-Za-z0-9_]+All\s*\("),
        "Use PhysicsScene2D / ContactFilter2D NonAlloc overloads with a preallocated buffer instead of allocating *All().",
    ),
    (
        "Physics.*All",
        re.compile(r"\bPhysics\.[A-Za-z0-9_]+All\s*\("),
        "Use Physics.*NonAlloc overloads with a preallocated buffer instead of allocating *All().",
    ),
)

LINQ_CHAIN_RE = re.compile(
    r"\.\s*(?:Select|Where|OrderBy|OrderByDescending|ThenBy|ToList|ToArray|ToDictionary|GroupBy|Distinct|FirstOrDefault|Any|All)\s*\("
)

PP_IF_RE = re.compile(r"^\s*#\s*if\b(.*)$")
PP_ELIF_RE = re.compile(r"^\s*#\s*elif\b(.*)$")
PP_ELSE_RE = re.compile(r"^\s*#\s*else\b")
PP_ENDIF_RE = re.compile(r"^\s*#\s*endif\b")


def strip_csharp_comments_and_strings(source: str) -> str:
    """Strip C# comments and string/char literals while preserving exact line count."""
    out: list[str] = []
    i = 0
    n = len(source)
    while i < n:
        ch = source[i]
        nxt = source[i + 1] if i + 1 < n else ""
        if ch == "/" and nxt == "/":
            while i < n and source[i] != "\n":
                i += 1
            continue
        if ch == "/" and nxt == "*":
            i += 2
            while i < n:
                if source[i] == "*" and i + 1 < n and source[i + 1] == "/":
                    i += 2
                    break
                if source[i] == "\n":
                    out.append("\n")
                i += 1
            continue
        if ch == "@" and nxt == '"':
            i += 2
            while i < n:
                if source[i] == '"':
                    if i + 1 < n and source[i + 1] == '"':
                        i += 2
                        continue
                    i += 1
                    break
                if source[i] == "\n":
                    out.append("\n")
                i += 1
            out.append('""')
            continue
        if ch == '"':
            i += 1
            while i < n:
                if source[i] == "\\":
                    i += 2
                    continue
                if source[i] == '"':
                    i += 1
                    break
                if source[i] == "\n":
                    out.append("\n")
                    i += 1
                    break
                i += 1
            out.append('""')
            continue
        if ch == "'":
            i += 1
            while i < n:
                if source[i] == "\\":
                    i += 2
                    continue
                if source[i] == "'":
                    i += 1
                    break
                if source[i] == "\n":
                    out.append("\n")
                    i += 1
                    break
                i += 1
            out.append("''")
            continue
        out.append(ch)
        i += 1
    return "".join(out)


def _unity_guard_state(expr: str) -> str:
    """Classify a preprocessor condition with respect to UNITY_5_3_OR_NEWER / UNITY_EDITOR."""
    compact = re.sub(r"\s+", "", expr)
    if re.search(r"!(?:UNITY_5_3_OR_NEWER|UNITY_EDITOR)\b", compact):
        return "non_unity"
    if re.search(r"(?<!!)\b(?:UNITY_5_3_OR_NEWER|UNITY_EDITOR)\b", compact):
        return "unity"
    return "neutral"


def find_unity_uncalibrated_alloc_hits(source: str) -> list[int]:
    """Return 1-based line numbers where GC.GetAllocatedBytesForCurrentThread() is reachable in Unity."""
    cleaned = strip_csharp_comments_and_strings(source)
    # Stack entries: 'unity' | 'non_unity' | 'neutral'
    stack: list[str] = []
    hits: list[int] = []
    for lineno, line in enumerate(cleaned.splitlines(), 1):
        m_if = PP_IF_RE.match(line)
        if m_if:
            stack.append(_unity_guard_state(m_if.group(1)))
            continue
        m_elif = PP_ELIF_RE.match(line)
        if m_elif and stack:
            stack[-1] = _unity_guard_state(m_elif.group(1))
            continue
        if PP_ELSE_RE.match(line) and stack:
            top = stack[-1]
            stack[-1] = "non_unity" if top == "unity" else ("unity" if top == "non_unity" else "neutral")
            continue
        if PP_ENDIF_RE.match(line) and stack:
            stack.pop()
            continue

        if "non_unity" in stack:
            continue
        if GET_ALLOC_RE.search(line):
            hits.append(lineno)
    return hits


def iter_package_cs_files(root: Path, changed_files: list[str] | None) -> list[Path]:
    if changed_files is not None:
        result: list[Path] = []
        for rel in changed_files:
            norm = rel.replace("\\", "/")
            if norm.startswith("com.zerogamestudio.") and norm.endswith(".cs"):
                full = root / norm
                if full.is_file():
                    result.append(full)
        return sorted(result)

    files: list[Path] = []
    for pkg in sorted(root.glob("com.zerogamestudio.*")):
        if not pkg.is_dir():
            continue
        for cs in pkg.rglob("*.cs"):
            parts = cs.relative_to(pkg).parts
            if any(p in ("bin", "obj", ".git") for p in parts):
                continue
            files.append(cs)
    return sorted(files)


def check_allocation_counter(root: Path, cs_files: list[Path]) -> dict:
    t0 = time.perf_counter()
    failures: list[str] = []
    for cs in cs_files:
        rel = cs.relative_to(root).as_posix()
        if rel in ALLOC_PROBE_ALLOWLIST:
            continue
        try:
            text = cs.read_text(encoding="utf-8-sig", errors="replace")
        except OSError:
            continue
        if "GetAllocatedBytesForCurrentThread" not in text:
            continue
        for lineno in find_unity_uncalibrated_alloc_hits(text):
            failures.append(
                f"{rel}:{lineno}: Unreliable allocation counter 'GC.GetAllocatedBytesForCurrentThread()' "
                "returns 0 on Unity 6 Mono and produces false-green tests. "
                "Fix: use ZeroEngine.Testing.Allocations.AllocationAssert.Zero/AtMost (when core >= 2.22 is available) "
                "or UnityEngine.TestTools.Constraints.Is.AllocatingGCMemory() + Is.Not.AllocatingGCMemory() with a positive control; "
                "guard pure-.NET portable-only paths with #if !UNITY_5_3_OR_NEWER."
            )
    return {
        "ok": not failures,
        "elapsedMs": round((time.perf_counter() - t0) * 1000.0, 2),
        "filesScanned": len(cs_files),
        "failures": failures,
    }


def check_hotpath(root: Path, cs_files: list[Path]) -> dict:
    t0 = time.perf_counter()
    hot_files = [cs for cs in cs_files if cs.name.endswith(".Hot.cs")]
    failures: list[str] = []
    for cs in hot_files:
        rel = cs.relative_to(root).as_posix()
        try:
            text = cs.read_text(encoding="utf-8-sig", errors="replace")
        except OSError:
            continue
        cleaned = strip_csharp_comments_and_strings(text)
        for lineno, line in enumerate(cleaned.splitlines(), 1):
            for label, rx, fix in HOT_FILE_FORBIDDEN:
                if rx.search(line):
                    failures.append(f"{rel}:{lineno}: Hot-path file must not use '{label}'. Fix: {fix}")
            if LINQ_CHAIN_RE.search(line):
                failures.append(
                    f"{rel}:{lineno}: Hot-path file must not use allocating LINQ query operators. "
                    "Fix: rewrite with an explicit indexed for-loop and preallocated/stack scratch."
                )
    return {
        "ok": not failures,
        "elapsedMs": round((time.perf_counter() - t0) * 1000.0, 2),
        "hotFilesChecked": len(hot_files),
        "failures": failures,
    }


def check_editorconfig_ssot(root: Path) -> dict:
    t0 = time.perf_counter()
    failures: list[str] = []
    ec = root / ".editorconfig"
    if not ec.is_file():
        failures.append(".editorconfig: missing root .editorconfig. Fix: restore root .editorconfig with *.Hot.cs zgs_hot_path = true and UAC2000-UAC2015 = error.")
    else:
        text = ec.read_text(encoding="utf-8-sig", errors="replace")
        if "*.Hot.cs" not in text or "zgs_hot_path = true" not in text:
            failures.append(
                ".editorconfig: missing '*.Hot.cs' section with 'zgs_hot_path = true'. "
                "Fix: keep [com.zerogamestudio.*/{*.Hot.cs,**/*.Hot.cs}] with zgs_hot_path = true as the single source of truth."
            )
        missing_uac = [f"UAC{code}" for code in range(2000, 2016) if f"dotnet_diagnostic.UAC{code}.severity = error" not in text]
        if missing_uac:
            failures.append(
                f".editorconfig: missing Unity allocation diagnostics as error: {', '.join(missing_uac)}. "
                "Fix: promote UAC2000-UAC2015 to severity = error under the *.Hot.cs section."
            )
    return {
        "ok": not failures,
        "elapsedMs": round((time.perf_counter() - t0) * 1000.0, 2),
        "failures": failures,
    }


def load_changed_files(path_str: str | None) -> list[str] | None:
    if not path_str:
        return None
    raw = json.loads(Path(path_str).read_text(encoding="utf-8-sig"))
    if isinstance(raw, dict):
        items = raw.get("files") or raw.get("changedFiles") or []
    elif isinstance(raw, list):
        items = raw
    else:
        return None
    out: list[str] = []
    for item in items:
        if isinstance(item, str):
            out.append(item)
        elif isinstance(item, dict) and isinstance(item.get("path"), str):
            if not item.get("deleted"):
                out.append(item["path"])
    return out


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="ZeroEngine L0 static preflight.")
    parser.add_argument("--root", default=".", help="Repository root.")
    parser.add_argument("--changed-files-json", default=None, help="Optional changed-files JSON for fast incremental runs.")
    parser.add_argument("--stage", default="audit", choices=("iterate", "verify", "review-gui", "land", "audit"))
    parser.add_argument("--base-root", default=None, help="Optional base workspace root (unused in full Git checkout).")
    parser.add_argument("--non-exact-base", action="store_true", help="Accepted for .zgs-lint.json compatibility.")
    parser.add_argument("--json", action="store_true", help="Emit structured JSON report.")
    args = parser.parse_args(argv)

    t0 = time.perf_counter()
    root = Path(args.root).resolve()
    changed = load_changed_files(args.changed_files_json)
    full_scan = args.stage == "audit" or changed is None or any(
        c.replace("\\", "/") in RULE_SELF_PATHS for c in (changed or [])
    )
    cs_files = iter_package_cs_files(root, None if full_scan else changed)

    checks = {
        "allocation-counter": check_allocation_counter(root, cs_files),
        "hotpath": check_hotpath(root, cs_files),
        "editorconfig-ssot": check_editorconfig_ssot(root),
    }
    ok = all(c["ok"] for c in checks.values())
    report = {
        "ok": ok,
        "stage": args.stage,
        "root": str(root),
        "incremental": not full_scan,
        "totalElapsedMs": round((time.perf_counter() - t0) * 1000.0, 2),
        "checks": checks,
    }
    if args.json:
        print(json.dumps(report, ensure_ascii=False, indent=2))
    else:
        status = "PASS" if ok else "FAIL"
        print(f"[ze_lint] {status} stage={args.stage} incremental={not full_scan} elapsed={report['totalElapsedMs']}ms")
        for name, res in checks.items():
            for err in res["failures"]:
                print(f"  [{name}] {err}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
