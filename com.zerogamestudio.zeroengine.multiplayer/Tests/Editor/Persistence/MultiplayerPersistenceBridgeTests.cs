#if ZE_MULTIPLAYER_HAS_PERSISTENCE
using System;
using System.IO;
using System.Text;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Persistence;
using ZeroEngine.Multiplayer.Recovery;

namespace ZeroEngine.Multiplayer.Tests.Persistence
{
    public sealed class MultiplayerPersistenceBridgeTests
    {
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "ze-mp-persist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        [Test]
        public void AtomicCheckpointEnvelopeStore_SavesReadsAndRejectsStaleEpochOrSequence()
        {
            string stem = Path.Combine(_tempDir, "coop-checkpoint");
            var store = new AtomicCheckpointEnvelopeStore<string>(stem, expectedSchemaVersion: 1, Encode, Decode);

            Assert.That(store.Read().Status, Is.EqualTo(CheckpointStoreStatus.Missing));

            var env1 = new CheckpointEnvelope<string>(1, new SessionId("sess-a"), 1u, 10ul, "fp1", "2026-12-19T00:00:00Z", "room-1");
            CheckpointStoreResult<string> w1 = store.SaveAtomic(env1);
            Assert.That(w1.Succeeded, Is.True);

            CheckpointStoreResult<string> r1 = store.Read();
            Assert.That(r1.Succeeded, Is.True);
            Assert.That(r1.Envelope.Payload, Is.EqualTo("room-1"));

            // Stale sequence for same session must be rejected.
            var stale = new CheckpointEnvelope<string>(1, new SessionId("sess-a"), 1u, 9ul, "fp1", "2026-12-19T00:00:01Z", "stale");
            CheckpointStoreResult<string> ws = store.SaveAtomic(stale);
            Assert.That(ws.Succeeded, Is.False);
            Assert.That(ws.Status, Is.EqualTo(CheckpointStoreStatus.RejectedStaleSequence));

            // Newer sequence succeeds.
            var newer = new CheckpointEnvelope<string>(1, new SessionId("sess-a"), 1u, 11ul, "fp1", "2026-12-19T00:00:02Z", "room-2");
            Assert.That(store.SaveAtomic(newer).Succeeded, Is.True);
            Assert.That(store.Read().Envelope.Payload, Is.EqualTo("room-2"));
        }

        private static byte[] Encode(CheckpointEnvelope<string> env)
        {
            string line = $"{env.SchemaVersion}|{env.SessionId.Value}|{env.StateEpoch}|{env.CheckpointSequence}|{env.ContentFingerprint}|{env.SavedUtcIso8601}|{env.Payload}";
            return Encoding.UTF8.GetBytes(line);
        }

        private static bool Decode(Stream stream, out CheckpointEnvelope<string> env, out CheckpointStoreStatus status, out string diag)
        {
            env = null;
            diag = string.Empty;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            string[] parts = reader.ReadToEnd().Split('|');
            if (parts.Length != 7 || !int.TryParse(parts[0], out int ver) || !uint.TryParse(parts[2], out uint epoch) || !ulong.TryParse(parts[3], out ulong seq))
            {
                status = CheckpointStoreStatus.Corrupt;
                diag = "bad_format";
                return false;
            }

            env = new CheckpointEnvelope<string>(ver, new SessionId(parts[1]), epoch, seq, parts[4], parts[5], parts[6]);
            status = CheckpointStoreStatus.Valid;
            return true;
        }
    }
}
#endif
