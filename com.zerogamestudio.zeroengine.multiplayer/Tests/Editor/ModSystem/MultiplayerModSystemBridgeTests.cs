#if ZE_MULTIPLAYER_HAS_MODSYSTEM
using NUnit.Framework;
using ZeroEngine.ModSystem;
using ZeroEngine.Multiplayer.ModSystem;
using ZeroEngine.Multiplayer.Protocol;

namespace ZeroEngine.Multiplayer.Tests.ModSystem
{
    public sealed class MultiplayerModSystemBridgeTests
    {
        [Test]
        public void ModManifestFingerprintProvider_SortsDeterministicallyAndIgnoresDisabledMods()
        {
            var modsA = new[]
            {
                new ModManifest { Id = "mod.b", Version = "1.0", Enabled = true },
                new ModManifest { Id = "mod.a", Version = "2.1", Enabled = true },
                new ModManifest { Id = "mod.off", Version = "9.9", Enabled = false }
            };
            var modsB = new[]
            {
                new ModManifest { Id = "mod.a", Version = "2.1", Enabled = true },
                new ModManifest { Id = "mod.b", Version = "1.0", Enabled = true }
            };

            ContentFingerprintEntry fpA = new ModManifestFingerprintProvider(() => modsA).CaptureFingerprint();
            ContentFingerprintEntry fpB = new ModManifestFingerprintProvider(() => modsB).CaptureFingerprint();
            Assert.That(fpA.Fingerprint, Is.EqualTo(fpB.Fingerprint));
            Assert.That(fpA.Domain, Is.EqualTo(ModManifestFingerprintProvider.DefaultDomain));

            modsB[0].Version = "2.2";
            ContentFingerprintEntry fpC = new ModManifestFingerprintProvider(() => modsB).CaptureFingerprint();
            Assert.That(fpC.Fingerprint, Is.Not.EqualTo(fpA.Fingerprint));
        }
    }
}
#endif
