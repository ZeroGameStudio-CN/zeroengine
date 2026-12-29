using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Presence;

namespace ZeroEngine.Multiplayer.Tests.Presence
{
    public sealed class ChatAndSanitizerTests
    {
        private static readonly SessionId TestSession = new SessionId("sess-chat-01");

        private sealed class FakeModerationFilter : ITextModerationFilter
        {
            private readonly Func<string, UserIdentityKey, CommunicationChannelKind, CancellationToken, Task<TextModerationResult>> _handler;

            public FakeModerationFilter(
                bool isAvailable,
                Func<string, UserIdentityKey, CommunicationChannelKind, CancellationToken, Task<TextModerationResult>> handler)
            {
                IsAvailable = isAvailable;
                _handler = handler;
            }

            public bool IsAvailable { get; set; }

            public Task<TextModerationResult> FilterAsync(
                string text,
                UserIdentityKey sender,
                CommunicationChannelKind channel,
                CancellationToken cancellationToken)
            {
                return _handler(text, sender, channel, cancellationToken);
            }
        }

        [Test]
        public void Sanitizer_StripsBomControlsBidiLoneSurrogatesZalgoAndNormalizesNewlines()
        {
            // BOM + Bidi overrides (RLO \u202E, LRI \u2066, RLM \u200F, ALM \u061C) + C0 (\u0000, \u001B) + C1 (\u0085, \u009F) + lone surrogates.
            string hostile = "\uFEFFHe\u202Ello\u2066\u200F\u061C\u0000\u001B\u007F\u009F" + "\uD800" + "W\uDC00orld\r\nNext\rLine";
            string collapsed = ChatTextSanitizer.Sanitize(hostile, 100, 300, ChatNewlineMode.CollapseToSpace);
            Assert.That(collapsed, Is.EqualTo("HelloWorld Next Line"));

            string stripped = ChatTextSanitizer.Sanitize("A\r\nB\rC\nD", 100, 300, ChatNewlineMode.Strip);
            Assert.That(stripped, Is.EqualTo("ABCD"));

            string preserved = ChatTextSanitizer.Sanitize("A\r\nB\rC", 100, 300, ChatNewlineMode.PreserveSingleLf);
            Assert.That(preserved, Is.EqualTo("A\nB\nC"));

            // Zalgo combining mark cap (default 2 per base; orphaned leading combining marks stripped).
            string zalgo = "\u0301\u0302a" + new string('\u0301', 40) + "b" + new string('\u0308', 20);
            string cleanedZalgo = ChatTextSanitizer.Sanitize(zalgo, 100, 300, ChatNewlineMode.CollapseToSpace, maxCombiningMarksPerBase: 2);
            Assert.That(cleanedZalgo, Is.EqualTo("a\u0301\u0301b\u0308\u0308"));
        }

        [Test]
        public void Sanitizer_TruncatesByGraphemeAndUtf8BytesWithoutSplittingZwjEmojiOrCjk()
        {
            const string familyEmoji = "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466"; // 👨‍👩‍👧‍👦 (25 UTF-8 bytes, 1 grapheme)
            Assert.That(Encoding.UTF8.GetByteCount(familyEmoji), Is.EqualTo(25));
            Assert.That(ChatTextSanitizer.CountGraphemes(familyEmoji), Is.EqualTo(1));

            // Fits within 1 grapheme when byte cap >= 25.
            Assert.That(ChatTextSanitizer.Sanitize(familyEmoji + "!", maxGraphemes: 1, maxUtf8Bytes: 100), Is.EqualTo(familyEmoji));

            // Byte cap smaller than ZWJ emoji MUST NOT split the emoji into broken fragments!
            Assert.That(ChatTextSanitizer.Sanitize("Hi" + familyEmoji, maxGraphemes: 10, maxUtf8Bytes: 20), Is.EqualTo("Hi"));
            Assert.That(ChatTextSanitizer.Sanitize(familyEmoji, maxGraphemes: 10, maxUtf8Bytes: 10), Is.EqualTo(string.Empty));

            // CJK (3 UTF-8 bytes each): 4 graphemes = 12 bytes. Cap at 7 bytes => cleanly keeps 2 chars (6 bytes).
            string cjk = "你好世界";
            Assert.That(ChatTextSanitizer.Sanitize(cjk, maxGraphemes: 10, maxUtf8Bytes: 7), Is.EqualTo("你好"));
            Assert.That(ChatTextSanitizer.Sanitize(cjk, maxGraphemes: 3, maxUtf8Bytes: 100), Is.EqualTo("你好世"));

            // Regional Indicator flag pairs and skin-tone modifiers stay intact as single graphemes.
            const string flags = "\U0001F1FA\U0001F1F8\U0001F1E8\U0001F1F3"; // 🇺🇸🇨🇳
            const string skinToneWave = "\U0001F44B\U0001F3FD"; // 👋🏽
            Assert.That(ChatTextSanitizer.CountGraphemes(flags), Is.EqualTo(2));
            Assert.That(ChatTextSanitizer.CountGraphemes(skinToneWave), Is.EqualTo(1));
            Assert.That(ChatTextSanitizer.TruncateGraphemes(flags, 1), Is.EqualTo("\U0001F1FA\U0001F1F8"));
            Assert.That(ChatTextSanitizer.TruncateGraphemes(skinToneWave + "x", 1), Is.EqualTo(skinToneWave));
        }

        [Test]
        public async Task ChatAuthority_TeamWhisperAmbiguousNamesTurkishLocaleAndRoomModerationCap()
        {
            // Turkish-I safe command parsing under tr-TR culture.
            System.Globalization.CultureInfo previousCulture = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
                Assert.That(ChatCommandRegistry.NormalizeCommandName("/KICK"), Is.EqualTo("kick"));
                Assert.That(ChatCommandRegistry.NormalizeCommandName("/INFO"), Is.EqualTo("info"));
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = previousCulture;
            }

            // Room-wide pending moderation cap + filter Unavailable/Filtered/Blocked + Team & Whisper routing.
            TaskCompletionSource<TextModerationResult> pending0 = new TaskCompletionSource<TextModerationResult>();
            TaskCompletionSource<TextModerationResult> pending1 = new TaskCompletionSource<TextModerationResult>();
            int callIndex = 0;
            FakeModerationFilter roomCapFilter = new FakeModerationFilter(true, (text, _, __, ___) =>
            {
                int idx = Interlocked.Increment(ref callIndex);
                if (idx == 1) return pending0.Task;
                if (idx == 2) return pending1.Task;
                return Task.FromResult(TextModerationResult.Filter(text + "\u202E_clean"));
            });

            ChatPolicy policy = new ChatPolicy
            {
                ModerationTimeoutMs = 2000,
                MaxPendingModerationsPerSeat = 2,
                MaxPendingModerationsPerRoom = 2,
                FailClosedOnModerationUnavailable = true,
                RateLimitMaxMessages = 20
            };

            ChatAuthorityService authority = new ChatAuthorityService(policy, moderationFilter: roomCapFilter);
            authority.BeginSession(TestSession, 1u);
            authority.OnSeatBound(0, 1ul, new UserIdentityKey("steam", new PlatformUserId("u0")), "Twin", AuthorityRole.ListenHost, teamId: 1);
            authority.OnSeatBound(1, 2ul, new UserIdentityKey("steam", new PlatformUserId("u1")), "Twin", AuthorityRole.Client, teamId: 1);
            authority.OnSeatBound(2, 3ul, new UserIdentityKey("steam", new PlatformUserId("u2")), "Enemy", AuthorityRole.Client, teamId: 2);

            // Ambiguous duplicate display name fails cleanly while #seat resolves unambiguously.
            Assert.That(authority.TryResolveSeatByNameOrIndex("Twin", out _, out bool isAmbiguous), Is.False);
            Assert.That(isAmbiguous, Is.True);
            Assert.That(authority.TryResolveSeatByNameOrIndex("#1", out int seatByHash, out bool hashAmbiguous), Is.True);
            Assert.That(seatByHash, Is.EqualTo(1));
            Assert.That(hashAmbiguous, Is.False);

            // Client cannot forge System channel or LocalizedKey.
            ChatDeliveryPlan forgedSystem = await authority.SubmitMessageAsync(
                0, 1ul, new ChatSendRequest(ChatChannelKind.System, ChatMessageKind.FreeText, "fake"));
            Assert.That(forgedSystem.Status, Is.EqualTo(ChatSendStatus.RejectedInvalidPayload));

            ChatDeliveryPlan forgedLoc = await authority.SubmitMessageAsync(
                0, 1ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.LocalizedKey, "fake.key"));
            Assert.That(forgedLoc.Status, Is.EqualTo(ChatSendStatus.RejectedInvalidPayload));

            // Room-wide cap = 2 across seats 0 and 1 blocks seat 2.
            Task<ChatDeliveryPlan> t0 = authority.SubmitMessageAsync(0, 1ul, new ChatSendRequest(ChatChannelKind.Team, ChatMessageKind.FreeText, "team msg"));
            Task<ChatDeliveryPlan> t1 = authority.SubmitMessageAsync(1, 2ul, new ChatSendRequest(ChatChannelKind.Whisper, ChatMessageKind.FreeText, "psst", targetSeatIndex: 2));
            ChatDeliveryPlan roomCapped = await authority.SubmitMessageAsync(2, 3ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "blocked by cap"));
            Assert.That(roomCapped.Status, Is.EqualTo(ChatSendStatus.RejectedModerationPendingCap));

            pending0.SetResult(TextModerationResult.Allow("team msg"));
            pending1.SetResult(TextModerationResult.Filter("p\u202Esst"));
            ChatDeliveryPlan teamPlan = await t0;
            ChatDeliveryPlan whisperPlan = await t1;

            Assert.That(teamPlan.Status, Is.EqualTo(ChatSendStatus.Delivered));
            Assert.That(teamPlan.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 1 }));
            Assert.That(whisperPlan.Status, Is.EqualTo(ChatSendStatus.Delivered));
            Assert.That(whisperPlan.RecipientSeatIndices, Is.EquivalentTo(new[] { 1, 2 }));
            Assert.That(whisperPlan.Envelope.ContentOrKey, Is.EqualTo("psst"), "Filtered moderation output must be re-sanitized.");

            // Unavailable filter fails closed.
            roomCapFilter.IsAvailable = false;
            ChatDeliveryPlan unavailPlan = await authority.SubmitMessageAsync(2, 3ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "hello"));
            Assert.That(unavailPlan.Status, Is.EqualTo(ChatSendStatus.RejectedModerationTimeout));
            Assert.That(unavailPlan.HasEnvelope, Is.False);
        }

        [Test]
        public void CommandRegistry_QuotedArgsSeatTargetsUnknownCmdRollBoundsAndIdempotency()
        {
            int rngCalls = 0;
            ChatKickCommandRequest? capturedKick = null;
            ChatCommandRegistry registry = new ChatCommandRegistry(
                rngInclusive: (min, max) =>
                {
                    rngCalls++;
                    return Math.Min(max, min + rngCalls);
                },
                kickHandler: req =>
                {
                    capturedKick = req;
                    return ChatCommandResult.LocalFeedback(ChatCommandStatus.Executed, "multiplayer.chat.cmd.kick.ok", req.RawTargetToken);
                });

            // Quoted arguments & #seat target.
            ChatCommandResult kickQuoted = registry.Execute(
                "/kick \"Player Name\" \"afking in lobby\"",
                TestSession, 1u, 0, 1ul, new PlatformUserId("host"), "Host",
                AuthorityRole.ListenHost, ChatCommandRole.Host, 1u, ChatChannelKind.Room);
            Assert.That(kickQuoted.Status, Is.EqualTo(ChatCommandStatus.Executed));
            Assert.That(capturedKick.HasValue, Is.True);
            Assert.That(capturedKick.Value.RawTargetToken, Is.EqualTo("Player Name"));
            Assert.That(capturedKick.Value.HasSeatIndex, Is.False);
            Assert.That(capturedKick.Value.Reason, Is.EqualTo("afking in lobby"));

            ChatCommandResult kickSeat = registry.Execute(
                "/kick #2 griefing",
                TestSession, 1u, 0, 1ul, new PlatformUserId("host"), "Host",
                AuthorityRole.ListenHost, ChatCommandRole.Host, 2u, ChatChannelKind.Room);
            Assert.That(kickSeat.Status, Is.EqualTo(ChatCommandStatus.Executed));
            Assert.That(capturedKick.Value.HasSeatIndex, Is.True);
            Assert.That(capturedKick.Value.TargetSeatIndex, Is.EqualTo(2));

            // Regular client cannot /kick.
            ChatCommandResult kickDenied = registry.Execute(
                "/kick #1",
                TestSession, 1u, 1, 1ul, new PlatformUserId("guest"), "Guest",
                AuthorityRole.Client, ChatCommandRole.Any, 3u, ChatChannelKind.Room);
            Assert.That(kickDenied.Status, Is.EqualTo(ChatCommandStatus.PermissionDenied));
            Assert.That(kickDenied.DeliveryScope, Is.EqualTo(ChatCommandDeliveryScope.LocalOnly));

            // Unknown /cmd NEVER leaks to public chat.
            ChatCommandResult unknown = registry.Execute(
                "/nonexistent foo bar",
                TestSession, 1u, 1, 1ul, new PlatformUserId("guest"), "Guest",
                AuthorityRole.Client, ChatCommandRole.Any, 4u, ChatChannelKind.Room);
            Assert.That(unknown.Status, Is.EqualTo(ChatCommandStatus.UnknownCommand));
            Assert.That(unknown.DeliveryScope, Is.EqualTo(ChatCommandDeliveryScope.LocalOnly));

            // /roll invalid bounds rejected.
            Assert.That(ChatCommandRegistry.TryParseRollExpression("0d6", out _, out _), Is.False);
            Assert.That(ChatCommandRegistry.TryParseRollExpression("999d999", out _, out _), Is.False);
            Assert.That(ChatCommandRegistry.TryParseRollExpression("21d6", out _, out _), Is.False);
            Assert.That(ChatCommandRegistry.TryParseRollExpression("1d1", out _, out _), Is.False);
            Assert.That(ChatCommandRegistry.TryParseRollExpression("1d1001", out _, out _), Is.False);
            Assert.That(ChatCommandRegistry.TryParseRollExpression("2d6", out int n, out int m), Is.True);
            Assert.That(n, Is.EqualTo(2));
            Assert.That(m, Is.EqualTo(6));

            // /roll idempotency keyed by (Epoch, Seat, OccGen, ClientRequestId).
            ChatCommandResult roll1 = registry.Execute(
                "/roll 2d6",
                TestSession, 1u, 1, 10ul, new PlatformUserId("guest"), "Guest",
                AuthorityRole.Client, ChatCommandRole.Any, clientRequestId: 77u, ChatChannelKind.Room);
            Assert.That(roll1.Status, Is.EqualTo(ChatCommandStatus.Executed));
            Assert.That(roll1.DeliveryScope, Is.EqualTo(ChatCommandDeliveryScope.RoomBroadcast));
            Assert.That(rngCalls, Is.EqualTo(2));

            ChatCommandResult rollDup = registry.Execute(
                "/roll 2d6",
                TestSession, 1u, 1, 10ul, new PlatformUserId("guest"), "Guest",
                AuthorityRole.Client, ChatCommandRole.Any, clientRequestId: 77u, ChatChannelKind.Room);
            Assert.That(rollDup.Status, Is.EqualTo(ChatCommandStatus.DuplicateIgnored));
            Assert.That(rngCalls, Is.EqualTo(2), "Duplicate request ID must not re-invoke RNG.");

            // Clearing on disconnect or epoch bump allows fresh execution.
            registry.ClearRollIdempotencyForSeat(1);
            ChatCommandResult rollAfterDisconnect = registry.Execute(
                "/roll 1d20",
                TestSession, 1u, 1, 11ul, new PlatformUserId("guest"), "Guest",
                AuthorityRole.Client, ChatCommandRole.Any, clientRequestId: 77u, ChatChannelKind.Room);
            Assert.That(rollAfterDisconnect.Status, Is.EqualTo(ChatCommandStatus.Executed));
            Assert.That(rngCalls, Is.EqualTo(3));
        }

        [Test]
        public async Task ChatAuthority_EnforcesPerRecipientPrivilegesUnknownCmdIsolationAndRateLimits()
        {
            double now = 100.0;
            long unixMs = 1700000000000L;

            ConfigurableCommunicationPrivilegePolicy policy = ConfigurableCommunicationPrivilegePolicy.CreateFailClosed();
            UserIdentityKey pcHost = new UserIdentityKey("steam", new PlatformUserId("pc_host"));
            UserIdentityKey pcFriend = new UserIdentityKey("steam", new PlatformUserId("pc_friend"));
            UserIdentityKey consolePresetOnly = new UserIdentityKey("psn", new PlatformUserId("console_user"));
            UserIdentityKey pcMutedSender = new UserIdentityKey("steam", new PlatformUserId("pc_muted"));

            policy.SetFreeTextPrivilege(pcHost, true);
            policy.SetFreeTextPrivilege(pcFriend, true);
            policy.SetFreeTextPrivilege(consolePresetOnly, false);
            policy.SetFreeTextPrivilege(pcMutedSender, true);
            policy.SetBlocked(pcMutedSender, pcHost, true);

            ChatPolicy chatPolicy = new ChatPolicy
            {
                RateLimitMaxMessages = 3,
                RateLimitWindowSeconds = 5.0
            };

            PresenceDiagnostics diagnostics = new PresenceDiagnostics();
            ChatAuthorityService authority = new ChatAuthorityService(
                chatPolicy,
                privilegePolicy: policy,
                presetCatalog: new ChatPresetCatalog(new[] { 10, 20 }),
                unixMsClock: () => unixMs,
                monotonicSecondsClock: () => now,
                diagnostics: diagnostics);

            authority.BeginSession(TestSession, 1u);
            authority.OnSeatBound(0, 1ul, pcHost, "Host", AuthorityRole.ListenHost);
            authority.OnSeatBound(1, 2ul, pcFriend, "Friend", AuthorityRole.Client);
            authority.OnSeatBound(2, 3ul, consolePresetOnly, "ConsolePlayer", AuthorityRole.Client);
            authority.OnSeatBound(3, 4ul, pcMutedSender, "MutedByMe", AuthorityRole.Client);

            // PC free-text sender -> PC friend receives; Console preset-only dropped; Muted recipient skipped!
            ChatDeliveryPlan plan = await authority.SubmitMessageAsync(
                0, 1ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "Hello team!", deliveryFlags: ChatDeliveryFlags.MirrorToDanmaku));

            Assert.That(plan.Status, Is.EqualTo(ChatSendStatus.Delivered));
            Assert.That(plan.HasEnvelope, Is.True);
            Assert.That(plan.Envelope.MessageId, Is.EqualTo(1ul));
            Assert.That(plan.Envelope.ShouldMirrorToDanmaku, Is.True);
            Assert.That(plan.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 1 }));
            Assert.That(plan.DroppedRecipientCount, Is.EqualTo(2));

            // Console preset-only sender cannot send FreeText (downgraded/denied with sender feedback).
            ChatDeliveryPlan consoleFreeText = await authority.SubmitMessageAsync(
                2, 3ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "Can I type?"));
            Assert.That(consoleFreeText.Status, Is.EqualTo(ChatSendStatus.RejectedPrivilege));
            Assert.That(consoleFreeText.HasEnvelope, Is.False);
            Assert.That(consoleFreeText.HasSenderFeedback, Is.True);

            // Console preset-only sender CAN send valid PresetEmote and ALL 4 seats receive it.
            ChatDeliveryPlan consolePreset = await authority.SubmitMessageAsync(
                2, 3ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.PresetEmote, presetId: 10));
            Assert.That(consolePreset.Status, Is.EqualTo(ChatSendStatus.Delivered));
            Assert.That(consolePreset.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 1, 2, 3 }));

            // Unknown /cmd returns local feedback only — never public envelope!
            ChatDeliveryPlan unknownCmd = await authority.SubmitMessageAsync(
                0, 1ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "/typo arg1"));
            Assert.That(unknownCmd.Status, Is.EqualTo(ChatSendStatus.CommandRejected));
            Assert.That(unknownCmd.HasEnvelope, Is.False);
            Assert.That(unknownCmd.HasSenderFeedback, Is.True);
            Assert.That(unknownCmd.SenderFeedbackEnvelope.ContentOrKey, Is.EqualTo("multiplayer.chat.cmd.unknown"));

            // Rate limit: seat 0 already sent 2 messages (Hello + /typo); 3rd passes, 4th rejected within 5s window.
            ChatDeliveryPlan third = await authority.SubmitMessageAsync(
                0, 1ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "msg 3"));
            Assert.That(third.Status, Is.EqualTo(ChatSendStatus.Delivered));

            ChatDeliveryPlan fourth = await authority.SubmitMessageAsync(
                0, 1ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "msg 4"));
            Assert.That(fourth.Status, Is.EqualTo(ChatSendStatus.RejectedRateLimited));

            // Advance monotonic clock past window -> seat 0 allowed again.
            now += 6.0;
            ChatDeliveryPlan fifth = await authority.SubmitMessageAsync(
                0, 1ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "msg 5"));
            Assert.That(fifth.Status, Is.EqualTo(ChatSendStatus.Delivered));

            // DedicatedServer / server-originated system danmaku works with SenderSeatIndex == -1.
            ChatDeliveryPlan sysDanmaku = authority.CreateSystemDanmaku("game.boss_spawned", new[] { "Hydra" });
            Assert.That(sysDanmaku.Status, Is.EqualTo(ChatSendStatus.Delivered));
            Assert.That(sysDanmaku.Envelope.SenderSeatIndex, Is.EqualTo(-1));
            Assert.That(sysDanmaku.Envelope.IsSystemOriginated, Is.True);
            Assert.That(sysDanmaku.Envelope.ShouldMirrorToDanmaku, Is.True);
            Assert.That(sysDanmaku.RecipientSeatIndices.Count, Is.EqualTo(4));
        }

        [Test]
        public async Task ChatAuthority_AsyncModerationFailClosedTimeoutPendingCapAndStaleOccupancyDrop()
        {
            // 1. Timeout fail-closed (even if filter ignores CancellationToken!).
            TaskCompletionSource<TextModerationResult> neverCompletes = new TaskCompletionSource<TextModerationResult>();
            FakeModerationFilter hangingFilter = new FakeModerationFilter(true, (_, __, ___, ____) => neverCompletes.Task);

            PresenceDiagnostics diagnostics = new PresenceDiagnostics();
            ChatPolicy policy = new ChatPolicy
            {
                ModerationTimeoutMs = 40,
                MaxPendingModerationsPerSeat = 1,
                MaxPendingModerationsPerRoom = 2,
                FailClosedOnModerationUnavailable = true,
                RateLimitMaxMessages = 20
            };

            ChatAuthorityService authority = new ChatAuthorityService(
                policy,
                moderationFilter: hangingFilter,
                diagnostics: diagnostics);
            authority.BeginSession(TestSession, 1u);
            authority.OnSeatBound(0, 10ul, new UserIdentityKey("steam", new PlatformUserId("u0")), "P0");

            ChatDeliveryPlan timedOut = await authority.SubmitMessageAsync(
                0, 10ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "secret"));
            Assert.That(timedOut.Status, Is.EqualTo(ChatSendStatus.RejectedModerationTimeout));
            Assert.That(timedOut.HasEnvelope, Is.False);
            Assert.That(diagnostics.CaptureSnapshot().ChatModerationTimeouts, Is.EqualTo(1));

            // 2. Pending cap + stale (Epoch, OccupancyGeneration) drop on completion.
            TaskCompletionSource<TextModerationResult> controlledTcs = new TaskCompletionSource<TextModerationResult>();
            FakeModerationFilter controlledFilter = new FakeModerationFilter(true, (_, __, ___, ____) => controlledTcs.Task);
            ChatPolicy capPolicy = new ChatPolicy
            {
                ModerationTimeoutMs = 2000,
                MaxPendingModerationsPerSeat = 1,
                MaxPendingModerationsPerRoom = 2,
                FailClosedOnModerationUnavailable = true,
                RateLimitMaxMessages = 20
            };

            PresenceDiagnostics diag2 = new PresenceDiagnostics();
            ChatAuthorityService auth2 = new ChatAuthorityService(capPolicy, moderationFilter: controlledFilter, diagnostics: diag2);
            auth2.BeginSession(TestSession, 2u);
            auth2.OnSeatBound(0, 20ul, new UserIdentityKey("steam", new PlatformUserId("u0")), "P0");

            Task<ChatDeliveryPlan> firstInFlight = auth2.SubmitMessageAsync(
                0, 20ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "first"));

            // While first is pending, second hits per-seat pending cap = 1.
            ChatDeliveryPlan capped = await auth2.SubmitMessageAsync(
                0, 20ul,
                new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "second"));
            Assert.That(capped.Status, Is.EqualTo(ChatSendStatus.RejectedModerationPendingCap));
            Assert.That(diag2.CaptureSnapshot().ChatModerationPendingCapDrops, Is.EqualTo(1));

            // Revoke seat 0 BEFORE filter completes -> stale occupancy drop!
            auth2.OnSeatRevoked(0, 20ul);
            controlledTcs.SetResult(TextModerationResult.Allow("first"));

            ChatDeliveryPlan staleResult = await firstInFlight;
            Assert.That(staleResult.Status, Is.EqualTo(ChatSendStatus.RejectedStaleOccupancy));
            Assert.That(staleResult.HasEnvelope, Is.False);
            Assert.That(diag2.CaptureSnapshot().ChatModerationStaleDrops, Is.EqualTo(1));
        }

        [Test]
        public void ChatClientStore_EnforcesCountAndUtf8ByteCapsDedupUnreadClearChannelAndInputHistory()
        {
            ChatPolicy policy = new ChatPolicy
            {
                MaxHistoryMessagesPerChannel = 10,
                MaxHistoryUtf8BytesPerChannel = 40, // Tight UTF-8 byte cap!
                MaxInputHistoryCount = 32
            };

            ChatClientStore store = new ChatClientStore(policy);
            store.SetLocalSeatIndex(0);
            store.SetPanelState(isOpen: false, activeChannel: ChatChannelKind.Room);

            int chatAddedEvents = 0;
            int danmakuAddedEvents = 0;
            store.ChatMessageAdded += _ => chatAddedEvents++;
            store.DanmakuMessageAdded += _ => danmakuAddedEvents++;

            // Single ChatEnvelope with MirrorToDanmaku emits once to Chat AND once to Danmaku.
            ChatEnvelope env1 = new ChatEnvelope(1ul, 1u, 1, "P1", ChatChannelKind.Room, ChatMessageKind.FreeText, "1234567890", deliveryFlags: ChatDeliveryFlags.MirrorToDanmaku);
            Assert.That(store.TryIngest(in env1, out bool toChat, out bool toDanmaku), Is.True);
            Assert.That(toChat, Is.True);
            Assert.That(toDanmaku, Is.True);
            Assert.That(chatAddedEvents, Is.EqualTo(1));
            Assert.That(danmakuAddedEvents, Is.EqualTo(1));

            // Duplicate (StateEpoch=1, MessageId=1) is ignored completely!
            Assert.That(store.TryIngest(in env1, out toChat, out toDanmaku), Is.False);
            Assert.That(chatAddedEvents, Is.EqualTo(1));
            Assert.That(danmakuAddedEvents, Is.EqualTo(1));

            // Different epoch with same MessageId=1 MUST NOT be falsely deduplicated!
            string[] mutableArgs = new[] { "orig" };
            ChatEnvelope envNextEpoch = new ChatEnvelope(1ul, 2u, 1, "P1", ChatChannelKind.Danmaku, ChatMessageKind.LocalizedKey, "evt.next", mutableArgs);
            mutableArgs[0] = "mutated";
            Assert.That(envNextEpoch.Args[0], Is.EqualTo("orig"), "ChatEnvelope args must be defensively copied.");
            Assert.That(store.TryIngest(in envNextEpoch, out bool nextChat, out bool nextDanmaku), Is.True);
            Assert.That(nextChat, Is.False);
            Assert.That(nextDanmaku, Is.True);
            Assert.That(danmakuAddedEvents, Is.EqualTo(2));

            // Unread counts: seat 1 Room message incremented Room unread (1); System & self-sent do NOT increment!
            Assert.That(store.GetUnreadCount(ChatChannelKind.Room), Is.EqualTo(1));
            Assert.That(store.GetUnreadCount(ChatChannelKind.All), Is.EqualTo(0));

            ChatEnvelope selfEnv = new ChatEnvelope(2ul, 1u, 0, "Me", ChatChannelKind.Room, ChatMessageKind.FreeText, "mine");
            ChatEnvelope sysEnv = new ChatEnvelope(3ul, 1u, -1, "", ChatChannelKind.System, ChatMessageKind.LocalizedKey, "sys.join");
            ChatEnvelope teamEnv = new ChatEnvelope(4ul, 1u, 2, "P2", ChatChannelKind.Team, ChatMessageKind.FreeText, "go!");
            store.TryIngest(in selfEnv, out _, out _);
            store.TryIngest(in sysEnv, out _, out _);
            store.TryIngest(in teamEnv, out _, out _);

            Assert.That(store.GetUnreadCount(ChatChannelKind.Room), Is.EqualTo(1));
            Assert.That(store.GetUnreadCount(ChatChannelKind.System), Is.EqualTo(0));
            Assert.That(store.GetUnreadCount(ChatChannelKind.Team), Is.EqualTo(1));
            Assert.That(store.GetUnreadCount(ChatChannelKind.Danmaku), Is.EqualTo(1));
            Assert.That(store.TotalUnreadCount, Is.EqualTo(3));

            // Opening panel on Room clears Room unread and suppresses new Room unread while Team still increments!
            store.SetPanelState(isOpen: true, activeChannel: ChatChannelKind.Room);
            Assert.That(store.GetUnreadCount(ChatChannelKind.Room), Is.EqualTo(0));
            Assert.That(store.GetUnreadCount(ChatChannelKind.Team), Is.EqualTo(1));

            ChatEnvelope roomWhileOpen = new ChatEnvelope(5ul, 1u, 1, "P1", ChatChannelKind.Room, ChatMessageKind.FreeText, "hi");
            store.TryIngest(in roomWhileOpen, out _, out _);
            Assert.That(store.GetUnreadCount(ChatChannelKind.Room), Is.EqualTo(0));

            // ClearChannel(Room) rebuilds All without wiping Team, System, or primary Danmaku!
            store.ClearChannel(ChatChannelKind.Room);
            Assert.That(store.GetChannelMessageCount(ChatChannelKind.Room), Is.EqualTo(0));
            Assert.That(store.GetChannelMessageCount(ChatChannelKind.Team), Is.EqualTo(1));
            Assert.That(store.GetChannelMessageCount(ChatChannelKind.System), Is.EqualTo(1));
            IReadOnlyList<ChatEnvelope> rebuiltAll = store.GetChannelMessages(ChatChannelKind.All);
            Assert.That(rebuiltAll.Count, Is.EqualTo(3));
            Assert.That(rebuiltAll[0].MessageId, Is.EqualTo(3ul));
            Assert.That(rebuiltAll[1].MessageId, Is.EqualTo(4ul));
            Assert.That(rebuiltAll[2].StateEpoch, Is.EqualTo(2u));
            Assert.That(rebuiltAll[2].MessageId, Is.EqualTo(1ul));

            // UTF-8 byte cap enforcement (max 40 bytes per channel, even though max count is 10).
            for (ulong id = 10ul; id < 16ul; id++)
            {
                // Each CJK message is "一二三四五" (15 bytes) + "P1" (2 bytes) = 17 bytes -> max 2 fit (34 <= 40).
                ChatEnvelope cjkEnv = new ChatEnvelope(id, 1u, 1, "P1", ChatChannelKind.Room, ChatMessageKind.FreeText, "一二三四五");
                store.TryIngest(in cjkEnv, out _, out _);
                Assert.That(store.GetChannelUtf8Bytes(ChatChannelKind.Room), Is.LessThanOrEqualTo(40));
            }

            Assert.That(store.GetChannelMessageCount(ChatChannelKind.Room), Is.EqualTo(2));

            // Input history stack: dedup consecutive, max 32, Up/Down cursor + down-past-end clears.
            store.RecordSentInput("first");
            store.RecordSentInput("first"); // consecutive duplicate ignored
            store.RecordSentInput("second");
            Assert.That(store.InputHistoryCount, Is.EqualTo(2));
            Assert.That(store.TryNavigateInputHistoryUp(out string h1), Is.True);
            Assert.That(h1, Is.EqualTo("second"));
            Assert.That(store.TryNavigateInputHistoryUp(out string h2), Is.True);
            Assert.That(h2, Is.EqualTo("first"));
            Assert.That(store.TryNavigateInputHistoryDown(out string h3), Is.True);
            Assert.That(h3, Is.EqualTo("second"));
            Assert.That(store.TryNavigateInputHistoryDown(out string h4), Is.True);
            Assert.That(h4, Is.EqualTo(string.Empty));

            for (int i = 0; i < 40; i++)
            {
                store.RecordSentInput("entry_" + i);
            }

            Assert.That(store.InputHistoryCount, Is.EqualTo(32));

            // ClearAll on room leave / account switch wipes everything.
            store.ClearAll();
            Assert.That(store.GetChannelMessageCount(ChatChannelKind.All), Is.EqualTo(0));
            Assert.That(store.GetChannelMessageCount(ChatChannelKind.Room), Is.EqualTo(0));
            Assert.That(store.GetChannelMessageCount(ChatChannelKind.Team), Is.EqualTo(0));
            Assert.That(store.TotalUnreadCount, Is.EqualTo(0));
            Assert.That(store.InputHistoryCount, Is.EqualTo(0));

            // Oversized message rejected by MaxHistoryUtf8BytesPerChannel must NOT bump unread count.
            store.SetPanelState(isOpen: false, activeChannel: ChatChannelKind.Room);
            ChatEnvelope oversized = new ChatEnvelope(99ul, 1u, 1, "P1", ChatChannelKind.Room, ChatMessageKind.FreeText, new string('x', 80));
            Assert.That(store.TryIngest(in oversized, out bool oversChat, out bool oversDanmaku), Is.False);
            Assert.That(oversChat, Is.False);
            Assert.That(oversDanmaku, Is.False);
            Assert.That(store.GetUnreadCount(ChatChannelKind.Room), Is.EqualTo(0));
            Assert.That(store.TotalUnreadCount, Is.EqualTo(0));
        }

        [Test]
        public async Task ChatAuthority_RoomPendingCounterHasNoDoubleDecrementOrCrossSessionBleed()
        {
            TaskCompletionSource<TextModerationResult> tcs0 = new TaskCompletionSource<TextModerationResult>();
            TaskCompletionSource<TextModerationResult> tcs1 = new TaskCompletionSource<TextModerationResult>();
            TaskCompletionSource<TextModerationResult> tcsNewSession0 = new TaskCompletionSource<TextModerationResult>();
            int call = 0;
            FakeModerationFilter filter = new FakeModerationFilter(true, (_, __, ___, ____) =>
            {
                int n = Interlocked.Increment(ref call);
                if (n == 1) return tcs0.Task;
                if (n == 2) return tcs1.Task;
                return tcsNewSession0.Task;
            });

            ChatPolicy policy = new ChatPolicy
            {
                ModerationTimeoutMs = 2000,
                MaxPendingModerationsPerSeat = 2,
                MaxPendingModerationsPerRoom = 2,
                FailClosedOnModerationUnavailable = true,
                RateLimitMaxMessages = 20
            };

            ChatAuthorityService authority = new ChatAuthorityService(policy, moderationFilter: filter);
            authority.BeginSession(TestSession, 1u);
            authority.OnSeatBound(0, 1ul, new UserIdentityKey("steam", new PlatformUserId("u0")), "P0");
            authority.OnSeatBound(1, 2ul, new UserIdentityKey("steam", new PlatformUserId("u1")), "P1");
            authority.OnSeatBound(2, 3ul, new UserIdentityKey("steam", new PlatformUserId("u2")), "P2");

            // Fill room cap (2) with seat 0 and seat 1 in-flight.
            Task<ChatDeliveryPlan> inflight0 = authority.SubmitMessageAsync(0, 1ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "m0"));
            Task<ChatDeliveryPlan> inflight1 = authority.SubmitMessageAsync(1, 2ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "m1"));

            // Revoke seat 0 while its moderation task is STILL running -> real room count is still 2, so seat 2 stays capped!
            authority.OnSeatRevoked(0, 1ul);
            ChatDeliveryPlan whileStillRunning = await authority.SubmitMessageAsync(2, 3ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "m2"));
            Assert.That(whileStillRunning.Status, Is.EqualTo(ChatSendStatus.RejectedModerationPendingCap));

            // Start a brand-new session while old-session tasks (tcs0, tcs1) are still pending.
            authority.BeginSession(new SessionId("sess-chat-02"), 1u);
            authority.OnSeatBound(0, 10ul, new UserIdentityKey("steam", new PlatformUserId("u0")), "P0");
            authority.OnSeatBound(1, 11ul, new UserIdentityKey("steam", new PlatformUserId("u1")), "P1");

            // New session takes 1 in-flight slot (of cap 2).
            Task<ChatDeliveryPlan> newSessTask0 = authority.SubmitMessageAsync(0, 10ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "new0"));

            // Now complete BOTH old-session tasks; their finally blocks MUST NOT decrement the new session's counter!
            tcs0.SetResult(TextModerationResult.Allow("m0"));
            tcs1.SetResult(TextModerationResult.Allow("m1"));
            Assert.That((await inflight0).Status, Is.EqualTo(ChatSendStatus.RejectedStaleOccupancy));
            Assert.That((await inflight1).Status, Is.EqualTo(ChatSendStatus.RejectedStaleOccupancy));

            // Fill 2nd slot in new session, then verify 3rd is still capped (proving no cross-session bleed!).
            Task<ChatDeliveryPlan> newSessTask1 = authority.SubmitMessageAsync(1, 11ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "new1"));
            ChatDeliveryPlan newSessCapped = await authority.SubmitMessageAsync(0, 10ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "new2"));
            Assert.That(newSessCapped.Status, Is.EqualTo(ChatSendStatus.RejectedModerationPendingCap));

            tcsNewSession0.SetResult(TextModerationResult.Allow("ok"));
            Assert.That((await newSessTask0).Status, Is.EqualTo(ChatSendStatus.Delivered));
            Assert.That((await newSessTask1).Status, Is.EqualTo(ChatSendStatus.Delivered));
        }

        [Test]
        public void Sanitizer_BoundsMassiveHostilePayloadWithoutExcessiveWork()
        {
            string huge = new string('A', 200000);
            string sanitized = ChatTextSanitizer.Sanitize(huge, maxGraphemes: 10, maxUtf8Bytes: 20);
            Assert.That(sanitized, Is.EqualTo("AAAAAAAAAA"));
        }

        [Test]
        public async Task ChatAuthority_TargetWhisperSlashCommandRoutesPrivatelyAndRejectsInvalidTargets()
        {
            var registry = new ChatCommandRegistry();
            Assert.That(registry.Register(new ChatCommandDescriptor(
                "w",
                ChatCommandRole.Any,
                ChatCommandExecutionSide.ServerAuthoritative,
                ChatCommandDeliveryScope.TargetWhisper,
                ctx =>
                {
                    if (ctx.Arguments.Count < 2 || !int.TryParse(ctx.Arguments[0], out int seatIdx))
                    {
                        return ChatCommandResult.LocalFeedback(ChatCommandStatus.InvalidArguments, "chat.w.usage");
                    }

                    return new ChatCommandResult(
                        ChatCommandStatus.Executed,
                        ChatCommandDeliveryScope.TargetWhisper,
                        ChatMessageKind.FreeText,
                        ctx.Arguments[1],
                        targetSeatIndex: seatIdx);
                })), Is.True);

            var authority = new ChatAuthorityService(
                new ChatPolicy { RateLimitMaxMessages = 20 },
                commandRegistry: registry);
            authority.BeginSession(TestSession, 1u);
            authority.OnSeatBound(0, 1ul, new UserIdentityKey("steam", new PlatformUserId("u0")), "Host");
            authority.OnSeatBound(1, 2ul, new UserIdentityKey("steam", new PlatformUserId("u1")), "Target");
            authority.OnSeatBound(2, 3ul, new UserIdentityKey("steam", new PlatformUserId("u2")), "Bystander");
            authority.OnSeatBound(3, 4ul, new UserIdentityKey("bot", new PlatformUserId("bot:3")), "Bot3", isBot: true);

            // Invoked from Room channel -> MUST deliver ONLY to [0, 1] on ChatChannelKind.Whisper (never leak to seat 2!).
            ChatDeliveryPlan fromRoom = await authority.SubmitMessageAsync(
                0, 1ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, "/w 1 secret_from_room"));
            Assert.That(fromRoom.Status, Is.EqualTo(ChatSendStatus.CommandExecutedBroadcast));
            Assert.That(fromRoom.HasEnvelope, Is.True);
            Assert.That(fromRoom.Envelope.Channel, Is.EqualTo(ChatChannelKind.Whisper));
            Assert.That(fromRoom.Envelope.TargetSeatIndex, Is.EqualTo(1));
            Assert.That(fromRoom.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 1 }));

            // Invoked from Whisper channel (with another target seat AND with targetSeatIndex=-1) -> still routes strictly to [0, 1].
            ChatDeliveryPlan fromWhisperOther = await authority.SubmitMessageAsync(
                0, 1ul, new ChatSendRequest(ChatChannelKind.Whisper, ChatMessageKind.FreeText, "/w 1 secret_from_whisper", targetSeatIndex: 2));
            Assert.That(fromWhisperOther.Status, Is.EqualTo(ChatSendStatus.CommandExecutedBroadcast));
            Assert.That(fromWhisperOther.Envelope.Channel, Is.EqualTo(ChatChannelKind.Whisper));
            Assert.That(fromWhisperOther.Envelope.TargetSeatIndex, Is.EqualTo(1));
            Assert.That(fromWhisperOther.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 1 }));

            ChatDeliveryPlan fromWhisperNoTabTarget = await authority.SubmitMessageAsync(
                0, 1ul, new ChatSendRequest(ChatChannelKind.Whisper, ChatMessageKind.FreeText, "/w 1 secret_no_tab", targetSeatIndex: -1));
            Assert.That(fromWhisperNoTabTarget.Status, Is.EqualTo(ChatSendStatus.CommandExecutedBroadcast));
            Assert.That(fromWhisperNoTabTarget.Envelope.Channel, Is.EqualTo(ChatChannelKind.Whisper));
            Assert.That(fromWhisperNoTabTarget.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 1 }));

            // Out-of-range, unbound, and bot targets return local CommandRejected feedback without broadcasting!
            foreach (string badCmd in new[] { "/w -1 nope", "/w 99 nope", "/w 4 unbound", "/w 3 bot_target" })
            {
                ChatDeliveryPlan rejected = await authority.SubmitMessageAsync(
                    0, 1ul, new ChatSendRequest(ChatChannelKind.Room, ChatMessageKind.FreeText, badCmd));
                Assert.That(rejected.Status, Is.EqualTo(ChatSendStatus.CommandRejected), badCmd);
                Assert.That(rejected.HasEnvelope, Is.False, badCmd);
                Assert.That(rejected.HasSenderFeedback, Is.True, badCmd);
                Assert.That(rejected.SenderFeedbackEnvelope.ContentOrKey, Is.EqualTo("multiplayer.chat.invalid_whisper_target"), badCmd);
            }
        }

        [Test]
        public async Task ChatAuthority_PlayerLocalizedKeyAndRollHonorBlockedAndCrossPlayWhileAllowingPresetOnlyConsole()
        {
            var privilegePolicy = ConfigurableCommunicationPrivilegePolicy.CreateFailClosed();
            var senderSteam = new UserIdentityKey("steam", new PlatformUserId("sender_steam"));
            var blockedSteam = new UserIdentityKey("steam", new PlatformUserId("blocked_steam"));
            var crossPlayRestrictedPsn = new UserIdentityKey("psn", new PlatformUserId("crossplay_denied_psn"));
            var consolePresetOnly = new UserIdentityKey("psn", new PlatformUserId("console_preset_only"));

            privilegePolicy.SetFreeTextPrivilege(senderSteam, true);
            privilegePolicy.SetFreeTextPrivilege(blockedSteam, true);
            privilegePolicy.SetBlocked(blockedSteam, senderSteam, true);
            privilegePolicy.SetFreeTextPrivilege(crossPlayRestrictedPsn, true);
            privilegePolicy.SetCrossPlayCommunicationRestricted(crossPlayRestrictedPsn, true);
            privilegePolicy.SetFreeTextPrivilege(consolePresetOnly, false);

            var chatPolicy = new ChatPolicy
            {
                AllowClientLocalizedKeys = true,
                RateLimitMaxMessages = 20
            };

            var authority = new ChatAuthorityService(
                chatPolicy,
                privilegePolicy: privilegePolicy,
                commandRegistry: new ChatCommandRegistry(rngInclusive: (min, _) => min));
            authority.BeginSession(TestSession, 1u);
            authority.OnSeatBound(0, 1ul, senderSteam, "Sender");
            authority.OnSeatBound(1, 2ul, blockedSteam, "BlockedUser");
            authority.OnSeatBound(2, 3ul, crossPlayRestrictedPsn, "CrossPlayDenied");
            authority.OnSeatBound(3, 4ul, consolePresetOnly, "ConsolePresetOnly");

            // /roll with MirrorToDanmaku: sender (0) and unblocked PresetOnly console (3) receive;
            // blocked recipient (1) and cross-play-restricted recipient (2) MUST NOT receive!
            ChatDeliveryPlan rollPlan = await authority.SubmitMessageAsync(
                0, 1ul,
                new ChatSendRequest(
                    ChatChannelKind.Room,
                    ChatMessageKind.FreeText,
                    "/roll 1d20",
                    deliveryFlags: ChatDeliveryFlags.MirrorToDanmaku,
                    clientRequestId: 1u));
            Assert.That(rollPlan.Status, Is.EqualTo(ChatSendStatus.CommandExecutedBroadcast));
            Assert.That(rollPlan.HasEnvelope, Is.True);
            Assert.That(rollPlan.Envelope.MessageKind, Is.EqualTo(ChatMessageKind.LocalizedKey));
            Assert.That(rollPlan.Envelope.ShouldMirrorToDanmaku, Is.True);
            Assert.That(rollPlan.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 3 }));
            Assert.That(rollPlan.DroppedRecipientCount, Is.EqualTo(2));

            // Client-sent LocalizedKey also honors IsBlocked & IsCrossPlayDenied while allowing PresetOnly console.
            ChatDeliveryPlan locPlan = await authority.SubmitMessageAsync(
                0, 1ul,
                new ChatSendRequest(
                    ChatChannelKind.Room,
                    ChatMessageKind.LocalizedKey,
                    "game.callout.ready",
                    deliveryFlags: ChatDeliveryFlags.MirrorToDanmaku));
            Assert.That(locPlan.Status, Is.EqualTo(ChatSendStatus.Delivered));
            Assert.That(locPlan.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 3 }));
            Assert.That(locPlan.DroppedRecipientCount, Is.EqualTo(2));

            // Server-originated system message / system danmaku remains unaffected and delivers to ALL seats.
            ChatDeliveryPlan sysPlan = authority.CreateSystemDanmaku("game.system.phase_start");
            Assert.That(sysPlan.Status, Is.EqualTo(ChatSendStatus.Delivered));
            Assert.That(sysPlan.Envelope.IsSystemOriginated, Is.True);
            Assert.That(sysPlan.RecipientSeatIndices, Is.EquivalentTo(new[] { 0, 1, 2, 3 }));
        }
    }
}
