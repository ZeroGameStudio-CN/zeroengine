using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Leaderboards
{
    public enum LeaderboardOrder
    {
        HigherIsBetter,
        LowerIsBetter
    }

    public readonly struct BoardRef
    {
        public BoardRef(string key, LeaderboardOrder order)
        {
            Key = key;
            Order = order;
        }

        public string Key { get; }
        public LeaderboardOrder Order { get; }
    }

    public sealed class LeaderboardEntry
    {
        public LeaderboardEntry(int rank, string displayName, int score, bool isSelf)
        {
            if (rank < 1) throw new ArgumentOutOfRangeException(nameof(rank));
            Rank = rank;
            DisplayName = displayName ?? string.Empty;
            Score = score;
            IsSelf = isSelf;
        }

        public int Rank { get; }
        public string DisplayName { get; }
        public int Score { get; }
        public bool IsSelf { get; }
    }

    public enum ReadStatus
    {
        Unavailable,
        Success,
        Unsupported,
        InvalidRequest,
        BoardNotFound
    }

    public readonly struct ReadResult<T>
    {
        private ReadResult(ReadStatus status, T value)
        {
            Status = status;
            Value = value;
        }

        public ReadStatus Status { get; }
        public T Value { get; }

        public static ReadResult<T> Success(T value) => new(ReadStatus.Success, value);

        public static ReadResult<T> Failure(ReadStatus status)
        {
            if (status == ReadStatus.Success) throw new ArgumentException("Use Success to supply a value.", nameof(status));
            return new ReadResult<T>(status, default);
        }
    }

    public enum SubmitStatus
    {
        Unavailable,
        Confirmed,
        Queued,
        Rejected,
        Unsupported,
        InvalidRequest,
        BoardNotFound,
        OutcomeUnknown
    }

    public readonly struct SubmitResult
    {
        public SubmitResult(SubmitStatus status, bool? scoreChanged = null)
        {
            Status = status;
            ScoreChanged = scoreChanged;
        }

        public SubmitStatus Status { get; }
        public bool? ScoreChanged { get; }
    }

    public interface ILeaderboardReader
    {
        int MaxTopCount { get; }

        Task<ReadResult<IReadOnlyList<LeaderboardEntry>>> ReadTopAsync(
            BoardRef board, int count, CancellationToken cancellationToken = default);

        // A successful null value means the current player has no entry on the board.
        Task<ReadResult<LeaderboardEntry>> ReadSelfAsync(
            BoardRef board, CancellationToken cancellationToken = default);
    }

    public interface ILeaderboardWriter<in TSubmission>
    {
        Task<SubmitResult> SubmitAsync(
            BoardRef board, TSubmission submission, CancellationToken cancellationToken = default);
    }
}
