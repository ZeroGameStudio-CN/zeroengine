using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;
using ZeroEngine.Persistence.Core;

[assembly: InternalsVisibleTo("ZeroEngine.Persistence.Tests.Editor")]

namespace ZeroEngine.Persistence
{
    /// <summary>
    /// <see cref="ISlotValueSerializer"/> backed by <see cref="JsonUtility"/> strictly for explicit
    /// Unity <c>[Serializable]</c> plain DTO types that reliably round-trip through <see cref="JsonUtility"/>.
    /// </summary>
    public sealed class UnityJsonSlotValueSerializer : ISlotValueSerializer
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public bool CanHandle(Type type) =>
            type != null && !type.IsPrimitive && !type.IsEnum && !type.IsInterface && !type.IsAbstract &&
            !type.IsArray && !type.IsGenericTypeDefinition && type != typeof(string) &&
            type != typeof(decimal) && type != typeof(DateTime) && type != typeof(Guid) &&
            !typeof(UnityEngine.Object).IsAssignableFrom(type) &&
            !typeof(IEnumerable).IsAssignableFrom(type) &&
            Attribute.IsDefined(type, typeof(SerializableAttribute), inherit: false);

        public byte[] Serialize(object value, Type declaredType) =>
            Utf8.GetBytes(JsonUtility.ToJson(value, prettyPrint: false) ?? "{}");

        public object Deserialize(Type targetType, ReadOnlySpan<byte> payload) =>
            JsonUtility.FromJson(Utf8.GetString(payload), targetType);
    }

    public sealed class TransactionalSlotStoreOptions
    {
        public string SaveDirectory { get; set; }
        public string SlotFileNamePattern { get; set; } = "Slot_{0}.zebin";
        public string LockFilePrefix { get; set; } = ".ze-slot-";
        public bool UseCrossProcessLock { get; set; } = true;
        public Func<int, string, SlotTransactionProfile> ProfileFactory { get; set; }
    }

    /// <summary>
    /// Unified single-slot transactional store combining in-process and optional cross-process locking,
    /// crash-safe journaled atomic publishing, startup recovery, fail-closed write protection, and
    /// pluggable <see cref="ISlotCodec"/>. Reads inspect the canonical live slot directly (never
    /// unpublished candidates) and observe either the prior snapshot or an atomically replaced one.
    /// </summary>
    public sealed class TransactionalSlotStore
    {
        private readonly TransactionalSlotStoreOptions _options;
        private readonly SlotCodecRegistry _codecs;
        private readonly ISlotTransactionStorage _storage;
        private readonly SlotWriteProtectionGate _writeProtection;
        private readonly IndexedSlotLocks _locks;
        private readonly SlotTransactionCoordinator _coordinator;
        private readonly Dictionary<int, List<(string Path, string Sha, OsFileIdentity? Id)>> _ownedOrphanedStaging =
            new Dictionary<int, List<(string, string, OsFileIdentity?)>>();
        internal Action<Stream, ArraySegment<byte>> CandidateStreamWriteOverrideForTests;
        internal Action<string> BeforeStagingPromoteForTests;
        internal bool SimulateCandidateCleanupFailureForTests;

        public TransactionalSlotStore(string saveDirectory, ISlotCodec codec, string slotFileNamePattern = "Slot_{0}.zebin")
            : this(new TransactionalSlotStoreOptions { SaveDirectory = saveDirectory, SlotFileNamePattern = slotFileNamePattern },
                new SlotCodecRegistry(codec ?? throw new ArgumentNullException(nameof(codec))))
        { }

        public TransactionalSlotStore(
            TransactionalSlotStoreOptions options,
            SlotCodecRegistry codecs,
            ISlotTransactionStorage storage = null,
            SlotWriteProtectionGate writeProtection = null)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrWhiteSpace(options.SaveDirectory)) throw new ArgumentException("SaveDirectory is required.", nameof(options));
            _codecs = codecs ?? throw new ArgumentNullException(nameof(codecs));
            if (_codecs.WriteCodec.MaxSupportedSchemaVersion <= 0)
                throw new ArgumentOutOfRangeException(nameof(codecs), "WriteCodec.MaxSupportedSchemaVersion must be positive.");

            _storage = storage ?? new FileSlotTransactionStorage();
            _writeProtection = writeProtection ?? new SlotWriteProtectionGate();
            _locks = new IndexedSlotLocks(options.LockFilePrefix ?? ".ze-slot-");
            _coordinator = new SlotTransactionCoordinator(_storage, _writeProtection);
        }

        public SlotCodecRegistry Codecs => _codecs;
        public SlotWriteProtectionGate WriteProtection => _writeProtection;
        public ISlotTransactionStorage Storage => _storage;
        public IndexedSlotLocks Locks => _locks;
        public int MaxSupportedSchemaVersion => _codecs.WriteCodec.MaxSupportedSchemaVersion;

        public string GetSlotId(int slotIndex) => "slot-" + slotIndex.ToString(CultureInfo.InvariantCulture);

        public string GetSlotPath(int slotIndex)
        {
            if (slotIndex < 0) throw new ArgumentOutOfRangeException(nameof(slotIndex));
            return Path.Combine(_options.SaveDirectory, string.Format(CultureInfo.InvariantCulture, _options.SlotFileNamePattern ?? "Slot_{0}.zebin", slotIndex));
        }

        public SlotTransactionRecoveryResult Recover(int slotIndex)
        {
            string slotId = GetSlotId(slotIndex), livePath = GetSlotPath(slotIndex);
            using var lockScope = AcquireSlotLock(slotIndex, livePath, out bool acquired);
            if (!acquired || (_options.UseCrossProcessLock && !lockScope.HasCrossProcessExclusiveLock))
                return new SlotTransactionRecoveryResult { IsTransient = true, Error = FormatLockError(lockScope, "during recovery") };

            SlotImageLoadResult loaded = SlotImage.LoadFromFile(livePath);
            if (loaded.IsTransient) return new SlotTransactionRecoveryResult { IsTransient = true, Error = loaded.Error };
            if (loaded.IsLoaded)
            {
                SlotProbeResult probe = ProbeImageEnforcingSchemaCeiling(loaded.Image);
                if (probe.IsFutureSchema)
                {
                    _writeProtection.ProtectUnknownSchemaPreservingDeletionPending(slotId, probe.Error);
                    return new SlotTransactionRecoveryResult { IsReadOnly = true, Error = probe.Error };
                }
            }

            SlotTransactionProfile profile = _options.ProfileFactory?.Invoke(slotIndex, livePath);
            SlotTransactionRecoveryResult rec = CreateRecovery(slotIndex, profile)
                .Recover(slotId, livePath, ValidateFileThrowingOnTransient, ReadMarkerThrowingOnTransient);
            if (rec.Success) TryCleanupVerifiedOrphanedStaging(slotIndex, livePath, profile);
            return rec;
        }

        public SlotTransactionResult Commit(
            int slotIndex,
            FrozenSlotChangeSet changes,
            bool allowProtectedSlotWrite = false,
            CancellationToken cancellationToken = default)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            if (changes.SchemaVersion > MaxSupportedSchemaVersion)
                throw new ArgumentOutOfRangeException(nameof(changes), $"SchemaVersion {changes.SchemaVersion} exceeds MaxSupportedSchemaVersion {MaxSupportedSchemaVersion}.");

            string slotId = GetSlotId(slotIndex), livePath = GetSlotPath(slotIndex);
            using var lockScope = AcquireSlotLock(slotIndex, livePath, out bool acquired);
            if (!acquired || (_options.UseCrossProcessLock && !lockScope.HasCrossProcessExclusiveLock))
                return new SlotTransactionResult { Status = SlotTransactionStatus.Deferred, Error = FormatLockError(lockScope, null) };

            SlotImageLoadResult preCommitLive = SlotImage.LoadFromFile(livePath);
            if (preCommitLive.IsTransient) return new SlotTransactionResult { Status = SlotTransactionStatus.Deferred, Error = preCommitLive.Error, Cause = preCommitLive.Cause };
            if (!preCommitLive.IsMissing && !preCommitLive.IsLoaded) return new SlotTransactionResult { Status = SlotTransactionStatus.Failed, Error = preCommitLive.Error, Cause = preCommitLive.Cause };

            SlotImage preCommitImage = preCommitLive.IsLoaded ? preCommitLive.Image : null;
            long preCommitSequence = 0L;
            if (preCommitImage != null)
            {
                SlotProbeResult probe = ProbeImageEnforcingSchemaCeiling(preCommitImage);
                if (probe.IsFutureSchema)
                {
                    _writeProtection.ProtectUnknownSchemaPreservingDeletionPending(slotId, probe.Error);
                    return new SlotTransactionResult { Status = SlotTransactionStatus.ReadOnly, Error = probe.Error };
                }
                if (!probe.IsReadable && !changes.ClearExistingEntries)
                    return new SlotTransactionResult { Status = SlotTransactionStatus.Failed, Error = $"Cannot apply incremental commit over unreadable live slot ({probe.Status}): {probe.Error}" };
                if (probe.IsReadable && !changes.ClearExistingEntries && probe.SchemaVersion > changes.SchemaVersion)
                    return new SlotTransactionResult { Status = SlotTransactionStatus.Failed, Error = $"Refusing implicit schema downgrade from v{probe.SchemaVersion} to v{changes.SchemaVersion} without ClearExistingEntries." };
                preCommitSequence = probe.TransactionMetadata?.SlotTransactionSequence ?? 0L;
            }

            SlotTransactionProfile profile = _options.ProfileFactory?.Invoke(slotIndex, livePath);
            if (!TryCleanupVerifiedOrphanedStaging(slotIndex, livePath, profile))
                return new SlotTransactionResult { Status = SlotTransactionStatus.Deferred, Error = "Previous orphaned staging cleanup is temporarily unavailable." };

            string expectedCandidateSha = null, orphanedStageFile = null, orphanedStageSha = null;
            SlotTransactionMarker expectedCandidateMarker = null;
            return _coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = slotId,
                LegacySlotIndex = slotIndex,
                LivePath = livePath,
                TargetSaveSchemaVersion = changes.SchemaVersion,
                AllowProtectedSlotWrite = allowProtectedSlotWrite,
                CancellationToken = cancellationToken,
                DeferOnTransientIo = true,
                Profile = profile,
                ExpectedBaseLiveSha256 = preCommitImage != null ? preCommitImage.Sha256 : SlotTransactionPaths.MissingDigest,
                SkipCopyLiveToCandidate = true,
                ReadLiveTransactionSequence = path => SlotTransactionPaths.PathComparer.Equals(path, livePath) ? preCommitSequence : ReadLiveSequenceThrowingOnTransient(path),
                WriteCandidate = (candidatePath, marker) => WriteCandidateFile(slotIndex, preCommitImage, livePath, candidatePath, changes, marker, out expectedCandidateSha, out expectedCandidateMarker, out orphanedStageFile, out orphanedStageSha),
                ValidateSlot = ValidateFileThrowingOnTransient,
                ValidateCandidateWithSha = (string candidatePath, out string sha) => ValidateCandidateFileWithSha(candidatePath, expectedCandidateSha, expectedCandidateMarker, out sha),
                GetExpectedCandidateSha256 = () => expectedCandidateSha,
                TryGetOwnedOrphanedStaging = (out string fileName, out string sha256) => { fileName = orphanedStageFile; sha256 = orphanedStageSha; return !string.IsNullOrEmpty(fileName) && VerifiedFileIO.IsSha256Hex(sha256); },
                InspectSlot = InspectFileForTransaction
            });
        }

        public SlotImageLoadResult LoadImage(int slotIndex) => SlotImage.LoadFromFile(GetSlotPath(slotIndex));

        public SlotProbeResult Probe(int slotIndex)
        {
            SlotImageLoadResult loaded = LoadImage(slotIndex);
            if (loaded.IsMissing) return new SlotProbeResult(SlotReadStatus.Missing);
            if (loaded.IsTransient) return new SlotProbeResult(SlotReadStatus.TransientUnavailable, error: loaded.Error, cause: loaded.Cause);
            if (!loaded.IsLoaded) return new SlotProbeResult(SlotReadStatus.Corrupt, error: loaded.Error, cause: loaded.Cause);
            return ProbeImageEnforcingSchemaCeiling(loaded.Image);
        }

        public SlotReadResult<T> Read<T>(int slotIndex, string key) => ReadWithImage(slotIndex, img => _codecs.Read<T>(img, key));
        public SlotReadResult<bool> KeyExists(int slotIndex, string key) => ReadWithImage(slotIndex, img => _codecs.KeyExists(img, key));
        public SlotReadResult<string[]> GetKeys(int slotIndex) => ReadWithImage(slotIndex, img => _codecs.GetKeys(img));

        private SlotReadResult<T> ReadWithImage<T>(int slotIndex, Func<SlotImage, SlotReadResult<T>> reader)
        {
            SlotImageLoadResult loaded = LoadImage(slotIndex);
            if (loaded.IsMissing) return SlotReadResult<T>.Missing();
            if (loaded.IsTransient) return SlotReadResult<T>.Transient(loaded.Error, loaded.Cause);
            if (!loaded.IsLoaded) return SlotReadResult<T>.Corrupt(loaded.Error, loaded.Cause);

            SlotProbeResult probe = ProbeImageEnforcingSchemaCeiling(loaded.Image);
            return probe.IsFutureSchema ? SlotReadResult<T>.FutureSchema(probe.Error) : reader(loaded.Image);
        }

        private SlotProbeResult ProbeImageEnforcingSchemaCeiling(SlotImage image)
        {
            SlotProbeResult probe = _codecs.Probe(image);
            if (probe.IsReadable && probe.SchemaVersion > MaxSupportedSchemaVersion)
                return new SlotProbeResult(SlotReadStatus.UnsupportedFutureSchema, probe.FormatId, probe.SchemaVersion,
                    error: $"Slot schema version {probe.SchemaVersion} exceeds store supported version {MaxSupportedSchemaVersion}.");
            return probe;
        }

        private SlotTransactionRecovery CreateRecovery(int slotIndex, SlotTransactionProfile profile) =>
            new SlotTransactionRecovery(_storage, _writeProtection, new SlotRecoveryOptions
            {
                Profile = profile,
                DeferOnTransientIo = true,
                InspectSlot = InspectFileForTransaction,
                IsSchemaVersionSupported = v => v > 0 && v <= MaxSupportedSchemaVersion,
                MatchJournalSlot = (j, sid) => SlotTransactionJournalValidator.MatchesSlotIdentity(j, sid, slotIndex)
            });

        private IndexedSlotLocks.SlotExclusionScope AcquireSlotLock(int slotIndex, string livePath, out bool acquired)
        {
            acquired = _locks.TryAcquireSlotExclusiveLock(slotIndex, livePath, nonBlocking: false,
                acquireCrossProcessFileLock: _options.UseCrossProcessLock, out var scope);
            return scope;
        }

        private static string FormatLockError(IndexedSlotLocks.SlotExclusionScope scope, string suffix)
        {
            string baseMsg = scope != null && scope.BusyByOtherProcess
                ? "Another process holds the exclusive slot lock"
                : "Exclusive slot lock could not be acquired";
            return string.IsNullOrEmpty(suffix) ? baseMsg + "." : $"{baseMsg} {suffix}.";
        }

        private void WriteCandidateFile(
            int slotIndex, SlotImage baseImage, string livePath, string candidatePath, FrozenSlotChangeSet changes, SlotTransactionMarker marker,
            out string encodedSha256, out SlotTransactionMarker expectedMarker, out string orphanedStageFile, out string orphanedStageSha)
        {
            orphanedStageFile = null; orphanedStageSha = null;
            using var encoded = new MemoryStream(baseImage != null ? Math.Max(256, baseImage.Length) : 256);
            _codecs.Encode(changes.ClearExistingEntries ? null : baseImage, changes.WithTransactionMetadata(marker?.ToCoreMetadata()), encoded);
            ArraySegment<byte> buffer = encoded.TryGetBuffer(out ArraySegment<byte> seg) ? seg : new ArraySegment<byte>(encoded.ToArray());
            using (var sha = SHA256.Create())
                encodedSha256 = VerifiedFileIO.ToLowerHex(sha.ComputeHash(buffer.Array, buffer.Offset, buffer.Count));
            expectedMarker = marker;

            string dir = Path.GetDirectoryName(candidatePath) ?? string.Empty;
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(dir));
            string stagingPath = Path.Combine(dir, ".ze-stage." + (marker?.TransactionId ?? Guid.NewGuid().ToString("N")) + ".tmp");
            bool stagingExists = false, partialLeft = false;
            OsFileIdentity stagingId = default;
            string partialSha = null;
            try
            {
                HandleBoundFileOps.WriteCreateNewStagingFile(
                    stagingPath, buffer, out stagingExists, out partialLeft, out stagingId, out partialSha,
                    CandidateStreamWriteOverrideForTests, SimulateCandidateCleanupFailureForTests);
            }
            catch
            {
                if (partialLeft && VerifiedFileIO.IsSha256Hex(partialSha))
                    TrackOwnedOrphanedStaging(slotIndex, stagingPath, partialSha, stagingId, out orphanedStageFile, out orphanedStageSha);
                throw;
            }
            if (stagingExists)
                throw new SlotForeignArtifactException($"Unexpected existing staging artifact at '{stagingPath}'; preserving for arbitration.");

            BeforeStagingPromoteForTests?.Invoke(stagingPath);
            AtomicCreateOutcome promote = AtomicFileOps.TryCreateOnly(
                stagingPath, candidatePath, persistDirectory: false, forcePosixPolicyForTests: false, expectedSourceSha256: encodedSha256);
            if (!promote.Succeeded)
            {
                bool sourceMismatch = AtomicFileOps.IsSourceMismatch(promote.Cause);
                if (!promote.DestinationCreated && !sourceMismatch)
                {
                    VerifiedFileMutationStatus clean = SimulateCandidateCleanupFailureForTests
                        ? VerifiedFileMutationStatus.TransientUnavailable
                        : TryRetireVerifiedStaging(stagingPath, encodedSha256, stagingId.IsValid ? stagingId : (OsFileIdentity?)null);
                    if (clean == VerifiedFileMutationStatus.TransientUnavailable)
                        TrackOwnedOrphanedStaging(slotIndex, stagingPath, encodedSha256, stagingId, out orphanedStageFile, out orphanedStageSha);
                }
                if (sourceMismatch || promote.Cause is InvalidDataException ||
                    (promote.Cause is IOException ioEx && ((ioEx.HResult & 0xFFFF) == 80 || (ioEx.HResult & 0xFFFF) == 183)))
                    throw new SlotForeignArtifactException($"Unexpected existing or altered candidate artifact at '{candidatePath}'; preserving for arbitration.", promote.Cause);
                throw promote.Cause ?? new IOException(promote.Error ?? $"Failed to promote staged candidate to '{candidatePath}'.");
            }
        }

        private void TrackOwnedOrphanedStaging(int slotIndex, string path, string sha, OsFileIdentity id, out string fileName, out string outSha)
        {
            fileName = Path.GetFileName(path); outSha = sha;
            if (!_ownedOrphanedStaging.TryGetValue(slotIndex, out var list)) _ownedOrphanedStaging[slotIndex] = list = new List<(string, string, OsFileIdentity?)>();
            list.Add((path, sha, id.IsValid ? id : (OsFileIdentity?)null));
        }

        private bool TryCleanupVerifiedOrphanedStaging(int slotIndex, string livePath, SlotTransactionProfile profile)
        {
            SlotTransactionJournal prev = null;
            try { prev = (profile ?? (ISlotTransactionJournalStore)new SlotTransactionJournalStore(livePath, _storage)).Read(); } catch { }
            if (prev != null && prev.State == SlotTransactionState.Aborted &&
                !string.IsNullOrEmpty(prev.TransactionId) &&
                StringComparer.Ordinal.Equals(prev.OrphanedStagingFileName, ".ze-stage." + prev.TransactionId + ".tmp") &&
                VerifiedFileIO.IsSha256Hex(prev.OrphanedStagingSha256))
            {
                string path = Path.Combine(Path.GetDirectoryName(livePath) ?? _options.SaveDirectory, prev.OrphanedStagingFileName);
                if (!SlotTransactionCoordinator.AliasesAnyPath(path, livePath, SlotTransactionPaths.Journal(livePath)) &&
                    TryRetireVerifiedStaging(path, prev.OrphanedStagingSha256, null) == VerifiedFileMutationStatus.TransientUnavailable)
                    return false;
            }
            if (_ownedOrphanedStaging.TryGetValue(slotIndex, out var list))
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    if (TryRetireVerifiedStaging(list[i].Path, list[i].Sha, list[i].Id) != VerifiedFileMutationStatus.TransientUnavailable)
                        list.RemoveAt(i);
                }
            }
            return true;
        }

        private VerifiedFileMutationStatus TryRetireVerifiedStaging(string stagingPath, string expectedSha256, OsFileIdentity? expectedIdentity) =>
            HandleBoundFileOps.TryDeleteVerifiedStagingFile(stagingPath, expectedSha256, expectedIdentity);

        private SlotContentStatus InspectFileForTransaction(string path) =>
            InspectFileDetailed(path, out _, out _);

        private SlotContentStatus InspectFileDetailed(string path, out SlotImage loadedImage, out Exception transientCause)
        {
            loadedImage = null; transientCause = null;
            SlotImageLoadResult loaded = SlotImage.LoadFromFile(path);
            if (loaded.IsTransient) { transientCause = loaded.Cause; return SlotContentStatus.TransientUnavailable; }
            if (!loaded.IsLoaded) return SlotContentStatus.InvalidCorrupt;

            loadedImage = loaded.Image;
            SlotValidationResult validation = _codecs.Validate(loadedImage);
            if (validation.IsTransient) { transientCause = validation.Cause; return SlotContentStatus.TransientUnavailable; }
            if (validation.IsFutureSchema || (validation.IsValid && validation.SchemaVersion > MaxSupportedSchemaVersion))
                return SlotContentStatus.UnsupportedFutureSchema;
            return validation.IsValid ? SlotContentStatus.Valid : SlotContentStatus.InvalidCorrupt;
        }

        private bool ValidateCandidateFileWithSha(string candidatePath, string expectedSha256, SlotTransactionMarker expectedMarker, out string sha256)
        {
            sha256 = null;
            SlotContentStatus status = InspectFileDetailed(candidatePath, out SlotImage img, out Exception transient);
            if (status == SlotContentStatus.TransientUnavailable) throw transient ?? new IOException($"Slot file '{candidatePath}' is temporarily unavailable.");
            if (img != null && !string.IsNullOrEmpty(expectedSha256) && !SlotTransactionPaths.DigestEquals(img.Sha256, expectedSha256))
                throw new SlotForeignArtifactException($"Candidate artifact at '{candidatePath}' digest disagreed with encoded payload; preserving for arbitration.");
            if (status != SlotContentStatus.Valid) return false;
            if (expectedMarker != null)
            {
                SlotTransactionMetadata actual = ProbeImageEnforcingSchemaCeiling(img).TransactionMetadata;
                if (actual == null ||
                    actual.SlotTransactionSequence != expectedMarker.SlotTransactionSequence ||
                    actual.SaveSchemaVersion != expectedMarker.SaveSchemaVersion ||
                    (!string.IsNullOrEmpty(expectedMarker.TransactionId) && !StringComparer.Ordinal.Equals(actual.TransactionId, expectedMarker.TransactionId)) ||
                    (!string.IsNullOrEmpty(expectedMarker.SlotId) && !StringComparer.Ordinal.Equals(actual.SlotId, expectedMarker.SlotId)) ||
                    (!string.IsNullOrEmpty(expectedMarker.BaseLiveSha256) && !SlotTransactionPaths.DigestEquals(actual.BaseLiveSha256, expectedMarker.BaseLiveSha256)))
                {
                    throw new SlotForeignArtifactException($"Candidate artifact at '{candidatePath}' transaction marker disagreed with current transaction; preserving for arbitration.");
                }
            }
            sha256 = img.Sha256;
            return true;
        }

        private bool ValidateFileThrowingOnTransient(string path)
        {
            SlotContentStatus status = InspectFileDetailed(path, out _, out Exception transient);
            if (status == SlotContentStatus.TransientUnavailable) throw transient ?? new IOException($"Slot file '{path}' is temporarily unavailable.");
            return status == SlotContentStatus.Valid;
        }

        private long ReadLiveSequenceThrowingOnTransient(string livePath) =>
            ReadMarkerThrowingOnTransient(livePath)?.SlotTransactionSequence ?? 0L;

        private SlotTransactionMarker ReadMarkerThrowingOnTransient(string path)
        {
            SlotImageLoadResult loaded = SlotImage.LoadFromFile(path);
            if (loaded.IsMissing) return null;
            if (loaded.IsTransient || !loaded.IsLoaded) throw loaded.Cause ?? new IOException(loaded.Error);

            SlotProbeResult probe = ProbeImageEnforcingSchemaCeiling(loaded.Image);
            if (probe.IsTransient) throw probe.Cause ?? new IOException(probe.Error);
            if (probe.IsFutureSchema) throw new InvalidDataException(probe.Error);
            return probe.IsReadable ? SlotTransactionMarker.FromCoreMetadata(probe.TransactionMetadata) : null;
        }
    }
}
