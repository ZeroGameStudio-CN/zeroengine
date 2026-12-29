using System;
using System.Collections.Generic;
using System.Text;

namespace ZeroEngine.Multiplayer.Presence
{
    public enum ChatChannelKind : byte
    {
        All = 0,
        Room = 1,
        Team = 2,
        System = 3,
        Whisper = 4,
        Danmaku = 5
    }

    public enum ChatMessageKind : byte
    {
        FreeText = 0,
        LocalizedKey = 1,
        PresetEmote = 2,
        CommandFeedback = 3
    }

    [Flags]
    public enum ChatDeliveryFlags : byte
    {
        None = 0,
        MirrorToDanmaku = 1 << 0
    }

    public enum ChatNewlineMode : byte
    {
        CollapseToSpace = 0,
        Strip = 1,
        PreserveSingleLf = 2
    }

    public static class ChatModelExtensions
    {
        public static CommunicationChannelKind ToCommunicationChannelKind(this ChatChannelKind channel)
        {
            switch (channel)
            {
                case ChatChannelKind.Team:
                    return CommunicationChannelKind.Team;
                case ChatChannelKind.System:
                    return CommunicationChannelKind.System;
                case ChatChannelKind.Whisper:
                    return CommunicationChannelKind.Whisper;
                case ChatChannelKind.Danmaku:
                    return CommunicationChannelKind.Danmaku;
                default:
                    return CommunicationChannelKind.Room;
            }
        }

        public static CommunicationMessageKind ToCommunicationMessageKind(this ChatMessageKind kind)
        {
            switch (kind)
            {
                case ChatMessageKind.FreeText:
                    return CommunicationMessageKind.FreeText;
                case ChatMessageKind.LocalizedKey:
                    return CommunicationMessageKind.SystemNotice;
                case ChatMessageKind.PresetEmote:
                    return CommunicationMessageKind.PresetPhrase;
                case ChatMessageKind.CommandFeedback:
                    return CommunicationMessageKind.CommandFeedback;
                default:
                    return CommunicationMessageKind.FreeText;
            }
        }
    }

    /// <summary>
    /// Client-to-server chat send request. Server never trusts client timestamps, display names,
    /// or message IDs and produces an authoritative ChatEnvelope instead.
    /// </summary>
    public readonly struct ChatSendRequest
    {
        private readonly string _contentOrKey;
        private readonly string[] _args;

        public ChatSendRequest(
            ChatChannelKind channel,
            ChatMessageKind messageKind,
            string contentOrKey = "",
            string[] args = null,
            int presetId = 0,
            ChatDeliveryFlags deliveryFlags = ChatDeliveryFlags.None,
            int targetSeatIndex = -1,
            uint clientRequestId = 0u)
        {
            Channel = channel;
            MessageKind = messageKind;
            _contentOrKey = contentOrKey ?? string.Empty;
            _args = CloneArgs(args);
            PresetId = presetId;
            DeliveryFlags = deliveryFlags;
            TargetSeatIndex = targetSeatIndex;
            ClientRequestId = clientRequestId;
        }

        public ChatChannelKind Channel { get; }
        public ChatMessageKind MessageKind { get; }
        public string ContentOrKey => _contentOrKey ?? string.Empty;
        public string[] Args => _args == null || _args.Length == 0 ? Array.Empty<string>() : (string[])_args.Clone();
        public int PresetId { get; }
        public ChatDeliveryFlags DeliveryFlags { get; }
        public int TargetSeatIndex { get; }
        public uint ClientRequestId { get; }

        internal string[] UnsafeArgsReference => _args ?? Array.Empty<string>();

        private static string[] CloneArgs(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return Array.Empty<string>();
            }

            string[] copy = new string[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                copy[i] = args[i] ?? string.Empty;
            }

            return copy;
        }
    }

    /// <summary>
    /// Single server-authored chat and danmaku envelope keyed by (StateEpoch, MessageId).
    /// SenderDisplayName and ContentOrKey are kept structurally separate so UI renders untrusted
    /// text on dedicated richText=false components.
    /// </summary>
    public readonly struct ChatEnvelope : IEquatable<ChatEnvelope>
    {
        private readonly string _senderDisplayName;
        private readonly string _contentOrKey;
        private readonly string[] _args;

        public ChatEnvelope(
            ulong messageId,
            uint stateEpoch,
            int senderSeatIndex,
            string senderDisplayName,
            ChatChannelKind channel,
            ChatMessageKind messageKind,
            string contentOrKey,
            string[] args = null,
            int presetId = 0,
            ChatDeliveryFlags deliveryFlags = ChatDeliveryFlags.None,
            long serverUnixMs = 0L,
            int targetSeatIndex = -1)
        {
            MessageId = messageId;
            StateEpoch = stateEpoch;
            SenderSeatIndex = senderSeatIndex;
            _senderDisplayName = senderDisplayName ?? string.Empty;
            Channel = channel;
            MessageKind = messageKind;
            _contentOrKey = contentOrKey ?? string.Empty;
            _args = CloneArgs(args);
            PresetId = presetId;
            DeliveryFlags = deliveryFlags;
            ServerUnixMs = serverUnixMs;
            TargetSeatIndex = targetSeatIndex;
        }

        public ulong MessageId { get; }
        public uint StateEpoch { get; }
        public int SenderSeatIndex { get; }
        public string SenderDisplayName => _senderDisplayName ?? string.Empty;
        public ChatChannelKind Channel { get; }
        public ChatMessageKind MessageKind { get; }
        public string ContentOrKey => _contentOrKey ?? string.Empty;
        public string[] Args => _args == null || _args.Length == 0 ? Array.Empty<string>() : (string[])_args.Clone();
        public int PresetId { get; }
        public ChatDeliveryFlags DeliveryFlags { get; }
        public long ServerUnixMs { get; }
        public int TargetSeatIndex { get; }

        public bool IsSystemOriginated => SenderSeatIndex < 0;
        public bool ShouldMirrorToDanmaku =>
            (DeliveryFlags & ChatDeliveryFlags.MirrorToDanmaku) != 0 ||
            Channel == ChatChannelKind.Danmaku;

        public int EstimateUtf8Bytes()
        {
            int total = 0;
            if (!string.IsNullOrEmpty(_senderDisplayName))
            {
                total += Encoding.UTF8.GetByteCount(_senderDisplayName);
            }

            if (!string.IsNullOrEmpty(_contentOrKey))
            {
                total += Encoding.UTF8.GetByteCount(_contentOrKey);
            }

            if (_args != null)
            {
                for (int i = 0; i < _args.Length; i++)
                {
                    if (!string.IsNullOrEmpty(_args[i]))
                    {
                        total += Encoding.UTF8.GetByteCount(_args[i]);
                    }
                }
            }

            return total;
        }

        public bool Equals(ChatEnvelope other)
        {
            if (MessageId != other.MessageId ||
                StateEpoch != other.StateEpoch ||
                SenderSeatIndex != other.SenderSeatIndex ||
                Channel != other.Channel ||
                MessageKind != other.MessageKind ||
                PresetId != other.PresetId ||
                DeliveryFlags != other.DeliveryFlags ||
                ServerUnixMs != other.ServerUnixMs ||
                TargetSeatIndex != other.TargetSeatIndex ||
                !string.Equals(SenderDisplayName, other.SenderDisplayName, StringComparison.Ordinal) ||
                !string.Equals(ContentOrKey, other.ContentOrKey, StringComparison.Ordinal))
            {
                return false;
            }

            string[] leftArgs = _args ?? Array.Empty<string>();
            string[] rightArgs = other._args ?? Array.Empty<string>();
            if (leftArgs.Length != rightArgs.Length)
            {
                return false;
            }

            for (int i = 0; i < leftArgs.Length; i++)
            {
                if (!string.Equals(leftArgs[i], rightArgs[i], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object obj)
        {
            return obj is ChatEnvelope other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                MessageId,
                StateEpoch,
                SenderSeatIndex,
                (int)Channel,
                (int)MessageKind,
                PresetId,
                StringComparer.Ordinal.GetHashCode(ContentOrKey));
        }

        public static bool operator ==(ChatEnvelope left, ChatEnvelope right) => left.Equals(right);
        public static bool operator !=(ChatEnvelope left, ChatEnvelope right) => !left.Equals(right);

        private static string[] CloneArgs(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return Array.Empty<string>();
            }

            string[] copy = new string[args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                copy[i] = args[i] ?? string.Empty;
            }

            return copy;
        }
    }

    public interface IChatPresetCatalog
    {
        bool IsValidPreset(int presetId);
    }

    public sealed class ChatPresetCatalog : IChatPresetCatalog
    {
        private readonly HashSet<int> _presetIds;

        public ChatPresetCatalog(IEnumerable<int> presetIds)
        {
            _presetIds = presetIds != null ? new HashSet<int>(presetIds) : new HashSet<int>();
        }

        public bool IsValidPreset(int presetId)
        {
            return _presetIds.Contains(presetId);
        }
    }

    /// <summary>
    /// Policy bounds for chat sanitization, rate limiting, async moderation, and client history buffers.
    /// </summary>
    public sealed class ChatPolicy
    {
        public int MaxGraphemeLength { get; set; } = 200;
        public int MaxUtf8Bytes { get; set; } = 600;
        public int MaxDisplayNameGraphemes { get; set; } = 32;
        public int MaxDisplayNameUtf8Bytes { get; set; } = 96;
        public int MaxArgsCount { get; set; } = 8;
        public int MaxArgGraphemeLength { get; set; } = 64;
        public int MaxArgUtf8Bytes { get; set; } = 192;
        public ChatNewlineMode NewlineMode { get; set; } = ChatNewlineMode.CollapseToSpace;
        public int MaxCombiningMarksPerBase { get; set; } = 2;

        public int RateLimitMaxMessages { get; set; } = 5;
        public double RateLimitWindowSeconds { get; set; } = 5.0d;

        public int ModerationTimeoutMs { get; set; } = 1500;
        public int MaxPendingModerationsPerSeat { get; set; } = 4;
        public int MaxPendingModerationsPerRoom { get; set; } = 32;
        public bool FailClosedOnModerationUnavailable { get; set; } = true;
        public bool AllowClientLocalizedKeys { get; set; }

        public int MaxHistoryMessagesPerChannel { get; set; } = 200;
        public int MaxHistoryUtf8BytesPerChannel { get; set; } = 65536;
        public int MaxInputHistoryCount { get; set; } = 32;
        public int MaxRollIdempotencyEntriesPerSeat { get; set; } = 32;

        public static ChatPolicy Default => new ChatPolicy();

        public ChatPolicy Normalize()
        {
            return new ChatPolicy
            {
                MaxGraphemeLength = Math.Max(1, MaxGraphemeLength),
                MaxUtf8Bytes = Math.Max(4, MaxUtf8Bytes),
                MaxDisplayNameGraphemes = Math.Max(1, MaxDisplayNameGraphemes),
                MaxDisplayNameUtf8Bytes = Math.Max(4, MaxDisplayNameUtf8Bytes),
                MaxArgsCount = Math.Clamp(MaxArgsCount, 0, 32),
                MaxArgGraphemeLength = Math.Max(1, MaxArgGraphemeLength),
                MaxArgUtf8Bytes = Math.Max(4, MaxArgUtf8Bytes),
                NewlineMode = NewlineMode <= ChatNewlineMode.PreserveSingleLf ? NewlineMode : ChatNewlineMode.CollapseToSpace,
                MaxCombiningMarksPerBase = Math.Clamp(MaxCombiningMarksPerBase, 0, 8),
                RateLimitMaxMessages = Math.Max(1, RateLimitMaxMessages),
                RateLimitWindowSeconds = RateLimitWindowSeconds > 0d && !double.IsNaN(RateLimitWindowSeconds) && !double.IsInfinity(RateLimitWindowSeconds)
                    ? RateLimitWindowSeconds
                    : 5.0d,
                ModerationTimeoutMs = Math.Clamp(ModerationTimeoutMs, 10, 30000),
                MaxPendingModerationsPerSeat = Math.Max(1, MaxPendingModerationsPerSeat),
                MaxPendingModerationsPerRoom = Math.Max(1, MaxPendingModerationsPerRoom),
                FailClosedOnModerationUnavailable = FailClosedOnModerationUnavailable,
                AllowClientLocalizedKeys = AllowClientLocalizedKeys,
                MaxHistoryMessagesPerChannel = Math.Max(1, MaxHistoryMessagesPerChannel),
                MaxHistoryUtf8BytesPerChannel = Math.Max(16, MaxHistoryUtf8BytesPerChannel),
                MaxInputHistoryCount = Math.Max(1, MaxInputHistoryCount),
                MaxRollIdempotencyEntriesPerSeat = Math.Max(1, MaxRollIdempotencyEntriesPerSeat)
            };
        }
    }
}
