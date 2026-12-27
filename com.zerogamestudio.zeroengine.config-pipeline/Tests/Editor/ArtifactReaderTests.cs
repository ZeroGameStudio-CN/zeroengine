using System;
using System.Collections.Generic;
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

        private static Dictionary<string, byte[]> Release(int generation, string scope = "client", int? dataGeneration = null)
        {
            var data = ConfigJsonParser.Parse(Artifact);
            byte[] payload = CanonicalJsonWriter.WriteUtf8(new ConfigObjectNode(new[]
            {
                new ConfigProperty("generation", new ConfigIntegerNode(dataGeneration ?? generation)),
                new ConfigProperty("data", data)
            }));
            var header = new ConfigObjectNode(new[]
            {
                new ConfigProperty("formatVersion", new ConfigIntegerNode(2)),
                new ConfigProperty("generation", new ConfigIntegerNode(generation)),
                new ConfigProperty("configSetId", new ConfigStringNode("sample")),
                new ConfigProperty("schemaId", new ConfigStringNode("zgs.sample")),
                new ConfigProperty("schemaVersion", new ConfigIntegerNode(1)),
                new ConfigProperty("schemaHash", new ConfigStringNode(SchemaHash)),
                new ConfigProperty("targetScope", new ConfigStringNode(scope)),
                new ConfigProperty("sourceHash", new ConfigStringNode(ConfigHash.Sha256(Artifact))),
                new ConfigProperty("artifactPath", new ConfigStringNode(ConfigReleaseV2.DataName)),
                new ConfigProperty("artifactHash", new ConfigStringNode(ConfigHash.Sha256(payload)))
            });
            return new Dictionary<string, byte[]>
            {
                [ConfigReleaseV2.ManifestName] = CanonicalJsonWriter.WriteUtf8(header),
                [ConfigReleaseV2.DataName] = payload
            };
        }

        private static string Pin(Dictionary<string, byte[]> candidate) =>
            ConfigHash.Sha256(candidate[ConfigReleaseV2.ManifestName]);

        private static ConfigReleaseV2 Stream(Func<ConfigDocument, bool> validate, int cap = 4096) =>
            new("sample", "zgs.sample", 1, SchemaHash, "client", validate, cap);

        [Test]
        public void ReleaseV2_RequiresTrustedPinAndExactMembers_WithNoLegacyFallback()
        {
            var stream = Stream(_ => true);
            var files = Release(1);
            var manifest = files[ConfigReleaseV2.ManifestName];
            Assert.Throws<FormatException>(() => ConfigManifest.Parse(manifest));
            Assert.Throws<ConfigArtifactException>(() => stream.Install(files, 1, SchemaHash));
            Assert.Throws<ConfigArtifactException>(() => Stream(_ => true, manifest.Length +
                files[ConfigReleaseV2.DataName].Length - 1).Install(files, 1, Pin(files)));
            files["extra.json"] = Artifact;
            Assert.Throws<ConfigArtifactException>(() => stream.Install(files, 1, Pin(files)));
            Assert.That(stream.Current, Is.Null);
        }

        [Test]
        public void ReleaseV2_RejectsWrongScopeMixedGenerationsAndStaleUpdates()
        {
            var stream = Stream(doc => doc.Root.Properties.Count == 1);
            var first = Release(1);
            var original = stream.Install(first, 1, Pin(first));
            foreach (var candidate in new[] { Release(2, "shared"), Release(2, "server"), Release(2, dataGeneration: 1) })
            {
                Assert.Throws<ConfigArtifactException>(() => stream.Install(candidate, 2, Pin(candidate)));
                Assert.That(stream.Current, Is.SameAs(original));
            }
            var second = Release(2);
            var current = stream.Install(second, 2, Pin(second));
            Assert.Throws<ConfigArtifactException>(() => stream.Install(first, 1, Pin(first)));
            Assert.That(stream.Current, Is.SameAs(current));
            Assert.That(CanonicalJsonWriter.WriteUtf8(original.Root), Is.EqualTo(Artifact));
        }

        [Test]
        public void ReleaseV2_RechecksGenerationAfterConcurrentValidation()
        {
            ConfigReleaseV2 stream = null;
            var newer = Release(2);
            bool racing = true;
            stream = Stream(_ =>
            {
                if (!racing) return true;
                racing = false;
                stream.Install(newer, 2, Pin(newer));
                return true;
            });
            var older = Release(1);
            var error = Assert.Throws<ConfigArtifactException>(() => stream.Install(older, 1, Pin(older)));
            Assert.That(error.Code, Is.EqualTo("CONFIG_RELEASE_STALE"));
            Assert.That(stream.Current, Is.Not.Null);
        }

        [Test]
        public void ReleaseV2_FailedOrCancelledValidationPreservesOriginal()
        {
            bool cancel = false, accept = true;
            var stream = Stream(_ => cancel ? throw new OperationCanceledException() : accept);
            var first = Release(1);
            var loaded = stream.Install(first, 1, Pin(first));
            var next = Release(2);
            accept = false;
            Assert.Throws<ConfigArtifactException>(() => stream.Install(next, 2, Pin(next)));
            cancel = true;
            Assert.Throws<OperationCanceledException>(() => stream.Install(next, 2, Pin(next)));
            Assert.That(stream.Current, Is.SameAs(loaded));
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
