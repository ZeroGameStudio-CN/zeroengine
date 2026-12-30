using System.IO;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class ZeroEngineCoreBoundaryTests
    {
        [Test]
        public void ZeroEngineCoreAsmdef_HasZeroOdinOrSirenixDependencies()
        {
            var info = PackageInfo.FindForPackageName("com.zerogamestudio.zeroengine.core");
            Assert.That(info, Is.Not.Null, "Expected com.zerogamestudio.zeroengine.core package.");
            string runtimeDir = Path.Combine(info.resolvedPath, "Runtime");
            Assert.That(Directory.Exists(runtimeDir), Is.True, $"Missing {runtimeDir}");

            string[] asmdefFiles = Directory.GetFiles(runtimeDir, "*.asmdef", SearchOption.AllDirectories);
            Assert.That(asmdefFiles.Length, Is.GreaterThanOrEqualTo(2),
                "Expected ZeroEngine.Core.asmdef and sub-assembly .asmdef files under Runtime/.");

            foreach (string asmdefPath in asmdefFiles)
            {
                string json = File.ReadAllText(asmdefPath);
                StringAssert.DoesNotContain("Sirenix", json, $"Odin/Sirenix reference leaked in {asmdefPath}");
                StringAssert.DoesNotContain("ODIN_INSPECTOR", json, $"ODIN_INSPECTOR define leaked in {asmdefPath}");
                StringAssert.DoesNotContain("com.sirenix.odin", json, $"Odin package reference leaked in {asmdefPath}");
                StringAssert.DoesNotContain("DOTween", json, $"DOTween reference leaked in {asmdefPath}");
                StringAssert.DoesNotContain("DG.Tweening", json, $"DG.Tweening reference leaked in {asmdefPath}");
                StringAssert.DoesNotContain("ZERO_DOTWEEN_SUPPORT", json, $"ZERO_DOTWEEN_SUPPORT define leaked in {asmdefPath}");
            }
        }

        [Test]
        public void ZeroEngineCoreRuntimeSources_HaveZeroOdinOrDotweenDirectivesOrAttributes()
        {
            var info = PackageInfo.FindForPackageName("com.zerogamestudio.zeroengine.core");
            Assert.That(info, Is.Not.Null, "Expected com.zerogamestudio.zeroengine.core package.");
            string runtimeDir = Path.Combine(info.resolvedPath, "Runtime");
            Assert.That(Directory.Exists(runtimeDir), Is.True, $"Missing {runtimeDir}");

            foreach (string file in Directory.GetFiles(runtimeDir, "*.cs", SearchOption.AllDirectories))
            {
                string src = File.ReadAllText(file);
                StringAssert.DoesNotContain("ODIN_INSPECTOR", src, $"Odin directive leaked in {file}");
                StringAssert.DoesNotContain("Sirenix", src, $"Sirenix reference leaked in {file}");
                StringAssert.DoesNotContain("ShowInInspector", src, $"Odin ShowInInspector attribute leaked in {file}");
                StringAssert.DoesNotContain("FoldoutGroup", src, $"Odin FoldoutGroup attribute leaked in {file}");
                StringAssert.DoesNotContain("DG.Tweening", src, $"DOTween reference leaked in {file}");
                StringAssert.DoesNotContain("ZERO_DOTWEEN_SUPPORT", src, $"DOTween directive leaked in {file}");
            }
        }
    }
}
