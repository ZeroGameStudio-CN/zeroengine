using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Presence
{
    /// <summary>
    /// Client-side chat and danmaku store enforcing per-channel message count AND total UTF-8 byte caps,
    /// (StateEpoch, MessageId) deduplication across Chat and Danmaku feeds, per-channel unread counts,
    /// selective ClearChannel(ch) rebuilding All without wiping other channels, and Up/Down input history.
    /// </summary>
    public sealed class ChatClientStore
    {
        private readonly struct MessageIdentity : IEquatable<MessageIdentity>
        {
            public MessageIdentity(uint stateEpoch, ulong messageId)
            {
                StateEpoch = stateEpoch;
                MessageId = messageId;
            }

            public uint StateEpoch { get; }
            public ulong MessageId { get; }

            public bool Equals(MessageIdentity other)
            {
                return StateEpoch == other.StateEpoch && MessageId == other.MessageId;
            }

            public override bool Equals(object obj)
            {
                return obj is MessageIdentity other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(StateEpoch, MessageId);
            }
        }

        private readonly struct StoredMessage
        {
            public StoredMessage(ChatEnvelope envelope, int utf8Bytes)
            {
                Envelope = envelope;
                Utf8Bytes = utf8Bytes;
            }

            public ChatEnvelope Envelope { get; }
            public int Utf8Bytes { get; }
        }

        private sealed class BoundedChannelBuffer
        {
            private readonly int _maxMessages;
            private readonly int _maxUtf8Bytes;
            private readonly Queue<StoredMessage> _items;
            private int _currentUtf8Bytes;

            public BoundedChannelBuffer(int maxMessages, int maxUtf8Bytes)
            {
                _maxMessages = Math.Max(1, maxMessages);
                _maxUtf8Bytes = Math.Max(16, maxUtf8Bytes);
                _items = new Queue<StoredMessage>(_maxMessages);
            }

            public int Count => _items.Count;
            public int CurrentUtf8Bytes => _currentUtf8Bytes;

            public bool TryAppend(in ChatEnvelope envelope)
            {
                int bytes = envelope.EstimateUtf8Bytes();
                if (bytes > _maxUtf8Bytes)
                {
                    return false;
                }

                while (_items.Count > 0 && (_items.Count >= _maxMessages || _currentUtf8Bytes + bytes > _maxUtf8Bytes))
                {
                    StoredMessage evicted = _items.Dequeue();
                    _currentUtf8Bytes -= evicted.Utf8Bytes;
                }

                _items.Enqueue(new StoredMessage(envelope, bytes));
                _currentUtf8Bytes += bytes;
                return true;
            }

            public void CopyTo(List<ChatEnvelope> target)
            {
                foreach (StoredMessage item in _items)
                {
                    target.Add(item.Envelope);
                }
            }

            public void Clear()
            {
                _items.Clear();
                _currentUtf8Bytes = 0;
            }
        }

        private const int ChannelCount = 6;

        private readonly ChatPolicy _policy;
        private readonly BoundedChannelBuffer[] _channels = new BoundedChannelBuffer[ChannelCount];
        private readonly int[] _unreadCounts = new int[ChannelCount];

        private readonly int _dedupCapacity;
        private readonly Queue<MessageIdentity> _dedupOrder;
        private readonly HashSet<MessageIdentity> _dedupSet;

        private readonly List<string> _inputHistory;
        private int _inputHistoryCursor;

        private int _localSeatIndex = PointerPresenceConstants.DedicatedServerLocalSeatIndex;
        private bool _isChatPanelOpen;
        private ChatChannelKind _activeChannel = ChatChannelKind.All;

        public ChatClientStore(ChatPolicy policy = null)
        {
            _policy = (policy ?? ChatPolicy.Default).Normalize();

            for (int i = 0; i < ChannelCount; i++)
            {
                _channels[i] = new BoundedChannelBuffer(
                    _policy.MaxHistoryMessagesPerChannel,
                    _policy.MaxHistoryUtf8BytesPerChannel);
            }

            _dedupCapacity = Math.Max(2048, _policy.MaxHistoryMessagesPerChannel * 8);
            _dedupOrder = new Queue<MessageIdentity>(_dedupCapacity);
            _dedupSet = new HashSet<MessageIdentity>();

            _inputHistory = new List<string>(_policy.MaxInputHistoryCount);
            _inputHistoryCursor = 0;
        }

        public event Action<ChatEnvelope> ChatMessageAdded;
        public event Action<ChatEnvelope> DanmakuMessageAdded;
        public event Action<ChatChannelKind, int> UnreadCountChanged;
        public event Action<ChatChannelKind> ChannelCleared;

        public ChatPolicy Policy => _policy;
        public int LocalSeatIndex => _localSeatIndex;
        public bool IsChatPanelOpen => _isChatPanelOpen;
        public ChatChannelKind ActiveChannel => _activeChannel;
        public int InputHistoryCount => _inputHistory.Count;

        public int TotalUnreadCount
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < ChannelCount; i++)
                {
                    ChatChannelKind ch = (ChatChannelKind)i;
                    if (IsUnreadTrackedChannel(ch))
                    {
                        sum += _unreadCounts[i];
                    }
                }

                return sum;
            }
        }

        public void SetLocalSeatIndex(int localSeatIndex)
        {
            _localSeatIndex = localSeatIndex >= 0 && localSeatIndex < PointerPresenceConstants.MaxSeats
                ? localSeatIndex
                : PointerPresenceConstants.DedicatedServerLocalSeatIndex;
        }

        public void SetPanelState(bool isOpen, ChatChannelKind activeChannel)
        {
            if ((int)activeChannel >= ChannelCount)
            {
                activeChannel = ChatChannelKind.All;
            }

            _isChatPanelOpen = isOpen;
            _activeChannel = activeChannel;

            if (isOpen)
            {
                MarkChannelRead(activeChannel);
            }
        }

        public bool TryIngest(in ChatEnvelope envelope, out bool emittedToChat, out bool emittedToDanmaku)
        {
            emittedToChat = false;
            emittedToDanmaku = false;

            if (envelope.StateEpoch == 0u || envelope.MessageId == 0ul || (int)envelope.Channel >= ChannelCount)
            {
                return false;
            }

            MessageIdentity identity = new MessageIdentity(envelope.StateEpoch, envelope.MessageId);
            if (_dedupSet.Contains(identity))
            {
                return false;
            }

            while (_dedupOrder.Count >= _dedupCapacity)
            {
                MessageIdentity oldest = _dedupOrder.Dequeue();
                _dedupSet.Remove(oldest);
            }

            _dedupOrder.Enqueue(identity);
            _dedupSet.Add(identity);

            bool mirrorToDanmaku = envelope.ShouldMirrorToDanmaku;

            if (envelope.Channel == ChatChannelKind.Danmaku)
            {
                if (_channels[(int)ChatChannelKind.Danmaku].TryAppend(in envelope))
                {
                    emittedToDanmaku = true;
                }

                _channels[(int)ChatChannelKind.All].TryAppend(in envelope);
            }
            else if (envelope.Channel == ChatChannelKind.All)
            {
                if (_channels[(int)ChatChannelKind.All].TryAppend(in envelope))
                {
                    emittedToChat = true;
                }
            }
            else
            {
                bool storedChannel = _channels[(int)envelope.Channel].TryAppend(in envelope);
                bool storedAll = _channels[(int)ChatChannelKind.All].TryAppend(in envelope);
                emittedToChat = storedChannel || storedAll;

                if (mirrorToDanmaku)
                {
                    if (_channels[(int)ChatChannelKind.Danmaku].TryAppend(in envelope))
                    {
                        emittedToDanmaku = true;
                    }
                }
            }

            if (emittedToChat || emittedToDanmaku)
            {
                UpdateUnreadForIngested(in envelope);
            }

            if (emittedToChat)
            {
                ChatMessageAdded?.Invoke(envelope);
            }

            if (emittedToDanmaku)
            {
                DanmakuMessageAdded?.Invoke(envelope);
            }

            return emittedToChat || emittedToDanmaku;
        }

        public int GetChannelMessageCount(ChatChannelKind channel)
        {
            return (int)channel < ChannelCount ? _channels[(int)channel].Count : 0;
        }

        public int GetChannelUtf8Bytes(ChatChannelKind channel)
        {
            return (int)channel < ChannelCount ? _channels[(int)channel].CurrentUtf8Bytes : 0;
        }

        public IReadOnlyList<ChatEnvelope> GetChannelMessages(ChatChannelKind channel)
        {
            List<ChatEnvelope> result = new List<ChatEnvelope>();
            GetChannelMessages(channel, result);
            return result;
        }

        public void GetChannelMessages(ChatChannelKind channel, List<ChatEnvelope> target)
        {
            if (target == null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            target.Clear();
            if ((int)channel < ChannelCount)
            {
                _channels[(int)channel].CopyTo(target);
            }
        }

        public int GetUnreadCount(ChatChannelKind channel)
        {
            if ((int)channel >= ChannelCount || !IsUnreadTrackedChannel(channel))
            {
                return 0;
            }

            return _unreadCounts[(int)channel];
        }

        public void MarkChannelRead(ChatChannelKind channel)
        {
            if (channel == ChatChannelKind.All)
            {
                for (int i = 0; i < ChannelCount; i++)
                {
                    ChatChannelKind ch = (ChatChannelKind)i;
                    if (IsUnreadTrackedChannel(ch) && _unreadCounts[i] != 0)
                    {
                        _unreadCounts[i] = 0;
                        UnreadCountChanged?.Invoke(ch, 0);
                    }
                }

                return;
            }

            if ((int)channel >= ChannelCount || !IsUnreadTrackedChannel(channel))
            {
                return;
            }

            if (_unreadCounts[(int)channel] != 0)
            {
                _unreadCounts[(int)channel] = 0;
                UnreadCountChanged?.Invoke(channel, 0);
            }
        }

        /// <summary>
        /// Clears a single channel and rebuilds the All feed from remaining channels without wiping
        /// any other channel. Clearing All clears all channel message buffers.
        /// </summary>
        public void ClearChannel(ChatChannelKind channel)
        {
            if ((int)channel >= ChannelCount)
            {
                return;
            }

            if (channel == ChatChannelKind.All)
            {
                for (int i = 0; i < ChannelCount; i++)
                {
                    _channels[i].Clear();
                }

                MarkChannelRead(ChatChannelKind.All);
                ChannelCleared?.Invoke(ChatChannelKind.All);
                return;
            }

            _channels[(int)channel].Clear();
            MarkChannelRead(channel);
            RebuildAllChannel();
            ChannelCleared?.Invoke(channel);
        }

        public void RecordSentInput(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return;
            }

            if (_inputHistory.Count == 0 ||
                !string.Equals(_inputHistory[_inputHistory.Count - 1], input, StringComparison.Ordinal))
            {
                while (_inputHistory.Count >= _policy.MaxInputHistoryCount)
                {
                    _inputHistory.RemoveAt(0);
                }

                _inputHistory.Add(input);
            }

            _inputHistoryCursor = _inputHistory.Count;
        }

        public bool TryNavigateInputHistoryUp(out string entry)
        {
            if (_inputHistory.Count == 0)
            {
                entry = string.Empty;
                return false;
            }

            if (_inputHistoryCursor > 0)
            {
                _inputHistoryCursor--;
            }

            entry = _inputHistory[_inputHistoryCursor];
            return true;
        }

        public bool TryNavigateInputHistoryDown(out string entry)
        {
            if (_inputHistory.Count == 0 || _inputHistoryCursor >= _inputHistory.Count)
            {
                entry = string.Empty;
                return false;
            }

            _inputHistoryCursor++;
            if (_inputHistoryCursor >= _inputHistory.Count)
            {
                _inputHistoryCursor = _inputHistory.Count;
                entry = string.Empty;
                return true;
            }

            entry = _inputHistory[_inputHistoryCursor];
            return true;
        }

        public void ResetInputHistoryCursor()
        {
            _inputHistoryCursor = _inputHistory.Count;
        }

        /// <summary>
        /// Clears all message buffers, unread counts, dedup ledger, and input history.
        /// Call on room leave or account switch.
        /// </summary>
        public void ClearAll()
        {
            for (int i = 0; i < ChannelCount; i++)
            {
                _channels[i].Clear();
                if (_unreadCounts[i] != 0)
                {
                    _unreadCounts[i] = 0;
                    ChatChannelKind ch = (ChatChannelKind)i;
                    if (IsUnreadTrackedChannel(ch))
                    {
                        UnreadCountChanged?.Invoke(ch, 0);
                    }
                }
            }

            _dedupOrder.Clear();
            _dedupSet.Clear();
            _inputHistory.Clear();
            _inputHistoryCursor = 0;
            ChannelCleared?.Invoke(ChatChannelKind.All);
        }

        private void UpdateUnreadForIngested(in ChatEnvelope envelope)
        {
            ChatChannelKind channel = envelope.Channel;
            if (!IsUnreadTrackedChannel(channel))
            {
                return;
            }

            // Exclude self-sent messages.
            if (_localSeatIndex >= 0 && envelope.SenderSeatIndex == _localSeatIndex)
            {
                return;
            }

            // Exclude active open channel (or All tab when panel is open).
            if (_isChatPanelOpen && (_activeChannel == ChatChannelKind.All || _activeChannel == channel))
            {
                return;
            }

            int idx = (int)channel;
            _unreadCounts[idx]++;
            UnreadCountChanged?.Invoke(channel, _unreadCounts[idx]);
        }

        private void RebuildAllChannel()
        {
            BoundedChannelBuffer allBuffer = _channels[(int)ChatChannelKind.All];
            allBuffer.Clear();

            List<ChatEnvelope> merged = new List<ChatEnvelope>();
            HashSet<MessageIdentity> seen = new HashSet<MessageIdentity>();
            List<ChatEnvelope> scratch = new List<ChatEnvelope>();

            for (int i = 1; i < ChannelCount; i++)
            {
                ChatChannelKind ch = (ChatChannelKind)i;
                scratch.Clear();
                _channels[i].CopyTo(scratch);
                for (int j = 0; j < scratch.Count; j++)
                {
                    ChatEnvelope env = scratch[j];
                    // Only pull primary messages owned by this channel so mirrored danmaku copies
                    // of a cleared Room channel do not resurrect into All.
                    if (env.Channel != ch)
                    {
                        continue;
                    }

                    MessageIdentity key = new MessageIdentity(env.StateEpoch, env.MessageId);
                    if (seen.Add(key))
                    {
                        merged.Add(env);
                    }
                }
            }

            merged.Sort((a, b) =>
            {
                int epochCmp = a.StateEpoch.CompareTo(b.StateEpoch);
                return epochCmp != 0 ? epochCmp : a.MessageId.CompareTo(b.MessageId);
            });

            for (int i = 0; i < merged.Count; i++)
            {
                allBuffer.TryAppend(merged[i]);
            }
        }

        private static bool IsUnreadTrackedChannel(ChatChannelKind channel)
        {
            return channel != ChatChannelKind.All && channel != ChatChannelKind.System;
        }
    }
}
