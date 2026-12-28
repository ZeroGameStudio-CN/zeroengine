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
            string asmdefPath = Path.Combine(info.resolvedPath, "Runtime", "ZeroEngine.Core.asmdef");
            Assert.That(File.Exists(asmdefPath), Is.True, $"Missing {asmdefPath}");
            string json = File.ReadAllText(asmdefPath);

            StringAssert.DoesNotContain("Sirenix", json, "ZeroEngine.Core must remain 100% Odin-free.");
            StringAssert.DoesNotContain("ODIN_INSPECTOR", json, "ZeroEngine.Core must not declare ODIN_INSPECTOR versionDefine.");
            StringAssert.DoesNotContain("com.sirenix.odin", json, "ZeroEngine.Core must not reference Odin Inspector package.");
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
