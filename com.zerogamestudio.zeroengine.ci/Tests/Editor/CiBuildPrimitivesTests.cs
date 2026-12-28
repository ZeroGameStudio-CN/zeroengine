using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace ZeroEngine.CI.Tests
{
    [TestFixture]
    public sealed class CiBuildPrimitivesTests
    {
        [TearDown]
        public void TearDown()
        {
            CiFilteredAssemblyBuildRegistry.ClearAllForTesting();
        }

        [Test]
        public void CiBuildInfoAssetScope_CreatesAndCleansUpNewFileAndRestoresExistingFile()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "ZeroEngineCiBuildScopeTests_" + Guid.NewGuid().ToString("N"));
            try
            {
                string nestedJson = Path.Combine(tempRoot, "Resources", "ZeroEngineBuildInfo.json");
                string serialized = CiBuildInfoAssetScope.SerializeMetadataJson(
                    "Steam",
                    new[] { "mobileQa", "demoBuild", "DEMOBUILD", " " },
                    new Dictionary<string, object> { ["profile"] = "Release", ["distributionChannel"] = "ignored_override" });

                JObject parsed = JObject.Parse(serialized);
                Assert.That(parsed.Value<string>("distributionChannel"), Is.EqualTo("steam"));
                CollectionAssert.AreEqual(new[] { "demoBuild", "mobileQa" }, parsed["flags"].ToObject<string[]>());
                Assert.That(parsed.Value<string>("profile"), Is.EqualTo("Release"));

                using (var scope = CiBuildInfoAssetScope.CreateAtFilePath(nestedJson, serialized))
                {
                    Assert.That(File.Exists(scope.FilePath), Is.True);
                    Assert.That(File.ReadAllText(scope.FilePath), Is.EqualTo(serialized));
                }

                Assert.That(File.Exists(nestedJson), Is.False);
                Assert.That(Directory.Exists(Path.GetDirectoryName(nestedJson)), Is.False);

                // Restore existing file bytes intact on Dispose
                Directory.CreateDirectory(tempRoot);
                string existingPath = Path.Combine(tempRoot, "ExistingBuildInfo.json");
                const string original = "{\"distributionChannel\":\"local\"}\n";
                File.WriteAllText(existingPath, original);

                using (CiBuildInfoAssetScope.CreateAtFilePath(existingPath, serialized))
                {
                    Assert.That(File.ReadAllText(existingPath), Is.EqualTo(serialized));
                }

                Assert.That(File.Exists(existingPath), Is.True);
                Assert.That(File.ReadAllText(existingPath), Is.EqualTo(original));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
        }

        [Test]
        public void CiFilteredAssemblyBuildRegistry_ExcludesConfiguredLeafInReleaseAndRespectsDevAndScopes()
        {
            var rule = new CiAssemblyFilterRule("Game.PerformanceAudit", includeInDevelopment: true, scopeKey: "offline_perf_audit");
            CiFilteredAssemblyBuildRegistry.RegisterRule(rule);

            string[] assemblies =
            {
                "Temp/StagingArea/Data/Managed/Game.Runtime.dll",
                "Temp/StagingArea/Data/Managed/Game.PerformanceAudit.dll",
                "Temp/StagingArea/Data/Managed/ZeroEngine.Core.dll",
            };

            // Default Release: physically stripped
            string[] releaseFiltered = CiFilteredAssemblyBuildRegistry.FilterRegisteredAssemblies(
                BuildOptions.None,
                assemblies,
                out string[] excludedRelease);
            Assert.That(releaseFiltered.Length, Is.EqualTo(2));
            CollectionAssert.AreEqual(new[] { "Game.PerformanceAudit.dll" }, excludedRelease);

            // Development build: retained by IncludeInDevelopment
            string[] devFiltered = CiFilteredAssemblyBuildRegistry.FilterRegisteredAssemblies(
                BuildOptions.Development,
                assemblies,
                out string[] excludedDev);
            Assert.That(devFiltered.Length, Is.EqualTo(3));
            Assert.That(excludedDev.Length, Is.EqualTo(0));

            // Explicit opt-in scope in Release: retained while scope active, then restored to stripped
            using (CiFilteredAssemblyBuildRegistry.BeginIncludeScope("offline_perf_audit", include: true))
            {
                string[] scopedFiltered = CiFilteredAssemblyBuildRegistry.FilterRegisteredAssemblies(
                    BuildOptions.None,
                    assemblies,
                    out string[] excludedScoped);
                Assert.That(scopedFiltered.Length, Is.EqualTo(3));
                Assert.That(excludedScoped.Length, Is.EqualTo(0));
            }

            string[] restoredFiltered = CiFilteredAssemblyBuildRegistry.FilterRegisteredAssemblies(
                BuildOptions.None,
                assemblies,
                out string[] excludedRestored);
            Assert.That(restoredFiltered.Length, Is.EqualTo(2));
            CollectionAssert.AreEqual(new[] { "Game.PerformanceAudit.dll" }, excludedRestored);
        }

        [Test]
        public void CiChannelDefineRatchet_StripsConvergedDefinesAndScansForbiddenDirectives()
        {
            string[] converged = { "GAME_STEAM_DISTRIBUTION", "DEMO_BUILD" };
            string[] kept = CiChannelDefineRatchet.StripConvergedDefines(
                new[] { "GAME_STEAM_DISTRIBUTION", "CUSTOM_SAFE_DEFINE", "DEMO_BUILD", "CUSTOM_SAFE_DEFINE", " " },
                converged,
                out string[] stripped);

            CollectionAssert.AreEqual(new[] { "CUSTOM_SAFE_DEFINE" }, kept);
            CollectionAssert.AreEqual(new[] { "GAME_STEAM_DISTRIBUTION", "DEMO_BUILD" }, stripped);

            string tempRoot = Path.Combine(Path.GetTempPath(), "ZeroEngineCiRatchetTests_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, "Contracts"));
                Directory.CreateDirectory(Path.Combine(tempRoot, "Gameplay"));

                File.WriteAllText(
                    Path.Combine(tempRoot, "Contracts", "BuildDistributionAdapter.cs"),
                    "#if GAME_STEAM_DISTRIBUTION\n// allowed legacy fallback\n#endif\n");
                File.WriteAllText(
                    Path.Combine(tempRoot, "Gameplay", "BadFeature.cs"),
                    "// #if DEMO_BUILD ignored comment\n#if UNITY_STANDALONE && GAME_STEAM_DISTRIBUTION // comment\n#elif DEMO_BUILD\n#endif\n");

                IReadOnlyList<CiChannelDefineViolation> violations =
                    CiChannelDefineRatchet.ScanSourceForForbiddenDefines(
                        tempRoot,
                        converged,
                        allowedRelativePaths: new[] { "Contracts/BuildDistributionAdapter.cs" });

                Assert.That(violations.Count, Is.EqualTo(2));
                Assert.That(violations[0].RelativePath, Is.EqualTo("Gameplay/BadFeature.cs"));
                Assert.That(violations[0].LineNumber, Is.EqualTo(2));
                Assert.That(violations[0].DefineName, Is.EqualTo("GAME_STEAM_DISTRIBUTION"));
                Assert.That(violations[1].LineNumber, Is.EqualTo(3));
                Assert.That(violations[1].DefineName, Is.EqualTo("DEMO_BUILD"));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
