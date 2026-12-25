using System.IO;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace POB.Extraction.Core.Package.Tests.Editor
{
    public class ExtractionCorePackageBoundaryTests
    {
        private static string PackageRoot
        {
            get
            {
                PackageInfo packageInfo = PackageInfo.FindForAssembly(typeof(ExtractionCorePackageBoundaryTests).Assembly);
                Assert.That(packageInfo, Is.Not.Null, "The extraction test assembly must resolve to an installed UPM package.");
                return packageInfo.resolvedPath;
            }
        }

        [Test]
        public void PackageManifest_UsesZeroEnginePackageName()
        {
            string json = File.ReadAllText($"{PackageRoot}/package.json");

            StringAssert.Contains("\"name\": \"com.zerogamestudio.zeroengine.progression\"", json);
            StringAssert.IsMatch("\\\"version\\\"\\s*:\\s*\\\"[0-9]+\\.[0-9]+\\.[0-9]+(?:-[0-9A-Za-z.-]+)?\\\"", json);
            StringAssert.Contains("\"com.unity.modules.jsonserialize\"", json);
        }

        [Test]
        public void RuntimeAsmdef_PreservesCompatibleCoreAssemblyAndAvoidsPobRuntime()
        {
            string json = File.ReadAllText($"{PackageRoot}/Runtime/Extraction/POB.Extraction.Core.asmdef");

            StringAssert.Contains("\"name\": \"POB.Extraction.Core\"", json);
            StringAssert.Contains("\"rootNamespace\": \"POB.Extraction\"", json);
            StringAssert.DoesNotContain("POB.Runtime", json);
            StringAssert.DoesNotContain("QFSW.QC", json);
        }

        [Test]
        public void RuntimeSources_DoNotReferenceAdapterOnlySystems()
        {
            foreach (string path in Directory.GetFiles($"{PackageRoot}/Runtime/Extraction", "*.cs", SearchOption.AllDirectories))
            {
                string source = File.ReadAllText(path);
                StringAssert.DoesNotContain("POBSceneManager", source, path);
                StringAssert.DoesNotContain("LevelType", source, path);
                StringAssert.DoesNotContain("RoomType", source, path);
                StringAssert.DoesNotContain("MonoBehaviour", source, path);
                StringAssert.DoesNotContain("QFSW.QC", source, path);
                StringAssert.DoesNotContain("ConsoleCommands", source, path);
                StringAssert.DoesNotContain("IExtractionRoomGateway", source, path);
                StringAssert.DoesNotContain("ExtractionRoomRoute", source, path);
            }
        }
    }
}
