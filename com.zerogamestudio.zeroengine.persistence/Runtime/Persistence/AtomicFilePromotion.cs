using System;
using System.Collections.Generic;
using System.IO;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence
{
    public enum AtomicPromotionPhase
    {
        BeforeBackup,
        AfterBackup,
        BeforeTempPromotion,
        AfterTempPromotion,
        BeforeCleanup,
        AfterCleanup,
        Rollback
    }

    public interface IAtomicPromotionHook
    {
        void OnPhase(AtomicPromotionPhase phase, AtomicPromotionFile file);
    }

    public sealed class DelegateAtomicPromotionHook : IAtomicPromotionHook
    {
        private readonly Action<AtomicPromotionPhase, AtomicPromotionFile> _callback;

        public DelegateAtomicPromotionHook(Action<AtomicPromotionPhase, AtomicPromotionFile> callback)
        {
            _callback = callback ?? throw new ArgumentNullException(nameof(callback));
        }

        public void OnPhase(AtomicPromotionPhase phase, AtomicPromotionFile file)
        {
            _callback(phase, file);
        }
    }

    public sealed class AtomicPromotionFile
    {
        public AtomicPromotionFile(string finalPath, string tempPath, string backupPath)
        {
            FinalPath = finalPath ?? throw new ArgumentNullException(nameof(finalPath));
            TempPath = tempPath ?? throw new ArgumentNullException(nameof(tempPath));
            BackupPath = backupPath ?? throw new ArgumentNullException(nameof(backupPath));
        }

        public string FinalPath { get; }
        public string TempPath { get; }
        public string BackupPath { get; }
    }

    public readonly struct AtomicPromotionResult
    {
        private AtomicPromotionResult(
            bool success,
            bool rolledBack,
            string error,
            Exception exception)
        {
            Success = success;
            RolledBack = rolledBack;
            Error = error;
            Exception = exception;
        }

        public bool Success { get; }
        public bool RolledBack { get; }
        public string Error { get; }
        public Exception Exception { get; }

        internal static AtomicPromotionResult Completed() =>
            new AtomicPromotionResult(true, false, null, null);

        internal static AtomicPromotionResult Failed(string error, bool rolledBack, Exception exception = null) =>
            new AtomicPromotionResult(false, rolledBack, error, exception);
    }

    /// <summary>
    /// Promotes several already-written temporary files as one logical change with
    /// in-process rollback on failure. Backends must perform serialization and read-back
    /// verification before calling this utility; this class only owns promotion and rollback.
    /// Note: OS filesystems do not provide an atomic multi-file commit primitive, so a hard
    /// process crash or power loss mid-loop can still leave a partially promoted set; callers
    /// requiring crash-atomic recovery across restarts must pair this with a durable journal
    /// or single-file manifest.
    /// </summary>
    public static class AtomicFilePromotion
    {
#if UNITY_EDITOR || UNITY_INCLUDE_TESTS
        internal static Func<string, bool> DebugFailTempIdentityCaptureForTests;
#endif

        public static AtomicPromotionResult Promote(
            IReadOnlyList<AtomicPromotionFile> files,
            IAtomicPromotionHook hook = null)
        {
            if (!TryValidate(files, out var validationError))
            {
                return AtomicPromotionResult.Failed(validationError, false);
            }

            var states = new List<PromotionState>(files.Count);
            foreach (var file in files)
            {
                states.Add(new PromotionState(file));
            }

            try
            {
                // Phase 0: Pre-validate ALL temporary files (existence, SHA-256, regular-file OS identity)
                // BEFORE mutating ANY backup or final file, so identity/read failures never disturb
                // finals or cause avoidable multi-file mixed states.
                for (var index = 0; index < states.Count; index++)
                {
                    var state = states[index];
                    state.TempInitiallyExisted = File.Exists(VerifiedFileIO.ToFileAccessPath(state.File.TempPath));
                    if (!state.TempInitiallyExisted)
                    {
                        throw new FileNotFoundException("Atomic promotion temp file does not exist.", state.File.TempPath);
                    }

                    CaptureAndValidateTempEvidence(
                        state.File.TempPath,
                        out string preSha,
                        out OsFileIdentity preId);
                    state.PromotedTempSha256 = preSha;
                    state.PromotedTempIdentity = preId;
                    state.HasPromotedTempIdentity = true;
                }

                for (var index = 0; index < states.Count; index++)
                {
                    var state = states[index];
                    state.FinalInitiallyExisted = File.Exists(VerifiedFileIO.ToFileAccessPath(state.File.FinalPath));
                    state.BackupInitiallyExisted = File.Exists(VerifiedFileIO.ToFileAccessPath(state.File.BackupPath));

                    hook?.OnPhase(AtomicPromotionPhase.BeforeBackup, state.File);

                    // Preserve a previous backup before replacing it. This keeps
                    // the old valid backup available throughout a failed commit.
                    if (state.FinalInitiallyExisted && state.BackupInitiallyExisted)
                    {
                        state.PreservedBackupPath = state.File.BackupPath + ".preserve." + Guid.NewGuid().ToString("N");
                        AtomicCreateOutcome preserveOutcome = MoveWithoutOverwriteTracked(
                            state.File.BackupPath,
                            state.PreservedBackupPath);
                        state.BackupPreserved = preserveOutcome.DestinationCreated;
                        if (!preserveOutcome.Succeeded)
                            throw preserveOutcome.Cause ?? new IOException(preserveOutcome.Error ?? "Failed to preserve backup.");
                    }

                    if (state.FinalInitiallyExisted)
                    {
                        AtomicCreateOutcome backupOutcome = MoveWithoutOverwriteTracked(
                            state.File.FinalPath,
                            state.File.BackupPath);
                        state.FinalMovedToBackup = backupOutcome.DestinationCreated;
                        if (!backupOutcome.Succeeded)
                            throw backupOutcome.Cause ?? new IOException(backupOutcome.Error ?? "Failed to move final to backup.");
                    }

                    hook?.OnPhase(AtomicPromotionPhase.AfterBackup, state.File);
                    hook?.OnPhase(AtomicPromotionPhase.BeforeTempPromotion, state.File);

                    // Re-verify pre-flight temp identity and digest right before promotion.
                    CaptureAndValidateTempEvidence(
                        state.File.TempPath,
                        out string currentTempSha,
                        out OsFileIdentity currentTempId);
                    if (!currentTempId.Equals(state.PromotedTempIdentity) ||
                        !VerifiedFileIO.DigestEquals(currentTempSha, state.PromotedTempSha256))
                    {
                        throw new IOException(
                            $"Promotion temp file '{state.File.TempPath}' changed after pre-flight validation; refusing promotion.");
                    }

                    AtomicCreateOutcome promoteOutcome = MoveWithoutOverwriteTracked(
                        state.File.TempPath,
                        state.File.FinalPath);
                    state.TempPromoted = promoteOutcome.DestinationCreated;
                    if (!promoteOutcome.Succeeded)
                        throw promoteOutcome.Cause ?? new IOException(promoteOutcome.Error ?? "Failed to promote temp file.");
                    hook?.OnPhase(AtomicPromotionPhase.AfterTempPromotion, state.File);
                }

            }
            catch (Exception exception)
            {
                var rollbackError = Rollback(states, hook);
                if (rollbackError == null)
                {
                    return AtomicPromotionResult.Failed(exception.Message, true, exception);
                }

                return AtomicPromotionResult.Failed(
                    exception.Message + "; rollback failed: " + rollbackError.Message,
                    false,
                    exception);
            }

            // All temporary files are now authoritative. Backup cleanup is
            // intentionally best-effort: a cleanup failure must never roll an
            // already committed multi-file save back into a mixed pair.
            TryInvokeCleanupHook(hook, AtomicPromotionPhase.BeforeCleanup);
            foreach (var state in states)
            {
                TryDelete(state.FinalMovedToBackup ? state.File.BackupPath : null);
                TryDelete(state.BackupPreserved ? state.PreservedBackupPath : null);
            }

            TryInvokeCleanupHook(hook, AtomicPromotionPhase.AfterCleanup);
            return AtomicPromotionResult.Completed();
        }

        private static void CaptureAndValidateTempEvidence(
            string tempPath,
            out string sha256,
            out OsFileIdentity identity)
        {
            sha256 = VerifiedFileIO.ComputeSha256OfFile(tempPath);
            if (!VerifiedFileIO.IsSha256Hex(sha256))
            {
                throw new IOException(
                    $"Cannot compute valid SHA-256 for promotion temp file '{tempPath}'; refusing promotion.");
            }

#if UNITY_EDITOR || UNITY_INCLUDE_TESTS
            bool identityForcedFail = DebugFailTempIdentityCaptureForTests?.Invoke(tempPath) == true;
#else
            const bool identityForcedFail = false;
#endif
            OsFileIdentity probeId = default;
            bool missing = false;
            Exception probeErr = null;
            VerifiedFileMutationStatus idStatus = identityForcedFail
                ? VerifiedFileMutationStatus.Failed
                : HandleBoundFileOps.TryGetFileIdentityNoFollow(
                    tempPath,
                    out probeId,
                    out missing,
                    out probeErr);
            if (identityForcedFail ||
                missing ||
                idStatus != VerifiedFileMutationStatus.Succeeded ||
                !probeId.IsRegularFile ||
                !probeId.IsValid)
            {
                throw probeErr ?? new IOException(
                    $"Cannot capture reliable OS file identity for promotion temp file '{tempPath}'; refusing promotion.");
            }

            identity = probeId;
        }

        private static void TryInvokeCleanupHook(IAtomicPromotionHook hook, AtomicPromotionPhase phase)
        {
            try
            {
                hook?.OnPhase(phase, null);
            }
            catch
            {
                // Cleanup hooks are diagnostics only after commit.
            }
        }

        private static void TryDelete(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                string accessPath = VerifiedFileIO.ToFileAccessPath(path);
                if (File.Exists(accessPath))
                {
                    VerifiedFileIO.ExecuteWindowsTransientRetry(
                        () => File.Delete(accessPath),
                        canSafelyRetry: () => File.Exists(accessPath));
                }
            }
            catch
            {
                // A stale backup is recoverable; the committed final is not.
            }
        }

        private static Exception Rollback(
            IReadOnlyList<PromotionState> states,
            IAtomicPromotionHook hook)
        {
            Exception firstError = null;
            try
            {
                hook?.OnPhase(AtomicPromotionPhase.Rollback, null);
            }
            catch (Exception exception)
            {
                firstError = exception;
            }

            for (var index = states.Count - 1; index >= 0; index--)
            {
                var state = states[index];
                try
                {
                    string accessFinal = VerifiedFileIO.ToFileAccessPath(state.File.FinalPath);
                    string accessBackup = VerifiedFileIO.ToFileAccessPath(state.File.BackupPath);
                    string accessTemp = VerifiedFileIO.ToFileAccessPath(state.File.TempPath);

                    bool restoredBackupViaPosixExchange = false;
                    if (state.TempPromoted)
                    {
                        VerifiedFileMutationStatus finalProbe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                            state.File.FinalPath,
                            out OsFileIdentity currentFinalId,
                            out bool finalMissing,
                            out Exception finalProbeErr);
                        if (!finalMissing)
                        {
                            if (finalProbe != VerifiedFileMutationStatus.Succeeded || !currentFinalId.IsRegularFile)
                            {
                                throw finalProbeErr ?? new IOException(
                                    $"Cannot verify promoted final '{state.File.FinalPath}' during rollback; preserving file.");
                            }

                            if (!state.HasPromotedTempIdentity || !state.PromotedTempIdentity.IsValid)
                            {
                                throw new IOException(
                                    $"Missing recorded OS file identity for promoted final '{state.File.FinalPath}'; refusing unverified delete during rollback.");
                            }

                            if (!currentFinalId.Equals(state.PromotedTempIdentity))
                            {
                                throw new IOException(
                                    $"Promoted final '{state.File.FinalPath}' identity changed after promotion; refusing to delete third-party file during rollback.");
                            }

                            if (string.IsNullOrEmpty(state.PromotedTempSha256) ||
                                !VerifiedFileIO.IsSha256Hex(state.PromotedTempSha256))
                            {
                                throw new IOException(
                                    $"Missing promoted digest for '{state.File.FinalPath}'; refusing unverified delete during rollback.");
                            }

                            if (HandleBoundFileOps.IsWindowsPlatform)
                            {
                                VerifiedFileMutationStatus delStatus = HandleBoundFileOps.TryAtomicallyDeleteVerifiedFile(
                                    state.File.FinalPath,
                                    state.PromotedTempSha256,
                                    supportsHandleBoundMutation: true,
                                    out Exception delTransient,
                                    expectedIdentity: state.PromotedTempIdentity);
                                if (delStatus != VerifiedFileMutationStatus.Succeeded)
                                {
                                    throw delTransient ?? new IOException(
                                        $"Promoted final '{state.File.FinalPath}' failed handle-bound identity/SHA verification during rollback; preserving file.");
                                }
                            }
                            else if (state.FinalMovedToBackup && File.Exists(accessBackup))
                            {
                                // On POSIX, avoid path-based unlink when a backup exists: atomically
                                // swap backup back onto final using kernel RENAME_EXCHANGE/RENAME_SWAP,
                                // which verifies the swapped-out object's identity & digest before unlink.
                                AtomicReplaceOutcome swapBack = AtomicFileOps.TryReplaceExisting(
                                    state.File.BackupPath,
                                    state.File.FinalPath,
                                    ignoreMetadataErrors: true,
                                    persistDirectory: true,
                                    expectedDestinationSha256: state.PromotedTempSha256,
                                    allowPosixRenameFallback: false,
                                    expectedDestinationIdentity: state.PromotedTempIdentity);
                                if (!swapBack.Succeeded)
                                {
                                    throw swapBack.Cause ?? new IOException(
                                        swapBack.Error ?? $"POSIX rollback exchange failed for '{state.File.FinalPath}'; preserving file.");
                                }
                                restoredBackupViaPosixExchange = true;
                            }
                            else
                            {
                                // POSIX lacks exclusive handle-bound unlink for a newly created file without a backup.
                                // Preserve the file rather than risking path-based deletion of a concurrent replacement.
                                throw new IOException(
                                    $"POSIX rollback cannot guarantee exclusive handle-bound deletion of promoted final '{state.File.FinalPath}'; preserving file and reporting rollback failure.");
                            }
                        }
                    }

                    if (!restoredBackupViaPosixExchange && state.FinalMovedToBackup && File.Exists(accessBackup))
                    {
                        if (File.Exists(accessFinal))
                        {
                            // Source unlink may have failed after POSIX link; remove duplicate backup only if final already restored.
                            if (!HandleBoundFileOps.AreSameCanonicalFile(state.File.BackupPath, state.File.FinalPath))
                            {
                                throw new IOException("Cannot restore backup during rollback because final path is still occupied.");
                            }
                            VerifiedFileIO.ExecuteWindowsTransientRetry(
                                () => File.Delete(accessBackup),
                                canSafelyRetry: () => File.Exists(accessBackup));
                        }
                        else
                        {
                            AtomicCreateOutcome restoreFinal = MoveWithoutOverwriteTracked(
                                state.File.BackupPath,
                                state.File.FinalPath);
                            if (!restoreFinal.Succeeded)
                                throw restoreFinal.Cause ?? new IOException(restoreFinal.Error ?? "Failed to restore final during rollback.");
                        }
                    }

                    if (state.BackupPreserved &&
                        !string.IsNullOrEmpty(state.PreservedBackupPath) &&
                        File.Exists(VerifiedFileIO.ToFileAccessPath(state.PreservedBackupPath)))
                    {
                        if (File.Exists(accessBackup))
                        {
                            if (HandleBoundFileOps.AreSameCanonicalFile(state.PreservedBackupPath, state.File.BackupPath))
                            {
                                string accessPreserved = VerifiedFileIO.ToFileAccessPath(state.PreservedBackupPath);
                                VerifiedFileIO.ExecuteWindowsTransientRetry(
                                    () => File.Delete(accessPreserved),
                                    canSafelyRetry: () => File.Exists(accessPreserved));
                            }
                            else
                            {
                                throw new IOException("Cannot restore preserved backup because the backup path is occupied.");
                            }
                        }
                        else
                        {
                            AtomicCreateOutcome restoreBackup = MoveWithoutOverwriteTracked(
                                state.PreservedBackupPath,
                                state.File.BackupPath);
                            if (!restoreBackup.Succeeded)
                                throw restoreBackup.Cause ?? new IOException(restoreBackup.Error ?? "Failed to restore preserved backup during rollback.");
                        }
                    }

                    // Clean an unpromoted temp file ONLY when pre-flight recorded its OS identity and
                    // SHA-256 and the platform supports exclusive handle-bound verification+delete
                    // (Windows). On POSIX, where path-based File.Delete after releasing the verification
                    // handle has a TOCTOU replacement window, preserve the unpromoted temp file intact.
                    if (!state.TempPromoted &&
                        state.HasPromotedTempIdentity &&
                        state.PromotedTempIdentity.IsValid &&
                        VerifiedFileIO.IsSha256Hex(state.PromotedTempSha256) &&
                        HandleBoundFileOps.IsWindowsPlatform &&
                        File.Exists(accessTemp))
                    {
                        HandleBoundFileOps.TryAtomicallyDeleteVerifiedFile(
                            state.File.TempPath,
                            state.PromotedTempSha256,
                            supportsHandleBoundMutation: true,
                            out _,
                            expectedIdentity: state.PromotedTempIdentity);
                    }
                }
                catch (Exception exception)
                {
                    firstError ??= exception;
                }
            }

            return firstError;
        }

        private static AtomicCreateOutcome MoveWithoutOverwriteTracked(string source, string destination)
        {
            return AtomicFileOps.TryCreateOnly(source, destination, persistDirectory: true);
        }

        private static bool TryValidate(
            IReadOnlyList<AtomicPromotionFile> files,
            out string error)
        {
            if (files == null || files.Count == 0)
            {
                error = "atomic-files-empty";
                return false;
            }

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                if (file == null || string.IsNullOrWhiteSpace(file.FinalPath) ||
                    string.IsNullOrWhiteSpace(file.TempPath) || string.IsNullOrWhiteSpace(file.BackupPath))
                {
                    error = "atomic-file-path-empty";
                    return false;
                }

                string finalPath;
                string tempPath;
                string backupPath;
                try
                {
                    finalPath = Path.GetFullPath(file.FinalPath);
                    tempPath = Path.GetFullPath(file.TempPath);
                    backupPath = Path.GetFullPath(file.BackupPath);
                }
                catch (Exception exception)
                {
                    error = exception.Message;
                    return false;
                }

                if (!paths.Add(finalPath) || !paths.Add(tempPath) || !paths.Add(backupPath))
                {
                    error = "atomic-file-path-duplicate";
                    return false;
                }
            }

            error = null;
            return true;
        }

        private sealed class PromotionState
        {
            public PromotionState(AtomicPromotionFile file)
            {
                File = file;
            }

            public AtomicPromotionFile File { get; }
            public bool FinalInitiallyExisted { get; set; }
            public bool BackupInitiallyExisted { get; set; }
            public bool TempInitiallyExisted { get; set; }
            public bool BackupPreserved { get; set; }
            public bool FinalMovedToBackup { get; set; }
            public bool TempPromoted { get; set; }
            public string PromotedTempSha256 { get; set; }
            public bool HasPromotedTempIdentity { get; set; }
            public OsFileIdentity PromotedTempIdentity { get; set; }
            public string PreservedBackupPath { get; set; }
        }
    }
}
