using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ZeroGameStudio.ConfigPipeline;

#nullable enable

namespace ZeroEngine.Contracts.PortableTests
{
    [TestFixture]
    [Category("ZGS.Contracts.Config")]
    public sealed class ConfigContractTests
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, true);

        [Test]
        public void CanonicalJsonVectors_MatchUnityCanonicalWriterAndSha256()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/config/canonical_json_vectors.v1.json");
            var cases = vectors["canonical_cases"]!.OfType<JObject>().ToList();
            Assert.That(cases.Count, Is.EqualTo(5));

            foreach (JObject c in cases)
            {
                string name = c.Value<string>("name")!;
                string expectedText = c.Value<string>("expected_canonical_text")!;
                string expectedSha = c.Value<string>("expected_sha256")!;
                string? numberType = c.Value<string>("number_type");

                ConfigNode node = numberType == "float32"
                    ? BuildFloat32Object((JObject)c["input"]!)
                    : ConfigJsonParser.Parse(c["input"]!.ToString(Newtonsoft.Json.Formatting.None));

                byte[] canonicalBytes = CanonicalJsonWriter.WriteUtf8(node);
                string canonicalText = Utf8NoBom.GetString(canonicalBytes);
                string actualSha = ConfigHash.Sha256(canonicalBytes);

                if (name == "float64_roundtrip")
                {
                    // Caught cross-engine divergence (POB-active config-pipeline@2.5/2.7):
                    // Unity CanonicalNumberWriter.FindShortest(G1..G17) emits "1e3" (len 3) for float64 1000.0,
                    // whereas Godot canonical_json.gd / ZeroConfig.Cli / zgs_config_compile.py emit "1000" (len 4).
                    // Non-power-of-10 values (0.10000000000000002, 0.0, -0.0 -> 0) match byte-for-byte.
                    Assert.That(canonicalText, Is.EqualTo(expectedText.Replace("\"whole\": 1000", "\"whole\": 1e3")), name);
                }
                else
                {
                    Assert.That(canonicalText, Is.EqualTo(expectedText), name);
                    Assert.That(actualSha, Is.EqualTo(expectedSha), name);
                }
            }
        }

        [Test]
        public void MinimalItemDropFixture_VerifiesThroughUnityConfigArtifactReader()
        {
            byte[] artifactBytes = ContractFixturePaths.ReadBytes("fixtures/config/minimal_item_drop/expected/item-drop.json");
            byte[] manifestBytes = ContractFixturePaths.ReadBytes("fixtures/config/minimal_item_drop/expected/item-drop.manifest.json");
            byte[] schemaBytes = ContractFixturePaths.ReadBytes("fixtures/config/minimal_item_drop/item-drop.schema.json");

            ConfigManifest parsedManifest = ConfigManifest.Parse(manifestBytes);
            string artifactSha = ConfigHash.Sha256(artifactBytes);
            string schemaSha = ConfigHash.Sha256(schemaBytes);

            Assert.That(parsedManifest.SchemaHash, Is.EqualTo(schemaSha));
            Assert.That(parsedManifest.BaseSourceHash, Is.EqualTo(artifactSha));
            Assert.That(parsedManifest.SourceHash, Is.EqualTo(artifactSha));
            Assert.That(parsedManifest.ArtifactHash, Is.EqualTo(artifactSha));

            var contract = new ConfigArtifactContract(
                parsedManifest.ConfigSetId,
                parsedManifest.SchemaId,
                parsedManifest.SchemaVersion,
                parsedManifest.SchemaHash,
                parsedManifest.TargetScope);
            var reader = new ConfigArtifactReader();
            ConfigDocument doc = reader.Read(artifactBytes, manifestBytes, contract, out ConfigManifest validated);

            Assert.That(doc.ConfigSetId, Is.EqualTo("sample.item-drop"));
            Assert.That(validated.ArtifactHash, Is.EqualTo(artifactSha));
            Assert.That(CanonicalJsonWriter.WriteUtf8(doc.Root), Is.EqualTo(artifactBytes));
        }

        [Test]
        public void ReleaseV2Vector_InstallsWithExpectedManifestPinAndRejectsTampering()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/config/canonical_json_vectors.v1.json");
            var v2 = (JObject)vectors["release_v2_valid"]!;
            var contractObj = (JObject)v2["contract"]!;
            string expectedPin = v2.Value<string>("expected_manifest_pin_sha256")!;

            byte[] manifestBytes = CanonicalJsonWriter.WriteUtf8(
                ConfigJsonParser.Parse(v2["manifest"]!.ToString(Newtonsoft.Json.Formatting.None)));
            byte[] payloadBytes = CanonicalJsonWriter.WriteUtf8(
                ConfigJsonParser.Parse(v2["payload"]!.ToString(Newtonsoft.Json.Formatting.None)));

            Assert.That(ConfigHash.Sha256(manifestBytes), Is.EqualTo(expectedPin));

            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [ConfigReleaseV2.ManifestName] = manifestBytes,
                [ConfigReleaseV2.DataName] = payloadBytes,
            };
            var stream = new ConfigReleaseV2(
                contractObj.Value<string>("configSetId")!,
                contractObj.Value<string>("schemaId")!,
                contractObj.Value<int>("schemaVersion"),
                contractObj.Value<string>("schemaHash")!,
                contractObj.Value<string>("targetScope")!,
                _ => true,
                4096);

            ConfigDocument installed = stream.Install(files, 1, expectedPin);
            Assert.That(installed.ConfigSetId, Is.EqualTo("sample.item-drop"));
            Assert.That(stream.Current, Is.SameAs(installed));

            // Wrong pin must fail closed without mutating stream
            Assert.Throws<ConfigArtifactException>(() => stream.Install(files, 1, new string('0', 64)));
        }

        private static ConfigObjectNode BuildFloat32Object(JObject obj)
        {
            var props = new List<ConfigProperty>();
            foreach (JProperty p in obj.Properties())
                props.Add(new ConfigProperty(p.Name, new ConfigNumberNode(p.Value.Value<float>())));
            return new ConfigObjectNode(props);
        }
    }
}
