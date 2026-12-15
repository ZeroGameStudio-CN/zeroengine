using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ZeroEngine.Save;

namespace ZeroEngine.Persistence.Tests.Editor
{
    public class JsonSaveProviderTests
    {
        private string _directory;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), $"ZeroEngine_JsonSave_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, true);
        }

        [Test]
        public void ObjectDictionary_RoundTripsConcretePayloadTypes()
        {
            var provider = new JsonSaveProvider(_directory);
            string fileName = $"JsonSaveProviderTests_{Guid.NewGuid():N}.json";

            var source = new Dictionary<string, object>
            {
                ["GameData"] = new SampleSavePayload
                {
                    Gold = 620,
                    BuildVersion = "0.1.0-demo1",
                    BattleSpeed = 2f
                },
                ["Score"] = 42,
                ["PlayerName"] = "Tester"
            };

            provider.Save("SystemData", source, fileName);

            var loaded = new JsonSaveProvider(_directory).Load<Dictionary<string, object>>("SystemData", null, fileName);

            Assert.IsNotNull(loaded);
            Assert.IsInstanceOf<SampleSavePayload>(loaded["GameData"]);
            var payload = (SampleSavePayload)loaded["GameData"];
            Assert.AreEqual(620, payload.Gold);
            Assert.AreEqual("0.1.0-demo1", payload.BuildVersion);
            Assert.AreEqual(2f, payload.BattleSpeed);
            Assert.AreEqual(42, loaded["Score"]);
            Assert.AreEqual("Tester", loaded["PlayerName"]);
        }

        [Test]
        public void AliasFileNames_Es3AndJson_ShareSingleCanonicalCacheEntry()
        {
            var provider = new JsonSaveProvider(_directory);
            provider.Save("KeyA", "alpha", "Profile.es3");
            provider.Save("KeyB", "beta", "Profile.json");

            Assert.That(provider.Load("KeyA", string.Empty, "Profile.json"), Is.EqualTo("alpha"));
            Assert.That(provider.Load("KeyB", string.Empty, "Profile.es3"), Is.EqualTo("beta"));
            Assert.That(provider.Exists("KeyA", "Profile.json"), Is.True);
            Assert.That(provider.Exists("KeyB", "Profile.es3"), Is.True);
        }

        [Test]
        public void Save_RotatesValidBackup_AndCorruptPrimaryQuarantinesAndRecoversWithoutOverwritingBackup()
        {
            var provider = new JsonSaveProvider(_directory);
            const string file = "settings.json";
            string primaryPath = Path.Combine(_directory, file);
            string backupPath = primaryPath + JsonSaveProvider.BackupSuffix;

            Assert.That(provider.TrySave("Volume", 75, file, out _), Is.True);
            Assert.That(provider.TrySave("Volume", 90, file, out _), Is.True);
            Assert.That(File.Exists(backupPath), Is.True);
            byte[] validBackupBytes = File.ReadAllBytes(backupPath);

            // Corrupt primary file.
            File.WriteAllText(primaryPath, "{ not valid json");
            LogAssert.Expect(LogType.Error, new Regex("Corrupt JSON save detected"));

            // Reader must quarantine corrupt primary and recover last valid backup (Volume = 75).
            var reader = new JsonSaveProvider(_directory);
            Assert.That(reader.TryLoad("Volume", -1, file, out int recoveredVolume, out _), Is.True);
            Assert.That(recoveredVolume, Is.EqualTo(75));
            Assert.That(Directory.GetFiles(_directory, "settings.json.quarantine.corrupt.*"), Is.Not.Empty);

            // Subsequent write on recovered state must NOT rotate the corrupt primary onto .ze-bak!
            Assert.That(reader.TrySave("Volume", 80, file, out _), Is.True);
            CollectionAssert.AreEqual(validBackupBytes, File.ReadAllBytes(backupPath));
            Assert.That(new JsonSaveProvider(_directory).Load("Volume", -1, file), Is.EqualTo(80));
        }

        [Test]
        public void Load_RejectsEmptyObjectJsonAsCorrupt_WhileAcceptingValidEmptyEntriesArray()
        {
            const string file = "strict.json";
            string primaryPath = Path.Combine(_directory, file);
            string backupPath = primaryPath + JsonSaveProvider.BackupSuffix;

            var seed = new JsonSaveProvider(_directory);
            seed.Save("SavedKey", "good", file);
            seed.Save("SavedKey", "newer", file);
            Assert.That(File.Exists(backupPath), Is.True);

            // "{}" lacks the top-level "entries" array and must be treated as corrupt, recovering from .ze-bak.
            File.WriteAllText(primaryPath, "{}");
            LogAssert.Expect(LogType.Error, new Regex("Corrupt JSON save detected"));

            var reader = new JsonSaveProvider(_directory);
            Assert.That(reader.Load("SavedKey", "missing", file), Is.EqualTo("good"));

            // Explicit valid empty entries array {"entries":[]} is valid (not corrupt).
            string emptyFile = Path.Combine(_directory, "empty_valid.json");
            File.WriteAllText(emptyFile, "{\"entries\":[]}");
            Assert.That(reader.TryLoad("MissingKey", "fallback", "empty_valid.json", out string val, out string err), Is.True, err);
            Assert.That(val, Is.EqualTo("fallback"));
            Assert.That(Directory.GetFiles(_directory, "empty_valid.json.quarantine.*"), Is.Empty);
        }

        [Test]
        public void TransientReadLock_DoesNotCacheEmptyDictOrClobberLiveOnNextSave()
        {
            if (Path.DirectorySeparatorChar != '\\')
                Assert.Ignore("Exclusive FileShare.None lock simulation applies on Windows.");

            const string file = "locked_save.json";
            string primaryPath = Path.Combine(_directory, file);
            var writer = new JsonSaveProvider(_directory);
            writer.Save("Gold", 999, file);

            var reader = new JsonSaveProvider(_directory);
            using (new FileStream(primaryPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                LogAssert.Expect(LogType.Error, new Regex("Transient I/O error"));
                Assert.That(reader.TryLoad("Gold", -1, file, out int lockedVal, out string loadErr), Is.False);
                Assert.That(lockedVal, Is.EqualTo(-1));
                Assert.That(loadErr, Is.Not.Null);

                LogAssert.Expect(LogType.Error, new Regex("Transient I/O error"));
                Assert.That(reader.TrySave("OtherKey", "should-not-clobber", file, out string saveErr), Is.False);
                Assert.That(saveErr, Is.Not.Null);
            }

            // Once unlocked, original Gold=999 must still be intact and readable without stale empty cache.
            Assert.That(reader.TryLoad("Gold", -1, file, out int restored, out string err), Is.True, err);
            Assert.That(restored, Is.EqualTo(999));
            Assert.That(reader.Exists("OtherKey", file), Is.False);
        }

        [Test]
        public void DeleteFile_RemovesBothPrimaryAndBackup_PreventingResurrection()
        {
            const string file = "deletable.json";
            string primaryPath = Path.Combine(_directory, file);
            string backupPath = primaryPath + JsonSaveProvider.BackupSuffix;

            var provider = new JsonSaveProvider(_directory);
            provider.Save("Key", "v1", file);
            provider.Save("Key", "v2", file);
            Assert.That(File.Exists(primaryPath), Is.True);
            Assert.That(File.Exists(backupPath), Is.True);

            Assert.That(provider.TryDeleteFile(file, out string err), Is.True, err);
            Assert.That(File.Exists(primaryPath), Is.False);
            Assert.That(File.Exists(backupPath), Is.False);

            // Re-loading from a fresh provider must NOT resurrect v1 from .ze-bak.
            var fresh = new JsonSaveProvider(_directory);
            Assert.That(fresh.Exists("Key", file), Is.False);
            Assert.That(fresh.Load("Key", "gone", file), Is.EqualTo("gone"));
        }

        [Test]
        public void MultiInstance_RefreshesCacheWhenAnotherInstanceUpdatesDisk()
        {
            const string file = "shared.json";
            var a = new JsonSaveProvider(_directory);
            var b = new JsonSaveProvider(_directory);

            a.Save("Counter", 1, file);
            Assert.That(b.Load("Counter", 0, file), Is.EqualTo(1));

            a.Save("Counter", 123456, file);
            Assert.That(b.Load("Counter", 0, file), Is.EqualTo(123456));
        }

        [Test]
        public void ConcurrentMultiInstance_DifferentKeys_DoNotLoseUpdates()
        {
            const string file = "concurrent.json";
            var a = new JsonSaveProvider(_directory);
            var b = new JsonSaveProvider(_directory);
            Assert.That(a.TrySave("Seed", "ok", file, out string seedErr), Is.True, seedErr);

            // Warm both instances to same baseline before parallel mutation.
            Assert.That(a.Load("Seed", "", file), Is.EqualTo("ok"));
            Assert.That(b.Load("Seed", "", file), Is.EqualTo("ok"));

            const int iterations = 15;
            var taskA = System.Threading.Tasks.Task.Run(() =>
            {
                for (int i = 0; i < iterations; i++)
                    Assert.That(a.TrySave("KeyA_" + i, i, file, out string err), Is.True, err);
            });
            var taskB = System.Threading.Tasks.Task.Run(() =>
            {
                for (int i = 0; i < iterations; i++)
                    Assert.That(b.TrySave("KeyB_" + i, i, file, out string err), Is.True, err);
            });
            System.Threading.Tasks.Task.WaitAll(taskA, taskB);

            var verifier = new JsonSaveProvider(_directory);
            for (int i = 0; i < iterations; i++)
            {
                Assert.That(verifier.Load("KeyA_" + i, -1, file), Is.EqualTo(i));
                Assert.That(verifier.Load("KeyB_" + i, -1, file), Is.EqualTo(i));
            }
        }

        [Test]
        public void CorruptPrimary_WithoutValidBackup_FailsClosedAndRefusesSilentOverwrite()
        {
            const string file = "corrupt_no_backup.json";
            string primaryPath = Path.Combine(_directory, file);
            File.WriteAllText(primaryPath, "{ broken json");

            var provider = new JsonSaveProvider(_directory);
            LogAssert.Expect(LogType.Error, new Regex("Corrupt JSON save detected"));
            LogAssert.Expect(LogType.Error, new Regex("refusing silent reset"));
            Assert.That(provider.TryLoad("Key", "default", file, out string loaded, out string loadErr), Is.False);
            Assert.That(loaded, Is.EqualTo("default"));
            Assert.That(loadErr, Does.Contain("refusing silent reset"));
            Assert.That(Directory.GetFiles(_directory, "corrupt_no_backup.json.quarantine.corrupt.*"), Is.Not.Empty);

            // Subsequent Save must also fail closed rather than resetting the corrupt primary with 1 key.
            LogAssert.Expect(LogType.Error, new Regex("refusing silent reset"));
            Assert.That(provider.TrySave("NewKey", "val", file, out string saveErr), Is.False);
            Assert.That(saveErr, Does.Contain("refusing silent reset"));
            Assert.That(File.ReadAllText(primaryPath), Is.EqualTo("{ broken json"));
        }

        [Test]
        public void ReservedDerivedFileName_IsRejected()
        {
            var provider = new JsonSaveProvider(_directory);
            Assert.That(provider.TrySave("K", "V", "profile.json.ze-bak", out string err), Is.False);
            Assert.That(err, Does.Contain("reserved internal suffix"));
            Assert.That(provider.TryDeleteFile("profile.json.ze-bak", out string delErr), Is.False);
            Assert.That(delErr, Does.Contain("reserved internal suffix"));
        }

        [Serializable]
        private class SampleSavePayload
        {
            public int Gold;
            public string BuildVersion;
            public float BattleSpeed;
        }
    }
}
