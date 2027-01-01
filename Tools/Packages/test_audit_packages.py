import json
from pathlib import Path
import tempfile
import unittest

from audit_packages import CANONICAL_REPOSITORY, inspect, inspect_delivery
import sys
_RP = Path(__file__).resolve().parent / "registry-preview"
if str(_RP) not in sys.path:
    sys.path.insert(0, str(_RP))
import sign_release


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
        self.assertCountEqual(["assembly.cycle", "dependency.package-cycle"], self.codes())

    def test_package_cycle_without_assembly_cycle_is_reported(self):
        self.package("one", dependencies=["two"])
        self.package("two", dependencies=["one"])
        self.assertEqual(["dependency.package-cycle"], self.codes())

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

    def _prepare_delivery_fixture(self, profile="consumer-v1", extra_runtime_refs=(), extra_asset_text=None, with_sample=False):
        name = "com.zerogamestudio.zeroengine.demo"
        src_pkg = self.root / name
        src_pkg.mkdir(parents=True)
        manifest = {
            "name": name, "version": "1.0.0", "displayName": "ZeroEngine Demo",
            "description": "Fixture", "unity": "6000.6", "author": {"name": "ZeroGameStudio"},
            "license": "MIT", "repository": {"url": CANONICAL_REPOSITORY, "directory": name},
            "dependencies": {},
        }
        if with_sample:
            manifest["samples"] = [{"displayName": "Basic", "path": "Samples~/Basic"}]
        (src_pkg / "package.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
        (src_pkg / "README.md").write_text("Demo\n", encoding="utf-8")
        (src_pkg / "Runtime").mkdir()
        (src_pkg / "Runtime" / "Demo.asmdef").write_text(
            json.dumps({"name": "ZeroEngine.Demo", "references": list(extra_runtime_refs)}), encoding="utf-8"
        )
        (src_pkg / "Runtime" / "Demo.cs").write_text("public class Demo {}\n", encoding="utf-8")
        if extra_asset_text is not None:
            (src_pkg / "Runtime" / "Demo.asset").write_text(extra_asset_text, encoding="utf-8")
        if with_sample:
            (src_pkg / "Samples~" / "Basic").mkdir(parents=True)
            (src_pkg / "Samples~" / "Basic" / "Sample.cs").write_text("public class Sample {}\n", encoding="utf-8")
        (src_pkg / "Tests" / "Editor").mkdir(parents=True)
        (src_pkg / "Tests.meta").write_text("guid: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\nfolderAsset: yes\n", encoding="utf-8")
        (src_pkg / "Tests" / "Editor" / "Demo.Tests.asmdef").write_text(
            json.dumps({"name": "ZeroEngine.Demo.Tests", "includePlatforms": ["Editor"], "optionalUnityReferences": ["TestAssemblies"]}),
            encoding="utf-8",
        )
        (src_pkg / "Tests" / "Editor" / "Demo.Tests.asmdef.meta").write_text(
            "guid: bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\n", encoding="utf-8"
        )
        (src_pkg / "Tests" / "Editor" / "Fixture.asset").write_text("fixture\n", encoding="utf-8")
        (src_pkg / "Tests" / "Editor" / "Fixture.asset.meta").write_text(
            "guid: cccccccccccccccccccccccccccccccc\n", encoding="utf-8"
        )

        raw = {p.relative_to(src_pkg).as_posix(): p.read_bytes() for p in sorted(src_pkg.rglob("*")) if p.is_file()}
        kept, full_sha, excluded, excl_sha = sign_release.apply_delivery_profile(raw, profile)
        meta = json.loads(kept["package.json"].decode("utf-8"))
        meta["zgsPilot"] = {
            "sourceCommit": "1" * 40, "sourceTree": "2" * 40, "purpose": "signed-registry-release",
            "deliveryProfile": profile, "deliveryPolicyVersion": 1,
            "fullSourceSha256": full_sha, "excludedFileCount": len(excluded), "excludedFilesSha256": excl_sha,
        }
        kept["package.json"] = (json.dumps(meta, indent=2) + "\n").encode("utf-8")
        plan = {
            "schemaVersion": 3, "commit": "1" * 40, "organizationKey": "123",
            "resolved": {name: "1.0.0"},
            "packages": {name: {
                "sourceTree": "2" * 40, "version": "1.0.0", "dependencies": {},
                "deliveryProfile": profile, "deliveryPolicyVersion": 1,
                "fullSourceSha256": full_sha, "excludedFileCount": len(excluded),
                "excludedFilesSha256": excl_sha, "sourceSha256": sign_release.tree_digest(kept),
            }},
        }
        prepared = self.root / "prepared"
        sign_release.write_prepared(prepared, {name: kept}, plan, excluded_inventories={name: excluded})
        return name, prepared

    def test_delivery_audit_passes_clean_consumer_v1_and_catches_testable_missing(self):
        name, prepared = self._prepare_delivery_fixture(profile="consumer-v1", with_sample=True)
        clean = inspect_delivery(prepared, self.root)
        self.assertEqual([], clean["findings"])

        missing_testable = inspect_delivery(prepared, self.root, testables=[name])
        self.assertEqual(["delivery.testable-missing"], [f["code"] for f in missing_testable["findings"]])

    def test_unknown_testable_is_reported_once_without_flagging_the_pending_package(self):
        name, prepared = self._prepare_delivery_fixture(profile="full-v1")
        typo = name + "-typo"
        report = inspect_delivery(prepared, self.root, testables=[name, typo, typo])
        self.assertEqual([(typo, "warning", "delivery.testable-outside-plan")],
                         [(f["package"], f["severity"], f["code"]) for f in report["findings"]])

    def test_delivery_audit_catches_production_and_asset_refs_to_excluded_tests(self):
        _, prepared = self._prepare_delivery_fixture(
            profile="consumer-v1",
            extra_runtime_refs=["ZeroEngine.Demo.Tests"],
            extra_asset_text="m_Ref: {fileID: 11400000, guid: cccccccccccccccccccccccccccccccc, type: 2}\n",
        )
        codes = {f["code"] for f in inspect_delivery(prepared, self.root)["findings"]}
        self.assertIn("delivery.production-reference", codes)
        self.assertIn("delivery.asset-reference", codes)

    def test_delivery_audit_catches_unauthorized_omission_and_orphan_meta(self):
        name, prepared = self._prepare_delivery_fixture(profile="consumer-v1")
        (prepared / "source" / name / "Runtime" / "Demo.cs").unlink()
        (prepared / "source" / name / "Runtime" / "Orphan.cs.meta").write_text("guid: dddddddddddddddddddddddddddddddd\n", encoding="utf-8")
        codes = {f["code"] for f in inspect_delivery(prepared, self.root)["findings"]}
        self.assertIn("delivery.exclusion-policy", codes)
        self.assertIn("delivery.orphan-meta", codes)
        self.assertIn("delivery.provenance", codes)

    def test_delivery_audit_catches_cross_package_refs_to_excluded_tests(self):
        pkg_b = "com.zerogamestudio.zeroengine.base"
        pkg_a = "com.zerogamestudio.zeroengine.consumer"
        src_b = self.root / pkg_b
        (src_b / "Runtime").mkdir(parents=True)
        (src_b / "Tests" / "Editor").mkdir(parents=True)
        (src_b / "package.json").write_text(json.dumps({"name": pkg_b, "version": "1.0.0"}), encoding="utf-8")
        (src_b / "Runtime" / "Base.cs").write_text("public class Base {}\n", encoding="utf-8")
        (src_b / "Tests.meta").write_text("guid: 11111111111111111111111111111111\nfolderAsset: yes\n", encoding="utf-8")
        (src_b / "Tests" / "Editor" / "Base.Tests.asmdef").write_text(
            json.dumps({"name": "ZeroEngine.Base.Tests", "includePlatforms": ["Editor"]}), encoding="utf-8"
        )
        (src_b / "Tests" / "Editor" / "Base.Tests.asmdef.meta").write_text(
            "guid: 22222222222222222222222222222222\n", encoding="utf-8"
        )
        (src_b / "Tests" / "Editor" / "SharedFixture.asset").write_text("fixture\n", encoding="utf-8")
        (src_b / "Tests" / "Editor" / "SharedFixture.asset.meta").write_text(
            "guid: 33333333333333333333333333333333\n", encoding="utf-8"
        )

        src_a = self.root / pkg_a
        (src_a / "Runtime").mkdir(parents=True)
        (src_a / "Samples~" / "Demo").mkdir(parents=True)
        (src_a / "package.json").write_text(
            json.dumps({"name": pkg_a, "version": "1.0.0", "dependencies": {pkg_b: "1.0.0"}}),
            encoding="utf-8",
        )
        (src_a / "Runtime" / "Consumer.asmdef").write_text(
            json.dumps({"name": "ZeroEngine.Consumer", "references": ["ZeroEngine.Base.Tests"]}),
            encoding="utf-8",
        )
        (src_a / "Samples~" / "Demo" / "Demo.prefab").write_text(
            "m_Ref: {fileID: 11400000, guid: 33333333333333333333333333333333, type: 2}\n",
            encoding="utf-8",
        )

        kept_map = {}
        excl_map = {}
        plan_pkgs = {}
        for name, src_dir in ((pkg_b, src_b), (pkg_a, src_a)):
            raw = {p.relative_to(src_dir).as_posix(): p.read_bytes() for p in sorted(src_dir.rglob("*")) if p.is_file()}
            kept, full_sha, excluded, excl_sha = sign_release.apply_delivery_profile(raw, "consumer-v1")
            meta = json.loads(kept["package.json"].decode("utf-8"))
            meta["zgsPilot"] = {
                "sourceCommit": "1" * 40, "sourceTree": "2" * 40, "purpose": "signed-registry-release",
                "deliveryProfile": "consumer-v1", "deliveryPolicyVersion": 1,
                "fullSourceSha256": full_sha, "excludedFileCount": len(excluded), "excludedFilesSha256": excl_sha,
            }
            kept["package.json"] = (json.dumps(meta, indent=2) + "\n").encode("utf-8")
            kept_map[name] = kept
            excl_map[name] = excluded
            plan_pkgs[name] = {
                "sourceTree": "2" * 40, "version": "1.0.0",
                "dependencies": {pkg_b: "1.0.0"} if name == pkg_a else {},
                "deliveryProfile": "consumer-v1", "deliveryPolicyVersion": 1,
                "fullSourceSha256": full_sha, "excludedFileCount": len(excluded),
                "excludedFilesSha256": excl_sha, "sourceSha256": sign_release.tree_digest(kept),
            }

        plan = {
            "schemaVersion": 3, "commit": "1" * 40, "organizationKey": "123",
            "resolved": {pkg_b: "1.0.0", pkg_a: "1.0.0"},
            "packages": plan_pkgs,
        }
        prepared = self.root / "prepared-cross"
        sign_release.write_prepared(prepared, kept_map, plan, excluded_inventories=excl_map)
        report = inspect_delivery(prepared, self.root, catalog_packages={})
        codes = {(f["package"], f["code"]) for f in report["findings"]}
        self.assertIn((pkg_a, "delivery.production-reference"), codes)
        self.assertIn((pkg_a, "delivery.sample-reference"), codes)

    def test_delivery_audit_checks_reused_resolved_only_testables(self):
        name, prepared = self._prepare_delivery_fixture(profile="consumer-v1")
        reused_pkg = "com.zerogamestudio.zeroengine.reused"
        reused_src = self.root / reused_pkg
        (reused_src / "Runtime").mkdir(parents=True)
        (reused_src / "package.json").write_text(json.dumps({"name": reused_pkg, "version": "1.0.0"}), encoding="utf-8")
        (reused_src / "Runtime" / "Reused.cs").write_text("public class Reused {}\n", encoding="utf-8")

        plan_path = prepared / "release-input.json"
        plan = json.loads(plan_path.read_text(encoding="utf-8"))
        plan["resolved"][reused_pkg] = "1.0.0"
        plan_path.write_text(json.dumps(plan, indent=2) + "\n", encoding="utf-8")

        consumer_catalog = {reused_pkg: {"versions": {"1.0.0": {"deliveryProfile": "consumer-v1", "excludedFileCount": 4}}}}
        bad = inspect_delivery(prepared, self.root, testables=[reused_pkg], catalog_packages=consumer_catalog)
        self.assertEqual([(reused_pkg, "delivery.testable-missing")], [(f["package"], f["code"]) for f in bad["findings"]])

        missing_cat = inspect_delivery(prepared, self.root, testables=[reused_pkg], catalog_packages={})
        self.assertEqual([(reused_pkg, "delivery.testable-missing")], [(f["package"], f["code"]) for f in missing_cat["findings"]])

        full_catalog = {reused_pkg: {"versions": {"1.0.0": {"deliveryProfile": "full-v1", "excludedFileCount": 0}}}}
        good = inspect_delivery(prepared, self.root, testables=[reused_pkg], catalog_packages=full_catalog)
        self.assertEqual([], good["findings"])
        self.assertEqual([reused_pkg], good["testables"])

    def test_delivery_audit_fails_closed_on_unreadable_reused_source_and_scans_reused_callers_bidirectionally(self):
        import subprocess
        pkg_new = "com.zerogamestudio.zeroengine.newbase"
        pkg_reused = "com.zerogamestudio.zeroengine.reusedcaller"
        git_repo = self.root / "git-repo"
        (git_repo / pkg_new / "Runtime").mkdir(parents=True)
        (git_repo / pkg_new / "Tests" / "Editor").mkdir(parents=True)
        (git_repo / pkg_new / "package.json").write_bytes(json.dumps({
            "name": pkg_new, "version": "1.0.0",
            "author": {"name": "ZeroGameStudio"}, "displayName": "ZeroEngine NewBase",
        }).encode("utf-8"))
        (git_repo / pkg_new / "Runtime" / "Base.cs").write_bytes(b"public class Base {}\n")
        (git_repo / pkg_new / "Tests.meta").write_bytes(b"guid: 11111111111111111111111111111111\nfolderAsset: yes\n")
        (git_repo / pkg_new / "Tests" / "Editor" / "NewBase.Tests.asmdef").write_bytes(
            json.dumps({"name": "ZeroEngine.NewBase.Tests", "includePlatforms": ["Editor"]}).encode("utf-8")
        )
        (git_repo / pkg_new / "Tests" / "Editor" / "NewBase.Tests.asmdef.meta").write_bytes(
            b"guid: 22222222222222222222222222222222\n"
        )
        (git_repo / pkg_new / "Tests" / "Editor" / "Shared.asset").write_bytes(b"shared\n")
        (git_repo / pkg_new / "Tests" / "Editor" / "Shared.asset.meta").write_bytes(
            b"guid: 44444444444444444444444444444444\n"
        )

        # Reused package has BOTH retained refs to pkg_new's stripped Tests/ AND its own stripped Tests/
        (git_repo / pkg_reused / "Runtime").mkdir(parents=True)
        (git_repo / pkg_reused / "Samples~" / "Demo").mkdir(parents=True)
        (git_repo / pkg_reused / "Tests" / "Editor").mkdir(parents=True)
        (git_repo / pkg_reused / "package.json").write_bytes(json.dumps({
            "name": pkg_reused, "version": "1.0.0",
            "author": {"name": "ZeroGameStudio"}, "displayName": "ZeroEngine ReusedCaller",
            "dependencies": {pkg_new: "1.0.0"},
        }).encode("utf-8"))
        (git_repo / pkg_reused / "Runtime" / "Reused.asmdef").write_bytes(
            json.dumps({"name": "ZeroEngine.ReusedCaller", "references": ["ZeroEngine.NewBase.Tests"]}).encode("utf-8")
        )
        (git_repo / pkg_reused / "Samples~" / "Demo" / "Hud.prefab").write_bytes(
            b"m_Ref: {fileID: 11400000, guid: 44444444444444444444444444444444, type: 2}\n"
        )
        (git_repo / pkg_reused / "Tests.meta").write_bytes(b"guid: 55555555555555555555555555555555\nfolderAsset: yes\n")
        (git_repo / pkg_reused / "Tests" / "Editor" / "ReusedFixture.asset").write_bytes(b"reused-fixture\n")
        (git_repo / pkg_reused / "Tests" / "Editor" / "ReusedFixture.asset.meta").write_bytes(
            b"guid: 66666666666666666666666666666666\n"
        )
        # Also have pkg_new's retained Samples~ reference pkg_reused's stripped Tests/ GUID (reverse direction!)
        (git_repo / pkg_new / "Samples~" / "NewDemo").mkdir(parents=True)
        (git_repo / pkg_new / "Samples~" / "NewDemo" / "Card.prefab").write_bytes(
            b"m_Ref: {fileID: 11400000, guid: 66666666666666666666666666666666, type: 2}\n"
        )

        for args in (
            ["git", "init", "-q"],
            ["git", "config", "core.autocrlf", "false"],
            ["git", "config", "user.email", "test@example.invalid"],
            ["git", "config", "user.name", "Test"],
            ["git", "add", "."],
            ["git", "commit", "-q", "-m", "init"],
            ["git", "update-ref", "refs/remotes/origin/main", "HEAD"],
        ):
            subprocess.run(args, cwd=git_repo, check=True)
        commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=git_repo, text=True).strip()
        reused_tree = subprocess.check_output(["git", "rev-parse", f"HEAD:{pkg_reused}"], cwd=git_repo, text=True).strip()

        prepared = self.root / "prepared-reused-bidir"
        sign_release.prepare_selected(git_repo, commit, {pkg_new: None}, "123", prepared, {}, delivery_profile="consumer-v1")
        plan_path = prepared / "release-input.json"
        plan = json.loads(plan_path.read_text(encoding="utf-8"))
        plan["resolved"][pkg_reused] = "1.0.0"
        plan_path.write_text(json.dumps(plan, indent=2) + "\n", encoding="utf-8")

        # Case 1: Reused historical sourceCommit is unreachable AND sourceTree does not match -> MUST fail closed!
        bad_cat = {pkg_reused: {"versions": {"1.0.0": {
            "sourceCommit": "0" * 40, "sourceTree": "f" * 40, "deliveryProfile": "consumer-v1",
        }}}}
        rep_unreadable = inspect_delivery(prepared, git_repo, use_git_commit=True, catalog_packages=bad_cat)
        self.assertIn((pkg_reused, "delivery.provenance"), {(f["package"], f["code"]) for f in rep_unreadable["findings"]})

        # Case 2: Reused historical sourceCommit is unreachable (shallow clone), BUT sourceTree matches plan.commit ->
        # safely falls back to plan.commit AND catches BOTH directions (reused->new AND new->reused)!
        fallback_cat = {pkg_reused: {"versions": {"1.0.0": {
            "sourceCommit": "0" * 40, "sourceTree": reused_tree, "deliveryProfile": "consumer-v1",
        }}}}
        rep_bidir = inspect_delivery(prepared, git_repo, use_git_commit=True, catalog_packages=fallback_cat)
        codes = {(f["package"], f["code"]) for f in rep_bidir["findings"]}
        self.assertIn((pkg_reused, "delivery.production-reference"), codes)
        self.assertIn((pkg_reused, "delivery.sample-reference"), codes)
        self.assertIn((pkg_new, "delivery.sample-reference"), codes)

    def test_posix_il2cpp_process_and_icall_guards(self):
        bad = self.package("posix-bad")
        (bad / "Runtime" / "Probe.cs").write_text(
            "class Probe {\n"
            "  void Check(int pid) {\n"
            "#if UNITY_IOS && !UNITY_EDITOR\n"
            "    return;\n"
            "#else\n"
            "    using var p = System.Diagnostics.Process.GetProcessById(pid);\n"
            "    if (p.HasExited) return;\n"
            "#endif\n"
            "    long b = System.GC.GetAllocatedBytesForCurrentThread();\n"
            "    var m = System.Threading.Mutex.OpenExisting(\"x\");\n"
            "    var ps = System.Diagnostics.Process.GetProcesses();\n"
            "  }\n"
            "}\n",
            encoding="utf-8",
        )
        good = self.package("posix-good")
        (good / "Runtime" / "SafeProbe.cs").write_text(
            "class SafeProbe {\n"
            "  void Check(int pid) {\n"
            "#if ENABLE_IL2CPP && !UNITY_EDITOR && !UNITY_STANDALONE_WIN\n"
            "    return;\n"
            "#else\n"
            "    using var p = System.Diagnostics.Process.GetProcessById(pid);\n"
            "    if (p.HasExited) return;\n"
            "#endif\n"
            "#if !ENABLE_IL2CPP || UNITY_EDITOR\n"
            "    long b = System.GC.GetAllocatedBytesForCurrentThread();\n"
            "#endif\n"
            "  }\n"
            "}\n",
            encoding="utf-8",
        )
        findings = inspect(self.root)["findings"]
        by_pkg = {}
        for f in findings:
            by_pkg.setdefault(f["package"], set()).add(f["code"])
        self.assertIn("runtime.posix-il2cpp-process", by_pkg.get("com.zerogamestudio.posix-bad", set()))
        self.assertIn("runtime.il2cpp-unimplemented-icall", by_pkg.get("com.zerogamestudio.posix-bad", set()))
        self.assertNotIn("com.zerogamestudio.posix-good", by_pkg)

    def test_macos_plugin_minos_and_arm64_slice_requirements(self):
        import struct

        def make_macho64(cputype, minos_major, minos_minor):
            cmd = struct.pack("<6I", 0x32, 24, 1, (minos_major << 16) | (minos_minor << 8), (26 << 16), 0)
            hdr = struct.pack("<8I", 0xFEEDFACF, cputype, 0, 8, 1, len(cmd), 0, 0)
            return hdr + cmd

        bad_minos = self.package("mac-bad-minos")
        p1 = bad_minos / "Plugins" / "macOS" / "Bad.bundle" / "Contents" / "MacOS" / "Bad"
        p1.parent.mkdir(parents=True)
        p1.write_bytes(make_macho64(0x0100000C, 26, 0))

        bad_arch = self.package("mac-bad-arch")
        p2 = bad_arch / "Plugins" / "macOS" / "X64Only.bundle" / "Contents" / "MacOS" / "X64Only"
        p2.parent.mkdir(parents=True)
        p2.write_bytes(make_macho64(0x01000007, 12, 0))

        good = self.package("mac-good")
        p3 = good / "Plugins" / "macOS" / "Good.bundle" / "Contents" / "MacOS" / "Good"
        p3.parent.mkdir(parents=True)
        p3.write_bytes(make_macho64(0x0100000C, 12, 0))

        findings = inspect(self.root)["findings"]
        by_pkg = {f["package"]: f["code"] for f in findings}
        self.assertEqual(by_pkg.get("com.zerogamestudio.mac-bad-minos"), "plugin.macos-minos")
        self.assertEqual(by_pkg.get("com.zerogamestudio.mac-bad-arch"), "plugin.macos-missing-arm64")
        self.assertNotIn("com.zerogamestudio.mac-good", by_pkg)


if __name__ == "__main__":
    unittest.main()
