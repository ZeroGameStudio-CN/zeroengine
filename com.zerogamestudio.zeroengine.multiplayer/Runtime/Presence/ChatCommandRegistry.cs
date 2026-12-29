using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Multiplayer.Presence
{
    public enum ChatCommandRole : byte
    {
        Any = 0,
        Host = 1,
        Admin = 2,
        ServerAuthority = 3
    }

    public enum ChatCommandExecutionSide : byte
    {
        LocalOnly = 0,
        ServerAuthoritative = 1
    }

    public enum ChatCommandDeliveryScope : byte
    {
        LocalOnly = 0,
        RoomBroadcast = 1,
        TeamBroadcast = 2,
        TargetWhisper = 3
    }

    public enum ChatCommandStatus : byte
    {
        NotACommand = 0,
        Executed = 1,
        UnknownCommand = 2,
        PermissionDenied = 3,
        InvalidArguments = 4,
        DuplicateIgnored = 5,
        Failed = 6
    }

    public delegate ChatCommandResult ChatCommandHandler(ChatCommandContext context);

    public sealed class ChatCommandDescriptor
    {
        public ChatCommandDescriptor(
            string name,
            ChatCommandRole requiredRole,
            ChatCommandExecutionSide executionSide,
            ChatCommandDeliveryScope deliveryScope,
            ChatCommandHandler handler,
            string usageKey = "",
            string descriptionKey = "")
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Command name is required.", nameof(name));
            }

            Name = ChatCommandRegistry.NormalizeCommandName(name);
            if (string.IsNullOrEmpty(Name))
            {
                throw new ArgumentException("Command name contains no valid characters.", nameof(name));
            }

            RequiredRole = requiredRole;
            ExecutionSide = executionSide;
            DeliveryScope = deliveryScope;
            Handler = handler ?? throw new ArgumentNullException(nameof(handler));
            UsageKey = usageKey ?? string.Empty;
            DescriptionKey = descriptionKey ?? string.Empty;
        }

        public string Name { get; }
        public ChatCommandRole RequiredRole { get; }
        public ChatCommandExecutionSide ExecutionSide { get; }
        public ChatCommandDeliveryScope DeliveryScope { get; }
        public ChatCommandHandler Handler { get; }
        public string UsageKey { get; }
        public string DescriptionKey { get; }
    }

    public readonly struct ChatCommandContext
    {
        private readonly IReadOnlyList<string> _arguments;

        public ChatCommandContext(
            SessionId sessionId,
            uint stateEpoch,
            int senderSeatIndex,
            ulong senderOccupancyGeneration,
            PlatformUserId senderUserId,
            string senderDisplayName,
            AuthorityRole senderAuthorityRole,
            ChatCommandRole senderCommandRole,
            uint clientRequestId,
            ChatChannelKind sourceChannel,
            string commandName,
            IReadOnlyList<string> arguments,
            string rawArguments)
        {
            SessionId = sessionId;
            StateEpoch = stateEpoch;
            SenderSeatIndex = senderSeatIndex;
            SenderOccupancyGeneration = senderOccupancyGeneration;
            SenderUserId = senderUserId;
            SenderDisplayName = senderDisplayName ?? string.Empty;
            SenderAuthorityRole = senderAuthorityRole;
            SenderCommandRole = senderCommandRole;
            ClientRequestId = clientRequestId;
            SourceChannel = sourceChannel;
            CommandName = commandName ?? string.Empty;
            _arguments = arguments ?? Array.Empty<string>();
            RawArguments = rawArguments ?? string.Empty;
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public int SenderSeatIndex { get; }
        public ulong SenderOccupancyGeneration { get; }
        public PlatformUserId SenderUserId { get; }
        public string SenderDisplayName { get; }
        public AuthorityRole SenderAuthorityRole { get; }
        public ChatCommandRole SenderCommandRole { get; }
        public uint ClientRequestId { get; }
        public ChatChannelKind SourceChannel { get; }
        public string CommandName { get; }
        public IReadOnlyList<string> Arguments => _arguments ?? Array.Empty<string>();
        public string RawArguments { get; }
    }

    public readonly struct ChatCommandResult
    {
        private readonly string _feedbackKey;
        private readonly string[] _feedbackArgs;

        public ChatCommandResult(
            ChatCommandStatus status,
            ChatCommandDeliveryScope deliveryScope,
            ChatMessageKind messageKind,
            string feedbackKey,
            string[] feedbackArgs = null,
            int targetSeatIndex = -1)
        {
            Status = status;
            DeliveryScope = deliveryScope;
            MessageKind = messageKind;
            _feedbackKey = feedbackKey ?? string.Empty;
            _feedbackArgs = CloneArgs(feedbackArgs);
            TargetSeatIndex = targetSeatIndex;
        }

        public ChatCommandStatus Status { get; }
        public ChatCommandDeliveryScope DeliveryScope { get; }
        public ChatMessageKind MessageKind { get; }
        public string FeedbackKey => _feedbackKey ?? string.Empty;
        public string[] FeedbackArgs => _feedbackArgs == null || _feedbackArgs.Length == 0 ? Array.Empty<string>() : (string[])_feedbackArgs.Clone();
        public int TargetSeatIndex { get; }

        public bool BroadcastToRoom => DeliveryScope == ChatCommandDeliveryScope.RoomBroadcast;

        public static ChatCommandResult NotACommand =>
            new ChatCommandResult(ChatCommandStatus.NotACommand, ChatCommandDeliveryScope.LocalOnly, ChatMessageKind.CommandFeedback, string.Empty);

        public static ChatCommandResult LocalFeedback(ChatCommandStatus status, string key, params string[] args)
        {
            return new ChatCommandResult(status, ChatCommandDeliveryScope.LocalOnly, ChatMessageKind.CommandFeedback, key, args);
        }

        public static ChatCommandResult BroadcastLocalized(string key, params string[] args)
        {
            return new ChatCommandResult(ChatCommandStatus.Executed, ChatCommandDeliveryScope.RoomBroadcast, ChatMessageKind.LocalizedKey, key, args);
        }

        public static ChatCommandResult Duplicate(string key = "multiplayer.chat.cmd.duplicate_ignored")
        {
            return new ChatCommandResult(ChatCommandStatus.DuplicateIgnored, ChatCommandDeliveryScope.LocalOnly, ChatMessageKind.CommandFeedback, key);
        }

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

    public readonly struct ChatKickCommandRequest
    {
        public ChatKickCommandRequest(
            ChatCommandContext context,
            string rawTargetToken,
            bool hasSeatIndex,
            int targetSeatIndex,
            string reason)
        {
            Context = context;
            RawTargetToken = rawTargetToken ?? string.Empty;
            HasSeatIndex = hasSeatIndex;
            TargetSeatIndex = targetSeatIndex;
            Reason = reason ?? string.Empty;
        }

        public ChatCommandContext Context { get; }
        public string RawTargetToken { get; }
        public bool HasSeatIndex { get; }
        public int TargetSeatIndex { get; }
        public string Reason { get; }
    }

    /// <summary>
    /// Declarative slash-command registry with quoted argument parsing, #seat target parsing,
    /// built-in /help, server-authoritative idempotent /roll [NdM], and /kick moderation delegation.
    /// Unknown /cmd ALWAYS returns UnknownCommand (LocalOnly) and NEVER leaks to public chat.
    /// </summary>
    public sealed class ChatCommandRegistry
    {
        public const int MinRollDiceCount = 1;
        public const int MaxRollDiceCount = 20;
        public const int MinRollSides = 2;
        public const int MaxRollSides = 1000;
        public const int DefaultRollDiceCount = 1;
        public const int DefaultRollSides = 100;

        private readonly struct RollIdempotencyKey : IEquatable<RollIdempotencyKey>
        {
            public RollIdempotencyKey(uint stateEpoch, int seatIndex, ulong occupancyGeneration, uint clientRequestId)
            {
                StateEpoch = stateEpoch;
                SeatIndex = seatIndex;
                OccupancyGeneration = occupancyGeneration;
                ClientRequestId = clientRequestId;
            }

            public uint StateEpoch { get; }
            public int SeatIndex { get; }
            public ulong OccupancyGeneration { get; }
            public uint ClientRequestId { get; }

            public bool Equals(RollIdempotencyKey other)
            {
                return StateEpoch == other.StateEpoch &&
                       SeatIndex == other.SeatIndex &&
                       OccupancyGeneration == other.OccupancyGeneration &&
                       ClientRequestId == other.ClientRequestId;
            }

            public override bool Equals(object obj)
            {
                return obj is RollIdempotencyKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(StateEpoch, SeatIndex, OccupancyGeneration, ClientRequestId);
            }
        }

        private sealed class SeatRollIdempotencyRing
        {
            private readonly int _capacity;
            private readonly Queue<RollIdempotencyKey> _order;
            private readonly HashSet<RollIdempotencyKey> _keys;

            public SeatRollIdempotencyRing(int capacity)
            {
                _capacity = Math.Max(1, capacity);
                _order = new Queue<RollIdempotencyKey>(_capacity);
                _keys = new HashSet<RollIdempotencyKey>();
            }

            public bool TryRecord(RollIdempotencyKey key)
            {
                if (_keys.Contains(key))
                {
                    return false;
                }

                while (_order.Count >= _capacity)
                {
                    RollIdempotencyKey evicted = _order.Dequeue();
                    _keys.Remove(evicted);
                }

                _order.Enqueue(key);
                _keys.Add(key);
                return true;
            }

            public void Clear()
            {
                _order.Clear();
                _keys.Clear();
            }
        }

        private readonly object _gate = new object();
        private readonly Dictionary<string, ChatCommandDescriptor> _commands =
            new Dictionary<string, ChatCommandDescriptor>(StringComparer.Ordinal);
        private readonly Dictionary<int, SeatRollIdempotencyRing> _rollIdempotencyBySeat =
            new Dictionary<int, SeatRollIdempotencyRing>();
        private readonly Func<int, int, int> _rngInclusive;
        private readonly int _rollIdempotencyCapacityPerSeat;
        private Func<ChatKickCommandRequest, ChatCommandResult> _kickHandler;
        private uint _currentEpoch;

        /// <summary>
        /// Creates a command registry. Inject <paramref name="rngInclusive"/>(minInclusive, maxInclusive)
        /// for deterministic /roll testing; defaults to cryptographic RandomNumberGenerator.
        /// </summary>
        public ChatCommandRegistry(
            Func<int, int, int> rngInclusive = null,
            Func<ChatKickCommandRequest, ChatCommandResult> kickHandler = null,
            int rollIdempotencyCapacityPerSeat = 32,
            bool registerBuiltIns = true)
        {
            _rngInclusive = rngInclusive ?? DefaultCryptoRollInclusive;
            _kickHandler = kickHandler;
            _rollIdempotencyCapacityPerSeat = Math.Max(1, rollIdempotencyCapacityPerSeat);

            if (registerBuiltIns)
            {
                RegisterBuiltInCommands();
            }
        }

        public void SetKickHandler(Func<ChatKickCommandRequest, ChatCommandResult> kickHandler)
        {
            lock (_gate)
            {
                _kickHandler = kickHandler;
            }
        }

        public bool Register(ChatCommandDescriptor descriptor)
        {
            if (descriptor == null)
            {
                throw new ArgumentNullException(nameof(descriptor));
            }

            lock (_gate)
            {
                _commands[descriptor.Name] = descriptor;
                return true;
            }
        }

        public bool Unregister(string commandName)
        {
            string normalized = NormalizeCommandName(commandName);
            if (string.IsNullOrEmpty(normalized))
            {
                return false;
            }

            lock (_gate)
            {
                return _commands.Remove(normalized);
            }
        }

        public bool TryGetCommand(string commandName, out ChatCommandDescriptor descriptor)
        {
            string normalized = NormalizeCommandName(commandName);
            lock (_gate)
            {
                return _commands.TryGetValue(normalized, out descriptor);
            }
        }

        public IReadOnlyList<ChatCommandDescriptor> GetRegisteredCommands()
        {
            lock (_gate)
            {
                List<ChatCommandDescriptor> list = new List<ChatCommandDescriptor>(_commands.Values);
                list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                return list;
            }
        }

        public void ClearRollIdempotencyForSeat(int seatIndex)
        {
            lock (_gate)
            {
                _rollIdempotencyBySeat.Remove(seatIndex);
            }
        }

        public void ClearAllRollIdempotency()
        {
            lock (_gate)
            {
                _rollIdempotencyBySeat.Clear();
            }
        }

        public void OnEpochChanged(uint newEpoch)
        {
            lock (_gate)
            {
                if (_currentEpoch != newEpoch)
                {
                    _currentEpoch = newEpoch;
                    _rollIdempotencyBySeat.Clear();
                }
            }
        }

        public static bool IsCommandInput(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsWhiteSpace(text[i]))
                {
                    continue;
                }

                return text[i] == '/';
            }

            return false;
        }

        /// <summary>
        /// Parses a slash command supporting double-quoted arguments with \" and \\ escaping.
        /// Rejects unclosed quotes cleanly.
        /// </summary>
        public static bool TryParseCommandLine(
            string input,
            out string commandName,
            out List<string> arguments,
            out string rawArguments,
            out bool hasUnclosedQuote)
        {
            commandName = string.Empty;
            arguments = new List<string>();
            rawArguments = string.Empty;
            hasUnclosedQuote = false;

            if (string.IsNullOrEmpty(input))
            {
                return false;
            }

            string trimmed = input.Trim();
            if (trimmed.Length == 0 || trimmed[0] != '/')
            {
                return false;
            }

            int idx = 1;
            int nameStart = idx;
            while (idx < trimmed.Length && !char.IsWhiteSpace(trimmed[idx]))
            {
                idx++;
            }

            string rawName = trimmed.Substring(nameStart, idx - nameStart);
            commandName = NormalizeCommandName(rawName);

            while (idx < trimmed.Length && char.IsWhiteSpace(trimmed[idx]))
            {
                idx++;
            }

            rawArguments = idx < trimmed.Length ? trimmed.Substring(idx) : string.Empty;

            if (string.IsNullOrEmpty(rawArguments))
            {
                return true;
            }

            StringBuilder token = new StringBuilder();
            bool inQuotes = false;
            bool tokenStarted = false;

            for (int i = 0; i < rawArguments.Length; i++)
            {
                char c = rawArguments[i];
                if (inQuotes)
                {
                    if (c == '\\' && i + 1 < rawArguments.Length && (rawArguments[i + 1] == '"' || rawArguments[i + 1] == '\\'))
                    {
                        token.Append(rawArguments[i + 1]);
                        i++;
                        continue;
                    }

                    if (c == '"')
                    {
                        inQuotes = false;
                        continue;
                    }

                    token.Append(c);
                    continue;
                }

                if (char.IsWhiteSpace(c))
                {
                    if (tokenStarted)
                    {
                        arguments.Add(token.ToString());
                        token.Clear();
                        tokenStarted = false;
                    }

                    continue;
                }

                if (c == '"')
                {
                    inQuotes = true;
                    tokenStarted = true;
                    continue;
                }

                token.Append(c);
                tokenStarted = true;
            }

            if (inQuotes)
            {
                hasUnclosedQuote = true;
                return true;
            }

            if (tokenStarted)
            {
                arguments.Add(token.ToString());
            }

            return true;
        }

        public static bool TryParseSeatTarget(string token, out int seatIndex)
        {
            seatIndex = -1;
            if (string.IsNullOrEmpty(token) || token.Length < 2 || token[0] != '#')
            {
                return false;
            }

            string numberPart = token.Substring(1);
            for (int i = 0; i < numberPart.Length; i++)
            {
                if (numberPart[i] < '0' || numberPart[i] > '9')
                {
                    return false;
                }
            }

            if (!int.TryParse(numberPart, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
            {
                return false;
            }

            if (parsed < 0 || parsed >= PointerPresenceConstants.MaxSeats)
            {
                return false;
            }

            seatIndex = parsed;
            return true;
        }

        public static bool TryParseRollExpression(string expression, out int diceCount, out int sides)
        {
            diceCount = DefaultRollDiceCount;
            sides = DefaultRollSides;

            if (string.IsNullOrWhiteSpace(expression))
            {
                return true;
            }

            string trimmed = expression.Trim();
            int dIndex = -1;
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] == 'd' || trimmed[i] == 'D')
                {
                    if (dIndex >= 0)
                    {
                        return false;
                    }

                    dIndex = i;
                }
            }

            if (dIndex < 0)
            {
                if (!TryParseStrictPositiveInt(trimmed, out int singleSides))
                {
                    return false;
                }

                if (singleSides < MinRollSides || singleSides > MaxRollSides)
                {
                    return false;
                }

                diceCount = 1;
                sides = singleSides;
                return true;
            }

            string left = trimmed.Substring(0, dIndex);
            string right = trimmed.Substring(dIndex + 1);

            if (left.Length == 0)
            {
                diceCount = 1;
            }
            else if (!TryParseStrictPositiveInt(left, out diceCount))
            {
                return false;
            }

            if (!TryParseStrictPositiveInt(right, out sides))
            {
                return false;
            }

            return diceCount >= MinRollDiceCount &&
                   diceCount <= MaxRollDiceCount &&
                   sides >= MinRollSides &&
                   sides <= MaxRollSides;
        }

        public static ChatCommandRole MapAuthorityRole(AuthorityRole authorityRole)
        {
            switch (authorityRole)
            {
                case AuthorityRole.ListenHost:
                    return ChatCommandRole.Host;
                case AuthorityRole.DedicatedServer:
                    return ChatCommandRole.ServerAuthority;
                default:
                    return ChatCommandRole.Any;
            }
        }

        public static string NormalizeCommandName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return string.Empty;
            }

            string trimmed = rawName.Trim();
            if (trimmed.Length > 0 && trimmed[0] == '/')
            {
                trimmed = trimmed.Substring(1);
            }

            StringBuilder sb = new StringBuilder(trimmed.Length);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c >= 'A' && c <= 'Z')
                {
                    sb.Append((char)(c - 'A' + 'a'));
                }
                else if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        public ChatCommandResult Execute(
            string rawInput,
            SessionId sessionId,
            uint stateEpoch,
            int senderSeatIndex,
            ulong senderOccupancyGeneration,
            PlatformUserId senderUserId,
            string senderDisplayName,
            AuthorityRole senderAuthorityRole,
            ChatCommandRole senderCommandRole,
            uint clientRequestId,
            ChatChannelKind sourceChannel)
        {
            if (!TryParseCommandLine(rawInput, out string cmdName, out List<string> args, out string rawArgs, out bool unclosedQuote))
            {
                return ChatCommandResult.NotACommand;
            }

            if (string.IsNullOrEmpty(cmdName))
            {
                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.UnknownCommand,
                    "multiplayer.chat.cmd.unknown",
                    string.Empty);
            }

            ChatCommandDescriptor descriptor;
            lock (_gate)
            {
                _commands.TryGetValue(cmdName, out descriptor);
            }

            if (descriptor == null)
            {
                // Unknown /cmd ALWAYS returns local error and NEVER leaks to public chat.
                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.UnknownCommand,
                    "multiplayer.chat.cmd.unknown",
                    cmdName);
            }

            if (unclosedQuote)
            {
                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.InvalidArguments,
                    "multiplayer.chat.cmd.unclosed_quote",
                    cmdName);
            }

            if (!HasRequiredRole(senderCommandRole, descriptor.RequiredRole))
            {
                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.PermissionDenied,
                    "multiplayer.chat.cmd.permission_denied",
                    cmdName);
            }

            ChatCommandContext context = new ChatCommandContext(
                sessionId,
                stateEpoch,
                senderSeatIndex,
                senderOccupancyGeneration,
                senderUserId,
                senderDisplayName,
                senderAuthorityRole,
                senderCommandRole,
                clientRequestId,
                sourceChannel,
                cmdName,
                args,
                rawArgs);

            return descriptor.Handler(context);
        }

        private void RegisterBuiltInCommands()
        {
            Register(new ChatCommandDescriptor(
                "help",
                ChatCommandRole.Any,
                ChatCommandExecutionSide.LocalOnly,
                ChatCommandDeliveryScope.LocalOnly,
                HandleHelp,
                "multiplayer.chat.cmd.help.usage",
                "multiplayer.chat.cmd.help.desc"));

            Register(new ChatCommandDescriptor(
                "roll",
                ChatCommandRole.Any,
                ChatCommandExecutionSide.ServerAuthoritative,
                ChatCommandDeliveryScope.RoomBroadcast,
                HandleRoll,
                "multiplayer.chat.cmd.roll.usage",
                "multiplayer.chat.cmd.roll.desc"));

            Register(new ChatCommandDescriptor(
                "kick",
                ChatCommandRole.Host,
                ChatCommandExecutionSide.ServerAuthoritative,
                ChatCommandDeliveryScope.LocalOnly,
                HandleKick,
                "multiplayer.chat.cmd.kick.usage",
                "multiplayer.chat.cmd.kick.desc"));
        }

        private ChatCommandResult HandleHelp(ChatCommandContext context)
        {
            if (context.Arguments.Count > 0)
            {
                string target = NormalizeCommandName(context.Arguments[0]);
                if (TryGetCommand(target, out ChatCommandDescriptor desc) &&
                    HasRequiredRole(context.SenderCommandRole, desc.RequiredRole))
                {
                    return ChatCommandResult.LocalFeedback(
                        ChatCommandStatus.Executed,
                        string.IsNullOrEmpty(desc.UsageKey) ? "multiplayer.chat.cmd.help.item" : desc.UsageKey,
                        desc.Name);
                }

                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.UnknownCommand,
                    "multiplayer.chat.cmd.unknown",
                    target);
            }

            IReadOnlyList<ChatCommandDescriptor> all = GetRegisteredCommands();
            List<string> visible = new List<string>(all.Count);
            for (int i = 0; i < all.Count; i++)
            {
                if (HasRequiredRole(context.SenderCommandRole, all[i].RequiredRole))
                {
                    visible.Add("/" + all[i].Name);
                }
            }

            return ChatCommandResult.LocalFeedback(
                ChatCommandStatus.Executed,
                "multiplayer.chat.cmd.help.list",
                string.Join(", ", visible));
        }

        private ChatCommandResult HandleRoll(ChatCommandContext context)
        {
            if (context.Arguments.Count > 1)
            {
                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.InvalidArguments,
                    "multiplayer.chat.cmd.roll.invalid_args",
                    context.RawArguments);
            }

            string expr = context.Arguments.Count == 1 ? context.Arguments[0] : string.Empty;
            if (!TryParseRollExpression(expr, out int diceCount, out int sides))
            {
                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.InvalidArguments,
                    "multiplayer.chat.cmd.roll.invalid_args",
                    expr);
            }

            if (context.ClientRequestId != 0u)
            {
                lock (_gate)
                {
                    if (_currentEpoch != context.StateEpoch)
                    {
                        _currentEpoch = context.StateEpoch;
                        _rollIdempotencyBySeat.Clear();
                    }

                    if (!_rollIdempotencyBySeat.TryGetValue(context.SenderSeatIndex, out SeatRollIdempotencyRing ring))
                    {
                        ring = new SeatRollIdempotencyRing(_rollIdempotencyCapacityPerSeat);
                        _rollIdempotencyBySeat[context.SenderSeatIndex] = ring;
                    }

                    RollIdempotencyKey key = new RollIdempotencyKey(
                        context.StateEpoch,
                        context.SenderSeatIndex,
                        context.SenderOccupancyGeneration,
                        context.ClientRequestId);
                    if (!ring.TryRecord(key))
                    {
                        return ChatCommandResult.Duplicate();
                    }
                }
            }

            int total = 0;
            StringBuilder rollsBuilder = new StringBuilder(diceCount * 4);
            for (int i = 0; i < diceCount; i++)
            {
                int value = _rngInclusive(1, sides);
                if (value < 1)
                {
                    value = 1;
                }
                else if (value > sides)
                {
                    value = sides;
                }

                total += value;
                if (i > 0)
                {
                    rollsBuilder.Append(',');
                }

                rollsBuilder.Append(value.ToString(CultureInfo.InvariantCulture));
            }

            string notation = diceCount.ToString(CultureInfo.InvariantCulture) + "d" + sides.ToString(CultureInfo.InvariantCulture);
            return ChatCommandResult.BroadcastLocalized(
                "multiplayer.chat.cmd.roll.result",
                context.SenderDisplayName,
                notation,
                total.ToString(CultureInfo.InvariantCulture),
                rollsBuilder.ToString());
        }

        private ChatCommandResult HandleKick(ChatCommandContext context)
        {
            if (context.Arguments.Count < 1 || string.IsNullOrWhiteSpace(context.Arguments[0]))
            {
                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.InvalidArguments,
                    "multiplayer.chat.cmd.kick.usage");
            }

            string targetToken = context.Arguments[0];
            bool hasSeatIndex = TryParseSeatTarget(targetToken, out int targetSeatIndex);
            string reason = context.Arguments.Count > 1
                ? string.Join(" ", SliceArguments(context.Arguments, 1))
                : string.Empty;

            Func<ChatKickCommandRequest, ChatCommandResult> handler;
            lock (_gate)
            {
                handler = _kickHandler;
            }

            if (handler == null)
            {
                return ChatCommandResult.LocalFeedback(
                    ChatCommandStatus.Failed,
                    "multiplayer.chat.cmd.kick.unavailable",
                    targetToken);
            }

            return handler(new ChatKickCommandRequest(context, targetToken, hasSeatIndex, targetSeatIndex, reason));
        }

        private static string[] SliceArguments(IReadOnlyList<string> args, int startIndex)
        {
            int count = args.Count - startIndex;
            if (count <= 0)
            {
                return Array.Empty<string>();
            }

            string[] slice = new string[count];
            for (int i = 0; i < count; i++)
            {
                slice[i] = args[startIndex + i];
            }

            return slice;
        }

        private static bool HasRequiredRole(ChatCommandRole actual, ChatCommandRole required)
        {
            return actual >= required;
        }

        private static bool TryParseStrictPositiveInt(string value, out int parsed)
        {
            parsed = 0;
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] < '0' || value[i] > '9')
                {
                    return false;
                }
            }

            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) && parsed > 0;
        }

        private static int DefaultCryptoRollInclusive(int minInclusive, int maxInclusive)
        {
            if (maxInclusive <= minInclusive)
            {
                return minInclusive;
            }

            long range = (long)maxInclusive - minInclusive + 1L;
            ulong uRange = (ulong)range;
            ulong limit = ulong.MaxValue - (ulong.MaxValue % uRange);
            byte[] buffer = new byte[8];

            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                while (true)
                {
                    rng.GetBytes(buffer);
                    ulong sample = BitConverter.ToUInt64(buffer, 0);
                    if (sample < limit)
                    {
                        return (int)(minInclusive + (long)(sample % uRange));
                    }
                }
            }
        }
    }
}
