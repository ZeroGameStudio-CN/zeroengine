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

        [Test]
        public void CiBuildInfoAssetScope_SerializesAndValidatesEditionMetadata()
        {
            string json = CiBuildInfoAssetScope.SerializeEditionMetadataJson(new CiBuildEditionOptions
            {
                DistributionChannel = "Steam",
                Flags = new[] { "demo_cta", "DEMO_CTA" },
                EditionId = "PublicDemo",
                BuildSurface = "public_demo",
                ProfileId = "experience.steam_demo",
                ExperienceProfileAddress = "Config/GameExperienceProfile",
                StorageNamespace = "steam-demo-v1",
                AllowedContentPacks = new[] { "chapter.01", "base.game", "BASE.GAME" },
                StorefrontTarget = "steam.wishlist",
                ExtraFields = new Dictionary<string, object>
                {
                    ["editionId"] = "ignored_override",
                    ["buildTag"] = "rc1"
                }
            });

            JObject parsed = JObject.Parse(json);
            Assert.That(parsed.Value<string>("distributionChannel"), Is.EqualTo("steam"));
            Assert.That(parsed.Value<string>("editionId"), Is.EqualTo("public_demo"));
            Assert.That(parsed.Value<string>("buildSurface"), Is.EqualTo("PublicDemo"));
            Assert.That(parsed.Value<string>("profileId"), Is.EqualTo("experience.steam_demo"));
            Assert.That(parsed.Value<string>("experienceProfileAddress"), Is.EqualTo("Config/GameExperienceProfile"));
            Assert.That(parsed.Value<string>("storageNamespace"), Is.EqualTo("steam-demo-v1"));
            Assert.That(parsed.Value<bool>("restrictContentPacks"), Is.True);
            CollectionAssert.AreEqual(new[] { "base.game", "chapter.01" }, parsed["allowedContentPacks"].ToObject<string[]>());
            Assert.That(parsed.Value<string>("storefrontTarget"), Is.EqualTo("steam.wishlist"));
            Assert.That(parsed.Value<string>("buildTag"), Is.EqualTo("rc1"));

            Assert.Throws<ArgumentException>(() => CiBuildInfoAssetScope.SerializeEditionMetadataJson(new CiBuildEditionOptions
            {
                StorageNamespace = "../escape"
            }));
            Assert.Throws<ArgumentException>(() => CiBuildInfoAssetScope.SerializeEditionMetadataJson(new CiBuildEditionOptions
            {
                ExperienceProfileAddress = "Config/../Secret"
            }));
            Assert.Throws<ArgumentException>(() => CiBuildInfoAssetScope.SerializeEditionMetadataJson(new CiBuildEditionOptions
            {
                BuildSurface = "NotASurface"
            }));
        }

        [Test]
        public void CiEditionContentGuard_EnforcesTierAndPackAllowlistFailClosed()
        {
            var entries = new[]
            {
                new CiEditionContentEntry("world.bianjing", "Production", "base.game"),
                new CiEditionContentEntry("world.chapter2", "Production", "chapter.02"),
                new CiEditionContentEntry("lab.prototype", "Prototype", "base.game"),
                new CiEditionContentEntry("test.fixture", "Test", "base.game"),
            };

            CiEditionContentAuditReport demoReport = CiEditionContentGuard.Evaluate(
                "PublicDemo",
                entries,
                allowedContentPacks: new[] { "base.game" });

            Assert.That(demoReport.Passed, Is.False);
            Assert.That(demoReport.Violations.Count, Is.EqualTo(3));

            CiEditionContentAuditReport devReport = CiEditionContentGuard.Evaluate(
                "Development",
                new[]
                {
                    new CiEditionContentEntry("world.bianjing", "Production", "base.game"),
                    new CiEditionContentEntry("lab.prototype", "Prototype", "base.game"),
                });
            Assert.That(devReport.Passed, Is.True);

            CiEditionContentAuditReport emptyRestrictReport = CiEditionContentGuard.Evaluate(
                "Release",
                new[] { new CiEditionContentEntry("world.bianjing", "Production", "base.game") },
                allowedContentPacks: Array.Empty<string>(),
                restrictContentPacks: true);
            Assert.That(emptyRestrictReport.Passed, Is.False);
        }
    }
}
