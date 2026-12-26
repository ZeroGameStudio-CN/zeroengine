import io
import json
from pathlib import Path
import tarfile
import tempfile
import unittest

from slim_audit import inspect_consumer, inspect_repo, simulate_merge


class SlimAuditTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="ze-slim-audit-")
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.repo = self.root / "repo"
        self.repo.mkdir()

    def _pkg(self, short_name, deps=None, ext_deps=None, rt_cs=None, ed_cs=None, test_cs=None, asm_refs=()):
        pid = "com.zerogamestudio." + short_name
        pdir = self.repo / pid
        pdir.mkdir(parents=True)
        manifest_deps = {}
        for d in deps or ():
            manifest_deps["com.zerogamestudio." + d] = "1.0.0"
        for d in ext_deps or ():
            manifest_deps[d] = "1.0.0"
        (pdir / "package.json").write_text(
            json.dumps({"name": pid, "version": "1.0.0", "unity": "6000.6", "dependencies": manifest_deps}),
            encoding="utf-8",
        )
        (pdir / "Runtime").mkdir()
        (pdir / "Runtime" / f"{short_name}.asmdef").write_text(
            json.dumps({"name": f"ZE.{short_name}", "references": list(asm_refs)}),
            encoding="utf-8",
        )
        for fname, code in (rt_cs or {"Core.cs": "public class Core {}"}).items():
            (pdir / "Runtime" / fname).write_text(code, encoding="utf-8")
        if ed_cs:
            (pdir / "Editor").mkdir()
            (pdir / "Editor" / f"{short_name}.Editor.asmdef").write_text(
                json.dumps({"name": f"ZE.{short_name}.Editor", "includePlatforms": ["Editor"]}),
                encoding="utf-8",
            )
            for fname, code in ed_cs.items():
                (pdir / "Editor" / fname).write_text(code, encoding="utf-8")
        if test_cs:
            (pdir / "Tests" / "Editor").mkdir(parents=True)
            (pdir / "Tests" / "Editor" / f"{short_name}.Tests.asmdef").write_text(
                json.dumps({"name": f"ZE.{short_name}.Tests", "includePlatforms": ["Editor"], "optionalUnityReferences": ["TestAssemblies"]}),
                encoding="utf-8",
            )
            for fname, code in test_cs.items():
                (pdir / "Tests" / "Editor" / fname).write_text(code, encoding="utf-8")
        return pid

    def test_baseline_detects_package_cycles_and_auto_hooks(self):
        self._pkg("zeroengine.a", deps=["zeroengine.b"], rt_cs={"Boot.cs": "[RuntimeInitializeOnLoadMethod]\npublic class Boot {}"})
        self._pkg("zeroengine.b", deps=["zeroengine.a"])
        report = inspect_repo(self.repo)
        self.assertEqual(report["totals"]["packageCycleCount"], 1)
        self.assertIn("RuntimeInitializeOnLoadMethod", report["packages"]["com.zerogamestudio.zeroengine.a"]["autoHooks"])

    def test_simulate_merge_catches_sdk_leak_and_validates_optional_exemption(self):
        p_core = self._pkg("zeroengine.console")
        p_ui = self._pkg("zeroengine.console.ui", deps=["zeroengine.console"], ext_deps=["com.unity.ugui"])
        report = inspect_repo(self.repo)

        leak_map = {"name": "leak", "targets": {p_core: {"sources": [p_core, p_ui]}}}
        sim_leak = simulate_merge(report, leak_map)
        self.assertFalse(sim_leak["valid"])
        self.assertEqual(len(sim_leak["sdkLeaks"]), 1)
        self.assertEqual(sim_leak["sdkLeaks"][0]["addedExternalDeps"], ["com.unity.ugui"])

        clean_map = {
            "name": "clean",
            "targets": {
                p_core: {
                    "sources": [p_core, p_ui],
                    "optionalExternalModules": {"com.unity.ugui": [p_ui]},
                }
            },
        }
        sim_clean = simulate_merge(report, clean_map)
        self.assertTrue(sim_clean["valid"])
        self.assertEqual(sim_clean["sdkLeaks"], [])

    def test_simulate_merge_rejects_unmapped_or_cyclic_merge(self):
        p_a = self._pkg("zeroengine.a")
        p_b = self._pkg("zeroengine.b", deps=["zeroengine.a"])
        p_c = self._pkg("zeroengine.c", deps=["zeroengine.b"])
        report = inspect_repo(self.repo)

        # Merging a + c while keeping b separate creates cycle (a+c) -> b -> (a+c)
        cyclic_map = {"name": "cycle", "targets": {p_a: {"sources": [p_a, p_c]}, p_b: {"sources": [p_b]}}}
        sim = simulate_merge(report, cyclic_map)
        self.assertFalse(sim["valid"])
        self.assertEqual(len(sim["cycles"]), 1)

        # Missing p_c fails validation
        missing_map = {"name": "missing", "targets": {p_a: {"sources": [p_a]}, p_b: {"sources": [p_b]}}}
        sim2 = simulate_merge(report, missing_map)
        self.assertFalse(sim2["valid"])
        self.assertTrue(any("Unmapped" in e for e in sim2["errors"]))

    def test_consumer_delivery_simulation_honors_testables_and_strips_root_tests(self):
        proj = self.root / "consumer"
        arch = proj / "Packages" / "ZEArchives"
        arch.mkdir(parents=True)
        (proj / "Assets").mkdir()

        def make_tgz(path: Path, name: str):
            files = {
                "package/package.json": json.dumps({"name": name, "version": "1.0.0"}).encode(),
                "package/Runtime/Foo.asmdef": json.dumps({"name": f"{name}.RT"}).encode(),
                "package/Runtime/Foo.cs": b"public class Foo {}\n" * 40,
                "package/Tests/Editor/Foo.Tests.asmdef": json.dumps({"name": f"{name}.Tests"}).encode(),
                "package/Tests/Editor/FooTests.cs": b"public class FooTests {}\n" * 200,
                "package/Tests.meta": b"fileFormatVersion: 2\nguid: 11111111111111111111111111111111\nfolderAsset: yes\n",
            }
            with tarfile.open(path, "w:gz") as tf:
                for k, data in files.items():
                    info = tarfile.TarInfo(k)
                    info.size = len(data)
                    tf.addfile(info, io.BytesIO(data))

        make_tgz(arch / "com.zerogamestudio.zeroengine.alpha-1.0.0.tgz", "com.zerogamestudio.zeroengine.alpha")
        make_tgz(arch / "com.zerogamestudio.zeroengine.beta-1.0.0.tgz", "com.zerogamestudio.zeroengine.beta")
        (proj / "Packages" / "manifest.json").write_text(
            json.dumps({
                "dependencies": {
                    "com.zerogamestudio.zeroengine.alpha": "file:ZEArchives/com.zerogamestudio.zeroengine.alpha-1.0.0.tgz",
                    "com.zerogamestudio.zeroengine.beta": "file:ZEArchives/com.zerogamestudio.zeroengine.beta-1.0.0.tgz",
                },
                "testables": ["com.zerogamestudio.zeroengine.beta"],
            }),
            encoding="utf-8",
        )
        rep = inspect_consumer("demo", proj)
        self.assertEqual(rep["packages"]["com.zerogamestudio.zeroengine.alpha"]["origAsmdefs"], 2)
        self.assertEqual(rep["packages"]["com.zerogamestudio.zeroengine.alpha"]["consumerV1Asmdefs"], 1)
        self.assertEqual(rep["packages"]["com.zerogamestudio.zeroengine.beta"]["consumerV1Asmdefs"], 2)
        self.assertLess(rep["deliverySimulation"]["consumerV1UncBytes"], rep["deliverySimulation"]["origUncBytes"])

    def test_consumer_audit_detects_non_font_preset_scriptableobject_guid_references(self):
        proj = self.root / "preset-consumer"
        arch = proj / "Packages" / "ZEArchives"
        arch.mkdir(parents=True)
        (proj / "Assets").mkdir()

        preset_guid = "abcdef0123456789abcdef0123456789"
        tgz_path = arch / "com.zerogamestudio.zeroengine.input-hints-0.4.0.tgz"
        files = {
            "package/package.json": json.dumps({"name": "com.zerogamestudio.zeroengine.input-hints", "version": "0.4.0"}).encode(),
            "package/Runtime/Presets/ZE Pixel Input Hints.asset": b"%YAML 1.1\n",
            "package/Runtime/Presets/ZE Pixel Input Hints.asset.meta": f"guid: {preset_guid}\n".encode(),
        }
        with tarfile.open(tgz_path, "w:gz") as tf:
            for k, data in files.items():
                info = tarfile.TarInfo(k)
                info.size = len(data)
                tf.addfile(info, io.BytesIO(data))

        (proj / "Packages" / "manifest.json").write_text(
            json.dumps({"dependencies": {"com.zerogamestudio.zeroengine.input-hints": "file:ZEArchives/com.zerogamestudio.zeroengine.input-hints-0.4.0.tgz"}}),
            encoding="utf-8",
        )
        (proj / "Assets" / "Hud.prefab").write_text(
            f"style: {{fileID: 11400000, guid: {preset_guid}, type: 2}}\n",
            encoding="utf-8",
        )
        rep = inspect_consumer("preset-demo", proj)
        self.assertEqual(len(rep["presetFontGuidHits"]), 1)
        self.assertEqual(rep["presetFontGuidHits"][0]["guid"], preset_guid)

        # Source baseline inspect_repo MUST index the exact same non-font Runtime/Presets & Samples~/PresetStyles GUIDs!
        ih = self.repo / "com.zerogamestudio.zeroengine.input-hints"
        (ih / "Runtime" / "Presets").mkdir(parents=True)
        (ih / "Samples~" / "PresetStyles").mkdir(parents=True)
        (ih / "package.json").write_text(json.dumps({"name": "com.zerogamestudio.zeroengine.input-hints", "version": "0.5.0"}), encoding="utf-8")
        (ih / "Runtime" / "Presets" / "StyleA.asset.meta").write_text(f"guid: {preset_guid}\n", encoding="utf-8")
        sample_guid = "11223344556677889900aabbccddeeff"
        (ih / "Samples~" / "PresetStyles" / "StyleB.asset.meta").write_text(f"guid: {sample_guid}\n", encoding="utf-8")
        repo_rep = inspect_repo(self.repo)
        found = repo_rep["packages"]["com.zerogamestudio.zeroengine.input-hints"]["presetFontGuids"]
        self.assertIn(preset_guid, found)
        self.assertIn(sample_guid, found)


if __name__ == "__main__":
    unittest.main()
