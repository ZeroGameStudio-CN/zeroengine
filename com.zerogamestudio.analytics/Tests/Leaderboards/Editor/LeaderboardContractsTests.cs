using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Leaderboards.Tests
{
    public sealed class LeaderboardContractsTests
    {
        [TestCase(LeaderboardOrder.HigherIsBetter, 10, 6, 8)]
        [TestCase(LeaderboardOrder.LowerIsBetter, 6, 10, 8)]
        public async Task TopAndSelfSharePlatformOrderAndAnIndependentAdapter(
            LeaderboardOrder order, int best, int worse, int other)
        {
            var platform = new MemoryLeaderboard();
            ILeaderboardReader reader = platform;
            ILeaderboardWriter<int> writer = platform;
            var board = new BoardRef("time-trial", order);

            Assert.That((await reader.ReadTopAsync(board, 1)).Value, Is.Empty);
            Assert.That((await reader.ReadSelfAsync(board)).Status, Is.EqualTo(ReadStatus.Success));
            Assert.That((await reader.ReadSelfAsync(board)).Value, Is.Null);

            platform.AddOpponent("same-name", other);
            Assert.That((await writer.SubmitAsync(board, worse)).ScoreChanged, Is.True);
            var top = await reader.ReadTopAsync(board, 1);
            Assert.That(top.Value.Single().IsSelf, Is.False);
            var self = (await reader.ReadSelfAsync(board)).Value;
            Assert.That(self.Rank, Is.EqualTo(2));
            Assert.That(self.IsSelf, Is.True);
            Assert.That(self.DisplayName, Is.EqualTo(top.Value[0].DisplayName));

            Assert.That((await writer.SubmitAsync(board, best)).ScoreChanged, Is.True);
            var keptBest = await writer.SubmitAsync(board, worse);
            Assert.That(keptBest.Status, Is.EqualTo(SubmitStatus.Confirmed));
            Assert.That(keptBest.ScoreChanged, Is.False);
            Assert.That((await reader.ReadTopAsync(board, 1)).Value.Single().Score, Is.EqualTo(best));
        }

        [Test]
        public async Task UnavailableAndInvalidReadsAreDistinctFromAnEmptyBoard()
        {
            var platform = new MemoryLeaderboard();
            var board = new BoardRef("stage", LeaderboardOrder.HigherIsBetter);
            Assert.That((await platform.ReadTopAsync(board, 0)).Status, Is.EqualTo(ReadStatus.InvalidRequest));
            Assert.That((await platform.ReadTopAsync(board, platform.MaxTopCount + 1)).Status,
                Is.EqualTo(ReadStatus.InvalidRequest));
            platform.Available = false;
            var result = await platform.ReadTopAsync(board, 1);
            Assert.That(result.Status, Is.EqualTo(ReadStatus.Unavailable));
            Assert.That(result.Value, Is.Null);
        }

        private sealed class MemoryLeaderboard : ILeaderboardReader, ILeaderboardWriter<int>
        {
            private readonly List<(string Name, int Score, bool Self)> entries = new();

            public int MaxTopCount => 10;
            internal bool Available { get; set; } = true;

            internal void AddOpponent(string name, int score) => entries.Add((name, score, false));

            public Task<ReadResult<IReadOnlyList<LeaderboardEntry>>> ReadTopAsync(
                BoardRef board, int count, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                var status = count < 1 || count > MaxTopCount ? ReadStatus.InvalidRequest : ReadStatus.Unavailable;
                if (status == ReadStatus.InvalidRequest || !Available)
                    return Task.FromResult(ReadResult<IReadOnlyList<LeaderboardEntry>>.Failure(status));
                return Task.FromResult(ReadResult<IReadOnlyList<LeaderboardEntry>>.Success(
                    Ordered(board).Take(count).ToArray()));
            }

            public Task<ReadResult<LeaderboardEntry>> ReadSelfAsync(BoardRef board, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(Available
                    ? ReadResult<LeaderboardEntry>.Success(Ordered(board).SingleOrDefault(entry => entry.IsSelf))
                    : ReadResult<LeaderboardEntry>.Failure(ReadStatus.Unavailable));
            }

            public Task<SubmitResult> SubmitAsync(BoardRef board, int score, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                if (!Available) return Task.FromResult(new SubmitResult(SubmitStatus.Unavailable));
                int index = entries.FindIndex(entry => entry.Self);
                bool changed = index < 0 || (board.Order == LeaderboardOrder.HigherIsBetter
                    ? score > entries[index].Score : score < entries[index].Score);
                if (changed)
                {
                    if (index >= 0) entries.RemoveAt(index);
                    entries.Add(("same-name", score, true));
                }
                return Task.FromResult(new SubmitResult(SubmitStatus.Confirmed, changed));
            }

            private IEnumerable<LeaderboardEntry> Ordered(BoardRef board)
            {
                var ordered = board.Order == LeaderboardOrder.HigherIsBetter
                    ? entries.OrderByDescending(entry => entry.Score) : entries.OrderBy(entry => entry.Score);
                return ordered.Select((entry, index) =>
                    new LeaderboardEntry(index + 1, entry.Name, entry.Score, entry.Self));
            }
        }
    }
}
