using System.Linq;
using NUnit.Framework;
using ZeroEngine.Formula.Editor;

namespace ZeroEngine.Formula.Tests.Editor
{
    public sealed class FormulaReferenceIndexerTests
    {
        [Test]
        public void FindGuidReferences_ReturnsMatchingDocuments()
        {
            var documents = new[]
            {
                new FormulaReferenceTextDocument(
                    "Assets/Assets/_Data/Ability.asset",
                    "%YAML\n  m_FileID: 11400000, guid: abc123, type: 2"),
                new FormulaReferenceTextDocument(
                    "Assets/AddressableAssetsData/AssetGroups/Math.asset",
                    "m_Address: Assets/Assets/_Data/Math/Test.asset\nm_GUID: abc123"),
                new FormulaReferenceTextDocument(
                    "Assets/Assets/_Data/Other.asset",
                    "guid: def456"),
            };
            var options = new FormulaReferenceSearchOptions(
                new[] { "Assets/Assets/_Data", "Assets/AddressableAssetsData" },
                new[] { "Library", "Temp" });

            var references = FormulaReferenceIndexer
                .FindGuidReferences("abc123", documents, options)
                .ToArray();

            Assert.AreEqual(2, references.Length);
            Assert.AreEqual("Assets/Assets/_Data/Ability.asset", references[0].AssetPath);
            Assert.AreEqual("guid", references[0].ReferenceKind);
            Assert.AreEqual("abc123", references[0].FormulaGuid);
            Assert.AreEqual("Assets/AddressableAssetsData/AssetGroups/Math.asset", references[1].AssetPath);
        }

        [Test]
        public void FindGuidReferences_SkipsExcludedRoots()
        {
            var documents = new[]
            {
                new FormulaReferenceTextDocument(
                    "Library/PackageCache/com.example/Generated.asset",
                    "guid: abc123"),
                new FormulaReferenceTextDocument(
                    "Assets/Assets/_Data/Ability.asset",
                    "guid: abc123"),
            };
            var options = new FormulaReferenceSearchOptions(
                new[] { "Assets", "Library" },
                new[] { "Library" });

            var references = FormulaReferenceIndexer
                .FindGuidReferences("abc123", documents, options)
                .ToArray();

            Assert.AreEqual(1, references.Length);
            Assert.AreEqual("Assets/Assets/_Data/Ability.asset", references[0].AssetPath);
        }

        [Test]
        public void FindGuidReferences_IgnoresEmptyGuid()
        {
            var documents = new[]
            {
                new FormulaReferenceTextDocument(
                    "Assets/Assets/_Data/Ability.asset",
                    "guid: abc123"),
            };
            var options = new FormulaReferenceSearchOptions(
                new[] { "Assets" },
                new[] { "Library" });

            var references = FormulaReferenceIndexer
                .FindGuidReferences(" ", documents, options)
                .ToArray();

            Assert.AreEqual(0, references.Length);
        }

        [Test]
        public void FindGuidReferences_MatchesAllKnownGuidsInOneDocumentWithoutDuplicates()
        {
            const string firstGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            const string secondGuid = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
            var documents = new[]
            {
                new FormulaReferenceTextDocument(
                    "Assets/Data/Combined.asset",
                    $"{firstGuid}\n{secondGuid}\n{firstGuid}"),
            };

            var references = FormulaReferenceIndexer.FindGuidReferences(
                    new[] { firstGuid, secondGuid },
                    documents,
                    new FormulaReferenceSearchOptions(new[] { "Assets" }, null))
                .ToArray();

            Assert.AreEqual(2, references.Length);
            CollectionAssert.AreEquivalent(
                new[] { firstGuid, secondGuid },
                references.Select(reference => reference.FormulaGuid).ToArray());
        }

        [Test]
        public void FindKnownFormulaGuids_EnforcesHexBoundariesAndCaseInsensitivity()
        {
            const string targetGuid = "0123456789abcdef0123456789abcdef";
            var lookup = FormulaGuidLookup.Create(new[] { targetGuid });

            // Embedded inside a 33-hex run must NOT match (same semantics as lookaround regex).
            Assert.IsEmpty(FormulaReferenceIndexer.FindKnownFormulaGuids("a" + targetGuid, lookup));
            Assert.IsEmpty(FormulaReferenceIndexer.FindKnownFormulaGuids(targetGuid + "f", lookup));

            // Bounded by non-hex characters or string ends, case-insensitive, MUST match.
            CollectionAssert.AreEqual(
                new[] { targetGuid },
                FormulaReferenceIndexer.FindKnownFormulaGuids($"guid: {targetGuid.ToUpperInvariant()}, type: 2", lookup));
            CollectionAssert.AreEqual(
                new[] { targetGuid },
                FormulaReferenceIndexer.FindKnownFormulaGuids(targetGuid, lookup));
        }

        [Test]
        public void FindKnownFormulaGuidsInFile_CrossesChunkBoundarySkipsBinaryAndPreservesUtf16()
        {
            const string guidA = "11112222333344445555666677778888";
            const string guidB = "abcdef0123456789abcdef0123456789";
            var lookup = FormulaGuidLookup.Create(new[] { guidA, guidB });
            string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ze-formula-stream-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempDir);
            try
            {
                // Place guidA straddling the exact 64 KiB chunk boundary (offset 65520..65552) and guidB at EOF.
                string chunkFile = System.IO.Path.Combine(tempDir, "ChunkSpan.asset");
                string prefix = new string(' ', 65520);
                System.IO.File.WriteAllText(chunkFile, prefix + guidA + "\ntrailing:" + guidB, new System.Text.UTF8Encoding(false));
                CollectionAssert.AreEquivalent(
                    new[] { guidA, guidB },
                    FormulaReferenceIndexer.FindKnownFormulaGuidsInFile(chunkFile, lookup));

                // Binary file with NUL byte in header is skipped cleanly.
                string binaryFile = System.IO.Path.Combine(tempDir, "Binary.asset");
                byte[] bin = new byte[128];
                bin[4] = 0;
                System.Text.Encoding.ASCII.GetBytes(guidA).CopyTo(bin, 64);
                System.IO.File.WriteAllBytes(binaryFile, bin);
                Assert.IsEmpty(FormulaReferenceIndexer.FindKnownFormulaGuidsInFile(binaryFile, lookup));

                // UTF-16 BOM text file (contains NUL bytes in ASCII range) MUST still be scanned.
                string utf16File = System.IO.Path.Combine(tempDir, "Utf16.asset");
                System.IO.File.WriteAllText(utf16File, $"guid: {guidA}", System.Text.Encoding.Unicode);
                CollectionAssert.AreEquivalent(
                    new[] { guidA },
                    FormulaReferenceIndexer.FindKnownFormulaGuidsInFile(utf16File, lookup));
            }
            finally
            {
                if (System.IO.Directory.Exists(tempDir))
                    System.IO.Directory.Delete(tempDir, true);
            }
        }
    }
}
