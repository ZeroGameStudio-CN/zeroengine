"""Exercise the shipped PowerShell checks on source-only copies, never on a live Editor."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from contextlib import contextmanager

ROOT = Path(__file__).resolve().parents[2]
PREFIX = "com.zerogamestudio.zeroengine."
DASHBOARD = "Test-ZeroEngineDashboardDescriptors.ps1"
EDITOR = "Test-ZeroEngineEditorUiContract.ps1"


class EditorContracts(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        cls.root = Path(tmp.name)
        for manifest in ROOT.glob("com.zerogamestudio.*/package.json"):
            dest = cls.root / manifest.parent.name
            dest.mkdir()
            shutil.copyfile(manifest, dest / manifest.name)
            editor = manifest.parent / "Editor"
            if editor.is_dir():
                for f in editor.rglob("*"):
                    if f.is_file() and (f.suffix in {".cs", ".asmdef", ".uss", ".json"}
                                        or f.name == "ZeroEngineDashboardModule.json.meta"):
                        target = cls.root / f.relative_to(ROOT)
                        target.parent.mkdir(parents=True, exist_ok=True)
                        shutil.copyfile(f, target)
        fixture = Path(PREFIX + "editor-ui/Tests/Editor/Fixtures/EditorUiWindowCoverage.json")
        (cls.root / fixture).parent.mkdir(parents=True)
        shutil.copyfile(ROOT / fixture, cls.root / fixture)

    def check(self, script, error=None, *args):
        flag = "-RootPath" if script == DASHBOARD else "-RepoRoot"
        result = subprocess.run(
            ["pwsh", "-NoProfile", "-NonInteractive", "-File", str(ROOT / "Tools/Tests" / script),
             flag, str(self.root), *args], cwd=self.root, encoding="utf-8", errors="replace",
            stdin=subprocess.DEVNULL, capture_output=True, timeout=90,
            creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
        )
        output = result.stdout + result.stderr
        if error is None:
            self.assertEqual(result.returncode, 0, output)
            self.assertIn("PASS", output)
        else:
            self.assertNotEqual(result.returncode, 0, output)
            self.assertIn(error, output)

    @contextmanager
    def altered(self, relative, mutate):
        file = self.root / (PREFIX + relative)
        original = file.read_bytes()
        try:
            changed = mutate(original)
            self.assertNotEqual(changed, original)
            file.write_bytes(changed)
            yield
        finally:
            file.write_bytes(original)

    def test_real_descriptors_and_editor_contract(self):
        self.check(DASHBOARD)
        self.check(EDITOR)

    def test_required_panel_cannot_disappear(self):
        def without_panel(raw):
            obj = json.loads(raw)
            obj["panels"] = [x for x in obj["panels"] if x["id"] != "favorites"]
            return json.dumps(obj).encode()

        with self.altered("authoring/Editor/ZeroEngineDashboardModule.json", without_panel):
            self.check(DASHBOARD, "Missing or mismatched workspace panel")

    def test_dashboard_cannot_write_or_use_sibling_editor_types(self):
        with self.altered("authoring/Editor/Dashboard/ZeroEngineDashboard.cs",
                          lambda raw: raw + b'\nclass Probe { void Write() { File.WriteAllText("p", ""); } }'):
            self.check(DASHBOARD, "forbidden side-effect token")
        with self.altered("authoring/Editor/Dashboard/ZeroEngine.Dashboard.Editor.asmdef",
                          lambda raw: raw.replace(b'"ZeroEngine.EditorUI.Editor"', b'"ZeroEngine.EditorUI.Editor", "ZGS.DataToolkit.Editor"')):
            self.check(DASHBOARD, "Dashboard production asmdef")

    def test_legacy_lane_needs_the_real_sibling_closure(self):
        manifest = self.root / "manifest.json"
        manifest.write_text(json.dumps({"dependencies": {PREFIX[:-1]: "file:legacy"}}), encoding="utf-8")
        self.check(DASHBOARD, "Legacy compatibility bundle is missing", "-ProjectManifest", str(manifest))

    def test_incompatible_version_and_dependency_fail(self):
        for version in ("1.5.0", "3.0.0"):
            with self.subTest(version=version), self.altered("editor-ui/package.json",
                    lambda raw: json.dumps(dict(json.loads(raw), version=version)).encode()):
                self.check(EDITOR, "Unsupported editor-ui source version")
        def bad_dependency(raw):
            doc = json.loads(raw)
            doc["dependencies"][PREFIX + "editor-ui"] = "99.0.0"
            return json.dumps(doc).encode()

        with self.altered("authoring/package.json", bad_dependency):
            self.check(EDITOR, "Unexpected editor-ui dependency")

    def test_missing_assembly_reference_is_not_hidden_by_package_merge(self):
        with self.altered("authoring/Editor/DataToolkit/ZGS.DataToolkit.Editor.asmdef",
                          lambda raw: raw.replace(b"ZeroEngine.EditorUI.Editor", b"Other.Editor")):
            self.check(EDITOR, "Editor assembly references differ")

    def test_coverage_rejects_byte_only_drift_and_semantic_drift(self):
        path = "editor-ui/Tests/Editor/Fixtures/EditorUiWindowCoverage.json"
        for label, mutate in (
            ("BOM", lambda raw: raw[3:] if raw.startswith(b"\xef\xbb\xbf") else b"\xef\xbb\xbf" + raw),
            ("line endings", lambda raw: raw.replace(b"\r\n", b"\n") if b"\r\n" in raw else raw.replace(b"\n", b"\r\n")),
            ("field", lambda raw: raw.replace(b'"migrated"', b'"unverified"', 1)),
        ):
            with self.subTest(case=label), self.altered(path, mutate):
                self.check(EDITOR, "Production and fixture coverage bytes differ")

    def test_missing_window_route_cannot_hide_behind_equal_copies(self):
        with self.altered("multiplayer/Editor/ZeroEngineDashboardModule.json",
                          lambda raw: raw.replace(b"multiplayer-local-launcher", b"unexpected-window")):
            self.check(EDITOR, "Coverage descriptor IDs")

    def test_theme_cannot_write_assets(self):
        with self.altered("editor-ui/Editor/Toolkit/ZeTheme.cs",
                          lambda raw: raw + b"\nclass Probe { void Save() { AssetDatabase.SaveAssets(); } }"):
            self.check(EDITOR, "Forbidden editor side effect")


if __name__ == "__main__":
    unittest.main()
