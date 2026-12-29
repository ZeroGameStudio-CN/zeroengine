#if ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Presence;

namespace ZeroEngine.Multiplayer.FishNet
{
    /// <summary>
    /// Converts redacted presence metrics, negotiated capability mask, terminal end reason,
    /// topology, bot count, and avatar cache peaks into <see cref="SessionSupportField"/> extensions
    /// for <see cref="SessionSupportBundleWriter.TryCreateJson"/> without changing schema v1.
    /// Guarantees zero raw room codes, chat text, or PII in exported bundles.
    /// </summary>
    public static class PresenceSupportBundleExtensions
    {
        public static IReadOnlyList<SessionSupportField> BuildFields(
            in PresenceDiagnosticsSnapshot diagnostics,
            PresenceCapabilities negotiatedCapabilities,
            SessionEndReason? terminalEndReason = null,
            SessionTopology topology = SessionTopology.ListenHost,
            int botCount = 0,
            long avatarCachePeakBytes = 0L,
            int avatarCacheEntries = 0)
        {
            IReadOnlyList<KeyValuePair<string, long>> metrics = diagnostics.ToRedactedMetrics();
            var fields = new List<SessionSupportField>(metrics.Count + 8);

            fields.Add(SessionSupportField.Metric("presence_protocol_version", PresenceProtocolConstants.PresenceProtocolVersion));
            fields.Add(SessionSupportField.Metric("presence_negotiated_caps_mask", unchecked((long)(ulong)negotiatedCapabilities)));
            fields.Add(SessionSupportField.EnumValue("presence_topology", topology));
            if (terminalEndReason.HasValue)
            {
                fields.Add(SessionSupportField.EnumValue("presence_end_reason", terminalEndReason.Value));
            }

            fields.Add(SessionSupportField.Metric("presence_bot_count", Math.Max(0, botCount)));
            fields.Add(SessionSupportField.Metric("presence_avatar_cache_peak_bytes", Math.Max(0L, avatarCachePeakBytes)));
            fields.Add(SessionSupportField.Metric("presence_avatar_cache_entries", Math.Max(0, avatarCacheEntries)));

            for (int i = 0; i < metrics.Count; i++)
            {
                fields.Add(SessionSupportField.Metric(metrics[i].Key, metrics[i].Value));
            }

            return fields.AsReadOnly();
        }
    }
}
#endif
