using System;
using System.Collections.Generic;

namespace ZeroEngine.Render.Warmup
{
    public enum ShaderWarmupDispatchOutcome
    {
        CompletedWarm = 0,
        CompletedFailed = 1,
        InFlightAsync = 2
    }

    /// <summary>
    /// Zero-Unity pure C# budgeted warmup scheduler managing deduplication, first-frame boot gating,
    /// fair SVC/material interleaving, async-job head retention, and distinct boot vs runtime progress tracking.
    /// </summary>
    public sealed class ShaderWarmupScheduler<TJob>
    {
        private readonly struct Entry
        {
            public readonly string Key;
            public readonly TJob Payload;
            public readonly bool IsBootBatch;

            public Entry(string key, TJob payload, bool isBootBatch)
            {
                Key = key;
                Payload = payload;
                IsBootBatch = isBootBatch;
            }
        }

        private readonly Queue<Entry> _queue = new Queue<Entry>();
        private readonly HashSet<string> _enqueuedKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _warmedKeys = new HashSet<string>(StringComparer.Ordinal);

        private bool _bootWarmupQueued;
        private bool _bootGraphicsDrained;
        private bool _bootGateActive;
        private int _pendingAsyncBootLoads;
        private int _bootPendingJobCount;
        private int _runtimePendingJobCount;
        private int _warmedJobCount;
        private int _failedJobCount;
        private int _warmedSvcBatchCount;
        private WarmupCollectionStatus _collectionStatus;
        private bool _collectionTurn;
        private int _lastFlushFrame = -1;
        private double _lastFlushMs = double.NegativeInfinity;

        public static string BuildVariantKey(string shaderName, int passIndex, IReadOnlyList<string> keywords)
        {
            string normalizedShader = string.IsNullOrEmpty(shaderName) ? "<null>" : shaderName;
            if (keywords == null || keywords.Count == 0)
                return $"{normalizedShader}|p{passIndex}|";

            var clean = new List<string>(keywords.Count);
            for (int i = 0; i < keywords.Count; i++)
            {
                string kw = keywords[i];
                if (!string.IsNullOrEmpty(kw))
                    clean.Add(kw);
            }

            if (clean.Count == 0)
                return $"{normalizedShader}|p{passIndex}|";

            clean.Sort(StringComparer.Ordinal);
            return $"{normalizedShader}|p{passIndex}|{string.Join(",", clean)}";
        }

        public static bool CanDispatch(int frame, int previousFrame, bool bootGateActive, bool bootGateReleased) =>
            frame != previousFrame && (!bootGateActive || bootGateReleased);

        public static bool ShouldStepCollection(bool hasCollectionWork, bool hasJobWork, bool waitingOnAsyncJob, bool collectionTurn) =>
            hasCollectionWork && (!hasJobWork || waitingOnAsyncJob || collectionTurn);

        public void BeginBootSession(bool hasBootGate, bool hasCollectionToLoad, int initialAsyncBootLoads = 0)
        {
            if (initialAsyncBootLoads < 0)
                throw new ArgumentOutOfRangeException(nameof(initialAsyncBootLoads));

            _bootWarmupQueued = true;
            _bootGraphicsDrained = false;
            _bootGateActive = hasBootGate;
            _pendingAsyncBootLoads = initialAsyncBootLoads;
            _collectionStatus = hasCollectionToLoad
                ? WarmupCollectionStatus.Loading
                : WarmupCollectionStatus.NotQueued;
        }

        public void RegisterPendingAsyncBootLoads(int count)
        {
            if (count <= 0)
                return;
            _pendingAsyncBootLoads += count;
        }

        public void MarkAsyncBootLoadCompleted(int count = 1)
        {
            if (count <= 0)
                return;
            _pendingAsyncBootLoads = Math.Max(0, _pendingAsyncBootLoads - count);
            EvaluateBootDrain();
        }

        public void SetCollectionStatus(WarmupCollectionStatus status)
        {
            _collectionStatus = status;
            EvaluateBootDrain();
        }

        public bool Enqueue(string key, TJob payload, bool isBootBatch, int maxPendingJobs = 128)
        {
            if (string.IsNullOrEmpty(key) || maxPendingJobs <= 0)
                return false;
            if (_queue.Count >= maxPendingJobs)
                return false;
            if (_warmedKeys.Contains(key) || !_enqueuedKeys.Add(key))
                return false;

            // Runtime jobs queued after the initial boot batch drained never rearm boot handoff gating.
            bool countsTowardBoot = isBootBatch && _bootWarmupQueued && !_bootGraphicsDrained;
            _queue.Enqueue(new Entry(key, payload, countsTowardBoot));
            if (countsTowardBoot)
                _bootPendingJobCount++;
            else
                _runtimePendingJobCount++;
            return true;
        }

        public bool TryPeekHead(out TJob payload)
        {
            if (_queue.Count > 0)
            {
                payload = _queue.Peek().Payload;
                return true;
            }

            payload = default;
            return false;
        }

        public WarmupProgress GetProgress(bool runnerActive, bool productionEffectPlaying)
        {
            bool pendingBoot = _bootWarmupQueued && !_bootGraphicsDrained && runnerActive && !productionEffectPlaying;
            return new WarmupProgress(
                bootWarmupQueued: _bootWarmupQueued,
                bootGraphicsDrained: _bootGraphicsDrained,
                isBootGraphicsPending: pendingBoot,
                pendingAsyncBootLoads: _pendingAsyncBootLoads,
                bootPendingJobCount: _bootPendingJobCount,
                runtimePendingJobCount: _runtimePendingJobCount,
                warmedJobCount: _warmedJobCount,
                failedJobCount: _failedJobCount,
                warmedSvcBatchCount: _warmedSvcBatchCount,
                collectionStatus: _collectionStatus);
        }

        public int Tick(
            int frame,
            double nowMs,
            WarmupBudget budget,
            bool bootGateReleased,
            bool productionEffectPlaying,
            bool hasAsyncJobInFlight,
            bool isAsyncJobCompleted,
            Func<bool> stepCollection,
            Func<TJob, ShaderWarmupDispatchOutcome> executeJob,
            Func<TJob, bool> finishAsyncJob,
            Func<double> getNowMs = null,
            Action<TJob> onAsyncJobFailed = null)
        {
            if (productionEffectPlaying)
                return 0;

            if (!CanDispatch(frame, _lastFlushFrame, _bootGateActive, bootGateReleased))
                return 0;
            _bootGateActive = false;

            if (!double.IsNegativeInfinity(_lastFlushMs) && (nowMs - _lastFlushMs) < budget.MinFlushIntervalMs)
                return 0;

            bool hasCollectionWork = _collectionStatus == WarmupCollectionStatus.Warming;
            if (_queue.Count == 0 && !hasCollectionWork)
            {
                EvaluateBootDrain();
                return 0;
            }

            _lastFlushFrame = frame;
            _lastFlushMs = nowMs;
            int executed = 0;
            Func<double> clock = getNowMs ?? (() => nowMs);

            if (ShouldStepCollection(hasCollectionWork, _queue.Count > 0, hasAsyncJobInFlight && !isAsyncJobCompleted, _collectionTurn))
            {
                _collectionTurn = false;
                if (stepCollection != null && stepCollection())
                {
                    _warmedSvcBatchCount++;
                    executed++;
                }

                if (executed > 0 && (clock() - nowMs) >= budget.FrameBudgetMs)
                {
                    EvaluateBootDrain();
                    return executed;
                }
            }

            while (_queue.Count > 0 && executed < budget.MaxJobsPerFrame)
            {
                if (executed > 0 && (clock() - nowMs) >= budget.FrameBudgetMs)
                    break;

                Entry head = _queue.Peek();
                _collectionTurn = true;
                ShaderWarmupDispatchOutcome outcome;
                if (hasAsyncJobInFlight)
                {
                    if (!isAsyncJobCompleted)
                        break;
                    bool warmed = finishAsyncJob != null && finishAsyncJob(head.Payload);
                    outcome = warmed ? ShaderWarmupDispatchOutcome.CompletedWarm : ShaderWarmupDispatchOutcome.CompletedFailed;
                    hasAsyncJobInFlight = false;
                }
                else
                {
                    outcome = executeJob != null
                        ? executeJob(head.Payload)
                        : ShaderWarmupDispatchOutcome.CompletedFailed;
                    if (outcome == ShaderWarmupDispatchOutcome.InFlightAsync)
                    {
                        executed++;
                        break;
                    }
                }

                DequeueHead(outcome == ShaderWarmupDispatchOutcome.CompletedWarm);
                if (outcome == ShaderWarmupDispatchOutcome.CompletedFailed && onAsyncJobFailed != null)
                    onAsyncJobFailed(head.Payload);
                executed++;
            }

            EvaluateBootDrain();
            return executed;
        }

        public void CompleteInFlightHead(bool warmed)
        {
            if (_queue.Count == 0)
                return;
            DequeueHead(warmed);
            EvaluateBootDrain();
        }

        public void EvaluateBootDrain()
        {
            if (!_bootWarmupQueued || _bootGraphicsDrained)
                return;

            bool collectionDone =
                _collectionStatus == WarmupCollectionStatus.NotQueued ||
                _collectionStatus == WarmupCollectionStatus.Completed ||
                _collectionStatus == WarmupCollectionStatus.Failed;
            if (_pendingAsyncBootLoads == 0 && _bootPendingJobCount == 0 && collectionDone)
                _bootGraphicsDrained = true;
        }

        public void Reset()
        {
            _queue.Clear();
            _enqueuedKeys.Clear();
            _warmedKeys.Clear();
            _bootWarmupQueued = false;
            _bootGraphicsDrained = false;
            _bootGateActive = false;
            _pendingAsyncBootLoads = 0;
            _bootPendingJobCount = 0;
            _runtimePendingJobCount = 0;
            _warmedJobCount = 0;
            _failedJobCount = 0;
            _warmedSvcBatchCount = 0;
            _collectionStatus = WarmupCollectionStatus.NotQueued;
            _collectionTurn = false;
            _lastFlushFrame = -1;
            _lastFlushMs = double.NegativeInfinity;
        }

        private void DequeueHead(bool warmed)
        {
            Entry entry = _queue.Dequeue();
            _enqueuedKeys.Remove(entry.Key);
            if (entry.IsBootBatch)
                _bootPendingJobCount = Math.Max(0, _bootPendingJobCount - 1);
            else
                _runtimePendingJobCount = Math.Max(0, _runtimePendingJobCount - 1);

            if (warmed)
            {
                _warmedKeys.Add(entry.Key);
                _warmedJobCount++;
            }
            else
            {
                _failedJobCount++;
            }
        }
    }
}
