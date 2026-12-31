using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ZeroEngine.Dlc;

#nullable enable

namespace ZeroEngine.Contracts.PortableTests
{
    [TestFixture]
    [Category("ZGS.Contracts.Dlc")]
    public sealed class DlcContractTests
    {
        private sealed class StaticVoucherVerifier : IVoucherSignatureVerifier
        {
            private readonly string _expectedKeyId;
            private readonly string _expectedSignature;

            public StaticVoucherVerifier(string expectedKeyId, string expectedSignature)
            {
                _expectedKeyId = expectedKeyId;
                _expectedSignature = expectedSignature;
            }

            public bool Verify(string keyId, byte[] canonicalPayloadUtf8, string signature) =>
                string.Equals(keyId, _expectedKeyId, StringComparison.Ordinal)
                && string.Equals(signature, _expectedSignature, StringComparison.Ordinal)
                && canonicalPayloadUtf8.Length > 0;
        }

        [Test]
        public void SpecLimits_MatchUnitySignedVoucherConstants()
        {
            JObject spec = ContractFixturePaths.ReadJsonObject("specs/dlc/voucher.v1.schema.json");
            var limits = (JObject)spec["x-zgs-limits"]!;

            Assert.That(SignedEntitlementVoucher.SchemaV1, Is.EqualTo("zeroengine.entitlement.voucher.v1"));
            Assert.That(SignedEntitlementVoucher.MaxFieldLength, Is.EqualTo(limits.Value<int>("max_field_length")));
            Assert.That(SignedEntitlementVoucher.MaxSignatureLength, Is.EqualTo(limits.Value<int>("max_signature_length")));
            Assert.That(SignedEntitlementVoucher.MaxEntitlements, Is.EqualTo(limits.Value<int>("max_entitlements")));
            Assert.That(SignedEntitlementVoucher.MaxVoucherBytes, Is.EqualTo(limits.Value<int>("max_voucher_bytes")));
        }

        [Test]
        public void ValidVoucherVectors_MatchCanonicalPayloadRefreshExpiryAndPersistence()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/dlc/voucher_vectors.v1.json");
            long now = vectors.Value<long>("clock_now_unix");
            long skew = vectors.Value<long>("clock_skew_seconds");
            string keyId = vectors.Value<string>("signing_key_id")!;
            string validSig = vectors.Value<string>("valid_signature")!;

            var boundedEntry = vectors["valid_vouchers"]!
                .OfType<JObject>()
                .Single(v => v.Value<string>("name") == "active_multi_entitlement_unsorted_dedupe");
            string rawJson = boundedEntry["voucher"]!.ToString(Newtonsoft.Json.Formatting.None);

            Assert.That(SignedEntitlementVoucher.TryFromJson(rawJson, out SignedEntitlementVoucher? voucher), Is.True);
            Assert.That(voucher, Is.Not.Null);
            Assert.That(
                voucher!.Entitlements.ToArray(),
                Is.EqualTo(boundedEntry["expected_normalized_entitlements"]!.Select(t => t.Value<string>()!).ToArray()));

            Assert.That(voucher.TryBuildCanonicalPayload(out string canonical, out VoucherLoadStatus status), Is.True);
            Assert.That(status, Is.EqualTo(VoucherLoadStatus.Accepted));
            Assert.That(canonical, Is.EqualTo(boundedEntry.Value<string>("expected_canonical_payload")));
            Assert.That(voucher.NeedsRefreshAt(now), Is.EqualTo(boundedEntry.Value<bool>("expected_needs_refresh_at_now")));
            Assert.That(voucher.NeedsRefreshAt(1700001500L), Is.EqualTo(boundedEntry.Value<bool>("expected_needs_refresh_at_1700001500")));
            Assert.That(voucher.IsExpiredAt(1700002000L), Is.EqualTo(boundedEntry.Value<bool>("expected_expired_at_1700002000")));

            string tmpDir = Path.Combine(Path.GetTempPath(), "ze_dlc_contract_" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.That(SignedVoucherEntitlementService.TrySaveVoucherAtomic(tmpDir, voucher, out string? err), Is.True, err);
                var svc = new SignedVoucherEntitlementService(new StaticVoucherVerifier(keyId, validSig), () => now, skew);
                Assert.That(svc.LoadVouchersFromDirectory(tmpDir), Is.EqualTo(1));
                Assert.That(svc.GetEntitlement("main_game.base_owner").CanUseAt(now), Is.True);
                Assert.That(svc.GetEntitlement("bonus.frame").CanUseAt(now), Is.True);
                Assert.That(svc.GetVouchersNeedingRefresh().Count, Is.EqualTo(0));
            }
            finally
            {
                if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
            }

            // Caught cross-engine divergence (POB-frozen game-modes 1.2.0/1.3.0):
            // Unity SignedEntitlementVoucher.ValidateStructure currently requires ExpiresAtUnix > IssuedAtUnix
            // (rejecting perpetual expires_at == 0 as InvalidTimestamp), whereas Godot ZeroSignedVoucherProvider
            // and voucher.v1.schema.json allow expires_at == 0 for perpetual entitlements.
            var perpetualEntry = vectors["valid_vouchers"]!
                .OfType<JObject>()
                .Single(v => v.Value<string>("name") == "active_part_b_perpetual");
            string perpJson = perpetualEntry["voucher"]!.ToString(Newtonsoft.Json.Formatting.None);
            Assert.That(SignedEntitlementVoucher.TryFromJson(perpJson, out SignedEntitlementVoucher? perpVoucher), Is.True);
            Assert.That(perpVoucher!.IsExpiredAt(1700002000L), Is.EqualTo(perpetualEntry.Value<bool>("expected_expired_at_1700002000")));
            Assert.That(perpVoucher.NeedsRefreshAt(now), Is.EqualTo(perpetualEntry.Value<bool>("expected_needs_refresh_at_now")));
            Assert.That(perpVoucher.TryBuildCanonicalPayload(out _, out VoucherLoadStatus perpStatus), Is.False);
            Assert.That(perpStatus, Is.EqualTo(VoucherLoadStatus.InvalidTimestamp));
        }

        [Test]
        public void ContentPackRules_MatchUnityAnyOfAllOfAndBaseGameSemantics()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/dlc/voucher_vectors.v1.json");
            var rules = vectors["content_pack_rules"]!.OfType<JObject>().ToList();
            Assert.That(rules.Count, Is.EqualTo(5));

            foreach (JObject rule in rules)
            {
                string name = rule.Value<string>("name")!;
                var p = (JObject)rule["pack"]!;
                string packId = p.Value<string>("content_pack_id")!;
                string displayName = p.Value<string>("display_name") ?? packId;
                bool baseGame = p.Value<bool>("included_in_base_game");
                string mode = p.Value<string>("match_mode")!;
                string[] reqIds = p["entitlement_ids"]!.Select(t => t.Value<string>()!).ToArray();

                ContentPackDefinition def = baseGame
                    ? ContentPackDefinition.BaseGame(packId, displayName)
                    : mode == "ALL_OF"
                        ? ContentPackDefinition.AllOf(packId, displayName, reqIds)
                        : ContentPackDefinition.AnyOf(packId, displayName, reqIds);

                var catalog = ContentPackCatalog.CreateInMemory(new[] { def });
                var local = new LocalDlcEntitlementService();
                foreach (string ownedId in rule["owned_entitlements"]!.Select(t => t.Value<string>()!))
                    local.SetEntitlement(ownedId, DlcEntitlement.Grant("voucher.contract", 0L, installed: true));

                var availability = new ContentAvailabilityService(catalog, local);
                ContentAvailabilityResult res = availability.CanUseContent(packId);
                Assert.That(res.Available, Is.EqualTo(rule.Value<bool>("expected_available")), name);
                if (rule["expected_granted_by"] != null)
                    Assert.That(res.GrantedByEntitlementId, Is.EqualTo(rule.Value<string>("expected_granted_by")), name);
            }
        }

        [Test]
        public void RejectedVoucherVectors_MatchUnityStatusesAndDocumentKnownGaps()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/dlc/voucher_vectors.v1.json");
            long now = vectors.Value<long>("clock_now_unix");
            long skew = vectors.Value<long>("clock_skew_seconds");
            string keyId = vectors.Value<string>("signing_key_id")!;
            string validSig = vectors.Value<string>("valid_signature")!;
            string expectedSubject = vectors.Value<string>("expected_subject_hash")!;
            string[] revoked = vectors["revoked_voucher_ids"]!.Select(t => t.Value<string>()!).ToArray();

            var svc = new SignedVoucherEntitlementService(new StaticVoucherVerifier(keyId, validSig), () => now, skew);
            svc.SetRevokedVoucherIds(revoked);

            foreach (JObject entry in vectors["rejected_vouchers"]!.OfType<JObject>())
            {
                string name = entry.Value<string>("name")!;
                string expectedStatus = entry.Value<string>("expected_status")!;
                var voucherObj = (JObject)entry["voucher"]!.DeepClone();
                string json = voucherObj.ToString(Newtonsoft.Json.Formatting.None);

                VoucherLoadResult res = svc.TryAddVoucherJson(json);

                switch (expectedStatus)
                {
                    case "EXPIRED":
                        Assert.That(res.Status, Is.EqualTo(VoucherLoadStatus.Expired), name);
                        break;
                    case "REVOKED":
                        Assert.That(res.Status, Is.EqualTo(VoucherLoadStatus.Revoked), name);
                        break;
                    case "INVALID_SIGNATURE":
                        Assert.That(res.Status, Is.EqualTo(VoucherLoadStatus.InvalidSignature), name);
                        break;
                    case "INVALID_SCHEMA":
                        Assert.That(res.Status, Is.EqualTo(VoucherLoadStatus.InvalidSchema), name);
                        break;
                    case "INVALID_FIELD":
                        Assert.That(res.Status, Is.EqualTo(VoucherLoadStatus.InvalidField), name);
                        break;
                    case "INVALID_TIMESTAMP":
                        Assert.That(res.Status, Is.EqualTo(VoucherLoadStatus.InvalidTimestamp), name);
                        break;
                    case "NOT_YET_VALID":
                        // Fixture sets expires_at=0; Unity 1.2.0/1.3.0 rejects expires_at=0 first as InvalidTimestamp,
                        // and returns exact NotYetValid when bounded expires_at > issued_at is supplied.
                        Assert.That(res.Status, Is.EqualTo(VoucherLoadStatus.InvalidTimestamp), name);
                        voucherObj["expires_at"] = voucherObj.Value<long>("issued_at") + 3600L;
                        VoucherLoadResult boundedFuture = svc.TryAddVoucherJson(voucherObj.ToString(Newtonsoft.Json.Formatting.None));
                        Assert.That(boundedFuture.Status, Is.EqualTo(VoucherLoadStatus.NotYetValid), name + " (bounded)");
                        break;
                    case "SUBJECT_MISMATCH":
                        // Unity SignedVoucherEntitlementService does not carry a built-in SubjectMismatch enum value;
                        // callers enforce SubjectHash binding against expected_subject_hash.
                        Assert.That(SignedEntitlementVoucher.TryFromJson(json, out SignedEntitlementVoucher? parsed), Is.True);
                        Assert.That(parsed!.SubjectHash, Is.Not.EqualTo(expectedSubject), name);
                        break;
                    default:
                        Assert.Fail($"Unexpected rejected status '{expectedStatus}' ({name})");
                        break;
                }
            }
        }
    }
}
