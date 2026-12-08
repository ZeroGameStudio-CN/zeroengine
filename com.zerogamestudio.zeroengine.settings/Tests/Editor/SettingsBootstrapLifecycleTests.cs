using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Core;
using ZeroEngine.Display;
using ZeroEngine.PlayerSettings.UI;

namespace ZeroEngine.PlayerSettings.Tests
{
    public sealed class SettingsBootstrapLifecycleTests
    {
        [SetUp]
        public void SetUp()
        {
            SettingsBootstrap.ResetStaticStateForDomainReloadDisabled();
            ServiceRegistry.ClearForTests();
        }

        [TearDown]
        public void TearDown()
        {
            SettingsBootstrap.ResetStaticStateForDomainReloadDisabled();
            ServiceRegistry.ClearForTests();
        }

        [Test]
        public async Task DualBootstrap_DestroyingSecondNeverUnregistersFirstOwnerService()
        {
            var goA = new GameObject("BootstrapA");
            var goB = new GameObject("BootstrapB");
            try
            {
                var a = goA.AddComponent<TestBootstrap>();
                a.BeginBootstrapLifecycle();
                SettingsInitializeResult resA = await a.ReadyTask;
                Assert.That(resA.Success, Is.True);
                Assert.That(a.Ready, Is.True);
                ISettingsService serviceA = ServiceRegistry.ResolveOrNull<ISettingsService>();
                Assert.That(serviceA, Is.Not.Null);
                Assert.That(serviceA, Is.SameAs(a.RegisteredService));

                // Second bootstrap tries to initialize while A is active owner -> ignored, never touches ServiceRegistry!
                var b = goB.AddComponent<TestBootstrap>();
                b.BeginBootstrapLifecycle();
                SettingsInitializeResult resB = await b.ReadyTask;
                Assert.That(resB.Success, Is.False);
                Assert.That(b.Ready, Is.False);

                // Destroying B must NOT unregister A's service (regression for old ResolveOrNull bug!)
                b.ShutdownBootstrapLifecycle();
                Assert.That(ServiceRegistry.ResolveOrNull<ISettingsService>(), Is.SameAs(serviceA));
                Assert.That(SettingsBootstrap.ActiveOwner, Is.SameAs(a));

                // Destroying A unregisters A's exact service
                a.ShutdownBootstrapLifecycle();
                Assert.That(ServiceRegistry.ResolveOrNull<ISettingsService>(), Is.Null);
                Assert.That(SettingsBootstrap.ActiveOwner, Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(goB);
                UnityEngine.Object.DestroyImmediate(goA);
            }
        }

        [Test]
        public async Task DestroyWhileAwaitingInit_CancelsAndNeverRegistersStaleService()
        {
            var go = new GameObject("BootstrapAsync");
            var gate = new TaskCompletionSource<SettingApplyResult>();
            try
            {
                var bootstrap = go.AddComponent<TestBootstrap>();
                bootstrap.PendingApplyGate = gate;
                bootstrap.BeginBootstrapLifecycle();

                // Destroy before InitializeAsync completes
                bootstrap.ShutdownBootstrapLifecycle();
                gate.TrySetResult(SettingApplyResult.Applied());

                SettingsInitializeResult res = await bootstrap.ReadyTask;
                Assert.That(res.Success, Is.False);
                Assert.That(bootstrap.Ready, Is.False);
                Assert.That(ServiceRegistry.ResolveOrNull<ISettingsService>(), Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public async Task DomainReloadDisabled_DoublePlayCycle_ReinitializesCleanlyWithoutClearingOtherServices()
        {
            var unrelated = new UnrelatedServiceMarker();
            ServiceRegistry.Register(unrelated);

            // Cycle 1
            var go1 = new GameObject("BootstrapCycle1");
            try
            {
                var b1 = go1.AddComponent<TestBootstrap>();
                b1.BeginBootstrapLifecycle();
                Assert.That((await b1.ReadyTask).Success, Is.True);
                Assert.That(ServiceRegistry.ResolveOrNull<ISettingsService>(), Is.SameAs(b1.RegisteredService));
                b1.ShutdownBootstrapLifecycle();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go1);
            }

            // Simulate Domain-Reload-Disabled SubsystemRegistration reset
            SettingsBootstrap.ResetStaticStateForDomainReloadDisabled();
            Assert.That(ServiceRegistry.ResolveOrNull<UnrelatedServiceMarker>(), Is.SameAs(unrelated));

            // Cycle 2
            var go2 = new GameObject("BootstrapCycle2");
            try
            {
                var b2 = go2.AddComponent<TestBootstrap>();
                b2.BeginBootstrapLifecycle();
                Assert.That((await b2.ReadyTask).Success, Is.True);
                Assert.That(ServiceRegistry.ResolveOrNull<ISettingsService>(), Is.SameAs(b2.RegisteredService));
                b2.ShutdownBootstrapLifecycle();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go2);
            }
        }

        [Test]
        public async Task StandardSettingsBootstrap_WiresDisplayAndSettingsTurnkeyFromConfigAsset()
        {
            var config = ScriptableObject.CreateInstance<PlayerSettingsConfigAsset>();
            var go = new GameObject("TurnkeyBootstrap");
            try
            {
                var bootstrap = go.AddComponent<TestStandardBootstrap>();
                bootstrap.Config = config;
                bootstrap.BeginBootstrapLifecycle();
                SettingsInitializeResult res = await bootstrap.ReadyTask;

                Assert.That(res.Success, Is.True);
                Assert.That(bootstrap.Ready, Is.True);
                Assert.That(ServiceRegistry.ResolveOrNull<ISettingsService>(), Is.SameAs(bootstrap.RegisteredService));
                Assert.That(ServiceRegistry.ResolveOrNull<IDisplayService>(), Is.SameAs(bootstrap.DisplayService));

                bootstrap.ShutdownBootstrapLifecycle();
                Assert.That(ServiceRegistry.ResolveOrNull<ISettingsService>(), Is.Null);
                Assert.That(ServiceRegistry.ResolveOrNull<IDisplayService>(), Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(config);
            }
        }

        [Test]
        public void StandardSettingsUiView_HidesDesktopOnlyDisplayRowsOnMobileCapabilities()
        {
            var hostGo = new GameObject("MobileSettingsHost", typeof(RectTransform));
            try
            {
                var host = hostGo.GetComponent<RectTransform>();
                host.sizeDelta = new Vector2(800f, 600f);
                StandardSettingsUiView view = new StandardSettingsUiBuilder(host).Build();
                DisplayCapabilities mobileCaps = DisplayMath.BuildCapabilities(
                    DisplayPlatformFamily.Android, DisplayPolicy.CreateDefault(), isHandheld: true);

                view.ApplyPlatformVisibility(mobileCaps);

                Assert.That(view.Choice(StandardSettingIds.WindowMode).transform.parent.gameObject.activeSelf, Is.False);
                Assert.That(view.Choice(StandardSettingIds.Width).transform.parent.gameObject.activeSelf, Is.False);
                Assert.That(view.Choice(StandardSettingIds.RefreshRate).transform.parent.gameObject.activeSelf, Is.False);
                Assert.That(view.Toggle(StandardSettingIds.VSyncCount).transform.parent.gameObject.activeSelf, Is.False);
                Assert.That(view.Slider(StandardSettingIds.FrameRateLimit).transform.parent.gameObject.activeSelf, Is.True);
                Assert.That(view.Choice(StandardSettingIds.Quality).transform.parent.gameObject.activeSelf, Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(hostGo);
            }
        }

        private sealed class UnrelatedServiceMarker { }

        private sealed class TestBootstrap : SettingsBootstrap
        {
            public TaskCompletionSource<SettingApplyResult> PendingApplyGate;

            protected override SettingsService CreateService()
            {
                var id = new SettingId("test.flag");
                var def = new SettingDefinition(id, "test", SettingValue.Bool(true), SettingApplyPolicy.Preview, "test.flag");
                return new SettingsService(
                    new SettingsCatalog(new[] { def }),
                    new MemoryStore(),
                    new ISettingApplier[] { new GatedApplier(id, PendingApplyGate) });
            }
        }

        private sealed class TestStandardBootstrap : StandardSettingsBootstrap
        {
            protected override ISettingsStore CreateStore(string keyPrefix, bool preferSaveManager) => new MemoryStore();
        }

        private sealed class GatedApplier : ISettingApplier
        {
            private readonly TaskCompletionSource<SettingApplyResult> _gate;

            public GatedApplier(SettingId id, TaskCompletionSource<SettingApplyResult> gate)
            {
                SettingIds = new[] { id };
                _gate = gate;
            }

            public IReadOnlyCollection<SettingId> SettingIds { get; }

            public async Task<SettingApplyResult> ApplyAsync(SettingsSnapshot snapshot, CancellationToken cancellationToken)
            {
                if (_gate == null)
                    return SettingApplyResult.Applied();

                using (cancellationToken.Register(() => _gate.TrySetCanceled(cancellationToken)))
                    return await _gate.Task;
            }
        }

        private sealed class MemoryStore : ISettingsStore
        {
            public SettingsStoreLoadResult Load() => SettingsStoreLoadResult.Missing();
            public SettingsStoreSaveResult Save(SettingsDocument document) => SettingsStoreSaveResult.Saved();
        }
    }
}
