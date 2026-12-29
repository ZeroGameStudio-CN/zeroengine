using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ZeroEngine.Multiplayer.Local
{
    /// <summary>
    /// Cross-process file-backed <see cref="ILocalRoomDirectoryStore"/> using atomic temporary-file
    /// writes + move/replace per normalized room code and room id hash. Enables separate OS processes
    /// to discover and join rooms solely by 6–8 character room code without pre-sharing RoomId or endpoint.
    /// Zero UnityEngine dependencies (strictly netstandard2.1 / C# 9.0).
    /// </summary>
    public sealed class FileLocalRoomDirectoryStore : ILocalRoomDirectoryStore
    {
        private const string FormatHeader = "ze_local_room_v1";
        private const int MaximumEntryFileBytes = 64 * 1024;
        private const int DefaultMaxCollisionAttempts = 16;
        private const int FileIoRetryAttempts = 6;
        private const int FileIoRetryDelayMs = 8;

        private readonly string _rootDirectory;
        private readonly string _codesDirectory;
        private readonly string _roomsDirectory;
        private readonly long _defaultTtlMs;
        private readonly long _staleTempAgeMs;
        private readonly Func<long> _utcNowUnixMs;

        public FileLocalRoomDirectoryStore(
            string rootDirectory,
            TimeSpan? defaultTtl = null,
            TimeSpan? staleTempFileAge = null,
            Func<long> utcNowUnixMsProvider = null)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
            {
                throw new ArgumentException("Root directory must be provided.", nameof(rootDirectory));
            }

            TimeSpan resolvedTtl = defaultTtl ?? TimeSpan.FromMinutes(5);
            if (resolvedTtl <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(defaultTtl));
            }

            TimeSpan resolvedStaleAge = staleTempFileAge ?? TimeSpan.FromSeconds(30);
            if (resolvedStaleAge < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(staleTempFileAge));
            }

            _rootDirectory = Path.GetFullPath(rootDirectory.Trim());
            _codesDirectory = Path.Combine(_rootDirectory, "codes");
            _roomsDirectory = Path.Combine(_rootDirectory, "rooms");
            _defaultTtlMs = (long)resolvedTtl.TotalMilliseconds;
            _staleTempAgeMs = (long)resolvedStaleAge.TotalMilliseconds;
            _utcNowUnixMs = utcNowUnixMsProvider ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

            EnsureDirectories();
        }

        public string RootDirectory => _rootDirectory;

        /// <summary>
        /// Publishes a room entry while automatically retrying on room-code collision using
        /// <paramref name="codeGenerator"/> (or <see cref="RoomCodeUtility.Generate"/> by default).
        /// </summary>
        public OperationResult<LocalDirectoryRoomEntry> PublishWithUniqueCode(
            LocalDirectoryRoomEntry template,
            Func<string> codeGenerator = null,
            int maxAttempts = DefaultMaxCollisionAttempts)
        {
            if (maxAttempts < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxAttempts));
            }

            Func<string> generator = codeGenerator ?? (() => RoomCodeUtility.Generate(RoomCodeUtility.DefaultLength));
            OperationResult<LocalDirectoryRoomEntry> lastFailure = OperationResult<LocalDirectoryRoomEntry>.Failure(
                MultiplayerErrorCode.RoomCodeAmbiguous,
                "multiplayer.local.room_code_collision");

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                string candidate = generator();
                LocalDirectoryRoomEntry candidateEntry = template.WithRoomCode(candidate);
                OperationResult<LocalDirectoryRoomEntry> published = Publish(candidateEntry);
                if (published.Succeeded)
                {
                    return published;
                }

                lastFailure = published;
                if (published.ErrorCode != MultiplayerErrorCode.RoomCodeAmbiguous)
                {
                    return published;
                }
            }

            return lastFailure;
        }

        public OperationResult<LocalDirectoryRoomEntry> Publish(LocalDirectoryRoomEntry entry)
        {
            return WriteEntry(entry, allowCodeOverwriteOfSameRoom: true);
        }

        public OperationResult<LocalDirectoryRoomEntry> Update(LocalDirectoryRoomEntry entry)
        {
            return WriteEntry(entry, allowCodeOverwriteOfSameRoom: true);
        }

        public OperationResult Remove(RoomId roomId)
        {
            if (roomId.IsEmpty)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.room_id_invalid");
            }

            EnsureDirectories();
            string roomPath = GetRoomFilePath(roomId);
            if (TryReadEntryFile(roomPath, out LocalDirectoryRoomEntry existing) &&
                !string.IsNullOrEmpty(existing.RoomCode))
            {
                TryDeleteCodeFileIfOwned(existing.RoomCode, roomId);
            }

            TryDeleteFile(roomPath);
            return OperationResult.Success();
        }

        public bool TryFindByCode(string roomCode, out LocalDirectoryRoomEntry entry)
        {
            entry = default;
            if (!RoomCodeUtility.TryNormalize(roomCode, out string normalizedCode))
            {
                return false;
            }

            EnsureDirectories();
            long now = _utcNowUnixMs();
            string codePath = GetCodeFilePath(normalizedCode);
            if (!TryReadEntryFile(codePath, out LocalDirectoryRoomEntry found))
            {
                return false;
            }

            if (found.IsExpiredAt(now))
            {
                TryDeleteFile(codePath);
                return false;
            }

            if (!string.Equals(found.RoomCode, normalizedCode, StringComparison.Ordinal))
            {
                return false;
            }

            entry = found;
            return true;
        }

        public bool TryFindByRoomId(RoomId roomId, out LocalDirectoryRoomEntry entry)
        {
            entry = default;
            if (roomId.IsEmpty)
            {
                return false;
            }

            EnsureDirectories();
            long now = _utcNowUnixMs();
            string roomPath = GetRoomFilePath(roomId);
            if (!TryReadEntryFile(roomPath, out LocalDirectoryRoomEntry found))
            {
                return false;
            }

            if (found.IsExpiredAt(now))
            {
                TryDeleteFile(roomPath);
                if (!string.IsNullOrEmpty(found.RoomCode))
                {
                    TryDeleteCodeFileIfOwned(found.RoomCode, found.RoomId);
                }

                return false;
            }

            entry = found;
            return true;
        }

        public IReadOnlyList<LocalDirectoryRoomEntry> ListPublic()
        {
            EnsureDirectories();
            long now = _utcNowUnixMs();
            List<LocalDirectoryRoomEntry> results = new List<LocalDirectoryRoomEntry>();
            string[] files;
            try
            {
                files = Directory.GetFiles(_roomsDirectory, "*.room");
            }
            catch (IOException)
            {
                return Array.Empty<LocalDirectoryRoomEntry>();
            }
            catch (UnauthorizedAccessException)
            {
                return Array.Empty<LocalDirectoryRoomEntry>();
            }

            for (int i = 0; i < files.Length; i++)
            {
                string path = files[i];
                if (!TryReadEntryFile(path, out LocalDirectoryRoomEntry item))
                {
                    continue;
                }

                if (item.IsExpiredAt(now))
                {
                    TryDeleteFile(path);
                    if (!string.IsNullOrEmpty(item.RoomCode))
                    {
                        TryDeleteCodeFileIfOwned(item.RoomCode, item.RoomId);
                    }

                    continue;
                }

                if (item.Visibility == RoomVisibility.Public && item.IsJoinable && !item.IsClosed)
                {
                    results.Add(item);
                }
            }

            results.Sort((left, right) => StringComparer.Ordinal.Compare(left.RoomId.Value, right.RoomId.Value));
            return results.AsReadOnly();
        }

        public int PruneExpired(long? utcNowUnixMs = null)
        {
            EnsureDirectories();
            long now = utcNowUnixMs ?? _utcNowUnixMs();
            int pruned = 0;
            pruned += PruneDirectory(_roomsDirectory, now, pruneCodePeer: true);
            pruned += PruneDirectory(_codesDirectory, now, pruneCodePeer: false);
            return pruned;
        }

        private OperationResult<LocalDirectoryRoomEntry> WriteEntry(
            LocalDirectoryRoomEntry entry,
            bool allowCodeOverwriteOfSameRoom)
        {
            if (!entry.HasValidIdentity)
            {
                return OperationResult<LocalDirectoryRoomEntry>.Failure(
                    MultiplayerErrorCode.InvalidArgument,
                    "multiplayer.local.directory_entry_invalid");
            }

            string normalizedCode = string.Empty;
            if (!string.IsNullOrEmpty(entry.RoomCode))
            {
                if (!RoomCodeUtility.TryNormalize(entry.RoomCode, out normalizedCode))
                {
                    return OperationResult<LocalDirectoryRoomEntry>.Failure(
                        MultiplayerErrorCode.InvalidArgument,
                        "multiplayer.local.room_code_invalid",
                        entry.RoomCode);
                }
            }

            EnsureDirectories();
            long now = _utcNowUnixMs();
            string previousCode = string.Empty;
            string roomPath = GetRoomFilePath(entry.RoomId);
            if (TryReadEntryFile(roomPath, out LocalDirectoryRoomEntry previousEntry))
            {
                previousCode = previousEntry.RoomCode;
            }

            string activeCode = entry.IsClosed ? string.Empty : normalizedCode;
            LocalDirectoryRoomEntry normalized = NormalizeTimestamps(entry, activeCode, now);
            byte[] payload = SerializeEntry(normalized);

            if (!string.IsNullOrEmpty(activeCode))
            {
                string codePath = GetCodeFilePath(activeCode);
                OperationResult codeClaim = ClaimOrReplaceCodeFile(
                    codePath,
                    normalized.RoomId,
                    payload,
                    now,
                    allowCodeOverwriteOfSameRoom);
                if (!codeClaim.Succeeded)
                {
                    return OperationResult<LocalDirectoryRoomEntry>.FromFailure(codeClaim);
                }
            }

            if (!TryWriteFileAtomicReplace(roomPath, payload))
            {
                if (!string.IsNullOrEmpty(activeCode) &&
                    !string.Equals(previousCode, activeCode, StringComparison.Ordinal))
                {
                    TryDeleteCodeFileIfOwned(activeCode, normalized.RoomId);
                }

                return OperationResult<LocalDirectoryRoomEntry>.Failure(
                    MultiplayerErrorCode.CreateFailed,
                    "multiplayer.local.directory_write_failed");
            }

            if (!string.IsNullOrEmpty(previousCode) &&
                !string.Equals(previousCode, activeCode, StringComparison.Ordinal))
            {
                TryDeleteCodeFileIfOwned(previousCode, normalized.RoomId);
            }

            return OperationResult<LocalDirectoryRoomEntry>.Success(normalized);
        }

        private OperationResult ClaimOrReplaceCodeFile(
            string codePath,
            RoomId roomId,
            byte[] payload,
            long now,
            bool allowSameRoomOverwrite)
        {
            if (TryReadEntryFile(codePath, out LocalDirectoryRoomEntry existing))
            {
                bool expired = existing.IsExpiredAt(now);
                bool sameRoom = existing.RoomId == roomId;
                if (!expired && (!sameRoom || !allowSameRoomOverwrite))
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.RoomCodeAmbiguous,
                        "multiplayer.local.room_code_collision",
                        existing.RoomCode);
                }

                if (!TryWriteFileAtomicReplace(codePath, payload))
                {
                    // Another process may have raced us; re-check ownership.
                    if (TryReadEntryFile(codePath, out LocalDirectoryRoomEntry competitor) &&
                        !competitor.IsExpiredAt(now) &&
                        competitor.RoomId != roomId)
                    {
                        return OperationResult.Failure(
                            MultiplayerErrorCode.RoomCodeAmbiguous,
                            "multiplayer.local.room_code_collision",
                            competitor.RoomCode);
                    }

                    return OperationResult.Failure(
                        MultiplayerErrorCode.CreateFailed,
                        "multiplayer.local.directory_write_failed");
                }

                return OperationResult.Success();
            }

            string tempPath = WriteTempFile(_codesDirectory, "code", payload);
            if (string.IsNullOrEmpty(tempPath))
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.CreateFailed,
                    "multiplayer.local.directory_write_failed");
            }

            try
            {
                // 2-argument File.Move fails atomically if another OS process already created codePath.
                File.Move(tempPath, codePath);
                tempPath = null;
                return OperationResult.Success();
            }
            catch (IOException)
            {
                bool canReplace = false;
                if (TryReadEntryFile(codePath, out LocalDirectoryRoomEntry winner))
                {
                    bool expired = winner.IsExpiredAt(now);
                    bool sameRoom = winner.RoomId == roomId;
                    if (!expired && (!sameRoom || !allowSameRoomOverwrite))
                    {
                        return OperationResult.Failure(
                            MultiplayerErrorCode.RoomCodeAmbiguous,
                            "multiplayer.local.room_code_collision",
                            winner.RoomCode);
                    }

                    canReplace = true;
                }
                else if (!File.Exists(codePath) || IsFileOlderThan(codePath, now, _staleTempAgeMs))
                {
                    canReplace = true;
                }

                if (!canReplace)
                {
                    return OperationResult.Failure(
                        MultiplayerErrorCode.RoomCodeAmbiguous,
                        "multiplayer.local.room_code_collision");
                }

                if (TryReplaceFromTemp(tempPath, codePath))
                {
                    tempPath = null;
                    return OperationResult.Success();
                }

                return OperationResult.Failure(
                    MultiplayerErrorCode.RoomCodeAmbiguous,
                    "multiplayer.local.room_code_collision");
            }
            catch (UnauthorizedAccessException)
            {
                return OperationResult.Failure(
                    MultiplayerErrorCode.CreateFailed,
                    "multiplayer.local.directory_write_failed");
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath))
                {
                    TryDeleteFile(tempPath);
                }
            }
        }

        private bool TryWriteFileAtomicReplace(string targetPath, byte[] payload)
        {
            string directory = Path.GetDirectoryName(targetPath);
            string tempPath = WriteTempFile(directory, "entry", payload);
            if (string.IsNullOrEmpty(tempPath))
            {
                return false;
            }

            try
            {
                if (TryReplaceFromTemp(tempPath, targetPath))
                {
                    tempPath = null;
                    return true;
                }

                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath))
                {
                    TryDeleteFile(tempPath);
                }
            }
        }

        private static string WriteTempFile(string directory, string prefix, byte[] payload)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                string tempPath = Path.Combine(
                    directory,
                    prefix + "_" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (FileStream stream = new FileStream(
                        tempPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        4096,
                        FileOptions.WriteThrough))
                    {
                        stream.Write(payload, 0, payload.Length);
                        stream.Flush(true);
                    }

                    return tempPath;
                }
                catch (IOException)
                {
                    TryDeleteFile(tempPath);
                }
                catch (UnauthorizedAccessException)
                {
                    TryDeleteFile(tempPath);
                }
            }

            return null;
        }

        private static bool TryReplaceFromTemp(string tempPath, string targetPath)
        {
            for (int attempt = 0; attempt < FileIoRetryAttempts; attempt++)
            {
                try
                {
                    if (!File.Exists(targetPath))
                    {
                        File.Move(tempPath, targetPath);
                        return true;
                    }

                    try
                    {
                        File.Replace(tempPath, targetPath, null, true);
                        return true;
                    }
                    catch (PlatformNotSupportedException)
                    {
                        TryDeleteFile(targetPath);
                        File.Move(tempPath, targetPath);
                        return true;
                    }
                    catch (FileNotFoundException)
                    {
                        File.Move(tempPath, targetPath);
                        return true;
                    }
                }
                catch (IOException)
                {
                    if (attempt + 1 < FileIoRetryAttempts)
                    {
                        Thread.Sleep(FileIoRetryDelayMs);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt + 1 < FileIoRetryAttempts)
                    {
                        Thread.Sleep(FileIoRetryDelayMs);
                    }
                }
            }

            return false;
        }

        private int PruneDirectory(string directory, long nowUnixMs, bool pruneCodePeer)
        {
            int pruned = 0;
            string[] roomFiles;
            try
            {
                roomFiles = Directory.GetFiles(directory, "*.room");
            }
            catch (IOException)
            {
                return 0;
            }
            catch (UnauthorizedAccessException)
            {
                return 0;
            }

            for (int i = 0; i < roomFiles.Length; i++)
            {
                string path = roomFiles[i];
                if (TryReadEntryFile(path, out LocalDirectoryRoomEntry entry))
                {
                    if (entry.IsExpiredAt(nowUnixMs))
                    {
                        if (TryDeleteFile(path))
                        {
                            pruned++;
                        }

                        if (pruneCodePeer && !string.IsNullOrEmpty(entry.RoomCode))
                        {
                            TryDeleteCodeFileIfOwned(entry.RoomCode, entry.RoomId);
                        }
                    }
                }
                else if (IsFileOlderThan(path, nowUnixMs, _staleTempAgeMs))
                {
                    if (TryDeleteFile(path))
                    {
                        pruned++;
                    }
                }
            }

            string[] tempFiles;
            try
            {
                tempFiles = Directory.GetFiles(directory, "*.tmp");
            }
            catch (IOException)
            {
                return pruned;
            }
            catch (UnauthorizedAccessException)
            {
                return pruned;
            }

            for (int i = 0; i < tempFiles.Length; i++)
            {
                string tempPath = tempFiles[i];
                if (IsFileOlderThan(tempPath, nowUnixMs, _staleTempAgeMs) && TryDeleteFile(tempPath))
                {
                    pruned++;
                }
            }

            return pruned;
        }

        private static bool IsFileOlderThan(string path, long nowUnixMs, long thresholdMs)
        {
            try
            {
                DateTime writeUtc = File.GetLastWriteTimeUtc(path);
                long writeMs = new DateTimeOffset(DateTime.SpecifyKind(writeUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                return nowUnixMs - writeMs >= thresholdMs;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private void TryDeleteCodeFileIfOwned(string roomCode, RoomId ownerRoomId)
        {
            if (!RoomCodeUtility.TryNormalize(roomCode, out string normalizedCode))
            {
                return;
            }

            string codePath = GetCodeFilePath(normalizedCode);
            if (TryReadEntryFile(codePath, out LocalDirectoryRoomEntry current) && current.RoomId != ownerRoomId)
            {
                return;
            }

            TryDeleteFile(codePath);
        }

        private static bool TryDeleteFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                File.Delete(path);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private void EnsureDirectories()
        {
            Directory.CreateDirectory(_rootDirectory);
            Directory.CreateDirectory(_codesDirectory);
            Directory.CreateDirectory(_roomsDirectory);
        }

        private string GetCodeFilePath(string normalizedCode)
        {
            return Path.Combine(_codesDirectory, "code_" + normalizedCode + ".room");
        }

        private string GetRoomFilePath(RoomId roomId)
        {
            return Path.Combine(_roomsDirectory, "room_" + ComputeRoomIdHashHex(roomId.Value) + ".room");
        }

        private static string ComputeRoomIdHashHex(string roomIdValue)
        {
            byte[] input = Encoding.UTF8.GetBytes(roomIdValue ?? string.Empty);
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(input);
                char[] chars = new char[hash.Length * 2];
                const string Hex = "0123456789abcdef";
                for (int i = 0; i < hash.Length; i++)
                {
                    byte b = hash[i];
                    chars[i * 2] = Hex[b >> 4];
                    chars[i * 2 + 1] = Hex[b & 0x0F];
                }

                return new string(chars);
            }
        }

        private LocalDirectoryRoomEntry NormalizeTimestamps(
            LocalDirectoryRoomEntry entry,
            string activeCode,
            long now)
        {
            long created = entry.CreatedAtUnixMs > 0 ? entry.CreatedAtUnixMs : now;
            long updated = entry.UpdatedAtUnixMs > 0 ? entry.UpdatedAtUnixMs : now;
            long expires = entry.ExpiresAtUnixMs > 0 ? entry.ExpiresAtUnixMs : now + _defaultTtlMs;
            int processId = entry.HostProcessId > 0 ? entry.HostProcessId : TryGetCurrentProcessId();
            return new LocalDirectoryRoomEntry(
                entry.RoomId,
                entry.SessionId,
                entry.SessionGeneration,
                activeCode,
                entry.Host,
                entry.Address,
                entry.Port,
                entry.MemberCount,
                entry.MaxMembers,
                entry.BotCount,
                entry.Visibility,
                entry.IsJoinable,
                entry.IsClosed,
                entry.ClosedReason,
                entry.Topology,
                entry.PasswordAccess,
                entry.ProtocolVersion,
                entry.Compatibility,
                created,
                updated,
                expires,
                processId);
        }

        private static int TryGetCurrentProcessId()
        {
            try
            {
                return System.Diagnostics.Process.GetCurrentProcess().Id;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private static bool TryReadEntryFile(string path, out LocalDirectoryRoomEntry entry)
        {
            entry = default;
            for (int attempt = 0; attempt < FileIoRetryAttempts; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        return false;
                    }

                    using (FileStream stream = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (stream.Length <= 0 || stream.Length > MaximumEntryFileBytes)
                        {
                            return false;
                        }

                        byte[] buffer = new byte[stream.Length];
                        int totalRead = 0;
                        while (totalRead < buffer.Length)
                        {
                            int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                            if (read <= 0)
                            {
                                break;
                            }

                            totalRead += read;
                        }

                        string text = Encoding.UTF8.GetString(buffer, 0, totalRead);
                        return TryDeserializeEntry(text, out entry);
                    }
                }
                catch (FileNotFoundException)
                {
                    return false;
                }
                catch (DirectoryNotFoundException)
                {
                    return false;
                }
                catch (IOException)
                {
                    if (attempt + 1 < FileIoRetryAttempts)
                    {
                        Thread.Sleep(FileIoRetryDelayMs);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    if (attempt + 1 < FileIoRetryAttempts)
                    {
                        Thread.Sleep(FileIoRetryDelayMs);
                    }
                }
            }

            return false;
        }

        private static byte[] SerializeEntry(LocalDirectoryRoomEntry entry)
        {
            StringBuilder sb = new StringBuilder(512);
            AppendField(sb, "format", FormatHeader);
            AppendField(sb, "room_id", entry.RoomId.Value);
            AppendField(sb, "session_id", entry.SessionId.Value);
            AppendField(sb, "session_gen", entry.SessionGeneration.ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "room_code", entry.RoomCode);
            AppendField(sb, "host_id", entry.Host.Id.Value);
            AppendField(sb, "host_name", entry.Host.DisplayName);
            AppendField(sb, "address", entry.Address);
            AppendField(sb, "port", entry.Port.ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "members", entry.MemberCount.ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "max_members", entry.MaxMembers.ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "bots", entry.BotCount.ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "visibility", ((int)entry.Visibility).ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "joinable", entry.IsJoinable ? "1" : "0");
            AppendField(sb, "closed", entry.IsClosed ? "1" : "0");
            AppendField(sb, "closed_reason", ((int)entry.ClosedReason).ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "topology", ((int)entry.Topology).ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "locked", entry.PasswordAccess.IsLocked ? "1" : "0");
            if (entry.PasswordAccess.IsLocked)
            {
                AppendField(sb, "access_salt", entry.PasswordAccess.Salt);
                AppendField(sb, "access_verifier", entry.PasswordAccess.Verifier);
                AppendField(sb, "access_iterations", entry.PasswordAccess.Iterations.ToString(CultureInfo.InvariantCulture));
            }

            AppendField(sb, "protocol", entry.ProtocolVersion);
            AppendField(sb, "product", entry.Compatibility.ProductId);
            AppendField(sb, "game_protocol", entry.Compatibility.GameProtocolVersion);
            AppendField(sb, "content", entry.Compatibility.ContentRevision);
            AppendField(sb, "build", entry.Compatibility.BuildVersion);
            AppendField(sb, "game_room", entry.Compatibility.GameRoomId);
            AppendField(sb, "created_ms", entry.CreatedAtUnixMs.ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "updated_ms", entry.UpdatedAtUnixMs.ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "expires_ms", entry.ExpiresAtUnixMs.ToString(CultureInfo.InvariantCulture));
            AppendField(sb, "pid", entry.HostProcessId.ToString(CultureInfo.InvariantCulture));
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private static bool TryDeserializeEntry(string text, out LocalDirectoryRoomEntry entry)
        {
            entry = default;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.Ordinal);
            int index = 0;
            while (index < text.Length)
            {
                int newline = text.IndexOf('\n', index);
                string line = newline < 0 ? text.Substring(index) : text.Substring(index, newline - index);
                index = newline < 0 ? text.Length : newline + 1;

                if (line.Length > 0 && line[line.Length - 1] == '\r')
                {
                    line = line.Substring(0, line.Length - 1);
                }

                if (line.Length == 0)
                {
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    return false;
                }

                string key = line.Substring(0, eq);
                if (!TryUnescape(line.Substring(eq + 1), out string value))
                {
                    return false;
                }

                fields[key] = value;
            }

            if (!fields.TryGetValue("format", out string format) ||
                !string.Equals(format, FormatHeader, StringComparison.Ordinal))
            {
                return false;
            }

            string roomIdValue = GetField(fields, "room_id");
            string sessionIdValue = GetField(fields, "session_id");
            if (string.IsNullOrEmpty(roomIdValue) || string.IsNullOrEmpty(sessionIdValue))
            {
                return false;
            }

            if (!long.TryParse(GetField(fields, "session_gen"), NumberStyles.None, CultureInfo.InvariantCulture, out long sessionGen) ||
                sessionGen < 1 ||
                !ushort.TryParse(GetField(fields, "port"), NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) ||
                !int.TryParse(GetField(fields, "members"), NumberStyles.None, CultureInfo.InvariantCulture, out int members) ||
                !int.TryParse(GetField(fields, "max_members"), NumberStyles.None, CultureInfo.InvariantCulture, out int maxMembers) ||
                maxMembers < 1 ||
                !int.TryParse(GetField(fields, "bots"), NumberStyles.None, CultureInfo.InvariantCulture, out int bots) ||
                !int.TryParse(GetField(fields, "visibility"), NumberStyles.None, CultureInfo.InvariantCulture, out int visInt) ||
                !Enum.IsDefined(typeof(RoomVisibility), visInt) ||
                !int.TryParse(GetField(fields, "closed_reason"), NumberStyles.None, CultureInfo.InvariantCulture, out int closedReasonInt) ||
                !Enum.IsDefined(typeof(RoomClosedReason), (byte)closedReasonInt) ||
                !int.TryParse(GetField(fields, "topology"), NumberStyles.None, CultureInfo.InvariantCulture, out int topoInt) ||
                !Enum.IsDefined(typeof(SessionTopology), (byte)topoInt) ||
                !long.TryParse(GetField(fields, "created_ms"), NumberStyles.None, CultureInfo.InvariantCulture, out long createdMs) ||
                !long.TryParse(GetField(fields, "updated_ms"), NumberStyles.None, CultureInfo.InvariantCulture, out long updatedMs) ||
                !long.TryParse(GetField(fields, "expires_ms"), NumberStyles.None, CultureInfo.InvariantCulture, out long expiresMs) ||
                !int.TryParse(GetField(fields, "pid"), NumberStyles.None, CultureInfo.InvariantCulture, out int pid))
            {
                return false;
            }

            string lockedValue = GetField(fields, "locked");
            RoomPasswordAccess passwordAccess = default;
            if (string.Equals(lockedValue, "1", StringComparison.Ordinal))
            {
                if (!RoomPasswordAccess.TryRead(
                        lockedValue,
                        GetField(fields, "access_salt"),
                        GetField(fields, "access_verifier"),
                        GetField(fields, "access_iterations"),
                        out passwordAccess))
                {
                    return false;
                }
            }

            string rawCode = GetField(fields, "room_code");
            string normalizedCode = string.Empty;
            if (!string.IsNullOrEmpty(rawCode) && !RoomCodeUtility.TryNormalize(rawCode, out normalizedCode))
            {
                return false;
            }

            CompatibilityDescriptor compatibility = new CompatibilityDescriptor(
                GetField(fields, "product"),
                GetField(fields, "game_protocol"),
                GetField(fields, "content"),
                GetField(fields, "build"),
                GetField(fields, "game_room"));

            entry = new LocalDirectoryRoomEntry(
                new RoomId(roomIdValue),
                new SessionId(sessionIdValue),
                sessionGen,
                normalizedCode,
                new PlatformUser(new PlatformUserId(GetField(fields, "host_id")), GetField(fields, "host_name")),
                GetField(fields, "address"),
                port,
                members,
                maxMembers,
                bots,
                (RoomVisibility)visInt,
                string.Equals(GetField(fields, "joinable"), "1", StringComparison.Ordinal),
                string.Equals(GetField(fields, "closed"), "1", StringComparison.Ordinal),
                (RoomClosedReason)(byte)closedReasonInt,
                (SessionTopology)(byte)topoInt,
                passwordAccess,
                GetField(fields, "protocol"),
                compatibility,
                createdMs,
                updatedMs,
                expiresMs,
                pid);
            return entry.HasValidIdentity;
        }

        private static string GetField(Dictionary<string, string> fields, string key)
        {
            return fields.TryGetValue(key, out string value) ? value : string.Empty;
        }

        private static void AppendField(StringBuilder sb, string key, string value)
        {
            sb.Append(key);
            sb.Append('=');
            EscapeInto(sb, value ?? string.Empty);
            sb.Append('\n');
        }

        private static void EscapeInto(StringBuilder sb, string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '\\':
                        sb.Append("\\\\");
                        break;
                    case '\n':
                        sb.Append("\\n");
                        break;
                    case '\r':
                        sb.Append("\\r");
                        break;
                    case '\0':
                        sb.Append("\\0");
                        break;
                    default:
                        sb.Append(c);
                        break;
                }
            }
        }

        private static bool TryUnescape(string raw, out string decoded)
        {
            if (raw.IndexOf('\\') < 0)
            {
                decoded = raw;
                return true;
            }

            StringBuilder sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }

                if (i + 1 >= raw.Length)
                {
                    decoded = string.Empty;
                    return false;
                }

                char next = raw[++i];
                switch (next)
                {
                    case '\\':
                        sb.Append('\\');
                        break;
                    case 'n':
                        sb.Append('\n');
                        break;
                    case 'r':
                        sb.Append('\r');
                        break;
                    case '0':
                        sb.Append('\0');
                        break;
                    default:
                        decoded = string.Empty;
                        return false;
                }
            }

            decoded = sb.ToString();
            return true;
        }
    }
}
