using NUnit.Framework;

namespace ZeroEngine.Multiplayer.Recovery.Tests
{
    public sealed class RecoverySnapshotTests
    {
        [Test]
        public void OutOfOrderChunksRebuildTheOriginalOwnedBytes()
        {
            var id = new RecoverySnapshotId("snap");
            byte[] input = { 10, 20, 30, 40, 50 };
            var package = RecoverySnapshotPackage.Create(new SessionId("run"), 7, id, "member", 5, 1, 0, input, 2);
            input[0] = 99;
            var assembler = new RecoverySnapshotAssembler(package.Manifest);

            Assert.That(package.Manifest.SeatIndex, Is.EqualTo(5));
            Assert.That(assembler.TryAddChunk(package.Chunks[2], out _), Is.True);
            Assert.That(assembler.TryAddChunk(package.Chunks[0], out _), Is.True);
            Assert.That(assembler.TryAddChunk(package.Chunks[0], out _), Is.True);
            Assert.That(assembler.TryBuild(out _, out var incomplete), Is.False);
            Assert.That(incomplete, Is.EqualTo(RecoverySnapshotAssemblyError.Incomplete));
            Assert.That(assembler.TryAddChunk(package.Chunks[1], out _), Is.True);
            Assert.That(assembler.TryBuild(out var restored, out _), Is.True);
            Assert.That(restored, Is.EqualTo(new byte[] { 10, 20, 30, 40, 50 }));
        }

        [Test]
        public void AnotherSnapshotIsIgnoredAndConflictingDuplicatesDiscardThisSnapshot()
        {
            var id = new RecoverySnapshotId("snap");
            var package = RecoverySnapshotPackage.Create(new SessionId("run"), 7, id, "member", 1, 1, 0,
                new byte[] { 10, 20 }, 1);
            var assembler = new RecoverySnapshotAssembler(package.Manifest);

            Assert.That(assembler.TryAddChunk(new RecoverySnapshotChunk(new RecoverySnapshotId("other"), 0,
                new byte[] { 10 }), out var wrong), Is.False);
            Assert.That(wrong, Is.EqualTo(RecoverySnapshotAssemblyError.WrongSnapshot));
            Assert.That(assembler.TryAddChunk(package.Chunks[0], out _), Is.True);
            Assert.That(assembler.TryAddChunk(new RecoverySnapshotChunk(id, 0, new byte[] { 99 }),
                out var conflict), Is.False);
            Assert.That(conflict, Is.EqualTo(RecoverySnapshotAssemblyError.ConflictingDuplicate));
            Assert.That(assembler.TryAddChunk(package.Chunks[1], out var discarded), Is.False);
            Assert.That(discarded, Is.EqualTo(RecoverySnapshotAssemblyError.Discarded));
        }

        [Test]
        public void ChecksumFailureDiscardsTheCompletedSnapshot()
        {
            var id = new RecoverySnapshotId("snap");
            var package = RecoverySnapshotPackage.Create(new SessionId("run"), 7, id, "member", 1, 1, 0,
                new byte[] { 10, 20 }, 2);
            var assembler = new RecoverySnapshotAssembler(package.Manifest);
            Assert.That(assembler.TryAddChunk(new RecoverySnapshotChunk(id, 0, new byte[] { 12, 20 }), out _), Is.True);
            Assert.That(assembler.TryBuild(out var payload, out var mismatch), Is.False);
            Assert.That(payload, Is.Null);
            Assert.That(mismatch, Is.EqualTo(RecoverySnapshotAssemblyError.ChecksumMismatch));
            Assert.That(assembler.TryBuild(out _, out var discarded), Is.False);
            Assert.That(discarded, Is.EqualTo(RecoverySnapshotAssemblyError.Discarded));
        }
    }
}
