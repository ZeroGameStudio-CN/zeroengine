using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>Explicit first-reach observations. Keep one instance per startup flow on the main thread.</summary>
    public sealed class StartupMilestones
    {
        private const int MaxSteps = 32;
        private readonly HashSet<string> allowed = new(StringComparer.Ordinal);
        private readonly HashSet<string> observed = new(StringComparer.Ordinal);
        private string session;

        /// <param name="steps">Fixed, non-personal event keys defined by the game.</param>
        public StartupMilestones(params string[] steps)
        {
            if (steps == null || steps.Length == 0 || steps.Length > MaxSteps)
                throw new ArgumentException("Declare 1 to 32 startup steps.", nameof(steps));
            foreach (var name in steps)
            {
                if (string.IsNullOrEmpty(name) || name.Length > 48 || !IsLetter(name[0]) || !allowed.Add(name))
                    throw new ArgumentException("Expected distinct lower-case startup keys.", nameof(steps));
                foreach (var ch in name)
                    if (!IsLetter(ch) && ch != '_' && (ch < '0' || ch > '9'))
                        throw new ArgumentException("Only lower-case letters, digits and underscores are allowed.", nameof(steps));
            }
        }

        private static bool IsLetter(char c) => c >= 'a' && c <= 'z';

        /// <summary>Returns true only for a newly accepted observation. Does not initialize storage or providers.</summary>
        public bool TryRecord(string step, bool isDebugRun = false, bool isModded = false)
        {
            if (!AnalyticsService.IsInitialized || AnalyticsBootstrap.IsAutomationIsolated || Application.isEditor)
                return false;
            return TryRecord(AnalyticsService.SessionId, step, Time.realtimeSinceStartup,
                isDebugRun, isModded, AnalyticsService.TryLogEvent);
        }

        internal bool TryRecord(string sessionId, string step, float seconds, bool debug, bool modded,
            Func<string, Dictionary<string, object>, AnalyticsEventOptions, bool> enqueue)
        {
            if (string.IsNullOrEmpty(sessionId) || !allowed.Contains(step) ||
                float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0)
                return false;

            if (session != sessionId)
            {
                session = sessionId;
                observed.Clear();
            }

            // Reserve before dispatch so callbacks cannot record the same milestone recursively.
            if (!observed.Add(step)) return false;
            bool accepted = false;
            try
            {
                accepted = enqueue("startup_milestone", new Dictionary<string, object>
                {
                    ["schema_version"] = 1,
                    ["step"] = step,
                    ["startup_seconds"] = seconds,
                    ["is_debug_run"] = debug,
                    ["is_editor"] = false,
                    ["is_editor_runtime"] = false,
                    ["is_modded"] = modded
                }, default);
                return accepted;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (!accepted && session == sessionId) observed.Remove(step);
            }
        }
    }
}
