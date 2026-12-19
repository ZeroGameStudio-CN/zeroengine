using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class AtomicFileOpsAndHandleBoundTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "ZE-AtomicOps-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            string accessRoot = VerifiedFileIO.ToFileAccessPath(_root);
            if (Directory.Exists(accessRoot))
                Directory.Delete(accessRoot, recursive: true);
        }

        [Test]
        public void ToFileAccessPath_RelativePathResolvingOver260Chars_AddsWindowsExtendedPrefix()
        {
            if (Path.DirectorySeparatorChar != '\\')
                Assert.Ignore("Windows extended path prefix test only applies on Windows.");

            string originalCwd = Directory.GetCurrentDirectory();
            string deepDir = _root;
            while (deepDir.Length < 210)
                deepDir = Path.Combine(deepDir, "dir_segment_0123456789");
            Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(deepDir));

            try
            {
                Directory.SetCurrentDirectory(deepDir);
                string relative = Path.Combine("sub_segment_0123456789_abcdefghij", "sub_segment_0123456789_klmnopqrst", "file.dat");
                Assert.That(relative.Length, Is.LessThan(260));
                string access = VerifiedFileIO.ToFileAccessPath(relative);
                Assert.That(access.StartsWith(@"\\?\", StringComparison.Ordinal), Is.True, $"Got: {access}");
                Assert.That(VerifiedFileIO.StripExtendedPathPrefix(access), Is.EqualTo(Path.GetFullPath(relative)));
            }
            finally
            {
                Directory.SetCurrentDirectory(originalCwd);
            }
        }

        [Test]
        public void ComputeSha256OfFile_PropagatesExclusiveLockInsteadOfReturningMissing()
        {
            string file = Path.Combine(_root, "locked.dat");
            File.WriteAllText(file, "payload-data");

            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                if (Path.DirectorySeparatorChar == '\\')
                {
                    Assert.Throws<IOException>(() => VerifiedFileIO.ComputeSha256OfFile(file));
                }
            }

            string sha = VerifiedFileIO.ComputeSha256OfFile(file);
            Assert.That(VerifiedFileIO.IsSha256Hex(sha), Is.True);
            Assert.That(VerifiedFileIO.ComputeSha256OfFile(Path.Combine(_root, "absent.dat")), Is.EqualTo("<missing>"));
        }

        [Test]
        public void IsWindowsTransientLockError_StrictAllowlist_ExcludesDiskFullMissingAnd1177()
        {
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new IOException("sharing", unchecked((int)0x80070020))), Is.True);
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new IOException("lock", unchecked((int)0x80070021))), Is.True);
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new UnauthorizedAccessException("access")), Is.True);
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new IOException("1175", unchecked((int)0x80070497))), Is.True);
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new IOException("1176", unchecked((int)0x80070498))), Is.True);

            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new IOException("disk full", unchecked((int)0x80070070))), Is.False);
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new IOException("handle disk full", unchecked((int)0x80070027))), Is.False);
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new IOException("1177", unchecked((int)0x80070499))), Is.False);
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new FileNotFoundException("missing")), Is.False);
            Assert.That(VerifiedFileIO.IsWindowsTransientLockError(new InvalidDataException("corrupt")), Is.False);
        }

        [Test]
        public void AtomicFileOps_CreateOnly_RefusesOverwriteExistingDestination()
        {
            string source = Path.Combine(_root, "src.dat");
            string dest = Path.Combine(_root, "dst.dat");
            File.WriteAllText(source, "new-content");
            File.WriteAllText(dest, "existing-content");

            Assert.Throws<IOException>(() => AtomicFileOps.CreateOnly(source, dest));
            Assert.That(File.ReadAllText(dest), Is.EqualTo("existing-content"));
            Assert.That(File.Exists(source), Is.True);

            // C4: CreateOnly with expectedSourceSha256 rejects tampered source before creating dest and succeeds with exact SHA!
            string freshDest = Path.Combine(_root, "dst_verified.dat");
            string wrongSha = new string('f', 64);
            AtomicCreateOutcome mismatch = AtomicFileOps.TryCreateOnly(source, freshDest, persistDirectory: true, forcePosixPolicyForTests: false, expectedSourceSha256: wrongSha);
            Assert.That(mismatch.Succeeded, Is.False);
            Assert.That(mismatch.DestinationCreated, Is.False);
            Assert.That(mismatch.Cause, Is.InstanceOf<InvalidDataException>());
            Assert.That(VerifiedFileIO.IsTransientStorageIoException(mismatch.Cause), Is.False);
            Assert.That(File.Exists(freshDest), Is.False);
            Assert.That(File.Exists(source), Is.True);

            string goodSha = VerifiedFileIO.ComputeSha256OfFile(source);
            AtomicCreateOutcome ok = AtomicFileOps.TryCreateOnly(source, freshDest, persistDirectory: true, forcePosixPolicyForTests: false, expectedSourceSha256: goodSha);
            Assert.That(ok.Succeeded, Is.True, ok.Error);
            Assert.That(File.ReadAllText(freshDest), Is.EqualTo("new-content"));

            // I14: Directory at backup path is a non-transient structural error (never classified as transient IOException).
            string dirBackup = Path.Combine(_root, "backup_dir");
            Directory.CreateDirectory(dirBackup);
            string src2 = Path.Combine(_root, "src2.dat");
            File.WriteAllText(src2, "v2");
            AtomicReplaceOutcome dirBackupRes = AtomicFileOps.ReplaceWithOptionalBackup(src2, freshDest, backup: dirBackup);
            Assert.That(dirBackupRes.Succeeded, Is.False);
            Assert.That(dirBackupRes.Cause, Is.InstanceOf<InvalidDataException>());
            Assert.That(VerifiedFileIO.IsTransientStorageIoException(dirBackupRes.Cause), Is.False);
        }

        [Test]
        public void AtomicFileOps_ReplaceWithOptionalBackup_PosixPolicy_RotatesVerifiedBackupAndRejectsTamperedBackup()
        {
            string live = Path.Combine(_root, "slot.sav");
            string backup = Path.Combine(_root, "slot.bak");
            string cand1 = Path.Combine(_root, "cand1.sav");
            string cand2 = Path.Combine(_root, "cand2.sav");
            string cand3 = Path.Combine(_root, "cand3.sav");

            File.WriteAllText(live, "v1");
            string v1Sha = VerifiedFileIO.ComputeSha256OfFile(live);
            File.WriteAllText(cand1, "v2");

            AtomicReplaceOutcome first = AtomicFileOps.ReplaceWithOptionalBackup(
                cand1,
                live,
                backup: backup,
                allowReplaceBackup: false,
                expectedExistingBackupSha256: null,
                ignoreMetadataErrors: true,
                persistDirectory: true,
                forcePosixPolicyForTests: true);

            Assert.That(first.Succeeded, Is.True, first.Error);
            Assert.That(first.BackupRotated, Is.True);
            Assert.That(first.DestinationReplaced, Is.True);
            Assert.That(File.ReadAllText(live), Is.EqualTo("v2"));
            Assert.That(File.ReadAllText(backup), Is.EqualTo("v1"));
            Assert.That(VerifiedFileIO.ComputeSha256OfFile(backup), Is.EqualTo(v1Sha));

            // Tamper backup and pass expected digest v1Sha -> must fail with InvalidDataException without touching live or backup.
            File.WriteAllText(backup, "tampered-backup");
            File.WriteAllText(cand2, "v3");
            AtomicReplaceOutcome tampered = AtomicFileOps.ReplaceWithOptionalBackup(
                cand2,
                live,
                backup: backup,
                allowReplaceBackup: true,
                expectedExistingBackupSha256: v1Sha,
                ignoreMetadataErrors: true,
                persistDirectory: true,
                forcePosixPolicyForTests: true);

            Assert.That(tampered.Succeeded, Is.False);
            Assert.That(tampered.BackupRotated, Is.False);
            Assert.That(tampered.DestinationReplaced, Is.False);
            Assert.That(tampered.Cause, Is.InstanceOf<InvalidDataException>());
            Assert.That(File.ReadAllText(live), Is.EqualTo("v2"));
            Assert.That(File.ReadAllText(backup), Is.EqualTo("tampered-backup"));

            // Matching expected digest allows clean staged rotation with zero leftover staging files.
            string tamperedSha = VerifiedFileIO.ComputeSha256OfFile(backup);
            File.WriteAllText(cand3, "v4");
            AtomicReplaceOutcome rotated = AtomicFileOps.ReplaceWithOptionalBackup(
                cand3,
                live,
                backup: backup,
                allowReplaceBackup: true,
                expectedExistingBackupSha256: tamperedSha,
                ignoreMetadataErrors: true,
                persistDirectory: true,
                forcePosixPolicyForTests: true);

            Assert.That(rotated.Succeeded, Is.True, rotated.Error);
            Assert.That(File.ReadAllText(live), Is.EqualTo("v4"));
            Assert.That(File.ReadAllText(backup), Is.EqualTo("v2"));
            Assert.That(Directory.GetFiles(_root, "*.staging.*"), Is.Empty);
        }

        [Test]
        public void HandleBoundFileOps_VerifyDeleteAndLongPathRename_EnforceDigestIdentity()
        {
            string file = Path.Combine(_root, "verified.dat");
            File.WriteAllText(file, "original");
            string goodSha = VerifiedFileIO.ComputeSha256OfFile(file);
            string badSha = new string('0', 64);

            Assert.That(
                HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(file, goodSha, out _),
                Is.EqualTo(VerifiedFileMutationStatus.Succeeded));
            Assert.That(
                HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(file, badSha, out _),
                Is.EqualTo(VerifiedFileMutationStatus.Failed));

            if (!HandleBoundFileOps.IsWindowsPlatform)
                return;

            // Exclusive handle-bound delete must refuse mismatched SHA and delete matching SHA.
            Assert.That(
                HandleBoundFileOps.TryAtomicallyDeleteVerifiedFile(file, badSha, supportsHandleBoundMutation: true, out _),
                Is.EqualTo(VerifiedFileMutationStatus.Failed));
            Assert.That(File.Exists(file), Is.True);

            Assert.That(
                HandleBoundFileOps.TryAtomicallyDeleteVerifiedFile(file, goodSha, supportsHandleBoundMutation: true, out _),
                Is.EqualTo(VerifiedFileMutationStatus.Succeeded));
            Assert.That(File.Exists(file), Is.False);

            // Exclusive handle-bound rename across >260 char destination path on Windows.
            string deepDir = _root;
            while (deepDir.Length < 250)
                deepDir = Path.Combine(deepDir, "long_rename_segment_0123456789");
            Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(deepDir));

            string longSrc = Path.Combine(deepDir, "src_verified_file.dat");
            string longDst = Path.Combine(deepDir, "dst_verified_file_renamed.dat");
            Assert.That(longDst.Length, Is.GreaterThanOrEqualTo(260));
            VerifiedFileIO.WriteDurable(longSrc, Encoding.UTF8.GetBytes("long-path-payload"), FileMode.CreateNew);
            string longSha = VerifiedFileIO.ComputeSha256OfFile(longSrc);

            VerifiedFileMutationStatus renamed = HandleBoundFileOps.TryAtomicallyRenameVerifiedFile(
                longSrc,
                longDst,
                longSha,
                supportsHandleBoundMutation: true,
                out Exception renameTransient);

            Assert.That(renamed, Is.EqualTo(VerifiedFileMutationStatus.Succeeded), renameTransient?.Message);
            Assert.That(File.Exists(VerifiedFileIO.ToFileAccessPath(longSrc)), Is.False);
            Assert.That(VerifiedFileIO.ComputeSha256OfFile(longDst), Is.EqualTo(longSha));
        }

        [Test]
        public void AtomicVerifiedFileStore_CleansUniquePendingAndRejectsDirectoryAtPreviousPath()
        {
            var store = new AtomicVerifiedFileStore<string>(
                Path.Combine(_root, "verified"),
                payload => Encoding.UTF8.GetBytes("v1:" + payload),
                (Stream s, out string value, out string diag) =>
                {
                    using var r = new StreamReader(s, Encoding.UTF8, false, 1024, leaveOpen: true);
                    string text = r.ReadToEnd();
                    if (text.StartsWith("v1:", StringComparison.Ordinal))
                    {
                        value = text.Substring(3);
                        diag = null;
                        return VerifiedFileStatus.Valid;
                    }
                    value = null;
                    diag = "corrupt";
                    return VerifiedFileStatus.Corrupt;
                });

            Assert.That(store.Write("one").Succeeded, Is.True);
            Assert.That(Directory.GetFiles(_root, "*.pending*"), Is.Empty);

            Directory.CreateDirectory(store.PreviousPath);
            VerifiedFileResult<string> blocked = store.Write("two");
            Assert.That(blocked.Status, Is.EqualTo(VerifiedFileStatus.IoFailure));
            Assert.That(store.Read().Payload, Is.EqualTo("one"));
        }

        [Test]
        public void AtomicFileOps_TryReplaceExisting_RefusesMissingDestination_AndIdentityDetectsRegularFile()
        {
            string source = Path.Combine(_root, "src_replace.dat");
            string missingDest = Path.Combine(_root, "missing_dest.dat");
            File.WriteAllText(source, "payload");

            AtomicReplaceOutcome missingOutcome = AtomicFileOps.TryReplaceExisting(source, missingDest);
            Assert.That(missingOutcome.Succeeded, Is.False);
            Assert.That(missingOutcome.DestinationReplaced, Is.False);
            Assert.That(missingOutcome.Cause, Is.InstanceOf<FileNotFoundException>());
            Assert.That(File.Exists(missingDest), Is.False);
            Assert.That(File.Exists(source), Is.True);

            VerifiedFileMutationStatus srcIdStatus = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                source, out OsFileIdentity srcId, out bool srcMissing, out _);
            Assert.That(srcIdStatus, Is.EqualTo(VerifiedFileMutationStatus.Succeeded));
            Assert.That(srcMissing, Is.False);
            Assert.That(srcId.IsRegularFile, Is.True);
            Assert.That(srcId.IsDirectory, Is.False);

            VerifiedFileMutationStatus dirIdStatus = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                _root, out OsFileIdentity dirId, out bool dirMissing, out _);
            Assert.That(dirIdStatus, Is.EqualTo(VerifiedFileMutationStatus.Succeeded));
            Assert.That(dirMissing, Is.False);
            Assert.That(dirId.IsDirectory, Is.True);
            Assert.That(dirId.IsRegularFile, Is.False);

            VerifiedFileMutationStatus absStatus = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                missingDest, out _, out bool absMissing, out _);
            Assert.That(absStatus, Is.EqualTo(VerifiedFileMutationStatus.Failed));
            Assert.That(absMissing, Is.True);
        }

        [Test]
        public void AtomicFileOps_TryReplaceExisting_RejectsSameContentDifferentIdentity()
        {
            string source = Path.Combine(_root, "src_idcheck.dat");
            string dest = Path.Combine(_root, "dest_idcheck.dat");
            string thirdParty = Path.Combine(_root, "thirdparty_idcheck.dat");
            File.WriteAllText(source, "new-payload");
            File.WriteAllText(dest, "identical-content");

            string destSha = VerifiedFileIO.ComputeSha256OfFile(dest);
            Assert.That(
                HandleBoundFileOps.TryGetFileIdentityNoFollow(dest, out OsFileIdentity origId, out _, out _),
                Is.EqualTo(VerifiedFileMutationStatus.Succeeded));

            // Replace dest with a brand-new file (different OS FileId) holding identical content.
            File.WriteAllText(thirdParty, "identical-content");
            File.Delete(dest);
            File.Move(thirdParty, dest);

            AtomicReplaceOutcome outcome = AtomicFileOps.TryReplaceExisting(
                source,
                dest,
                expectedDestinationSha256: destSha,
                expectedDestinationIdentity: origId);

            Assert.That(outcome.Succeeded, Is.False);
            Assert.That(outcome.DestinationReplaced, Is.False);
            Assert.That(File.ReadAllText(dest), Is.EqualTo("identical-content"));
            Assert.That(File.ReadAllText(source), Is.EqualTo("new-payload"));
        }

        [Test]
        public void AtomicSlotJournalFile_DelegatedReplace_PreservesSwappedThirdPartyFileOnThrow()
        {
            string journalPath = Path.Combine(_root, "slot_delegate.txn.journal.json");
            File.WriteAllText(journalPath, "{\"v\":\"third-party-original\"}");

            string observedTempPath = null;
            Assert.Throws<IOException>(() => AtomicSlotJournalFile.Publish(
                journalPath,
                Encoding.UTF8.GetBytes("{\"v\":\"our-new\"}"),
                moveFile: (src, dst) => File.Move(src, dst),
                replaceFile: (src, dst, _, _) =>
                {
                    observedTempPath = src;
                    // Simulate a POSIX RENAME_EXCHANGE swap that puts dst at src and then throws!
                    string swapHold = dst + ".swap-hold";
                    File.Move(dst, swapHold);
                    File.Move(src, dst);
                    File.Move(swapHold, src);
                    throw new IOException("Simulated post-exchange verification failure");
                }));

            Assert.That(observedTempPath, Is.Not.Null);
            Assert.That(File.Exists(observedTempPath), Is.False,
                "Swapped third-party file must be relocated out of .tmp.* namespace into durable .exchange-conflict.*.");
            string[] conflicts = Directory.GetFiles(_root, "slot_delegate.txn.journal.json.exchange-conflict.*");
            Assert.That(conflicts.Length, Is.EqualTo(1));
            Assert.That(File.ReadAllText(conflicts[0]), Is.EqualTo("{\"v\":\"third-party-original\"}"));
        }
    }
}
