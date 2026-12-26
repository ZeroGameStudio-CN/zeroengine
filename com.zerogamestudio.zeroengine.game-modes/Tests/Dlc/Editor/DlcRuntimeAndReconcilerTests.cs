using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Dlc;

#nullable enable

namespace ZeroEngine.Tests.Dlc
{
    [TestFixture]
    public sealed class DlcRuntimeAndReconcilerTests
    {
        private sealed class FakeReactiveEntitlementService : IReactiveDlcEntitlementService
        {
            private readonly Dictionary<string, DlcEntitlement> _map = new(StringComparer.Ordinal);
            public event Action? EntitlementsChanged;
            public int RefreshCount { get; private set; }

            public void Set(string id, DlcEntitlement entitlement, bool notify = true)
            {
                _map[id] = entitlement;
                if (notify) EntitlementsChanged?.Invoke();
            }

            public DlcEntitlement GetEntitlement(string? dlcId)
            {
                if (string.IsNullOrWhiteSpace(dlcId)) return DlcEntitlement.Unavailable;
                return _map.TryGetValue(dlcId.Trim(), out var ent) ? ent : DlcEntitlement.Unavailable;
            }

            public void Refresh()
            {
                RefreshCount++;
                EntitlementsChanged?.Invoke();
            }
        }

        [Test]
        public void MappedDlcEntitlementService_RequireInstalledWithoutDelegate_ThrowsOnBind()
        {
            var mapped = new MappedDlcEntitlementService<uint>(_ => true);
            Assert.Throws<InvalidOperationException>(() =>
                mapped.BindDirectDlc("dlc.hero", 1001u, requireInstalled: true));
        }

        [Test]
        public void MappedDlcEntitlementService_NotReadyOrException_ReturnsProviderUnavailable()
        {
            bool ready = false;
            bool throwOnCheck = false;
            var mapped = new MappedDlcEntitlementService<uint>(
                id => throwOnCheck ? throw new InvalidOperationException("offline") : id == 1001u,
                id => id == 1001u,
                () => ready);
            mapped.BindDirectDlc("dlc.hero", 1001u, requireInstalled: true);

            Assert.That(mapped.GetEntitlement("dlc.hero").GetStatusAt(0), Is.EqualTo(DlcEntitlementStatus.ProviderUnavailable));

            ready = true;
            throwOnCheck = true;
            Assert.That(mapped.GetEntitlement("dlc.hero").GetStatusAt(0), Is.EqualTo(DlcEntitlementStatus.ProviderUnavailable));

            throwOnCheck = false;
            Assert.That(mapped.GetEntitlement("dlc.hero").GetStatusAt(0), Is.EqualTo(DlcEntitlementStatus.Usable));
        }

        [Test]
        public void ContentAvailabilityService_PropagatesProviderUnavailableUnknownExpiredAndAssetOwnership()
        {
            long now = 2000L;
            var catalog = ContentPackCatalog.CreateInMemory(new[]
            {
                ContentPackDefinition.BaseGame("pack.base", "Base").WithOwnedAssets("weapon.sword"),
                ContentPackDefinition.AnyOf("pack.hero", "Hero", "dlc.hero").WithOwnedAssets("weapon.dlc_blade", "hero.shadow"),
                ContentPackDefinition.AnyOf("pack.expired", "Expired", "dlc.expired"),
                ContentPackDefinition.AnyOf("pack.unknown", "Unknown", "dlc.unknown")
            });

            var reactive = new FakeReactiveEntitlementService();
            reactive.Set("dlc.hero", DlcEntitlement.ProviderUnavailable("steam.offline"), notify: false);
            reactive.Set("dlc.expired", DlcEntitlement.Grant("voucher", expiresAtUnix: 1500L, installed: true), notify: false);
            reactive.Set("dlc.unknown", DlcEntitlement.Unknown("pending"), notify: false);

            var service = new ContentAvailabilityService(catalog, reactive, () => now);
            Assert.That(service.CanUseContent("pack.hero").Status, Is.EqualTo(ContentAvailabilityStatus.ProviderUnavailable));
            Assert.That(service.ShouldShowPurchasePrompt("pack.hero"), Is.False);
            Assert.That(service.CanUseAsset("weapon.dlc_blade").Status, Is.EqualTo(ContentAvailabilityStatus.ProviderUnavailable));
            Assert.That(service.CanUseAsset("weapon.unregistered").Available, Is.True);
            Assert.That(service.CanUseAsset("weapon.sword").Available, Is.True);
            Assert.That(service.CanUseContent("pack.expired").Status, Is.EqualTo(ContentAvailabilityStatus.EntitlementExpired));
            Assert.That(service.CanUseContent("pack.unknown").Status, Is.EqualTo(ContentAvailabilityStatus.Unknown));
        }

        [Test]
        public void DlcSaveReconciler_DistinguishesPermanentDormancyAndBlockedRunAcrossAllCauses()
        {
            long now = 5000L;
            var catalog = ContentPackCatalog.CreateInMemory(new[]
            {
                ContentPackDefinition.BaseGame("pack.base", "Base"),
                ContentPackDefinition.AnyOf("pack.unowned", "Unowned", "dlc.unowned"),
                ContentPackDefinition.AnyOf("pack.not_installed", "NotInstalled", "dlc.not_installed"),
                ContentPackDefinition.AnyOf("pack.offline", "Offline", "dlc.offline"),
                ContentPackDefinition.AnyOf("pack.expired", "Expired", "dlc.expired"),
                new ContentPackDefinition("pack.invalid", false, null, "Invalid")
            });

            var reactive = new FakeReactiveEntitlementService();
            reactive.Set("dlc.not_installed", DlcEntitlement.OwnedNotInstalled, notify: false);
            reactive.Set("dlc.offline", DlcEntitlement.ProviderUnavailable("steam"), notify: false);
            reactive.Set("dlc.expired", DlcEntitlement.Grant("voucher", expiresAtUnix: 4000L), notify: false);

            var availability = new ContentAvailabilityService(catalog, reactive, () => now);
            var packs = new[] { "pack.base", "pack.unowned", "pack.not_installed", "pack.offline", "pack.expired", "pack.invalid", "pack.missing" };
            var mods = new[] { "mod.present", "mod.removed" };
            var activeMods = new HashSet<string>(StringComparer.Ordinal) { "mod.present" };

            var permanent = DlcSaveReconciler.EvaluatePermanentSave(availability, packs, mods, activeMods);
            Assert.That(permanent.Action, Is.EqualTo(DlcSaveReconcileAction.DormantLocked));
            Assert.That(permanent.HasDormantContent, Is.True);
            Assert.That(permanent.HasBlockedRun, Is.False);
            Assert.That(permanent.HasProviderUnavailable, Is.True);
            Assert.That(permanent.MissingModIds, Is.EqualTo(new[] { "mod.removed" }));

            var run = DlcSaveReconciler.EvaluateActiveRun(availability, packs, mods, activeMods);
            Assert.That(run.Action, Is.EqualTo(DlcSaveReconcileAction.BlockedRunResume));
            Assert.That(run.HasBlockedRun, Is.True);

            var causeById = new Dictionary<string, DlcSaveReconcileCause>(StringComparer.Ordinal);
            foreach (var item in run.Items)
                causeById[item.ContentId] = item.Cause;

            Assert.That(causeById["pack.base"], Is.EqualTo(DlcSaveReconcileCause.None));
            Assert.That(causeById["pack.unowned"], Is.EqualTo(DlcSaveReconcileCause.NotOwned));
            Assert.That(causeById["pack.not_installed"], Is.EqualTo(DlcSaveReconcileCause.NotInstalled));
            Assert.That(causeById["pack.offline"], Is.EqualTo(DlcSaveReconcileCause.ProviderUnavailable));
            Assert.That(causeById["pack.expired"], Is.EqualTo(DlcSaveReconcileCause.Expired));
            Assert.That(causeById["pack.invalid"], Is.EqualTo(DlcSaveReconcileCause.InvalidCatalog));
            Assert.That(causeById["pack.missing"], Is.EqualTo(DlcSaveReconcileCause.UnknownContent));
            Assert.That(causeById["mod.present"], Is.EqualTo(DlcSaveReconcileCause.None));
            Assert.That(causeById["mod.removed"], Is.EqualTo(DlcSaveReconcileCause.MissingMod));
        }

        [Test]
        public void DlcSessionHost_FreezesSnapshotDuringGameplayAndAppliesPendingUpdateInLobby()
        {
            bool inGameplay = true;
            var catalog = ContentPackCatalog.CreateInMemory(new[]
            {
                ContentPackDefinition.BaseGame("pack.base", "Base"),
                ContentPackDefinition.AnyOf("pack.hero", "Hero", "dlc.hero").WithOwnedAssets("weapon.dlc_blade")
            });
            var reactive = new FakeReactiveEntitlementService();

            using var host = new DlcSessionHost(catalog, reactive, () => inGameplay);
            int snapshotEvents = 0;
            int deferredEvents = 0;
            host.ActiveSnapshotChanged += _ => snapshotEvents++;
            host.PendingUpdateDeferred += () => deferredEvents++;

            Assert.That(host.AvailabilityGeneration, Is.EqualTo(1));
            Assert.That(host.CanUseContent("pack.hero").Available, Is.False);
            Assert.That(host.CanUseAsset("weapon.dlc_blade").Available, Is.False);

            // Live purchase while in run: live cache changes, active gameplay snapshot stays frozen!
            reactive.Set("dlc.hero", DlcEntitlement.OwnedInstalled, notify: true);
            Assert.That(host.HasPendingEntitlementUpdate, Is.True);
            Assert.That(deferredEvents, Is.EqualTo(1));
            Assert.That(snapshotEvents, Is.EqualTo(0));
            Assert.That(host.AvailabilityGeneration, Is.EqualTo(1));
            Assert.That(host.CanUseContent("pack.hero").Available, Is.False);
            Assert.That(host.LiveAvailability.CanUseContent("pack.hero").Available, Is.True);

            // Cannot apply while still in gameplay.
            Assert.That(host.ApplyPendingUpdateIfSafe(), Is.False);

            // Return to lobby/base -> pending update activates and bumps AvailabilityGeneration.
            inGameplay = false;
            Assert.That(host.ApplyPendingUpdateIfSafe(), Is.True);
            Assert.That(host.HasPendingEntitlementUpdate, Is.False);
            Assert.That(host.AvailabilityGeneration, Is.EqualTo(2));
            Assert.That(snapshotEvents, Is.EqualTo(1));
            Assert.That(host.CanUseContent("pack.hero").Available, Is.True);
            Assert.That(host.CanUseAsset("weapon.dlc_blade").Available, Is.True);
            Assert.That(host.GetAvailableContentPackIds(), Is.EqualTo(new[] { "pack.hero" }));

            // Deterministic digest independent of ordering and duplicates.
            string d1 = DlcSessionHost.ComputeContentPacksDigest(new[] { "pack.b", "pack.a", "pack.a" });
            string d2 = DlcSessionHost.ComputeContentPacksDigest(new[] { "pack.a", "pack.b" });
            Assert.That(d1, Is.Not.Empty);
            Assert.That(d1, Is.EqualTo(d2));
            Assert.That(DlcSessionHost.ComputeContentPacksDigest(Array.Empty<string>()), Is.EqualTo(string.Empty));
        }
    }
}
