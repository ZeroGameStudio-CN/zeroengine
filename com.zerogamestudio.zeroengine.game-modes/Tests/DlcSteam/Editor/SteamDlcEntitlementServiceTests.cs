#if STEAMWORKS_NET && !UNITY_IOS && !UNITY_ANDROID
using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Dlc;
using ZeroEngine.Dlc.Steam;

#nullable enable

namespace ZeroEngine.Tests.Dlc.Steam
{
    [TestFixture]
    public sealed class SteamDlcEntitlementServiceTests
    {
        private sealed class FakeSteamDlcApi : ISteamDlcApi
        {
            public bool IsReady { get; set; }
            public HashSet<uint> Subscribed { get; } = new();
            public HashSet<uint> Installed { get; } = new();
            public uint LastOverlayAppId { get; private set; }
            public event Action<uint>? DlcInstalled;

            public bool IsSubscribedApp(uint appId) => Subscribed.Contains(appId);
            public bool IsDlcInstalled(uint appId) => Installed.Contains(appId);
            public bool TryOpenStoreOverlay(uint appId)
            {
                LastOverlayAppId = appId;
                return true;
            }

            public void RaiseDlcInstalled(uint appId) => DlcInstalled?.Invoke(appId);
            public void Dispose() { }
        }

        [Test]
        public void SteamDlcEntitlementService_HandlesOfflineNotInstalledLiveInstallAndOverlay()
        {
            var api = new FakeSteamDlcApi { IsReady = false };
            using var service = new SteamDlcEntitlementService(api);
            service.BindDirectDlc("dlc.hero", 990001u, requireInstalled: true);

            int changeCount = 0;
            service.EntitlementsChanged += () => changeCount++;

            // Offline -> ProviderUnavailable (never treated as NotOwned).
            Assert.That(service.GetEntitlement("dlc.hero").GetStatusAt(0), Is.EqualTo(DlcEntitlementStatus.ProviderUnavailable));

            // Steam ready, not owned.
            api.IsReady = true;
            service.Refresh();
            Assert.That(service.GetEntitlement("dlc.hero").GetStatusAt(0), Is.EqualTo(DlcEntitlementStatus.NotOwned));
            Assert.That(changeCount, Is.EqualTo(1));

            // Owned but not yet installed.
            api.Subscribed.Add(990001u);
            service.Refresh();
            Assert.That(service.GetEntitlement("dlc.hero").GetStatusAt(0), Is.EqualTo(DlcEntitlementStatus.OwnedNotInstalled));
            Assert.That(changeCount, Is.EqualTo(2));

            // Live DlcInstalled callback fires -> immediately Usable.
            api.Installed.Add(990001u);
            api.RaiseDlcInstalled(990001u);
            Assert.That(service.GetEntitlement("dlc.hero").GetStatusAt(0), Is.EqualTo(DlcEntitlementStatus.Usable));
            Assert.That(changeCount, Is.EqualTo(3));

            Assert.That(service.TryOpenStoreOverlayForEntitlement("dlc.hero"), Is.True);
            Assert.That(api.LastOverlayAppId, Is.EqualTo(990001u));
        }
    }
}
#endif
