using System;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace ZeroEngine.Playtest
{
    public enum WatchdogAction
    {
        None = 0,
        Replan = 1,
        SwitchStrategy = 2,
        AbortStalled = 3
    }

    /// <summary>
    /// Explicit concrete heartbeat DTO so IL2CPP managed code stripping never strips
    /// anonymous-type reflection properties and serializes heartbeat.json to {}.
    /// </summary>
    [Serializable]
    public sealed class PlaytestHeartbeatRecord
    {
        [JsonProperty("schemaVersion")] public int SchemaVersion = PlaytestProtocolConstants.SchemaVersion;
        [JsonProperty("runId")] public string RunId = string.Empty;
        [JsonProperty("participantId")] public string ParticipantId = PlaytestProtocolConstants.DefaultParticipantId;
        [JsonProperty("attempt")] public int Attempt = 1;
        [JsonProperty("evidenceSeq")] public int EvidenceSeq;
        [JsonProperty("scenarioId")] public string ScenarioId = string.Empty;
        [JsonProperty("runIndex")] public int RunIndex;
        [JsonProperty("stepInstance")] public string StepInstance = string.Empty;
        [JsonProperty("frameCount")] public int FrameCount;
        [JsonProperty("updatedAtUtc")] public string UpdatedAtUtc = string.Empty;
    }

    public sealed class PlaytestWatchdog
    {
        private static readonly UTF8Encoding Utf8NoBom = new(false);

        private readonly PlaytestWatchdogPolicy policy;
        private readonly string heartbeatPath;
        private readonly string runId;
        private readonly string participantId;

        private string lastProgressToken = string.Empty;
        private double lastProgressTimeSeconds;
        private bool replanTriggered;
        private bool switchStrategyTriggered;
        private double lastHeartbeatWriteSeconds = double.NegativeInfinity;
        private int activeAttempt = 1;
        private int activeEvidenceSeq;
        private string activeScenarioId = "bootstrap";
        private int activeRunIndex;
        private string activeStepInstance = "bootstrap";

        public PlaytestWatchdog(
            PlaytestWatchdogPolicy policy,
            string outputRoot,
            string runId,
            string participantId)
        {
            this.policy = policy ?? new PlaytestWatchdogPolicy();
            this.runId = runId ?? string.Empty;
            this.participantId = string.IsNullOrWhiteSpace(participantId)
                ? PlaytestProtocolConstants.DefaultParticipantId
                : participantId;
            heartbeatPath = string.IsNullOrWhiteSpace(outputRoot)
                ? null
                : Path.Combine(outputRoot, "heartbeat.json");
        }

        public void ResetProgress(double nowSeconds, string initialToken = "")
        {
            lastProgressToken = initialToken ?? string.Empty;
            lastProgressTimeSeconds = nowSeconds;
            replanTriggered = false;
            switchStrategyTriggered = false;
        }

        public WatchdogAction Evaluate(double nowSeconds, PlaytestDriverProgress progress)
        {
            if (progress.IsWaitingForCutsceneOrLoad)
            {
                lastProgressTimeSeconds = nowSeconds;
                return WatchdogAction.None;
            }

            string token = progress.ProgressToken ?? string.Empty;
            if (!string.Equals(token, lastProgressToken, StringComparison.Ordinal))
            {
                lastProgressToken = token;
                lastProgressTimeSeconds = nowSeconds;
                replanTriggered = false;
                switchStrategyTriggered = false;
                return WatchdogAction.None;
            }

            double stalledSeconds = nowSeconds - lastProgressTimeSeconds;
            if (stalledSeconds >= policy.AbortAfterSeconds)
                return WatchdogAction.AbortStalled;

            if (!switchStrategyTriggered && stalledSeconds >= policy.SwitchStrategyAfterSeconds)
            {
                switchStrategyTriggered = true;
                return WatchdogAction.SwitchStrategy;
            }

            if (!replanTriggered && stalledSeconds >= policy.ReplanAfterSeconds)
            {
                replanTriggered = true;
                return WatchdogAction.Replan;
            }

            return WatchdogAction.None;
        }

        public void TickHeartbeat(double nowSeconds, int frameCount)
        {
            MaybeWriteHeartbeat(
                nowSeconds,
                activeAttempt,
                activeEvidenceSeq,
                activeScenarioId,
                activeRunIndex,
                activeStepInstance,
                frameCount,
                force: false);
        }

        public void MaybeWriteHeartbeat(
            double nowSeconds,
            int attempt,
            int evidenceSeq,
            string scenarioId,
            int runIndex,
            string stepInstance,
            int frameCount,
            bool force = false)
        {
            activeAttempt = attempt;
            activeEvidenceSeq = evidenceSeq;
            activeScenarioId = scenarioId ?? string.Empty;
            activeRunIndex = runIndex;
            activeStepInstance = stepInstance ?? string.Empty;

            if (string.IsNullOrEmpty(heartbeatPath)) return;
            if (!force && nowSeconds - lastHeartbeatWriteSeconds < Math.Max(0.25d, policy.HeartbeatIntervalSeconds))
                return;

            lastHeartbeatWriteSeconds = nowSeconds;
            try
            {
                var payload = new PlaytestHeartbeatRecord
                {
                    SchemaVersion = PlaytestProtocolConstants.SchemaVersion,
                    RunId = runId,
                    ParticipantId = participantId,
                    Attempt = activeAttempt,
                    EvidenceSeq = activeEvidenceSeq,
                    ScenarioId = activeScenarioId,
                    RunIndex = activeRunIndex,
                    StepInstance = activeStepInstance,
                    FrameCount = frameCount,
                    UpdatedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                };
                string json = PlaytestJson.Serialize(payload);
                string tmp = heartbeatPath + ".tmp";
                File.WriteAllText(tmp, json, Utf8NoBom);
                if (File.Exists(heartbeatPath)) File.Delete(heartbeatPath);
                File.Move(tmp, heartbeatPath);
            }
            catch
            {
                // Best-effort heartbeat; external host detects stale heartbeat on failure.
            }
        }
    }
}
