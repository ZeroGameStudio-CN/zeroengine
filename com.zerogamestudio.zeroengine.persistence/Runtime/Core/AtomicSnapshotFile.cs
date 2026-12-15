using System;
using System.IO;

namespace ZeroEngine.Persistence.Core
{
    /// <summary>Atomically publishes a whole snapshot in an existing directory for concurrent readers.</summary>
    public static class AtomicSnapshotFile
    {
        public static void Publish(string path, ReadOnlySpan<byte> bytes)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A snapshot path is required.", nameof(path));
            ReplaceWithAtomicOps(path, bytes, durable: false, ignoreMetadataErrors: false, persistDirectory: false);
        }

        internal static void ReplaceWithAtomicOps(
            string path, ReadOnlySpan<byte> bytes, bool durable, bool ignoreMetadataErrors, bool persistDirectory)
        {
            string temporary = path + ".tmp." + Guid.NewGuid().ToString("N");
            string accessTarget = VerifiedFileIO.ToFileAccessPath(path);
            string accessTemporary = VerifiedFileIO.ToFileAccessPath(temporary);
            try
            {
                if (durable) VerifiedFileIO.WriteDurable(accessTemporary, bytes, FileMode.CreateNew);
                else
                {
                    using var stream = new FileStream(accessTemporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    stream.Write(bytes);
                }

                if (File.Exists(accessTarget))
                {
                    AtomicReplaceOutcome outcome = AtomicFileOps.TryReplaceExisting(
                        temporary, path, ignoreMetadataErrors, persistDirectory);
                    if (outcome.DestinationReplaced)
                        temporary = null;
                    if (!outcome.Succeeded)
                        throw outcome.Cause ?? new IOException(outcome.Error ?? $"Atomic snapshot replace failed for '{path}'.");
                }
                else
                {
                    AtomicCreateOutcome createOutcome = AtomicFileOps.TryCreateOnly(
                        temporary, path, persistDirectory);
                    if (createOutcome.DestinationCreated)
                        temporary = null;
                    if (!createOutcome.Succeeded)
                        throw createOutcome.Cause ?? new IOException(createOutcome.Error ?? $"Atomic snapshot create failed for '{path}'.");
                }
            }
            finally
            {
                if (!string.IsNullOrEmpty(temporary))
                {
                    try
                    {
                        if (File.Exists(accessTemporary)) File.Delete(accessTemporary);
                    }
                    catch
                    {
                        // Never mask the primary publish failure during temp cleanup.
                    }
                }
            }
        }

        internal static void Replace(
            string path, ReadOnlySpan<byte> bytes, bool durable, bool ignoreMetadataErrors,
            Action<string, string> moveFile, Action<string, string, string, bool> replaceFile)
        {
            string temporary = path + ".tmp." + Guid.NewGuid().ToString("N");
            string accessTarget = VerifiedFileIO.ToFileAccessPath(path);
            string accessTemporary = VerifiedFileIO.ToFileAccessPath(temporary);
            OsFileIdentity tempIdentity = default;
            bool hasTempIdentity = false;
            string tempSha256 = null;
            bool delegatedPublishInvoked = false;
            Exception primaryException = null;
            try
            {
                if (durable) VerifiedFileIO.WriteDurable(accessTemporary, bytes, FileMode.CreateNew);
                else
                {
                    using var stream = new FileStream(accessTemporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    stream.Write(bytes);
                }

                tempSha256 = VerifiedFileIO.ComputeSha256OfFile(temporary);
                if (HandleBoundFileOps.TryGetFileIdentityNoFollow(
                        temporary, out OsFileIdentity capturedId, out bool missing, out _) == VerifiedFileMutationStatus.Succeeded &&
                    !missing &&
                    capturedId.IsRegularFile &&
                    capturedId.IsValid)
                {
                    tempIdentity = capturedId;
                    hasTempIdentity = true;
                }
                else
                {
                    throw new IOException($"Cannot verify staging identity for '{temporary}'; refusing delegated publish.");
                }

                delegatedPublishInvoked = true;
                if (File.Exists(accessTarget)) replaceFile(accessTemporary, accessTarget, null, ignoreMetadataErrors);
                else moveFile(accessTemporary, accessTarget);
            }
            catch (Exception ex)
            {
                primaryException = ex;
                throw;
            }
            finally
            {
                string conflictDiagnostic = null;
                try
                {
                    // Apply ONE strict ownership rule both before and after delegated publish:
                    // NEVER delete an unverified path when identity/SHA was not reliably captured.
                    // On Windows, verify identity+SHA and delete on one exclusive handle. On POSIX,
                    // never call path-based File.Delete after releasing the verification handle.
                    if (hasTempIdentity && VerifiedFileIO.IsSha256Hex(tempSha256))
                    {
                        VerifiedFileMutationStatus curProbe = HandleBoundFileOps.TryGetFileIdentityNoFollow(
                            temporary, out OsFileIdentity curId, out bool curMissing, out _);
                        if (!curMissing)
                        {
                            bool isSwappedOrChanged = false;
                            if (curProbe != VerifiedFileMutationStatus.Succeeded ||
                                !curId.IsRegularFile ||
                                !curId.Equals(tempIdentity))
                            {
                                isSwappedOrChanged = true;
                            }
                            else if (HandleBoundFileOps.IsWindowsPlatform)
                            {
                                VerifiedFileMutationStatus delStatus = HandleBoundFileOps.TryAtomicallyDeleteVerifiedFile(
                                    temporary,
                                    tempSha256,
                                    supportsHandleBoundMutation: true,
                                    out _,
                                    expectedIdentity: tempIdentity);
                                if (delStatus == VerifiedFileMutationStatus.Failed)
                                    isSwappedOrChanged = true;
                            }
                            else
                            {
                                // POSIX lacks exclusive handle-bound unlink: never call File.Delete(accessTemporary).
                                VerifiedFileMutationStatus verifyStatus = HandleBoundFileOps.TryVerifyAndPersistFileHandleBound(
                                    temporary, tempSha256, out _);
                                if (verifyStatus == VerifiedFileMutationStatus.Failed)
                                    isSwappedOrChanged = true;
                            }

                            if (delegatedPublishInvoked && isSwappedOrChanged)
                            {
                                string conflictPath = path + AtomicFileOps.ExchangeConflictInfix + Guid.NewGuid().ToString("N");
                                AtomicCreateOutcome conflictOutcome = AtomicFileOps.TryCreateOnly(
                                    temporary, conflictPath, persistDirectory: true);
                                if (!conflictOutcome.Succeeded)
                                {
                                    if (!conflictOutcome.DestinationCreated)
                                    {
                                        conflictDiagnostic =
                                            $"Swapped-out file relocation from '{temporary}' to '{conflictPath}' did not occur " +
                                            $"({conflictOutcome.Error ?? "unknown error"}); original path preserved for arbitration.";
                                    }
                                    else if (conflictOutcome.DurabilityBarrierFailed)
                                    {
                                        conflictDiagnostic =
                                            $"Swapped-out file relocated to '{conflictPath}' (SourceRemoved={conflictOutcome.SourceRemoved}) " +
                                            $"but directory durability barrier failed ({conflictOutcome.Error ?? "unknown error"}).";
                                    }
                                    else
                                    {
                                        conflictDiagnostic =
                                            $"Swapped-out file relocation to '{conflictPath}' partially completed " +
                                            $"(DestinationCreated={conflictOutcome.DestinationCreated}, SourceRemoved={conflictOutcome.SourceRemoved}): " +
                                            $"{conflictOutcome.Error ?? "unknown error"}.";
                                    }
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // Never mask the primary publish failure during temp cleanup.
                }

                if (!string.IsNullOrEmpty(conflictDiagnostic))
                {
                    if (primaryException != null)
                        throw new IOException(conflictDiagnostic + " Primary error: " + primaryException.Message, primaryException);
                    throw new IOException(conflictDiagnostic);
                }
            }
        }
    }
}
