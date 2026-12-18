using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ZeroEngine.Playtest
{
    /// <summary>
    /// Thread-safe, IL2CPP-safe runtime error journal that captures every distinct error
    /// signature across a long multi-mode playtest run without allowing a single repeating
    /// loop error to exhaust the file budget and drop subsequent unique failures.
    /// </summary>
    public sealed class PlaytestRuntimeErrorJournal
    {
        private static readonly UTF8Encoding Utf8NoBom = new(false);

        private readonly object syncRoot = new();
        private readonly string errorLogPath;
        private readonly int maxSamplesPerSignature;
        private readonly int maxUniqueSignatures;
        private readonly Dictionary<string, Bucket> buckets = new(StringComparer.Ordinal);
        private readonly List<Bucket> orderedBuckets = new();

        private int totalErrorCount;
        private int writtenLineCount;
        private int writeFailureCount;
        private string activeStepInstance = "bootstrap";
        private string activeScenarioId = "bootstrap";
        private int activeRunIndex;
        private string activeLocation = string.Empty;
        private Func<string> locationResolver;

        private sealed class Bucket
        {
            public string Signature;
            public string Type;
            public string Source;
            public int Count;
            public string FirstTimestampUtc;
            public string LastTimestampUtc;
            public string FirstStepInstance;
            public string LastStepInstance;
            public string FirstLocation;
            public string LastLocation;
            public string SampleMessage;
            public string SampleStack;
        }

        public string ErrorLogPath => errorLogPath;

        public int TotalErrorCount
        {
            get { lock (syncRoot) return totalErrorCount; }
        }

        public int UniqueSignatureCount
        {
            get { lock (syncRoot) return buckets.Count; }
        }

        public int WrittenLineCount
        {
            get { lock (syncRoot) return writtenLineCount; }
        }

        public int WriteFailureCount
        {
            get { lock (syncRoot) return writeFailureCount; }
        }

        public PlaytestRuntimeErrorJournal(
            string outputRoot,
            string fileName = PlaytestProtocolConstants.RuntimeErrorsFileName,
            int maxSamplesPerSignature = 3,
            int maxUniqueSignatures = 256)
        {
            this.maxSamplesPerSignature = Math.Max(1, maxSamplesPerSignature);
            this.maxUniqueSignatures = Math.Max(1, maxUniqueSignatures);

            if (!string.IsNullOrWhiteSpace(outputRoot))
            {
                Directory.CreateDirectory(outputRoot);
                errorLogPath = Path.Combine(
                    outputRoot,
                    string.IsNullOrWhiteSpace(fileName) ? PlaytestProtocolConstants.RuntimeErrorsFileName : fileName);
                File.WriteAllText(errorLogPath, string.Empty, Utf8NoBom);
            }
        }

        public void SetLocationResolver(Func<string> resolver)
        {
            lock (syncRoot)
            {
                locationResolver = resolver;
            }
        }

        public void SetActiveContext(string stepInstance, string scenarioId, int runIndex, string location = null)
        {
            lock (syncRoot)
            {
                activeStepInstance = string.IsNullOrWhiteSpace(stepInstance) ? "bootstrap" : stepInstance;
                activeScenarioId = string.IsNullOrWhiteSpace(scenarioId) ? "bootstrap" : scenarioId;
                activeRunIndex = runIndex;
                if (location != null)
                    activeLocation = location;
            }
        }

        public void SetActiveLocation(string location)
        {
            lock (syncRoot)
            {
                activeLocation = location ?? string.Empty;
            }
        }

        public void Record(
            string type,
            string message,
            string stack,
            string source = "managed",
            string locationOverride = null)
        {
            string normalizedType = string.IsNullOrWhiteSpace(type) ? "Error" : type.Trim();
            string normalizedSource = string.IsNullOrWhiteSpace(source) ? "managed" : source.Trim();
            string safeMessage = Truncate(message ?? string.Empty, 4096);
            string safeStack = Truncate(stack ?? string.Empty, 8192);
            string signature = ComputeSignature(normalizedType, safeMessage, safeStack);
            string timestampUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);

            PlaytestRuntimeErrorRecord recordToWrite = null;
            lock (syncRoot)
            {
                totalErrorCount++;
                string stepInstance = activeStepInstance;
                string scenarioId = activeScenarioId;
                int runIndex = activeRunIndex;
                string location = ResolveLocationLocked(locationOverride);

                if (!buckets.TryGetValue(signature, out Bucket bucket))
                {
                    if (buckets.Count < maxUniqueSignatures)
                    {
                        bucket = new Bucket
                        {
                            Signature = signature,
                            Type = normalizedType,
                            Source = normalizedSource,
                            Count = 0,
                            FirstTimestampUtc = timestampUtc,
                            LastTimestampUtc = timestampUtc,
                            FirstStepInstance = stepInstance,
                            LastStepInstance = stepInstance,
                            FirstLocation = location,
                            LastLocation = location,
                            SampleMessage = safeMessage,
                            SampleStack = safeStack
                        };
                        buckets[signature] = bucket;
                        orderedBuckets.Add(bucket);
                    }
                    else
                    {
                        const string overflowKey = "overflow-signatures";
                        if (!buckets.TryGetValue(overflowKey, out bucket))
                        {
                            bucket = new Bucket
                            {
                                Signature = overflowKey,
                                Type = normalizedType,
                                Source = normalizedSource,
                                Count = 0,
                                FirstTimestampUtc = timestampUtc,
                                LastTimestampUtc = timestampUtc,
                                FirstStepInstance = stepInstance,
                                LastStepInstance = stepInstance,
                                FirstLocation = location,
                                LastLocation = location,
                                SampleMessage = $"[Overflow > {maxUniqueSignatures} unique signatures] {safeMessage}",
                                SampleStack = safeStack
                            };
                            buckets[overflowKey] = bucket;
                            orderedBuckets.Add(bucket);
                        }
                    }
                }

                bucket.Count++;
                bucket.LastTimestampUtc = timestampUtc;
                bucket.LastStepInstance = stepInstance;
                bucket.LastLocation = location;

                if (bucket.Count <= maxSamplesPerSignature && !string.IsNullOrEmpty(errorLogPath))
                {
                    recordToWrite = new PlaytestRuntimeErrorRecord
                    {
                        SchemaVersion = PlaytestProtocolConstants.SchemaVersion,
                        Seq = totalErrorCount,
                        Type = normalizedType,
                        Source = normalizedSource,
                        Signature = bucket.Signature,
                        OccurrenceInSignature = bucket.Count,
                        TimestampUtc = timestampUtc,
                        StepInstance = stepInstance,
                        ScenarioId = scenarioId,
                        RunIndex = runIndex,
                        Location = location,
                        Message = safeMessage,
                        Stack = safeStack
                    };
                }
            }

            if (recordToWrite != null)
            {
                try
                {
                    string line = PlaytestJson.SerializeCompact(recordToWrite)
                        .Replace("\r", string.Empty)
                        .Replace("\n", " ");
                    lock (syncRoot)
                    {
                        File.AppendAllText(errorLogPath, line + "\n", Utf8NoBom);
                        writtenLineCount++;
                    }
                }
                catch
                {
                    lock (syncRoot)
                    {
                        writeFailureCount++;
                    }
                }
            }
        }

        public List<PlaytestErrorSummaryEntry> SnapshotErrorSummaries()
        {
            lock (syncRoot)
            {
                return orderedBuckets
                    .OrderByDescending(b => b.Count)
                    .Select(b => new PlaytestErrorSummaryEntry
                    {
                        Signature = b.Signature,
                        Type = b.Type,
                        Source = b.Source,
                        Count = b.Count,
                        FirstTimestampUtc = b.FirstTimestampUtc,
                        LastTimestampUtc = b.LastTimestampUtc,
                        FirstStepInstance = b.FirstStepInstance,
                        LastStepInstance = b.LastStepInstance,
                        FirstLocation = b.FirstLocation,
                        LastLocation = b.LastLocation,
                        Message = b.SampleMessage,
                        SampleStack = b.SampleStack
                    })
                    .ToList();
            }
        }

        public static string ComputeSignature(string type, string message, string stack)
        {
            string firstMessageLine = ExtractFirstNonEmptyLine(message, 240);
            string firstStackLine = ExtractFirstNonEmptyLine(stack, 240);
            string raw = $"{type}|{firstMessageLine}|{firstStackLine}";
            string hex = PlaytestJson.ComputeSha256Hex(raw);
            return hex.Length > 16 ? hex.Substring(0, 16) : hex;
        }

        private string ResolveLocationLocked(string locationOverride)
        {
            if (!string.IsNullOrWhiteSpace(locationOverride))
                return locationOverride;

            if (locationResolver != null)
            {
                try
                {
                    string resolved = locationResolver();
                    if (!string.IsNullOrWhiteSpace(resolved))
                        return resolved;
                }
                catch
                {
                    // Background-thread Unity API calls can throw; fall back to cached main-thread location.
                }
            }

            return activeLocation ?? string.Empty;
        }

        private static string ExtractFirstNonEmptyLine(string text, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    return Truncate(trimmed, maxLen);
            }
            return string.Empty;
        }

        private static string Truncate(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLen) return value ?? string.Empty;
            return value.Substring(0, maxLen);
        }
    }
}
