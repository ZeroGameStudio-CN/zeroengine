using System.IO;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace ZeroEngine.TCE.Tests.Editor
{
    [TestFixture]
    public sealed class TceReleaseGateTests
    {
        private static string TcePackagePath => PackageInfo.FindForAssembly(typeof(TceReleaseGateTests).Assembly).resolvedPath;
        private static string BridgePackagePath => ResolveOptionalPackagePath("com.zerogamestudio.zeroengine.tce.modsystem");
        private static string ContractsAsmdefPath => Path.Combine(
            ResolveOptionalPackagePath("com.zerogamestudio.zeroengine"),
            "Runtime", "ModSystem", "Contracts", "ZeroEngine.ModSystem.Contracts.asmdef");
        private static string ReleaseGatePath => Path.Combine(TcePackagePath, "Documentation~", "release-gates.md");

        private static string ResolveOptionalPackagePath(string packageName)
        {
            foreach (PackageInfo info in PackageInfo.GetAllRegisteredPackages())
            {
                if (info.name == packageName && !string.IsNullOrWhiteSpace(info.resolvedPath))
                    return info.resolvedPath;
            }

            return Path.Combine("Packages", packageName);
        }

        [Test]
        public void ReleaseGateRunbook_ListsRequiredBuildsTestsAndStaticChecks()
        {
            Assert.IsTrue(File.Exists(ReleaseGatePath), ReleaseGatePath);

            string document = File.ReadAllText(ReleaseGatePath);

            StringAssert.Contains(@"dotnet build .\ZeroEngine.TCE.Tests.Editor.csproj --no-restore --nologo", document);
            StringAssert.Contains(@"dotnet build .\ZeroEngine.TCE.ModSystem.Tests.Editor.csproj --no-restore --nologo", document);
            StringAssert.Contains(@"dotnet build .\ZeroEngine.Tests.Editor.csproj --no-restore --nologo", document);
            StringAssert.Contains("ZeroEngine.TCE.Tests.Editor", document);
            StringAssert.Contains("ZeroEngine.TCE.ModSystem.Tests.Editor", document);
            StringAssert.Contains("ZeroEngine.Tests.Editor", document);
            StringAssert.Contains("component-catalog.md", document);
            StringAssert.Contains("graph.schema.json", document);
            StringAssert.Contains("cm status --short", document);
            StringAssert.Contains("package hash", document);
        }

        [Test]
        public void RulesPackageManifest_PinsLiveVersionWithoutLocalFileDependencies()
        {
            PackageInfo rulesInfo = PackageInfo.FindForAssembly(typeof(TceReleaseGateTests).Assembly);
            Assert.IsNotNull(rulesInfo);
            string rulesPackage = File.ReadAllText(Path.Combine(TcePackagePath, "package.json"));
            StringAssert.Contains(@"""name"": ""com.zerogamestudio.zeroengine.rules""", rulesPackage);
            StringAssert.Contains($@"""version"": ""{rulesInfo.version}""", rulesPackage);
            StringAssert.DoesNotContain(@"""file:", rulesPackage);
        }

        [Test]
        public void PackageManifests_PinReleaseVersionsAndBridgeDependencies()
        {
            if (!Directory.Exists(BridgePackagePath))
                Assert.Ignore("Optional TCE ModSystem bridge package is not installed.");

            RulesPackageManifest_PinsLiveVersionWithoutLocalFileDependencies();

            string bridgePackage = File.ReadAllText(Path.Combine(BridgePackagePath, "package.json"));
            StringAssert.Contains(@"""name"": ""com.zerogamestudio.zeroengine.tce.modsystem""", bridgePackage);
            StringAssert.Contains(@"""com.zerogamestudio.zeroengine.rules""", bridgePackage);
            StringAssert.Contains(@"""com.unity.nuget.newtonsoft-json""", bridgePackage);
            StringAssert.DoesNotContain(@"""file:", bridgePackage);
        }

        [Test]
        public void AsmdefReleaseBoundary_KeepsCoreBridgeAndContractsSeparated()
        {
            if (!Directory.Exists(BridgePackagePath))
                Assert.Ignore("Optional TCE ModSystem bridge package is not installed.");

            string runtimeAsmdef = File.ReadAllText($"{TcePackagePath}/Runtime/Tce/ZeroEngine.TCE.asmdef");
            string editorAsmdef = File.ReadAllText($"{TcePackagePath}/Editor/Tce/ZeroEngine.TCE.Editor.asmdef");
            string bridgeAsmdef = File.ReadAllText($"{BridgePackagePath}/Runtime/ZeroEngine.TCE.ModSystem.asmdef");
            string contractsAsmdef = File.ReadAllText(ContractsAsmdefPath);

            StringAssert.Contains(@"""references"": []", runtimeAsmdef);
            StringAssert.Contains(@"""ZeroEngine.TCE""", editorAsmdef);
            StringAssert.Contains(@"""ZeroEngine.TCE""", bridgeAsmdef);
            StringAssert.Contains(@"""ZeroEngine.ModSystem.Contracts""", bridgeAsmdef);
            StringAssert.DoesNotContain(@"""ZeroEngine.ModSystem""", bridgeAsmdef);
            StringAssert.Contains(@"""references"": []", contractsAsmdef);

            AssertNoProjectGameplayReferences(runtimeAsmdef, "TCE runtime asmdef");
            AssertNoProjectGameplayReferences(editorAsmdef, "TCE editor asmdef");
            AssertNoProjectGameplayReferences(bridgeAsmdef, "TCE ModSystem bridge asmdef");
            AssertNoProjectGameplayReferences(contractsAsmdef, "ModSystem contracts asmdef");
        }

        private static void AssertNoProjectGameplayReferences(string text, string context)
        {
            StringAssert.DoesNotContain("ZeroEngine.Combat", text, context);
            StringAssert.DoesNotContain("ZeroEngine.Gameplay", text, context);
            StringAssert.DoesNotContain("POB", text, context);
            StringAssert.DoesNotContain("P5", text, context);
            StringAssert.DoesNotContain("AbilityDataSO", text, context);
        }
    }
}
