using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor.PackageManager;

namespace ZeroEngine.Tests.CrossLink
{
    [TestFixture]
    public sealed class CrossLinkPackageBoundaryTests
    {
        [Test]
        public void RuntimeSource_HasNoStorefrontEditorOrProjectCoupling()
        {
            var pkg = PackageInfo.FindForAssembly(typeof(CrossLinkPackageBoundaryTests).Assembly);
            Assert.That(pkg, Is.Not.Null);
            var files = Directory.GetFiles(Path.Combine(pkg.assetPath, "Runtime", "CrossLink"), "*.cs", SearchOption.AllDirectories);
            Assert.That(files, Is.Not.Empty);
            var src = string.Join("\n", files.Select(File.ReadAllText));
            Assert.That(src, Does.Not.Contain("Steamworks"));
            Assert.That(src, Does.Not.Contain("ISteamApps"));
            Assert.That(src, Does.Not.Contain("UnityEditor"));
            Assert.That(src, Does.Not.Contain("ZGS."));
            Assert.That(src, Does.Not.Contain("POB"));
        }
    }
}
