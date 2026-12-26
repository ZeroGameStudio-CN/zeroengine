using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Playtest.Numerics
{
    public enum SampleStatus
    {
        Valid = 0,
        Died = 1,
        TimedOut = 2,
        NotTriggered = 3,
        MissingArm = 4,
        DuplicateArm = 5,
        NonFinite = 6,
        Contaminated = 7,
        MetadataMismatch = 8
    }

    public sealed class ArmSampleRecord
    {
        public PairKey Key { get; }
        public ExperimentArm Arm { get; }
        public string MetricId { get; }
        public double Value { get; }
        public SampleStatus Status { get; }
        public string CandidateId { get; }
        public string ContentDigest { get; }
        public string PlatformId { get; }
        public string Detail { get; }

        public ArmSampleRecord(
            PairKey key,
            ExperimentArm arm,
            string metricId,
            double value,
            SampleStatus status = SampleStatus.Valid,
            string candidateId = "",
            string contentDigest = "",
            string platformId = "",
            string detail = "")
        {
            Key = key;
            Arm = arm;
            MetricId = metricId ?? string.Empty;
            Value = value;
            Status = status;
            CandidateId = candidateId ?? string.Empty;
            ContentDigest = contentDigest ?? string.Empty;
            PlatformId = platformId ?? string.Empty;
            Detail = detail ?? string.Empty;
        }
    }

    public sealed class PairedObservation
    {
        public PairKey Key { get; }
        public string MetricId { get; }
        public ArmSampleRecord ArmA { get; }
        public ArmSampleRecord ArmB { get; }
        public bool IsValidPair { get; }
        public SampleStatus ExclusionReason { get; }
        public double DeltaBMinusA { get; }

        public PairedObservation(
            PairKey key,
            string metricId,
            ArmSampleRecord armA,
            ArmSampleRecord armB,
            bool isValidPair,
            SampleStatus exclusionReason,
            double deltaBMinusA)
        {
            Key = key;
            MetricId = metricId;
            ArmA = armA;
            ArmB = armB;
            IsValidPair = isValidPair;
            ExclusionReason = exclusionReason;
            DeltaBMinusA = deltaBMinusA;
        }
    }

    /// <summary>
    /// Collects A/B samples keyed by (PairKey, MetricId), enforcing duplicate, missing,
    /// non-finite, contamination, and platform/content mismatch guards while preserving
    /// every failure in the denominator.
    /// </summary>
    public sealed class PairCollector
    {
        private sealed class PairBucket
        {
            public PairKey Key;
            public string MetricId;
            public ArmSampleRecord ArmA;
            public ArmSampleRecord ArmB;
            public bool DuplicateArmA;
            public bool DuplicateArmB;
        }

        private readonly Dictionary<(PairKey Key, string MetricId), PairBucket> _buckets = new();
        private readonly List<ArmSampleRecord> _rawSamples = new();

        public int RawSampleCount => _rawSamples.Count;
        public IReadOnlyList<ArmSampleRecord> RawSamples => _rawSamples;

        public void Add(
            PairKey pairKey,
            ExperimentArm arm,
            string metricId,
            double value,
            SampleStatus status = SampleStatus.Valid,
            string candidateId = "",
            string contentDigest = "",
            string platformId = "",
            string detail = "")
        {
            if (string.IsNullOrWhiteSpace(metricId))
                throw new ArgumentException("MetricId is required.", nameof(metricId));

            var effectiveStatus = status;
            if (effectiveStatus == SampleStatus.Valid && (double.IsNaN(value) || double.IsInfinity(value)))
                effectiveStatus = SampleStatus.NonFinite;

            var record = new ArmSampleRecord(
                pairKey, arm, metricId, value, effectiveStatus, candidateId, contentDigest, platformId, detail);
            _rawSamples.Add(record);

            var mapKey = (pairKey, metricId);
            if (!_buckets.TryGetValue(mapKey, out var bucket))
            {
                bucket = new PairBucket { Key = pairKey, MetricId = metricId };
                _buckets[mapKey] = bucket;
            }

            if (arm == ExperimentArm.ArmA)
            {
                if (bucket.ArmA != null)
                {
                    bucket.DuplicateArmA = true;
                    // Order-independent duplicate sentinel so arrival order never alters failure rates.
                    bucket.ArmA = new ArmSampleRecord(pairKey, ExperimentArm.ArmA, metricId, double.NaN,
                        SampleStatus.DuplicateArm, detail: "Duplicate ArmA sample received.");
                }
                else
                {
                    bucket.ArmA = record;
                }
            }
            else
            {
                if (bucket.ArmB != null)
                {
                    bucket.DuplicateArmB = true;
                    bucket.ArmB = new ArmSampleRecord(pairKey, ExperimentArm.ArmB, metricId, double.NaN,
                        SampleStatus.DuplicateArm, detail: "Duplicate ArmB sample received.");
                }
                else
                {
                    bucket.ArmB = record;
                }
            }
        }

        public IReadOnlyList<PairedObservation> BuildObservations(string metricId)
        {
            var results = new List<PairedObservation>();
            foreach (var bucket in _buckets.Values
                .Where(b => string.Equals(b.MetricId, metricId, StringComparison.Ordinal))
                .OrderBy(b => b.Key))
            {
                results.Add(EvaluateBucket(bucket, metricId));
            }
            return results;
        }

        /// <summary>
        /// Reconciles collected samples strictly against a PairPlan so completely missing pairs
        /// remain in the planned denominator and different experiment versions never mix silently.
        /// </summary>
        public IReadOnlyList<PairedObservation> BuildObservations(PairPlan plan, string metricId)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var results = new List<PairedObservation>(plan.Entries.Count);
            for (int i = 0; i < plan.Entries.Count; i++)
            {
                var key = plan.Entries[i].Key;
                if (_buckets.TryGetValue((key, metricId), out var bucket))
                    results.Add(EvaluateBucket(bucket, metricId));
                else
                    results.Add(new PairedObservation(key, metricId, null, null, false, SampleStatus.MissingArm, double.NaN));
            }
            return results;
        }

        private static PairedObservation EvaluateBucket(PairBucket bucket, string metricId)
        {
            if (bucket.DuplicateArmA || bucket.DuplicateArmB)
                return new PairedObservation(bucket.Key, metricId, bucket.ArmA, bucket.ArmB, false, SampleStatus.DuplicateArm, double.NaN);

            if (bucket.ArmA == null || bucket.ArmB == null)
                return new PairedObservation(bucket.Key, metricId, bucket.ArmA, bucket.ArmB, false, SampleStatus.MissingArm, double.NaN);

            if (!string.Equals(bucket.ArmA.PlatformId, bucket.ArmB.PlatformId, StringComparison.Ordinal)
                || !string.Equals(bucket.ArmA.ContentDigest, bucket.ArmB.ContentDigest, StringComparison.Ordinal))
                return new PairedObservation(bucket.Key, metricId, bucket.ArmA, bucket.ArmB, false, SampleStatus.MetadataMismatch, double.NaN);

            if (bucket.ArmA.Status != SampleStatus.Valid)
                return new PairedObservation(bucket.Key, metricId, bucket.ArmA, bucket.ArmB, false, bucket.ArmA.Status, double.NaN);

            if (bucket.ArmB.Status != SampleStatus.Valid)
                return new PairedObservation(bucket.Key, metricId, bucket.ArmA, bucket.ArmB, false, bucket.ArmB.Status, double.NaN);

            double delta = bucket.ArmB.Value - bucket.ArmA.Value;
            if (double.IsNaN(delta) || double.IsInfinity(delta))
                return new PairedObservation(bucket.Key, metricId, bucket.ArmA, bucket.ArmB, false, SampleStatus.NonFinite, double.NaN);

            return new PairedObservation(bucket.Key, metricId, bucket.ArmA, bucket.ArmB, true, SampleStatus.Valid, delta);
        }
    }
}
