"""Unit tests for Tools/Lint/ze_lint.py (positive + negative empirical checks)."""
from __future__ import annotations

import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
SCRIPT = Path(__file__).with_name("ze_lint.py")


def _run_lint(root: Path, *extra: str) -> tuple[int, dict]:
    proc = subprocess.run(
        [sys.executable, "-B", str(SCRIPT), "--root", str(root), "--json", *extra],
        capture_output=True,
        text=True,
        check=False,
    )
    return proc.returncode, json.loads(proc.stdout)


class ZeLintTests(unittest.TestCase):
    def _seed_editorconfig(self, root: Path) -> None:
        (root / ".editorconfig").write_text(
            (REPO_ROOT / ".editorconfig").read_text(encoding="utf-8"),
            encoding="utf-8",
        )

    def test_positive_and_negative_allocation_counter_and_hotpath_rules(self) -> None:
        with tempfile.TemporaryDirectory(prefix="ze-lint-test-") as tmp:
            root = Path(tmp)
            self._seed_editorconfig(root)

            # Positive: portable-only #else branch under #if UNITY_5_3_OR_NEWER is allowed.
            pkg = root / "com.zerogamestudio.zeroengine.sample"
            good_test = pkg / "Tests/Editor/SampleGoodTests.cs"
            good_test.parent.mkdir(parents=True, exist_ok=True)
            good_test.write_text(
                "using System;\n"
                "public class SampleGoodTests {\n"
                "  void Run() {\n"
                "#if UNITY_5_3_OR_NEWER\n"
                "    // Unity calibrated check\n"
                "#else\n"
                "    long b = GC.GetAllocatedBytesForCurrentThread();\n"
                "#endif\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            good_hot = pkg / "Runtime/SampleKernel.Hot.cs"
            good_hot.parent.mkdir(parents=True, exist_ok=True)
            good_hot.write_text(
                "public static class SampleKernel {\n"
                "  public static int Sum(int[] a) { int s = 0; for (int i = 0; i < a.Length; i++) s += a[i]; return s; }\n"
                "}\n",
                encoding="utf-8",
            )

            rc, report = _run_lint(root, "--stage", "audit")
            self.assertEqual(rc, 0, report)
            self.assertTrue(report["ok"])

            # Negative 1: uncalibrated Unity GC.GetAllocatedBytesForCurrentThread() fails with Fix guidance.
            bad_test = pkg / "Tests/Editor/SampleBadAllocTests.cs"
            bad_test.write_text(
                "using System;\n"
                "public class SampleBadAllocTests {\n"
                "  void Run() { long b = GC.GetAllocatedBytesForCurrentThread(); }\n"
                "}\n",
                encoding="utf-8",
            )
            # Negative 2: *.Hot.cs with System.Linq, Enum.IsDefined, Physics2D.OverlapBoxAll fails with Fix guidance.
            bad_hot = pkg / "Runtime/SampleBad.Hot.cs"
            bad_hot.write_text(
                "using System;\n"
                "using System.Linq;\n"
                "public class SampleBad {\n"
                "  bool Check(object v) => Enum.IsDefined(typeof(DayOfWeek), v);\n"
                "  void Hit() { var h = Physics2D.OverlapBoxAll(default, default, 0f); var q = h.Where(x => x != null).ToArray(); }\n"
                "}\n",
                encoding="utf-8",
            )

            changed_json = root / "changed.json"
            changed_json.write_text(
                json.dumps([
                    "com.zerogamestudio.zeroengine.sample/Tests/Editor/SampleBadAllocTests.cs",
                    "com.zerogamestudio.zeroengine.sample/Runtime/SampleBad.Hot.cs",
                ]),
                encoding="utf-8",
            )
            rc2, report2 = _run_lint(root, "--stage", "verify", "--changed-files-json", str(changed_json))
            self.assertEqual(rc2, 1)
            self.assertFalse(report2["ok"])
            self.assertTrue(report2["incremental"])
            alloc_errs = "\n".join(report2["checks"]["allocation-counter"]["failures"])
            hot_errs = "\n".join(report2["checks"]["hotpath"]["failures"])
            self.assertIn("SampleBadAllocTests.cs:3", alloc_errs)
            self.assertIn("Fix:", alloc_errs)
            self.assertIn("using System.Linq", hot_errs)
            self.assertIn("Enum.IsDefined", hot_errs)
            self.assertIn("Physics2D.*All", hot_errs)
            self.assertIn("LINQ", hot_errs)
            self.assertIn("Fix:", hot_errs)

    def test_runtime_driver_hideflags_rule(self) -> None:
        with tempfile.TemporaryDirectory(prefix="ze-lint-hideflags-") as tmp:
            root = Path(tmp)
            self._seed_editorconfig(root)
            pkg = root / "com.zerogamestudio.zeroengine.sample"

            # Positive 1: PlayMode HideInHierarchy | DontSaveInBuild is allowed.
            good1 = pkg / "Runtime/GoodDriver.cs"
            good1.parent.mkdir(parents=True, exist_ok=True)
            good1.write_text(
                "using UnityEngine;\n"
                "public sealed class GoodDriver : MonoBehaviour {\n"
                "  static GoodDriver _inst;\n"
                "  static void Ensure() {\n"
                "    var go = new GameObject(\"Good\") { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild };\n"
                "    DontDestroyOnLoad(go);\n"
                "    _inst = go.AddComponent<GoodDriver>();\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            # Positive 2: Application.isPlaying ternary fallback is allowed.
            good2 = pkg / "Runtime/GoodHybridDriver.cs"
            good2.write_text(
                "using UnityEngine;\n"
                "public sealed class GoodHybridDriver : MonoBehaviour {\n"
                "  static void Ensure() {\n"
                "    var go = new GameObject(\"Hybrid\") {\n"
                "      hideFlags = Application.isPlaying ? (HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild) : HideFlags.HideAndDontSave\n"
                "    };\n"
                "    if (Application.isPlaying) DontDestroyOnLoad(go);\n"
                "    go.AddComponent<GoodHybridDriver>();\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            # Positive 3: Procedural Material with HideAndDontSave near DontDestroyOnLoad must NOT false-positive.
            good3 = pkg / "Runtime/GoodWithMaterial.cs"
            good3.write_text(
                "using UnityEngine;\n"
                "public sealed class GoodWithMaterial : MonoBehaviour {\n"
                "  static void Ensure(Shader s) {\n"
                "    var go = new GameObject(\"Good\") { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSaveInBuild };\n"
                "    DontDestroyOnLoad(go);\n"
                "    var mat = new Material(s) { hideFlags = HideFlags.HideAndDontSave };\n"
                "    var prof = ScriptableObject.CreateInstance<ScriptableObject>();\n"
                "    prof.hideFlags = HideFlags.HideAndDontSave;\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            rc, report = _run_lint(root, "--stage", "audit")
            self.assertEqual(rc, 0, report)
            self.assertTrue(report["checks"]["runtime-driver-hideflags"]["ok"])

            # Negatives: direct HideAndDontSave, inverted/negated ternary, non-MonoBehaviour helper, MonoBehaviour subclass.
            (pkg / "Runtime/BadDriver.cs").write_text(
                "using UnityEngine;\n"
                "public sealed class BadDriver : MonoBehaviour {\n"
                "  static void Ensure() {\n"
                "    var go = new GameObject(\"Bad\") { hideFlags = HideFlags.HideAndDontSave };\n"
                "    DontDestroyOnLoad(go);\n"
                "    go.AddComponent<BadDriver>();\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            (pkg / "Runtime/BadInvertedTernary.cs").write_text(
                "using UnityEngine;\n"
                "public sealed class BadInvertedTernary {\n"
                "  static void Ensure() {\n"
                "    var go = new GameObject(\"Inv\") {\n"
                "      hideFlags = Application.isPlaying ? HideFlags.HideAndDontSave : HideFlags.None\n"
                "    };\n"
                "    DontDestroyOnLoad(go);\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            (pkg / "Runtime/BadNegatedTernary.cs").write_text(
                "using UnityEngine;\n"
                "public sealed class BadNegatedTernary {\n"
                "  static void Ensure() {\n"
                "    var go = new GameObject(\"Neg\") {\n"
                "      hideFlags = !Application.isPlaying ? HideFlags.HideInHierarchy : HideFlags.HideAndDontSave\n"
                "    };\n"
                "    DontDestroyOnLoad(go);\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            (pkg / "Runtime/BadHelperHost.cs").write_text(
                "using UnityEngine;\n"
                "public sealed class BadHelperHost {\n"
                "  static void Ensure() {\n"
                "    var host = new GameObject(\"Vol\");\n"
                "    host.hideFlags =\n"
                "      HideFlags.DontSave;\n"
                "    DontDestroyOnLoad(host);\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            (pkg / "Runtime/BadThisGameObject.cs").write_text(
                "using UnityEngine;\n"
                "public sealed class BadThisGameObject : MonoBehaviour {\n"
                "  void Awake() {\n"
                "    gameObject.hideFlags = HideFlags.HideAndDontSave;\n"
                "    DontDestroyOnLoad(this.gameObject);\n"
                "  }\n"
                "}\n",
                encoding="utf-8",
            )
            rc2, report2 = _run_lint(root, "--stage", "audit")
            self.assertEqual(rc2, 1, report2)
            errs = "\n".join(report2["checks"]["runtime-driver-hideflags"]["failures"])
            self.assertIn("BadDriver.cs:4", errs)
            self.assertIn("BadInvertedTernary.cs:5", errs)
            self.assertIn("BadNegatedTernary.cs:5", errs)
            self.assertIn("BadHelperHost.cs:6", errs)
            self.assertIn("BadThisGameObject.cs:4", errs)
            self.assertIn("Fix:", errs)

    def test_real_repo_audit_and_fast_incremental(self) -> None:
        manifest = json.loads((REPO_ROOT / ".zgs-lint.json").read_text(encoding="utf-8"))
        self.assertEqual(manifest["script"], "Tools/Lint/ze_lint.py")
        rc, report = _run_lint(REPO_ROOT, "--stage", "audit")
        self.assertEqual(rc, 0, json.dumps(report, indent=2))
        self.assertTrue(report["ok"])
        self.assertGreater(report["checks"]["allocation-counter"]["filesScanned"], 100)

    def test_editorconfig_uac20xx_hot_vs_cold_empirical(self) -> None:
        """Empirical check via Unity 6.7 csc.dll + Unity.Analyzers.Common.dll when installed."""
        unity_root = Path(r"D:\unity\editors\6000.7.0f1\Editor\Data")
        dotnet_exe = unity_root / r"DotNetSdk\dotnet.exe"
        csc_matches = list((unity_root / "DotNetSdk").glob("sdk/*/Roslyn/bincore/csc.dll")) if unity_root.is_dir() else []
        analyzer_dll = unity_root / r"Tools\BuildPipeline\Unity.Analyzers\Unity.Analyzers.Common.dll"
        slot_rsp = Path(r"D:\unity\projects\_workspaces\ZE_Host_01\Library\Bee\artifacts\1900b0aE.dag\ZeroEngine.Pathfinding2D.rsp")
        if not (dotnet_exe.is_file() and csc_matches and analyzer_dll.is_file() and slot_rsp.is_file()):
            self.skipTest("Local Unity 6.7 Roslyn toolchain or ZE_Host_01 Bee rsp unavailable.")

        slot_root = slot_rsp.parents[4]
        base_flags: list[str] = []
        for raw in slot_rsp.read_text(encoding="utf-8-sig").splitlines():
            st = raw.strip()
            if st.startswith(("-r:", "/r:", "-define:", "/define:", "-langversion:", "-nullable:", "-nostdlib", "-noconfig")):
                if st.startswith(("-r:", "/r:")):
                    pref, val = st.split(":", 1)
                    val = val.strip('"')
                    if not Path(val).is_absolute():
                        val = str(slot_root / val)
                    base_flags.append(f'{pref}:"{val}"')
                else:
                    base_flags.append(st)
        base_flags.append(f'-analyzer:"{analyzer_dll}"')

        with tempfile.TemporaryDirectory(prefix="ze-ec-emp-") as tmp:
            troot = Path(tmp)
            self._seed_editorconfig(troot)
            sample = (
                "using System.Linq;\n"
                "public static class ProbeType {\n"
                "  public static int CountPos(int[] arr) => arr.Count(x => x > 0);\n"
                "}\n"
            )
            hot = troot / "com.zerogamestudio.zeroengine.sample/Runtime/Probe.Hot.cs"
            cold = troot / "com.zerogamestudio.zeroengine.sample/Runtime/ProbeCold.cs"
            hot.parent.mkdir(parents=True, exist_ok=True)
            hot.write_text(sample, encoding="utf-8")
            cold.write_text(sample.replace("ProbeType", "ProbeColdType"), encoding="utf-8")

            def _compile(cs_path: Path, name: str) -> subprocess.CompletedProcess:
                rsp_f = troot / f"{name}.rsp"
                rsp_f.write_text(
                    "\n".join(base_flags + [
                        "-t:library",
                        f'-analyzerconfig:"{troot / ".editorconfig"}"',
                        f'-out:"{troot / (name + ".dll")}"',
                        f'"{cs_path}"',
                    ]) + "\n",
                    encoding="utf-8",
                )
                return subprocess.run([str(dotnet_exe), str(csc_matches[0]), "/nologo", f"@{rsp_f}"], capture_output=True, text=True)

            r_hot = _compile(hot, "hot")
            r_cold = _compile(cold, "cold")
            self.assertNotEqual(r_hot.returncode, 0, r_hot.stdout + r_hot.stderr)
            self.assertIn("error UAC2001", r_hot.stdout + r_hot.stderr)
            self.assertEqual(r_cold.returncode, 0, r_cold.stdout + r_cold.stderr)


if __name__ == "__main__":
    unittest.main()
