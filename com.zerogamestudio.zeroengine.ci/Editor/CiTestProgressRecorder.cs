using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace ZeroEngine.CI
{
    /// <summary>
    /// Streams incremental NDJSON test progress events for external CI stall watchdogs
    /// and emits per-layer timing JSON and Markdown summaries.
    /// </summary>
    public sealed class CiTestProgressRecorder : IDisposable
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly long FlushIntervalTicks = Math.Max(1L, Stopwatch.Frequency / 4);
        private readonly string layer;
        private readonly StreamWriter writer;
        private readonly bool autoFlushEachEvent;
        private readonly List<CompletedTestRecord> completed = new List<CompletedTestRecord>();
        private long lastFlushTimestamp;
        private bool hasFlushedAny;
        private bool disposed;

        public CiTestProgressRecorder(string layerName, string outputDirectory)
            : this(layerName, outputDirectory, customStemResolver: null, autoFlushEachEvent: false)
        {
        }

        public CiTestProgressRecorder(
            string layerName,
            string outputDirectory,
            Func<string, string> customStemResolver = null,
            bool autoFlushEachEvent = false)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                throw new ArgumentException("Layer is required.", nameof(layerName));
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("Output directory is required.", nameof(outputDirectory));

            layer = layerName;
            this.autoFlushEachEvent = autoFlushEachEvent;
            Directory.CreateDirectory(outputDirectory);
            string stem = GetArtifactStem(layerName, customStemResolver);
            ProgressPath = Path.Combine(outputDirectory, stem + ".progress.ndjson");
            ReportPath = Path.Combine(outputDirectory, stem + ".timings.json");
            MarkdownPath = Path.Combine(outputDirectory, stem + ".timings.md");
            var stream = new FileStream(
                ProgressPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete,
                autoFlushEachEvent ? 4096 : 16384,
                FileOptions.SequentialScan);
            writer = new StreamWriter(stream, Utf8NoBom, autoFlushEachEvent ? 4096 : 16384)
            {
                AutoFlush = autoFlushEachEvent
            };
            lastFlushTimestamp = Stopwatch.GetTimestamp();
        }

        public string ProgressPath { get; }
        public string ReportPath { get; }
        public string MarkdownPath { get; }
        public string Failure { get; private set; }

        public void RecordStarted(ITestAdaptor test)
        {
            if (test == null || test.HasChildren)
                return;
            RecordStarted(test.FullName, GetAssemblyName(test), ClassifySlowKind(test), DateTime.UtcNow);
        }

        public void RecordFinished(ITestResultAdaptor result)
        {
            if (result == null || result.HasChildren)
                return;
            RecordFinished(
                result.FullName,
                GetAssemblyName(result.Test),
                ClassifySlowKind(result.Test),
                DateTime.UtcNow,
                result.Duration,
                result.ResultState);
        }

        public void RecordStarted(string fullName, string assemblyName, string slowKind, DateTime startedAtUtc)
        {
            AppendProgressEvent(
                "started",
                fullName,
                assemblyName,
                slowKind,
                startedAtUtc.ToUniversalTime().ToString("o"),
                string.Empty,
                0d,
                string.Empty);
        }

        public void RecordFinished(
            string fullName,
            string assemblyName,
            string slowKind,
            DateTime finishedAtUtc,
            double duration,
            string resultState)
        {
            var record = new CompletedTestRecord
            {
                fullName = fullName ?? string.Empty,
                fixtureName = GetFixtureName(fullName),
                assemblyName = assemblyName ?? string.Empty,
                slowKind = slowKind ?? string.Empty,
                finishedAtUtc = finishedAtUtc.ToUniversalTime().ToString("o"),
                duration = duration,
                resultState = resultState ?? string.Empty
            };
            completed.Add(record);
            AppendProgressEvent(
                "finished",
                record.fullName,
                record.assemblyName,
                record.slowKind,
                string.Empty,
                record.finishedAtUtc,
                record.duration,
                record.resultState);
        }

        public void Complete()
        {
            if (disposed)
                return;
            try { writer.Flush(); } catch { /* captured if needed below */ }
            TryWriteReports();
            Dispose();
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            try { writer.Flush(); } catch { }
            writer.Dispose();
        }

        public static string GetArtifactStem(string layerName)
            => GetArtifactStem(layerName, customStemResolver: null);

        public static string GetArtifactStem(string layerName, Func<string, string> customStemResolver)
        {
            if (customStemResolver != null)
            {
                string custom = customStemResolver(layerName);
                if (!string.IsNullOrWhiteSpace(custom))
                {
                    char[] invalidCustom = Path.GetInvalidFileNameChars();
                    return new string(custom.Select(c => invalidCustom.Contains(c) ? '_' : c).ToArray());
                }
            }

            if (string.Equals(layerName, "Fast", StringComparison.OrdinalIgnoreCase))
                return "FastEditMode";
            if (string.Equals(layerName, "Source", StringComparison.OrdinalIgnoreCase))
                return "SourceCheck";
            if (string.Equals(layerName, "Slow", StringComparison.OrdinalIgnoreCase))
                return "SlowEditMode";
            if (string.Equals(layerName, "Core", StringComparison.OrdinalIgnoreCase))
                return "CoreEditMode";
            if (string.Equals(layerName, "Extended", StringComparison.OrdinalIgnoreCase))
                return "ExtendedEditMode";
            if (string.Equals(layerName, "ExtendedGpu", StringComparison.OrdinalIgnoreCase))
                return "ExtendedGpuEditMode";

            char[] invalid = Path.GetInvalidFileNameChars();
            return new string(layerName.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        }

        public static string GetAssemblyName(ITestAdaptor test)
        {
            ITestAdaptor current = test;
            while (current != null)
            {
                if (current.IsTestAssembly)
                    return current.Name;
                current = current.Parent;
            }
            string uniqueName = test?.UniqueName;
            int separatorIndex = uniqueName?.IndexOf(".dll/", StringComparison.OrdinalIgnoreCase) ?? -1;
            return separatorIndex > 0 ? uniqueName.Substring(0, separatorIndex + 4) : "UnknownAssembly";
        }

        private static string ClassifySlowKind(ITestAdaptor test)
        {
            string[] categories = test?.Categories ?? Array.Empty<string>();
            for (int i = 0; i < categories.Length; i++)
            {
                string cat = categories[i];
                if (string.IsNullOrEmpty(cat))
                    continue;
                int marker = cat.IndexOf(".SlowKind.", StringComparison.Ordinal);
                if (marker >= 0)
                    return cat.Substring(marker + ".SlowKind.".Length);
            }

            string name = test?.FullName ?? test?.Name ?? string.Empty;
            if (ContainsAny(name, "Asset", "Source", "Assembly", "Serialization", "Prefab", "FindAssets", "LoadAllData"))
                return "AssetScan";
            if (ContainsAny(name, "Window", "Panel", "ProjectSettings", "QualitySettings", "RenderTexture", "Material", "ES3", "EasySave"))
                return "UnityState";
            if (ContainsAny(name, "Async", "Await", "Wait", "Delay", "Cancel", "Cancellation", "Timeout"))
                return "AsyncWait";
            return "Unclassified";
        }

        private static bool ContainsAny(string value, params string[] tokens)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                if (value.IndexOf(tokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private void AppendProgressEvent(
            string eventType,
            string fullName,
            string assemblyName,
            string slowKind,
            string startedAtUtc,
            string finishedAtUtc,
            double duration,
            string resultState)
        {
            if (!string.IsNullOrEmpty(Failure))
                return;

            try
            {
                var json = new StringBuilder(320);
                json.Append("{\"schemaVersion\":1,\"eventType\":");
                AppendJsonString(json, eventType);
                json.Append(",\"layer\":");
                AppendJsonString(json, layer);
                json.Append(",\"fullName\":");
                AppendJsonString(json, fullName);
                json.Append(",\"assemblyName\":");
                AppendJsonString(json, assemblyName);
                json.Append(",\"slowKind\":");
                AppendJsonString(json, slowKind);
                json.Append(",\"startedAtUtc\":");
                AppendJsonString(json, startedAtUtc);
                json.Append(",\"finishedAtUtc\":");
                AppendJsonString(json, finishedAtUtc);
                json.Append(",\"duration\":");
                json.Append(duration.ToString("R", CultureInfo.InvariantCulture));
                json.Append(",\"resultState\":");
                AppendJsonString(json, resultState);
                json.Append('}');
                writer.WriteLine(json.ToString());

                if (autoFlushEachEvent)
                {
                    hasFlushedAny = true;
                    return;
                }

                // Batch kernel flushes to ~4 Hz (250 ms) while immediately flushing first event,
                // any non-passing test, or slow tests (>= 0.25s) so external watchdogs stay fresh
                // without paying tens of thousands of synchronous NTFS/AV WriteFile flushes.
                long now = Stopwatch.GetTimestamp();
                bool urgent = !hasFlushedAny
                    || duration >= 0.25d
                    || (!string.IsNullOrEmpty(resultState) && !string.Equals(resultState, "Passed", StringComparison.OrdinalIgnoreCase));
                if (urgent || (now - lastFlushTimestamp) >= FlushIntervalTicks)
                {
                    writer.Flush();
                    lastFlushTimestamp = now;
                    hasFlushedAny = true;
                }
            }
            catch (Exception ex)
            {
                Failure = ex.Message;
            }
        }

        private static void AppendJsonString(StringBuilder output, string value)
        {
            output.Append('"');
            foreach (char character in value ?? string.Empty)
            {
                switch (character)
                {
                    case '"': output.Append("\\\""); break;
                    case '\\': output.Append("\\\\"); break;
                    case '\b': output.Append("\\b"); break;
                    case '\f': output.Append("\\f"); break;
                    case '\n': output.Append("\\n"); break;
                    case '\r': output.Append("\\r"); break;
                    case '\t': output.Append("\\t"); break;
                    default:
                        if (character < ' ')
                            output.Append("\\u").Append(((int)character).ToString("x4"));
                        else
                            output.Append(character);
                        break;
                }
            }
            output.Append('"');
        }

        private void TryWriteReports()
        {
            if (!string.IsNullOrEmpty(Failure))
                return;

            try
            {
                CompletedTestRecord[] ordered = completed.OrderByDescending(v => v.duration).ToArray();
                FixtureTiming[] fixtures = completed
                    .GroupBy(v => v.fixtureName)
                    .Select(g => new FixtureTiming
                    {
                        fixtureName = g.Key,
                        testCount = g.Count(),
                        duration = g.Sum(v => v.duration)
                    })
                    .OrderByDescending(v => v.duration)
                    .ToArray();
                var report = new TimingReport
                {
                    schemaVersion = 1,
                    layer = layer,
                    completedTestCount = ordered.Length,
                    tests = ordered,
                    fixtures = fixtures
                };

                File.WriteAllText(ReportPath, JsonUtility.ToJson(report, true), Utf8NoBom);
                var markdown = new StringBuilder();
                markdown.AppendLine("# " + layer + " EditMode timings");
                markdown.AppendLine();
                markdown.AppendLine("Completed tests: " + ordered.Length);
                markdown.AppendLine();
                markdown.AppendLine("## Top tests");
                foreach (CompletedTestRecord value in ordered.Take(20))
                    markdown.AppendLine($"- {value.duration.ToString("F3", CultureInfo.InvariantCulture)}s `{value.fullName}` ({value.resultState})");
                markdown.AppendLine();
                markdown.AppendLine("## Top fixtures");
                foreach (FixtureTiming value in fixtures.Take(20))
                    markdown.AppendLine($"- {value.duration.ToString("F3", CultureInfo.InvariantCulture)}s `{value.fixtureName}` ({value.testCount} tests)");
                File.WriteAllText(MarkdownPath, markdown.ToString(), Utf8NoBom);
            }
            catch (Exception ex)
            {
                Failure = ex.Message;
            }
        }

        private static string GetFixtureName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName))
                return string.Empty;
            int parameterIndex = fullName.IndexOf('(');
            string withoutParameters = parameterIndex >= 0 ? fullName.Substring(0, parameterIndex) : fullName;
            int separatorIndex = withoutParameters.LastIndexOf('.');
            return separatorIndex > 0 ? withoutParameters.Substring(0, separatorIndex) : withoutParameters;
        }

        [Serializable]
        private sealed class TimingReport
        {
            public int schemaVersion;
            public string layer;
            public int completedTestCount;
            public CompletedTestRecord[] tests;
            public FixtureTiming[] fixtures;
        }

        [Serializable]
        private sealed class CompletedTestRecord
        {
            public string fullName;
            public string fixtureName;
            public string assemblyName;
            public string slowKind;
            public string finishedAtUtc;
            public double duration;
            public string resultState;
        }

        [Serializable]
        private sealed class FixtureTiming
        {
            public string fixtureName;
            public int testCount;
            public double duration;
        }
    }
}
