using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.PackageManager;
using UnityEngine;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class PersistenceCorePackageBoundaryTests
    {
        private static string PackageRoot
        {
            get
            {
                PackageInfo packageInfo = PackageInfo.FindForAssembly(
                    typeof(PersistenceCorePackageBoundaryTests).Assembly);
                Assert.That(packageInfo, Is.Not.Null);
                Assert.That(
                    packageInfo.name,
                    Is.EqualTo("com.zerogamestudio.zeroengine.persistence"));
                return packageInfo.assetPath;
            }
        }

        [Test]
        public void CoreSource_HasNoUnityEs3SdkOrConsumerDependency()
        {
            string coreRoot = Path.Combine(PackageRoot, "Runtime", "Core");
            string[] runtimeFiles = Directory.GetFiles(
                coreRoot,
                "*.cs",
                SearchOption.AllDirectories);
            Assert.That(runtimeFiles, Is.Not.Empty);

            string source = string.Join("\n", runtimeFiles.Select(File.ReadAllText));
            Assert.That(source, Does.Not.Contain("UnityEngine"));
            Assert.That(source, Does.Not.Contain("ES3"));
            Assert.That(source, Does.Not.Contain("FishNet"));
            Assert.That(source, Does.Not.Contain("Steamworks"));
            Assert.That(source, Does.Not.Contain("Unity.Netcode"));
            Assert.That(source, Does.Not.Contain("Unity.Services"));
            Assert.That(source, Does.Not.Contain("POB"));
            Assert.That(source, Does.Not.Contain("GalleryKeeper"));

            var coreManifest = JsonUtility.FromJson<AsmdefManifest>(
                File.ReadAllText(Path.Combine(coreRoot, "ZeroEngine.Persistence.Core.asmdef")));
            Assert.That(coreManifest.references, Is.Empty);
            Assert.That(coreManifest.noEngineReferences, Is.True);
        }

        [Test]
        public void MainPersistenceAssembly_DecouplesOptionalEs3Adapter()
        {
            var mainManifest = JsonUtility.FromJson<AsmdefManifest>(
                File.ReadAllText(Path.Combine(PackageRoot, "Runtime", "ZeroEngine.Persistence.asmdef")));
            Assert.That(mainManifest.references, Does.Contain("ZeroEngine.Persistence.Core"));
            Assert.That(mainManifest.references, Does.Not.Contain("ES3"));
            Assert.That(mainManifest.references, Does.Not.Contain("EasySave3"));

            var es3Manifest = JsonUtility.FromJson<AsmdefManifest>(
                File.ReadAllText(Path.Combine(PackageRoot, "Runtime", "ES3", "ZeroEngine.Persistence.ES3.asmdef")));
            Assert.That(es3Manifest.defineConstraints, Is.EqualTo(new[] { "ES3" }));
            Assert.That(es3Manifest.references, Does.Contain("ZeroEngine.Persistence"));
        }

        [Serializable]
        private sealed class AsmdefManifest
        {
            public string[] references;
            public string[] defineConstraints;
            public bool noEngineReferences;
        }
    }
}
