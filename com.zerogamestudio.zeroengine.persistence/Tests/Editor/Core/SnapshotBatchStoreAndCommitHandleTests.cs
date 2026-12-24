using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class SnapshotBatchStoreAndCommitHandleTests
    {
        private string _directory;
        private string _primaryPath;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "ZE-SnapBatch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            _primaryPath = Path.Combine(_directory, "Global.kv");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }

        private sealed class KvCodec : ISnapshotDocumentCodec<IReadOnlyDictionary<string, string>, Dictionary<string, string>>
        {
            public int ParseCount;
            public int WriteCount;
            public Func<Dictionary<string, string>, bool> RejectCandidatePredicate;
            public bool FailFinalValidation;

            public bool TryParseView(string filePath, out IReadOnlyDictionary<string, string> view, out string diagnostic, out Exception cause)
            {
                ParseCount++;
                diagnostic = null;
                cause = null;
                view = null;
                try
                {
                    var dict = ParseDictionary(filePath);
                    if (dict == null)
                    {
                        diagnostic = "Malformed key-value document.";
                        return false;
                    }
                    view = dict;
                    return true;
                }
                catch (Exception ex)
                {
                    cause = ex;
                    diagnostic = ex.Message;
                    return false;
                }
            }

            public bool TryBeginEdit(string baseFilePathOrNull, bool baseExists, out Dictionary<string, string> editSession, out string diagnostic, out Exception cause)
            {
                diagnostic = null;
                cause = null;
                if (!baseExists)
                {
                    editSession = new Dictionary<string, string>(StringComparer.Ordinal);
                    return true;
                }

                try
                {
                    editSession = ParseDictionary(baseFilePathOrNull);
                    if (editSession == null)
                    {
                        diagnostic = "Malformed base document.";
                        return false;
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    editSession = null;
                    cause = ex;
                    diagnostic = ex.Message;
                    return false;
                }
            }

            public bool TryWriteCandidate(Dictionary<string, string> editSession, string candidatePath, out bool hasChanges, out string diagnostic, out Exception cause)
            {
                diagnostic = null;
                cause = null;
                hasChanges = true;
                if (editSession.Remove("__NO_CHANGE__"))
                {
                    hasChanges = false;
                    return true;
                }

                WriteCount++;
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("KV1");
                    foreach (var kv in editSession.OrderBy(p => p.Key, StringComparer.Ordinal))
                        sb.Append(kv.Key).Append('=').AppendLine(kv.Value);
                    VerifiedFileIO.WriteDurable(candidatePath, Encoding.UTF8.GetBytes(sb.ToString()), FileMode.CreateNew);
                    return true;
                }
                catch (Exception ex)
                {
                    cause = ex;
                    diagnostic = ex.Message;
                    return false;
                }
            }

            public bool ValidateCandidate(string candidatePath, string baseFilePathOrNull, bool baseExists, out string diagnostic)
            {
                diagnostic = null;
                var parsed = ParseDictionary(candidatePath);
                if (parsed == null)
                {
                    diagnostic = "Candidate unreadable.";
                    return false;
                }
                if (RejectCandidatePredicate != null && RejectCandidatePredicate(parsed))
                {
                    diagnostic = "Candidate rejected by policy.";
                    return false;
                }
                return true;
            }

            public bool ValidateFinal(string primaryPath, out string diagnostic)
            {
                if (FailFinalValidation)
                {
                    diagnostic = "Injected final validation failure.";
                    return false;
                }
                diagnostic = null;
                return ParseDictionary(primaryPath) != null;
            }

            private static Dictionary<string, string> ParseDictionary(string path)
            {
                string[] lines = File.ReadAllLines(VerifiedFileIO.ToFileAccessPath(path), Encoding.UTF8);
                if (lines.Length == 0 || lines[0] != "KV1")
                    return null;
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = 1; i < lines.Length; i++)
                {
                    if (string.IsNullOrEmpty(lines[i])) continue;
                    int eq = lines[i].IndexOf('=');
                    if (eq <= 0) return null;
                    map[lines[i].Substring(0, eq)] = lines[i].Substring(eq + 1);
                }
                return map;
            }
        }

        [Test]
        public void SingleSnapshotReadParsesOnceAndBatchCommitWritesMultipleKeysAtomically()
        {
            var codec = new KvCodec();
            var store = new SnapshotBatchStore<IReadOnlyDictionary<string, string>, Dictionary<string, string>>(_primaryPath, codec);

            var initial = store.Read(v => v.Count);
            Assert.That(initial.Status, Is.EqualTo(SnapshotReadStatus.MissingClean));
            Assert.That(initial.Revision.Kind, Is.EqualTo(SnapshotRevisionKind.MissingClean));

            var firstCommit = store.Commit(initial.Revision, edit =>
            {
                edit["HintCount"] = "1";
                edit["HintShown"] = "true";
                edit["UnknownLegacyKey"] = "keep-me";
            });
            Assert.That(firstCommit.Status, Is.EqualTo(SnapshotPublishStatus.Committed));
            Assert.That(codec.WriteCount, Is.EqualTo(1));

            codec.ParseCount = 0;
            var projected = store.Read(view => (view["HintCount"], view["HintShown"], view["UnknownLegacyKey"]));
            Assert.That(projected.Status, Is.EqualTo(SnapshotReadStatus.Present));
            Assert.That(codec.ParseCount, Is.EqualTo(1), "Single snapshot read must parse the file exactly once.");
            Assert.That(projected.Value, Is.EqualTo(("1", "true", "keep-me")));
            Assert.That(projected.Revision, Is.EqualTo(firstCommit.Revision));

            var noChange = store.Commit(projected.Revision, edit => edit["__NO_CHANGE__"] = "1");
            Assert.That(noChange.Status, Is.EqualTo(SnapshotPublishStatus.NoChange));
            Assert.That(codec.WriteCount, Is.EqualTo(1));
        }

        [Test]
        public void ConditionalCasDetectsConflictWhileAnyPerformsUnconditionalReplaceAndCreatesBackup()
        {
            var codec = new KvCodec();
            var store = new SnapshotBatchStore<IReadOnlyDictionary<string, string>, Dictionary<string, string>>(_primaryPath, codec);

            var r1 = store.Commit(SnapshotRevision.Missing(_primaryPath), edit => edit["A"] = "1");
            Assert.That(r1.Status, Is.EqualTo(SnapshotPublishStatus.Committed));

            var r2 = store.Commit(r1.Revision, edit => edit["A"] = "2");
            Assert.That(r2.Status, Is.EqualTo(SnapshotPublishStatus.Committed));
            Assert.That(File.Exists(store.BackupPath), Is.True);

            var stale = store.Commit(r1.Revision, edit => edit["A"] = "stale");
            Assert.That(stale.Status, Is.EqualTo(SnapshotPublishStatus.Conflict));
            Assert.That(stale.Revision, Is.EqualTo(r2.Revision));

            var unconditional = store.Commit(SnapshotRevision.Any, edit => edit["B"] = "3");
            Assert.That(unconditional.Status, Is.EqualTo(SnapshotPublishStatus.Committed));

            var read = store.Read(v => (v["A"], v["B"]));
            Assert.That(read.Value, Is.EqualTo(("2", "3")));
        }

        [Test]
        public void MissingWithPriorHistoryAndCorruptPrimaryFailClosedOnWriteWithOptionalReadOnlyBackupFallback()
        {
            var codec = new KvCodec();
            var store = new SnapshotBatchStore<IReadOnlyDictionary<string, string>, Dictionary<string, string>>(
                _primaryPath,
                codec,
                new SnapshotBatchStoreOptions
                {
                    TrackPublishedHistoryInLockFile = true,
                    AllowReadOnlyBackupFallback = true
                });

            Assert.That(store.Commit(SnapshotRevision.Any, e => e["Lang"] = "zh").Status, Is.EqualTo(SnapshotPublishStatus.Committed));
            Assert.That(store.Commit(SnapshotRevision.Any, e => e["Lang"] = "en").Status, Is.EqualTo(SnapshotPublishStatus.Committed));

            // Delete primary while writer lock retains published history -> MissingWithPriorEvidence
            File.Delete(_primaryPath);
            var readMissing = store.Read(v => v["Lang"]);
            Assert.That(readMissing.Status, Is.EqualTo(SnapshotReadStatus.MissingWithPriorEvidence));
            Assert.That(readMissing.UsedVerifiedBackup, Is.True);
            Assert.That(readMissing.Value, Is.EqualTo("zh"));
            Assert.That(store.Commit(SnapshotRevision.Any, e => e["Lang"] = "overwrite").Status, Is.EqualTo(SnapshotPublishStatus.ReadOnly));
            Assert.That(File.Exists(_primaryPath), Is.False);

            // Corrupt primary -> ReadOnly on write, verified backup still readable
            File.WriteAllText(_primaryPath, "CORRUPT_GARBAGE");
            var readCorrupt = store.Read(v => v["Lang"]);
            Assert.That(readCorrupt.Status, Is.EqualTo(SnapshotReadStatus.Corrupt));
            Assert.That(readCorrupt.UsedVerifiedBackup, Is.True);
            Assert.That(readCorrupt.Value, Is.EqualTo("zh"));
            Assert.That(store.Commit(SnapshotRevision.Any, e => e["Lang"] = "overwrite").Status, Is.EqualTo(SnapshotPublishStatus.ReadOnly));
            Assert.That(File.ReadAllText(_primaryPath), Is.EqualTo("CORRUPT_GARBAGE"));
        }

        [Test]
        public void RecursiveWriteAndRejectedCandidatePreservePrimaryAndCleanTempFiles()
        {
            var codec = new KvCodec();
            var store = new SnapshotBatchStore<IReadOnlyDictionary<string, string>, Dictionary<string, string>>(_primaryPath, codec);
            Assert.That(store.Commit(SnapshotRevision.Any, e => e["V"] = "1").Status, Is.EqualTo(SnapshotPublishStatus.Committed));

            SnapshotPublishStatus nestedStatus = SnapshotPublishStatus.Committed;
            var outer = store.Commit(SnapshotRevision.Any, e =>
            {
                nestedStatus = store.Commit(SnapshotRevision.Any, inner => inner["V"] = "nested").Status;
                e["V"] = "2";
            });
            Assert.That(nestedStatus, Is.EqualTo(SnapshotPublishStatus.Rejected));
            Assert.That(outer.Status, Is.EqualTo(SnapshotPublishStatus.Committed));

            codec.RejectCandidatePredicate = d => d.TryGetValue("V", out string v) && v == "bad";
            var rejected = store.Commit(SnapshotRevision.Any, e => e["V"] = "bad");
            Assert.That(rejected.Status, Is.EqualTo(SnapshotPublishStatus.Rejected));
            Assert.That(store.Read(v => v["V"]).Value, Is.EqualTo("2"));
            Assert.That(Directory.GetFiles(_directory, "*.tmp"), Is.Empty);
        }

        [Test]
        public void PostReplaceFinalValidationFailureReportsUncertainWithoutDeletingLive()
        {
            var codec = new KvCodec();
            var store = new SnapshotBatchStore<IReadOnlyDictionary<string, string>, Dictionary<string, string>>(_primaryPath, codec);
            Assert.That(store.Commit(SnapshotRevision.Any, e => e["V"] = "1").Status, Is.EqualTo(SnapshotPublishStatus.Committed));

            codec.FailFinalValidation = true;
            var uncertain = store.Commit(SnapshotRevision.Any, e => e["V"] = "2");
            Assert.That(uncertain.Status, Is.EqualTo(SnapshotPublishStatus.Uncertain));
            Assert.That(File.Exists(_primaryPath), Is.True);
        }

        [Test]
        public async Task CommitHandle_SupportsMultipleWaitersAndDetachesWaitCancellationFromUnderlyingCommit()
        {
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var handle = new CommitHandle<string>(tcs.Task);

            using var cts = new CancellationTokenSource();
            Task<string> waiter1 = handle.JoinAsync(cts.Token);
            Task<string> waiter2 = handle.JoinAsync();

            cts.Cancel();
            bool canceled = false;
            try
            {
                await waiter1;
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }
            Assert.That(canceled, Is.True, "Cancelled waiter must observe OperationCanceledException.");
            Assert.That(handle.IsCompleted, Is.False, "Cancelling one waiter must not cancel the underlying commit.");

            tcs.SetResult("durable-ok");
            Assert.That(await waiter2, Is.EqualTo("durable-ok"));
            Assert.That(await handle.JoinAsync(), Is.EqualTo("durable-ok"));
        }
    }
}
