using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZGS.Analytics
{
    /// <summary>Stable run identity across retries and upgrades. No global active run or automatic events.</summary>
    public readonly struct AnalyticsRunContext
    {
        public string RunId { get; }
        public string StartVersion { get; }

        /// <summary>For a newly committed run only. Persist both properties with the game's checkpoint.</summary>
        public static AnalyticsRunContext Start(string runId) => new(runId, Application.version);

        /// <summary>Restore the saved version. Null or empty means the version was not observed.</summary>
        public AnalyticsRunContext(string runId, string startVersion)
        {
            if (string.IsNullOrEmpty(runId) || !AnalyticsEventOptions.IsValidEventId(runId))
                throw new ArgumentException("A non-personal run identifier is required.", nameof(runId));
            if (!string.IsNullOrEmpty(startVersion))
            {
                if (startVersion.Length > 96)
                    throw new ArgumentException("Version is too long.", nameof(startVersion));
                foreach (char c in startVersion)
                    if (char.IsControl(c) || c is '/' or '\\' or '@')
                        throw new ArgumentException("Invalid version.", nameof(startVersion));
            }

            RunId = runId;
            StartVersion = startVersion ?? string.Empty;
        }

        /// <summary>Reject conflicting envelopes before mutating either field. Leave app_version to the provider.</summary>
        public bool TryApplyTo(Dictionary<string, object> properties)
        {
            if (properties == null || string.IsNullOrEmpty(RunId) ||
                (properties.TryGetValue("run_id", out var id) && !Equals(id, RunId)) ||
                (properties.TryGetValue("run_start_version", out var version) && !Equals(version, StartVersion)))
                return false;
            properties["run_id"] = RunId;
            if (StartVersion.Length > 0) properties["run_start_version"] = StartVersion;
            return true;
        }
    }
}
