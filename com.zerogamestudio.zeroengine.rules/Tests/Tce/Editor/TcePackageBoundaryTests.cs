using System.IO;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace ZeroEngine.TCE.Tests.Editor
{
    [TestFixture]
    public sealed class TcePackageBoundaryTests
    {
        private static string PackagePath => PackageInfo.FindForAssembly(typeof(TcePackageBoundaryTests).Assembly).resolvedPath;

        [Test]
        public void RuntimeAsmdef_HasNoProjectOrHeavyThirdPartyReferences()
        {
            string asmdef = File.ReadAllText($"{PackagePath}/Runtime/Tce/ZeroEngine.TCE.asmdef");

            StringAssert.DoesNotContain("POB", asmdef);
            StringAssert.DoesNotContain("Sirenix", asmdef);
            StringAssert.DoesNotContain("DOTween", asmdef);
            StringAssert.DoesNotContain("Unity.InputSystem", asmdef);
            StringAssert.DoesNotContain("MoreMountains", asmdef);
            StringAssert.DoesNotContain("PixelCrushers", asmdef);
        }

        [Test]
        public void RuntimeSource_HasNoPobNamespacesOrBusinessTypes()
        {
            foreach (string file in Directory.GetFiles($"{PackagePath}/Runtime/Tce", "*.cs", SearchOption.AllDirectories))
            {
                string source = File.ReadAllText(file);

                StringAssert.DoesNotContain("using POB", source, file);
                StringAssert.DoesNotContain("namespace POB", source, file);
                StringAssert.DoesNotContain("POB.", source, file);
                StringAssert.DoesNotContain("AbilityDataSO", source, file);
                StringAssert.DoesNotContain("CoreSystem", source, file);
            }
        }

        [Test]
        public void BaseRuntimeAsmdef_RemainsZeroDependency_AndOptionalBridgesAreVersionGated()
        {
            string baseAsmdef = File.ReadAllText($"{PackagePath}/Runtime/Tce/ZeroEngine.TCE.asmdef");
            StringAssert.Contains(@"""references"": []", baseAsmdef);

            string packageJson = File.ReadAllText($"{PackagePath}/package.json");
            StringAssert.DoesNotContain("com.zerogamestudio.zeroengine.data", packageJson);
            StringAssert.DoesNotContain("com.zerogamestudio.zeroengine.core", packageJson);
            StringAssert.DoesNotContain("com.zerogamestudio.zeroengine.multiplayer", packageJson);

            AssertVersionGate(
                $"{PackagePath}/Runtime/Tce/Bridges/Data/ZeroEngine.TCE.Data.asmdef",
                "com.zerogamestudio.zeroengine.data",
                "2.8.0",
                "ZE_TCE_HAS_DATA");
            AssertVersionGate(
                $"{PackagePath}/Runtime/Tce/Bridges/Timing/ZeroEngine.TCE.Timing.asmdef",
                "com.zerogamestudio.zeroengine.core",
                "2.9.0",
                "ZE_TCE_HAS_CORE");
            AssertVersionGate(
                $"{PackagePath}/Tests/Tce/Editor/Bridges/Data/ZeroEngine.TCE.Tests.Data.Editor.asmdef",
                "com.zerogamestudio.zeroengine.data",
                "2.8.0",
                "ZE_TCE_HAS_DATA");
            AssertVersionGate(
                $"{PackagePath}/Tests/Tce/Editor/Bridges/Timing/ZeroEngine.TCE.Tests.Timing.Editor.asmdef",
                "com.zerogamestudio.zeroengine.core",
                "2.9.0",
                "ZE_TCE_HAS_CORE");
        }

        private static void AssertVersionGate(string asmdefPath, string packageName, string expression, string define)
        {
            Assert.IsTrue(File.Exists(asmdefPath), asmdefPath);
            string text = File.ReadAllText(asmdefPath);
            StringAssert.Contains($@"""{define}""", text, asmdefPath);
            StringAssert.Contains($@"""name"": ""{packageName}""", text, asmdefPath);
            StringAssert.Contains($@"""expression"": ""{expression}""", text, asmdefPath);
        }
    }
}
