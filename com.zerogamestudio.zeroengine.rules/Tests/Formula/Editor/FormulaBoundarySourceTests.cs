using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace ZeroEngine.Formula.Tests.Editor
{
    [TestFixture]
    [Category("ZeroEngine.Formula.SourceCheck")]
    public sealed class FormulaBoundarySourceTests
    {
        private static string RulesPackageRoot =>
            PackageInfo.FindForAssembly(typeof(FormulaBoundarySourceTests).Assembly).resolvedPath;

        [Test]
        public void RuntimeSources_DoNotReferencePobOdinOrUnityEditor()
        {
            var files = Directory.GetFiles(
                Path.Combine(RulesPackageRoot, "Runtime", "Formula"),
                "*.cs",
                SearchOption.AllDirectories);

            Assert.Greater(files.Length, 0);
            var source = string.Join("\n", files.Select(File.ReadAllText));
            StringAssert.DoesNotContain("namespace POB", source);
            StringAssert.DoesNotContain("using POB", source);
            StringAssert.DoesNotContain("POB.", source);
            StringAssert.DoesNotContain("Sirenix", source);
            StringAssert.DoesNotContain("UnityEditor", source);
        }

        [Test]
        public void RuntimeAsmdef_HasNoProjectSpecificReferences()
        {
            var json = File.ReadAllText(Path.Combine(RulesPackageRoot, "Runtime", "Formula", "ZeroEngine.Formula.asmdef"));

            StringAssert.DoesNotContain("POB", json);
            StringAssert.DoesNotContain("Sirenix", json);
            StringAssert.DoesNotContain("UnityEditor", json);
        }
    }
}
