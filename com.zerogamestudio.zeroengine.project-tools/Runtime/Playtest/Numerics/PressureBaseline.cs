using System;
using System.Collections.Generic;

namespace ZeroEngine.Playtest.Numerics
{
    public enum PressureBand
    {
        Invalid = 0,
        UnderPressured = 1,
        FlowBand = 2,
        HighPressure = 3,
        Wall = 4
    }

    public sealed class EncounterPressureSample
    {
        public string EncounterId { get; set; } = string.Empty;
        public string TierLabel { get; set; } = string.Empty;
        public double EffectivePlayerDps { get; set; }
        public double EncounterRequiredDps { get; set; }
        public double ActualClearSeconds { get; set; }
        public double TargetClearSeconds { get; set; }
        public double PlayerDeathRate { get; set; }
        public int SampleCount { get; set; }
    }

    public sealed class EncounterPressureAssessment
    {
        public string EncounterId { get; set; } = string.Empty;
        public string TierLabel { get; set; } = string.Empty;
        public double PressureRatio { get; set; }
        public double ReferenceRatio { get; set; }
        public double DeltaFromReferencePct { get; set; }
        public PressureBand Band { get; set; }
        public string Summary { get; set; } = string.Empty;
    }

    /// <summary>
    /// Offline encounter pressure scanner comparing encounter demand vs effective player DPS.
    /// Uses configurable reference pressure scan point (default 1.30x = +30% above standing DPS)
    /// strictly for offline designer benchmarking — never drives runtime dynamic enemy HP scaling.
    /// </summary>
    public static class PressureBaseline
    {
        public const double DefaultReferencePressureRatio = 1.30;

        public static EncounterPressureAssessment Evaluate(
            EncounterPressureSample sample,
            double referenceRatio = DefaultReferencePressureRatio,
            double flowLow = 1.10,
            double flowHigh = 1.45,
            double wallThreshold = 1.85)
        {
            if (sample == null
                || sample.EffectivePlayerDps <= 1e-6
                || sample.EncounterRequiredDps < 0d
                || double.IsNaN(sample.EffectivePlayerDps)
                || double.IsInfinity(sample.EffectivePlayerDps)
                || double.IsNaN(sample.EncounterRequiredDps)
                || double.IsInfinity(sample.EncounterRequiredDps))
            {
                return new EncounterPressureAssessment
                {
                    EncounterId = sample?.EncounterId ?? string.Empty,
                    TierLabel = sample?.TierLabel ?? string.Empty,
                    ReferenceRatio = referenceRatio,
                    Band = PressureBand.Invalid,
                    Summary = "Invalid pressure sample (non-positive effective DPS or non-finite input)."
                };
            }

            double ratio = sample.EncounterRequiredDps / sample.EffectivePlayerDps;
            double deltaPct = referenceRatio > 1e-6 ? ((ratio - referenceRatio) / referenceRatio) * 100.0 : 0d;

            PressureBand band;
            if (ratio < flowLow)
                band = PressureBand.UnderPressured;
            else if (ratio <= flowHigh)
                band = PressureBand.FlowBand;
            else if (ratio <= wallThreshold)
                band = PressureBand.HighPressure;
            else
                band = PressureBand.Wall;

            return new EncounterPressureAssessment
            {
                EncounterId = sample.EncounterId ?? string.Empty,
                TierLabel = sample.TierLabel ?? string.Empty,
                PressureRatio = ratio,
                ReferenceRatio = referenceRatio,
                DeltaFromReferencePct = deltaPct,
                Band = band,
                Summary = $"{sample.EncounterId} [{sample.TierLabel}]: pressure={ratio:F2}x (ref {referenceRatio:F2}x, {deltaPct:+0.0;-0.0;0.0}%) -> {band}."
            };
        }

        public static IReadOnlyList<EncounterPressureAssessment> EvaluateBatch(
            IReadOnlyList<EncounterPressureSample> samples,
            double referenceRatio = DefaultReferencePressureRatio,
            double flowLow = 1.10,
            double flowHigh = 1.45,
            double wallThreshold = 1.85)
        {
            var results = new List<EncounterPressureAssessment>();
            if (samples == null) return results;
            for (int i = 0; i < samples.Count; i++)
                results.Add(Evaluate(samples[i], referenceRatio, flowLow, flowHigh, wallThreshold));
            return results;
        }
    }
}
