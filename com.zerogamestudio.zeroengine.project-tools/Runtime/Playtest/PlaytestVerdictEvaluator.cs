using System;
using System.Collections.Generic;

namespace ZeroEngine.Playtest
{
    public enum PlaytestSessionVerdict
    {
        Passed = 0,
        IsolationFailed = 1,
        Incomplete = 2,
        StepFailed = 3,
        StepInconclusive = 4,
        WitnessUnsatisfied = 5,
        CoverageInvalidated = 6,
        RuntimeErrorsExceeded = 7,
        WitnessComparisonFailed = 8
    }

    public sealed class PlaytestVerdictPolicy
    {
        public int MaxRuntimeErrors { get; set; } = 0;
        public bool RequireAtLeastOneStep { get; set; } = true;
        public bool FailOnRealCoverageInvalidation { get; set; } = true;
        public bool FailOnMissingCapabilities { get; set; } = false;

        public static PlaytestVerdictPolicy StrictDefault => new();
    }

    public sealed class PlaytestVerdictReport
    {
        public PlaytestSessionVerdict Verdict { get; }
        public bool IsPass => Verdict == PlaytestSessionVerdict.Passed;
        public IReadOnlyList<string> Reasons { get; }

        public PlaytestVerdictReport(PlaytestSessionVerdict verdict, IReadOnlyList<string> reasons)
        {
            Verdict = verdict;
            Reasons = reasons ?? Array.Empty<string>();
        }
    }

    /// <summary>
    /// Unified fail-closed CI verdict evaluator for <see cref="PlayerEvidence"/>.
    /// Explicitly rejects treating <c>evidence.Completed == true</c> as PASS when isolation fails,
    /// steps fail/are missing, required witnesses are unsatisfied, real coverage is invalidated,
    /// or runtime errors exceed the policy threshold.
    /// </summary>
    public static class PlaytestVerdictEvaluator
    {
        public static PlaytestVerdictReport Evaluate(PlayerEvidence evidence, PlaytestVerdictPolicy policy = null)
        {
            policy ??= PlaytestVerdictPolicy.StrictDefault;
            var reasons = new List<string>();
            if (evidence == null)
            {
                reasons.Add("evidence_null");
                return new PlaytestVerdictReport(PlaytestSessionVerdict.Incomplete, reasons);
            }

            PlaytestSessionVerdict? primary = null;
            void Record(PlaytestSessionVerdict verdict, string reason)
            {
                primary ??= verdict;
                reasons.Add(reason);
            }

            // 1. Isolation MUST be valid even if runner marked Completed=true on fail-closed abort.
            if (evidence.Isolation == null || !evidence.Isolation.IsValid)
            {
                string detail = string.IsNullOrWhiteSpace(evidence.Isolation?.FailureReason)
                    ? "isolation_invalid"
                    : "isolation_invalid:" + evidence.Isolation.FailureReason;
                Record(PlaytestSessionVerdict.IsolationFailed, detail);
            }

            // 2. Completion check (must complete and produce a receipt).
            if (!evidence.Completed)
                Record(PlaytestSessionVerdict.Incomplete, "session_not_completed");

            // 3. Step outcomes.
            var steps = evidence.Steps ?? new List<StepExecutionRecord>();
            if (policy.RequireAtLeastOneStep && steps.Count == 0)
                Record(PlaytestSessionVerdict.Incomplete, "zero_steps_executed");

            // Track final attempt per StepInstance so flaky retries that pass don't falsely fail,
            // while final Failed/Inconclusive step instances always fail closed.
            var finalByInstance = new Dictionary<string, StepExecutionRecord>(StringComparer.Ordinal);
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                if (s == null) continue;
                string key = string.IsNullOrEmpty(s.StepInstance) ? $"#{i}" : s.StepInstance;
                finalByInstance[key] = s;
            }

            foreach (var kvp in finalByInstance)
            {
                var step = kvp.Value;
                if (string.Equals(step.Status, PlaytestStepStatuses.Passed, StringComparison.Ordinal))
                    continue;
                if (string.Equals(step.Status, PlaytestStepStatuses.Inconclusive, StringComparison.Ordinal))
                    Record(PlaytestSessionVerdict.StepInconclusive, $"step_inconclusive:{kvp.Key}");
                else
                    Record(PlaytestSessionVerdict.StepFailed, $"step_failed:{kvp.Key}:{step.Status}");
            }

            // 4. Required witnesses.
            if (evidence.Witnesses != null)
            {
                for (int i = 0; i < evidence.Witnesses.Count; i++)
                {
                    var w = evidence.Witnesses[i];
                    if (w != null && w.Required && !w.Satisfied)
                        Record(PlaytestSessionVerdict.WitnessUnsatisfied, $"witness_unsatisfied:{w.Id}");
                }
            }

            // 4b. State witness facet comparisons (Protocol v1.1 multi-phase verification).
            if (evidence.WitnessComparisons != null)
            {
                for (int i = 0; i < evidence.WitnessComparisons.Count; i++)
                {
                    var cmp = evidence.WitnessComparisons[i];
                    if (cmp != null && !cmp.Passed)
                    {
                        string detail = string.IsNullOrWhiteSpace(cmp.Detail)
                            ? cmp.FacetId
                            : $"{cmp.FacetId}:{cmp.Detail}";
                        Record(PlaytestSessionVerdict.WitnessComparisonFailed, $"witness_comparison_failed:{detail}");
                    }
                }
            }

            // 5. Real-fidelity shortcut invalidation & optional capability denominator check.
            if (policy.FailOnRealCoverageInvalidation
                && string.Equals(evidence.Plan?.Fidelity, ExecutionFidelities.Real, StringComparison.OrdinalIgnoreCase)
                && evidence.Shortcuts != null)
            {
                for (int i = 0; i < evidence.Shortcuts.Count; i++)
                {
                    var sc = evidence.Shortcuts[i];
                    if (sc != null && sc.InvalidatesRealCoverage)
                        Record(PlaytestSessionVerdict.CoverageInvalidated, $"real_coverage_invalidated:{sc.Kind}");
                }
            }

            if (policy.FailOnMissingCapabilities
                && evidence.Coverage?.MissingCapabilities != null
                && evidence.Coverage.MissingCapabilities.Count > 0)
            {
                Record(
                    PlaytestSessionVerdict.CoverageInvalidated,
                    "missing_capabilities:" + string.Join(",", evidence.Coverage.MissingCapabilities));
            }

            // 6. Runtime errors.
            if (evidence.RuntimeErrorCountInProcess > Math.Max(0, policy.MaxRuntimeErrors))
            {
                Record(
                    PlaytestSessionVerdict.RuntimeErrorsExceeded,
                    $"runtime_errors:{evidence.RuntimeErrorCountInProcess}>{Math.Max(0, policy.MaxRuntimeErrors)}");
            }

            return new PlaytestVerdictReport(primary ?? PlaytestSessionVerdict.Passed, reasons);
        }
    }
}
