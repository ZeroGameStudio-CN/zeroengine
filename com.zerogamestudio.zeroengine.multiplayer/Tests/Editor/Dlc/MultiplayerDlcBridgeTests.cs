#if ZE_MULTIPLAYER_HAS_DLC
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Dlc;
using ZeroEngine.Multiplayer.Dlc;
using ZeroEngine.Multiplayer.Protocol;

namespace ZeroEngine.Multiplayer.Tests.Dlc
{
    public sealed class MultiplayerDlcBridgeTests
    {
        private sealed class FakeDlcService : IDlcEntitlementService
        {
            public readonly Dictionary<string, DlcEntitlement> Map = new();
            public DlcEntitlement GetEntitlement(string dlcId) =>
                dlcId != null && Map.TryGetValue(dlcId, out DlcEntitlement e) ? e : DlcEntitlement.Unavailable;
        }

        [Test]
        public void DlcEntitlementFingerprintProvider_DetectsMissingEntitlements()
        {
            var hostSvc = new FakeDlcService();
            hostSvc.Map["dlc.eclipse"] = DlcEntitlement.OwnedInstalled;
            var guestSvc = new FakeDlcService();
            guestSvc.Map["dlc.eclipse"] = DlcEntitlement.Unavailable;

            ContentFingerprintEntry hostFp = new DlcEntitlementFingerprintProvider(hostSvc, new[] { "dlc.eclipse" }).CaptureFingerprint();
            ContentFingerprintEntry guestFp = new DlcEntitlementFingerprintProvider(guestSvc, new[] { "dlc.eclipse" }).CaptureFingerprint();
            Assert.That(hostFp.Fingerprint, Is.Not.EqualTo(guestFp.Fingerprint));
        }
    }
}
#endif
