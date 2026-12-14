using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Inspector.Tests
{
    public sealed class ConfigFormRecoveryTests
    {
        private string directory;
        private string path;
        private readonly byte[] original = { 1, 2, 3, 4, 0, 255 };
        private readonly byte[] saved = { 32, 64, 128 };
        private readonly byte[] later = { 9, 8, 7, 6 };

        [SetUp]
        public void Create()
        {
            directory = Path.Combine(Path.GetTempPath(), "ZE-Recovery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, "Trial.asset");
            File.WriteAllBytes(path, saved);
        }

        [TearDown]
        public void Remove() => Directory.Delete(directory, true);

        private string[] Copies => Directory.GetFiles(directory).Where(f => f != path).ToArray();

        [Test]
        public void TransientContentionRestoresExactOriginal()
        {
            int calls = 0;
            ConfigFormRecovery.Restore(path, original, saved, () => true, (source, target) =>
            {
                if (++calls < 3) throw new IOException("temporary contention");
                File.Replace(source, target, null);
            });
            Assert.AreEqual(3, calls);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.IsEmpty(Copies);
        }

        [Test]
        public void ReaderTemporarilyHoldsTheWindowsDestination()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                ConfigFormRecovery.Restore(path, original, saved, () => true);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
                return;
            }
            int calls = 0;
            bool contention = false;
            ConfigFormRecovery.Restore(path, original, saved, () => true, (from, to) =>
            {
                calls++;
                if (calls == 1)
                {
                    using var reader = File.Open(to, FileMode.Open, FileAccess.Read, FileShare.Read);
                    try { File.Replace(from, to, null); }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        contention = true;
                        throw;
                    }
                }
                else File.Replace(from, to, null);
            });
            Assert.IsTrue(contention, "The fixture must reproduce a real Windows file lock.");
            Assert.AreEqual(2, calls);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.IsEmpty(Copies);
        }

        [Test]
        public void FailedInitialReadCannotAuthorizeReplacingALaterVersion()
        {
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var error = Assert.Throws<IOException>(() => ConfigFormRecovery.ReadAfterSave(path));
                StringAssert.Contains("重新导入", error.Message);
                StringAssert.Contains("0x", error.Message);
            }
            File.WriteAllBytes(path, later);
            var conflict = Assert.Throws<IOException>(() => ConfigFormRecovery.Restore(path, original, null,
                () => true, (_, __) => Assert.Fail("Unknown writer")));
            StringAssert.Contains("缺少写入完成时的文件快照", conflict.Message);
            CollectionAssert.AreEqual(later, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(Copies.Single()));
        }

        [Test]
        public void ASecondWriterWinsEvenAfterTheFirstFailure()
        {
            int calls = 0;
            var error = Assert.Throws<IOException>(() => ConfigFormRecovery.Restore(path, original, saved, () => true, (_, target) =>
            {
                calls++;
                File.WriteAllBytes(target, later);
                throw new IOException("busy");
            }));
            Assert.AreEqual(1, calls);
            CollectionAssert.AreEqual(later, File.ReadAllBytes(path));
            var backup = Copies.Single();
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
            StringAssert.Contains(backup, error.Message);
        }

        [TestCase("moved")]
        [TestCase("missing")]
        [TestCase("other")]
        public void MissingOrReplacedTargetRetainsBackup(string state)
        {
            if (state == "missing") File.Delete(path);
            if (state == "other") File.WriteAllBytes(path, later);
            Assert.Throws<IOException>(() => ConfigFormRecovery.Restore(path, original, saved, () => state != "moved",
                (_, __) => Assert.Fail("Unsafe replace")));
            if (state == "missing") Assert.IsFalse(File.Exists(path));
            else CollectionAssert.AreEqual(state == "other" ? later : saved, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(Copies.Single()));
        }

        [Test]
        public void PermanentFailureLeavesOriginalAndDetails()
        {
            int calls = 0;
            var error = Assert.Throws<IOException>(() => ConfigFormRecovery.Restore(path, original, saved, () => true, (_, __) =>
            {
                calls++;
                throw new UnauthorizedAccessException("locked fixture");
            }));
            Assert.That(calls, Is.InRange(2, 6));
            StringAssert.Contains("UnauthorizedAccessException", error.Message);
            StringAssert.Contains("locked fixture", error.Message);
            CollectionAssert.AreEqual(saved, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(Copies.Single()));
        }

        [Test]
        public void LastAttemptCompletedBeforeReportingAnError()
        {
            int calls = 0;
            ConfigFormRecovery.Restore(path, original, saved, () => true, (from, to) =>
            {
                if (++calls == 6) File.Replace(from, to, null);
                throw new IOException("No response");
            });
            Assert.AreEqual(6, calls);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.IsEmpty(Copies);
        }

        [Test]
        public void ReadOnlyTargetRetainsOriginalCopyAndCause()
        {
            var previous = File.GetAttributes(path);
            try
            {
                File.SetAttributes(path, previous | FileAttributes.ReadOnly);
                var error = Assert.Throws<IOException>(() =>
                    ConfigFormRecovery.Restore(path, original, saved, () => true, (_, __) => Assert.Fail("Read-only")));
                StringAssert.Contains("UnauthorizedAccessException 0x", error.Message);
                CollectionAssert.AreEqual(saved, File.ReadAllBytes(path));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(Copies.Single()));
            }
            finally { File.SetAttributes(path, previous); }
        }

        [Test]
        public void NoOriginalMeansNoWrite()
        {
            Assert.Throws<ArgumentNullException>(() => ConfigFormRecovery.Restore(path, null, saved, () => true));
            CollectionAssert.AreEqual(saved, File.ReadAllBytes(path));
            Assert.IsEmpty(Copies);
        }

        [Test]
        public void AnAlreadyRestoredFileIsLeftUntouched()
        {
            File.WriteAllBytes(path, original);
            ConfigFormRecovery.Restore(path, original, saved, () => true, (_, __) => Assert.Fail("Repeated replace"));
            Assert.IsEmpty(Copies);
        }
    }
}
