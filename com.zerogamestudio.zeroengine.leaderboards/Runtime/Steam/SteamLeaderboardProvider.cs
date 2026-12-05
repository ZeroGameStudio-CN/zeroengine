using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Steamworks;

namespace ZeroEngine.Leaderboards.Steam
{
    /// <summary>Uses the host's initialized Steam API and callback pump. Call on the Unity main thread.</summary>
    public sealed class SteamLeaderboardProvider : ILeaderboardReader, ILeaderboardWriter<int>
    {
        private const int MaxCachedHandles = 64;
        private static readonly SteamLeaderboardLane PersonalReads = new(isUpload: false);
        private static readonly SteamLeaderboardLane Uploads = new(isUpload: true);

        private readonly Func<bool> isReady;
        private readonly CancellationToken sessionEnded;
        private readonly Func<BoardRef, bool> canCreateBoard;
        private readonly Func<BoardRef, int, bool> canSubmitScore;
        private readonly Dictionary<string, SteamLeaderboard_t> handles = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Board, CSteamID User), Task<SteamLeaderboard_t?>> pendingLookups = new();

        public SteamLeaderboardProvider(Func<bool> isReady, CancellationToken sessionEnded,
            Func<BoardRef, bool> canCreateBoard = null, Func<BoardRef, int, bool> canSubmitScore = null)
        {
            this.isReady = isReady ?? throw new ArgumentNullException(nameof(isReady));
            this.sessionEnded = sessionEnded;
            this.canCreateBoard = canCreateBoard;
            this.canSubmitScore = canSubmitScore;
        }

        public int MaxTopCount => 1000;

        public Task<ReadResult<IReadOnlyList<LeaderboardEntry>>> ReadTopAsync(
            BoardRef board, int count, CancellationToken cancellationToken = default)
        {
            if (count < 1 || count > MaxTopCount)
                return Task.FromResult(ReadResult<IReadOnlyList<LeaderboardEntry>>.Failure(ReadStatus.InvalidRequest));
            return ReadAsync<IReadOnlyList<LeaderboardEntry>>(board, async (handle, user, ct) =>
            {
                var result = await SteamLeaderboardCall.AwaitAsync<LeaderboardScoresDownloaded_t>(() =>
                    SteamUserStats.DownloadLeaderboardEntries(handle,
                        ELeaderboardDataRequest.k_ELeaderboardDataRequestGlobal, 1, count), ct);
                RequireUser(user);
                ValidatePage(result, handle, count);
                var entries = new LeaderboardEntry[result.m_cEntryCount];
                for (int i = 0; i < entries.Length; i++)
                    entries[i] = ReadEntry(result, i, user);
                return Array.AsReadOnly(entries);
            }, cancellationToken);
        }

        public Task<ReadResult<LeaderboardEntry>> ReadSelfAsync(
            BoardRef board, CancellationToken cancellationToken = default) =>
            ReadAsync(board, async (handle, user, ct) =>
            {
                var result = await PersonalReads.RunAsync(async () =>
                {
                    RequireUser(user);
                    var downloaded = await SteamLeaderboardCall.AwaitAsync<LeaderboardScoresDownloaded_t>(() =>
                        PersonalReads.Track(SteamUserStats.DownloadLeaderboardEntriesForUsers(
                            handle, new[] { user }, 1)), ct);
                    PersonalReads.Complete();
                    return downloaded;
                }, ct);
                RequireUser(user);
                ValidatePage(result, handle, 1);
                if (result.m_cEntryCount == 0) return null;
                var entry = ReadEntry(result, 0, user);
                if (!entry.IsSelf) throw new SteamLeaderboardException("Unexpected player in Steam leaderboard response.");
                return entry;
            }, cancellationToken);

        public async Task<SubmitResult> SubmitAsync(
            BoardRef board, int submission, CancellationToken cancellationToken = default)
        {
            if (!IsValid(board)) return new SubmitResult(SubmitStatus.InvalidRequest);
            if (canSubmitScore == null) return new SubmitResult(SubmitStatus.Unsupported);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionEnded);
            var ct = cancellation.Token;
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!canSubmitScore(board, submission)) return new SubmitResult(SubmitStatus.Rejected);
                if (!IsOnline()) return new SubmitResult(SubmitStatus.Unavailable);
                var user = SteamUser.GetSteamID();
                var handle = await FindAsync(board, user, ct);
                if (!handle.HasValue) return new SubmitResult(SubmitStatus.BoardNotFound);
                if (SteamUserStats.GetLeaderboardSortMethod(handle.Value) != GetSort(board))
                    return new SubmitResult(SubmitStatus.InvalidRequest);
                return await UploadAsync(handle.Value, user, submission,
                    ELeaderboardUploadScoreMethod.k_ELeaderboardUploadScoreMethodKeepBest,
                    () => canSubmitScore(board, submission), ct);
            }
            catch (Exception error) when (SteamLeaderboardCall.IsUnavailable(error))
            {
                return new SubmitResult(SubmitStatus.Unavailable);
            }
        }

        /// <summary>Shares the Steam upload lane with a game's existing maintenance entry point.</summary>
        public async Task<SubmitResult> UploadMaintenanceScoreAsync(SteamLeaderboard_t handle, CSteamID expectedUser,
            int score, Func<bool> canDispatch, CancellationToken cancellationToken = default)
        {
            if (canDispatch == null) throw new ArgumentNullException(nameof(canDispatch));
            if (handle.m_SteamLeaderboard == 0) return new SubmitResult(SubmitStatus.InvalidRequest);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionEnded);
            return await UploadAsync(handle, expectedUser, score,
                ELeaderboardUploadScoreMethod.k_ELeaderboardUploadScoreMethodForceUpdate, canDispatch, cancellation.Token);
        }

        private async Task<ReadResult<T>> ReadAsync<T>(BoardRef board,
            Func<SteamLeaderboard_t, CSteamID, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
        {
            if (!IsValid(board)) return ReadResult<T>.Failure(ReadStatus.InvalidRequest);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionEnded);
            var ct = cancellation.Token;
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!IsOnline()) return ReadResult<T>.Failure(ReadStatus.Unavailable);
                var user = SteamUser.GetSteamID();
                var handle = await FindAsync(board, user, ct);
                if (!handle.HasValue) return ReadResult<T>.Failure(ReadStatus.BoardNotFound);
                return ReadResult<T>.Success(await read(handle.Value, user, ct));
            }
            catch (Exception error) when (SteamLeaderboardCall.IsUnavailable(error))
            {
                return ReadResult<T>.Failure(ReadStatus.Unavailable);
            }
        }

        private async Task<SteamLeaderboard_t?> FindAsync(BoardRef board, CSteamID user, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            RequireUser(user);
            if (handles.TryGetValue(board.Key, out var existing)) return existing;

            var key = (board.Key, user);
            if (!pendingLookups.TryGetValue(key, out var lookup))
            {
                lookup = FindHandleAsync(board, user);
                pendingLookups.Add(key, lookup);
                _ = RetireLookupAsync(key, lookup);
            }

            if (!lookup.IsCompleted)
            {
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = ct.Register(() => cancelled.TrySetResult(true));
                await Task.WhenAny(lookup, cancelled.Task);
            }
            ct.ThrowIfCancellationRequested();
            RequireUser(user);
            return await lookup;
        }

        private async Task<SteamLeaderboard_t?> FindHandleAsync(BoardRef board, CSteamID user)
        {
            var found = await SteamLeaderboardCall.AwaitAsync<LeaderboardFindResult_t>(() => canCreateBoard?.Invoke(board) == true
                ? SteamUserStats.FindOrCreateLeaderboard(board.Key, GetSort(board),
                    ELeaderboardDisplayType.k_ELeaderboardDisplayTypeNumeric)
                : SteamUserStats.FindLeaderboard(board.Key), sessionEnded);
            RequireUser(user);
            if (found.m_bLeaderboardFound == 0) return null;
            if (found.m_hSteamLeaderboard.m_SteamLeaderboard == 0)
                throw new SteamLeaderboardException("Invalid Steam leaderboard handle.");

            if (handles.Count == MaxCachedHandles) handles.Clear();
            handles[board.Key] = found.m_hSteamLeaderboard;
            return found.m_hSteamLeaderboard;
        }

        private async Task RetireLookupAsync((string Board, CSteamID User) key, Task<SteamLeaderboard_t?> lookup)
        {
            try { await lookup; }
            // Consumers still receive the lookup result. Observe the fault even if every caller cancelled.
            catch (Exception) { }
            finally { pendingLookups.Remove(key); }
        }

        private async Task<SubmitResult> UploadAsync(SteamLeaderboard_t handle, CSteamID user, int score,
            ELeaderboardUploadScoreMethod method, Func<bool> canDispatch, CancellationToken ct)
        {
            bool dispatched = false;
            try
            {
                return await Uploads.RunAsync(async () =>
                {
                    RequireUser(user);
                    if (!canDispatch()) return new SubmitResult(SubmitStatus.Rejected);

                    var result = await SteamLeaderboardCall.AwaitAsync<LeaderboardScoreUploaded_t>(() =>
                    {
                        var call = SteamUserStats.UploadLeaderboardScore(handle, method, score, null, 0);
                        dispatched = call != SteamAPICall_t.Invalid;
                        return Uploads.Track(call);
                    }, ct);
                    Uploads.Complete();
                    if (result.m_hSteamLeaderboard != handle)
                        return new SubmitResult(SubmitStatus.OutcomeUnknown);
                    if (result.m_bSuccess == 0)
                        return new SubmitResult(SubmitStatus.Rejected);
                    return new SubmitResult(SubmitStatus.Confirmed, result.m_bScoreChanged != 0);
                }, ct);
            }
            catch (OperationCanceledException) when (dispatched)
            {
                return new SubmitResult(SubmitStatus.OutcomeUnknown);
            }
            catch (Exception error) when (SteamLeaderboardCall.IsUnavailable(error))
            {
                return new SubmitResult(dispatched ? SubmitStatus.OutcomeUnknown : SubmitStatus.Unavailable);
            }
        }

        private void RequireUser(CSteamID user)
        {
            if (!IsOnline() || SteamUser.GetSteamID() != user)
                throw new SteamLeaderboardException("The Steam leaderboard session changed.");
        }

        private bool IsOnline() => isReady() && SteamUser.BLoggedOn();

        private static bool IsValid(BoardRef board) =>
            !string.IsNullOrWhiteSpace(board.Key) && !board.Key.Contains('\0') &&
            Encoding.UTF8.GetByteCount(board.Key) < Constants.k_cchLeaderboardNameMax &&
            board.Order is LeaderboardOrder.HigherIsBetter or LeaderboardOrder.LowerIsBetter;

        private static ELeaderboardSortMethod GetSort(BoardRef board) =>
            board.Order == LeaderboardOrder.HigherIsBetter
                ? ELeaderboardSortMethod.k_ELeaderboardSortMethodDescending
                : ELeaderboardSortMethod.k_ELeaderboardSortMethodAscending;

        private static void ValidatePage(LeaderboardScoresDownloaded_t page, SteamLeaderboard_t board, int limit)
        {
            if (page.m_hSteamLeaderboard != board || page.m_cEntryCount < 0 || page.m_cEntryCount > limit)
                throw new SteamLeaderboardException("Unexpected Steam leaderboard page.");
        }

        private static LeaderboardEntry ReadEntry(LeaderboardScoresDownloaded_t page, int index, CSteamID user)
        {
            if (!SteamUserStats.GetDownloadedLeaderboardEntry(page.m_hSteamLeaderboardEntries, index,
                out var entry, null, 0) || entry.m_nGlobalRank < 1)
                throw new SteamLeaderboardException("Invalid Steam leaderboard entry.");
            return new LeaderboardEntry(entry.m_nGlobalRank, SteamFriends.GetFriendPersonaName(entry.m_steamIDUser),
                entry.m_nScore, entry.m_steamIDUser == user);
        }
    }
}
