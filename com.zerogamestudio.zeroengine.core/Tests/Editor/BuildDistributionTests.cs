using System.Threading;
using NUnit.Framework;
using ZeroEngine.Build;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class BuildDistributionTests
    {
        [TearDown]
        public void TearDown()
        {
            BuildDistribution.ConfigureResourcePath(BuildDistribution.DefaultResourcePath);
            BuildDistribution.ResetCache();
        }

        [Test]
        public void ParseFromJson_FailsClosedOnNullEmptyMalformedOrUnknownValues()
        {
            Assert.That(BuildDistribution.ParseFromJson(null).Channel, Is.EqualTo(BuildDistributionChannels.Local));
            Assert.That(BuildDistribution.ParseFromJson("").IsLocal, Is.True);
            Assert.That(BuildDistribution.ParseFromJson("{not-json").Channel, Is.EqualTo(BuildDistributionChannels.Local));
            Assert.That(BuildDistribution.ParseFromJson("{}").EnabledFlags.Count, Is.EqualTo(0));
        }

        [Test]
        public void ParseFromJson_NormalizesChannelAliasesAndFlagsCaseInsensitively()
        {
            BuildDistributionSnapshot steam = BuildDistribution.ParseFromJson(
                "{\"distributionChannel\":\" Steam \",\"flags\":[\"DemoBuild\",\"mobile_qa\",\" \",\"\"]}");
            Assert.That(steam.Channel, Is.EqualTo(BuildDistributionChannels.Steam));
            Assert.That(steam.IsSteam, Is.True);
            Assert.That(steam.IsLocal, Is.False);
            Assert.That(steam.IsChannel("STEAM"), Is.True);
            Assert.That(steam.HasFlag("demobuild"), Is.True);
            Assert.That(steam.HasFlag("MOBILE_QA"), Is.True);
            Assert.That(steam.HasFlag("unknown"), Is.False);

            BuildDistributionSnapshot demo = BuildDistribution.ParseFromJson("{\"distributionChannel\":\"OfflineDemo\"}");
            Assert.That(demo.Channel, Is.EqualTo(BuildDistributionChannels.OfflineDemo));
            Assert.That(demo.IsOfflineDemo, Is.True);
            Assert.That(demo.IsChannel("offlineDemo"), Is.True);

            BuildDistributionSnapshot custom = BuildDistribution.ParseFromJson("{\"distributionChannel\":\"TapTap\"}");
            Assert.That(custom.Channel, Is.EqualTo("taptap"));
            Assert.That(custom.IsChannel("TAPTAP"), Is.True);
        }

        [Test]
        public void BeginTestOverride_OverridesCurrentAndRestoresPreviousScope()
        {
            BuildDistribution.ResetCache();
            Assert.That(BuildDistribution.Channel, Is.EqualTo(BuildDistributionChannels.Local));

            using (BuildDistribution.BeginTestOverride(new BuildDistributionSnapshot("steam", new[] { "demoBuild" })))
            {
                Assert.That(BuildDistribution.IsSteamDistribution, Is.True);
                Assert.That(BuildDistribution.HasFlag("demoBuild"), Is.True);

                using (BuildDistribution.BeginTestOverride(new BuildDistributionSnapshot("offline_demo")))
                {
                    Assert.That(BuildDistribution.IsOfflineDemo, Is.True);
                    Assert.That(BuildDistribution.HasFlag("demoBuild"), Is.False);
                }

                Assert.That(BuildDistribution.IsSteamDistribution, Is.True);
                Assert.That(BuildDistribution.HasFlag("demoBuild"), Is.True);
            }

            Assert.That(BuildDistribution.Channel, Is.EqualTo(BuildDistributionChannels.Local));
        }

        [Test]
        public void CurrentAndConfigureResourcePath_AreThreadSafeUnderConcurrentReads()
        {
            BuildDistribution.ConfigureResourcePath("NonExistentZeroEngineBuildInfo_TestOnly");
            BuildDistribution.ResetCache();
            // Prime cache on main thread because UnityEngine.Resources.Load is main-thread only,
            // then verify concurrent background reads hit the synchronized cache without races.
            BuildDistributionSnapshot primed = BuildDistribution.Current;
            Assert.That(primed.IsLocal, Is.True);

            System.Exception threadError = null;
            var threads = new Thread[4];
            for (int i = 0; i < threads.Length; i++)
            {
                threads[i] = new Thread(() =>
                {
                    try
                    {
                        for (int n = 0; n < 200; n++)
                        {
                            BuildDistributionSnapshot snap = BuildDistribution.Current;
                            if (!snap.IsLocal)
                                throw new System.InvalidOperationException("Expected local fallback snapshot.");
                        }
                    }
                    catch (System.Exception ex)
                    {
                        Interlocked.CompareExchange(ref threadError, ex, null);
                    }
                });
                threads[i].Start();
            }

            foreach (Thread t in threads)
                t.Join();

            Assert.That(threadError, Is.Null);
        }
    }
}
