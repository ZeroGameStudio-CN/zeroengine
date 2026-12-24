#if ZE_MULTIPLAYER_HAS_UI
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.Multiplayer.UI;
using ZeroEngine.UI.Combat;
using ZeroEngine.UI.Offscreen;

namespace ZeroEngine.Multiplayer.Tests.UI
{
    public sealed class MultiplayerUiBridgeTests
    {
        [Test]
        public void OverheadStatusBinder_AppliesSeatBadgeAndHealthToWorldCombatStatusView()
        {
            var root = new GameObject("OverheadTest");
            try
            {
                var status = root.AddComponent<WorldCombatStatusView>();
                var factionObj = new GameObject("Faction", typeof(RectTransform));
                factionObj.transform.SetParent(root.transform, false);
                var factionText = factionObj.AddComponent<TextMeshProUGUI>();

                var nameObj = new GameObject("Name", typeof(RectTransform));
                nameObj.transform.SetParent(root.transform, false);
                var nameText = nameObj.AddComponent<TextMeshProUGUI>();

                var fillObj = new GameObject("Fill", typeof(RectTransform));
                fillObj.transform.SetParent(root.transform, false);
                var healthFill = fillObj.AddComponent<Image>();

                var localMarker = new GameObject("LocalMarker");
                localMarker.transform.SetParent(root.transform, false);
                var downedMarker = new GameObject("DownedMarker");
                downedMarker.transform.SetParent(root.transform, false);

                status.ConfigureForRuntime(factionText, nameText, null, null, healthFill, null, null, localMarker, downedMarker);

                var binder = root.AddComponent<MultiplayerOverheadStatusBinder>();
                binder.ConfigureForRuntime(status);

                var model = new MultiplayerSeatBadgeModel(0, "Host", true, MultiplayerPeerLifeState.Downed, 40f, 100f);
                binder.Apply(model, instant: true);

                Assert.That(factionText.text, Is.EqualTo("P1"));
                Assert.That(nameText.text, Is.EqualTo("Host"));
                Assert.That(status.HealthNormalized, Is.EqualTo(0.4f).Within(0.001f));
                Assert.That(localMarker.activeSelf, Is.True);
                Assert.That(downedMarker.activeSelf, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void LobbyViewBinder_AttachesUIFocusScopeOnBindAndCleansUpOnUnbind()
        {
            var root = new GameObject("LobbyBinderTest");
            try
            {
                var binder = root.AddComponent<MultiplayerLobbyViewBinder>();
                var settings = new MinimalSettings();
                var vm = new MultiplayerLobbyViewModel(settings);
                binder.Bind(vm, commands: null);

                Assert.That(binder.FocusScope, Is.Not.Null);
                Assert.That(binder.ViewModel, Is.SameAs(vm));

                binder.Unbind();
                Assert.That(binder.ViewModel, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void OffscreenTeammateBridge_SkipsOnScreenAndSubmitsLivingAndDownedOffscreenMarkers()
        {
            var camGo = new GameObject("MpOffscreenCam");
            var overlay = OffscreenMarkerOverlay.CreateStandalone();
            try
            {
                var cam = camGo.AddComponent<Camera>();
                cam.orthographic = true;
                cam.orthographicSize = 5f;
                cam.aspect = 16f / 9f;
                cam.transform.position = new Vector3(0f, 0f, -10f);

                var teammates = new[]
                {
                    new MultiplayerOffscreenTeammateMarker(seatIndex: 1, worldPosition: new Vector3(1f, 0f, 0f), isDowned: false),
                    new MultiplayerOffscreenTeammateMarker(seatIndex: 2, worldPosition: new Vector3(25f, 0f, 0f), isDowned: false),
                    new MultiplayerOffscreenTeammateMarker(seatIndex: 3, worldPosition: new Vector3(-28f, 1f, 0f), isDowned: true, isBeingRescued: false),
                };

                overlay.BeginFrame();
                int submitted = MultiplayerOffscreenTeammateBridge.Submit(overlay, cam, Vector3.zero, teammates);
                overlay.EndFrameAndRender(cam);

                Assert.That(submitted, Is.EqualTo(2), "On-screen teammate must be skipped while off-screen living & downed teammates submit.");
                Assert.That(overlay.CurrentVisibleGuidanceCount, Is.EqualTo(2));
                Assert.That(overlay.CurrentVisibleAlertCount, Is.EqualTo(0), "Downed teammates keep icons upright without firing enemy combat threat bezel arcs.");
            }
            finally
            {
                Object.DestroyImmediate(overlay.gameObject);
                Object.DestroyImmediate(camGo);
            }
        }

#if ZE_MULTIPLAYER_HAS_UI_OFFSCREEN_TEAMMATE
        [Test]
        public void OffscreenTeammateBridge_BindSharedOverlay_DisposesCleanly()
        {
            using var lease = MultiplayerOffscreenTeammateBridge.BindSharedOverlay(
                () => Vector3.zero,
                list => list.Add(new MultiplayerOffscreenTeammateMarker(1, new Vector3(30f, 0f, 0f), isDowned: true)));
            Assert.That(lease, Is.Not.Null);
        }
#endif

        private sealed class MinimalSettings : IMultiplayerSessionSettings
        {
            public RoomVisibility DefaultVisibility => RoomVisibility.FriendsOnly;
            public int MaxPlayers => 4;
            public int MinimumPlayersToStart => 2;
            public bool AllowJoinInProgress => false;
            public System.TimeSpan CreateTimeout => System.TimeSpan.FromSeconds(10);
            public System.TimeSpan JoinTimeout => System.TimeSpan.FromSeconds(10);
            public System.TimeSpan ConnectionTimeout => System.TimeSpan.FromSeconds(10);
            public System.TimeSpan InitialSyncTimeout => System.TimeSpan.FromSeconds(10);
            public System.TimeSpan StartTimeout => System.TimeSpan.FromSeconds(10);
            public System.TimeSpan LeaveTimeout => System.TimeSpan.FromSeconds(5);
            public bool ReconnectEnabled => true;
            public System.TimeSpan ReconnectGracePeriod => System.TimeSpan.FromSeconds(30);
            public int ReconnectMaxAttempts => 3;
            public System.TimeSpan ReconnectAttemptTimeout => System.TimeSpan.FromSeconds(5);
            public System.Collections.Generic.IReadOnlyList<System.TimeSpan> ReconnectRetryIntervals =>
                new[] { System.TimeSpan.FromSeconds(1) };
            public System.TimeSpan ReconnectHardDeadline => System.TimeSpan.FromSeconds(30);
            public string ProtocolVersion => "1";
            public BuildMatchPolicy BuildMatchPolicy => BuildMatchPolicy.Exact;
        }
    }
}
#endif
