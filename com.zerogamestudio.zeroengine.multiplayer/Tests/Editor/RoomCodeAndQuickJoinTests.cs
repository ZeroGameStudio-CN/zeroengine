using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Protocol;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class RoomCodeAndQuickJoinTests
    {
        [Test]
        public void RoomCodeUtility_GeneratesValidUnambiguousCodesForLengths6To8()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => RoomCodeUtility.Generate(5));
            Assert.Throws<ArgumentOutOfRangeException>(() => RoomCodeUtility.Generate(9));

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int len = RoomCodeUtility.MinimumLength; len <= RoomCodeUtility.MaximumLength; len++)
            {
                for (int i = 0; i < 64; i++)
                {
                    string code = RoomCodeUtility.Generate(len);
                    Assert.That(code.Length, Is.EqualTo(len));
                    Assert.That(RoomCodeUtility.IsValid(code), Is.True);
                    Assert.That(code.IndexOf('0'), Is.LessThan(0));
                    Assert.That(code.IndexOf('O'), Is.LessThan(0));
                    Assert.That(code.IndexOf('1'), Is.LessThan(0));
                    Assert.That(code.IndexOf('I'), Is.LessThan(0));
                    seen.Add(code);
                }
            }

            Assert.That(seen.Count, Is.GreaterThan(180));
        }

        [Test]
        public void RoomCodeUtility_TryNormalize_IsAsciiInvariantAndTurkishLocaleSafe()
        {
            CultureInfo previous = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("tr-TR");

                Assert.That(RoomCodeUtility.TryNormalize("  ab3-k9m \r\n", out string norm6), Is.True);
                Assert.That(norm6, Is.EqualTo("AB3K9M"));
                Assert.That(RoomCodeUtility.FormatForDisplay("ab3k9m"), Is.EqualTo("AB3-K9M"));

                Assert.That(RoomCodeUtility.TryNormalize("ab34_k9mz", out string norm8), Is.True);
                Assert.That(norm8, Is.EqualTo("AB34K9MZ"));
                Assert.That(RoomCodeUtility.FormatForDisplay(norm8), Is.EqualTo("AB34-K9MZ"));

                // Excluded ambiguous characters & Turkish dotted/dotless I & non-ASCII rejected.
                Assert.That(RoomCodeUtility.TryNormalize("AB0K9M", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize("ABOK9M", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize("AB1K9M", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize("ABIK9M", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize("ABiK9M", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize("AB\u0130K9M", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize("AB\u0131K9M", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize("AB3K9", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize("AB3K9MNPQ", out _), Is.False);
                Assert.That(RoomCodeUtility.TryNormalize(null, out _), Is.False);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previous;
            }
        }

        [Test]
        public void QuickJoinRoomSelector_RanksKnownRttThenOpenSlotsThenRoomIdAndUnknownLast()
        {
            PlatformUser host = TestData.Host;
            var rooms = new[]
            {
                new RoomListing(new RoomId("room-unknown"), host, 1, 8, false, "AAAAAA", RoomLatencyEstimate.Unknown(new RoomId("room-unknown"))),
                new RoomListing(new RoomId("room-full"), host, 4, 4, false, "BBBBBB", MakeLatency("room-full", 10)),
                new RoomListing(new RoomId("room-locked"), host, 1, 4, true, "CCCCCC", MakeLatency("room-locked", 12)),
                new RoomListing(new RoomId("room-b"), host, 2, 4, false, "DDDDDD", MakeLatency("room-b", 40)),
                new RoomListing(new RoomId("room-a"), host, 2, 4, false, "EEEEEE", MakeLatency("room-a", 40)),
                new RoomListing(new RoomId("room-wide"), host, 1, 4, false, "FFFFFF", MakeLatency("room-wide", 40)),
                new RoomListing(new RoomId("room-fast"), host, 3, 4, false, "GGGGGG", MakeLatency("room-fast", 25))
            };

            IReadOnlyList<RoomListing> sorted = QuickJoinRoomSelector.SortCandidates(rooms);
            Assert.That(sorted.Count, Is.EqualTo(5));
            Assert.That(sorted[0].RoomId.Value, Is.EqualTo("room-fast"));    // 25ms
            Assert.That(sorted[1].RoomId.Value, Is.EqualTo("room-wide"));    // 40ms, 3 open slots
            Assert.That(sorted[2].RoomId.Value, Is.EqualTo("room-a"));       // 40ms, 2 open slots, ordinal 'a' < 'b'
            Assert.That(sorted[3].RoomId.Value, Is.EqualTo("room-b"));       // 40ms, 2 open slots
            Assert.That(sorted[4].RoomId.Value, Is.EqualTo("room-unknown")); // Unknown always last

            RoomListing? bestLocked = QuickJoinRoomSelector.SelectBest(
                rooms,
                new QuickJoinSelectionOptions(allowLockedRooms: true, minimumOpenSlots: 1, maxAcceptableRttMs: 30));
            Assert.That(bestLocked.HasValue, Is.True);
            Assert.That(bestLocked.Value.RoomId.Value, Is.EqualTo("room-locked"));
        }

        [Test]
        public void DirectoryQueryGenerationGate_DropsStaleGenerations()
        {
            var gate = new DirectoryQueryGenerationGate();
            int g1 = gate.BeginQuery();
            Assert.That(gate.IsCurrent(g1), Is.True);
            int g2 = gate.BeginQuery();
            Assert.That(gate.IsCurrent(g1), Is.False);
            Assert.That(gate.IsCurrent(g2), Is.True);
            gate.Invalidate();
            Assert.That(gate.IsCurrent(g2), Is.False);
        }

        [Test]
        public void AvatarImageData_ValidatesOverflowBoundsDefensiveCopyAndTopDownFlip()
        {
            // Overflow check (65536 * 16384 * 4 overflows int32).
            Assert.That(AvatarImageData.TryComputeRgbaByteCount(65536, 16384, out _), Is.False);
            Assert.That(AvatarImageData.TryComputeRgbaByteCount(0, 64, out _), Is.False);
            Assert.That(AvatarImageData.TryComputeRgbaByteCount(64, -1, out _), Is.False);

            // Max 512x512 enforced.
            Assert.That(AvatarImageData.TryCreate(513, 1, new byte[513 * 4], true, out _, out _), Is.False);
            Assert.That(AvatarImageData.TryCreate(2, 2, new byte[12], true, out _, out _), Is.False);

            // 2x2 image: top row = red (255,0,0,255), bottom row = blue (0,0,255,255).
            byte[] src =
            {
                255, 0, 0, 255,   255, 0, 0, 255,
                0, 0, 255, 255,   0, 0, 255, 255
            };
            Assert.That(AvatarImageData.TryCreate(2, 2, src, topDownRowOrder: true, out AvatarImageData avatar, out _, "v1"), Is.True);

            // Mutating source buffer must not mutate AvatarImageData.
            src[0] = 42;
            Assert.That(avatar.AsRgbaSpan()[0], Is.EqualTo(255));
            Assert.That(avatar.Version, Is.EqualTo("v1"));

            // Bottom-up normalization flips top and bottom rows cleanly in one pass.
            byte[] flipped = avatar.CopyRgbaBytes(normalizeBottomUp: true);
            Assert.That(flipped[0], Is.EqualTo(0));
            Assert.That(flipped[2], Is.EqualTo(255)); // row 0 is now blue
            Assert.That(flipped[8], Is.EqualTo(255));
            Assert.That(flipped[10], Is.EqualTo(0));  // row 1 is now red

            byte[] raw = avatar.CopyRgbaBytes(normalizeBottomUp: false);
            Assert.That(raw[0], Is.EqualTo(255));
        }

        [Test]
        public void PresenceCapabilityNegotiation_PreservesMutuallyRequiredBitsAndDegradesForLegacyPeer()
        {
            ulong required = (ulong)(PresenceCapabilities.V1 | PresenceCapabilities.Moderation);
            ulong optional = (ulong)(PresenceCapabilities.Pointer | PresenceCapabilities.Chat);

            var server = new StructuredHandshakeDescriptor(1, 0, "1.0", "coop", 1, required, optional);
            var client = new StructuredHandshakeDescriptor(1, 0, "1.0", "coop", 1, required, (ulong)PresenceCapabilities.Pointer);

            HandshakeEvaluationResult eval = StructuredHandshakeEvaluator.Evaluate(client, server, HandshakePolicy.Default);
            Assert.That(eval.Accepted, Is.True);
            // Mutually required bits are NOT in NegotiatedOptionalCapabilities, so ResolveEffective unions localRequired!
            PresenceCapabilities effective = PresenceCapabilityNegotiator.ResolveEffective(
                (PresenceCapabilities)required,
                eval.NegotiatedOptionalCapabilities);
            Assert.That(PresenceCapabilityNegotiator.HasPresenceV1(effective), Is.True);
            Assert.That(PresenceCapabilityNegotiator.Supports(effective, PresenceCapabilities.Moderation), Is.True);
            Assert.That(PresenceCapabilityNegotiator.Supports(effective, PresenceCapabilities.Pointer), Is.True);
            Assert.That(PresenceCapabilityNegotiator.Supports(effective, PresenceCapabilities.Chat), Is.False);

            // Legacy 0.17 client with 0 capabilities paired with server offering optional presence degrades to None.
            var optServer = new StructuredHandshakeDescriptor(1, 0, "1.0", "coop", 1, 0ul, (ulong)PresenceCapabilities.AllV1);
            var legacyClient = new StructuredHandshakeDescriptor(1, 0, "1.0", "coop", 1, 0ul, 0ul);
            HandshakeEvaluationResult legacyEval = StructuredHandshakeEvaluator.Evaluate(legacyClient, optServer, HandshakePolicy.Default);
            Assert.That(legacyEval.Accepted, Is.True);
            Assert.That(
                PresenceCapabilityNegotiator.ResolveEffective(PresenceCapabilities.None, legacyEval.NegotiatedOptionalCapabilities),
                Is.EqualTo(PresenceCapabilities.None));

            // Required presence missing on legacy client fails before join.
            HandshakeEvaluationResult rejectEval = StructuredHandshakeEvaluator.Evaluate(legacyClient, server, HandshakePolicy.Default);
            Assert.That(rejectEval.Accepted, Is.False);
            Assert.That(rejectEval.RejectionCode, Is.EqualTo(HandshakeRejectionCode.MissingRequiredCapability));
        }

        [Test]
        public void CommunicationPrivilegePolicy_EnforcesFailClosedPerRecipientAndCrossProviderIsolation()
        {
            var steamSender = new UserIdentityKey("Steam", new PlatformUserId("1001"));
            var eosSameRawId = new UserIdentityKey("eos", new PlatformUserId("1001"));
            Assert.That(steamSender, Is.Not.EqualTo(eosSameRawId));
            Assert.That(steamSender.ToCanonicalString(), Is.EqualTo("steam:1001"));

            var consoleRecipient = new UserIdentityKey("switch", new PlatformUserId("2002"));
            var pcRecipient = new UserIdentityKey("steam", new PlatformUserId("2003"));

            var policy = ConfigurableCommunicationPrivilegePolicy.CreateFailClosed();
            policy.SetFreeTextPrivilege(steamSender, true);
            policy.SetFreeTextPrivilege(pcRecipient, true);

            // PC sender can send free text, console recipient (default fail-closed) cannot receive free text.
            Assert.That(policy.CanSendFreeText(steamSender, CommunicationChannelKind.Room), Is.True);
            Assert.That(policy.CanSendFreeText(consoleRecipient, CommunicationChannelKind.Room), Is.False);
            Assert.That(
                policy.EvaluateSend(consoleRecipient, CommunicationChannelKind.Room, CommunicationMessageKind.FreeText).Decision,
                Is.EqualTo(CommunicationDecision.DowngradeToPresetOnly));
            Assert.That(
                policy.EvaluateDelivery(steamSender, consoleRecipient, CommunicationChannelKind.Room, CommunicationMessageKind.FreeText).IsAllowed,
                Is.False);
            Assert.That(
                policy.EvaluateDelivery(steamSender, consoleRecipient, CommunicationChannelKind.Room, CommunicationMessageKind.PresetPhrase).IsAllowed,
                Is.True);
            Assert.That(
                policy.EvaluateDelivery(steamSender, pcRecipient, CommunicationChannelKind.Room, CommunicationMessageKind.FreeText).IsAllowed,
                Is.True);

            // Blocking sender suppresses even presets for that recipient only.
            policy.SetBlocked(pcRecipient, steamSender, true);
            Assert.That(
                policy.EvaluateDelivery(steamSender, pcRecipient, CommunicationChannelKind.Room, CommunicationMessageKind.PresetPhrase).IsAllowed,
                Is.False);

            // Cross-play restriction denies cross-provider delivery.
            policy.SetCrossPlayCommunicationRestricted(consoleRecipient, true);
            Assert.That(
                policy.EvaluateDelivery(steamSender, consoleRecipient, CommunicationChannelKind.Room, CommunicationMessageKind.PresetPhrase).IsAllowed,
                Is.False);
        }

        private static RoomLatencyEstimate MakeLatency(string roomId, int rttMs)
        {
            return RoomLatencyEstimate.Create(
                new RoomId(roomId),
                new UserIdentityKey("local", new PlatformUserId("obs")),
                new UserIdentityKey("local", new PlatformUserId("host")),
                LatencyRouteKind.Direct,
                rttMs,
                1000L,
                LatencyConfidence.Measured);
        }
    }
}
