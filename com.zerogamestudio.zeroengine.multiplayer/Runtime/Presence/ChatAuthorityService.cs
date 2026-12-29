using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer.Presence
{
    public enum ChatSendStatus : byte
    {
        Delivered = 0,
        CommandExecutedLocal = 1,
        CommandExecutedBroadcast = 2,
        CommandRejected = 3,
        DuplicateIgnored = 4,
        RejectedInvalidSeat = 5,
        RejectedInvalidPayload = 6,
        RejectedRateLimited = 7,
        RejectedPrivilege = 8,
        RejectedModerationBlocked = 9,
        RejectedModerationTimeout = 10,
        RejectedModerationPendingCap = 11,
        RejectedStaleOccupancy = 12
    }

    /// <summary>
    /// Output of authoritative chat routing containing a single authoritative ChatEnvelope
    /// (shared by Chat and Danmaku) plus exact authorized recipient seat indices after per-recipient
    /// ICommunicationPrivilegePolicy filtering.
    /// </summary>
    public readonly struct ChatDeliveryPlan
    {
        private readonly IReadOnlyList<int> _recipientSeatIndices;
        private readonly string _reasonKey;

        public ChatDeliveryPlan(
            ChatSendStatus status,
            bool hasEnvelope,
            ChatEnvelope envelope,
            IReadOnlyList<int> recipientSeatIndices,
            int droppedRecipientCount,
            bool hasSenderFeedback,
            ChatEnvelope senderFeedbackEnvelope,
            string reasonKey = "")
        {
            Status = status;
            HasEnvelope = hasEnvelope;
            Envelope = envelope;
            _recipientSeatIndices = recipientSeatIndices ?? Array.Empty<int>();
            DroppedRecipientCount = droppedRecipientCount < 0 ? 0 : droppedRecipientCount;
            HasSenderFeedback = hasSenderFeedback;
            SenderFeedbackEnvelope = senderFeedbackEnvelope;
            _reasonKey = reasonKey ?? string.Empty;
        }

        public ChatSendStatus Status { get; }
        public bool HasEnvelope { get; }
        public ChatEnvelope Envelope { get; }
        public IReadOnlyList<int> RecipientSeatIndices => _recipientSeatIndices ?? Array.Empty<int>();
        public int DroppedRecipientCount { get; }
        public bool HasSenderFeedback { get; }
        public ChatEnvelope SenderFeedbackEnvelope { get; }
        public string ReasonKey => _reasonKey ?? string.Empty;

        public bool Succeeded =>
            Status == ChatSendStatus.Delivered ||
            Status == ChatSendStatus.CommandExecutedLocal ||
            Status == ChatSendStatus.CommandExecutedBroadcast;
    }

    /// <summary>
    /// Server-side authoritative chat and danmaku router supporting ListenHost and DedicatedServer.
    /// Validates seat/occupancy, enforces sliding-window rate limits, routes slash commands, runs
    /// sync/bounded-async ITextModerationFilter with fail-closed timeout and (Epoch, OccGen) re-checks,
    /// and evaluates ICommunicationPrivilegePolicy per recipient (never blind broadcast).
    /// </summary>
    public sealed class ChatAuthorityService
    {
        private sealed class SeatState
        {
            public readonly Queue<double> SendTimestamps = new Queue<double>();

            public bool IsBound;
            public int SeatIndex;
            public ulong OccupancyGeneration;
            public UserIdentityKey Identity;
            public string DisplayName = string.Empty;
            public AuthorityRole AuthorityRole;
            public ChatCommandRole CommandRole;
            public int TeamId;
            public bool IsBot;
            public int PendingModerations;

            public void Reset()
            {
                SendTimestamps.Clear();
                IsBound = false;
                OccupancyGeneration = 0ul;
                Identity = default(UserIdentityKey);
                DisplayName = string.Empty;
                AuthorityRole = AuthorityRole.None;
                CommandRole = ChatCommandRole.Any;
                TeamId = 0;
                IsBot = false;
                PendingModerations = 0;
            }
        }

        private sealed class SessionModerationCounter
        {
            public int InFlightCount;
        }

        private readonly object _gate = new object();
        private readonly SeatState[] _seats = new SeatState[PointerPresenceConstants.MaxSeats];
        private readonly ChatPolicy _policy;
        private readonly ChatCommandRegistry _commandRegistry;
        private readonly ICommunicationPrivilegePolicy _privilegePolicy;
        private readonly ITextModerationFilter _moderationFilter;
        private readonly IChatPresetCatalog _presetCatalog;
        private readonly Func<long> _unixMsClock;
        private readonly Func<double> _monotonicSecondsClock;
        private readonly PresenceDiagnostics _diagnostics;

        private SessionId _sessionId;
        private uint _stateEpoch = 1u;
        private ulong _nextMessageId;
        private SessionModerationCounter _sessionModerationCounter = new SessionModerationCounter();

        public ChatAuthorityService(
            ChatPolicy policy = null,
            ChatCommandRegistry commandRegistry = null,
            ICommunicationPrivilegePolicy privilegePolicy = null,
            ITextModerationFilter moderationFilter = null,
            IChatPresetCatalog presetCatalog = null,
            Func<long> unixMsClock = null,
            Func<double> monotonicSecondsClock = null,
            PresenceDiagnostics diagnostics = null)
        {
            _policy = (policy ?? ChatPolicy.Default).Normalize();
            _commandRegistry = commandRegistry ?? new ChatCommandRegistry(rollIdempotencyCapacityPerSeat: _policy.MaxRollIdempotencyEntriesPerSeat);
            _privilegePolicy = privilegePolicy ?? ConfigurableCommunicationPrivilegePolicy.CreatePermissive();
            _moderationFilter = moderationFilter;
            _presetCatalog = presetCatalog;
            _unixMsClock = unixMsClock ?? DefaultUnixMsClock;
            _monotonicSecondsClock = monotonicSecondsClock ?? DefaultMonotonicSecondsClock;
            _diagnostics = diagnostics ?? new PresenceDiagnostics();

            for (int i = 0; i < _seats.Length; i++)
            {
                _seats[i] = new SeatState { SeatIndex = i };
            }
        }

        public SessionId SessionId
        {
            get { lock (_gate) { return _sessionId; } }
        }

        public uint StateEpoch
        {
            get { lock (_gate) { return _stateEpoch; } }
        }

        public ChatPolicy Policy => _policy;
        public ChatCommandRegistry CommandRegistry => _commandRegistry;
        public PresenceDiagnostics Diagnostics => _diagnostics;

        public void BeginSession(SessionId sessionId, uint stateEpoch)
        {
            uint resolvedEpoch = stateEpoch == 0u ? 1u : stateEpoch;
            lock (_gate)
            {
                _sessionId = sessionId;
                _stateEpoch = resolvedEpoch;
                _nextMessageId = 0ul;
                _sessionModerationCounter = new SessionModerationCounter();
                for (int i = 0; i < _seats.Length; i++)
                {
                    _seats[i].Reset();
                }
            }

            _commandRegistry.OnEpochChanged(resolvedEpoch);
        }

        public bool OnSeatBound(
            int seatIndex,
            ulong occupancyGeneration,
            UserIdentityKey identity,
            string displayName,
            AuthorityRole authorityRole = AuthorityRole.Client,
            int teamId = 0,
            bool isBot = false,
            ChatCommandRole? commandRoleOverride = null)
        {
            if (seatIndex < 0 || seatIndex >= _seats.Length || occupancyGeneration == 0ul)
            {
                return false;
            }

            string sanitizedName = ChatTextSanitizer.SanitizeDisplayName(displayName, _policy);
            lock (_gate)
            {
                SeatState seat = _seats[seatIndex];
                seat.Reset();
                seat.IsBound = true;
                seat.SeatIndex = seatIndex;
                seat.OccupancyGeneration = occupancyGeneration;
                seat.Identity = identity;
                seat.DisplayName = sanitizedName;
                seat.AuthorityRole = authorityRole;
                seat.CommandRole = commandRoleOverride ?? ChatCommandRegistry.MapAuthorityRole(authorityRole);
                seat.TeamId = teamId;
                seat.IsBot = isBot;
            }

            _commandRegistry.ClearRollIdempotencyForSeat(seatIndex);
            return true;
        }

        public bool OnSeatRevoked(int seatIndex, ulong expectedOccupancyGeneration = 0ul)
        {
            if (seatIndex < 0 || seatIndex >= _seats.Length)
            {
                return false;
            }

            bool revoked = false;
            lock (_gate)
            {
                SeatState seat = _seats[seatIndex];
                if (seat.IsBound && (expectedOccupancyGeneration == 0ul || seat.OccupancyGeneration == expectedOccupancyGeneration))
                {
                    seat.Reset();
                    revoked = true;
                }
            }

            if (revoked)
            {
                _commandRegistry.ClearRollIdempotencyForSeat(seatIndex);
            }

            return revoked;
        }

        public bool TryResolveSeatByNameOrIndex(string token, out int seatIndex, out bool isAmbiguous)
        {
            seatIndex = -1;
            isAmbiguous = false;
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            if (ChatCommandRegistry.TryParseSeatTarget(token, out int parsedSeat))
            {
                lock (_gate)
                {
                    if (_seats[parsedSeat].IsBound)
                    {
                        seatIndex = parsedSeat;
                        return true;
                    }

                    return false;
                }
            }

            string normalizedTarget = ChatTextSanitizer.SanitizeDisplayName(token, _policy);
            int matchedSeat = -1;
            int matchCount = 0;

            lock (_gate)
            {
                for (int i = 0; i < _seats.Length; i++)
                {
                    if (!_seats[i].IsBound)
                    {
                        continue;
                    }

                    if (string.Equals(_seats[i].DisplayName, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedSeat = i;
                        matchCount++;
                    }
                }
            }

            if (matchCount == 1)
            {
                seatIndex = matchedSeat;
                return true;
            }

            isAmbiguous = matchCount > 1;
            return false;
        }

        /// <summary>
        /// Server-originated system chat message helper (valid for both ListenHost and DedicatedServer).
        /// </summary>
        public ChatDeliveryPlan CreateSystemMessage(
            string localizationKey,
            string[] args = null,
            ChatDeliveryFlags deliveryFlags = ChatDeliveryFlags.None,
            int targetSeatIndex = -1)
        {
            return CreateServerOriginatedEnvelope(
                ChatChannelKind.System,
                localizationKey,
                args,
                deliveryFlags,
                targetSeatIndex);
        }

        /// <summary>
        /// Server-originated system danmaku helper (valid for both ListenHost and DedicatedServer).
        /// </summary>
        public ChatDeliveryPlan CreateSystemDanmaku(
            string localizationKey,
            string[] args = null,
            int targetSeatIndex = -1)
        {
            return CreateServerOriginatedEnvelope(
                ChatChannelKind.Danmaku,
                localizationKey,
                args,
                ChatDeliveryFlags.MirrorToDanmaku,
                targetSeatIndex);
        }

        public async Task<ChatDeliveryPlan> SubmitMessageAsync(
            int senderSeatIndex,
            ulong senderOccupancyGeneration,
            ChatSendRequest request,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            SessionId capturedSessionId;
            uint capturedEpoch;
            UserIdentityKey senderIdentity;
            string senderDisplayName;
            AuthorityRole senderAuthorityRole;
            ChatCommandRole senderCommandRole;
            int senderTeamId;

            double nowSeconds = _monotonicSecondsClock();

            lock (_gate)
            {
                if (senderSeatIndex < 0 || senderSeatIndex >= _seats.Length || senderOccupancyGeneration == 0ul)
                {
                    _diagnostics.RecordChatInvalidPayloadDrop();
                    return Rejected(ChatSendStatus.RejectedInvalidSeat, "multiplayer.chat.invalid_seat");
                }

                SeatState seat = _seats[senderSeatIndex];
                if (!seat.IsBound || seat.OccupancyGeneration != senderOccupancyGeneration || seat.IsBot)
                {
                    _diagnostics.RecordChatInvalidPayloadDrop();
                    return Rejected(ChatSendStatus.RejectedInvalidSeat, "multiplayer.chat.invalid_seat");
                }

                if (!IsValidClientChannel(request.Channel))
                {
                    _diagnostics.RecordChatInvalidPayloadDrop();
                    return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.invalid_channel");
                }

                bool isSlashCommand = request.MessageKind == ChatMessageKind.FreeText &&
                                      ChatCommandRegistry.IsCommandInput(request.ContentOrKey);
                if (request.Channel == ChatChannelKind.Whisper && !isSlashCommand)
                {
                    if (request.TargetSeatIndex < 0 || request.TargetSeatIndex >= _seats.Length ||
                        !_seats[request.TargetSeatIndex].IsBound || _seats[request.TargetSeatIndex].IsBot)
                    {
                        _diagnostics.RecordChatInvalidPayloadDrop();
                        return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.invalid_whisper_target");
                    }
                }

                if (!TryConsumeRateLimitLocked(seat, nowSeconds))
                {
                    _diagnostics.RecordChatRateLimitDrop();
                    ChatEnvelope rateFeedback = CreateFeedbackEnvelopeLocked(
                        senderSeatIndex,
                        "multiplayer.chat.rate_limited",
                        Array.Empty<string>());
                    return new ChatDeliveryPlan(
                        ChatSendStatus.RejectedRateLimited,
                        hasEnvelope: false,
                        envelope: default(ChatEnvelope),
                        recipientSeatIndices: Array.Empty<int>(),
                        droppedRecipientCount: 0,
                        hasSenderFeedback: true,
                        senderFeedbackEnvelope: rateFeedback,
                        reasonKey: "multiplayer.chat.rate_limited");
                }

                capturedSessionId = _sessionId;
                capturedEpoch = _stateEpoch;
                senderIdentity = seat.Identity;
                senderDisplayName = seat.DisplayName;
                senderAuthorityRole = seat.AuthorityRole;
                senderCommandRole = seat.CommandRole;
                senderTeamId = seat.TeamId;
            }

            // Route slash commands before free-text delivery.
            if (request.MessageKind == ChatMessageKind.FreeText &&
                ChatCommandRegistry.IsCommandInput(request.ContentOrKey))
            {
                return HandleSlashCommand(
                    capturedSessionId,
                    capturedEpoch,
                    senderSeatIndex,
                    senderOccupancyGeneration,
                    senderIdentity,
                    senderDisplayName,
                    senderAuthorityRole,
                    senderCommandRole,
                    senderTeamId,
                    request);
            }

            CommunicationChannelKind commChannel = request.Channel.ToCommunicationChannelKind();
            CommunicationMessageKind commKind = ResolvePlayerCommunicationMessageKind(request.MessageKind);

            string finalContentOrKey = string.Empty;
            string[] finalArgs = Array.Empty<string>();
            int finalPresetId = 0;

            if (request.MessageKind == ChatMessageKind.FreeText)
            {
                CommunicationEvaluation sendEval = _privilegePolicy.EvaluateSend(senderIdentity, commChannel, commKind);
                if (!sendEval.IsAllowed)
                {
                    _diagnostics.RecordChatPrivilegeDrop();
                    return CreatePrivilegeRejectedPlan(senderSeatIndex, sendEval);
                }

                string sanitizedBody = ChatTextSanitizer.SanitizeBody(request.ContentOrKey, _policy);
                if (string.IsNullOrEmpty(sanitizedBody))
                {
                    _diagnostics.RecordChatInvalidPayloadDrop();
                    return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.empty_message");
                }

                if (_moderationFilter != null)
                {
                    ModerationStepResult modResult = await RunModerationAsync(
                        senderSeatIndex,
                        senderOccupancyGeneration,
                        capturedEpoch,
                        senderIdentity,
                        commChannel,
                        sanitizedBody,
                        cancellationToken).ConfigureAwait(false);

                    if (!modResult.ShouldDeliver)
                    {
                        return modResult.FailurePlan;
                    }

                    finalContentOrKey = modResult.FinalText;
                }
                else
                {
                    finalContentOrKey = sanitizedBody;
                }
            }
            else if (request.MessageKind == ChatMessageKind.PresetEmote)
            {
                if (!IsValidPreset(request.PresetId))
                {
                    _diagnostics.RecordChatInvalidPayloadDrop();
                    return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.invalid_preset");
                }

                CommunicationEvaluation sendEval = _privilegePolicy.EvaluateSend(senderIdentity, commChannel, commKind);
                if (!sendEval.IsAllowed)
                {
                    _diagnostics.RecordChatPrivilegeDrop();
                    return CreatePrivilegeRejectedPlan(senderSeatIndex, sendEval);
                }

                finalPresetId = request.PresetId;
                finalContentOrKey = ChatTextSanitizer.SanitizeArg(request.ContentOrKey, _policy);
            }
            else if (request.MessageKind == ChatMessageKind.LocalizedKey)
            {
                if (!_policy.AllowClientLocalizedKeys)
                {
                    _diagnostics.RecordChatInvalidPayloadDrop();
                    return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.localized_key_forbidden");
                }

                CommunicationEvaluation sendEval = _privilegePolicy.EvaluateSend(senderIdentity, commChannel, commKind);
                if (!sendEval.IsAllowed)
                {
                    _diagnostics.RecordChatPrivilegeDrop();
                    return CreatePrivilegeRejectedPlan(senderSeatIndex, sendEval);
                }

                string sanitizedKey = ChatTextSanitizer.SanitizeArg(request.ContentOrKey, _policy);
                if (string.IsNullOrEmpty(sanitizedKey))
                {
                    _diagnostics.RecordChatInvalidPayloadDrop();
                    return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.invalid_key");
                }

                if (!TrySanitizeArgs(request.UnsafeArgsReference, out finalArgs))
                {
                    _diagnostics.RecordChatInvalidPayloadDrop();
                    return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.too_many_args");
                }

                finalContentOrKey = sanitizedKey;
            }
            else
            {
                _diagnostics.RecordChatInvalidPayloadDrop();
                return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.invalid_kind");
            }

            return BuildAuthoritativeDeliveryPlan(
                capturedEpoch,
                senderSeatIndex,
                senderOccupancyGeneration,
                senderIdentity,
                senderDisplayName,
                senderTeamId,
                request.Channel,
                request.MessageKind,
                finalContentOrKey,
                finalArgs,
                finalPresetId,
                request.DeliveryFlags,
                request.TargetSeatIndex,
                ChatSendStatus.Delivered);
        }

        private readonly struct ModerationStepResult
        {
            public ModerationStepResult(bool shouldDeliver, string finalText, ChatDeliveryPlan failurePlan)
            {
                ShouldDeliver = shouldDeliver;
                FinalText = finalText;
                FailurePlan = failurePlan;
            }

            public bool ShouldDeliver { get; }
            public string FinalText { get; }
            public ChatDeliveryPlan FailurePlan { get; }
        }

        private async Task<ModerationStepResult> RunModerationAsync(
            int senderSeatIndex,
            ulong senderOccupancyGeneration,
            uint capturedEpoch,
            UserIdentityKey senderIdentity,
            CommunicationChannelKind commChannel,
            string sanitizedBody,
            CancellationToken cancellationToken)
        {
            if (!_moderationFilter.IsAvailable)
            {
                _diagnostics.RecordChatModerationTimeout();
                if (_policy.FailClosedOnModerationUnavailable)
                {
                    return new ModerationStepResult(
                        false,
                        string.Empty,
                        CreateFeedbackRejection(
                            senderSeatIndex,
                            ChatSendStatus.RejectedModerationTimeout,
                            "multiplayer.chat.filter_unavailable"));
                }

                return new ModerationStepResult(true, sanitizedBody, default(ChatDeliveryPlan));
            }

            // Enforce per-seat and room-wide pending caps before dispatching async task.
            SessionModerationCounter capturedCounter;
            lock (_gate)
            {
                if (_stateEpoch != capturedEpoch)
                {
                    _diagnostics.RecordChatModerationStaleDrop();
                    return new ModerationStepResult(false, string.Empty, Rejected(ChatSendStatus.RejectedStaleOccupancy, "multiplayer.chat.stale_session"));
                }

                SeatState seat = _seats[senderSeatIndex];
                if (!seat.IsBound || seat.OccupancyGeneration != senderOccupancyGeneration)
                {
                    _diagnostics.RecordChatModerationStaleDrop();
                    return new ModerationStepResult(false, string.Empty, Rejected(ChatSendStatus.RejectedStaleOccupancy, "multiplayer.chat.stale_occupancy"));
                }

                capturedCounter = _sessionModerationCounter;
                if (seat.PendingModerations >= _policy.MaxPendingModerationsPerSeat ||
                    capturedCounter.InFlightCount >= _policy.MaxPendingModerationsPerRoom)
                {
                    _diagnostics.RecordChatModerationPendingCapDrop();
                    return new ModerationStepResult(
                        false,
                        string.Empty,
                        CreateFeedbackRejection(
                            senderSeatIndex,
                            ChatSendStatus.RejectedModerationPendingCap,
                            "multiplayer.chat.moderation_busy"));
                }

                seat.PendingModerations++;
                capturedCounter.InFlightCount++;
            }

            TextModerationResult result;
            bool timedOutOrFaulted = false;

            try
            {
                using (CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                using (CancellationTokenSource delayCts = new CancellationTokenSource())
                {
                    timeoutCts.CancelAfter(_policy.ModerationTimeoutMs);
                    Task<TextModerationResult> filterTask = _moderationFilter.FilterAsync(
                        sanitizedBody,
                        senderIdentity,
                        commChannel,
                        timeoutCts.Token);
                    Task delayTask = Task.Delay(_policy.ModerationTimeoutMs, delayCts.Token);

                    Task completed = await Task.WhenAny(filterTask, delayTask).ConfigureAwait(false);
                    if (completed == filterTask)
                    {
                        delayCts.Cancel();
                        result = await filterTask.ConfigureAwait(false);
                    }
                    else
                    {
                        timeoutCts.Cancel();
                        ObserveFaultsSilently(filterTask);
                        timedOutOrFaulted = true;
                        result = TextModerationResult.Unavailable("multiplayer.chat.filter_timeout");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                timedOutOrFaulted = true;
                result = TextModerationResult.Unavailable("multiplayer.chat.filter_timeout");
            }
            catch (Exception)
            {
                timedOutOrFaulted = true;
                result = TextModerationResult.Unavailable("multiplayer.chat.filter_error");
            }
            finally
            {
                lock (_gate)
                {
                    SeatState seat = _seats[senderSeatIndex];
                    if (seat.IsBound && seat.OccupancyGeneration == senderOccupancyGeneration && seat.PendingModerations > 0)
                    {
                        seat.PendingModerations--;
                    }

                    if (capturedCounter.InFlightCount > 0)
                    {
                        capturedCounter.InFlightCount--;
                    }
                }
            }

            // Re-verify (StateEpoch, OccupancyGeneration) after async completion.
            lock (_gate)
            {
                SeatState seat = _seats[senderSeatIndex];
                if (_stateEpoch != capturedEpoch || !seat.IsBound || seat.OccupancyGeneration != senderOccupancyGeneration)
                {
                    _diagnostics.RecordChatModerationStaleDrop();
                    return new ModerationStepResult(false, string.Empty, Rejected(ChatSendStatus.RejectedStaleOccupancy, "multiplayer.chat.stale_occupancy"));
                }
            }

            if (timedOutOrFaulted || result.Outcome == TextModerationOutcome.Unavailable)
            {
                _diagnostics.RecordChatModerationTimeout();
                if (_policy.FailClosedOnModerationUnavailable)
                {
                    string reason = string.IsNullOrEmpty(result.ReasonKey) ? "multiplayer.chat.filter_unavailable" : result.ReasonKey;
                    return new ModerationStepResult(
                        false,
                        string.Empty,
                        CreateFeedbackRejection(senderSeatIndex, ChatSendStatus.RejectedModerationTimeout, reason));
                }

                return new ModerationStepResult(true, sanitizedBody, default(ChatDeliveryPlan));
            }

            if (result.Outcome == TextModerationOutcome.Blocked)
            {
                _diagnostics.RecordChatModerationBlocked();
                string reason = string.IsNullOrEmpty(result.ReasonKey) ? "multiplayer.chat.blocked" : result.ReasonKey;
                return new ModerationStepResult(
                    false,
                    string.Empty,
                    CreateFeedbackRejection(senderSeatIndex, ChatSendStatus.RejectedModerationBlocked, reason));
            }

            if (result.Outcome == TextModerationOutcome.Filtered)
            {
                string reSanitized = ChatTextSanitizer.SanitizeBody(result.FilteredText, _policy);
                if (string.IsNullOrEmpty(reSanitized))
                {
                    _diagnostics.RecordChatModerationBlocked();
                    return new ModerationStepResult(
                        false,
                        string.Empty,
                        CreateFeedbackRejection(senderSeatIndex, ChatSendStatus.RejectedModerationBlocked, "multiplayer.chat.blocked"));
                }

                return new ModerationStepResult(true, reSanitized, default(ChatDeliveryPlan));
            }

            return new ModerationStepResult(true, sanitizedBody, default(ChatDeliveryPlan));
        }

        private ChatDeliveryPlan HandleSlashCommand(
            SessionId sessionId,
            uint stateEpoch,
            int senderSeatIndex,
            ulong senderOccupancyGeneration,
            UserIdentityKey senderIdentity,
            string senderDisplayName,
            AuthorityRole senderAuthorityRole,
            ChatCommandRole senderCommandRole,
            int senderTeamId,
            ChatSendRequest request)
        {
            ChatCommandResult cmdResult = _commandRegistry.Execute(
                request.ContentOrKey,
                sessionId,
                stateEpoch,
                senderSeatIndex,
                senderOccupancyGeneration,
                senderIdentity.UserId,
                senderDisplayName,
                senderAuthorityRole,
                senderCommandRole,
                request.ClientRequestId,
                request.Channel);

            if (cmdResult.Status == ChatCommandStatus.DuplicateIgnored)
            {
                return new ChatDeliveryPlan(
                    ChatSendStatus.DuplicateIgnored,
                    hasEnvelope: false,
                    envelope: default(ChatEnvelope),
                    recipientSeatIndices: Array.Empty<int>(),
                    droppedRecipientCount: 0,
                    hasSenderFeedback: false,
                    senderFeedbackEnvelope: default(ChatEnvelope),
                    reasonKey: cmdResult.FeedbackKey);
            }

            if (cmdResult.Status == ChatCommandStatus.UnknownCommand)
            {
                _diagnostics.RecordChatUnknownCommand();
                return CreateLocalCommandFeedbackPlan(senderSeatIndex, ChatSendStatus.CommandRejected, cmdResult);
            }

            if (cmdResult.Status == ChatCommandStatus.PermissionDenied ||
                cmdResult.Status == ChatCommandStatus.InvalidArguments ||
                cmdResult.Status == ChatCommandStatus.Failed)
            {
                return CreateLocalCommandFeedbackPlan(senderSeatIndex, ChatSendStatus.CommandRejected, cmdResult);
            }

            ChatChannelKind targetChannel;
            int targetSeatIndex = -1;
            switch (cmdResult.DeliveryScope)
            {
                case ChatCommandDeliveryScope.LocalOnly:
                    _diagnostics.RecordChatCommandExecuted();
                    return CreateLocalCommandFeedbackPlan(senderSeatIndex, ChatSendStatus.CommandExecutedLocal, cmdResult);

                case ChatCommandDeliveryScope.TargetWhisper:
                {
                    int whisperTarget = cmdResult.TargetSeatIndex;
                    bool isValidTarget;
                    lock (_gate)
                    {
                        isValidTarget = whisperTarget >= 0 &&
                                        whisperTarget < _seats.Length &&
                                        _seats[whisperTarget].IsBound &&
                                        !_seats[whisperTarget].IsBot;
                    }

                    if (!isValidTarget)
                    {
                        return CreateLocalCommandFeedbackPlan(
                            senderSeatIndex,
                            ChatSendStatus.CommandRejected,
                            ChatCommandResult.LocalFeedback(
                                ChatCommandStatus.InvalidArguments,
                                "multiplayer.chat.invalid_whisper_target"));
                    }

                    _diagnostics.RecordChatCommandExecuted();
                    targetChannel = ChatChannelKind.Whisper;
                    targetSeatIndex = whisperTarget;
                    break;
                }

                case ChatCommandDeliveryScope.TeamBroadcast:
                    _diagnostics.RecordChatCommandExecuted();
                    targetChannel = ChatChannelKind.Team;
                    break;

                case ChatCommandDeliveryScope.RoomBroadcast:
                default:
                    _diagnostics.RecordChatCommandExecuted();
                    targetChannel = request.Channel == ChatChannelKind.Whisper
                        ? ChatChannelKind.Room
                        : request.Channel;
                    break;
            }

            return BuildAuthoritativeDeliveryPlan(
                stateEpoch,
                senderSeatIndex,
                senderOccupancyGeneration,
                senderIdentity,
                senderDisplayName,
                senderTeamId,
                targetChannel,
                cmdResult.MessageKind,
                cmdResult.FeedbackKey,
                cmdResult.FeedbackArgs,
                presetId: 0,
                deliveryFlags: request.DeliveryFlags,
                targetSeatIndex: targetSeatIndex,
                successStatus: ChatSendStatus.CommandExecutedBroadcast);
        }

        private ChatDeliveryPlan BuildAuthoritativeDeliveryPlan(
            uint expectedEpoch,
            int senderSeatIndex,
            ulong senderOccupancyGeneration,
            UserIdentityKey senderIdentity,
            string senderDisplayName,
            int senderTeamId,
            ChatChannelKind channel,
            ChatMessageKind messageKind,
            string contentOrKey,
            string[] args,
            int presetId,
            ChatDeliveryFlags deliveryFlags,
            int targetSeatIndex,
            ChatSendStatus successStatus)
        {
            List<int> recipients = new List<int>(PointerPresenceConstants.MaxSeats);
            int droppedCount = 0;
            ChatEnvelope envelope;

            CommunicationChannelKind commChannel = channel.ToCommunicationChannelKind();
            CommunicationMessageKind commKind = ResolvePlayerCommunicationMessageKind(messageKind);

            lock (_gate)
            {
                SeatState senderSeat = _seats[senderSeatIndex];
                if (_stateEpoch != expectedEpoch || !senderSeat.IsBound || senderSeat.OccupancyGeneration != senderOccupancyGeneration)
                {
                    _diagnostics.RecordChatModerationStaleDrop();
                    return Rejected(ChatSendStatus.RejectedStaleOccupancy, "multiplayer.chat.stale_occupancy");
                }

                for (int i = 0; i < _seats.Length; i++)
                {
                    SeatState candidate = _seats[i];
                    if (!candidate.IsBound || candidate.IsBot)
                    {
                        continue;
                    }

                    if (!IsChannelRecipient(channel, senderSeatIndex, senderTeamId, targetSeatIndex, candidate))
                    {
                        continue;
                    }

                    if (candidate.SeatIndex == senderSeatIndex)
                    {
                        recipients.Add(candidate.SeatIndex);
                        continue;
                    }

                    CommunicationEvaluation deliveryEval = _privilegePolicy.EvaluateDelivery(
                        senderIdentity,
                        candidate.Identity,
                        commChannel,
                        commKind);

                    if (deliveryEval.IsAllowed)
                    {
                        recipients.Add(candidate.SeatIndex);
                    }
                    else
                    {
                        droppedCount++;
                    }
                }

                ulong messageId = ++_nextMessageId;
                envelope = new ChatEnvelope(
                    messageId,
                    _stateEpoch,
                    senderSeatIndex,
                    senderDisplayName,
                    channel,
                    messageKind,
                    contentOrKey,
                    args,
                    presetId,
                    deliveryFlags,
                    _unixMsClock(),
                    channel == ChatChannelKind.Whisper ? targetSeatIndex : -1);
            }

            if (droppedCount > 0)
            {
                _diagnostics.RecordChatPrivilegeDrop(droppedCount);
            }

            _diagnostics.RecordChatMessageAccepted();

            return new ChatDeliveryPlan(
                successStatus,
                hasEnvelope: true,
                envelope: envelope,
                recipientSeatIndices: recipients,
                droppedRecipientCount: droppedCount,
                hasSenderFeedback: false,
                senderFeedbackEnvelope: default(ChatEnvelope));
        }

        private ChatDeliveryPlan CreateServerOriginatedEnvelope(
            ChatChannelKind channel,
            string localizationKey,
            string[] args,
            ChatDeliveryFlags deliveryFlags,
            int targetSeatIndex)
        {
            string sanitizedKey = ChatTextSanitizer.SanitizeArg(localizationKey, _policy);
            if (string.IsNullOrEmpty(sanitizedKey))
            {
                _diagnostics.RecordChatInvalidPayloadDrop();
                return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.invalid_key");
            }

            if (!TrySanitizeArgs(args, out string[] sanitizedArgs))
            {
                _diagnostics.RecordChatInvalidPayloadDrop();
                return Rejected(ChatSendStatus.RejectedInvalidPayload, "multiplayer.chat.too_many_args");
            }

            List<int> recipients = new List<int>(PointerPresenceConstants.MaxSeats);
            ChatEnvelope envelope;

            lock (_gate)
            {
                if (targetSeatIndex >= 0)
                {
                    if (targetSeatIndex < _seats.Length && _seats[targetSeatIndex].IsBound && !_seats[targetSeatIndex].IsBot)
                    {
                        recipients.Add(targetSeatIndex);
                    }
                }
                else
                {
                    for (int i = 0; i < _seats.Length; i++)
                    {
                        if (_seats[i].IsBound && !_seats[i].IsBot)
                        {
                            recipients.Add(i);
                        }
                    }
                }

                ulong messageId = ++_nextMessageId;
                envelope = new ChatEnvelope(
                    messageId,
                    _stateEpoch,
                    senderSeatIndex: PointerPresenceConstants.DedicatedServerLocalSeatIndex,
                    senderDisplayName: string.Empty,
                    channel: channel,
                    messageKind: ChatMessageKind.LocalizedKey,
                    contentOrKey: sanitizedKey,
                    args: sanitizedArgs,
                    presetId: 0,
                    deliveryFlags: deliveryFlags,
                    serverUnixMs: _unixMsClock(),
                    targetSeatIndex: targetSeatIndex);
            }

            _diagnostics.RecordChatMessageAccepted();
            return new ChatDeliveryPlan(
                ChatSendStatus.Delivered,
                hasEnvelope: true,
                envelope: envelope,
                recipientSeatIndices: recipients,
                droppedRecipientCount: 0,
                hasSenderFeedback: false,
                senderFeedbackEnvelope: default(ChatEnvelope));
        }

        private ChatDeliveryPlan CreateLocalCommandFeedbackPlan(
            int senderSeatIndex,
            ChatSendStatus status,
            ChatCommandResult cmdResult)
        {
            ChatEnvelope feedback;
            lock (_gate)
            {
                feedback = CreateFeedbackEnvelopeLocked(senderSeatIndex, cmdResult.FeedbackKey, cmdResult.FeedbackArgs);
            }

            return new ChatDeliveryPlan(
                status,
                hasEnvelope: false,
                envelope: default(ChatEnvelope),
                recipientSeatIndices: new int[] { senderSeatIndex },
                droppedRecipientCount: 0,
                hasSenderFeedback: true,
                senderFeedbackEnvelope: feedback,
                reasonKey: cmdResult.FeedbackKey);
        }

        private ChatDeliveryPlan CreatePrivilegeRejectedPlan(int senderSeatIndex, CommunicationEvaluation eval)
        {
            if (!eval.ShouldNotifySender)
            {
                return Rejected(ChatSendStatus.RejectedPrivilege, eval.ReasonKey);
            }

            return CreateFeedbackRejection(senderSeatIndex, ChatSendStatus.RejectedPrivilege, eval.ReasonKey);
        }

        private ChatDeliveryPlan CreateFeedbackRejection(int senderSeatIndex, ChatSendStatus status, string reasonKey)
        {
            ChatEnvelope feedback;
            lock (_gate)
            {
                feedback = CreateFeedbackEnvelopeLocked(senderSeatIndex, reasonKey, Array.Empty<string>());
            }

            return new ChatDeliveryPlan(
                status,
                hasEnvelope: false,
                envelope: default(ChatEnvelope),
                recipientSeatIndices: Array.Empty<int>(),
                droppedRecipientCount: 0,
                hasSenderFeedback: true,
                senderFeedbackEnvelope: feedback,
                reasonKey: reasonKey);
        }

        private ChatEnvelope CreateFeedbackEnvelopeLocked(int targetSeatIndex, string key, string[] args)
        {
            ulong messageId = ++_nextMessageId;
            return new ChatEnvelope(
                messageId,
                _stateEpoch,
                senderSeatIndex: PointerPresenceConstants.DedicatedServerLocalSeatIndex,
                senderDisplayName: string.Empty,
                channel: ChatChannelKind.System,
                messageKind: ChatMessageKind.CommandFeedback,
                contentOrKey: key ?? string.Empty,
                args: args,
                presetId: 0,
                deliveryFlags: ChatDeliveryFlags.None,
                serverUnixMs: _unixMsClock(),
                targetSeatIndex: targetSeatIndex);
        }

        private bool TryConsumeRateLimitLocked(SeatState seat, double nowSeconds)
        {
            double cutoff = nowSeconds - _policy.RateLimitWindowSeconds;
            while (seat.SendTimestamps.Count > 0 && seat.SendTimestamps.Peek() <= cutoff)
            {
                seat.SendTimestamps.Dequeue();
            }

            if (seat.SendTimestamps.Count >= _policy.RateLimitMaxMessages)
            {
                return false;
            }

            seat.SendTimestamps.Enqueue(nowSeconds);
            return true;
        }

        private bool IsValidPreset(int presetId)
        {
            if (_presetCatalog != null)
            {
                return _presetCatalog.IsValidPreset(presetId);
            }

            return presetId > 0;
        }

        private bool TrySanitizeArgs(string[] rawArgs, out string[] sanitized)
        {
            if (rawArgs == null || rawArgs.Length == 0)
            {
                sanitized = Array.Empty<string>();
                return true;
            }

            if (rawArgs.Length > _policy.MaxArgsCount)
            {
                sanitized = Array.Empty<string>();
                return false;
            }

            sanitized = new string[rawArgs.Length];
            for (int i = 0; i < rawArgs.Length; i++)
            {
                sanitized[i] = ChatTextSanitizer.SanitizeArg(rawArgs[i], _policy);
            }

            return true;
        }

        private static CommunicationMessageKind ResolvePlayerCommunicationMessageKind(ChatMessageKind kind)
        {
            switch (kind)
            {
                case ChatMessageKind.FreeText:
                    return CommunicationMessageKind.FreeText;
                case ChatMessageKind.PresetEmote:
                case ChatMessageKind.LocalizedKey:
                case ChatMessageKind.CommandFeedback:
                    return CommunicationMessageKind.PresetPhrase;
                default:
                    return CommunicationMessageKind.FreeText;
            }
        }

        private static bool IsValidClientChannel(ChatChannelKind channel)
        {
            return channel == ChatChannelKind.Room ||
                   channel == ChatChannelKind.Team ||
                   channel == ChatChannelKind.Whisper ||
                   channel == ChatChannelKind.Danmaku;
        }

        private static bool IsChannelRecipient(
            ChatChannelKind channel,
            int senderSeatIndex,
            int senderTeamId,
            int targetSeatIndex,
            SeatState candidate)
        {
            switch (channel)
            {
                case ChatChannelKind.Room:
                case ChatChannelKind.Danmaku:
                    return true;
                case ChatChannelKind.Team:
                    return candidate.TeamId == senderTeamId;
                case ChatChannelKind.Whisper:
                    return candidate.SeatIndex == targetSeatIndex || candidate.SeatIndex == senderSeatIndex;
                default:
                    return false;
            }
        }

        private static ChatDeliveryPlan Rejected(ChatSendStatus status, string reasonKey)
        {
            return new ChatDeliveryPlan(
                status,
                hasEnvelope: false,
                envelope: default(ChatEnvelope),
                recipientSeatIndices: Array.Empty<int>(),
                droppedRecipientCount: 0,
                hasSenderFeedback: false,
                senderFeedbackEnvelope: default(ChatEnvelope),
                reasonKey: reasonKey);
        }

        private static long DefaultUnixMsClock()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        private static double DefaultMonotonicSecondsClock()
        {
            return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        }

        private static void ObserveFaultsSilently(Task task)
        {
            task.ContinueWith(
                t => { Exception _ = t.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }
}
