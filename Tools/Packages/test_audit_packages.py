import json
from pathlib import Path
import tempfile
import unittest

from audit_packages import CANONICAL_REPOSITORY, inspect


class PackageAuditTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)

    def package(self, suffix, references=(), dependencies=(), **assembly_fields):
        name = "com.zerogamestudio." + suffix
        folder = self.root / name
        folder.mkdir()
        manifest = dict(name=name, version="1.0.0", displayName=suffix, description="Fixture", unity="6000.6", author=dict(name="Fixture"), license="MIT", repository=dict(url=CANONICAL_REPOSITORY, directory=name), dependencies={"com.zerogamestudio." + x: "1.0.0" for x in dependencies})
        (folder / "package.json").write_text(json.dumps(manifest), encoding="utf-8")
        (folder / "README.md").write_text("Fixture", encoding="utf-8")
        (folder / "Runtime").mkdir()
        assembly = dict(name="ZeroEngine." + suffix, references=list(references), **assembly_fields)
        (folder / "Runtime" / "Fixture.asmdef").write_text(json.dumps(assembly), encoding="utf-8")
        return folder

    def codes(self):
        return [x["code"] for x in inspect(self.root)["findings"]]

    def test_package_minimum_cannot_fall_below_supported_editor_baseline(self):
        folder = self.package("old-minimum")
        path = folder / "package.json"
        manifest = json.loads(path.read_text())
        manifest["unity"] = "6000.5"
        path.write_text(json.dumps(manifest), encoding="utf-8")
        self.assertEqual(["metadata.unity-baseline"], self.codes())

    def test_declared_transitive_dependency_resolves(self):
        self.package("core")
        self.package("data", dependencies=["core"])
        self.package("feature", references=["ZeroEngine.core"], dependencies=["data"])
        self.assertEqual([], self.codes())

    def test_missing_package_and_assembly_dependencies_are_distinct(self):
        self.package("core")
        self.package("feature", references=["ZeroEngine.core"], dependencies=["missing"])
        self.assertCountEqual(["dependency.missing-package", "dependency.undeclared"], self.codes())

    def test_editor_constraint_allows_editor_reference(self):
        self.package("editor", includePlatforms=["Editor"])
        self.package("test", references=["ZeroEngine.editor"], dependencies=["editor"], defineConstraints=["UNITY_INCLUDE_TESTS", "UNITY_EDITOR"])
        self.assertNotIn("assembly.runtime-to-editor", self.codes())

    def test_runtime_editor_dependency_is_rejected(self):
        self.package("editor", includePlatforms=["Editor"])
        self.package("runtime", references=["ZeroEngine.editor"], dependencies=["editor"])
        self.assertIn("assembly.runtime-to-editor", self.codes())

    def test_duplicate_guid_and_assembly_are_reported(self):
        first = self.package("one")
        second = self.package("two")
        for folder in (first, second):
            (folder / "Runtime" / "Fixture.asmdef").write_text(json.dumps(dict(name="Duplicate", references=[])), encoding="utf-8")
            (folder / "Runtime" / "Fixture.asmdef.meta").write_text("guid: " + "a" * 32 + "\n", encoding="utf-8")
        self.assertCountEqual(["assembly.duplicate", "asset.duplicate-guid"], self.codes())

    def test_cycle_reports_real_dependency_cycle(self):
        self.package("one", references=["ZeroEngine.two"], dependencies=["two"])
        self.package("two", references=["ZeroEngine.one"], dependencies=["one"])
        self.assertEqual(["assembly.cycle"], self.codes())

    def test_missing_optional_integration_is_warning(self):
        self.package("core")
        self.package("optional", references=["ZeroEngine.core"], defineConstraints=["OPT_IN"])
        findings = inspect(self.root)["findings"]
        self.assertEqual("dependency.optional-undeclared", findings[0]["code"])
        self.assertEqual("warning", findings[0]["severity"])

    def test_two_different_assemblies_in_one_folder_are_rejected(self):
        folder = self.package("one")
        (folder / "Runtime" / "Other.asmdef").write_text(json.dumps(dict(name="Other", references=[])), encoding="utf-8")
        self.assertEqual(["assembly.multiple-definitions"], self.codes())

    def test_duplicate_assembly_reference_is_reported(self):
        self.package("one", references=["External", "External"])
        self.assertEqual(["assembly.duplicate-reference"], self.codes())

    def test_missing_file_metadata_is_rejected_and_empty_folder_metadata_is_preserved(self):
        folder = self.package("one")
        (folder / "Removed.cs.meta").write_text("guid: " + "b" * 32 + "\n", encoding="utf-8")
        (folder / "Empty.meta").write_text("guid: " + "c" * 32 + "\nfolderAsset: yes\n", encoding="utf-8")
        self.assertEqual(["asset.orphan-meta"], self.codes())

    def test_json_calls_require_their_own_builtin_module_declaration(self):
        folder = self.package("json")
        (folder / "Runtime/Save.cs").write_text("class Save { string Encode() => UnityEngine.JsonUtility.ToJson(this); }", encoding="utf-8")
        self.assertEqual(["dependency.jsonserialize"], self.codes())
        manifest_path = folder / "package.json"
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        manifest["dependencies"]["com.unity.modules.jsonserialize"] = "1.0.0"
        manifest_path.write_text(json.dumps(manifest), encoding="utf-8")
        self.assertEqual([], self.codes())

    def test_production_test_runner_tool_requires_the_framework_package(self):
        self.package("tools", references=["UnityEditor.TestRunner"], includePlatforms=["Editor"])
        self.assertEqual(["dependency.test-framework"], self.codes())
        self.package("tests", references=["UnityEditor.TestRunner"], defineConstraints=["UNITY_INCLUDE_TESTS"])
        self.assertEqual(["dependency.test-framework"], self.codes())

    def test_portable_csproj_contract_rejects_direct_runtime_tests_and_core_drift(self):
        folder = self.package("portable", noEngineReferences=True)
        (folder / "Runtime" / "Core.cs").write_text("public class Core {}", encoding="utf-8")
        (folder / "Tests").mkdir()
        (folder / "Tests" / "CoreTests.cs").write_text("public class CoreTests {}", encoding="utf-8")
        core_dir = folder / "Tools~" / "PortableCore"
        test_dir = folder / "Tools~" / "PortableTests"
        core_dir.mkdir(parents=True)
        test_dir.mkdir(parents=True)
        core_proj = core_dir / "ZeroEngine.portable.csproj"
        test_proj = test_dir / "ZeroEngine.portable.Tests.csproj"
        core_proj.write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>netstandard2.1</TargetFramework>'
            '<AssemblyName>ZeroEngine.portable</AssemblyName><LangVersion>9.0</LangVersion></PropertyGroup>'
            '<ItemGroup><Compile Include="../../Runtime/Core.cs" /></ItemGroup></Project>',
            encoding="utf-8",
        )
        test_proj.write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>'
            '<ItemGroup><ProjectReference Include="../PortableCore/ZeroEngine.portable.csproj" /></ItemGroup>'
            '<ItemGroup><Compile Include="../../Tests/CoreTests.cs" /></ItemGroup></Project>',
            encoding="utf-8",
        )
        self.assertEqual([], self.codes())

        # Corrupt test to compile Runtime directly without ProjectReference + corrupt Core LangVersion & missing .cs
        (folder / "Runtime" / "Extra.cs").write_text("public class Extra {}", encoding="utf-8")
        core_proj.write_text(core_proj.read_text(encoding="utf-8").replace("9.0", "12.0"), encoding="utf-8")
        test_proj.write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>'
            '<ItemGroup><Compile Include="../../Runtime/Core.cs" /></ItemGroup></Project>',
            encoding="utf-8",
        )
        codes = set(self.codes())
        self.assertIn("portable.test-direct-runtime", codes)
        self.assertIn("portable.core-langversion", codes)
        self.assertIn("portable.core-asmdef-drift", codes)

    def test_builtin_unity_define_constraint_does_not_downgrade_undeclared_internal_dep(self):
        self.package("core")
        self.package("feature", references=["ZeroEngine.core"], defineConstraints=["UNITY_EDITOR"])
        self.package("neg-bypass", references=["ZeroEngine.core"], defineConstraints=["!OPT_IN"])
        self.package("or-bypass", references=["ZeroEngine.core"], defineConstraints=["UNITY_EDITOR || OPT_IN"])
        self.package("and-valid", references=["ZeroEngine.core"], defineConstraints=["UNITY_EDITOR && OPT_IN"])
        findings = {f["package"]: (f["code"], f["severity"]) for f in inspect(self.root)["findings"]}
        self.assertEqual(findings["com.zerogamestudio.feature"], ("dependency.undeclared", "error"))
        self.assertEqual(findings["com.zerogamestudio.neg-bypass"], ("dependency.undeclared", "error"))
        self.assertEqual(findings["com.zerogamestudio.or-bypass"], ("dependency.undeclared", "error"))
        self.assertEqual(findings["com.zerogamestudio.and-valid"], ("dependency.optional-undeclared", "warning"))

    def test_undeclared_external_unity_assembly_reference_is_error_unless_declared_or_version_defined(self):
        self.package("net", references=["Unity.Netcode.Runtime"])
        findings = inspect(self.root)["findings"]
        self.assertEqual(["dependency.external-undeclared"], [f["code"] for f in findings])
        self.assertEqual("error", findings[0]["severity"])

        self.package(
            "net-opt",
            references=["Unity.Netcode.Runtime"],
            versionDefines=[{"name": "com.unity.netcode.gameobjects", "expression": "", "define": "ZE_NGO"}],
        )
        folder = self.package("net-decl", references=["Unity.Netcode.Runtime"])
        mpath = folder / "package.json"
        m = json.loads(mpath.read_text(encoding="utf-8"))
        m["dependencies"]["com.unity.netcode.gameobjects"] = "2.0.0"
        mpath.write_text(json.dumps(m), encoding="utf-8")
        codes_by_pkg = {f["package"]: f["code"] for f in inspect(self.root)["findings"]}
        self.assertNotIn("com.zerogamestudio.net-opt", codes_by_pkg)
        self.assertNotIn("com.zerogamestudio.net-decl", codes_by_pkg)

    def test_unity_version_rejects_trailing_garbage(self):
        folder = self.package("bad-ver")
        mpath = folder / "package.json"
        m = json.loads(mpath.read_text(encoding="utf-8"))
        m["unity"] = "6000.6-invalid"
        mpath.write_text(json.dumps(m), encoding="utf-8")
        self.assertEqual(["metadata.unity-baseline"], self.codes())


if __name__ == "__main__":
    unittest.main()
