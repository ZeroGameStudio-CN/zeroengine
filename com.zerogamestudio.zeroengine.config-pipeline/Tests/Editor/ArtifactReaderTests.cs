using System;
using System.Text;
using NUnit.Framework;

namespace ZeroGameStudio.ConfigPipeline.Tests
{
    [Category("ZGS.ConfigPipeline.CoreContract")]
    public sealed class ArtifactReaderTests
    {
        private static readonly string SchemaHash = new string('1', 64);
        private static readonly byte[] Artifact = CanonicalJsonWriter.WriteUtf8(
            new ConfigObjectNode(new[] { new ConfigProperty("value", new ConfigIntegerNode(3)) }));

        private static byte[] Manifest(string scope)
        {
            string hash = ConfigHash.Sha256(Artifact);
            var manifest = new ConfigManifest(
                "sample", "zgs.sample", 1, "1.0.0", SchemaHash, hash, hash, hash, "sample.json", scope);
            return CanonicalJsonWriter.WriteUtf8(manifest.ToNode());
        }

        [Test]
        public void Read_RequiresMatchingContractHashAndCanonicalArtifact()
        {
            var expected = new ConfigArtifactContract("sample", "zgs.sample", 1, SchemaHash);
            byte[] bytes = Manifest("client");
            var reader = new ConfigArtifactReader();
            Assert.That(reader.Read(Artifact, bytes, expected).ConfigSetId, Is.EqualTo("sample"));

            byte[] tampered = Encoding.UTF8.GetBytes("{\"value\":3}\n");
            var error = Assert.Throws<ConfigArtifactException>(() => reader.Read(tampered, bytes, expected));
            Assert.That(error.Code, Is.EqualTo("CONFIG_ARTIFACTHASH_MISMATCH"));
        }

        [TestCase("shared")]
        [TestCase("server")]
        public void Read_ExistingClientCallRejectsOtherTargets(string actual)
        {
            var expected = new ConfigArtifactContract("sample", "zgs.sample", 1, SchemaHash);
            var error = Assert.Throws<ConfigArtifactException>(() =>
                new ConfigArtifactReader().Read(Artifact, Manifest(actual), expected));
            Assert.That(error.Code, Is.EqualTo("CONFIG_TARGET_SCOPE_MISMATCH"));
        }

        [Test]
        public void Read_OnlyAcceptsExactTarget(
            [Values("client", "server", "shared")] string expectedScope,
            [Values("client", "server", "shared")] string actualScope)
        {
            var reader = new ConfigArtifactReader();
            var expected = new ConfigArtifactContract("sample", "zgs.sample", 1, SchemaHash, expectedScope);
            byte[] bytes = Manifest(actualScope);
            if (actualScope == expectedScope)
            {
                var document = reader.Read(Artifact, bytes, expected, out var validated);
                Assert.That(validated.TargetScope, Is.EqualTo(expectedScope));
                Assert.That(document.ConfigSetId, Is.EqualTo("sample"));
                return;
            }

            var rejected = Assert.Throws<ConfigArtifactException>(() => reader.Read(Artifact, bytes, expected));
            Assert.That(rejected.Code, Is.EqualTo("CONFIG_TARGET_SCOPE_MISMATCH"));
        }

        [TestCase("")]
        [TestCase("Client")]
        [TestCase("client ")]
        [TestCase("other")]
        public void Scope_InvalidValuesFailAtBothBoundaries(string invalid)
        {
            Assert.Throws<ArgumentException>(() =>
                new ConfigArtifactContract("sample", "zgs.sample", 1, SchemaHash, invalid));
            Assert.Throws<ArgumentException>(() => new ConfigValidationContext(invalid));
            Assert.Throws<ArgumentException>(() => new ConfigWriteContext(invalid, "Generated"));
            byte[] malformed = Encoding.UTF8.GetBytes(
                Encoding.UTF8.GetString(Manifest("client")).Replace("\"client\"", "\"" + invalid + "\""));
            var expected = new ConfigArtifactContract("sample", "zgs.sample", 1, SchemaHash);
            var error = Assert.Throws<ConfigArtifactException>(() =>
                new ConfigArtifactReader().Read(Artifact, malformed, expected));
            Assert.That(error.Code, Is.EqualTo("CONFIG_MANIFEST_SCOPE_INVALID"));
        }

        [Test]
        public void Read_DoesNotInferScopeOrReturnMetadataOnFailure()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new ConfigArtifactContract("sample", "zgs.sample", 1, SchemaHash, null));
            var expected = new ConfigArtifactContract("sample", "zgs.sample", 1, SchemaHash, "client");
            var reader = new ConfigArtifactReader();
            var validated = ConfigManifest.Parse(Manifest("server"));
            var error = Assert.Throws<ConfigArtifactException>(() =>
                reader.Read(Array.Empty<byte>(), Manifest("server"), expected, out validated));
            Assert.That(error.Code, Is.EqualTo("CONFIG_TARGET_SCOPE_MISMATCH"));
            Assert.That(validated, Is.Null);
        }
    }
}
