using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Console
{
    public sealed class ConsoleBatchStepResult
    {
        public int Index { get; }
        public string Line { get; }
        public ConsoleResult Result { get; }
        public IReadOnlyList<ConsoleOutput> Outputs { get; }

        public ConsoleBatchStepResult(int index, string line, ConsoleResult result, IReadOnlyList<ConsoleOutput> outputs)
        {
            Index = index;
            Line = line ?? string.Empty;
            Result = result ?? throw new ArgumentNullException(nameof(result));
            Outputs = outputs ?? Array.Empty<ConsoleOutput>();
        }
    }

    public sealed class ConsoleBatchResult
    {
        public bool Succeeded { get; }
        public int ExecutedCount { get; }
        public int TotalCount { get; }
        public IReadOnlyList<ConsoleBatchStepResult> Steps { get; }

        public ConsoleBatchResult(bool succeeded, int executedCount, int totalCount, IReadOnlyList<ConsoleBatchStepResult> steps)
        {
            Succeeded = succeeded;
            ExecutedCount = executedCount;
            TotalCount = totalCount;
            Steps = steps ?? Array.Empty<ConsoleBatchStepResult>();
        }
    }

    /// <summary>
    /// Sequential multi-command execution helper shared by tests, hosts, and AI/CLI bridges.
    /// Captures per-step output deltas accurately even when the session ring buffer is saturated.
    /// </summary>
    public static class ConsoleBatch
    {
        public static string[] ParseScript(string script)
        {
            if (string.IsNullOrWhiteSpace(script))
            {
                return Array.Empty<string>();
            }

            var lines = new List<string>();
            var rawLines = script.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < rawLines.Length; i++)
            {
                var trimmed = rawLines[i].Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                lines.Add(trimmed);
            }

            return lines.ToArray();
        }

        public static async Task<ConsoleBatchResult> ExecuteAsync(
            ConsoleSession session,
            IReadOnlyList<string> lines,
            ConsoleCaller caller,
            bool stopOnError = true,
            CancellationToken cancellation = default,
            TimeSpan? perStepTimeout = null,
            bool strictSuccess = false)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (caller == null) throw new ArgumentNullException(nameof(caller));
            if (lines == null || lines.Count == 0)
            {
                return new ConsoleBatchResult(true, 0, 0, Array.Empty<ConsoleBatchStepResult>());
            }

            var steps = new List<ConsoleBatchStepResult>(lines.Count);
            bool allSucceeded = true;

            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i] ?? string.Empty;
                if (cancellation.IsCancellationRequested)
                {
                    allSucceeded = false;
                    steps.Add(new ConsoleBatchStepResult(i, line, ConsoleResult.Cancelled(), Array.Empty<ConsoleOutput>()));
                    break;
                }

                var prior = session.GetOutputSnapshot();
                var result = await session.ExecuteLineAsync(line, caller, cancellation, perStepTimeout).ConfigureAwait(false);
                var emitted = SliceDeltaOutputs(prior, session.GetOutputSnapshot());
                steps.Add(new ConsoleBatchStepResult(i, line, result, emitted));

                bool stepFailed = strictSuccess ? !result.IsSuccess : result.IsFailure;
                if (stepFailed)
                {
                    allSucceeded = false;
                    if (stopOnError)
                    {
                        break;
                    }
                }
            }

            return new ConsoleBatchResult(
                allSucceeded,
                steps.Count,
                lines.Count,
                new ReadOnlyCollection<ConsoleBatchStepResult>(steps));
        }

        public static IReadOnlyList<ConsoleOutput> SliceDeltaOutputs(ConsoleOutputSnapshot before, ConsoleOutputSnapshot after)
        {
            if (after.Entries == null || after.Entries.Count == 0)
            {
                return Array.Empty<ConsoleOutput>();
            }

            int startIndex;
            if (after.ClearRevision != before.ClearRevision)
            {
                startIndex = 0;
            }
            else
            {
                long delta = Math.Max(0L, after.Revision - before.Revision);
                int retainedNew = (int)Math.Min(delta, after.Entries.Count);
                startIndex = after.Entries.Count - retainedNew;
            }

            if (startIndex >= after.Entries.Count)
            {
                return Array.Empty<ConsoleOutput>();
            }

            var slice = new ConsoleOutput[after.Entries.Count - startIndex];
            for (int i = 0; i < slice.Length; i++)
            {
                slice[i] = after.Entries[startIndex + i];
            }

            return slice;
        }
    }
}
