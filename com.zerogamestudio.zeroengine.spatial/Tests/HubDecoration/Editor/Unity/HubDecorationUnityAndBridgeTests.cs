using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.HubDecoration;
using ZeroEngine.HubDecoration.Unity;
#if ZE_HUBDECOR_HAS_UGUI
using ZeroEngine.HubDecoration.UI;
#endif
#if ZE_HUBDECOR_HAS_FESTIVAL
using ZeroEngine.Festival;
using ZeroEngine.Festival.Unity;
using ZeroEngine.HubDecoration.Festival;
#endif
#if ZE_HUBDECOR_HAS_RENDER_URP
using ZeroEngine.Render.Urp;
using ZeroEngine.HubDecoration.RenderUrp;
#endif
#if ZE_HUBDECOR_HAS_MULTIPLAYER
using ZeroEngine.HubDecoration.Multiplayer;
#endif

namespace ZeroEngine.HubDecoration.Tests
{
    public sealed class HubDecorationUnityAndBridgeTests
    {
        private sealed class FakeVariantReceiver : MonoBehaviour, IHubDecorationVariantReceiver
        {
            public string LastVariant;
            public void ApplyHubDecorationVariant(string variantId) => LastVariant = variantId;
        }

        private sealed class TrackingContributor : IHubPresentationContributor
        {
            public int ApplyCount;
            public int DisposeCount;
            public string LastFestivalId;
            public HubAuthorityMode LastAuthorityMode;

            public void Apply(in HubPresentationApplyContext context)
            {
                ApplyCount++;
                LastFestivalId = context.Composition.EffectiveFestivalId;
                LastAuthorityMode = context.AuthorityMode;
            }

            public void Dispose() => DisposeCount++;
        }

        private sealed class DeferredAssetLoader : IHubDecorationAssetLoader
        {
            public readonly List<TaskCompletionSource<IHubDecorationHandle>> Pending = new List<TaskCompletionSource<IHubDecorationHandle>>();

            public Task<IHubDecorationHandle> MountAsync(string assetKey, GameObject directPrefab, Transform parent, CancellationToken cancellationToken)
            {
                var tcs = new TaskCompletionSource<IHubDecorationHandle>();
                Pending.Add(tcs);
                return tcs.Task;
            }
        }

        private sealed class CountingHandle : IHubDecorationHandle
        {
            public GameObject Instance { get; private set; }
            public int ReleaseCount { get; private set; }
            public CountingHandle(GameObject go) => Instance = go;
            public void Release()
            {
                ReleaseCount++;
                if (Instance != null)
                {
                    UnityEngine.Object.DestroyImmediate(Instance);
                    Instance = null;
                }
            }
        }

        [Test]
        public void HubDecorationSession_DiffUpdatesInPlace_SkipsUnknownIds_AndDisposesZeroResidue()
        {
            var roomGo = new GameObject("TestHubRoom");
            var slotAnchorGo = new GameObject("SlotA");
            slotAnchorGo.transform.SetParent(roomGo.transform, false);
            slotAnchorGo.transform.localPosition = new Vector3(3f, 0f, 2f);

            var prefabA = new GameObject("PrefabLantern");
            prefabA.AddComponent<FakeVariantReceiver>();
            var prefabTable = new GameObject("PrefabTable");
            var prefabTrophy = new GameObject("PrefabTrophy");

            var defLantern = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defLantern.ConfigureForScript("lantern", "星灯", "lighting", new[] { "floor" }, prefabA,
                mask: HubPlacementMask.Slot | HubPlacementMask.Zone, variants: new[] { "warm", "frost" });

            var defTable = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defTable.ConfigureForScript("table", "展示桌", "furniture", new[] { "furniture" }, prefabTable,
                mask: HubPlacementMask.Zone, providedSurface: "top", surfaceOffset: new Vector3(0f, 1.2f, 0f), surfaceBounds: new Vector3(2f, 1f, 2f));

            var defTrophy = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defTrophy.ConfigureForScript("trophy", "奖杯", "trophy", new[] { "small" }, prefabTrophy,
                mask: HubPlacementMask.AttachedSurface, requiredSurfaces: new[] { "top" });

            var catalog = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalog.SetDefinitionsForScript(new[] { defLantern, defTable, defTrophy });

            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript(
                "test_room",
                new[] { "MainBase" },
                slotList: new[]
                {
                    new HubRoomAnchorBinding.SlotAuthoring
                    {
                        slotId = "slot_a",
                        allowedTags = new[] { "floor" },
                        anchorTransform = slotAnchorGo.transform,
                        allowFlipX = true,
                        scaleMin = 1f,
                        scaleMax = 1f
                    }
                },
                zoneList: new[]
                {
                    new HubRoomAnchorBinding.ZoneAuthoring
                    {
                        zoneId = "zone_1",
                        allowedTags = new[] { "furniture" },
                        boundsMin = new Vector3(-5f, 0f, -5f),
                        boundsMax = new Vector3(5f, 4f, 5f),
                        allowStacking = true
                    }
                });

            var contributor = new TrackingContributor();
            var session = new HubDecorationSession(binding, catalog, contributors: new[] { contributor });

            try
            {
                var comp1 = new ResolvedHubComposition(
                    "test_room", "default", string.Empty, false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("p1", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "slot_a", string.Empty, "lantern", "warm", HubLocalPose.Identity),
                        new ResolvedDecorationEntry("p_table", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "zone_1", string.Empty, "table", string.Empty, new HubLocalPose(new HubVec3(1f, 0f, 1f))),
                        new ResolvedDecorationEntry("p_trophy", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, string.Empty, "p_table", "trophy", string.Empty, new HubLocalPose(new HubVec3(0.2f, 0f, 0f))),
                        new ResolvedDecorationEntry("p_missing", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "slot_a", string.Empty, "unknown_future_dlc", string.Empty, HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());

                session.ApplyComposition(comp1);
                Assert.That(session.MountedInstances.Count, Is.EqualTo(3));
                Assert.That(session.MountCallCount, Is.EqualTo(3));
                Assert.That(session.SkippedUnknownDecorationIds, Does.Contain("unknown_future_dlc"));

                GameObject lanternGo = session.MountedInstances["p1"];
                GameObject tableGo = session.MountedInstances["p_table"];
                GameObject trophyGo = session.MountedInstances["p_trophy"];
                Assert.That(lanternGo.GetComponent<FakeVariantReceiver>().LastVariant, Is.EqualTo("warm"));
                Assert.That(trophyGo.transform.parent.parent, Is.SameAs(tableGo.transform.parent), "Stacked child PoseRoot should parent under table PoseRoot.");
                Assert.That(trophyGo.transform.position.y, Is.EqualTo(1.2f).Within(0.01f));

                // Diff update: flip lantern + switch variant to "frost" -> MUST update in-place without remounting!
                var comp2 = new ResolvedHubComposition(
                    "test_room", "default", "christmas", true, HubFestivalOverlayMode.BlendWithPolicy,
                    new[]
                    {
                        new ResolvedDecorationEntry("p1", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "slot_a", string.Empty, "lantern", "frost", HubLocalPose.Identity.WithFlipX(true)),
                        new ResolvedDecorationEntry("p_table", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "zone_1", string.Empty, "table", string.Empty, new HubLocalPose(new HubVec3(1f, 0f, 1f))),
                        new ResolvedDecorationEntry("p_trophy", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, string.Empty, "p_table", "trophy", string.Empty, new HubLocalPose(new HubVec3(0.2f, 0f, 0f)))
                    },
                    Array.Empty<SuspendedPersonalEntry>());

                session.ApplyComposition(comp2);
                Assert.That(session.MountedInstances["p1"], Is.SameAs(lanternGo), "In-place pose/variant edit must not recreate GameObject.");
                Assert.That(session.MountCallCount, Is.EqualTo(3));
                Assert.That(session.InPlaceUpdateCount, Is.EqualTo(1));
                Assert.That(lanternGo.transform.lossyScale.x, Is.LessThan(0f), "PoseRoot FlipX should flip world X scale while keeping prefab localScale intact.");
                Assert.That(lanternGo.transform.localScale.x, Is.GreaterThan(0f), "Prefab authored localScale must not be overwritten.");
                Assert.That(lanternGo.GetComponent<FakeVariantReceiver>().LastVariant, Is.EqualTo("frost"));
                Assert.That(contributor.LastFestivalId, Is.EqualTo("christmas"));

                // Dispose -> zero residue on room hierarchy and contributor disposed once
                session.Dispose();
                session.Dispose();
                Assert.That(session.MountedInstances.Count, Is.EqualTo(0));
                Assert.That(slotAnchorGo.transform.childCount, Is.EqualTo(0));
                Assert.That(contributor.DisposeCount, Is.EqualTo(1));
            }
            finally
            {
                session.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(prefabA);
                UnityEngine.Object.DestroyImmediate(prefabTable);
                UnityEngine.Object.DestroyImmediate(prefabTrophy);
                UnityEngine.Object.DestroyImmediate(defLantern);
                UnityEngine.Object.DestroyImmediate(defTable);
                UnityEngine.Object.DestroyImmediate(defTrophy);
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }

        [Test]
        public void HubDecorationSession_FencesLateAsyncCompletionAfterDispose()
        {
            var roomGo = new GameObject("AsyncRoom");
            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript("async_room", null, new[]
            {
                new HubRoomAnchorBinding.SlotAuthoring { slotId = "s1", scaleMin = 1f, scaleMax = 1f }
            });
            var def = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            def.ConfigureForScript("async_lamp", "异步灯", "lighting", null, null, key: "addr/lamp");
            var catalog = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalog.SetDefinitionsForScript(new[] { def });

            var loader = new DeferredAssetLoader();
            var session = new HubDecorationSession(binding, catalog, loader);
            CountingHandle lateHandle = null;
            try
            {
                session.ApplyComposition(new ResolvedHubComposition(
                    "async_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[] { new ResolvedDecorationEntry("p1", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "s1", "", "async_lamp", "", HubLocalPose.Identity) },
                    Array.Empty<SuspendedPersonalEntry>()));

                Assert.That(loader.Pending.Count, Is.EqualTo(1));
                session.Dispose();

                // Simulate late async load completing AFTER Dispose -> must immediately release handle!
                lateHandle = new CountingHandle(new GameObject("LateLoaded"));
                loader.Pending[0].SetResult(lateHandle);
                Assert.That(lateHandle.ReleaseCount, Is.EqualTo(1));
            }
            finally
            {
                session.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(def);
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }

#if ZE_HUBDECOR_HAS_FESTIVAL
        [Test]
        public void FestivalBridge_BuildsLayerInputInLocalMode_AndReturnsNullInRemoteReadOnlyMode()
        {
            var roomGo = new GameObject("FestRoom");
            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript("baseship_main", new[] { "MainBase" }, new[]
            {
                new HubRoomAnchorBinding.SlotAuthoring { slotId = "hero_center", festivalPolicy = HubSlotFestivalPolicy.FestivalOverridesPersonal, scaleMin = 1f, scaleMax = 1f }
            });

            var ext = ScriptableObject.CreateInstance<FestivalHubLayerExtension>();
            ext.ConfigureForScript(
                "christmas_theme",
                rules: new[]
                {
                    new FestivalHubLayerExtension.FestivalDecorationRule
                    {
                        entryId = "tree_main",
                        requiredRoomTag = "MainBase",
                        kind = HubPlacementKind.Slot,
                        targetId = "hero_center",
                        decorationId = "xmas_tree"
                    },
                    new FestivalHubLayerExtension.FestivalDecorationRule
                    {
                        entryId = "catbar_only",
                        requiredRoomTag = "CatBar",
                        kind = HubPlacementKind.Slot,
                        targetId = "catbar_slot",
                        decorationId = "xmas_wreath"
                    }
                });

            var def = ScriptableObject.CreateInstance<FestivalDefinitionAsset>();
            def.ConfigureForScript("christmas", "圣诞节", 100, true, Array.Empty<FestivalDateRuleConfig>(), new[] { ext });
            var catalog = ScriptableObject.CreateInstance<FestivalCatalogAsset>();
            catalog.SetFestivalsForScript(new[] { def });

            try
            {
                var snap = new FestivalSnapshot(
                    new DateTime(2026, 12, 25),
                    FestivalPreferenceMode.Auto,
                    false,
                    new FestivalActiveEntry("christmas", "圣诞节", 100, true, 2026, new DateTime(2026, 12, 20), new DateTime(2026, 12, 30), new DateTime(2026, 12, 25), true, false),
                    new[] { new FestivalActiveEntry("christmas", "圣诞节", 100, true, 2026, new DateTime(2026, 12, 20), new DateTime(2026, 12, 30), new DateTime(2026, 12, 25), true, false) });

                var input = FestivalHubLayerBridge.BuildFromSnapshot(snap, catalog, binding);
                Assert.IsNotNull(input);
                Assert.That(input.FestivalId, Is.EqualTo("christmas"));
                Assert.IsTrue(input.IsPeakDay);
                Assert.That(input.Entries.Count, Is.EqualTo(1));
                Assert.That(input.Entries[0].DecorationId, Is.EqualTo("xmas_tree"));

                // RemoteReadOnly MUST suppress local festival bleeding
                var authority = new HubPresentationAuthorityController();
                authority.ApplyRemoteSnapshot(1, new HubPresentationSnapshot(1, "host", string.Empty, false, Array.Empty<HubRoomSnapshot>()));
                Assert.IsNull(FestivalHubLayerBridge.BuildLocalOrNull(authority, catalog, binding));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(ext);
                UnityEngine.Object.DestroyImmediate(def);
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }
#endif

#if ZE_HUBDECOR_HAS_RENDER_URP
        [Test]
        public void RenderUrpBridge_CollectsPersonalDecorationSurfaceInfluence_AndBakesIntoInfluenceMap()
        {
            var roomGo = new GameObject("UrpHubRoom");
            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript("urp_room", new[] { "MainBase" }, new[]
            {
                new HubRoomAnchorBinding.SlotAuthoring
                {
                    slotId = "hearth_slot",
                    localOffset = new Vector3(4f, 0f, 2f),
                    scaleMin = 1f,
                    scaleMax = 1f
                }
            });

            var ext = ScriptableObject.CreateInstance<HubSurfaceInfluenceExtension>();
            ext.contactAO = 0.7f;
            ext.aoRadiusXZ = new Vector2(1.5f, 1.5f);
            ext.coverageRemoval = 0.95f;
            ext.removalRadiusXZ = new Vector2(2.2f, 2.2f);
            ext.bounceIntensity = 1.1f;

            var prefab = new GameObject("HearthPrefab");
            var def = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            def.ConfigureForScript("hearth_lamp", "暖光灯", "lighting", new[] { "floor" }, prefab, extensionAssets: new[] { ext });

            var catalog = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalog.SetDefinitionsForScript(new[] { def });

            var session = new HubDecorationSession(binding, catalog);
            try
            {
                var comp = new ResolvedHubComposition(
                    "urp_room", "", "christmas", true, HubFestivalOverlayMode.BlendWithPolicy,
                    new[] { new ResolvedDecorationEntry("p1", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "hearth_slot", "", "hearth_lamp", "", HubLocalPose.Identity) },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(comp);

                var emitters = new List<SurfaceInfluenceEmitter>();
                HubUrpSurfaceInfluenceCollector.CollectWorldEmitters(comp, catalog, binding, session.MountedInstances, emitters);
                Assert.That(emitters.Count, Is.EqualTo(1));
                Assert.That(emitters[0].positionXZ.x, Is.EqualTo(4f).Within(0.01f));

                using var map = SurfaceInfluenceMap.Bake(
                    new Rect(-10f, -10f, 30f, 20f),
                    Array.Empty<SurfaceInfluenceAnchor>(),
                    Array.Empty<SurfaceInfluenceRule>(),
                    Array.Empty<SurfaceInfluenceEmitter>(),
                    emitters,
                    SurfaceInfluenceBakeSettings.Default,
                    roomGo.transform);

                Assert.That(map.SampleCoverageRemoval(4f, 2f), Is.GreaterThan(0.8f));
                Assert.That(map.SampleContactAO(4f, 2f), Is.GreaterThan(0.55f));
            }
            finally
            {
                session.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(prefab);
                UnityEngine.Object.DestroyImmediate(ext);
                UnityEngine.Object.DestroyImmediate(def);
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }
#endif

#if ZE_HUBDECOR_HAS_MULTIPLAYER
        private sealed class LoopbackHubTransport : IHubSnapshotTransport
        {
            public HubMultiplayerSyncCoordinator Guest;
            public int SendToPeerCount;
            public int BroadcastCount;
            public HubRemoteSnapshotReceipt LastReceipt;

            public void SendToPeer(string peerId, uint stateEpoch, uint revision, byte[] payload)
            {
                SendToPeerCount++;
                if (Guest != null)
                    LastReceipt = Guest.ReceiveRemoteSnapshot(stateEpoch, revision, payload);
            }

            public void BroadcastToPeers(uint stateEpoch, uint revision, byte[] payload)
            {
                BroadcastCount++;
                if (Guest != null)
                    LastReceipt = Guest.ReceiveRemoteSnapshot(stateEpoch, revision, payload);
            }
        }

        [Test]
        public void MultiplayerBridge_SyncsHostSnapshotToGuest_HotUpdates_AndRevertsCleanlyOnLeave()
        {
            var hostAuthority = new HubPresentationAuthorityController();
            var guestAuthority = new HubPresentationAuthorityController();
            var transport = new LoopbackHubTransport();
            var hostCoord = new HubMultiplayerSyncCoordinator(hostAuthority, transport);
            var guestCoord = new HubMultiplayerSyncCoordinator(guestAuthority, null);
            transport.Guest = guestCoord;

            var room = new HubRoomDescriptor("baseship_main", slots: new[]
            {
                new HubSlotDescriptor("hero_center", festivalPolicy: HubSlotFestivalPolicy.FestivalOverridesPersonal)
            });

            var hostSnap1 = HubPresentationSnapshot.FromCompositions(1, "host_user", "christmas", true, new[]
            {
                new ResolvedHubComposition("baseship_main", "warm_ship", "christmas", true, HubFestivalOverlayMode.BlendWithPolicy,
                    new[] { new ResolvedDecorationEntry("h1", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "hero_center", "", "star_lantern", "warm", HubLocalPose.Identity) },
                    Array.Empty<SuspendedPersonalEntry>())
            });

            // 1. Host begins session and syncs joining guest
            hostCoord.BeginHostSession(stateEpoch: 3, hostSnap1);
            Assert.IsTrue(hostCoord.SynchronizePeer("guest_1"));
            Assert.That(transport.SendToPeerCount, Is.EqualTo(1));
            Assert.IsTrue(transport.LastReceipt.Accepted);
            Assert.IsTrue(guestCoord.IsGuestViewingHost);
            Assert.That(guestAuthority.RemoteSnapshot.ActiveFestivalId, Is.EqualTo("christmas"));
            Assert.That(guestAuthority.RemoteSnapshot.Rooms[0].Entries[0].DecorationId, Is.EqualTo("star_lantern"));

            // 2. Host live-edits decoration -> broadcasts Rev 2
            var hostSnap2 = HubPresentationSnapshot.FromCompositions(2, "host_user", "christmas", true, new[]
            {
                new ResolvedHubComposition("baseship_main", "warm_ship", "christmas", true, HubFestivalOverlayMode.BlendWithPolicy,
                    new[] { new ResolvedDecorationEntry("h1", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "hero_center", "", "star_lantern", "frost", HubLocalPose.Identity.WithFlipX(true)) },
                    Array.Empty<SuspendedPersonalEntry>())
            });
            Assert.IsTrue(hostCoord.TryPublishHostUpdate(hostSnap2));
            Assert.That(transport.BroadcastCount, Is.EqualTo(1));
            Assert.That(guestAuthority.RemoteRevision, Is.EqualTo(2u));
            Assert.That(guestAuthority.RemoteSnapshot.Rooms[0].Entries[0].VariantId, Is.EqualTo("frost"));

            // 3. Duplicate publish is deduplicated (zero network traffic)
            Assert.IsFalse(hostCoord.TryPublishHostUpdate(hostSnap2));
            Assert.That(transport.BroadcastCount, Is.EqualTo(1));

            // 4. Guest leaves -> exits RemoteReadOnly cleanly
            guestCoord.EndSession();
            Assert.IsFalse(guestCoord.IsGuestViewingHost);
            Assert.That(guestAuthority.Mode, Is.EqualTo(HubAuthorityMode.LocalOwned));
            Assert.IsNull(guestAuthority.RemoteSnapshot);
        }
#endif

#if ZE_HUBDECOR_HAS_FESTIVAL
        [Test]
        public void FestivalPrefabResolver_MountsDirectSeasonalPrefab_PreservesScale_AndEmitsMountFailureWhenMissing()
        {
            var roomGo = new GameObject("FestPrefabRoom");
            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript("baseship_main", new[] { "MainBase" }, new[]
            {
                new HubRoomAnchorBinding.SlotAuthoring { slotId = "hero_center", scaleMin = 1f, scaleMax = 1f }
            });

            var treePrefab = new GameObject("ChristmasTreePrefab");
            treePrefab.transform.localScale = new Vector3(0.65f, 0.65f, 0.65f);

            var catalog = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalog.SetDefinitionsForScript(Array.Empty<HubDecorationDefinitionAsset>());

            var resolver = new FestivalCatalogEntryAssetResolver();
            resolver.RegisterRuntimePrefab("christmas", "evergreen", treePrefab);

            var session = new HubDecorationSession(binding, catalog, festivalAssetResolver: resolver);
            string lastFailure = null;
            session.OnEntryMountFailed += (_, err) => lastFailure = err;

            try
            {
                var comp = new ResolvedHubComposition(
                    "baseship_main", "default", "christmas", true, HubFestivalOverlayMode.BlendWithPolicy,
                    new[]
                    {
                        new ResolvedDecorationEntry(
                            "fest:christmas:evergreen", HubEntrySourceLayer.Festival, HubPlacementKind.Slot,
                            "hero_center", string.Empty, "festival:christmas:evergreen", string.Empty,
                            HubLocalPose.Identity.WithFlipX(true), HubAssetRefKind.FestivalPrefab),
                        new ResolvedDecorationEntry(
                            "fest:christmas:missing", HubEntrySourceLayer.Festival, HubPlacementKind.Slot,
                            "hero_center", string.Empty, "festival:christmas:missing", string.Empty,
                            HubLocalPose.Identity, HubAssetRefKind.FestivalPrefab)
                    },
                    Array.Empty<SuspendedPersonalEntry>(),
                    suppressedLegacyLayerIds: new[] { "evergreen" });

                session.ApplyComposition(comp);
                Assert.That(session.MountedInstances.Count, Is.EqualTo(1));
                var mountedTree = session.MountedInstances["fest:christmas:evergreen"];
                Assert.That(mountedTree.transform.localScale.x, Is.EqualTo(0.65f).Within(0.001f), "Authored prefab scale must survive PoseRoot FlipX.");
                Assert.That(mountedTree.transform.lossyScale.x, Is.EqualTo(-0.65f).Within(0.001f));
                Assert.IsNotNull(lastFailure);
                Assert.That(lastFailure, Does.Contain("festival:christmas:missing"));
            }
            finally
            {
                session.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(treePrefab);
                UnityEngine.Object.DestroyImmediate(catalog);
            }
        }
#endif

#if ZE_HUBDECOR_HAS_UGUI
        [Test]
        public void EditorPanel_SupportsEditorialAndDockedCardThemes_AndReleasesAllRuntimeAssetsOnDestroy()
        {
            var roomGo = new GameObject("UiTestRoom");
            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript("ui_room", new[] { "MainBase" }, new[]
            {
                new HubRoomAnchorBinding.SlotAuthoring { slotId = "slot_a", displayName = "主位", allowedTags = new[] { "floor" }, scaleMin = 1f, scaleMax = 1f },
                new HubRoomAnchorBinding.SlotAuthoring { slotId = "slot_b", displayName = "侧位", allowedTags = new[] { "floor" }, scaleMin = 1f, scaleMax = 1f }
            });

            var catalog = new HubDecorationCatalog(new[]
            {
                new DecorationSpec("lamp_a", "星灯", "lighting", new[] { "floor" }, HubPlacementMask.Slot, supportedVariants: new[] { "warm", "frost" })
            });
            var roomDesc = binding.BuildRoomDescriptor();
            var authority = new HubPresentationAuthorityController();
            var editSession = new HubEditSession(new[] { roomDesc }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument(), authorityReader: () => authority.Mode);
            var vm = new HubDecorationEditorViewModel(roomDesc, editSession, catalog, UnlockAllDecorationOwnershipProvider.Instance);

            var panel = HubDecorationEditorPanel.CreateRuntimeInstance(HubDecorationEditorTheme.CreateEditorialPreset(), ownsTheme: true);
            try
            {
                panel.Open(vm, binding);
                Assert.IsTrue(panel.IsOpen);
                Assert.That(panel.ActiveLayoutStyle, Is.EqualTo(HubEditorLayoutStyle.EditorialLeftScrim));
                Assert.That(panel.OwnedRuntimeAssetCount, Is.GreaterThanOrEqualTo(3));

                panel.PlaceDecorationInSelectedSlot("lamp_a");
                Assert.That(editSession.WorkingDocument.Rooms["ui_room"].Placements.Count, Is.EqualTo(1));

                // Switch live to DockedCard skeleton and verify re-open & ReadOnly mode
                panel.ApplyTheme(HubDecorationEditorTheme.CreateDockedCardPreset(), ownsTheme: true);
                Assert.That(panel.ActiveLayoutStyle, Is.EqualTo(HubEditorLayoutStyle.DockedCard));

                panel.Close();
                Assert.IsFalse(panel.IsOpen);

                authority.ApplyRemoteSnapshot(1, new HubPresentationSnapshot(1, "host", string.Empty, false, Array.Empty<HubRoomSnapshot>()));
                vm.Refresh();
                panel.Open(vm, binding);
                Assert.IsTrue(panel.ViewModel.State.IsReadOnly);
                panel.Close();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(panel.gameObject);
                UnityEngine.Object.DestroyImmediate(roomGo);
            }
        }

        [Test]
        public void BottomVisualDock_RendersWorldPinsCardsGhostPreviewAndMinimalVisitorBanner_WithZeroLeaks()
        {
            var roomGo = new GameObject("BottomDockRoom");
            var camGo = new GameObject("TestMainCam");
            var prefabLamp = new GameObject("LampPrefab");
            var defLamp = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            var catalogAsset = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            HubDecorationEditorPanel panel = null;
            DefaultHubDecorationCameraController camCtrl = null;
            DefaultHubDecorationGhostPreview ghost = null;
            DefaultHubDecorationThumbnailProvider thumb = null;

            try
            {
                var cam = camGo.AddComponent<Camera>();
                cam.transform.position = new Vector3(0f, 2f, -10f);
                cam.orthographic = true;
                cam.orthographicSize = 6f;

                var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
                binding.ConfigureForScript("bottom_dock_room", new[] { "MainBase" }, new[]
                {
                    new HubRoomAnchorBinding.SlotAuthoring { slotId = "slot_floor", displayName = "甲板展位", allowedTags = new[] { "floor" }, localOffset = new Vector3(0f, 0f, 0f), scaleMin = 1f, scaleMax = 1f },
                    new HubRoomAnchorBinding.SlotAuthoring { slotId = "slot_fest", displayName = "节日景位", allowedTags = new[] { "festival_scenic" }, localOffset = new Vector3(3f, 0f, 0f), scaleMin = 1f, scaleMax = 1f }
                });

                defLamp.ConfigureForScript("lamp_a", "星灯", "地标光源", new[] { "floor" }, prefabLamp, variants: new[] { "warm", "frost" });
                catalogAsset.SetDefinitionsForScript(new[] { defLamp });
                var catalog = catalogAsset.BuildCatalog();
                var roomDesc = binding.BuildRoomDescriptor();
                var authority = new HubPresentationAuthorityController();
                var editSession = new HubEditSession(new[] { roomDesc }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument(), authorityReader: () => authority.Mode);
                var vm = new HubDecorationEditorViewModel(roomDesc, editSession, catalog, UnlockAllDecorationOwnershipProvider.Instance, hostDisplayNameReader: () => "测试房主");

                var theme = HubDecorationEditorTheme.CreateBottomDockPreset();
                theme.WorldCameraProvider = () => cam;
                camCtrl = new DefaultHubDecorationCameraController(cam);
                ghost = new DefaultHubDecorationGhostPreview(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance);
                thumb = new DefaultHubDecorationThumbnailProvider(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance, enableOffscreenRender: false);

                panel = HubDecorationEditorPanel.CreateRuntimeInstance(theme, ownsTheme: true);
                panel.Open(vm, binding, cameraController: camCtrl, ownsCameraController: false, ghostPreview: ghost, ownsGhostPreview: false, thumbnailProvider: thumb, ownsThumbnailProvider: false);

                Assert.That(panel.ActiveLayoutStyle, Is.EqualTo(HubEditorLayoutStyle.BottomVisualDock));
                Assert.IsTrue(panel.IsBottomDockVisible);
                Assert.IsFalse(panel.IsVisitorBannerVisible);
                Assert.That(panel.ActiveWorldPinCount, Is.EqualTo(2));
                Assert.That(panel.ActiveCatalogCardCount, Is.EqualTo(1));
                Assert.That(thumb.OwnedAssetCount, Is.GreaterThanOrEqualTo(2));

                // Hovering card displays translucent Ghost Preview
                panel.HoverDecoration("lamp_a");
                Assert.IsTrue(ghost.IsShowing);
                Assert.That(ghost.ActiveDecorationId, Is.EqualTo("lamp_a"));
                panel.ClearHoverDecoration();
                Assert.IsFalse(ghost.IsShowing);

                // Camera controller ticks and cleanly restores exact original camera pose on Close
                camCtrl.Tick(0.05f);
                panel.Close();
                Assert.That(cam.transform.position, Is.EqualTo(new Vector3(0f, 2f, -10f)));
                Assert.That(cam.orthographicSize, Is.EqualTo(6f).Within(0.001f));

                // RemoteReadOnly switches cleanly to Minimal Visitor Banner (bottom dock hidden!)
                authority.ApplyRemoteSnapshot(1, new HubPresentationSnapshot(1, "host", "christmas", true, Array.Empty<HubRoomSnapshot>()));
                vm.Refresh();
                panel.Open(vm, binding, thumbnailProvider: thumb, ownsThumbnailProvider: false);
                Assert.IsTrue(panel.IsVisitorBannerVisible);
                Assert.IsFalse(panel.IsBottomDockVisible);
                panel.Close();
            }
            finally
            {
                if (panel != null) UnityEngine.Object.DestroyImmediate(panel.gameObject);
                camCtrl?.Dispose();
                ghost?.Dispose();
                thumb?.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(camGo);
                UnityEngine.Object.DestroyImmediate(prefabLamp);
                UnityEngine.Object.DestroyImmediate(defLamp);
                UnityEngine.Object.DestroyImmediate(catalogAsset);
            }
        }

        [Test]
        public void GridVisualizerAndSelectionHighlighter_RenderFloorAndWallGrids_RedCollisionTile_MpbRestore_AndZeroLeaks()
        {
            var roomGo = new GameObject("GridUxRoom");
            var camGo = new GameObject("GridUxCam");
            var prefabLamp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            prefabLamp.name = "GridLampPrefab";
            var prefabWall = GameObject.CreatePrimitive(PrimitiveType.Quad);
            prefabWall.name = "GridWallPrefab";
            var defLamp = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            var defWall = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            var catalogAsset = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            HubDecorationSession decorSession = null;
            HubDecorationEditorPanel panel = null;
            DefaultHubGridVisualizer gridViz = null;
            DefaultHubSelectionHighlighter selHigh = null;
            DefaultHubDecorationGhostPreview ghost = null;
            DefaultHubDecorationThumbnailProvider thumb = null;

            try
            {
                var cam = camGo.AddComponent<Camera>();
                cam.transform.position = new Vector3(0f, 3f, -12f);

                var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
                binding.ConfigureForScript(
                    "grid_ux_room",
                    new[] { "MainBase" },
                    zoneList: new[]
                    {
                        new HubRoomAnchorBinding.ZoneAuthoring
                        {
                            zoneId = "deck_xz",
                            displayName = "甲板 (XZ)",
                            allowedTags = new[] { "floor" },
                            orientation = HubZoneOrientation.FloorXZ,
                            boundsMin = new Vector3(-6f, 0f, -2f),
                            boundsMax = new Vector3(6f, 4f, 2f),
                            gridCellSize = 1f,
                            rotationMode = HubRotationMode.Step90Yaw,
                            allowFlipX = true
                        },
                        new HubRoomAnchorBinding.ZoneAuthoring
                        {
                            zoneId = "wall_xy",
                            displayName = "舱壁 (XY)",
                            allowedTags = new[] { "wall" },
                            orientation = HubZoneOrientation.WallXY,
                            boundsMin = new Vector3(-6f, 1f, 2f),
                            boundsMax = new Vector3(6f, 5f, 2.2f),
                            gridCellSize = 1f,
                            rotationMode = HubRotationMode.Locked,
                            allowFlipX = true
                        }
                    });

                defLamp.ConfigureForScript("lamp_grid", "星灯", "地标光源", new[] { "floor" }, prefabLamp,
                    mask: HubPlacementMask.Zone, footprint: new Vector3(1f, 2f, 1f), variants: new[] { "warm", "frost" });
                defWall.ConfigureForScript("banner_grid", "战旗", "墙面挂饰", new[] { "wall" }, prefabWall,
                    mask: HubPlacementMask.Zone, footprint: new Vector3(1f, 2f, 0.2f));
                catalogAsset.SetDefinitionsForScript(new[] { defLamp, defWall });

                var catalog = catalogAsset.BuildCatalog();
                var roomDesc = binding.BuildRoomDescriptor();
                var editSession = new HubEditSession(new[] { roomDesc }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());
                decorSession = new HubDecorationSession(binding, catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance);

                void SyncMounted(HubLayoutDocument doc)
                {
                    doc.TryGetRoom("grid_ux_room", out var rl);
                    var comp = HubLayerComposer.Compose(roomDesc, rl, null, HubFestivalOverlayMode.Off, catalog);
                    decorSession.ApplyComposition(comp, HubAuthorityMode.LocalOwned);
                }
                editSession.OnWorkingDocumentChanged += SyncMounted;

                // Seed two floor props at X=0,Z=1 and X=1,Z=1
                Assert.IsTrue(editSession.TryPlace("grid_ux_room", HubPlacementKind.Zone, "deck_xz", "lamp_grid", new HubLocalPose(new HubVec3(0f, 0f, 1f)), out var p1).IsValid);
                Assert.IsTrue(editSession.TryPlace("grid_ux_room", HubPlacementKind.Zone, "deck_xz", "lamp_grid", new HubLocalPose(new HubVec3(1f, 0f, 1f)), out var p2).IsValid);
                Assert.That(decorSession.MountedInstances.Count, Is.EqualTo(2));

                var vm = new HubDecorationEditorViewModel(roomDesc, editSession, catalog, UnlockAllDecorationOwnershipProvider.Instance);
                var theme = HubDecorationEditorTheme.CreateBottomDockPreset();
                theme.WorldCameraProvider = () => cam;
                gridViz = new DefaultHubGridVisualizer();
                selHigh = new DefaultHubSelectionHighlighter();
                ghost = new DefaultHubDecorationGhostPreview(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance);
                thumb = new DefaultHubDecorationThumbnailProvider(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance, enableOffscreenRender: false);

                panel = HubDecorationEditorPanel.CreateRuntimeInstance(theme, ownsTheme: true);
                panel.Open(
                    vm, binding,
                    ghostPreview: ghost, ownsGhostPreview: false,
                    thumbnailProvider: thumb, ownsThumbnailProvider: false,
                    gridVisualizer: gridViz, ownsGridVisualizer: false,
                    selectionHighlighter: selHigh, ownsSelectionHighlighter: false,
                    mountedInstancesProvider: () => decorSession.MountedInstances);

                Assert.IsTrue(panel.IsGridVisible);
                Assert.That(gridViz.GridVertexCount, Is.GreaterThan(0));
                Assert.That(gridViz.TileVertexCount, Is.GreaterThan(0));
                Assert.IsFalse(panel.HasInvalidFootprintPreview);
                Assert.IsTrue(panel.HasActiveSelectionHighlight);
                Assert.That(selHigh.HighlightedRendererCount, Is.GreaterThanOrEqualTo(1));

                GameObject p2Go = decorSession.MountedInstances["personal:" + p2.PlacementId];
                var p2Renderer = p2Go.GetComponentInChildren<Renderer>();
                Assert.IsTrue(panel.SelectPlacementById(p2.PlacementId));
                Assert.IsTrue(p2Renderer.HasPropertyBlock(), "Selected prop must receive non-destructive MPB highlight.");

                // Nudge p2 into p1 -> triggers RED invalid collision tile!
                Assert.IsFalse(panel.MoveSelectedByGridDelta(-1, 0).IsValid);
                Assert.IsTrue(panel.HasInvalidFootprintPreview, "Colliding nudge must light up red footprint tile.");

                // Nudge p2 forward along Z-axis (0, -2) to foreground Z=-1 -> valid green tile & live GameObject Z moves!
                Assert.IsTrue(panel.MoveSelectedByGridDelta(0, -1).IsValid);
                Assert.IsTrue(panel.MoveSelectedByGridDelta(0, -1).IsValid);
                Assert.IsFalse(panel.HasInvalidFootprintPreview);
                Assert.That(p2Go.transform.position.z, Is.EqualTo(-1f).Within(0.02f));

                // Switch to WallXY & hover wall banner -> Zone Ghost Preview shows cleanly!
                Assert.IsTrue(panel.SelectZoneById("wall_xy", new HubVec3(0f, 2f, 2f)));
                panel.HoverDecoration("banner_grid");
                Assert.IsTrue(ghost.IsShowing);
                Assert.IsTrue(ghost.ActiveIsValid);
                panel.ClearHoverDecoration();
                Assert.IsFalse(ghost.IsShowing);

                // Closing panel restores original color baseline in MaterialPropertyBlock & hides grid cleanly
                Color origColor = p2Renderer.sharedMaterial != null && p2Renderer.sharedMaterial.HasProperty("_BaseColor")
                    ? p2Renderer.sharedMaterial.GetColor("_BaseColor")
                    : (p2Renderer.sharedMaterial != null && p2Renderer.sharedMaterial.HasProperty("_Color")
                        ? p2Renderer.sharedMaterial.GetColor("_Color")
                        : Color.white);
                panel.Close();
                if (p2Renderer.HasPropertyBlock())
                {
                    var restoredBlock = new MaterialPropertyBlock();
                    p2Renderer.GetPropertyBlock(restoredBlock);
                    if (p2Renderer.sharedMaterial != null && p2Renderer.sharedMaterial.HasProperty("_BaseColor"))
                        Assert.That(restoredBlock.GetColor("_BaseColor"), Is.EqualTo(origColor));
                    else if (p2Renderer.sharedMaterial != null && p2Renderer.sharedMaterial.HasProperty("_Color"))
                        Assert.That(restoredBlock.GetColor("_Color"), Is.EqualTo(origColor));
                }
                Assert.IsFalse(gridViz.IsVisible);
                Assert.IsFalse(selHigh.IsHighlighting);
            }
            finally
            {
                if (panel != null) UnityEngine.Object.DestroyImmediate(panel.gameObject);
                gridViz?.Dispose();
                selHigh?.Dispose();
                ghost?.Dispose();
                thumb?.Dispose();
                decorSession?.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(camGo);
                UnityEngine.Object.DestroyImmediate(prefabLamp);
                UnityEngine.Object.DestroyImmediate(prefabWall);
                UnityEngine.Object.DestroyImmediate(defLamp);
                UnityEngine.Object.DestroyImmediate(defWall);
                UnityEngine.Object.DestroyImmediate(catalogAsset);
            }
        }

        [Test]
        public void AstraR1UnityRegression_AsyncParentChild_FailedRetry_HighlightMpbPreservation_SpriteGhost_CardReuse_AndFestivalLease()
        {
            // I07: Preserve v2 serialized HubEditorLayoutStyle numeric values
            Assert.That((int)HubEditorLayoutStyle.EditorialLeftScrim, Is.EqualTo(0));
            Assert.That((int)HubEditorLayoutStyle.DockedCard, Is.EqualTo(1));
            Assert.That((int)HubEditorLayoutStyle.BottomVisualDock, Is.EqualTo(2));

            var roomGo = new GameObject("UnityRegRoom");
            var camGo = new GameObject("UnityRegCam");
            var prefabTable = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var prefabTrophy = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var prefabSprite = new GameObject("SpriteProp", typeof(SpriteRenderer));
            prefabSprite.GetComponent<SpriteRenderer>().color = Color.white;

            var defTable = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            var defTrophy = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            var defSprite = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            var catalogAsset = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            HubDecorationSession asyncSession = null;
            DefaultHubSelectionHighlighter highlighter = null;
            DefaultHubDecorationGhostPreview spriteGhost = null;
            DefaultHubDecorationThumbnailProvider thumb = null;
            HubDecorationEditorPanel panel = null;

            try
            {
                var cam = camGo.AddComponent<Camera>();
                cam.transform.position = new Vector3(0f, 2f, -10f);

                var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
                binding.ConfigureForScript(
                    "unity_reg_room",
                    new[] { "MainBase" },
                    zoneList: new[]
                    {
                        new HubRoomAnchorBinding.ZoneAuthoring
                        {
                            zoneId = "z1",
                            allowedTags = new[] { "furniture", "floor" },
                            orientation = HubZoneOrientation.FloorXZ,
                            boundsMin = new Vector3(-6f, 0f, -4f),
                            boundsMax = new Vector3(6f, 4f, 4f),
                            gridCellSize = 1f,
                            allowStacking = true
                        }
                    });

                defTable.ConfigureForScript("tbl", "桌", "furniture", new[] { "furniture" }, prefabTable,
                    mask: HubPlacementMask.Zone, providedSurface: "top", surfaceOffset: new Vector3(0f, 1.2f, 0f), surfaceBounds: new Vector3(2f, 1f, 2f));
                defTrophy.ConfigureForScript("trp", "杯", "small", new[] { "small" }, prefabTrophy,
                    mask: HubPlacementMask.AttachedSurface, requiredSurfaces: new[] { "top" });
                defSprite.ConfigureForScript("spr", "精灵", "floor", new[] { "floor" }, prefabSprite,
                    mask: HubPlacementMask.Zone);
                catalogAsset.SetDefinitionsForScript(new[] { defTable, defTrophy, defSprite });

                // I18 & I19: Async parent finishes -> stacked child automatically mounts; null handle/failure cleans up & retries!
                var deferredLoader = new DeferredAssetLoader();
                asyncSession = new HubDecorationSession(binding, catalogAsset, deferredLoader);
                var compAsync = new ResolvedHubComposition(
                    "unity_reg_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("p_tbl", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z1", "", "tbl", "", new HubLocalPose(new HubVec3(0f, 0f, 0f))),
                        new ResolvedDecorationEntry("p_trp", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "p_tbl", "trp", "", new HubLocalPose(new HubVec3(0f, 0f, 0f)))
                    },
                    Array.Empty<SuspendedPersonalEntry>());

                asyncSession.ApplyComposition(compAsync);
                Assert.That(deferredLoader.Pending.Count, Is.EqualTo(1), "Child must wait while async parent is pending.");

                // Simulate first load returning non-null handle with null Instance -> MUST release handle and register retry!
                var brokenHandle = new CountingHandle(null);
                deferredLoader.Pending[0].SetResult(brokenHandle);
                Assert.That(brokenHandle.ReleaseCount, Is.EqualTo(1), "Invalid handle with null Instance must be released.");
                Assert.That(asyncSession.FailedEntryKeys, Does.Contain("p_tbl"));

                // Retry via ReconcilePendingOrFailedMounts -> succeeds and automatically mounts waiting child!
                asyncSession.ReconcilePendingOrFailedMounts();
                Assert.That(deferredLoader.Pending.Count, Is.EqualTo(2));
                var tableGo = new GameObject("LoadedTable");
                deferredLoader.Pending[1].SetResult(new CountingHandle(tableGo));
                Assert.That(deferredLoader.Pending.Count, Is.EqualTo(3), "Completing async parent MUST auto-mount waiting stacked child!");
                var trophyGo = new GameObject("LoadedTrophy");
                deferredLoader.Pending[2].SetResult(new CountingHandle(trophyGo));
                Assert.That(asyncSession.MountedInstances.Count, Is.EqualTo(2));

                // I16: Selection highlighter preserves external MPB property AND refreshes Sprite color baseline on variant update!
                highlighter = new DefaultHubSelectionHighlighter();
                var meshObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var mr = meshObj.GetComponent<Renderer>();
                int customPropId = Shader.PropertyToID("_CustomUserFloat");
                var initBlock = new MaterialPropertyBlock();
                initBlock.SetFloat(customPropId, 7.5f);
                mr.SetPropertyBlock(initBlock);

                highlighter.HighlightTarget(meshObj, Color.green, isInvalidPreview: false);
                // Another system updates _CustomUserFloat while highlighted
                var midBlock = new MaterialPropertyBlock();
                mr.GetPropertyBlock(midBlock);
                midBlock.SetFloat(customPropId, 42.0f);
                mr.SetPropertyBlock(midBlock);
                highlighter.Clear();

                var finalBlock = new MaterialPropertyBlock();
                mr.GetPropertyBlock(finalBlock);
                Assert.That(finalBlock.GetFloat(customPropId), Is.EqualTo(42.0f).Within(0.01f), "Clear must preserve unrelated MPB properties updated during highlight.");
                UnityEngine.Object.DestroyImmediate(meshObj);

                var srObj = new GameObject("SpriteVariantTarget", typeof(SpriteRenderer));
                var sr = srObj.GetComponent<SpriteRenderer>();
                sr.color = Color.blue;
                highlighter.HighlightTarget(srObj, Color.green, isInvalidPreview: false);
                highlighter.PrepareForExternalVisualChange(srObj);
                sr.color = Color.yellow;
                highlighter.RefreshTargetBaseline(srObj);
                highlighter.Clear();
                Assert.That(sr.color, Is.EqualTo(Color.yellow), "Variant color changed during selection must NOT be overwritten on Clear.");
                UnityEngine.Object.DestroyImmediate(srObj);

                // I17: Sprite ghost preview turns red immediately on same target valid -> invalid
                spriteGhost = new DefaultHubDecorationGhostPreview(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance);
                spriteGhost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z1", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "spr", isValid: true);
                var ghostSr = roomGo.GetComponentInChildren<SpriteRenderer>(true);
                Assert.IsNotNull(ghostSr);
                Color validColor = ghostSr.color;
                spriteGhost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z1", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "spr", isValid: false);
                Assert.That(ghostSr.color.r, Is.GreaterThan(validColor.r + 0.3f), "Sprite ghost must switch to crimson red on invalid pose.");

                // I15: HoverDecoration reuses exact same Catalog Card Button instance without destroying it!
                var roomDesc = binding.BuildRoomDescriptor();
                var catalog = catalogAsset.BuildCatalog();
                var editSession = new HubEditSession(new[] { roomDesc }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());
                var vm = new HubDecorationEditorViewModel(roomDesc, editSession, catalog, UnlockAllDecorationOwnershipProvider.Instance);
                var theme = HubDecorationEditorTheme.CreateBottomDockPreset();
                theme.WorldCameraProvider = () => cam;
                thumb = new DefaultHubDecorationThumbnailProvider(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance, enableOffscreenRender: false);
                panel = HubDecorationEditorPanel.CreateRuntimeInstance(theme, ownsTheme: true);
                panel.Open(vm, binding, thumbnailProvider: thumb, ownsThumbnailProvider: false);
                var buttonsBefore = panel.GetComponentsInChildren<UnityEngine.UI.Button>(true);
                UnityEngine.UI.Button firstCardBefore = null;
                foreach (var b in buttonsBefore) { if (b.name.StartsWith("Card_")) { firstCardBefore = b; break; } }
                Assert.IsNotNull(firstCardBefore);
                panel.HoverDecoration("spr");
                Assert.IsTrue(firstCardBefore != null, "Hovering card must NOT destroy the existing Button GameObject.");
                panel.Close();

#if ZE_HUBDECOR_HAS_MULTIPLAYER
                // C01 & I33: GuestSession locks before first snapshot & rejects late snapshots after EndSession
                var guestAuth = new HubPresentationAuthorityController();
                var guestCoord = new HubMultiplayerSyncCoordinator(guestAuth);
                Assert.IsTrue(guestCoord.BeginGuestSession(stateEpoch: 9));
                Assert.IsTrue(guestAuth.IsReadOnly);
                var hostAuth = new HubPresentationAuthorityController();
                var hostCoord = new HubMultiplayerSyncCoordinator(hostAuth);
                var snap1 = new HubPresentationSnapshot(1, "host", "", false, Array.Empty<HubRoomSnapshot>());
                hostCoord.BeginHostSession(9, snap1);
                var snap2 = new HubPresentationSnapshot(1, "host", "christmas", true, Array.Empty<HubRoomSnapshot>());
                Assert.IsTrue(hostCoord.TryPublishHostUpdate(snap2));
                Assert.IsTrue(hostCoord.TryGetCachedHostWire(out uint cachedRev, out byte[] cachedWire));
                Assert.That(cachedRev, Is.EqualTo(2u));
                Assert.IsTrue(guestCoord.ReceiveRemoteSnapshot(9, cachedRev, cachedWire).Accepted);
                guestCoord.EndSession();
                Assert.IsFalse(guestAuth.IsReadOnly);
                Assert.IsFalse(guestCoord.ReceiveRemoteSnapshot(9, cachedRev, cachedWire).Accepted, "Late packet after EndSession must be rejected.");
#endif

#if ZE_HUBDECOR_HAS_FESTIVAL && ZE_HUBDECOR_HAS_FESTIVAL_PRESENTATION_CONTROL
                // I24: FestivalPresentationLeaseContributor suppresses FestivalMountPoint double-spawn & forces Host festival!
                var mpAnchor = new GameObject("MountPointAnchor");
                mpAnchor.transform.SetParent(roomGo.transform, false);
                var mp = mpAnchor.AddComponent<FestivalMountPoint>();
                var xmasTreePrefab = new GameObject("MpXmasTree");
                mp.SetEntriesForScript(new[]
                {
                    new FestivalMountPoint.MountEntry { festivalId = "christmas", directPrefab = xmasTreePrefab }
                }, customSlotId: "evergreen");

                var leaseContrib = new FestivalPresentationLeaseContributor(scopeToRoomHierarchy: true);
                var festComp = new ResolvedHubComposition(
                    "unity_reg_room", "", "christmas", true, HubFestivalOverlayMode.BlendWithPolicy,
                    Array.Empty<ResolvedDecorationEntry>(), Array.Empty<SuspendedPersonalEntry>(),
                    suppressedLegacyLayerIds: new[] { "evergreen" });
                leaseContrib.BeforeMount(new HubPresentationPreMountContext(binding, festComp, catalogAsset, HubAuthorityMode.LocalOwned, 1));
                Assert.IsTrue(FestivalPresentationControl.IsMountSlotSuppressed("evergreen", mpAnchor.transform));
                leaseContrib.Dispose();
                Assert.IsFalse(FestivalPresentationControl.IsMountSlotSuppressed("evergreen", mpAnchor.transform));
                UnityEngine.Object.DestroyImmediate(xmasTreePrefab);
#endif
            }
            finally
            {
                if (panel != null) UnityEngine.Object.DestroyImmediate(panel.gameObject);
                asyncSession?.Dispose();
                highlighter?.Dispose();
                spriteGhost?.Dispose();
                thumb?.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(camGo);
                UnityEngine.Object.DestroyImmediate(prefabTable);
                UnityEngine.Object.DestroyImmediate(prefabTrophy);
                UnityEngine.Object.DestroyImmediate(prefabSprite);
                UnityEngine.Object.DestroyImmediate(defTable);
                UnityEngine.Object.DestroyImmediate(defTrophy);
                UnityEngine.Object.DestroyImmediate(defSprite);
                UnityEngine.Object.DestroyImmediate(catalogAsset);
            }
        }

        private sealed class LegacyThreeMemberHighlighter : IHubSelectionHighlighter
        {
            public void HighlightTarget(GameObject mountedInstance, Color accentColor, bool isInvalidPreview) { }
            public void Clear() { }
            public void Tick(float unscaledDeltaTime) { }
            public void Dispose() { }
        }

        private sealed class RecordingVariantReceiver : MonoBehaviour, IHubDecorationVariantReceiver
        {
            public string LastVariant = string.Empty;
            public void ApplyHubDecorationVariant(string variantId) => LastVariant = variantId ?? string.Empty;
        }

        private sealed class ChildAnchorMarker : MonoBehaviour, IHubDecorationSurfaceAnchor
        {
            public Transform Anchor;
            public Transform SurfaceAnchorTransform => Anchor;
        }

        private sealed class SuppressionOrderContributor : IHubPresentationLifecycleContributor
        {
            public int LiveCountWhenEvergreenDroppedInBeforeMount = -1;
            public int LiveCountWhenEvergreenDroppedInApply = -1;
            private readonly HubDecorationSession _session;
            public SuppressionOrderContributor(HubDecorationSession session) => _session = session;

            public void BeforeMount(in HubPresentationPreMountContext context)
            {
                bool hasEvergreen = false;
                foreach (var id in context.Composition.SuppressedLegacyLayerIds)
                    if (string.Equals(id, "evergreen", StringComparison.OrdinalIgnoreCase)) hasEvergreen = true;
                if (!hasEvergreen)
                    LiveCountWhenEvergreenDroppedInBeforeMount = _session.MountedInstances.Count;
            }

            public void Apply(in HubPresentationApplyContext context)
            {
                bool hasEvergreen = false;
                foreach (var id in context.Composition.SuppressedLegacyLayerIds)
                    if (string.Equals(id, "evergreen", StringComparison.OrdinalIgnoreCase)) hasEvergreen = true;
                if (!hasEvergreen)
                    LiveCountWhenEvergreenDroppedInApply = _session.MountedInstances.Count;
            }

            public void AfterUnmountAll() { }
            public void Dispose() { }
        }

        [Test]
        public void AstraR2Regression_UnitySession_Highlighter_PanelReopen_AndMultiplayerHardening()
        {
            // R2-06: Legacy 3-member IHubSelectionHighlighter compiles cleanly
            IHubSelectionHighlighter legacyHl = new LegacyThreeMemberHighlighter();
            legacyHl.Dispose();

            var roomGo = new GameObject("R2UnityRoom");
            var rotAnchor = new GameObject("RotatedSlotAnchor");
            rotAnchor.transform.SetParent(roomGo.transform, false);
            rotAnchor.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);

            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript("r2_room", new[] { "Test" },
                slotList: new[]
                {
                    new HubRoomAnchorBinding.SlotAuthoring
                    {
                        slotId = "s_rot",
                        allowedTags = new[] { "floor" },
                        anchorTransform = rotAnchor.transform,
                        localOffset = new Vector3(1f, 0f, 0f),
                        spatialConflictGroup = "deck"
                    }
                },
                zoneList: new[]
                {
                    new HubRoomAnchorBinding.ZoneAuthoring
                    {
                        zoneId = "z1",
                        orientation = HubZoneOrientation.FloorXZ,
                        boundsMin = new Vector3(-4f, 0f, -4f),
                        boundsMax = new Vector3(4f, 0f, 4f),
                        gridCellSize = 1f,
                        allowedTags = new[] { "floor", "table" },
                        allowStacking = true,
                        spatialConflictGroup = "deck"
                    }
                });

            var prefabParent = new GameObject("ParentTablePrefab");
            prefabParent.AddComponent<RecordingVariantReceiver>();
            var parentSr = prefabParent.AddComponent<SpriteRenderer>();
            parentSr.color = Color.white;
            var anchorChild = new GameObject("SurfaceTopAnchor");
            anchorChild.transform.SetParent(prefabParent.transform, false);
            var anchorComp = prefabParent.AddComponent<ChildAnchorMarker>();
            anchorComp.Anchor = anchorChild.transform;

            var prefabChild = new GameObject("ChildCupPrefab");
            prefabChild.AddComponent<RecordingVariantReceiver>();
            var childSr = prefabChild.AddComponent<SpriteRenderer>();
            childSr.color = Color.cyan;

            var defParent = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defParent.ConfigureForScript("parent_tbl", "Parent", "f", new[] { "floor", "table" }, prefabParent, mask: HubPlacementMask.Zone, providedSurface: "top", surfaceBounds: new Vector3(2f, 1f, 2f), variants: new[] { "warm", "gold" });
            var defChild = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defChild.ConfigureForScript("child_cup", "Cup", "s", new[] { "small" }, prefabChild, mask: HubPlacementMask.AttachedSurface, requiredSurfaces: new[] { "top" }, variants: new[] { "frost", "warm" });

            var catalogAsset = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalogAsset.SetDefinitionsForScript(new[] { defParent, defChild });

            HubDecorationSession variantSession = null;
            HubDecorationSession cancelSession = null;
            HubDecorationSession suppressSession = null;
            DefaultHubSelectionHighlighter hl = null;
            HubDecorationEditorPanel panel = null;

            try
            {
                // R2-11: Rotated slot anchor localOffset=(1,0,0) rotated 90 deg Y maps to room (0,0,-1)
                var desc = binding.BuildRoomDescriptor();
                Assert.IsTrue(desc.TryGetSlot("s_rot", out var rotSlot));
                Assert.That(rotSlot.AnchorLocalPosition.X, Is.EqualTo(0f).Within(0.01f));
                Assert.That(rotSlot.AnchorLocalPosition.Z, Is.EqualTo(-1f).Within(0.01f));
                Assert.That(rotSlot.AnchorEulerAngles.Y, Is.EqualTo(90f).Within(0.1f));

                // R2-32: Parent variant update MUST NOT overwrite stacked child's independent variant!
                variantSession = new HubDecorationSession(binding, catalogAsset);
                var comp1 = new ResolvedHubComposition("r2_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("p_tbl", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z1", "", "parent_tbl", "warm", HubLocalPose.Identity),
                        new ResolvedDecorationEntry("p_cup", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "p_tbl", "child_cup", "frost", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                variantSession.ApplyComposition(comp1);
                var parentInst = variantSession.MountedInstances["p_tbl"];
                var childInst = variantSession.MountedInstances["p_cup"];
                Assert.That(parentInst.GetComponent<RecordingVariantReceiver>().LastVariant, Is.EqualTo("warm"));
                Assert.That(childInst.GetComponent<RecordingVariantReceiver>().LastVariant, Is.EqualTo("frost"));

                var comp2 = new ResolvedHubComposition("r2_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("p_tbl", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z1", "", "parent_tbl", "gold", HubLocalPose.Identity),
                        new ResolvedDecorationEntry("p_cup", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "p_tbl", "child_cup", "frost", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                variantSession.ApplyComposition(comp2);
                Assert.That(parentInst.GetComponent<RecordingVariantReceiver>().LastVariant, Is.EqualTo("gold"));
                Assert.That(childInst.GetComponent<RecordingVariantReceiver>().LastVariant, Is.EqualTo("frost"), "Child variant must remain frost after parent switches to gold.");

                // R2-32: Highlighting parent MUST NOT tint stacked child mounted inside parent's SurfaceAnchor!
                hl = new DefaultHubSelectionHighlighter();
                hl.HighlightTarget(parentInst, Color.green, isInvalidPreview: false);
                Assert.That(hl.HighlightedRendererCount, Is.EqualTo(1), "Parent highlight must stop at child PoseRoot boundary.");
                Assert.That(childInst.GetComponent<SpriteRenderer>().color, Is.EqualTo(Color.cyan), "Stacked child renderer color must remain untouched when parent is highlighted.");
                hl.Clear();

                // R2-16: Initial NO-MPB renderer preserves custom float added while highlighted + preserves Color.clear
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var r = cube.GetComponent<Renderer>();
                Assert.IsFalse(r.HasPropertyBlock());
                hl.HighlightTarget(cube, Color.green, isInvalidPreview: false);
                int propId = Shader.PropertyToID("_AddedDuringHighlight");
                var mb = new MaterialPropertyBlock();
                r.GetPropertyBlock(mb);
                mb.SetFloat(propId, 42f);
                r.SetPropertyBlock(mb);
                hl.Clear();
                var after = new MaterialPropertyBlock();
                r.GetPropertyBlock(after);
                Assert.That(after.GetFloat(propId), Is.EqualTo(42f).Within(0.01f), "Initial no-MPB renderer must preserve external properties added during selection.");

                // R2-16: Explicit transparent black (Color.clear) MPB color baseline is preserved verbatim
                var clearCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var clearRenderer = clearCube.GetComponent<Renderer>();
                int colorProp = clearRenderer.sharedMaterial != null && clearRenderer.sharedMaterial.HasProperty("_BaseColor")
                    ? Shader.PropertyToID("_BaseColor")
                    : Shader.PropertyToID("_Color");
                var clearBlock = new MaterialPropertyBlock();
                clearBlock.SetColor(colorProp, Color.clear);
                clearRenderer.SetPropertyBlock(clearBlock);
                hl.HighlightTarget(clearCube, Color.green, isInvalidPreview: false);
                hl.Clear();
                var afterClear = new MaterialPropertyBlock();
                clearRenderer.GetPropertyBlock(afterClear);
                Assert.That(afterClear.GetColor(colorProp), Is.EqualTo(Color.clear), "Transparent black Color.clear MPB baseline must not be treated as absent.");
                UnityEngine.Object.DestroyImmediate(clearCube);
                UnityEngine.Object.DestroyImmediate(cube);

                // R2-17: Externally SetCanceled() async mount registers as failed & retryable
                var deferred = new DeferredAssetLoader();
                cancelSession = new HubDecorationSession(binding, catalogAsset, deferred);
                var singleComp = new ResolvedHubComposition("r2_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[] { new ResolvedDecorationEntry("p_cancel", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z1", "", "parent_tbl", "warm", HubLocalPose.Identity) },
                    Array.Empty<SuspendedPersonalEntry>());
                cancelSession.ApplyComposition(singleComp);
                Assert.That(deferred.Pending.Count, Is.EqualTo(1));
                deferred.Pending[0].SetCanceled();
                Assert.That(cancelSession.FailedEntryKeys, Does.Contain("p_cancel"), "Externally canceled mount must register as failed/retryable.");
                cancelSession.ReconcilePendingOrFailedMounts();
                Assert.That(deferred.Pending.Count, Is.EqualTo(2), "Reconcile must retry externally canceled mount.");

                // R2-23: Transitioning out of suppression keeps suppression in BeforeMount while old unified prop is still alive, releasing only in Apply AFTER unmount!
                suppressSession = new HubDecorationSession(binding, catalogAsset);
                var orderContrib = new SuppressionOrderContributor(suppressSession);
                suppressSession.AddContributor(orderContrib);
                var compSuppressed = new ResolvedHubComposition("r2_room", "", "christmas", false, HubFestivalOverlayMode.BlendWithPolicy,
                    new[] { new ResolvedDecorationEntry("f_tree", HubEntrySourceLayer.Festival, HubPlacementKind.Zone, "z1", "", "parent_tbl", "warm", HubLocalPose.Identity) },
                    Array.Empty<SuspendedPersonalEntry>(),
                    suppressedLegacyLayerIds: new[] { "evergreen" });
                suppressSession.ApplyComposition(compSuppressed);
                var compCleared = new ResolvedHubComposition("r2_room", "", "", false, HubFestivalOverlayMode.Off,
                    Array.Empty<ResolvedDecorationEntry>(),
                    Array.Empty<SuspendedPersonalEntry>(),
                    suppressedLegacyLayerIds: Array.Empty<string>());
                suppressSession.ApplyComposition(compCleared);
                Assert.That(orderContrib.LiveCountWhenEvergreenDroppedInBeforeMount, Is.EqualTo(-1), "BeforeMount must hold union of old+new suppression while old unified props are alive.");
                Assert.That(orderContrib.LiveCountWhenEvergreenDroppedInApply, Is.EqualTo(0), "Suppression must release in Apply only after old unified props unmount.");

                // R2-15: Reopening panel with new thumbnail provider replaces disposed card sprites!
                var coreCatalog = catalogAsset.BuildCatalog();
                var editSession = new HubEditSession(new[] { desc }, coreCatalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());
                var vm = new HubDecorationEditorViewModel(desc, editSession, coreCatalog, UnlockAllDecorationOwnershipProvider.Instance);
                Assert.IsTrue(vm.SelectZoneById("z1"));
                panel = HubDecorationEditorPanel.CreateRuntimeInstance(HubDecorationEditorTheme.CreateBottomDockPreset(), ownsTheme: true);
                var thumb1 = new DefaultHubDecorationThumbnailProvider(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance, enableOffscreenRender: false);
                panel.Open(vm, binding, thumbnailProvider: thumb1, ownsThumbnailProvider: true);
                panel.Close(); // disposes thumb1 and destroys its generated sprites!
                var thumb2 = new DefaultHubDecorationThumbnailProvider(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance, enableOffscreenRender: false);
                panel.Open(vm, binding, thumbnailProvider: thumb2, ownsThumbnailProvider: true);
                var cardImages = panel.GetComponentsInChildren<UnityEngine.UI.Image>(true);
                int liveThumbCount = 0;
                foreach (var img in cardImages)
                {
                    if (img.name == "ThumbIcon")
                    {
                        Assert.IsTrue(img.sprite != null, "Reused card ThumbIcon must have a live non-destroyed Sprite after panel reopen.");
                        liveThumbCount++;
                    }
                }
                Assert.That(liveThumbCount, Is.GreaterThanOrEqualTo(1));

                // Layout-stability regression: TopFloatingBar & DockHeader must reuse pills/tabs in place
                // with zero duplicate children and zero horizontal drift across edits & festival mode toggles.
                var canvasRt = panel.CanvasRoot;
                canvasRt.sizeDelta = new Vector2(1920f, 1080f);
                var topBar = canvasRt.Find("BottomDockWorkbench/TopFloatingBar") as RectTransform;
                var titleRt = topBar?.Find("Title") as RectTransform;
                var loadRt = topBar?.Find("LoadMeter") as RectTransform;
                var zoneRow = topBar?.Find("ZoneRow") as RectTransform;
                var catRow = canvasRt.Find("BottomDockWorkbench/BottomVisualDock/DockHeader/DockCategoryRow") as RectTransform;
                var slotCaptionRt = canvasRt.Find("BottomDockWorkbench/BottomVisualDock/DockHeader/SlotCaption") as RectTransform;
                Assert.That(titleRt, Is.Not.Null);
                Assert.That(loadRt, Is.Not.Null);
                Assert.That(zoneRow, Is.Not.Null);
                Assert.That(catRow, Is.Not.Null);
                Assert.That(slotCaptionRt, Is.Not.Null);

                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(topBar);
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(catRow.parent as RectTransform);
                float baseTitleX = titleRt.anchoredPosition.x;
                float baseLoadX = loadRt.anchoredPosition.x;
                float baseCaptionX = slotCaptionRt.anchoredPosition.x;
                int baseZoneChildCount = zoneRow.childCount;
                int baseCatChildCount = catRow.childCount;
                GameObject firstZonePillGo = baseZoneChildCount > 0 ? zoneRow.GetChild(0).gameObject : null;
                GameObject firstCatTabGo = baseCatChildCount > 0 ? catRow.GetChild(0).gameObject : null;

                Assert.IsTrue(vm.PlaceInActiveTarget("parent_tbl").IsValid);
                vm.MoveSelectedByGridDelta(1, 0);
                vm.CycleFestivalOverlayMode();
                vm.CycleFestivalOverlayMode();
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(topBar);
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(catRow.parent as RectTransform);

                Assert.That(zoneRow.childCount, Is.EqualTo(baseZoneChildCount), "ZoneRow must not accumulate duplicate pills across edits.");
                Assert.That(catRow.childCount, Is.EqualTo(baseCatChildCount), "DockCategoryRow must not accumulate duplicate tabs across edits.");
                if (firstZonePillGo != null)
                    Assert.That(zoneRow.GetChild(0).gameObject, Is.SameAs(firstZonePillGo), "Unchanged ZoneRow pills must be updated in place without destroy/recreate.");
                if (firstCatTabGo != null)
                    Assert.That(catRow.GetChild(0).gameObject, Is.SameAs(firstCatTabGo), "Unchanged category tabs must be updated in place without destroy/recreate.");
                Assert.That(titleRt.anchoredPosition.x, Is.EqualTo(baseTitleX).Within(0.1f), "TopFloatingBar Title must not shift horizontally.");
                Assert.That(loadRt.anchoredPosition.x, Is.EqualTo(baseLoadX).Within(0.1f), "TopFloatingBar LoadMeter must not shift horizontally.");
                Assert.That(slotCaptionRt.anchoredPosition.x, Is.EqualTo(baseCaptionX).Within(0.1f), "DockHeader SlotCaption must not shift horizontally.");
                panel.Close();

#if ZE_HUBDECOR_HAS_MULTIPLAYER
                // R2-26 & R2-27: strict explicit guest session, idempotent BeginGuestSession revision fence, atomic TryBeginHostSession
                var strictAuth = new HubPresentationAuthorityController();
                var strictCoord = new HubMultiplayerSyncCoordinator(strictAuth, null, requireExplicitGuestSession: true);
                var hAuth = new HubPresentationAuthorityController();
                var hCoord = new HubMultiplayerSyncCoordinator(hAuth);
                var goodSnap = new HubPresentationSnapshot(12, "host", "", false, Array.Empty<HubRoomSnapshot>());
                Assert.IsTrue(hCoord.TryBeginHostSession(11, goodSnap, out _));
                Assert.IsTrue(hCoord.TryGetCachedHostWire(out uint r12, out byte[] w12));
                Assert.IsFalse(strictCoord.ReceiveRemoteSnapshot(11, r12, w12).Accepted, "Strict guest mode must reject unsolicited packets before BeginGuestSession.");
                Assert.IsTrue(strictCoord.BeginGuestSession(11));
                Assert.IsTrue(strictCoord.ReceiveRemoteSnapshot(11, r12, w12).Accepted);
                // Re-entering same epoch 11 MUST NOT wipe revision 12 fence
                Assert.IsTrue(strictCoord.BeginGuestSession(11));
                var staleRevSnap = new HubPresentationSnapshot(2, "host", "", false, Array.Empty<HubRoomSnapshot>());
                byte[] staleWire = HubPresentationSnapshotCodec.Encode(staleRevSnap);
                Assert.IsFalse(strictCoord.ReceiveRemoteSnapshot(11, 2, staleWire).Accepted, "Duplicate BeginGuestSession(11) must preserve revision 12 fence.");

                // Failed TryBeginHostSession preserves previous valid host wire
                var badSnap = new HubPresentationSnapshot(13, "host", "", false, new[]
                {
                    new HubRoomSnapshot("r2_room", "", new[] { new HubSnapshotEntry("k", HubPlacementKind.Zone, "", "", "parent_tbl", "", HubLocalPose.Identity, HubEntrySourceLayer.Personal) })
                });
                Assert.IsFalse(hCoord.TryBeginHostSession(12, badSnap, out _));
                Assert.That(hCoord.HostSessionEpoch, Is.EqualTo(11u), "Failed TryBeginHostSession must not corrupt prior active host session.");
                Assert.That(hCoord.HostPublishedRevision, Is.EqualTo(12u));
#endif

#if ZE_HUBDECOR_HAS_FESTIVAL && ZE_HUBDECOR_HAS_FESTIVAL_PRESENTATION_CONTROL
                // R2-20 & I20: LocalOwned Host whose FestivalRuntime.Current clears AFTER start stays Forced to EffectiveFestivalId!
                var hostLeaseContrib = new FestivalPresentationLeaseContributor(scopeToRoomHierarchy: true);
                try
                {
                    var hostFestComp = new ResolvedHubComposition("r2_room", "", "christmas", true, HubFestivalOverlayMode.BlendWithPolicy,
                        Array.Empty<ResolvedDecorationEntry>(), Array.Empty<SuspendedPersonalEntry>());
                    hostLeaseContrib.BeforeMount(new HubPresentationPreMountContext(binding, hostFestComp, catalogAsset, HubAuthorityMode.LocalOwned, 1));
                    var emptyLocalSnap = new FestivalSnapshot(new DateTime(2026, 6, 1), FestivalPreferenceMode.Auto, false, null, Array.Empty<FestivalActiveEntry>());
                    var resolved = FestivalPresentationControl.ResolveEffectiveSnapshot(emptyLocalSnap, roomGo.transform);
                    Assert.IsTrue(resolved.HasActiveFestival && resolved.PrimaryFestivalId == "christmas",
                        "Host with cleared local calendar must still drive generic Festival components via EffectiveFestivalId.");
                }
                finally
                {
                    hostLeaseContrib.Dispose();
                }

                // I19 & I28: FestivalHubLayerExtension resolves offline via HubRoomDescriptor AND rejects invalid AttachedSurface festival rules!
                var festExt = ScriptableObject.CreateInstance<FestivalHubLayerExtension>();
                try
                {
                    festExt.ConfigureForScript("christmas", new[]
                    {
                        new FestivalHubLayerExtension.FestivalDecorationRule
                        {
                            entryId = "bad_surface",
                            requiredRoomTag = "CatBar",
                            kind = HubPlacementKind.AttachedSurface,
                            targetId = "s_rot",
                            decorationId = "parent_tbl",
                            sourceLegacyLayerId = "should_not_suppress"
                        },
                        new FestivalHubLayerExtension.FestivalDecorationRule
                        {
                            entryId = "valid_slot",
                            requiredRoomTag = "CatBar",
                            kind = HubPlacementKind.Slot,
                            targetId = "s_rot",
                            decorationId = "parent_tbl",
                            sourceLegacyLayerId = "valid_legacy"
                        }
                    });
                    var offlineDesc = new HubRoomDescriptor("catbar", new[] { "CatBar" }, slots: new[] { new HubSlotDescriptor("s_rot", allowedTags: new[] { "floor" }) });
                    var extInput = festExt.BuildLayerInput("christmas", true, offlineDesc);
                    Assert.That(extInput.Entries.Count, Is.EqualTo(1));
                    Assert.That(extInput.Entries[0].EntryId, Is.EqualTo("valid_slot"));
                    Assert.That(extInput.SuppressedLegacyLayerIds, Does.Not.Contain("should_not_suppress"));
                    Assert.That(extInput.SuppressedLegacyLayerIds, Does.Contain("valid_legacy"));
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(festExt);
                }
#endif

                // I17: No-MPB renderer + external MPB float + sharedMaterial variant change during selection -> Deselect preserves BOTH external float AND new gold color!
                var matObj = new GameObject("NoMpbVariantTest");
                var mf = matObj.AddComponent<MeshFilter>();
                mf.sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
                var mr = matObj.AddComponent<MeshRenderer>();
                var testMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
                Color warmCol = new Color(0.95f, 0.55f, 0.2f, 1f);
                Color goldCol = new Color(1.0f, 0.88f, 0.22f, 1f);
                if (testMat.HasProperty("_BaseColor")) testMat.SetColor("_BaseColor", warmCol);
                if (testMat.HasProperty("_Color")) testMat.SetColor("_Color", warmCol);
                mr.sharedMaterial = testMat;
                Assert.IsFalse(mr.HasPropertyBlock());
                using (var hlVar = new DefaultHubSelectionHighlighter())
                {
                    hlVar.HighlightTarget(matObj, Color.cyan, false);
                    var extMpb = new MaterialPropertyBlock();
                    mr.GetPropertyBlock(extMpb);
                    extMpb.SetFloat("_CustomExtFloat", 42f);
                    mr.SetPropertyBlock(extMpb);

                    hlVar.PrepareForExternalVisualChange(matObj);
                    if (testMat.HasProperty("_BaseColor")) testMat.SetColor("_BaseColor", goldCol);
                    if (testMat.HasProperty("_Color")) testMat.SetColor("_Color", goldCol);
                    hlVar.RefreshTargetBaseline(matObj);
                    hlVar.Clear();

                    var finalMpb = new MaterialPropertyBlock();
                    mr.GetPropertyBlock(finalMpb);
                    Assert.That(finalMpb.GetFloat("_CustomExtFloat"), Is.EqualTo(42f).Within(0.001f), "External MPB float must survive deselect.");
                    if (testMat.HasProperty("_BaseColor"))
                    {
                        // I07 + I17: Per-material slot highlight clears cleanly without injecting a permanent _BaseColor override into renderer-level MPB,
                        // so sharedMaterial goldCol renders unshadowed AND external renderer-level floats survive intact!
                        Assert.IsFalse(finalMpb.HasColor("_BaseColor"), "No-MPB renderer must not acquire a permanent _BaseColor override in renderer-level MPB.");
                        var slot0Mpb = new MaterialPropertyBlock();
                        mr.GetPropertyBlock(slot0Mpb, 0);
                        Assert.IsTrue(slot0Mpb.isEmpty, "Per-material highlight slot block must be completely cleared on Clear().");
                        Assert.That(mr.sharedMaterial.GetColor("_BaseColor").g, Is.EqualTo(goldCol.g).Within(0.01f), "sharedMaterial color must remain goldCol.");
                    }
                }
                UnityEngine.Object.DestroyImmediate(matObj);
                UnityEngine.Object.DestroyImmediate(testMat);

                // I18: Throwing cancellation callback in HubDecorationSession must not break Dispose or contributor teardown!
                var throwLoader = new ThrowingCancelAssetLoader();
                var throwSession = new HubDecorationSession(binding, catalogAsset, throwLoader);
                var throwComp = new ResolvedHubComposition("r2_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[] { new ResolvedDecorationEntry("personal:t1", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "s_rot", "", "parent_tbl", "", HubLocalPose.Identity) },
                    Array.Empty<SuspendedPersonalEntry>());
                throwSession.ApplyComposition(throwComp, HubAuthorityMode.LocalOwned);
                Assert.DoesNotThrow(() => throwSession.Dispose());

#if ZE_HUBDECOR_HAS_MULTIPLAYER
                // C01 & I23: Coordinator rejects TryBeginHostSession while Guest active, and stale BeginGuestSession(10) leaves active epoch 11 untouched!
                var c01Auth = new HubPresentationAuthorityController();
                var c01Coord = new HubMultiplayerSyncCoordinator(c01Auth, requireExplicitGuestSession: true);
                Assert.IsTrue(c01Coord.BeginGuestSession(11u));
                var dummyHostSnap = new HubPresentationSnapshot(1u, "host", "", false, Array.Empty<HubRoomSnapshot>());
                Assert.IsFalse(c01Coord.TryBeginHostSession(11u, dummyHostSnap, out _), "TryBeginHostSession must refuse while Guest session is active.");
                Assert.IsTrue(c01Auth.IsReadOnly);
                Assert.IsFalse(c01Coord.BeginGuestSession(10u), "Older epoch 10 must be rejected without corrupting active epoch 11.");
                byte[] valid11Wire = HubPresentationSnapshotCodec.Encode(dummyHostSnap);
                Assert.IsTrue(c01Coord.ReceiveRemoteSnapshot(11u, 1u, valid11Wire).Accepted, "Active epoch 11 must still accept snapshots after rejected stale epoch 10.");
#endif
            }
            finally
            {
                if (panel != null) UnityEngine.Object.DestroyImmediate(panel.gameObject);
                variantSession?.Dispose();
                cancelSession?.Dispose();
                suppressSession?.Dispose();
                hl?.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(prefabParent);
                UnityEngine.Object.DestroyImmediate(prefabChild);
                UnityEngine.Object.DestroyImmediate(defParent);
                UnityEngine.Object.DestroyImmediate(defChild);
                UnityEngine.Object.DestroyImmediate(catalogAsset);
            }
        }

        private sealed class ThrowingCancelAssetLoader : IHubDecorationAssetLoader
        {
            public Task<IHubDecorationHandle> MountAsync(string assetKey, GameObject directPrefab, Transform parent, CancellationToken ct)
            {
                var tcs = new TaskCompletionSource<IHubDecorationHandle>();
                ct.Register(() => throw new InvalidOperationException("Simulated throwing cancel callback"));
                return tcs.Task;
            }
        }

        [Test]
        public void V2ElevationRegression_GuestToHostTransition_StationaryHighlighter_NoRetryThrash_AndSurfaceGhost()
        {
#if ZE_HUBDECOR_HAS_MULTIPLAYER
            // F1: Direct Guest(epoch 1) -> Host(epoch 2) atomic transition succeeds without ReadOnly deadlock,
            // while same/older epoch is strictly refused!
            var f1Auth = new HubPresentationAuthorityController();
            var f1Coord = new HubMultiplayerSyncCoordinator(f1Auth, requireExplicitGuestSession: true);
            Assert.IsTrue(f1Coord.BeginGuestSession(1u));
            Assert.IsTrue(f1Auth.IsReadOnly);

            var snapEpoch2 = new HubPresentationSnapshot(1u, "new_host", "", false, Array.Empty<HubRoomSnapshot>());
            Assert.IsFalse(f1Coord.TryTransitionToHostSession(1u, snapEpoch2, out _), "Same epoch must NOT transition Guest to Host.");
            Assert.IsTrue(f1Auth.IsReadOnly);

            Assert.IsTrue(f1Coord.TryTransitionToHostSession(2u, snapEpoch2, out string transErr), transErr);
            Assert.IsTrue(f1Coord.IsHostSessionActive);
            Assert.IsFalse(f1Coord.IsGuestViewingHost);
            Assert.That(f1Auth.Mode, Is.EqualTo(HubAuthorityMode.LocalOwned));
#endif

            var roomGo = new GameObject("V2ElevRoom");
            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript("v2_room", new[] { "Test" },
                zoneList: new[]
                {
                    new HubRoomAnchorBinding.ZoneAuthoring
                    {
                        zoneId = "deck",
                        orientation = HubZoneOrientation.FloorXZ,
                        boundsMin = new Vector3(-4f, 0f, -4f),
                        boundsMax = new Vector3(4f, 4f, 4f),
                        gridCellSize = 1f,
                        allowedTags = new[] { "floor", "table" },
                        allowStacking = true
                    }
                });

            var tablePrefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var cupPrefab = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var defTable = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defTable.ConfigureForScript("v2_tbl", "Table", "furniture", new[] { "floor", "table" }, tablePrefab,
                mask: HubPlacementMask.Zone, providedSurface: "top", surfaceOffset: new Vector3(0f, 1.25f, 0f), surfaceBounds: new Vector3(2f, 1f, 2f));
            var defCup = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defCup.ConfigureForScript("v2_cup", "Cup", "small", new[] { "small" }, cupPrefab,
                mask: HubPlacementMask.AttachedSurface, requiredSurfaces: new[] { "top" });
            var defBroken = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defBroken.ConfigureForScript("v2_missing", "Missing", "floor", new[] { "floor" }, null,
                mask: HubPlacementMask.Zone);
            var catalogAsset = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalogAsset.SetDefinitionsForScript(new[] { defTable, defCup, defBroken });

            HubDecorationSession session = null;
            DefaultHubSelectionHighlighter hl = null;
            DefaultHubDecorationGhostPreview ghost = null;
            try
            {
                // F2: Stationary selection highlighter Tick() performs ZERO additional mesh rebuilds!
                hl = new DefaultHubSelectionHighlighter();
                var stationaryCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                hl.HighlightTarget(stationaryCube, Color.green, false);
                int buildsAfterHighlight = hl.BoxMeshRebuildCount;
                Assert.That(buildsAfterHighlight, Is.EqualTo(1));
                for (int f = 0; f < 30; f++)
                    hl.Tick(0.016f);
                Assert.That(hl.BoxMeshRebuildCount, Is.EqualTo(buildsAfterHighlight), "Stationary Tick() must NOT rebuild bracket mesh every frame.");
                hl.Clear();
                UnityEngine.Object.DestroyImmediate(stationaryCube);

                // F9: Failed mount is NOT retried on unrelated ApplyComposition calls; only ReconcilePendingOrFailedMounts retries!
                int mountAttempts = 0;
                var countingLoader = new CallbackAssetLoader((key, prefab, parent) =>
                {
                    if (prefab == null)
                    {
                        mountAttempts++;
                        return Task.FromResult<IHubDecorationHandle>(null);
                    }
                    return DefaultPrefabHubDecorationAssetLoader.Instance.MountAsync(key, prefab, parent, CancellationToken.None);
                });
                session = new HubDecorationSession(binding, catalogAsset, countingLoader);
                var compWithMissing = new ResolvedHubComposition("v2_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:tbl1", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "deck", "", "v2_tbl", "", new HubLocalPose(new HubVec3(1f, 0f, 0f))),
                        new ResolvedDecorationEntry("personal:bad1", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "deck", "", "v2_missing", "", new HubLocalPose(new HubVec3(-1f, 0f, 0f)))
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compWithMissing);
                Assert.That(mountAttempts, Is.EqualTo(1));
                Assert.That(session.FailedEntryKeys, Does.Contain("personal:bad1"));

                // Apply an unrelated composition edit (move tbl1) -> bad1 must NOT thrash-retry!
                var compMoved = new ResolvedHubComposition("v2_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:tbl1", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "deck", "", "v2_tbl", "", new HubLocalPose(new HubVec3(2f, 0f, 0f))),
                        new ResolvedDecorationEntry("personal:bad1", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "deck", "", "v2_missing", "", new HubLocalPose(new HubVec3(-1f, 0f, 0f)))
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compMoved);
                Assert.That(mountAttempts, Is.EqualTo(1), "Unrelated ApplyComposition must NOT retry already-failed mounts (F9).");

                session.ReconcilePendingOrFailedMounts();
                Assert.That(mountAttempts, Is.EqualTo(2), "Explicit ReconcilePendingOrFailedMounts must retry failed mounts.");

                // F4: AttachedSurface mount resolution + ShowGhostOnTransform mounts ghost directly on parent's surface!
                Assert.IsTrue(session.TryResolveAttachedSurfaceMount("tbl1", out Transform surfParent, out Vector3 surfOffset));
                Assert.IsNotNull(surfParent);
                Assert.That(surfOffset.y, Is.EqualTo(1.25f).Within(0.01f));

                ghost = new DefaultHubDecorationGhostPreview(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance);
                ghost.ShowGhostOnTransform(surfParent, surfOffset, "tbl1", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "v2_cup", isValid: true);
                Assert.IsTrue(ghost.IsShowing);
                Assert.IsNotNull(ghost.PivotTransform);
                Assert.That(ghost.PivotTransform.position.x, Is.EqualTo(2f).Within(0.05f), "Surface ghost must inherit live parent X=2 position.");
                Assert.That(ghost.PivotTransform.position.y, Is.GreaterThan(1.2f), "Surface ghost must sit atop parent tabletop surface offset.");
                ghost.Hide();
            }
            finally
            {
                ghost?.Dispose();
                hl?.Dispose();
                session?.Dispose();
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(tablePrefab);
                UnityEngine.Object.DestroyImmediate(cupPrefab);
                UnityEngine.Object.DestroyImmediate(defTable);
                UnityEngine.Object.DestroyImmediate(defCup);
                UnityEngine.Object.DestroyImmediate(defBroken);
                UnityEngine.Object.DestroyImmediate(catalogAsset);
            }
        }

        private sealed class CallbackAssetLoader : IHubDecorationAssetLoader
        {
            private readonly Func<string, GameObject, Transform, Task<IHubDecorationHandle>> _fn;
            public CallbackAssetLoader(Func<string, GameObject, Transform, Task<IHubDecorationHandle>> fn) => _fn = fn;
            public Task<IHubDecorationHandle> MountAsync(string assetKey, GameObject directPrefab, Transform parent, CancellationToken ct) =>
                _fn(assetKey, directPrefab, parent);
        }

        private sealed class FakeSurfaceAnchorComponent : MonoBehaviour, IHubDecorationSurfaceAnchor
        {
            public Transform AnchorTransform;
            public Transform SurfaceAnchorTransform => AnchorTransform;
        }

        private sealed class SpyTargetCameraController : IHubDecorationTargetCameraController
        {
            public int FocusSlotCount;
            public int FocusOverviewCount;
            public int FocusWorldPosCount;
            public Vector3 LastWorldPos;
            public void OnEnterEditMode(IHubRoomBinding roomBinding, HubRoomDescriptor room) { }
            public void FocusSlot(IHubRoomBinding roomBinding, HubEditorSlotSummary slot) => FocusSlotCount++;
            public void FocusOverview(IHubRoomBinding roomBinding, HubRoomDescriptor room) => FocusOverviewCount++;
            public void FocusWorldPosition(IHubRoomBinding roomBinding, Vector3 worldPosition) { FocusWorldPosCount++; LastWorldPos = worldPosition; }
            public void Tick(float unscaledDeltaTime) { }
            public void OnExitEditMode() { }
            public void Dispose() { }
        }

        [Test]
        public void V2Round2AuditRegression_UnitySurfaceAnchorRetryMpbThumbUrpGhostOpenAndNarrowViewport()
        {
            var roomGo = new GameObject("R2AuditRoom");
            var camGo = new GameObject("R2AuditCam");
            var cam = camGo.AddComponent<Camera>();
            cam.transform.position = new Vector3(0f, 3f, -12f);

            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript(
                "r2_audit_room",
                new[] { "MainBase" },
                slotList: new[]
                {
                    new HubRoomAnchorBinding.SlotAuthoring { slotId = "s_fallback", displayName = "Fallback", localOffset = new Vector3(-10f, 0f, 0f), allowedTags = new[] { "floor" } }
                },
                trackList: new[]
                {
                    new HubRoomAnchorBinding.TrackAuthoring { trackId = "t_main", displayName = "MainTrack", startLocal = new Vector3(2f, 0f, 1f), endLocal = new Vector3(12f, 0f, 1f), allowedTags = new[] { "floor" } }
                },
                zoneList: new[]
                {
                    new HubRoomAnchorBinding.ZoneAuthoring { zoneId = "z_deck", displayName = "Deck", orientation = HubZoneOrientation.FloorXZ, boundsMin = new Vector3(-6f, 0f, -4f), boundsMax = new Vector3(6f, 4f, 4f), gridCellSize = 1f, allowedTags = new[] { "floor", "table" }, allowStacking = true },
                    new HubRoomAnchorBinding.ZoneAuthoring { zoneId = "z_wall", displayName = "Wall", orientation = HubZoneOrientation.WallXY, boundsMin = new Vector3(-6f, 1f, 3f), boundsMax = new Vector3(6f, 5f, 3.2f), gridCellSize = 1f, allowedTags = new[] { "wall" } }
                });

            // Parent prefab with explicit IHubDecorationSurfaceAnchor child
            var parentPrefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            parentPrefab.AddComponent<FakeVariantReceiver>();
            var anchorChild = new GameObject("TabletopAnchor");
            anchorChild.transform.SetParent(parentPrefab.transform, false);
            anchorChild.transform.localPosition = new Vector3(0f, 1.4f, 0.25f);
            var anchorComp = parentPrefab.AddComponent<FakeSurfaceAnchorComponent>();
            anchorComp.AnchorTransform = anchorChild.transform;

            var childPrefab = GameObject.CreatePrimitive(PrimitiveType.Sphere);

            var defParent = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defParent.ConfigureForScript("r2_tbl", "Table", "furniture", new[] { "floor", "table" }, parentPrefab,
                mask: HubPlacementMask.Zone | HubPlacementMask.Track | HubPlacementMask.Slot,
                variants: new[] { "warm", "frost" },
                providedSurface: "top", surfaceOffset: new Vector3(0f, 1.4f, 0f), surfaceBounds: new Vector3(2f, 1f, 2f));
            var defChild = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
#if ZE_HUBDECOR_HAS_RENDER_URP
            var influenceExt = ScriptableObject.CreateInstance<HubSurfaceInfluenceExtension>();
            influenceExt.contactAO = 0.5f;
            influenceExt.coverageRemoval = 0.8f;
            defChild.ConfigureForScript("r2_cup", "Cup", "small", new[] { "small" }, childPrefab,
                mask: HubPlacementMask.AttachedSurface, requiredSurfaces: new[] { "top" },
                extensionAssets: new ScriptableObject[] { influenceExt });
#else
            defChild.ConfigureForScript("r2_cup", "Cup", "small", new[] { "small" }, childPrefab,
                mask: HubPlacementMask.AttachedSurface, requiredSurfaces: new[] { "top" });
#endif
            var catalogAsset = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalogAsset.SetDefinitionsForScript(new[] { defParent, defChild });

            HubDecorationSession session = null;
            DefaultHubSelectionHighlighter hl = null;
            DefaultHubDecorationThumbnailProvider thumb = null;
            DefaultHubDecorationGhostPreview ghost = null;
            HubDecorationEditorPanel panel = null;
            Material unshadowedMat = null;
            Material multiMat0 = null;
            Material multiMat1 = null;
            GameObject multiPrefab = null;
            GameObject cleanCube = null;
            try
            {
                // 1. I05 + M09: Parent with IHubDecorationSurfaceAnchor uses LogicalSurfaceAnchor under PoseRoot
                //    AND clearing variant "warm" -> "" notifies IHubDecorationVariantReceiver!
                session = new HubDecorationSession(binding, catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance);
                var comp1 = new ResolvedHubComposition("r2_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:p1", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z_deck", "", "r2_tbl", "warm", new HubLocalPose(new HubVec3(1f, 0f, 0f))),
                        new ResolvedDecorationEntry("personal:c1", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:p1", "r2_cup", "", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(comp1);
                var p1Go = session.MountedInstances["personal:p1"];
                var c1Go = session.MountedInstances["personal:c1"];
                Assert.That(p1Go.GetComponent<FakeVariantReceiver>().LastVariant, Is.EqualTo("warm"));
                Assert.IsFalse(c1Go.transform.IsChildOf(p1Go.transform), "AttachedSurface child PoseRoot must live under LogicalSurfaceAnchor (under PoseRoot), NOT inside parent instance/MotionPivot (I05).");
                Assert.That(c1Go.transform.position.y, Is.EqualTo(1.4f).Within(0.02f));
                Assert.That(c1Go.transform.position.z, Is.EqualTo(0.25f).Within(0.02f));

                // Update parent to X=4 AND reset variant back to "" (M09)
                var comp2 = new ResolvedHubComposition("r2_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:p1", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z_deck", "", "r2_tbl", "", new HubLocalPose(new HubVec3(4f, 0f, 0f))),
                        new ResolvedDecorationEntry("personal:c1", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:p1", "r2_cup", "", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(comp2);
                Assert.That(p1Go.GetComponent<FakeVariantReceiver>().LastVariant, Is.EqualTo(string.Empty), "Clearing variant to empty string must notify IHubDecorationVariantReceiver (M09).");
                Assert.That(c1Go.transform.position.x, Is.EqualTo(4f).Within(0.02f), "Child LogicalSurfaceAnchor must snap immediately to parent's new X=4 logical position.");

#if ZE_HUBDECOR_HAS_RENDER_URP
                // M05 + R-6: HubUrpSurfaceInfluenceContributor collects exact logical child emitter at X=4 AND AfterUnmountAll + Dispose publishes null at most ONCE!
                int nullPublishCount = 0;
                int nonNullPublishCount = 0;
                Vector2 lastEmitterPos = Vector2.zero;
                var urpContrib = new HubUrpSurfaceInfluenceContributor(emitters =>
                {
                    if (emitters == null || emitters.Count == 0)
                        nullPublishCount++;
                    else
                    {
                        nonNullPublishCount++;
                        lastEmitterPos = emitters[0].positionXZ;
                    }
                });
                session.AddContributor(urpContrib);
                session.ApplyComposition(comp2, HubAuthorityMode.LocalOwned, presentationSourceKey: "urp_check");
                Assert.That(nonNullPublishCount, Is.EqualTo(1));
                Assert.That(lastEmitterPos.x, Is.EqualTo(4f).Within(0.02f), "URP emitter must reflect child's logical settled X=4 position.");
                urpContrib.AfterUnmountAll();
                urpContrib.AfterUnmountAll();
                urpContrib.Dispose();
                Assert.That(nullPublishCount, Is.EqualTo(1), "Idempotent ClearPublished must fire null publish at most once across AfterUnmountAll + Dispose (M05).");
#endif

                // 2. I06: Failed mount due to bad Slot TargetId auto-retries when TargetId is fixed on the same InstanceKey + DecorationId!
                var compBadTarget = new ResolvedHubComposition("r2_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:p_fix", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "nonexistent_slot", "", "r2_tbl", "", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compBadTarget);
                Assert.That(session.FailedEntryKeys, Does.Contain("personal:p_fix"));
                var compFixedTarget = new ResolvedHubComposition("r2_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:p_fix", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "s_fallback", "", "r2_tbl", "", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compFixedTarget);
                Assert.IsTrue(session.MountedInstances.ContainsKey("personal:p_fix"), "Fixing TargetId on same InstanceKey+DecorationId must clear failure signature and auto-retry (I06).");

                // 3. I07: No-MPB renderer Highlight -> Clear leaves HasPropertyBlock() == false so subsequent sharedMaterial edits are unshadowed!
                cleanCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var cleanMr = cleanCube.GetComponent<MeshRenderer>();
                unshadowedMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
                if (unshadowedMat.HasProperty("_BaseColor")) unshadowedMat.SetColor("_BaseColor", Color.red);
                cleanMr.sharedMaterial = unshadowedMat;
                Assert.IsFalse(cleanMr.HasPropertyBlock());
                hl = new DefaultHubSelectionHighlighter();
                hl.HighlightTarget(cleanCube, Color.cyan, false);
                hl.Clear();
                Assert.IsFalse(cleanMr.HasPropertyBlock(), "No-MPB renderer must return to HasPropertyBlock()==false after Clear() so sharedMaterial edits are never shadowed (I07).");
                var cleanSlot0 = new MaterialPropertyBlock();
                cleanMr.GetPropertyBlock(cleanSlot0, 0);
                Assert.IsTrue(cleanSlot0.isEmpty);

                // 4. I08 + R-1 + F12: Serialized async thumbnail queue prevents concurrent mounts into shared _studioStageRoot
                //    even under GraphicsDeviceType.Null via CaptureOverrideForTests!
                var deferredThumbLoader = new DeferredAssetLoader();
                var stubTex = new Texture2D(4, 4);
                var stubSprite = Sprite.Create(stubTex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
                try
                {
                    thumb = new DefaultHubDecorationThumbnailProvider(catalogAsset, deferredThumbLoader, enableOffscreenRender: true, allowEditModeOffscreen: true)
                    {
                        CaptureOverrideForTests = (_, _) => stubSprite
                    };
                    thumb.GetThumbnail("r2_tbl");
                    thumb.GetThumbnail("r2_cup");
                    Assert.That(deferredThumbLoader.Pending.Count, Is.EqualTo(1), "Async thumbnail capture must serialize strictly 1 mount at a time to prevent photobombing (I08).");
                    var firstThumbGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    var firstHandle = new CountingHandle(firstThumbGo);
                    deferredThumbLoader.Pending[0].SetResult(firstHandle);
                    Assert.That(firstHandle.ReleaseCount, Is.EqualTo(1), "First thumbnail handle must be released immediately after capture.");
                    Assert.That(deferredThumbLoader.Pending.Count, Is.EqualTo(2), "Second queued thumbnail should begin mounting only after first capture finishes.");
                    deferredThumbLoader.Pending[1].SetCanceled();
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(stubSprite);
                    UnityEngine.Object.DestroyImmediate(stubTex);
                }

                // 5. M06 + M07: Ghost recovers after failed load AND clears per-material indexed MPBs!
                bool failNextGhost = true;
                multiPrefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
                multiMat0 = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
                multiMat1 = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
                var multiMr = multiPrefab.GetComponent<MeshRenderer>();
                multiMr.sharedMaterials = new[] { multiMat0, multiMat1 };
                var multiSlotMpb = new MaterialPropertyBlock();
                multiSlotMpb.SetFloat("_TestSlotKey", 9f);
                multiMr.SetPropertyBlock(multiSlotMpb, 1);
                var defMulti = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
                defMulti.ConfigureForScript("r2_multi", "Multi", "furniture", new[] { "floor" }, multiPrefab, mask: HubPlacementMask.Zone);
                catalogAsset.SetDefinitionsForScript(new[] { defParent, defChild, defMulti });
                var flakyLoader = new CallbackAssetLoader((key, prefab, parent) =>
                {
                    if (failNextGhost)
                    {
                        failNextGhost = false;
                        return Task.FromResult<IHubDecorationHandle>(null);
                    }
                    var t = DefaultPrefabHubDecorationAssetLoader.Instance.MountAsync(key, prefab, parent, CancellationToken.None);
                    // Simulate a prop Awake() / pooled instance applying a per-material indexed MPB on slot 1 (M07)
                    if (t.IsCompletedSuccessfully && t.Result?.Instance != null)
                    {
                        var instMr = t.Result.Instance.GetComponentInChildren<MeshRenderer>();
                        if (instMr != null)
                            instMr.SetPropertyBlock(multiSlotMpb, 1);
                    }
                    return t;
                });
                ghost = new DefaultHubDecorationGhostPreview(catalogAsset, flakyLoader);
                ghost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z_deck", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "r2_multi", isValid: true);
                Assert.IsFalse(ghost.IsShowing, "Null ghost handle must cleanly reset active ghost state (M06).");
                ghost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z_deck", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "r2_multi", isValid: true);
                Assert.IsTrue(ghost.IsShowing, "Subsequent ghost hover must recover cleanly after prior failed load (M06).");
                var ghostMr = ghost.PivotTransform.GetComponentInChildren<MeshRenderer>();
                Assert.IsNotNull(ghostMr);
                var ghostSlot1 = new MaterialPropertyBlock();
                ghostMr.GetPropertyBlock(ghostSlot1, 1);
                Assert.IsTrue(ghostSlot1.isEmpty, "Ghost must clear per-material indexed MPBs on all submeshes (M07).");
                UnityEngine.Object.DestroyImmediate(defMulti);

                // 6. M08 + I09 + M15: Unambiguous Open(vm, binding, null) + OpenWithServices + Track camera FocusWorldPosition + 4:3 CommitPill fit!
                var coreCatalog = catalogAsset.BuildCatalog();
                var roomDesc = binding.BuildRoomDescriptor();
                var editSession = new HubEditSession(new[] { roomDesc }, coreCatalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());
                var presets = new[]
                {
                    new HubEditorPresetSlot("p1", "温馨"),
                    new HubEditorPresetSlot("p2", "冰霜"),
                    new HubEditorPresetSlot("p3", "清爽")
                };
                var vm = new HubDecorationEditorViewModel(roomDesc, editSession, coreCatalog, UnlockAllDecorationOwnershipProvider.Instance, presetSlots: presets);
                var spyCam = new SpyTargetCameraController();
                panel = HubDecorationEditorPanel.CreateRuntimeInstance(HubDecorationEditorTheme.CreateBottomDockPreset(), ownsTheme: true);
                // M08: legacy 3-arg null compiles with zero ambiguity
                panel.Open(vm, binding, null);
                panel.Close();
                // Services entry with Track camera controller (I09)
                panel.OpenWithServices(vm, binding, new HubDecorationEditorServices
                {
                    CameraController = spyCam,
                    OwnsCameraController = false,
                    WorldCameraProvider = () => cam
                });
                int slotFocusBefore = spyCam.FocusSlotCount;
                Assert.IsTrue(vm.SelectTrackById("t_main"));
                Assert.That(spyCam.FocusWorldPosCount, Is.GreaterThanOrEqualTo(1), "Selecting Track must focus track world position via IHubDecorationTargetCameraController (I09).");
                Assert.That(spyCam.FocusSlotCount, Is.EqualTo(slotFocusBefore), "Selecting Track must NOT falsely focus an unrelated Slot.");

                // M15: Narrow 4:3 (1024x768 -> scaled 1663x1247) TopFloatingBar must keep CommitPill completely inside TopFloatingBar!
                panel.CanvasRoot.sizeDelta = new Vector2(1663f, 1247f);
                var topBar = panel.CanvasRoot.Find("BottomDockWorkbench/TopFloatingBar") as RectTransform;
                var commitPill = topBar?.Find("CommitPill") as RectTransform;
                Assert.IsNotNull(topBar);
                Assert.IsNotNull(commitPill);
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(topBar);
                var barCorners = new Vector3[4];
                var commitCorners = new Vector3[4];
                topBar.GetWorldCorners(barCorners);
                commitPill.GetWorldCorners(commitCorners);
                Assert.That(commitCorners[2].x, Is.LessThanOrEqualTo(barCorners[2].x + 0.5f),
                    "CommitPill right edge must stay completely inside TopFloatingBar at 4:3 viewport (M15).");
                panel.Close();
            }
            finally
            {
                if (panel != null) UnityEngine.Object.DestroyImmediate(panel.gameObject);
                ghost?.Dispose();
                thumb?.Dispose();
                hl?.Dispose();
                session?.Dispose();
                if (cleanCube != null) UnityEngine.Object.DestroyImmediate(cleanCube);
                if (multiPrefab != null) UnityEngine.Object.DestroyImmediate(multiPrefab);
                if (unshadowedMat != null) UnityEngine.Object.DestroyImmediate(unshadowedMat);
                if (multiMat0 != null) UnityEngine.Object.DestroyImmediate(multiMat0);
                if (multiMat1 != null) UnityEngine.Object.DestroyImmediate(multiMat1);
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(camGo);
                UnityEngine.Object.DestroyImmediate(parentPrefab);
                UnityEngine.Object.DestroyImmediate(childPrefab);
                UnityEngine.Object.DestroyImmediate(defParent);
                UnityEngine.Object.DestroyImmediate(defChild);
#if ZE_HUBDECOR_HAS_RENDER_URP
                UnityEngine.Object.DestroyImmediate(influenceExt);
#endif
                UnityEngine.Object.DestroyImmediate(catalogAsset);
            }
        }

        private sealed class SyncCancelOnTokenLoader : IHubDecorationAssetLoader
        {
            private readonly bool _returnNullInsteadOfCancel;
            public int MountCalls { get; private set; }
            public SyncCancelOnTokenLoader(bool returnNullInsteadOfCancel) => _returnNullInsteadOfCancel = returnNullInsteadOfCancel;

            public Task<IHubDecorationHandle> MountAsync(string assetKey, GameObject directPrefab, Transform parent, CancellationToken ct)
            {
                MountCalls++;
                var tcs = new TaskCompletionSource<IHubDecorationHandle>();
                ct.Register(() =>
                {
                    if (_returnNullInsteadOfCancel)
                        tcs.TrySetResult(null);
                    else
                        tcs.TrySetCanceled();
                });
                return tcs.Task;
            }
        }

        private sealed class ThrowingCancelAndReleaseLoader : IHubDecorationAssetLoader
        {
            private readonly bool _throwOnCancel;
            private readonly bool _throwOnRelease;
            public ThrowingCancelAndReleaseLoader(bool throwOnCancel, bool throwOnRelease)
            {
                _throwOnCancel = throwOnCancel;
                _throwOnRelease = throwOnRelease;
            }

            private sealed class ThrowingHandle : IHubDecorationHandle
            {
                public GameObject Instance { get; }
                private readonly bool _throwOnRelease;
                public ThrowingHandle(GameObject go, bool throwOnRelease) { Instance = go; _throwOnRelease = throwOnRelease; }
                public void Release()
                {
                    if (Instance != null) UnityEngine.Object.DestroyImmediate(Instance);
                    if (_throwOnRelease) throw new InvalidOperationException("Simulated handle release error");
                }
            }

            public Task<IHubDecorationHandle> MountAsync(string assetKey, GameObject directPrefab, Transform parent, CancellationToken ct)
            {
                if (_throwOnCancel)
                {
                    var tcs = new TaskCompletionSource<IHubDecorationHandle>();
                    ct.Register(() => throw new InvalidOperationException("Simulated cancel callback error"));
                    return tcs.Task;
                }
                var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.transform.SetParent(parent, false);
                return Task.FromResult<IHubDecorationHandle>(new ThrowingHandle(go, _throwOnRelease));
            }
        }

        [Test]
        public void V2Round3AuditRegression_GhostSyncCancel_ScaledSurfaceAnchor_MissingParentRetry_EccentricRotateFollow_TrackInitVerticalFocus_AndAuxShader()
        {
            var roomGo = new GameObject("R3AuditRoom");
            var camGo = new GameObject("R3AuditCam");
            var cam = camGo.AddComponent<Camera>();
            cam.transform.position = new Vector3(0f, 3f, -12f);

            var binding = roomGo.AddComponent<HubRoomAnchorBinding>();
            binding.ConfigureForScript(
                "r3_audit_room",
                new[] { "MainBase" },
                zoneList: new[]
                {
                    new HubRoomAnchorBinding.ZoneAuthoring { zoneId = "z_deck", displayName = "Deck", orientation = HubZoneOrientation.FloorXZ, boundsMin = new Vector3(-8f, 0f, -6f), boundsMax = new Vector3(8f, 4f, 6f), gridCellSize = 1f, allowedTags = new[] { "floor", "table" }, allowStacking = true }
                });

            // Prefab 1: Eccentric anchor (0, 1.4, 0.25) with unit scale for F06 rotation follow
            var parentEccentricPrefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var eccentricAnchorGo = new GameObject("EccentricAnchor");
            eccentricAnchorGo.transform.SetParent(parentEccentricPrefab.transform, false);
            eccentricAnchorGo.transform.localPosition = new Vector3(0f, 1.4f, 0.25f);
            parentEccentricPrefab.AddComponent<FakeSurfaceAnchorComponent>().AnchorTransform = eccentricAnchorGo.transform;

            // Prefab 2: Scaled surface anchor (localScale = 2,2,2) for F07 static anchor scale preservation
            var parentScaledPrefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var scaledAnchorGo = new GameObject("ScaledAnchor");
            scaledAnchorGo.transform.SetParent(parentScaledPrefab.transform, false);
            scaledAnchorGo.transform.localPosition = new Vector3(0f, 1.0f, 0f);
            scaledAnchorGo.transform.localScale = new Vector3(2f, 2f, 2f);
            parentScaledPrefab.AddComponent<FakeSurfaceAnchorComponent>().AnchorTransform = scaledAnchorGo.transform;

            // Child prefab also provides a surface for 2-level nesting (grandchild on child on parent!)
            var childPrefab = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            var childTopGo = new GameObject("ChildTopAnchor");
            childTopGo.transform.SetParent(childPrefab.transform, false);
            childTopGo.transform.localPosition = new Vector3(0f, 0.5f, 0.15f);
            childPrefab.AddComponent<FakeSurfaceAnchorComponent>().AnchorTransform = childTopGo.transform;

            var grandChildPrefab = GameObject.CreatePrimitive(PrimitiveType.Cylinder);

            var defEcc = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defEcc.ConfigureForScript("r3_ecc", "EccTable", "furniture", new[] { "floor", "table" }, parentEccentricPrefab,
                mask: HubPlacementMask.Zone | HubPlacementMask.Track,
                providedSurface: "top", surfaceOffset: new Vector3(0f, 1.4f, 0f), surfaceBounds: new Vector3(2f, 1f, 2f));
            var defScaled = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defScaled.ConfigureForScript("r3_scaled", "ScaledTable", "furniture", new[] { "floor", "table" }, parentScaledPrefab,
                mask: HubPlacementMask.Zone,
                providedSurface: "top", surfaceOffset: new Vector3(0f, 1.0f, 0f), surfaceBounds: new Vector3(2f, 1f, 2f));
            var defChild = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defChild.ConfigureForScript("r3_child", "ChildLamp", "small", new[] { "small" }, childPrefab,
                mask: HubPlacementMask.AttachedSurface, requiredSurfaces: new[] { "top" },
                providedSurface: "mini_top", surfaceOffset: new Vector3(0f, 0.5f, 0f), surfaceBounds: new Vector3(1f, 0.5f, 1f));
            var defGrand = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defGrand.ConfigureForScript("r3_grand", "GrandGem", "small", new[] { "small" }, grandChildPrefab,
                mask: HubPlacementMask.AttachedSurface, requiredSurfaces: new[] { "mini_top" });

            var catalogAsset = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalogAsset.SetDefinitionsForScript(new[] { defEcc, defScaled, defChild, defGrand });

            HubDecorationSession session = null;
            GameObject trackRoomGo = null;
            GameObject vertRoomGo = null;
            HubDecorationEditorPanel panel = null;
            try
            {
                // 1. F01: Ghost preview handles synchronous TrySetCanceled() AND synchronous TrySetResult(null)
                //    inside CancellationToken.Register on Hide(), Dispose(), and hover target switch with ZERO NRE!
                for (int mode = 0; mode < 2; mode++)
                {
                    bool returnNull = mode == 1;
                    var syncCancelLoader = new SyncCancelOnTokenLoader(returnNull);
                    var ghost = new DefaultHubDecorationGhostPreview(catalogAsset, syncCancelLoader);
                    try
                    {
                        // Target switch cancels in-flight load synchronously
                        ghost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z_deck", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "r3_ecc", isValid: true);
                        Assert.DoesNotThrow(() =>
                            ghost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z_deck", new HubLocalPose(new HubVec3(1f, 0f, 0f)), HubZoneOrientation.FloorXZ, "r3_scaled", isValid: true),
                            $"Hover switch must not throw NRE on synchronous {(returnNull ? "TrySetResult(null)" : "TrySetCanceled()")} (F01).");
                        // Hide cancels in-flight load synchronously
                        Assert.DoesNotThrow(() => ghost.Hide(),
                            $"Hide() must not throw NRE on synchronous {(returnNull ? "TrySetResult(null)" : "TrySetCanceled()")} (F01).");
                        Assert.IsFalse(ghost.IsShowing);
                        // Re-hover then Dispose cancels in-flight load synchronously
                        ghost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z_deck", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "r3_ecc", isValid: true);
                        Assert.DoesNotThrow(() => ghost.Dispose(),
                            $"Dispose() must not throw NRE on synchronous {(returnNull ? "TrySetResult(null)" : "TrySetCanceled()")} (F01).");
                    }
                    finally
                    {
                        ghost.Dispose();
                    }
                }

                // 1b. R3-M08: Throwing cancellation callback OR throwing handle.Release() must still destroy
                //     the Ghost pivot cleanly without throwing out of Hide()/Dispose()!
                {
                    UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
                    var throwingCancelGhost = new DefaultHubDecorationGhostPreview(catalogAsset, new ThrowingCancelAndReleaseLoader(throwOnCancel: true, throwOnRelease: false));
                    var throwingReleaseGhost = new DefaultHubDecorationGhostPreview(catalogAsset, new ThrowingCancelAndReleaseLoader(throwOnCancel: false, throwOnRelease: true));
                    try
                    {
                        throwingCancelGhost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z_deck", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "r3_ecc", isValid: true);
                        Transform pivotBeforeCancel = throwingCancelGhost.PivotTransform;
                        Assert.IsNotNull(pivotBeforeCancel);
                        Assert.DoesNotThrow(() => throwingCancelGhost.Dispose());
                        Assert.IsTrue(pivotBeforeCancel == null, "Ghost pivot must be destroyed even when cancel callback throws (R3-M08).");

                        throwingReleaseGhost.ShowGhostAtPose(binding, HubPlacementKind.Zone, "z_deck", HubLocalPose.Identity, HubZoneOrientation.FloorXZ, "r3_ecc", isValid: true);
                        Transform pivotBeforeRelease = throwingReleaseGhost.PivotTransform;
                        Assert.IsNotNull(pivotBeforeRelease);
                        Assert.DoesNotThrow(() => throwingReleaseGhost.Hide());
                        Assert.IsTrue(pivotBeforeRelease == null, "Ghost pivot must be destroyed even when handle.Release() throws (R3-M08).");
                    }
                    finally
                    {
                        throwingCancelGhost.Dispose();
                        throwingReleaseGhost.Dispose();
                        UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false;
                    }
                }

                // 2. F06: Eccentric AttachedSurface child + grandchild ride parent's visual MotionPivot
                //    with 0.000m error on EVERY mid-Slerp frame during combined translation + 90-deg rotation!
                session = new HubDecorationSession(binding, catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance)
                {
                    ForceVisualMotionForTests = true
                };
                var compStart = new ResolvedHubComposition("r3_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:p_ecc", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z_deck", "", "r3_ecc", "", new HubLocalPose(new HubVec3(0f, 0f, 0f))),
                        new ResolvedDecorationEntry("personal:c_ecc", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:p_ecc", "r3_child", "", HubLocalPose.Identity),
                        new ResolvedDecorationEntry("personal:g_ecc", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:c_ecc", "r3_grand", "", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compStart);

                var pMotion = session.GetMotionDriverForTests("personal:p_ecc");
                var cMotion = session.GetMotionDriverForTests("personal:c_ecc");
                var gMotion = session.GetMotionDriverForTests("personal:g_ecc");
                Assert.IsNotNull(pMotion);
                Assert.IsNotNull(cMotion);
                Assert.IsNotNull(gMotion);
                pMotion.SnapImmediate();
                cMotion.SnapImmediate();
                gMotion.SnapImmediate();

                // Simultaneously translate parent (+2, 0, +1) AND rotate yaw 90 deg!
                var compMoved = new ResolvedHubComposition("r3_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:p_ecc", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z_deck", "", "r3_ecc", "", new HubLocalPose(new HubVec3(2f, 0f, 1f), new HubVec3(0f, 90f, 0f), HubVec3.One, false)),
                        new ResolvedDecorationEntry("personal:c_ecc", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:p_ecc", "r3_child", "", HubLocalPose.Identity),
                        new ResolvedDecorationEntry("personal:g_ecc", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:c_ecc", "r3_grand", "", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compMoved);

                Transform parentVisAnchor = session.MountedInstances["personal:p_ecc"].transform.Find("EccentricAnchor");
                Transform childVisAnchor = session.MountedInstances["personal:c_ecc"].transform.Find("ChildTopAnchor");
                Transform childVisRoot = session.MountedInstances["personal:c_ecc"].transform;
                Transform grandVisRoot = session.MountedInstances["personal:g_ecc"].transform;
                Assert.IsNotNull(parentVisAnchor);
                Assert.IsNotNull(childVisAnchor);

                // Step frame-by-frame across the entire Slerp/glide arc (NOT just settled state!)
                for (int step = 0; step < 12; step++)
                {
                    pMotion.StepForTests(0.016f);
                    cMotion.StepForTests(0.016f);
                    gMotion.StepForTests(0.016f);
                    float childErr = Vector3.Distance(childVisRoot.position, parentVisAnchor.position);
                    float grandErr = Vector3.Distance(grandVisRoot.position, childVisAnchor.position);
                    Assert.That(childErr, Is.LessThan(0.002f), $"Mid-rotation frame {step}: child visual drifted from parent eccentric anchor by {childErr:F4}m (F06).");
                    Assert.That(grandErr, Is.LessThan(0.002f), $"Mid-rotation frame {step}: grandchild visual drifted from child eccentric anchor by {grandErr:F4}m (F06).");
                }
                // Logical PoseRoot stayed snapped to final pose (2.25, 1.4, 1.0) even while visual glided
                Assert.IsTrue(session.TryGetLogicalPoseTransform("personal:c_ecc", out Transform childLogicalRoot));
                Assert.That(Vector3.Distance(childLogicalRoot.position, new Vector3(2.25f, 1.4f, 1.0f)), Is.LessThan(0.002f));

                // 3. F07: Scaled IHubDecorationSurfaceAnchor (localScale=2) preserves static relative scale on LogicalSurfaceAnchor
                var compScaled = new ResolvedHubComposition("r3_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:p_sc", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z_deck", "", "r3_scaled", "", HubLocalPose.Identity),
                        new ResolvedDecorationEntry("personal:c_sc", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:p_sc", "r3_child", "", new HubLocalPose(new HubVec3(0.4f, 0f, 0f)))
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compScaled);
                Assert.IsTrue(session.TryGetLogicalPoseTransform("personal:c_sc", out Transform scaledChildPose));
                Assert.That(scaledChildPose.position.x, Is.EqualTo(0.8f).Within(0.005f), "LogicalSurfaceAnchor must preserve static surface anchor scale (0.4 * 2 = 0.8, F07).");

                // 4. F08: Failed orphan AttachedSurface child auto-retries when same ParentInstanceKey later appears
                //    (while unrelated failed entries stay debounced!)
                var compOrphan = new ResolvedHubComposition("r3_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:c_orphan", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:p_later", "r3_child", "", HubLocalPose.Identity),
                        new ResolvedDecorationEntry("personal:bad_unrelated", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "missing_slot", "", "r3_ecc", "", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compOrphan);
                Assert.That(session.FailedEntryKeys, Does.Contain("personal:c_orphan"));
                Assert.That(session.FailedEntryKeys, Does.Contain("personal:bad_unrelated"));
                int mountsBeforeParentReturn = session.MountCallCount;

                // Supply p_later alongside the EXACT same c_orphan entry (even listed child-first!)
                var compRecovered = new ResolvedHubComposition("r3_audit_room", "", "", false, HubFestivalOverlayMode.Off,
                    new[]
                    {
                        new ResolvedDecorationEntry("personal:c_orphan", HubEntrySourceLayer.Personal, HubPlacementKind.AttachedSurface, "", "personal:p_later", "r3_child", "", HubLocalPose.Identity),
                        new ResolvedDecorationEntry("personal:p_later", HubEntrySourceLayer.Personal, HubPlacementKind.Zone, "z_deck", "", "r3_ecc", "", new HubLocalPose(new HubVec3(-2f, 0f, 0f))),
                        new ResolvedDecorationEntry("personal:bad_unrelated", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "missing_slot", "", "r3_ecc", "", HubLocalPose.Identity)
                    },
                    Array.Empty<SuspendedPersonalEntry>());
                session.ApplyComposition(compRecovered);
                Assert.IsTrue(session.MountedInstances.ContainsKey("personal:p_later"));
                Assert.IsTrue(session.MountedInstances.ContainsKey("personal:c_orphan"), "Previously failed orphan child must auto-mount once same ParentInstanceKey appears (F08).");
                Assert.That(session.FailedEntryKeys, Does.Contain("personal:bad_unrelated"), "Unrelated failed entry must remain debounced.");
                Assert.That(session.MountCallCount, Is.EqualTo(mountsBeforeParentReturn + 2), "Only recovered parent + child should mount.");

                // 5. F09: Track-only room opens with exact track midpoint focus (NOT world origin) AND vertical Y-track updates focus!
                var coreCatalog = catalogAsset.BuildCatalog();
                trackRoomGo = new GameObject("R3TrackOnlyRoom");
                var trackBinding = trackRoomGo.AddComponent<HubRoomAnchorBinding>();
                trackBinding.ConfigureForScript("r3_track_only", new[] { "MainBase" },
                    trackList: new[]
                    {
                        new HubRoomAnchorBinding.TrackAuthoring { trackId = "t_horiz", displayName = "HorizTrack", startLocal = new Vector3(2f, 0f, 1f), endLocal = new Vector3(12f, 0f, 1f), snapStep = 1f, allowedTags = new[] { "floor" } }
                    });
                var trackDesc = trackBinding.BuildRoomDescriptor();
                var trackEdit = new HubEditSession(new[] { trackDesc }, coreCatalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());
                var trackVm = new HubDecorationEditorViewModel(trackDesc, trackEdit, coreCatalog, UnlockAllDecorationOwnershipProvider.Instance);
                var spyCam = new SpyTargetCameraController();
                panel = HubDecorationEditorPanel.CreateRuntimeInstance(HubDecorationEditorTheme.CreateBottomDockPreset(), ownsTheme: true);
                panel.OpenWithServices(trackVm, trackBinding, new HubDecorationEditorServices
                {
                    CameraController = spyCam,
                    OwnsCameraController = false,
                    WorldCameraProvider = () => cam
                });
                Assert.That(spyCam.FocusWorldPosCount, Is.GreaterThanOrEqualTo(1));
                Assert.That(Vector3.Distance(spyCam.LastWorldPos, new Vector3(7f, 0f, 1f)), Is.LessThan(0.05f),
                    "Track-only room initial camera focus must land on track midpoint (7,0,1), not (0,0,0) (F09).");
                panel.Close();

                vertRoomGo = new GameObject("R3VertTrackRoom");
                var vertBinding = vertRoomGo.AddComponent<HubRoomAnchorBinding>();
                vertBinding.ConfigureForScript("r3_vert_track", new[] { "MainBase" },
                    trackList: new[]
                    {
                        new HubRoomAnchorBinding.TrackAuthoring { trackId = "t_vert", displayName = "VertTrack", startLocal = new Vector3(2f, 0f, 1f), endLocal = new Vector3(2f, 6f, 1f), snapStep = 1f, allowedTags = new[] { "floor" } }
                    });
                var vertDesc = vertBinding.BuildRoomDescriptor();
                var vertEdit = new HubEditSession(new[] { vertDesc }, coreCatalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());
                var vertVm = new HubDecorationEditorViewModel(vertDesc, vertEdit, coreCatalog, UnlockAllDecorationOwnershipProvider.Instance);
                var vertSpyCam = new SpyTargetCameraController();
                panel.OpenWithServices(vertVm, vertBinding, new HubDecorationEditorServices
                {
                    CameraController = vertSpyCam,
                    OwnsCameraController = false,
                    WorldCameraProvider = () => cam
                });
                int vertCountBefore = vertSpyCam.FocusWorldPosCount;
                float vertYBefore = vertSpyCam.LastWorldPos.y;
                Assert.IsTrue(vertVm.MoveSelectedByGridDelta(1, 0).IsValid, "Moving along vertical Y-only track should advance track cursor.");
                Assert.That(vertSpyCam.FocusWorldPosCount, Is.GreaterThan(vertCountBefore), "Vertical Y-only track move must update camera focusKey (F09).");
                Assert.That(vertSpyCam.LastWorldPos.y, Is.GreaterThan(vertYBefore + 0.5f));
                panel.Close();

                // 6. F11: HubPlacementGrid analytic shader supports _VertexColorMode for auxiliary vertex-colored meshes
                Shader gridShader = Resources.Load<Shader>("ZeroEngine/HubDecoration/HubPlacementGrid")
                                    ?? Shader.Find("ZeroEngine/HubDecoration/PlacementGrid");
                Assert.IsNotNull(gridShader);
                var gridMat = new Material(gridShader);
                try
                {
                    Assert.IsTrue(gridMat.HasProperty("_VertexColorMode"), "HubPlacementGrid shader must expose _VertexColorMode for standalone aux mesh rendering (F11).");
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(gridMat);
                }
            }
            finally
            {
                if (panel != null) UnityEngine.Object.DestroyImmediate(panel.gameObject);
                session?.Dispose();
                if (trackRoomGo != null) UnityEngine.Object.DestroyImmediate(trackRoomGo);
                if (vertRoomGo != null) UnityEngine.Object.DestroyImmediate(vertRoomGo);
                UnityEngine.Object.DestroyImmediate(roomGo);
                UnityEngine.Object.DestroyImmediate(camGo);
                UnityEngine.Object.DestroyImmediate(parentEccentricPrefab);
                UnityEngine.Object.DestroyImmediate(parentScaledPrefab);
                UnityEngine.Object.DestroyImmediate(childPrefab);
                UnityEngine.Object.DestroyImmediate(grandChildPrefab);
                UnityEngine.Object.DestroyImmediate(defEcc);
                UnityEngine.Object.DestroyImmediate(defScaled);
                UnityEngine.Object.DestroyImmediate(defChild);
                UnityEngine.Object.DestroyImmediate(defGrand);
                UnityEngine.Object.DestroyImmediate(catalogAsset);
            }
        }

        [Test]
        public void OffscreenThumbnailGpuCapture_ProducesRealSpriteWhenGraphicsDeviceAvailable()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Skipping hardware GPU offscreen thumbnail capture under GraphicsDeviceType.Null (F12).");

            var prefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var emptyPrefab = new GameObject("NoRendererFallbackCube");
            var def = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            def.ConfigureForScript("gpu_thumb_cube", "Cube", "furniture", new[] { "floor" }, prefab, mask: HubPlacementMask.Zone);
            var defFallback = ScriptableObject.CreateInstance<HubDecorationDefinitionAsset>();
            defFallback.ConfigureForScript("gpu_thumb_empty", "Empty", "furniture", new[] { "floor" }, emptyPrefab, mask: HubPlacementMask.Zone);
            var catalogAsset = ScriptableObject.CreateInstance<HubDecorationCatalogAsset>();
            catalogAsset.SetDefinitionsForScript(new[] { def, defFallback });
            DefaultHubDecorationThumbnailProvider thumb = null;
            try
            {
                thumb = new DefaultHubDecorationThumbnailProvider(catalogAsset, DefaultPrefabHubDecorationAssetLoader.Instance, enableOffscreenRender: true, allowEditModeOffscreen: true);
                Sprite realCaptured = thumb.GetThumbnail("gpu_thumb_cube");
                Assert.IsNotNull(realCaptured);
                // R3-M07: Real studio RenderTexture capture is strictly 144x144 (procedural fallback is 96x96).
                Assert.That(realCaptured.texture.width, Is.EqualTo(144), "GPU thumbnail test must verify actual 144x144 studio capture, not 96x96 procedural fallback (R3-M07).");
                Assert.That(realCaptured.texture.height, Is.EqualTo(144));
                Assert.That(realCaptured.name, Does.Not.Contain("Fallback"));

                // Counter-example: renderer-less prefab MUST fall back to 96x96 procedural silhouette
                Sprite fallbackSprite = thumb.GetThumbnail("gpu_thumb_empty");
                Assert.IsNotNull(fallbackSprite);
                Assert.That(fallbackSprite.texture.width, Is.EqualTo(96));
            }
            finally
            {
                thumb?.Dispose();
                UnityEngine.Object.DestroyImmediate(prefab);
                UnityEngine.Object.DestroyImmediate(emptyPrefab);
                UnityEngine.Object.DestroyImmediate(def);
                UnityEngine.Object.DestroyImmediate(defFallback);
                UnityEngine.Object.DestroyImmediate(catalogAsset);
            }
        }
#endif
    }
}
