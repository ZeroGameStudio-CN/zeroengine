using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Presentation;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class MultiplayerPresentationViewModelTests
    {
        private FakeSessionSettings _config;

        [SetUp]
        public void SetUp() => _config = new FakeSessionSettings();

        [Test]
        public void LobbyViewModel_HostLeaveRequiresTwoStepConfirmationWhenPeersPresent()
        {
            var vm = new MultiplayerLobbyViewModel(_config);
            var notifications = new List<MultiplayerUiNotification>();
            vm.NotificationRaised += notifications.Add;

            RoomSnapshot room = TestData.CreateRoom(TestData.Host, includeGuest: true);
            vm.ApplySnapshot(new MultiplayerSessionSnapshot(
                SessionPhase.Ready,
                room,
                TestData.Host,
                true,
                false,
                RetryOperationKind.None,
                OperationResult.Success(),
                TimeSpan.Zero));

            Assert.That(vm.IsInRoom, Is.True);
            Assert.That(vm.IsHost, Is.True);
            Assert.That(vm.MemberCount, Is.EqualTo(2));
            Assert.That(vm.NeedsHostLeaveConfirmation, Is.False);
            Assert.That(vm.LeaveActionKey, Is.EqualTo(MultiplayerLocalizationKeys.LobbyActionLeave));

            Assert.That(vm.RequestLeaveOrBack(), Is.EqualTo(LobbyLeaveDecision.RequireHostConfirmation));
            Assert.That(vm.NeedsHostLeaveConfirmation, Is.True);
            Assert.That(vm.LeaveActionKey, Is.EqualTo(MultiplayerLocalizationKeys.LobbyActionLeaveConfirm));
            Assert.That(notifications.Count, Is.EqualTo(1));
            Assert.That(notifications[0].Severity, Is.EqualTo(MultiplayerNotificationSeverity.Warning));

            Assert.That(vm.RequestLeaveOrBack(), Is.EqualTo(LobbyLeaveDecision.LeaveRoom));
            Assert.That(vm.NeedsHostLeaveConfirmation, Is.False);
        }

        [Test]
        public void LobbyViewModel_TracksRoomsModesPasswordsAndErrorNotificationsWithoutDuplicates()
        {
            var vm = new MultiplayerLobbyViewModel(_config);
            var notifications = new List<MultiplayerUiNotification>();
            vm.NotificationRaised += notifications.Add;

            vm.SetModes(new[]
            {
                new MultiplayerModeOption("coop", "mode.coop"),
                new MultiplayerModeOption("pvp", "mode.pvp")
            });
            Assert.That(vm.SelectedModeId, Is.EqualTo("coop"));
            Assert.That(vm.SelectMode("pvp"), Is.True);
            Assert.That(vm.SelectMode("missing"), Is.False);

            vm.ApplyRoomListings(new[]
            {
                new RoomListing(new RoomId("r-1"), TestData.Host, 1, 2, false),
                new RoomListing(new RoomId("r-2"), TestData.Guest, 1, 2, true)
            });
            Assert.That(vm.SelectedRoomId, Is.EqualTo(new RoomId("r-1")));
            Assert.That(vm.SelectRoom(new RoomId("r-2")), Is.True);

            OperationResult failure = OperationResult.Failure(MultiplayerErrorCode.JoinFailed, "multiplayer.error.join", "r-2");
            var failedSnapshot = new MultiplayerSessionSnapshot(
                SessionPhase.Failed,
                null,
                TestData.Host,
                false,
                false,
                RetryOperationKind.JoinRoom,
                failure,
                TimeSpan.Zero);

            vm.ApplySnapshot(failedSnapshot);
            vm.ApplySnapshot(failedSnapshot);
            Assert.That(notifications.Count, Is.EqualTo(1));
            Assert.That(notifications[0].Severity, Is.EqualTo(MultiplayerNotificationSeverity.Error));
            Assert.That(vm.PrimaryStatusKey, Is.EqualTo("multiplayer.error.join"));
        }

        [Test]
        public void RunHudViewModel_SeparatesRunStateAndRescueUpdates()
        {
            var vm = new MultiplayerRunHudViewModel();
            int runEvents = 0;
            int rescueEvents = 0;
            vm.Changed += () => runEvents++;
            vm.RescueChanged += () => rescueEvents++;

            vm.ApplyRunSnapshot(new MultiplayerRunHudSnapshot(
                true,
                "run.phase.combat",
                1,
                4,
                7u,
                "run.status.active",
                true,
                false,
                new[] { new MultiplayerChoiceOption(0, "choice.a") }));

            Assert.That(runEvents, Is.EqualTo(1));
            Assert.That(vm.DisplayedEncounter, Is.EqualTo(2));
            Assert.That(vm.ChoiceHintKey, Is.EqualTo(MultiplayerLocalizationKeys.RunChoicePrompt));
            Assert.That(vm.IsRescueVisible, Is.False);

            vm.ApplyRescue(new MultiplayerRescueSnapshot(MultiplayerRescueMode.RescuingTeammate, 0.6f, "P2"));
            vm.ApplyRescue(new MultiplayerRescueSnapshot(MultiplayerRescueMode.RescuingTeammate, 0.6f, "P2"));
            Assert.That(rescueEvents, Is.EqualTo(1));
            Assert.That(vm.IsRescueVisible, Is.True);
            Assert.That(vm.RescueTitleKey, Is.EqualTo(MultiplayerLocalizationKeys.RunRescueAssisting));
        }

        [Test]
        public void SeatBadgeModel_FormatsOneBasedSeatLabelAndClampsHealth()
        {
            var model = new MultiplayerSeatBadgeModel(1, "Guest", false, MultiplayerPeerLifeState.Downed, 25f, 100f, 10f);
            Assert.That(model.HasValidSeat, Is.True);
            Assert.That(model.SeatLabel, Is.EqualTo("P2"));
            Assert.That(model.IsDowned, Is.True);
            Assert.That(model.HealthNormalized, Is.EqualTo(0.25f).Within(0.001f));

            var resolver = new DelegateMultiplayerTextResolver(k => k == "fmt" ? "Hello {0}" : k);
            Assert.That(resolver.Resolve("fmt", new[] { "P2" }), Is.EqualTo("Hello P2"));
        }
    }
}
