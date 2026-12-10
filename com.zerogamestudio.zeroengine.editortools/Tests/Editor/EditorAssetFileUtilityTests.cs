using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using ZeroEngine.EditorTools;

namespace ZeroEngine.EditorTools.Tests
{
    [TestFixture]
    public sealed class EditorAssetFileUtilityTests
    {
        [Test]
        public void NormalizeAssetPath_ReplacesBackslashesAndHandlesWhitespace()
        {
            Assert.That(EditorAssetFileUtility.NormalizeAssetPath(@"Assets\Data\Test.asset"), Is.EqualTo("Assets/Data/Test.asset"));
            Assert.That(EditorAssetFileUtility.NormalizeAssetPath(null), Is.EqualTo(string.Empty));
            Assert.That(EditorAssetFileUtility.NormalizeAssetPath("   "), Is.EqualTo(string.Empty));
        }

        [Test]
        public void ToFullProjectPath_ResolvesUnderExplicitRoot()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "ze-editortools-root-" + Guid.NewGuid().ToString("N"));
            string full = EditorAssetFileUtility.ToFullProjectPath("Assets/Scripts/Test.cs", tempRoot);
            Assert.That(full, Is.EqualTo(Path.GetFullPath(Path.Combine(tempRoot, "Assets", "Scripts", "Test.cs"))));
        }

        [Test]
        public void ComputeSha256_ProducesCanonicalLowercaseHexForBytesStringAndFile()
        {
            const string expectedHello = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
            Assert.That(EditorAssetFileUtility.ComputeUtf8Sha256("hello"), Is.EqualTo(expectedHello));
            Assert.That(EditorAssetFileUtility.ComputeBytesSha256(Encoding.UTF8.GetBytes("hello")), Is.EqualTo(expectedHello));

            string tempFile = Path.Combine(Path.GetTempPath(), "ze-sha-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                File.WriteAllText(tempFile, "hello", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                Assert.That(EditorAssetFileUtility.ComputeFileSha256(tempFile), Is.EqualTo(expectedHello));
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
        }
    }
}
