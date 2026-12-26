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
    }
}
