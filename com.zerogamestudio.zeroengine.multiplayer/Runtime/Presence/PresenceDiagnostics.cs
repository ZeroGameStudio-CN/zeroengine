using System;
using System.Collections.Generic;
using System.Threading;

namespace ZeroEngine.Multiplayer.Presence
{
    /// <summary>
    /// Immutable redacted diagnostics snapshot for presence subsystems.
    /// Contains only numeric counters and zero PII, room codes, or chat payloads.
    /// </summary>
    public readonly struct PresenceDiagnosticsSnapshot : IEquatable<PresenceDiagnosticsSnapshot>
    {
        public PresenceDiagnosticsSnapshot(
            long pointerPosesAccepted,
            long pointerRateLimitDrops,
            long pointerStaleSequenceDrops,
            long pointerStaleGateDrops,
            long pointerInvalidPayloadDrops,
            long pointerActionsAccepted,
            long pointerActionsDropped,
            long pointerPumpBatchesSent,
            long pointerPumpPosesSent,
            long pointerPumpBytesSent,
            int activePointerSeats,
            long chatMessagesAccepted,
            long chatRateLimitDrops,
            long chatInvalidPayloadDrops,
            long chatPrivilegeDrops,
            long chatModerationBlocked,
            long chatModerationTimeouts,
            long chatModerationPendingCapDrops,
            long chatModerationStaleDrops,
            long chatCommandsExecuted,
            long chatUnknownCommands,
            long focusUpdatesAccepted,
            long focusUpdatesRejected,
            int activeFocusLinks)
        {
            PointerPosesAccepted = pointerPosesAccepted;
            PointerRateLimitDrops = pointerRateLimitDrops;
            PointerStaleSequenceDrops = pointerStaleSequenceDrops;
            PointerStaleGateDrops = pointerStaleGateDrops;
            PointerInvalidPayloadDrops = pointerInvalidPayloadDrops;
            PointerActionsAccepted = pointerActionsAccepted;
            PointerActionsDropped = pointerActionsDropped;
            PointerPumpBatchesSent = pointerPumpBatchesSent;
            PointerPumpPosesSent = pointerPumpPosesSent;
            PointerPumpBytesSent = pointerPumpBytesSent;
            ActivePointerSeats = activePointerSeats;
            ChatMessagesAccepted = chatMessagesAccepted;
            ChatRateLimitDrops = chatRateLimitDrops;
            ChatInvalidPayloadDrops = chatInvalidPayloadDrops;
            ChatPrivilegeDrops = chatPrivilegeDrops;
            ChatModerationBlocked = chatModerationBlocked;
            ChatModerationTimeouts = chatModerationTimeouts;
            ChatModerationPendingCapDrops = chatModerationPendingCapDrops;
            ChatModerationStaleDrops = chatModerationStaleDrops;
            ChatCommandsExecuted = chatCommandsExecuted;
            ChatUnknownCommands = chatUnknownCommands;
            FocusUpdatesAccepted = focusUpdatesAccepted;
            FocusUpdatesRejected = focusUpdatesRejected;
            ActiveFocusLinks = activeFocusLinks;
        }

        public long PointerPosesAccepted { get; }
        public long PointerRateLimitDrops { get; }
        public long PointerStaleSequenceDrops { get; }
        public long PointerStaleGateDrops { get; }
        public long PointerInvalidPayloadDrops { get; }
        public long PointerActionsAccepted { get; }
        public long PointerActionsDropped { get; }
        public long PointerPumpBatchesSent { get; }
        public long PointerPumpPosesSent { get; }
        public long PointerPumpBytesSent { get; }
        public int ActivePointerSeats { get; }

        public long ChatMessagesAccepted { get; }
        public long ChatRateLimitDrops { get; }
        public long ChatInvalidPayloadDrops { get; }
        public long ChatPrivilegeDrops { get; }
        public long ChatModerationBlocked { get; }
        public long ChatModerationTimeouts { get; }
        public long ChatModerationPendingCapDrops { get; }
        public long ChatModerationStaleDrops { get; }
        public long ChatCommandsExecuted { get; }
        public long ChatUnknownCommands { get; }

        public long FocusUpdatesAccepted { get; }
        public long FocusUpdatesRejected { get; }
        public int ActiveFocusLinks { get; }

        public long TotalRateLimitDrops => PointerRateLimitDrops + ChatRateLimitDrops;
        public long TotalStaleSequenceDrops => PointerStaleSequenceDrops + PointerStaleGateDrops;
        public long TotalInvalidPayloadDrops => PointerInvalidPayloadDrops + ChatInvalidPayloadDrops;

        /// <summary>
        /// Exports strictly redacted numeric metric pairs safe for SessionSupportBundleWriter extensions.
        /// Metric names intentionally avoid identifier/secret suffixes.
        /// </summary>
        public IReadOnlyList<KeyValuePair<string, long>> ToRedactedMetrics()
        {
            return new KeyValuePair<string, long>[]
            {
                new KeyValuePair<string, long>("presence_pointer_poses_accepted", PointerPosesAccepted),
                new KeyValuePair<string, long>("presence_pointer_rate_limit_drops", PointerRateLimitDrops),
                new KeyValuePair<string, long>("presence_pointer_stale_seq_drops", PointerStaleSequenceDrops),
                new KeyValuePair<string, long>("presence_pointer_stale_gate_drops", PointerStaleGateDrops),
                new KeyValuePair<string, long>("presence_pointer_invalid_drops", PointerInvalidPayloadDrops),
                new KeyValuePair<string, long>("presence_pointer_actions_accepted", PointerActionsAccepted),
                new KeyValuePair<string, long>("presence_pointer_actions_dropped", PointerActionsDropped),
                new KeyValuePair<string, long>("presence_pointer_pump_batches", PointerPumpBatchesSent),
                new KeyValuePair<string, long>("presence_pointer_pump_poses", PointerPumpPosesSent),
                new KeyValuePair<string, long>("presence_pointer_pump_bytes", PointerPumpBytesSent),
                new KeyValuePair<string, long>("presence_pointer_active_seats", ActivePointerSeats),
                new KeyValuePair<string, long>("presence_chat_messages_accepted", ChatMessagesAccepted),
                new KeyValuePair<string, long>("presence_chat_rate_limit_drops", ChatRateLimitDrops),
                new KeyValuePair<string, long>("presence_chat_invalid_drops", ChatInvalidPayloadDrops),
                new KeyValuePair<string, long>("presence_chat_privilege_drops", ChatPrivilegeDrops),
                new KeyValuePair<string, long>("presence_chat_moderation_blocked", ChatModerationBlocked),
                new KeyValuePair<string, long>("presence_chat_moderation_timeouts", ChatModerationTimeouts),
                new KeyValuePair<string, long>("presence_chat_moderation_pending_cap_drops", ChatModerationPendingCapDrops),
                new KeyValuePair<string, long>("presence_chat_moderation_stale_drops", ChatModerationStaleDrops),
                new KeyValuePair<string, long>("presence_chat_commands_executed", ChatCommandsExecuted),
                new KeyValuePair<string, long>("presence_chat_unknown_commands", ChatUnknownCommands),
                new KeyValuePair<string, long>("presence_focus_updates_accepted", FocusUpdatesAccepted),
                new KeyValuePair<string, long>("presence_focus_updates_rejected", FocusUpdatesRejected),
                new KeyValuePair<string, long>("presence_focus_active_links", ActiveFocusLinks)
            };
        }

        public bool Equals(PresenceDiagnosticsSnapshot other)
        {
            return PointerPosesAccepted == other.PointerPosesAccepted &&
                   PointerRateLimitDrops == other.PointerRateLimitDrops &&
                   PointerStaleSequenceDrops == other.PointerStaleSequenceDrops &&
                   PointerStaleGateDrops == other.PointerStaleGateDrops &&
                   PointerInvalidPayloadDrops == other.PointerInvalidPayloadDrops &&
                   PointerActionsAccepted == other.PointerActionsAccepted &&
                   PointerActionsDropped == other.PointerActionsDropped &&
                   PointerPumpBatchesSent == other.PointerPumpBatchesSent &&
                   PointerPumpPosesSent == other.PointerPumpPosesSent &&
                   PointerPumpBytesSent == other.PointerPumpBytesSent &&
                   ActivePointerSeats == other.ActivePointerSeats &&
                   ChatMessagesAccepted == other.ChatMessagesAccepted &&
                   ChatRateLimitDrops == other.ChatRateLimitDrops &&
                   ChatInvalidPayloadDrops == other.ChatInvalidPayloadDrops &&
                   ChatPrivilegeDrops == other.ChatPrivilegeDrops &&
                   ChatModerationBlocked == other.ChatModerationBlocked &&
                   ChatModerationTimeouts == other.ChatModerationTimeouts &&
                   ChatModerationPendingCapDrops == other.ChatModerationPendingCapDrops &&
                   ChatModerationStaleDrops == other.ChatModerationStaleDrops &&
                   ChatCommandsExecuted == other.ChatCommandsExecuted &&
                   ChatUnknownCommands == other.ChatUnknownCommands &&
                   FocusUpdatesAccepted == other.FocusUpdatesAccepted &&
                   FocusUpdatesRejected == other.FocusUpdatesRejected &&
                   ActiveFocusLinks == other.ActiveFocusLinks;
        }

        public override bool Equals(object obj)
        {
            return obj is PresenceDiagnosticsSnapshot other && Equals(other);
        }

        public override int GetHashCode()
        {
            int h1 = HashCode.Combine(
                PointerPosesAccepted,
                PointerRateLimitDrops,
                PointerStaleSequenceDrops,
                PointerStaleGateDrops,
                PointerInvalidPayloadDrops,
                PointerPumpBatchesSent,
                PointerPumpBytesSent,
                ActivePointerSeats);
            int h2 = HashCode.Combine(
                ChatMessagesAccepted,
                ChatRateLimitDrops,
                ChatInvalidPayloadDrops,
                ChatPrivilegeDrops,
                ChatModerationBlocked,
                ChatModerationTimeouts,
                FocusUpdatesAccepted,
                ActiveFocusLinks);
            return HashCode.Combine(h1, h2);
        }

        public static bool operator ==(PresenceDiagnosticsSnapshot left, PresenceDiagnosticsSnapshot right) => left.Equals(right);
        public static bool operator !=(PresenceDiagnosticsSnapshot left, PresenceDiagnosticsSnapshot right) => !left.Equals(right);
    }

    /// <summary>
    /// Thread-safe pure-C# diagnostics collector shared across Pointer, Chat, and Focus authorities.
    /// </summary>
    public sealed class PresenceDiagnostics
    {
        private long _pointerPosesAccepted;
        private long _pointerRateLimitDrops;
        private long _pointerStaleSequenceDrops;
        private long _pointerStaleGateDrops;
        private long _pointerInvalidPayloadDrops;
        private long _pointerActionsAccepted;
        private long _pointerActionsDropped;
        private long _pointerPumpBatchesSent;
        private long _pointerPumpPosesSent;
        private long _pointerPumpBytesSent;
        private int _activePointerSeats;

        private long _chatMessagesAccepted;
        private long _chatRateLimitDrops;
        private long _chatInvalidPayloadDrops;
        private long _chatPrivilegeDrops;
        private long _chatModerationBlocked;
        private long _chatModerationTimeouts;
        private long _chatModerationPendingCapDrops;
        private long _chatModerationStaleDrops;
        private long _chatCommandsExecuted;
        private long _chatUnknownCommands;

        private long _focusUpdatesAccepted;
        private long _focusUpdatesRejected;
        private int _activeFocusLinks;

        public void RecordPointerPoseAccepted() => Interlocked.Increment(ref _pointerPosesAccepted);
        public void RecordPointerRateLimitDrop() => Interlocked.Increment(ref _pointerRateLimitDrops);
        public void RecordPointerStaleSequenceDrop() => Interlocked.Increment(ref _pointerStaleSequenceDrops);
        public void RecordPointerStaleGateDrop() => Interlocked.Increment(ref _pointerStaleGateDrops);
        public void RecordPointerInvalidPayloadDrop() => Interlocked.Increment(ref _pointerInvalidPayloadDrops);
        public void RecordPointerActionAccepted() => Interlocked.Increment(ref _pointerActionsAccepted);
        public void RecordPointerActionDropped() => Interlocked.Increment(ref _pointerActionsDropped);

        public void RecordPointerPumpBatch(int posesSent, int bytesSent)
        {
            if (posesSent <= 0)
            {
                return;
            }

            Interlocked.Increment(ref _pointerPumpBatchesSent);
            Interlocked.Add(ref _pointerPumpPosesSent, posesSent);
            if (bytesSent > 0)
            {
                Interlocked.Add(ref _pointerPumpBytesSent, bytesSent);
            }
        }

        public void SetActivePointerSeats(int count) => Interlocked.Exchange(ref _activePointerSeats, count < 0 ? 0 : count);

        public void RecordChatMessageAccepted() => Interlocked.Increment(ref _chatMessagesAccepted);
        public void RecordChatRateLimitDrop() => Interlocked.Increment(ref _chatRateLimitDrops);
        public void RecordChatInvalidPayloadDrop() => Interlocked.Increment(ref _chatInvalidPayloadDrops);
        public void RecordChatPrivilegeDrop(long count = 1)
        {
            if (count > 0)
            {
                Interlocked.Add(ref _chatPrivilegeDrops, count);
            }
        }

        public void RecordChatModerationBlocked() => Interlocked.Increment(ref _chatModerationBlocked);
        public void RecordChatModerationTimeout() => Interlocked.Increment(ref _chatModerationTimeouts);
        public void RecordChatModerationPendingCapDrop() => Interlocked.Increment(ref _chatModerationPendingCapDrops);
        public void RecordChatModerationStaleDrop() => Interlocked.Increment(ref _chatModerationStaleDrops);
        public void RecordChatCommandExecuted() => Interlocked.Increment(ref _chatCommandsExecuted);
        public void RecordChatUnknownCommand() => Interlocked.Increment(ref _chatUnknownCommands);

        public void RecordFocusUpdateAccepted() => Interlocked.Increment(ref _focusUpdatesAccepted);
        public void RecordFocusUpdateRejected() => Interlocked.Increment(ref _focusUpdatesRejected);
        public void SetActiveFocusLinks(int count) => Interlocked.Exchange(ref _activeFocusLinks, count < 0 ? 0 : count);

        public PresenceDiagnosticsSnapshot CaptureSnapshot()
        {
            return new PresenceDiagnosticsSnapshot(
                Interlocked.Read(ref _pointerPosesAccepted),
                Interlocked.Read(ref _pointerRateLimitDrops),
                Interlocked.Read(ref _pointerStaleSequenceDrops),
                Interlocked.Read(ref _pointerStaleGateDrops),
                Interlocked.Read(ref _pointerInvalidPayloadDrops),
                Interlocked.Read(ref _pointerActionsAccepted),
                Interlocked.Read(ref _pointerActionsDropped),
                Interlocked.Read(ref _pointerPumpBatchesSent),
                Interlocked.Read(ref _pointerPumpPosesSent),
                Interlocked.Read(ref _pointerPumpBytesSent),
                Volatile.Read(ref _activePointerSeats),
                Interlocked.Read(ref _chatMessagesAccepted),
                Interlocked.Read(ref _chatRateLimitDrops),
                Interlocked.Read(ref _chatInvalidPayloadDrops),
                Interlocked.Read(ref _chatPrivilegeDrops),
                Interlocked.Read(ref _chatModerationBlocked),
                Interlocked.Read(ref _chatModerationTimeouts),
                Interlocked.Read(ref _chatModerationPendingCapDrops),
                Interlocked.Read(ref _chatModerationStaleDrops),
                Interlocked.Read(ref _chatCommandsExecuted),
                Interlocked.Read(ref _chatUnknownCommands),
                Interlocked.Read(ref _focusUpdatesAccepted),
                Interlocked.Read(ref _focusUpdatesRejected),
                Volatile.Read(ref _activeFocusLinks));
        }

        public void Reset()
        {
            Interlocked.Exchange(ref _pointerPosesAccepted, 0);
            Interlocked.Exchange(ref _pointerRateLimitDrops, 0);
            Interlocked.Exchange(ref _pointerStaleSequenceDrops, 0);
            Interlocked.Exchange(ref _pointerStaleGateDrops, 0);
            Interlocked.Exchange(ref _pointerInvalidPayloadDrops, 0);
            Interlocked.Exchange(ref _pointerActionsAccepted, 0);
            Interlocked.Exchange(ref _pointerActionsDropped, 0);
            Interlocked.Exchange(ref _pointerPumpBatchesSent, 0);
            Interlocked.Exchange(ref _pointerPumpPosesSent, 0);
            Interlocked.Exchange(ref _pointerPumpBytesSent, 0);
            Interlocked.Exchange(ref _activePointerSeats, 0);
            Interlocked.Exchange(ref _chatMessagesAccepted, 0);
            Interlocked.Exchange(ref _chatRateLimitDrops, 0);
            Interlocked.Exchange(ref _chatInvalidPayloadDrops, 0);
            Interlocked.Exchange(ref _chatPrivilegeDrops, 0);
            Interlocked.Exchange(ref _chatModerationBlocked, 0);
            Interlocked.Exchange(ref _chatModerationTimeouts, 0);
            Interlocked.Exchange(ref _chatModerationPendingCapDrops, 0);
            Interlocked.Exchange(ref _chatModerationStaleDrops, 0);
            Interlocked.Exchange(ref _chatCommandsExecuted, 0);
            Interlocked.Exchange(ref _chatUnknownCommands, 0);
            Interlocked.Exchange(ref _focusUpdatesAccepted, 0);
            Interlocked.Exchange(ref _focusUpdatesRejected, 0);
            Interlocked.Exchange(ref _activeFocusLinks, 0);
        }
    }
}
