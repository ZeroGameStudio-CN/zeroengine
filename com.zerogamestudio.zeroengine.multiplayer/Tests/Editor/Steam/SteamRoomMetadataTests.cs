#if UNITY_INCLUDE_TESTS && UNITY_STANDALONE && (ZEROENGINE_MULTIPLAYER_STEAMWORKS || (STEAMWORKS_NET && !ZEROENGINE_MULTIPLAYER_STEAMWORKS_UPM_PRESENT))
using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Steam;

namespace ZeroEngine.Multiplayer.Tests.Steam
{
    public sealed class SteamRoomMetadataTests
    {
        [Test]
        public void RoomService_WhenSteamIsOffline_ConstructsWithoutInitializing()
        {
            FakeSteamRuntime runtime = new FakeSteamRuntime();
            SteamRoomService service = null;

            Assert.DoesNotThrow(() => service = new SteamRoomService(runtime, "ze_"));
            Assert.That(runtime.EnsureInitializedCalls, Is.EqualTo(0));
            Assert.That(service.IsAvailable, Is.False);
            Assert.That(service.UnavailableReasonKey, Is.EqualTo("multiplayer.steam.offline"));

            service.DisposeAsync().GetAwaiter().GetResult();
        }

        [Test]
        public void CreateAndRead_RoundTripsCompatibilityAndAuthority()
        {
            CompatibilityDescriptor compatibility = new CompatibilityDescriptor(
                "test-product",
                "game-1",
                "content-1",
                "build-1",
                "room-config");
            RoomCreateOptions options = new RoomCreateOptions(
                RoomVisibility.FriendsOnly,
                2,
                false,
                "1",
                compatibility);
            IReadOnlyDictionary<string, string> values = SteamRoomMetadata.Create(
                "ze_",
                options,
                new SessionId("session-1"),
                3,
                new PlatformUserId("76561198000000000"));

            OperationResult<SteamRoomDescriptor> result = SteamRoomMetadata.Read(
                "ze_",
                key => values.ContainsKey(key) ? values[key] : string.Empty);

            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Value.ProductId, Is.EqualTo("test-product"));
            Assert.That(result.Value.SessionGeneration, Is.EqualTo(3));
            Assert.That(result.Value.HostId.Value, Is.EqualTo("76561198000000000"));
            Assert.That(result.Value.Visibility, Is.EqualTo(RoomVisibility.FriendsOnly));
            Assert.That(result.Value.IsJoinable, Is.True);
        }

        [Test]
        public void Read_UnknownStateFailsStably()
        {
            Dictionary<string, string> values = new Dictionary<string, string>
            {
                ["ze_product"] = "product",
                ["ze_protocol"] = "1",
                ["ze_game_protocol"] = "1",
                ["ze_content"] = "content",
                ["ze_build"] = "build",
                ["ze_room"] = "room",
                ["ze_session"] = "session",
                ["ze_generation"] = "1",
                ["ze_state"] = "future-state",
                ["ze_host"] = "76561198000000000",
                ["ze_visibility"] = "friends",
                ["ze_joinable"] = "1"
            };

            OperationResult<SteamRoomDescriptor> result = SteamRoomMetadata.Read(
                "ze_",
                key => values.ContainsKey(key) ? values[key] : string.Empty);

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.MessageKey, Is.EqualTo("multiplayer.steam.metadata_state_invalid"));
        }

        [Test]
        public void Read_InGameJoinabilityUsesExplicitMetadata()
        {
            RoomCreateOptions options = new RoomCreateOptions(
                RoomVisibility.FriendsOnly,
                2,
                true,
                "1",
                new CompatibilityDescriptor("product", "game", "content", "build", "room"));
            IReadOnlyDictionary<string, string> created = SteamRoomMetadata.Create(
                "ze_",
                options,
                new SessionId("session"),
                2,
                new PlatformUserId("76561198000000000"));
            Dictionary<string, string> values = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> pair in created)
            {
                values.Add(pair.Key, pair.Value);
            }
            values["ze_state"] = "ingame";
            values["ze_joinable"] = "1";

            OperationResult<SteamRoomDescriptor> result = SteamRoomMetadata.Read(
                "ze_",
                key => values.ContainsKey(key) ? values[key] : string.Empty);

            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Value.HasStarted, Is.True);
            Assert.That(result.Value.IsJoinable, Is.True);
        }

        [Test]
        public void CreateAndRead_PublishesModeAndTheExistingPasswordMetadataFormat()
        {
            const string password = "room-pass";
            Assert.That(RoomPasswordAccess.TryCreate(password, out RoomPasswordAccess access, out _), Is.True);
            var additions = new Dictionary<string, string> { ["pob_mode"] = "coop" };
            IReadOnlyDictionary<string, string> values = MakeMetadata(new RoomCreatePolicy(additions, access), "pob");
            Assert.That(values["pob_mode"], Is.EqualTo("coop"));
            Assert.That(values["pob_locked"], Is.EqualTo("1"));
            Assert.That(values["pob_access_kdf_iterations"], Is.EqualTo("100000"));
            Assert.That(Convert.FromBase64String(values["pob_access_salt"]), Has.Length.EqualTo(16));
            Assert.That(Convert.FromBase64String(values["pob_access_verifier"]), Has.Length.EqualTo(32));
            Assert.That(values.Values, Does.Not.Contain(password));

            OperationResult<SteamRoomDescriptor> parsed = SteamRoomMetadata.Read(
                "pob", key => values.TryGetValue(key, out string value) ? value : "");
            Assert.That(parsed.Succeeded, Is.True);
            Assert.That(parsed.Value.PasswordAccess.Matches(password), Is.True);
            Assert.That(parsed.Value.PasswordAccess.Matches("wrong"), Is.False);
        }

        [TestCase("pob_state")]
        [TestCase("POB_SESSION")]
        [TestCase("pob_joinable")]
        [TestCase("pob_locked")]
        [TestCase("pob_access_verifier")]
        public void Create_RejectsOverridesOfReservedKeysEvenWhenTheRoomIsOpen(string key)
        {
            var policy = new RoomCreatePolicy(new Dictionary<string, string> { [key] = "override" });

            var failure = Assert.Throws<ArgumentException>(() => MakeMetadata(policy, "pob"));
            Assert.That(failure.Message, Does.Contain("multiplayer.steam.metadata_key_conflict"));
        }

        [TestCase(255, true)]
        [TestCase(256, false)]
        public void Create_EnforcesTheCustomValueLimit(int count, bool valid)
        {
            var policy = new RoomCreatePolicy(new Dictionary<string, string> { ["pob_mode"] = new string('m', count) });
            if (valid)
            {
                Assert.That(MakeMetadata(policy, "pob")["pob_mode"], Has.Length.EqualTo(count));
            }
            else
            {
                var failure = Assert.Throws<ArgumentException>(() => MakeMetadata(policy, "pob"));
                Assert.That(failure.Message, Does.Contain("multiplayer.steam.metadata_value_invalid"));
            }
        }

        [Test]
        public void Read_LockedRoomWithIncompleteAccessMetadataFailsClosed()
        {
            IReadOnlyDictionary<string, string> values = MakeMetadata(default, "pob");
            Assert.That(values.ContainsKey("pob_locked"), Is.False);

            OperationResult<SteamRoomDescriptor> parsed = SteamRoomMetadata.Read(
                "pob", key => key == "pob_locked" ? "1" : values.TryGetValue(key, out string value) ? value : "");
            Assert.That(parsed.Succeeded, Is.False);
            Assert.That(parsed.MessageKey, Is.EqualTo("multiplayer.steam.metadata_access_invalid"));
        }

        [Test]
        public void VersionedPresenceKeys_AreOptInAndNeverCollideWithLegacyCustomKeys()
        {
            var policy = new RoomCreatePolicy(new Dictionary<string, string> { ["pob_mode"] = "coop" });
            IReadOnlyDictionary<string, string> legacyDefault = MakeMetadata(policy, "pob");
            Assert.That(legacyDefault["pob_mode"], Is.EqualTo("coop"));
            Assert.That(legacyDefault.ContainsKey("pob_code_v1"), Is.False);
            Assert.That(legacyDefault.ContainsKey("pob_ploc_v1"), Is.False);
            Assert.That(legacyDefault.ContainsKey("pob_close_reason_v1"), Is.False);

            var options = new RoomCreateOptions(
                RoomVisibility.Private, 4, false, "1",
                new CompatibilityDescriptor("product", "game", "content", "build", "room"),
                policy);
            IReadOnlyDictionary<string, string> optIn = SteamRoomMetadata.Create(
                "pob", options, new SessionId("session"), 1, new PlatformUserId("76561198000000000"),
                "abc-234", "pop=sjc:12");
            Assert.That(optIn["pob_mode"], Is.EqualTo("coop"));
            Assert.That(optIn["pob_code_v1"], Is.EqualTo("ABC234"));
            Assert.That(optIn["pob_ploc_v1"], Is.EqualTo("pop=sjc:12"));

            OperationResult<SteamRoomDescriptor> read = SteamRoomMetadata.Read(
                "pob", key => optIn.TryGetValue(key, out string v) ? v : string.Empty);
            Assert.That(read.Succeeded, Is.True);
            Assert.That(read.Value.RoomCode, Is.EqualTo("ABC234"));
            Assert.That(read.Value.PingLocation, Is.EqualTo("pop=sjc:12"));
            Assert.That(read.Value.ClosedReason, Is.EqualTo(RoomClosedReason.None));
        }

        [TestCase("pob_code_v1")]
        [TestCase("pob_ploc_v1")]
        [TestCase("pob_close_reason_v1")]
        public void Create_RejectsCustomMetadataCollisionWithVersionedPresenceKeys(string reservedKey)
        {
            var policy = new RoomCreatePolicy(new Dictionary<string, string> { [reservedKey] = "spoof" });
            var failure = Assert.Throws<ArgumentException>(() => MakeMetadata(policy, "pob"));
            Assert.That(failure.Message, Does.Contain("multiplayer.steam.metadata_key_conflict"));
        }

        [TestCase(255, true)]
        [TestCase(256, false)]
        public void PingLocation_Enforces255CharLimitAndDegradesOversizedGracefullyToUnknown(int length, bool expectPublished)
        {
            string ploc = new string('p', length);
            var options = new RoomCreateOptions(
                RoomVisibility.Public, 2, false, "1",
                new CompatibilityDescriptor("product", "game", "content", "build", "room"));

            // Oversized 256-char ping location must NOT fail Create.
            IReadOnlyDictionary<string, string> created = SteamRoomMetadata.Create(
                "ze_", options, new SessionId("session"), 1, new PlatformUserId("76561198000000000"),
                string.Empty, ploc);
            Assert.That(created.ContainsKey("ze_ploc_v1"), Is.EqualTo(expectPublished));

            // Read also degrades oversized ploc_v1 gracefully to empty string (Unknown).
            var rawValues = new Dictionary<string, string>(created) { ["ze_ploc_v1"] = ploc };
            OperationResult<SteamRoomDescriptor> read = SteamRoomMetadata.Read(
                "ze_", key => rawValues.TryGetValue(key, out string v) ? v : string.Empty);
            Assert.That(read.Succeeded, Is.True);
            Assert.That(read.Value.PingLocation, Is.EqualTo(expectPublished ? ploc : string.Empty));
        }

        [Test]
        public void FormatSeats_PreCheckEnforces255CharCapacityFor13PlusGuestsAndExcludesBots()
        {
            var members = new List<RoomMember>
            {
                new RoomMember(new PlatformUser(new PlatformUserId("76561198000000000"), "Host"), MemberConnectionPhase.Ready, true, 0),
                new RoomMember(new PlatformUser(new PlatformUserId("bot:1:ai:1"), "Bot"), MemberConnectionPhase.Ready, false, 1, RoomSeatKind.Bot, "ai")
            };
            for (int i = 0; i < 12; i++)
            {
                members.Add(new RoomMember(
                    new PlatformUser(new PlatformUserId((76561198000000001UL + (ulong)i).ToString(System.Globalization.CultureInfo.InvariantCulture)), "G" + i),
                    MemberConnectionPhase.Ready,
                    false,
                    i + 2));
            }

            Assert.That(SteamRoomMetadata.CanFormatSeatsWithinLimit(members, out int len12, out int omitted12), Is.True);
            Assert.That(len12, Is.LessThanOrEqualTo(255));
            Assert.That(omitted12, Is.Zero);
            Assert.That(SteamRoomMetadata.TryFormatSeats(members, out string encoded12, out int fmtOmitted12), Is.True);
            Assert.That(fmtOmitted12, Is.Zero);
            Assert.That(encoded12.Length, Is.LessThanOrEqualTo(255));
            Assert.That(encoded12, Does.Not.Contain("bot:"));

            // Adding 13th and 14th guest exceeds 255 chars -> pre-check detects overflow before truncation.
            members.Add(new RoomMember(new PlatformUser(new PlatformUserId("76561198000000050"), "G13"), MemberConnectionPhase.Ready, false, 14));
            members.Add(new RoomMember(new PlatformUser(new PlatformUserId("76561198000000051"), "G14"), MemberConnectionPhase.Ready, false, 15));

            Assert.That(SteamRoomMetadata.CanFormatSeatsWithinLimit(members, out int len14, out int omitted14), Is.False);
            Assert.That(len14, Is.GreaterThan(255));
            Assert.That(omitted14, Is.GreaterThanOrEqualTo(2));
            Assert.That(SteamRoomMetadata.TryFormatSeats(members, out string encoded14, out int fmtOmitted14), Is.False);
            Assert.That(encoded14.Length, Is.LessThanOrEqualTo(255));
            Assert.That(fmtOmitted14, Is.EqualTo(omitted14));
        }

        [Test]
        public void Read_CloseReasonDisbandedMarksDescriptorClosedAndNotJoinable()
        {
            IReadOnlyDictionary<string, string> baseValues = MakeMetadata(default, "ze");
            var values = new Dictionary<string, string>(baseValues)
            {
                ["ze_state"] = "closed",
                ["ze_joinable"] = "0",
                ["ze_generation"] = "2",
                ["ze_close_reason_v1"] = SteamRoomMetadata.CloseReasonDisbandedValue,
                ["ze_code_v1"] = string.Empty
            };

            OperationResult<SteamRoomDescriptor> read = SteamRoomMetadata.Read(
                "ze", key => values.TryGetValue(key, out string v) ? v : string.Empty);
            Assert.That(read.Succeeded, Is.True);
            Assert.That(read.Value.IsClosed, Is.True);
            Assert.That(read.Value.ClosedReason, Is.EqualTo(RoomClosedReason.HostDisbanded));
            Assert.That(read.Value.IsJoinable, Is.False);
            Assert.That(read.Value.RoomCode, Is.Empty);
            Assert.That(read.Value.SessionGeneration, Is.EqualTo(2));
        }

        private static IReadOnlyDictionary<string, string> MakeMetadata(RoomCreatePolicy policy, string prefix)
        {
            var options = new RoomCreateOptions(
                RoomVisibility.Public, 2, false, "1",
                new CompatibilityDescriptor("product", "game", "content", "build", "room"),
                policy);
            return SteamRoomMetadata.Create(
                prefix, options, new SessionId("session"), 1, new PlatformUserId("76561198000000000"));
        }

        private sealed class FakeSteamRuntime : ISteamRuntime
        {
            public bool IsAvailable => false;
            public string UnavailableReasonKey => "multiplayer.steam.offline";
            public PlatformUser LocalUser => default(PlatformUser);
            public int EnsureInitializedCalls { get; private set; }

            public OperationResult EnsureInitialized()
            {
                EnsureInitializedCalls++;
                return OperationResult.Failure(
                    MultiplayerErrorCode.PlatformUnavailable,
                    UnavailableReasonKey);
            }
        }
    }
}
#endif
