using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using ZeroEngine.Dlc;

#nullable enable

namespace ZeroEngine.Tests.Dlc
{
    [TestFixture]
    public sealed class EntitlementPolicyAndProvidersTests
    {
        private sealed class FakeVerifier : IVoucherSignatureVerifier
        {
            private readonly string _expectedKeyId;
            private readonly string _expectedSig;
            public FakeVerifier(string keyId, string sig) { _expectedKeyId = keyId; _expectedSig = sig; }
            public bool Verify(string keyId, byte[] canonicalPayloadUtf8, string signature) =>
                keyId == _expectedKeyId && signature == _expectedSig && canonicalPayloadUtf8.Length > 0;
        }

        [Test]
        public void AnyOf_UnlocksViaCrossAppAndSuppressesPurchasePrompt()
        {
            var catalog = ContentPackCatalog.CreateInMemory(new[]
            {
                ContentPackDefinition.BaseGame("pet.base", "Base"),
                ContentPackDefinition.AnyOf("pet.full", "Full", "pet.dlc.full", "pob.base_owner")
            });
            var ownedApps = new System.Collections.Generic.HashSet<uint> { 2372330u };
            var mapped = new MappedDlcEntitlementService<uint>(id => ownedApps.Contains(id));
            mapped.BindDirectDlc("pet.dlc.full", 3659470u, "steam.dlc", requireInstalled: false);
            mapped.BindCrossApp("pob.base_owner", 2372330u, "steam.cross_app");

            var service = new ContentAvailabilityService(catalog, mapped);
            var full = service.CanUseContent("pet.full");
            Assert.That(full.Available, Is.True);
            Assert.That(full.GrantedByEntitlementId, Is.EqualTo("pob.base_owner"));
            Assert.That(full.GrantedBySource, Is.EqualTo("steam.cross_app"));
            Assert.That(service.ShouldShowPurchasePrompt("pet.full"), Is.False);

            // Live revocation (e.g. family share / free weekend ended) immediately reverts.
            ownedApps.Clear();
            Assert.That(service.CanUseContent("pet.full").Available, Is.False);
            Assert.That(service.ShouldShowPurchasePrompt("pet.full"), Is.True);
        }

        [Test]
        public void AllOf_RequiresEveryEntitlementInstalled()
        {
            var catalog = ContentPackCatalog.CreateInMemory(new[]
            {
                ContentPackDefinition.AllOf("bundle.ultimate", "Ultimate", "dlc.a", "dlc.b")
            });
            var local = new LocalDlcEntitlementService();
            local.SetEntitlement("dlc.a", DlcEntitlement.Grant("local", 0, true));
            local.SetEntitlement("dlc.b", DlcEntitlement.Grant("local", 0, false));

            var service = new ContentAvailabilityService(catalog, local);
            Assert.That(service.CanUseContent("bundle.ultimate").Status, Is.EqualTo(ContentAvailabilityStatus.DlcNotInstalled));

            local.SetEntitlement("dlc.b", DlcEntitlement.Grant("local", 0, true));
            Assert.That(service.CanUseContent("bundle.ultimate").Available, Is.True);
        }

        [Test]
        public void CompositeProvider_PrefersUsableOverNotInstalled()
        {
            var p1 = new LocalDlcEntitlementService();
            p1.SetEntitlement("dlc.x", DlcEntitlement.OwnedNotInstalled);
            var p2 = new LocalDlcEntitlementService();
            p2.SetEntitlement("dlc.x", DlcEntitlement.Grant("voucher.cross", 0, true));

            var composite = new CompositeDlcEntitlementService(new IDlcEntitlementService[] { p1, p2 });
            var res = composite.GetEntitlement("dlc.x");
            Assert.That(res.CanUse, Is.True);
            Assert.That(res.Source, Is.EqualTo("voucher.cross"));
        }

        [Test]
        public void SignedVoucher_PersistenceRevocationSoftRefreshAndExpiry()
        {
            long now = 1700000500L;
            var voucher = new SignedEntitlementVoucher(
                SignedEntitlementVoucher.SchemaV1, "vch_01", "zgs", "subj_hash", "voucher.taptap", "k1",
                1700000000L, 1700000800L, 1700001000L, new[] { "pob.base_owner" }, "sig_ok");

            var tmpDir = Path.Combine(Path.GetTempPath(), "ze_dlc_voucher_" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.That(SignedVoucherEntitlementService.TrySaveVoucherAtomic(tmpDir, voucher, out var err), Is.True, err);

                var svc = new SignedVoucherEntitlementService(new FakeVerifier("k1", "sig_ok"), () => now);
                Assert.That(svc.LoadVouchersFromDirectory(tmpDir), Is.EqualTo(1));
                Assert.That(svc.GetEntitlement("pob.base_owner").CanUseAt(now), Is.True);
                Assert.That(svc.GetVouchersNeedingRefresh().Count, Is.EqualTo(0));

                // Soft refresh window
                now = 1700000850L;
                Assert.That(svc.GetVouchersNeedingRefresh().Count, Is.EqualTo(1));
                Assert.That(svc.GetEntitlement("pob.base_owner").CanUseAt(now), Is.True);

                // Revocation immediately invalidates voucher and blocks re-add
                svc.SetRevokedVoucherIds(new[] { "vch_01" });
                Assert.That(svc.GetEntitlement("pob.base_owner").CanUseAt(now), Is.False);
                Assert.That(svc.TryAddVoucher(voucher).Status, Is.EqualTo(VoucherLoadStatus.Revoked));

                // Clear revocation and verify expiration
                svc.SetRevokedVoucherIds(Array.Empty<string>());
                Assert.That(svc.TryAddVoucher(voucher).Accepted, Is.True);
                now = 1700001000L;
                Assert.That(svc.GetEntitlement("pob.base_owner").CanUseAt(now), Is.False);
            }
            finally
            {
                if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
            }
        }
    }
}
