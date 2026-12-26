using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ZGS.Analytics.Tests.Editor
{
    // Core contract: isolated startup never opens the user's persistent queues.
    public class AnalyticsAutomationIsolationTests
    {
        private static void InvokeStartup(string method)
        {
            typeof(AnalyticsBootstrap).GetMethod(method,
                BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
        }

        private ZGSAnalyticsConfig config;

        [SetUp]
        public void SetUp()
        {
            InvokeStartup("ResetStartup");
            config = ScriptableObject.CreateInstance<ZGSAnalyticsConfig>();
            config.appId = "TEST";
            config.zgsServerUrl = "https://example.invalid";
            config.zgsSecret = "synthetic-legacy";
            config.zgsUploadSecret = "synthetic-upload";
            config.debugMode = false;
        }

        [TearDown]
        public void TearDown()
        {
            Application.quitting -= AnalyticsService.Shutdown;
            AnalyticsService.Shutdown();
            InvokeStartup("ResetStartup");
            AnalyticsConfig.ServerUrl = null;
            UnityEngine.Object.DestroyImmediate(config);
        }

        [Test]
        public void Isolation_DefaultsOffAndLatchesBeforeBootstrap()
        {
            Assert.IsFalse(AnalyticsBootstrap.IsAutomationIsolated);
            AnalyticsBootstrap.DisableForAutomation();
            InvokeStartup("AutoInitialize");
            Assert.IsTrue(AnalyticsBootstrap.IsAutomationIsolated);
            Assert.Throws<InvalidOperationException>(AnalyticsBootstrap.DisableForAutomation);
            Assert.Throws<InvalidOperationException>(() => AnalyticsBootstrap.ConfigureEventDelivery("late"));
            Assert.Throws<InvalidOperationException>(() => AnalyticsBootstrap.ConfigureUploadDelivery("late-upload"));
        }

        [Test]
        public void Editor_DefaultIsLocalOnly_ExplicitOptInNeverMutatesTheAsset()
        {
            AnalyticsBootstrap.ConfigureServer(config, true);
            Assert.IsFalse(AnalyticsConfig.IsConfigured);
            Assert.IsTrue(AnalyticsConfig.IsUploadConfigured);
            AnalyticsBootstrap.ConfigureEventDelivery("synthetic-editor");
            AnalyticsBootstrap.ConfigureServer(config, true);
            Assert.AreEqual("synthetic-editor", AnalyticsConfig.Secret);
            Assert.AreEqual("synthetic-upload", AnalyticsConfig.UploadSecret);
            Assert.AreEqual("synthetic-legacy", config.zgsSecret);
            Assert.AreEqual("editor", AnalyticsBootstrap.QueuePartition(true, true));
        }

        [Test]
        public void Player_KeepsItsOriginalDirectory_AndOptionalDevelopmentOverrideResets()
        {
            AnalyticsBootstrap.ConfigureServer(config, false);
            Assert.AreEqual(config.zgsSecret, AnalyticsConfig.Secret);
            Assert.IsEmpty(AnalyticsBootstrap.QueuePartition(false, false));
            Assert.AreEqual("development", AnalyticsBootstrap.QueuePartition(false, true));
            AnalyticsBootstrap.ConfigureEventDelivery("synthetic-dev", development: true);
            AnalyticsBootstrap.ConfigureServer(config, false);
            Assert.AreEqual("synthetic-dev", AnalyticsConfig.Secret);
            Assert.AreEqual("development", AnalyticsBootstrap.QueuePartition(false, false));
            InvokeStartup("ResetStartup");
            AnalyticsBootstrap.ConfigureServer(config, false);
            Assert.AreEqual(config.zgsSecret, AnalyticsConfig.Secret);
            Assert.IsEmpty(AnalyticsBootstrap.QueuePartition(false, false));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        [TestCase("short")]
        [TestCase("invalid key")]
        [TestCase("invalid\n")]
        public void ExplicitOptOut_DoesNotUseAssetCredentialOrDisableAttachments(string credential)
        {
            AnalyticsBootstrap.ConfigureEventDelivery(credential);
            AnalyticsBootstrap.ConfigureServer(config, false);
            Assert.IsFalse(AnalyticsConfig.IsConfigured);
            Assert.IsTrue(AnalyticsConfig.IsUploadConfigured);
            Assert.AreEqual("synthetic-upload", AnalyticsConfig.UploadSecret);
        }

        [Test]
        public void UploadDelivery_OverrideValidatesAndNeverMutatesTheAsset()
        {
            config.canaryUploadSecret = "synthetic-canary-asset";
            AnalyticsBootstrap.ConfigureUploadDelivery("synthetic-upload-v2", "synthetic-canary-v2");
            AnalyticsBootstrap.ConfigureServer(config, false);
            Assert.IsTrue(AnalyticsConfig.IsUploadConfigured);
            Assert.AreEqual("synthetic-upload-v2", AnalyticsConfig.UploadSecret);
            Assert.AreEqual("synthetic-canary-v2", AnalyticsConfig.CanaryUploadSecret);
            Assert.AreEqual("synthetic-upload", config.zgsUploadSecret);
            Assert.AreEqual("synthetic-canary-asset", config.canaryUploadSecret);

            InvokeStartup("ResetStartup");
            Assert.IsNull(AnalyticsConfig.UploadSecret);
            Assert.IsNull(AnalyticsConfig.CanaryUploadSecret);
            AnalyticsBootstrap.ConfigureServer(config, false);
            Assert.AreEqual("synthetic-upload", AnalyticsConfig.UploadSecret);
            Assert.AreEqual("synthetic-canary-asset", AnalyticsConfig.CanaryUploadSecret);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        [TestCase("short")]
        [TestCase("invalid upload")]
        [TestCase("invalid\n")]
        public void UploadDelivery_ExplicitOptOutOrInvalidFormat_DoesNotFallBackToAsset(string credential)
        {
            config.canaryUploadSecret = "synthetic-canary-asset";
            AnalyticsBootstrap.ConfigureUploadDelivery(credential, credential);
            AnalyticsBootstrap.ConfigureServer(config, false);
            Assert.IsFalse(AnalyticsConfig.IsUploadConfigured);
            Assert.IsNull(AnalyticsConfig.UploadSecret);
            Assert.IsNull(AnalyticsConfig.CanaryUploadSecret);
            Assert.AreEqual("synthetic-upload", config.zgsUploadSecret);
            Assert.AreEqual("synthetic-canary-asset", config.canaryUploadSecret);
        }

        [Test]
        public void LocalOnlyAndFailedRemoteInitialization_StillInitializeTheService()
        {
            // No user queues, network, or persisted session state.
            config.zgsUploadSecret = string.Empty;
            AnalyticsBootstrap.Initialize(config, true);
            Assert.IsTrue(AnalyticsService.IsInitialized);
            Assert.IsFalse(AnalyticsConfig.IsConfigured);
            AnalyticsService.Shutdown();
            config.appId = "../invalid";
            AnalyticsBootstrap.Initialize(config, false);
            Assert.IsTrue(AnalyticsService.IsInitialized);
            Assert.IsFalse(AnalyticsConfig.IsConfigured);
            Assert.IsFalse(AnalyticsConfig.IsUploadConfigured);
        }

        [Test]
        public void UnconfiguredAutoInitialize_HasZeroLogNetworkAndGameObjectSideEffects()
        {
            if (Resources.Load<ZGSAnalyticsConfig>("ZGSAnalyticsConfig") != null)
                Assert.Ignore("Host project provides Resources/ZGSAnalyticsConfig; unconfigured startup path is inactive.");

            bool previousDebugMode = AnalyticsConfig.DebugMode;
            try
            {
                AnalyticsConfig.DebugMode = true;
                InvokeStartup("ResetStartup");
                Assert.IsFalse(AnalyticsBootstrap.IsAutomationIsolated);

                InvokeStartup("AutoInitialize");

                LogAssert.NoUnexpectedReceived();
                Assert.IsFalse(AnalyticsService.IsInitialized);
                Assert.IsFalse(AnalyticsConfig.IsConfigured);
                Assert.IsFalse(AnalyticsConfig.IsUploadConfigured);
                Assert.IsNull(UnityEngine.Object.FindAnyObjectByType<CoroutineRunner>());
            }
            finally
            {
                AnalyticsConfig.DebugMode = previousDebugMode;
            }
        }

        [Test]
        public void Isolation_RefusesFeedbackAndDoesNotCreateStorage()
        {
            AnalyticsBootstrap.DisableForAutomation();
            Assert.IsFalse(AnalyticsConfig.IsConfigured);
            Assert.IsFalse(AnalyticsConfig.IsUploadConfigured);
            FeedbackUploadQueue.Initialize();
            FeedbackUploadQueue.ClearQueue();
            FeedbackUploadQueue.StartBackgroundProcessing();
            Assert.AreEqual(0, FeedbackUploadQueue.PendingCount);
            Assert.IsFalse(FeedbackUploadQueue.TryEnqueue("missing.zip", "fixture", "fixture"));
            Assert.IsFalse(FeedbackUploadQueue.ProcessPendingUploads().MoveNext());
            Assert.Throws<InvalidOperationException>(() => { _ = FeedbackUploadQueue.FeedbackDirectory; });
            bool? uploaded = null;
            Assert.IsFalse(FeedbackUploadQueue.UploadWithRetry("missing.zip", "fixture", "fixture",
                value => uploaded = value).MoveNext());
            Assert.AreEqual(false, uploaded);
        }
    }
}
