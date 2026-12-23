using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.HubDecoration;

namespace ZeroEngine.HubDecoration.Tests
{
    public sealed class HubDecorationCoreTests
    {
        private static (HubRoomDescriptor room, HubDecorationCatalog catalog) CreateSampleSetup()
        {
            var room = new HubRoomDescriptor(
                roomBindingId: "baseship_main",
                roomTags: new[] { "MainBase" },
                defaultBaseThemeId: "default_ship",
                maxPlacementCount: 16,
                maxComplexityBudget: 20,
                slots: new[]
                {
                    new HubSlotDescriptor(
                        "hero_center",
                        allowedTags: new[] { "hero", "floor" },
                        anchorLocalPosition: new HubVec3(0f, 0f, 3f),
                        offsetMin: new HubVec3(-0.5f, 0f, -0.5f),
                        offsetMax: new HubVec3(0.5f, 0f, 0.5f),
                        rotationMode: HubRotationMode.Locked,
                        allowFlipX: true,
                        festivalPolicy: HubSlotFestivalPolicy.FestivalOverridesPersonal),
                    new HubSlotDescriptor(
                        "trophy_pedestal",
                        allowedTags: new[] { "trophy", "small" },
                        anchorLocalPosition: new HubVec3(5f, 0f, 2f),
                        festivalPolicy: HubSlotFestivalPolicy.PersonalOverridesFestival,
                        defaultDecorationId: "default_plaque"),
                    new HubSlotDescriptor(
                        "wall_banner_a",
                        allowedTags: new[] { "wall" },
                        exclusiveGroup: "banner_pair",
                        anchorLocalPosition: new HubVec3(-4f, 2f, 4f),
                        festivalPolicy: HubSlotFestivalPolicy.Coexist),
                    new HubSlotDescriptor(
                        "wall_banner_b",
                        allowedTags: new[] { "wall" },
                        exclusiveGroup: "banner_pair",
                        anchorLocalPosition: new HubVec3(-2f, 2f, 4f),
                        festivalPolicy: HubSlotFestivalPolicy.Coexist),
                },
                tracks: new[]
                {
                    new HubTrackDescriptor(
                        "corridor_rail",
                        new HubVec3(-10f, 0f, 2.5f),
                        new HubVec3(10f, 0f, 2.5f),
                        allowedTags: new[] { "floor", "lamp" },
                        snapStep: 1.0f,
                        allowFlipX: true)
                },
                zones: new[]
                {
                    new HubZoneDescriptor(
                        "lounge_grid",
                        new HubBounds3(new HubVec3(0f, 0f, 0f), new HubVec3(10f, 4f, 10f)),
                        HubZoneOrientation.FloorXZ,
                        allowedTags: new[] { "furniture", "floor" },
                        gridCellSize: 1.0f,
                        rotationMode: HubRotationMode.Step90Yaw,
                        allowFlipX: false,
                        allowStacking: true)
                });

            var catalog = new HubDecorationCatalog(new[]
            {
                new DecorationSpec("star_lantern", "星灯台", "lighting", new[] { "hero", "floor", "lamp" },
                    HubPlacementMask.Slot | HubPlacementMask.Track | HubPlacementMask.Zone,
                    footprintSize: new HubVec3(1.5f, 2f, 1.5f), maxPerRoom: 3, complexityCost: 2,
                    supportedVariants: new[] { "warm", "frost" }),
                new DecorationSpec("boss_trophy", "首通奖杯", "trophy", new[] { "trophy", "small" },
                    HubPlacementMask.Slot | HubPlacementMask.AttachedSurface,
                    footprintSize: new HubVec3(0.6f, 0.8f, 0.6f), requiredSurfaceTags: new[] { "table_top" },
                    maxGlobal: 1, complexityCost: 1),
                new DecorationSpec("blood_banner", "血影战旗", "wall", new[] { "wall" },
                    HubPlacementMask.Slot, footprintSize: new HubVec3(1f, 2f, 0.2f), complexityCost: 1),
                new DecorationSpec("oak_table", "展示桌", "furniture", new[] { "furniture" },
                    HubPlacementMask.Zone, footprintSize: new HubVec3(2f, 1f, 2f),
                    providedSurfaceTag: "table_top",
                    surfaceLocalOffset: new HubVec3(0f, 1f, 0f),
                    surfaceBoundsSize: new HubVec3(2f, 1.5f, 2f),
                    complexityCost: 3, allowFlipX: false),
                new DecorationSpec("default_plaque", "默认铭牌", "trophy", new[] { "trophy" },
                    HubPlacementMask.Slot, complexityCost: 1),
                new DecorationSpec("xmas_tree", "圣诞树", "festival", new[] { "hero" },
                    HubPlacementMask.Slot, footprintSize: new HubVec3(3f, 5f, 3f), complexityCost: 4)
            });

            return (room, catalog);
        }

        [Test]
        public void EditSession_SupportsSlotTrackZoneAndSurfaceStacking_WithCollisionAndStockChecks()
        {
            var (room, catalog) = CreateSampleSetup();
            var stock = new DictionaryDecorationOwnershipProvider();
            stock.SetCount("star_lantern", 2);
            stock.SetCount("boss_trophy", 1);
            stock.SetInfinite("blood_banner");
            stock.SetInfinite("oak_table");

            var store = new InMemoryHubLayoutStore();
            var session = new HubEditSession(new[] { room }, catalog, stock, store, new HubLayoutDocument());

            // 1. Place on Slot + verify exclusive group conflict
            var r1 = session.TryPlace("baseship_main", HubPlacementKind.Slot, "wall_banner_a", "blood_banner", HubLocalPose.Identity, out var bannerA);
            Assert.IsTrue(r1.IsValid, r1.Detail);
            var rConflict = session.TryPlace("baseship_main", HubPlacementKind.Slot, "wall_banner_b", "blood_banner", HubLocalPose.Identity, out _);
            Assert.IsFalse(rConflict.IsValid);
            Assert.That(rConflict.Reason, Is.EqualTo(PlacementFailureReason.ExclusiveGroupConflict));

            // 2. Track snap + 1D interval collision + finite stock accounting
            var rTrack1 = session.TryPlace("baseship_main", HubPlacementKind.Track, "corridor_rail", "star_lantern", new HubLocalPose(new HubVec3(-4.2f, 0f, 2.5f)), out var t1);
            Assert.IsTrue(rTrack1.IsValid, rTrack1.Detail);
            Assert.That(t1.LocalPose.Position.X, Is.EqualTo(-4f).Within(0.01f), "Track should snap to 1.0 step.");

            var rTrackCollide = session.TryPlace("baseship_main", HubPlacementKind.Track, "corridor_rail", "star_lantern", new HubLocalPose(new HubVec3(-3.2f, 0f, 2.5f)), out _);
            Assert.IsFalse(rTrackCollide.IsValid);
            Assert.That(rTrackCollide.Reason, Is.EqualTo(PlacementFailureReason.FootprintCollision));

            var rTrack2 = session.TryPlace("baseship_main", HubPlacementKind.Track, "corridor_rail", "star_lantern", new HubLocalPose(new HubVec3(2f, 0f, 2.5f)), out _);
            Assert.IsTrue(rTrack2.IsValid, rTrack2.Detail);

            // 3rd lantern exceeds owned count = 2
            var rStock = session.TryPlace("baseship_main", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity, out _);
            Assert.IsFalse(rStock.IsValid);
            Assert.That(rStock.Reason, Is.EqualTo(PlacementFailureReason.InsufficientStock));

            // 3. Zone grid placement + parent-child surface stacking + cascade remove
            var rTable = session.TryPlace("baseship_main", HubPlacementKind.Zone, "lounge_grid", "oak_table",
                new HubLocalPose(new HubVec3(4.1f, 0f, 4.9f), new HubVec3(0f, 90f, 0f), HubVec3.One), out var table);
            Assert.IsTrue(rTable.IsValid, rTable.Detail);
            Assert.That(table.LocalPose.Position.X, Is.EqualTo(4f).Within(0.01f));
            Assert.That(table.LocalPose.Position.Z, Is.EqualTo(5f).Within(0.01f));

            // Non-90 degree rotation rejected on Step90Yaw zone
            var rBadRot = session.TryPlace("baseship_main", HubPlacementKind.Zone, "lounge_grid", "oak_table",
                new HubLocalPose(new HubVec3(8f, 0f, 8f), new HubVec3(0f, 33f, 0f), HubVec3.One), out _);
            Assert.IsFalse(rBadRot.IsValid);
            Assert.That(rBadRot.Reason, Is.EqualTo(PlacementFailureReason.RotationNotAllowed));

            // Stack trophy on top of oak_table
            var rChild = session.TryPlace("baseship_main", HubPlacementKind.AttachedSurface, string.Empty, "boss_trophy",
                new HubLocalPose(new HubVec3(0.2f, 0f, 0.1f)), out var trophy, parentPlacementId: table.PlacementId);
            Assert.IsTrue(rChild.IsValid, rChild.Detail);

            // BlockIfHasChildren prevents removing parent
            var rBlockRemove = session.TryRemove("baseship_main", table.PlacementId, HubParentRemovePolicy.BlockIfHasChildren);
            Assert.IsFalse(rBlockRemove.IsValid);
            Assert.That(rBlockRemove.Reason, Is.EqualTo(PlacementFailureReason.ParentHasChildren));

            // Cascade remove removes both parent and stacked child, then Undo restores both atomically!
            var rCascade = session.TryRemove("baseship_main", table.PlacementId, HubParentRemovePolicy.CascadeRemoveChildren);
            Assert.IsTrue(rCascade.IsValid);
            Assert.IsNull(session.WorkingDocument.Rooms["baseship_main"].FindByPlacementId(trophy.PlacementId));

            Assert.IsTrue(session.Undo());
            Assert.IsNotNull(session.WorkingDocument.Rooms["baseship_main"].FindByPlacementId(table.PlacementId));
            Assert.IsNotNull(session.WorkingDocument.Rooms["baseship_main"].FindByPlacementId(trophy.PlacementId));

            // Commit bumps revision and writes once
            var commit = session.TryCommit(out var committed);
            Assert.IsTrue(commit.IsValid);
            Assert.That(committed.Revision, Is.EqualTo(2u));
            Assert.That(store.SaveCount, Is.EqualTo(1));
        }

        [Test]
        public void LayerComposer_EnforcesSlotPolicies_ExclusionVolumes_AndPreservesPersonalSave()
        {
            var (room, catalog) = CreateSampleSetup();
            var doc = new HubLayoutDocument();
            var session = new HubEditSession(new[] { room }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, doc);

            // Personal items in:
            // - hero_center (FestivalOverridesPersonal)
            // - trophy_pedestal (PersonalOverridesFestival)
            // - wall_banner_a (Coexist)
            // - oak_table in lounge_grid + stacked boss_trophy (to test exclusion volume cascade!)
            Assert.IsTrue(session.TryPlace("baseship_main", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity, out var pHero).IsValid);
            Assert.IsTrue(session.TryPlace("baseship_main", HubPlacementKind.Slot, "trophy_pedestal", "boss_trophy", HubLocalPose.Identity, out var pTrophy).IsValid);
            Assert.IsTrue(session.TryPlace("baseship_main", HubPlacementKind.Slot, "wall_banner_a", "blood_banner", HubLocalPose.Identity, out var pBanner).IsValid);
            Assert.IsTrue(session.TryPlace("baseship_main", HubPlacementKind.Zone, "lounge_grid", "oak_table", new HubLocalPose(new HubVec3(5f, 0f, 5f)), out var pTable).IsValid);

            var festival = new HubFestivalLayerInput(
                festivalId: "christmas",
                isPeakDay: true,
                themeId: "christmas_theme",
                entries: new[]
                {
                    new HubFestivalDecorationEntry("tree", HubPlacementKind.Slot, "hero_center", "xmas_tree", HubLocalPose.Identity),
                    new HubFestivalDecorationEntry("fest_plaque", HubPlacementKind.Slot, "trophy_pedestal", "default_plaque", HubLocalPose.Identity)
                },
                exclusionVolumes: new[]
                {
                    new HubFestivalExclusionVolume("lounge_tree_zone", HubBounds3.FromCenterAndSize(new HubVec3(5f, 1f, 5f), new HubVec3(3f, 3f, 3f)))
                });

            var personalRoom = session.WorkingDocument.Rooms["baseship_main"];

            // 1. BlendWithPolicy
            var blended = HubLayerComposer.Compose(room, personalRoom, festival, HubFestivalOverlayMode.BlendWithPolicy, catalog);
            Assert.That(blended.EffectiveFestivalId, Is.EqualTo("christmas"));
            Assert.IsTrue(blended.IsFestivalPeakDay);
            Assert.IsTrue(blended.IsPersonalPlacementSuspended(pHero.PlacementId, out var heroSusp));
            Assert.That(heroSusp.Reason, Is.EqualTo(HubSuspensionReason.SlotOverriddenByFestival));
            Assert.IsTrue(blended.IsPersonalPlacementSuspended(pTable.PlacementId, out var tableSusp));
            Assert.That(tableSusp.Reason, Is.EqualTo(HubSuspensionReason.OverlappedFestivalExclusionVolume));
            Assert.IsFalse(blended.IsPersonalPlacementSuspended(pTrophy.PlacementId, out _), "PersonalOverridesFestival keeps player's trophy.");
            Assert.IsFalse(blended.IsPersonalPlacementSuspended(pBanner.PlacementId, out _), "Coexist keeps player's banner.");

            // Festival tree mounted, festival plaque skipped because player occupied PersonalOverridesFestival slot
            bool hasTree = false, hasFestPlaque = false, hasPersonalTrophy = false;
            foreach (var e in blended.Entries)
            {
                if (e.SourceLayer == HubEntrySourceLayer.Festival && e.DecorationId == "xmas_tree") hasTree = true;
                if (e.SourceLayer == HubEntrySourceLayer.Festival && e.DecorationId == "default_plaque") hasFestPlaque = true;
                if (e.SourceLayer == HubEntrySourceLayer.Personal && e.DecorationId == "boss_trophy") hasPersonalTrophy = true;
            }
            Assert.IsTrue(hasTree);
            Assert.IsFalse(hasFestPlaque);
            Assert.IsTrue(hasPersonalTrophy);

            // Personal save data untouched
            Assert.That(personalRoom.Placements.Count, Is.EqualTo(4));

            // 2. AtmosphereOnly: keeps Christmas festival atmosphere but restores all personal items
            var atmosOnly = HubLayerComposer.Compose(room, personalRoom, festival, HubFestivalOverlayMode.AtmosphereOnly, catalog);
            Assert.That(atmosOnly.EffectiveFestivalId, Is.EqualTo("christmas"));
            Assert.That(atmosOnly.SuspendedPersonalEntries.Count, Is.EqualTo(0));
            Assert.That(atmosOnly.Entries.Count, Is.EqualTo(4));

            // 3. Festival Off: zero festival, all personal items restored
            var off = HubLayerComposer.Compose(room, personalRoom, festival, HubFestivalOverlayMode.Off, catalog);
            Assert.That(off.EffectiveFestivalId, Is.EqualTo(string.Empty));
            Assert.That(off.SuspendedPersonalEntries.Count, Is.EqualTo(0));
            Assert.That(off.Entries.Count, Is.EqualTo(4));
        }

        [Test]
        public void SnapshotCodec_RoundTripsDeterministically_AndRejectsCorruptOrOversizedPayloads()
        {
            var (room, catalog) = CreateSampleSetup();
            var doc = new HubLayoutDocument();
            var session = new HubEditSession(new[] { room }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, doc);
            session.TryPlace("baseship_main", HubPlacementKind.Slot, "hero_center", "star_lantern", new HubLocalPose(new HubVec3(0.25f, 0f, -0.1f), true), out _, variantId: "warm");

            var comp = HubLayerComposer.Compose(room, session.WorkingDocument.Rooms["baseship_main"], null, HubFestivalOverlayMode.Off, catalog);
            var snapshot = HubPresentationSnapshot.FromCompositions(revision: 7, ownerId: "steam:76561198000000001", activeFestivalId: "christmas", isFestivalPeakDay: true, new[] { comp });

            byte[] wire = HubPresentationSnapshotCodec.Encode(snapshot);
            Assert.That(wire.Length, Is.LessThan(512), "Compact wire payload should be tiny.");

            Assert.IsTrue(HubPresentationSnapshotCodec.TryDecode(wire, out var decoded, out var err), err);
            Assert.That(decoded.Revision, Is.EqualTo(7u));
            Assert.That(decoded.OwnerId, Is.EqualTo("steam:76561198000000001"));
            Assert.That(decoded.ActiveFestivalId, Is.EqualTo("christmas"));
            Assert.IsTrue(decoded.IsFestivalPeakDay);
            Assert.That(decoded.ContentHash, Is.EqualTo(snapshot.ContentHash));
            Assert.That(decoded.Rooms.Count, Is.EqualTo(1));
            Assert.That(decoded.Rooms[0].Entries.Count, Is.EqualTo(2)); // star_lantern + default_plaque

            // Corrupt 1 byte -> hash check rejects cleanly without throwing
            var tampered = (byte[])wire.Clone();
            tampered[tampered.Length - 1] ^= 0xFF;
            Assert.IsFalse(HubPresentationSnapshotCodec.TryDecode(tampered, out _, out var tamperErr));
            Assert.IsNotEmpty(tamperErr);

            // Truncated payload rejected cleanly
            var truncated = new byte[12];
            Array.Copy(wire, truncated, 12);
            Assert.IsFalse(HubPresentationSnapshotCodec.TryDecode(truncated, out _, out _));

            // Document Base64 roundtrip preserves unknown DLC placements
            var docWithUnknown = session.WorkingDocument.Clone();
            docWithUnknown.Rooms["baseship_main"].Placements.Add(
                new DecorationPlacement("dlc_p1", HubPlacementKind.Slot, "wall_banner_a", "future_dlc_item", HubLocalPose.Identity));
            docWithUnknown.ReconcileWithCatalog(catalog);
            Assert.That(docWithUnknown.Rooms["baseship_main"].PreservedUnknownPlacements.Count, Is.EqualTo(1));

            string b64 = HubPresentationSnapshotCodec.EncodeDocumentToBase64(docWithUnknown);
            Assert.IsTrue(HubPresentationSnapshotCodec.TryDecodeDocumentFromBase64(b64, out var loadedDoc, out var docErr), docErr);
            Assert.That(loadedDoc.Rooms["baseship_main"].PreservedUnknownPlacements.Count, Is.EqualTo(1));
            Assert.That(loadedDoc.Rooms["baseship_main"].PreservedUnknownPlacements[0].DecorationId, Is.EqualTo("future_dlc_item"));
        }

        [Test]
        public void AuthorityController_EnforcesRemoteReadOnly_MonotonicRevisions_AndCleanLocalRestore()
        {
            var (room, catalog) = CreateSampleSetup();
            var authority = new HubPresentationAuthorityController();
            var guestStore = new InMemoryHubLayoutStore();
            var guestDoc = new HubLayoutDocument();

            var guestSession = new HubEditSession(
                new[] { room }, catalog, UnlockAllDecorationOwnershipProvider.Instance,
                guestStore, guestDoc, authorityReader: () => authority.Mode);

            Assert.IsTrue(guestSession.TryPlace("baseship_main", HubPlacementKind.Slot, "wall_banner_a", "blood_banner", HubLocalPose.Identity, out _).IsValid);
            Assert.IsTrue(guestSession.TryCommit(out var guestSaved).IsValid);
            Assert.That(guestStore.SaveCount, Is.EqualTo(1));

            // Host snapshot with Christmas + star_lantern
            var hostComp = HubLayerComposer.Compose(
                room,
                new HubRoomLayout("baseship_main") { Placements = { new DecorationPlacement("h1", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity) } },
                new HubFestivalLayerInput("christmas", isPeakDay: true),
                HubFestivalOverlayMode.BlendWithPolicy,
                catalog);
            var hostSnapRev1 = HubPresentationSnapshot.FromCompositions(1, "host", "christmas", true, new[] { hostComp });

            // Guest enters Host room
            Assert.That(authority.ApplyRemoteSnapshot(sessionEpoch: 10, hostSnapRev1), Is.EqualTo(HubSnapshotApplyOutcome.Applied));
            Assert.IsTrue(authority.IsRemoteReadOnly);

            // Guest edit & commit are HARD-BLOCKED while in RemoteReadOnly; guest save count stays 1!
            var blockedEdit = guestSession.TryPlace("baseship_main", HubPlacementKind.Slot, "trophy_pedestal", "boss_trophy", HubLocalPose.Identity, out _);
            Assert.IsFalse(blockedEdit.IsValid);
            Assert.That(blockedEdit.Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
            Assert.That(guestSession.TryCommit(out _).Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
            Assert.That(guestStore.SaveCount, Is.EqualTo(1));

            // Guest resolved room displays Host's Christmas + Host's items (ignoring guest's local Off festival)
            var viewed = authority.ResolveRoomComposition(room, guestSaved.Rooms["baseship_main"], null, HubFestivalOverlayMode.Off, catalog);
            Assert.That(viewed.EffectiveFestivalId, Is.EqualTo("christmas"));
            Assert.That(viewed.Entries[0].DecorationId, Is.EqualTo("star_lantern"));

            // Duplicate or stale revision ignored / rejected
            Assert.That(authority.ApplyRemoteSnapshot(10, hostSnapRev1), Is.EqualTo(HubSnapshotApplyOutcome.DuplicateIgnored));
            Assert.That(authority.ApplyRemoteSnapshot(9, hostSnapRev1), Is.EqualTo(HubSnapshotApplyOutcome.RejectedStaleEpoch));

            // Host live-updates to Rev 2 -> Guest updates cleanly
            var hostSnapRev2 = HubPresentationSnapshot.FromCompositions(2, "host", string.Empty, false, new[]
            {
                HubLayerComposer.Compose(room, new HubRoomLayout("baseship_main"), null, HubFestivalOverlayMode.Off, catalog)
            });
            Assert.That(authority.ApplyRemoteSnapshot(10, hostSnapRev2), Is.EqualTo(HubSnapshotApplyOutcome.Applied));
            Assert.That(authority.ApplyRemoteSnapshot(10, hostSnapRev1), Is.EqualTo(HubSnapshotApplyOutcome.RejectedStaleRevision));

            // Guest leaves party -> cleanly returns to LocalOwned and restores Guest's own banner & no festival
            Assert.IsTrue(authority.ExitRemoteSession());
            Assert.IsFalse(authority.IsRemoteReadOnly);
            var restored = authority.ResolveRoomComposition(room, guestSaved.Rooms["baseship_main"], null, HubFestivalOverlayMode.Off, catalog);
            Assert.That(restored.EffectiveFestivalId, Is.EqualTo(string.Empty));
            Assert.That(restored.Entries[0].DecorationId, Is.EqualTo("blood_banner"));
        }

        [Test]
        public void SpatialMathAndValidator_Handles3DRotatedAABB_WallXYRollZ_AndOrientationClearance()
        {
            var pitched = HubBounds3.ComputeFootprint(
                new HubLocalPose(HubVec3.Zero, new HubVec3(90f, 0f, 0f), HubVec3.One),
                new HubVec3(2f, 1f, 4f),
                clearanceMargin: 0f,
                orientation: HubZoneOrientation.Volume3D);
            Assert.That(pitched.Size.X, Is.EqualTo(2f).Within(0.02f));
            Assert.That(pitched.Size.Y, Is.EqualTo(4f).Within(0.02f));
            Assert.That(pitched.Size.Z, Is.EqualTo(1f).Within(0.02f));

            var wall2d = HubBounds3.ComputeFootprint(
                new HubLocalPose(new HubVec3(3f, 2f, 0f), new HubVec3(0f, 0f, 90f), HubVec3.One),
                new HubVec3(2f, 1f, 0.2f),
                clearanceMargin: 0.25f,
                orientation: HubZoneOrientation.WallXY);
            Assert.That(wall2d.Size.X, Is.EqualTo(1.5f).Within(0.02f));
            Assert.That(wall2d.Size.Y, Is.EqualTo(2.5f).Within(0.02f));
            Assert.That(wall2d.Size.Z, Is.EqualTo(0.2f).Within(0.02f), "WallXY clearance must not bloat Z depth.");

            var wallRoom = new HubRoomDescriptor(
                "room_2d",
                zones: new[]
                {
                    new HubZoneDescriptor(
                        "canvas_wall",
                        new HubBounds3(new HubVec3(-10f, 0f, -1f), new HubVec3(10f, 10f, 1f)),
                        HubZoneOrientation.WallXY,
                        allowedTags: new[] { "poster" },
                        gridCellSize: 0.5f,
                        rotationMode: HubRotationMode.Step90RollZ,
                        allowFlipX: true)
                });
            var posterCatalog = new HubDecorationCatalog(new[]
            {
                new DecorationSpec("poster_a", "海报", "wall", new[] { "poster" }, HubPlacementMask.Zone,
                    footprintSize: new HubVec3(2f, 1f, 0.1f))
            });

            var session = new HubEditSession(new[] { wallRoom }, posterCatalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());
            Assert.IsTrue(session.TryPlace("room_2d", HubPlacementKind.Zone, "canvas_wall", "poster_a",
                new HubLocalPose(new HubVec3(0f, 3f, 0f), new HubVec3(0f, 0f, 90f), HubVec3.One), out _).IsValid);
            var badRoll = session.TryPlace("room_2d", HubPlacementKind.Zone, "canvas_wall", "poster_a",
                new HubLocalPose(new HubVec3(4f, 3f, 0f), new HubVec3(0f, 0f, 45f), HubVec3.One), out _);
            Assert.IsFalse(badRoll.IsValid);
            Assert.That(badRoll.Reason, Is.EqualTo(PlacementFailureReason.RotationNotAllowed));
        }

        [Test]
        public void FestivalPrefabAssetRef_AndSuppressedLegacyLayers_RoundTripAcrossV2SnapshotAndModes()
        {
            var (room, catalog) = CreateSampleSetup();
            var personal = new HubRoomLayout("baseship_main");
            personal.Placements.Add(new DecorationPlacement("p_hero", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity));
            personal.Placements.Add(new DecorationPlacement("p_trophy", HubPlacementKind.Slot, "trophy_pedestal", "boss_trophy", HubLocalPose.Identity));

            var festInput = new HubFestivalLayerInput(
                festivalId: "christmas",
                isPeakDay: true,
                themeId: "Theme_Christmas",
                entries: new[]
                {
                    new HubFestivalDecorationEntry(
                        "evergreen",
                        HubPlacementKind.Slot,
                        "hero_center",
                        HubAssetRef.FestivalPrefab("christmas", "evergreen"),
                        HubLocalPose.Identity,
                        sourceLegacyLayerId: "evergreen"),
                    new HubFestivalDecorationEntry(
                        "trophy_garland",
                        HubPlacementKind.Slot,
                        "trophy_pedestal",
                        HubAssetRef.FestivalPrefab("christmas", "trophy_garland"),
                        HubLocalPose.Identity,
                        sourceLegacyLayerId: "trophy_garland")
                });

            var blend = HubLayerComposer.Compose(room, personal, festInput, HubFestivalOverlayMode.BlendWithPolicy, catalog);
            Assert.That(blend.SuppressedLegacyLayerIds, Does.Contain("evergreen"));
            Assert.That(blend.SuppressedLegacyLayerIds, Does.Contain("trophy_garland"));
            bool foundFestTree = false;
            foreach (var e in blend.Entries)
            {
                if (e.AssetRefKind == HubAssetRefKind.FestivalPrefab && e.DecorationId == "festival:christmas:evergreen")
                    foundFestTree = true;
            }
            Assert.IsTrue(foundFestTree);

            var atmosOnly = HubLayerComposer.Compose(room, personal, festInput, HubFestivalOverlayMode.AtmosphereOnly, catalog);
            Assert.That(atmosOnly.SuppressedLegacyLayerIds, Does.Contain("evergreen"));
            Assert.That(atmosOnly.Entries.Count, Is.EqualTo(2));

            var off = HubLayerComposer.Compose(room, personal, festInput, HubFestivalOverlayMode.Off, catalog);
            Assert.That(off.SuppressedLegacyLayerIds, Does.Contain("evergreen"));
            Assert.That(off.EffectiveFestivalId, Is.EqualTo(string.Empty));

            var snap = HubPresentationSnapshot.FromCompositions(5, "host", "christmas", true, new[] { blend });
            byte[] wire = HubPresentationSnapshotCodec.Encode(snap);
            Assert.IsTrue(HubPresentationSnapshotCodec.TryDecode(wire, out var decoded, out var err), err);
            Assert.That(decoded.SchemaVersion, Is.EqualTo(HubPresentationSnapshot.CurrentSchemaVersion));

            var guestAuthority = new HubPresentationAuthorityController();
            Assert.That(guestAuthority.ApplyRemoteSnapshot(1, decoded), Is.EqualTo(HubSnapshotApplyOutcome.Applied));
            var guestView = guestAuthority.ResolveRoomComposition(room, new HubRoomLayout("baseship_main"), null, HubFestivalOverlayMode.Off, catalog);
            Assert.That(guestView.OverlayMode, Is.EqualTo(HubFestivalOverlayMode.BlendWithPolicy));
            Assert.That(guestView.SuppressedLegacyLayerIds, Does.Contain("evergreen"));
            bool guestSawFestTree = false;
            bool guestSawTrophy = false;
            foreach (var e in guestView.Entries)
            {
                if (e.AssetRefKind == HubAssetRefKind.FestivalPrefab && e.DecorationId == "festival:christmas:evergreen")
                    guestSawFestTree = true;
                if (e.AssetRefKind == HubAssetRefKind.Catalog && e.DecorationId == "boss_trophy")
                    guestSawTrophy = true;
            }
            Assert.IsTrue(guestSawFestTree, "Guest must restore FestivalPrefab AssetRefKind from v2 snapshot.");
            Assert.IsTrue(guestSawTrophy, "Guest must restore personal trophy from v2 snapshot.");
        }

        [Test]
        public void EditorViewModel_DrivesFullFlow_AndEnforcesRemoteReadOnlyAtCommandLayer()
        {
            var (room, catalog) = CreateSampleSetup();
            var authority = new HubPresentationAuthorityController();
            var store = new InMemoryHubLayoutStore();
            var session = new HubEditSession(new[] { room }, catalog, UnlockAllDecorationOwnershipProvider.Instance, store, new HubLayoutDocument(), authorityReader: () => authority.Mode);

            bool closed = false;
            bool quickRan = false;
            var vm = new HubDecorationEditorViewModel(
                room, session, catalog, UnlockAllDecorationOwnershipProvider.Instance,
                onRequestClose: _ => closed = true,
                quickActions: new[] { new HubEditorQuickAction("warm", "暖灯方案", () => quickRan = true) });

            Assert.That(vm.State.IsReadOnly, Is.False);
            Assert.That(vm.PlaceInSelectedSlot("star_lantern").IsValid, Is.True);
            Assert.That(vm.FlipSelected().IsValid, Is.True);
            Assert.That(vm.CycleVariantSelected().IsValid, Is.True);
            Assert.That(vm.Undo(), Is.True);
            Assert.That(vm.Redo(), Is.True);
            Assert.That(vm.CycleFestivalOverlayMode().IsValid, Is.True);
            Assert.That(vm.ExecuteQuickAction("warm"), Is.True);
            Assert.IsTrue(quickRan);
            Assert.That(vm.CommitAndClose(), Is.True);
            Assert.IsTrue(closed);
            Assert.That(store.SaveCount, Is.EqualTo(1));

            var hostComp = new ResolvedHubComposition(
                "baseship_main", "", "christmas", true, HubFestivalOverlayMode.BlendWithPolicy,
                new[] { new ResolvedDecorationEntry("h1", HubEntrySourceLayer.Personal, HubPlacementKind.Slot, "hero_center", "", "boss_trophy", "", HubLocalPose.Identity) },
                Array.Empty<SuspendedPersonalEntry>());
            var vmWithComp = new HubDecorationEditorViewModel(
                room, session, catalog, UnlockAllDecorationOwnershipProvider.Instance,
                compositionReader: () => authority.IsRemoteReadOnly ? hostComp : null);

            authority.ApplyRemoteSnapshot(1, new HubPresentationSnapshot(1, "host", "christmas", true, Array.Empty<HubRoomSnapshot>()));
            vm.Refresh();
            vmWithComp.Refresh();
            Assert.IsTrue(vm.State.IsReadOnly);
            Assert.IsFalse(vm.State.CanCommit);
            Assert.That(vmWithComp.State.PlacedCount, Is.EqualTo(1), "RemoteReadOnly ViewModel must display Host composition counts.");
            Assert.That(vmWithComp.State.SelectedSlot.Occupant.DecorationId, Is.EqualTo("boss_trophy"), "RemoteReadOnly ViewModel must display Host slot occupant.");
            Assert.That(vm.PlaceInSelectedSlot("star_lantern").Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
            Assert.That(vm.FlipSelected().Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
            Assert.That(vm.RemoveSelected().Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
            Assert.IsFalse(vm.Undo());
            Assert.IsFalse(vm.ExecuteQuickAction("warm"));
            Assert.IsFalse(vm.CommitAndClose());
            Assert.That(store.SaveCount, Is.EqualTo(1));
        }

        [Test]
        public void EditorViewModel_SmartFiltersCompatibleItems_DrivesPresetsHoverAndDirectSlotSelection()
        {
            var (room, catalog) = CreateSampleSetup();
            var authority = new HubPresentationAuthorityController();
            var session = new HubEditSession(new[] { room }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument(), authorityReader: () => authority.Mode);

            bool copied = false;
            var vm = new HubDecorationEditorViewModel(
                room,
                session,
                catalog,
                UnlockAllDecorationOwnershipProvider.Instance,
                filterIncompatibleItems: true,
                presetSlots: new[]
                {
                    new HubEditorPresetSlot("preset_1", "方案 1", s =>
                    {
                        s.TryClearRoom("baseship_main");
                        s.TryPlace("baseship_main", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity, out _);
                    }),
                    new HubEditorPresetSlot("preset_2", "方案 2", s =>
                    {
                        s.TryClearRoom("baseship_main");
                        s.TryPlace("baseship_main", HubPlacementKind.Slot, "wall_banner_a", "blood_banner", HubLocalPose.Identity, out _);
                    })
                },
                hostDisplayNameReader: () => "星港房主",
                onVisitorCopyLayout: () => copied = true);

            // Smart filtering: on hero_center (tags: hero, floor), wall-only blood_banner must NOT clutter VisibleItems!
            Assert.That(vm.State.AllSlots.Count, Is.EqualTo(4));
            foreach (var item in vm.State.VisibleItems)
                Assert.IsTrue(item.IsTagCompatible, $"Incompatible item '{item.DecorationId}' should be hidden by smart filter.");

            // Direct slot selection by ID -> switches to wall_banner_a and shows blood_banner
            Assert.IsTrue(vm.SelectSlotById("wall_banner_a"));
            Assert.That(vm.SelectedSlotId, Is.EqualTo("wall_banner_a"));
            Assert.That(vm.State.VisibleItems.Count, Is.EqualTo(1));
            Assert.That(vm.State.VisibleItems[0].DecorationId, Is.EqualTo("blood_banner"));

            // Hover & Overview camera toggle
            vm.HoverDecoration("blood_banner");
            Assert.That(vm.State.HoveredDecorationId, Is.EqualTo("blood_banner"));
            vm.ToggleOverviewCameraMode();
            Assert.IsTrue(vm.State.IsOverviewCameraMode);
            vm.ClearHoverDecoration();
            Assert.That(vm.State.HoveredDecorationId, Is.EqualTo(string.Empty));

            // Preset switching
            Assert.IsTrue(vm.SelectPreset("preset_1"));
            Assert.That(session.WorkingDocument.Rooms["baseship_main"].FindInSlot("hero_center")?.DecorationId, Is.EqualTo("star_lantern"));
            Assert.IsTrue(vm.SelectPreset("preset_2"));
            Assert.That(session.WorkingDocument.Rooms["baseship_main"].FindInSlot("wall_banner_a")?.DecorationId, Is.EqualTo("blood_banner"));

            // Visitor mode: preset edit blocked, visitor copy allowed, HostDisplayName propagated
            authority.ApplyRemoteSnapshot(1, new HubPresentationSnapshot(1, "host", "christmas", true, Array.Empty<HubRoomSnapshot>()));
            vm.Refresh();
            Assert.IsFalse(vm.SelectPreset("preset_1"));
            Assert.That(vm.State.HostDisplayName, Is.EqualTo("星港房主"));
            Assert.IsTrue(vm.State.CanVisitorCopyLayout);
            Assert.IsTrue(vm.ExecuteVisitorCopyLayout());
            Assert.IsTrue(copied);
        }

        [Test]
        public void EditorViewModel_DrivesFloorXZAndWallXYGrids_ZDepthNudge_RedCollisionPreview_Rotation_AndReadOnlyLock()
        {
            var room = new HubRoomDescriptor(
                roomBindingId: "grid_room",
                roomTags: new[] { "MainBase" },
                maxPlacementCount: 16,
                maxComplexityBudget: 32,
                zones: new[]
                {
                    new HubZoneDescriptor(
                        "deck_floor",
                        new HubBounds3(new HubVec3(-10f, 0f, -2f), new HubVec3(10f, 4f, 2f)),
                        HubZoneOrientation.FloorXZ,
                        displayName: "甲板平面 (XZ)",
                        allowedTags: new[] { "floor", "lighting" },
                        gridCellSize: 1.0f,
                        rotationMode: HubRotationMode.Step90Yaw,
                        allowFlipX: true),
                    new HubZoneDescriptor(
                        "bulkhead_wall",
                        new HubBounds3(new HubVec3(-10f, 1f, 2f), new HubVec3(10f, 5f, 2.2f)),
                        HubZoneOrientation.WallXY,
                        displayName: "舱壁墙面 (XY)",
                        allowedTags: new[] { "wall" },
                        gridCellSize: 1.0f,
                        rotationMode: HubRotationMode.Locked,
                        allowFlipX: true)
                });

            var catalog = new HubDecorationCatalog(new[]
            {
                new DecorationSpec("lamp", "星灯", "lighting", new[] { "floor", "lighting" },
                    HubPlacementMask.Slot | HubPlacementMask.Zone, footprintSize: new HubVec3(1f, 2f, 1f),
                    supportedVariants: new[] { "warm", "frost" }),
                new DecorationSpec("bonsai", "盆景", "lighting", new[] { "floor" },
                    HubPlacementMask.Zone, footprintSize: new HubVec3(1f, 1.5f, 1f)),
                new DecorationSpec("banner", "战旗", "wall", new[] { "wall" },
                    HubPlacementMask.Zone, footprintSize: new HubVec3(1f, 2f, 0.2f))
            });

            var authority = new HubPresentationAuthorityController();
            var session = new HubEditSession(new[] { room }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument(), authorityReader: () => authority.Mode);
            var vm = new HubDecorationEditorViewModel(room, session, catalog, UnlockAllDecorationOwnershipProvider.Instance);

            // Auto-enters Zone mode with Grid ON when room has zones and no personal slots
            Assert.That(vm.State.TargetKind, Is.EqualTo(HubEditorTargetKind.Zone));
            Assert.IsTrue(vm.State.GridVisible);
            Assert.That(vm.State.SelectedZone.ZoneId, Is.EqualTo("deck_floor"));
            Assert.That(vm.State.SecondaryAxisNegLabel, Is.EqualTo("前 Z-"));
            Assert.That(vm.State.SecondaryAxisPosLabel, Is.EqualTo("后 Z+"));
            Assert.That(vm.State.VisibleItems.Count, Is.EqualTo(2), "FloorXZ zone should filter out wall-only banner.");

            // Place 1st lamp at (0, 0, 1) and 2nd lamp at (2, 0, 1)
            Assert.IsTrue(vm.SetGridCursor("deck_floor", new HubVec3(0f, 0f, 1f)));
            Assert.IsTrue(vm.PlaceInActiveTarget("lamp").IsValid);
            string firstId = vm.SelectedPlacementId;
            Assert.IsNotEmpty(firstId);
            Assert.IsTrue(vm.State.CanNudgePrimary);
            Assert.IsTrue(vm.State.CanNudgeSecondary);
            Assert.IsTrue(vm.State.CanRotate);

            Assert.IsTrue(vm.SetGridCursor("deck_floor", new HubVec3(2f, 0f, 1f)));
            Assert.IsTrue(vm.PlaceInActiveTarget("lamp").IsValid);
            string secondId = vm.SelectedPlacementId;

            // Nudge 2nd lamp left (-1, 0) -> lands at X=1, Z=1 (valid, adjacent)
            Assert.IsTrue(vm.MoveSelectedByGridDelta(-1, 0).IsValid);
            Assert.That(vm.State.SelectedPlacement.LocalPose.Position.X, Is.EqualTo(1f).Within(0.01f));
            Assert.IsFalse(vm.State.HasMovePreview);

            // Nudge 2nd lamp left again (-1, 0) -> collides with 1st lamp at X=0, Z=1 -> triggers RED collision preview!
            var collide = vm.MoveSelectedByGridDelta(-1, 0);
            Assert.IsFalse(collide.IsValid);
            Assert.That(collide.Reason, Is.EqualTo(PlacementFailureReason.FootprintCollision));
            Assert.IsTrue(vm.State.HasMovePreview);
            Assert.IsFalse(vm.State.MovePreviewValid);
            Assert.That(vm.State.MovePreviewPosition.X, Is.EqualTo(0f).Within(0.01f));

            // Nudge along Z-axis (0, -2 steps -> forward to foreground Z=-1!) -> succeeds & clears red preview!
            Assert.IsTrue(vm.MoveSelectedByGridDelta(0, -1).IsValid);
            Assert.IsTrue(vm.MoveSelectedByGridDelta(0, -1).IsValid);
            Assert.That(vm.State.SelectedPlacement.LocalPose.Position.Z, Is.EqualTo(-1f).Within(0.01f));
            Assert.IsFalse(vm.State.HasMovePreview);
            Assert.That(vm.State.CoordinateReadout, Does.Contain("Z -1.0"));

            // Rotate 90 degrees Yaw
            Assert.IsTrue(vm.RotateSelectedStep().IsValid);
            Assert.That(vm.State.SelectedPlacement.LocalPose.EulerAngles.Y, Is.EqualTo(90f).Within(0.1f));

            // In-place replacement swaps lamp -> bonsai atomically in same grid cell
            Assert.IsTrue(vm.PlaceInActiveTarget("bonsai").IsValid);
            Assert.That(vm.State.SelectedPlacement.DecorationId, Is.EqualTo("bonsai"));

            // Switch to WallXY zone -> adapts axes to Y height & filters to wall-only banner
            Assert.IsTrue(vm.SelectZoneById("bulkhead_wall", new HubVec3(0f, 2f, 2f)));
            Assert.That(vm.State.SecondaryAxisNegLabel, Is.EqualTo("下 Y-"));
            Assert.That(vm.State.SecondaryAxisPosLabel, Is.EqualTo("上 Y+"));
            Assert.That(vm.State.VisibleItems.Count, Is.EqualTo(1));
            Assert.That(vm.State.VisibleItems[0].DecorationId, Is.EqualTo("banner"));
            Assert.IsTrue(vm.PlaceInActiveTarget("banner").IsValid);
            Assert.IsTrue(vm.MoveSelectedByGridDelta(0, +1).IsValid);
            Assert.That(vm.State.SelectedPlacement.LocalPose.Position.Y, Is.EqualTo(3f).Within(0.01f));

            // Toggle grid visibility
            vm.ToggleGridVisible();
            Assert.IsFalse(vm.State.GridVisible);
            vm.ToggleGridVisible();
            Assert.IsTrue(vm.State.GridVisible);

            // RemoteReadOnly hard-blocks zone move/rotate/place and hides grid
            authority.ApplyRemoteSnapshot(1, new HubPresentationSnapshot(1, "host", string.Empty, false, Array.Empty<HubRoomSnapshot>()));
            vm.Refresh();
            Assert.IsFalse(vm.State.GridVisible);
            Assert.That(vm.MoveSelectedByGridDelta(1, 0).Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
            Assert.That(vm.RotateSelectedStep().Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
            Assert.That(vm.PlaceInActiveTarget("banner").Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
        }

        [Test]
        public void AstraR1Regression_PersistenceLimits_PreservedIds_AuthorityAndRevisionConflicts()
        {
            var (room, catalog) = CreateSampleSetup();
            var stock = new DictionaryDecorationOwnershipProvider();
            stock.SetInfinite("star_lantern");
            stock.SetInfinite("blood_banner");
            stock.SetCount("boss_trophy", 1);

            // C02: Symmetric encode/decode limits — 32 presets allowed, 33rd rejected BEFORE corrupting store
            var store = new InMemoryHubLayoutStore();
            var s1 = new HubEditSession(new[] { room }, catalog, stock, store, new HubLayoutDocument());
            Assert.IsTrue(s1.TryPlace("baseship_main", HubPlacementKind.Slot, "wall_banner_a", "blood_banner", HubLocalPose.Identity, out _).IsValid);
            for (int i = 1; i <= HubPresentationSnapshotCodec.MaxPresets; i++)
                Assert.IsTrue(s1.TrySavePreset($"p{i}", $"P{i}").IsValid, $"Preset #{i} should succeed.");

            var overLimit = s1.TrySavePreset("p33", "P33");
            Assert.IsFalse(overLimit.IsValid);
            Assert.That(overLimit.Reason, Is.EqualTo(PlacementFailureReason.DocumentLimitExceeded));
            Assert.IsTrue(s1.TryCommit(out var committed32).IsValid);
            Assert.IsTrue(HubPresentationSnapshotCodec.TryEncodeDocument(committed32, out var bytes32, out var encErr), encErr);
            Assert.IsTrue(HubPresentationSnapshotCodec.TryDecodeDocument(bytes32, out var decoded32, out var decErr), decErr);
            Assert.That(decoded32.Presets.Count, Is.EqualTo(HubPresentationSnapshotCodec.MaxPresets));

            // Directly mutating a doc past limits must also be rejected by TryCommit without overwriting store
            var sOver = new HubEditSession(new[] { room }, catalog, stock, store, committed32);
            sOver.WorkingDocument.Presets["p33"] = new HubLayoutPreset("p33");
            var commitOver = sOver.TryCommit(out _);
            Assert.IsFalse(commitOver.IsValid);
            Assert.That(commitOver.Reason, Is.EqualTo(PlacementFailureReason.DocumentLimitExceeded));
            Assert.That(store.SaveCount, Is.EqualTo(1));

            // I02: Concurrent edit sessions on same baseline revision reject stale overwrite
            var sessionA = new HubEditSession(new[] { room }, catalog, stock, store, committed32);
            var sessionB = new HubEditSession(new[] { room }, catalog, stock, store, committed32);
            Assert.IsTrue(sessionA.TryPlace("baseship_main", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity, out _).IsValid);
            Assert.IsTrue(sessionB.TryPlace("baseship_main", HubPlacementKind.Slot, "trophy_pedestal", "boss_trophy", HubLocalPose.Identity, out _).IsValid);
            Assert.IsTrue(sessionA.TryCommit(out _).IsValid);
            var staleCommit = sessionB.TryCommit(out _);
            Assert.IsFalse(staleCommit.IsValid);
            Assert.That(staleCommit.Reason, Is.EqualTo(PlacementFailureReason.RevisionConflict));

            // C03: Unknown DLC placement ID preserved & never collided or double-deleted on catalog restore
            var docUnknown = new HubLayoutDocument();
            docUnknown.GetOrCreateRoom("baseship_main").Placements.Add(
                new DecorationPlacement("baseship_main_p0001", HubPlacementKind.Slot, "wall_banner_a", "future_dlc_prop", HubLocalPose.Identity));
            var sUnknown = new HubEditSession(new[] { room }, catalog, stock, null, docUnknown);
            Assert.That(sUnknown.WorkingDocument.Rooms["baseship_main"].PreservedUnknownPlacements.Count, Is.EqualTo(1));
            Assert.IsTrue(sUnknown.TryPlace("baseship_main", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity, out var newPlaced).IsValid);
            Assert.That(newPlaced.PlacementId, Is.Not.EqualTo("baseship_main_p0001"), "Generated ID must avoid preserved unknown IDs.");
            var dupExplicit = sUnknown.TryPlace("baseship_main", HubPlacementKind.Slot, "trophy_pedestal", "boss_trophy", HubLocalPose.Identity, out _, explicitPlacementId: "baseship_main_p0001");
            Assert.IsFalse(dupExplicit.IsValid);
            Assert.That(dupExplicit.Reason, Is.EqualTo(PlacementFailureReason.DuplicatePlacementId));

            // Even legacy colliding IDs reconcile deterministically without deleting either item
            var legacyDupDoc = new HubLayoutDocument();
            var lr = legacyDupDoc.GetOrCreateRoom("baseship_main");
            lr.Placements.Add(new DecorationPlacement("dup_1", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity));
            lr.PreservedUnknownPlacements.Add(new DecorationPlacement("dup_1", HubPlacementKind.Slot, "wall_banner_a", "blood_banner", HubLocalPose.Identity));
            legacyDupDoc.ReconcileWithCatalog(catalog);
            Assert.That(lr.Placements.Count, Is.EqualTo(2));
            Assert.That(lr.Placements[0].PlacementId, Is.Not.EqualTo(lr.Placements[1].PlacementId));

            // C01 & I33: GuestPending locks editing BEFORE first snapshot, and same-revision conflicting content is rejected
            var authority = new HubPresentationAuthorityController();
            Assert.IsTrue(authority.EnterGuestPending(sessionEpoch: 5));
            Assert.IsTrue(authority.IsReadOnly);
            Assert.IsTrue(authority.IsGuestPending);
            var pendingSession = new HubEditSession(new[] { room }, catalog, stock, store, committed32, authorityReader: () => authority.Mode);
            Assert.That(pendingSession.TryPlace("baseship_main", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity, out _).Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));
            Assert.That(pendingSession.TryCommit(out _).Reason, Is.EqualTo(PlacementFailureReason.ReadOnlyAuthority));

            var snapA = new HubPresentationSnapshot(1, "host", "christmas", true, Array.Empty<HubRoomSnapshot>());
            var snapConflict = new HubPresentationSnapshot(1, "host", string.Empty, false, Array.Empty<HubRoomSnapshot>());
            Assert.That(authority.ApplyRemoteSnapshot(5, snapA), Is.EqualTo(HubSnapshotApplyOutcome.Applied));
            Assert.That(authority.ApplyRemoteSnapshot(5, snapConflict), Is.EqualTo(HubSnapshotApplyOutcome.RejectedInvalid));
        }

        [Test]
        public void AstraR1Regression_SpatialValidation_Subtrees_FreePlanes_TrackProjection_ConflictGroups_AndSnapshots()
        {
            var room = new HubRoomDescriptor(
                "complex_room",
                maxPlacementCount: 16,
                maxComplexityBudget: 4,
                slots: new[]
                {
                    new HubSlotDescriptor("s_table", allowedTags: new[] { "table", "small", "big" }, anchorLocalPosition: new HubVec3(0f, 0f, 0f), spatialConflictGroup: "deck_shared"),
                    new HubSlotDescriptor("s_fest_scenic", allowedTags: new[] { "floor" }, isPlayerEditable: false)
                },
                tracks: new[]
                {
                    new HubTrackDescriptor("z_rail", new HubVec3(0f, 0f, 0f), new HubVec3(0f, 0f, 10f), allowedTags: new[] { "long" }, festivalPolicy: HubSlotFestivalPolicy.FestivalOverridesPersonal)
                },
                zones: new[]
                {
                    new HubZoneDescriptor("free_floor", new HubBounds3(new HubVec3(-10f, 0f, -10f), new HubVec3(10f, 10f, 10f)), HubZoneOrientation.FloorXZ, allowedTags: new[] { "table", "small", "big" }, gridCellSize: 0f, allowStacking: true, festivalPolicy: HubSlotFestivalPolicy.FestivalOverridesPersonal, spatialConflictGroup: "deck_shared"),
                    new HubZoneDescriptor("no_stack_zone", new HubBounds3(new HubVec3(20f, 0f, -10f), new HubVec3(30f, 4f, 10f)), HubZoneOrientation.FloorXZ, allowedTags: new[] { "table" }, gridCellSize: 1f, allowStacking: false),
                    new HubZoneDescriptor("side_wall_zy", new HubBounds3(new HubVec3(5f, 0f, -5f), new HubVec3(5.2f, 5f, 5f)), HubZoneOrientation.WallZY, allowedTags: new[] { "small" }, gridCellSize: 1f, rotationMode: HubRotationMode.Step90RollX),
                    new HubZoneDescriptor("vol_3d", new HubBounds3(new HubVec3(-5f, 0f, -5f), new HubVec3(5f, 8f, 5f)), HubZoneOrientation.Volume3D, allowedTags: new[] { "small" }, gridCellSize: 1f, rotationMode: HubRotationMode.Free3D)
                });

            var catalog = new HubDecorationCatalog(new[]
            {
                new DecorationSpec("table", "桌", "furniture", new[] { "table" }, HubPlacementMask.Slot | HubPlacementMask.Zone,
                    footprintSize: new HubVec3(2f, 1f, 2f), providedSurfaceTag: "top", surfaceLocalOffset: new HubVec3(0f, 1f, 0f), surfaceBoundsSize: new HubVec3(2f, 1.5f, 2f), complexityCost: 1),
                new DecorationSpec("cup", "杯", "small", new[] { "small" }, HubPlacementMask.Slot | HubPlacementMask.Zone | HubPlacementMask.AttachedSurface,
                    footprintSize: new HubVec3(0.5f, 0.5f, 0.5f), requiredSurfaceTags: new[] { "top" }, complexityCost: 1),
                new DecorationSpec("big_statue", "大雕像", "big", new[] { "big" }, HubPlacementMask.Slot | HubPlacementMask.Zone,
                    footprintSize: new HubVec3(1f, 2f, 1f), complexityCost: 4, allowFlipX: false),
                new DecorationSpec("long_bench", "长椅", "long", new[] { "long" }, HubPlacementMask.Track,
                    footprintSize: new HubVec3(0.5f, 1f, 4f), complexityCost: 1)
            });

            var session = new HubEditSession(new[] { room }, catalog, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());

            // I04 & I05: Place table + child cup (cost 1+1=2). Trying to promote cup into ancestor's slot MUST fail cleanly leaving both intact!
            Assert.IsTrue(session.TryPlace("complex_room", HubPlacementKind.Slot, "s_table", "table", HubLocalPose.Identity, out var tbl).IsValid);
            Assert.IsTrue(session.TryPlace("complex_room", HubPlacementKind.AttachedSurface, string.Empty, "cup", new HubLocalPose(new HubVec3(0f, 0f, 0f)), out var cup, parentPlacementId: tbl.PlacementId).IsValid);
            var promoteFail = session.TryMoveOrRetarget("complex_room", cup.PlacementId, HubPlacementKind.Slot, "s_table", HubLocalPose.Identity, replaceOccupiedSlot: true);
            Assert.IsFalse(promoteFail.IsValid);
            Assert.That(promoteFail.Reason, Is.EqualTo(PlacementFailureReason.InvalidTargetCombination));
            Assert.That(session.WorkingDocument.Rooms["complex_room"].Placements.Count, Is.EqualTo(2));

            // I05: AttachedSurface rejects floating Y=100
            var floatChild = session.TryPlace("complex_room", HubPlacementKind.AttachedSurface, string.Empty, "cup", new HubLocalPose(new HubVec3(0.5f, 100f, 0f)), out _, parentPlacementId: tbl.PlacementId);
            Assert.IsFalse(floatChild.IsValid);
            Assert.That(floatChild.Reason, Is.EqualTo(PlacementFailureReason.OutOfBounds));

            // I05: Moving parent with stacked child into AllowStacking=false zone MUST fail cleanly
            var moveNoStack = session.TryMoveOrRetarget("complex_room", tbl.PlacementId, HubPlacementKind.Zone, "no_stack_zone", new HubLocalPose(new HubVec3(25f, 0f, 0f)));
            Assert.IsFalse(moveNoStack.IsValid);

            // I12: Shared spatialConflictGroup rejects Zone placement overlapping Slot s_table at (0,0,0)
            var crossOverlap = session.TryPlace("complex_room", HubPlacementKind.Zone, "free_floor", "cup", new HubLocalPose(new HubVec3(0f, 0f, 0f)), out _);
            Assert.IsFalse(crossOverlap.IsValid);
            Assert.That(crossOverlap.Reason, Is.EqualTo(PlacementFailureReason.FootprintCollision));

            // I05: Replacing table+cup (cost 1+1=2) with big_statue (cost 4 in budget 4) MUST succeed because cup is cascade-removed!
            var replaceRes = session.TryReplacePlacement("complex_room", tbl.PlacementId, "big_statue", HubLocalPose.Identity, out var statue);
            Assert.IsTrue(replaceRes.IsValid, replaceRes.Detail);
            Assert.That(statue.PlacementId, Is.EqualTo(tbl.PlacementId), "In-place replace preserves stable PlacementId.");
            Assert.IsTrue(session.Undo());
            Assert.That(session.WorkingDocument.Rooms["complex_room"].Placements.Count, Is.EqualTo(2));
            Assert.IsTrue(session.TryClearRoom("complex_room").IsValid);

            // I11: GridCellSize=0 free FloorXZ pins normal Y=0 (rejects Y=100 off-plane bypass)
            var directValidateOffPlane = HubPlacementValidator.ValidatePlacement(
                room, session.WorkingDocument, catalog, UnlockAllDecorationOwnershipProvider.Instance,
                new DecorationPlacement("off_y", HubPlacementKind.Zone, "free_floor", "cup", new HubLocalPose(new HubVec3(3f, 100f, 3f))));
            Assert.IsFalse(directValidateOffPlane.IsValid);
            Assert.That(directValidateOffPlane.Reason, Is.EqualTo(PlacementFailureReason.OutOfBounds));

            // I12: Z-axis Track uses projected Z footprint (size 4 -> half 2), so placing at Z=2 and Z=3 MUST collide!
            Assert.IsTrue(session.TryPlace("complex_room", HubPlacementKind.Track, "z_rail", "long_bench", new HubLocalPose(new HubVec3(0f, 0f, 2f)), out _).IsValid);
            var zTrackCollide = session.TryPlace("complex_room", HubPlacementKind.Track, "z_rail", "long_bench", new HubLocalPose(new HubVec3(0f, 0f, 3f)), out _);
            Assert.IsFalse(zTrackCollide.IsValid);
            Assert.That(zTrackCollide.Reason, Is.EqualTo(PlacementFailureReason.FootprintCollision));

            // I27 & I28: HubLayerComposer enforces FestivalOverridesPersonal on Track/Zone & updates MetadataHash
            Assert.IsTrue(session.TryPlace("complex_room", HubPlacementKind.Zone, "free_floor", "cup", new HubLocalPose(new HubVec3(5f, 0f, 5f)), out var zCup).IsValid);
            var festZone = new HubFestivalLayerInput("christmas", true, "xmas", new[]
            {
                new HubFestivalDecorationEntry("fest_cup", HubPlacementKind.Zone, "free_floor", "cup", new HubLocalPose(new HubVec3(5f, 0f, 5f)))
            });
            var compZoneFest = HubLayerComposer.Compose(room, session.WorkingDocument.Rooms["complex_room"], festZone, HubFestivalOverlayMode.BlendWithPolicy, catalog);
            Assert.IsTrue(compZoneFest.IsPersonalPlacementSuspended(zCup.PlacementId, out var zSusp));
            Assert.That(zSusp.Reason, Is.EqualTo(HubSuspensionReason.AreaOverriddenByFestival));

            var compOnlyFest = HubLayerComposer.Compose(room, new HubRoomLayout("complex_room"), festZone, HubFestivalOverlayMode.BlendWithPolicy, catalog);
            Assert.That(compZoneFest.MetadataHash, Is.Not.EqualTo(compOnlyFest.MetadataHash));

            // I34 & I35: NaN scale stays non-finite, snapshot deep-copies lists, empty DecorationId rejected, Off room suppresses festival
            var nanPose = new HubLocalPose(HubVec3.Zero, HubVec3.Zero, new HubVec3(float.NaN, 1f, 1f));
            Assert.IsFalse(nanPose.IsFinite);

            var mutList = new List<HubSnapshotEntry>
            {
                new HubSnapshotEntry("k1", HubPlacementKind.Slot, "s_table", "", "cup", "", HubLocalPose.Identity, HubEntrySourceLayer.Personal)
            };
            var roomSnapOff = new HubRoomSnapshot("complex_room", "", mutList, HubFestivalOverlayMode.Off);
            mutList.Add(new HubSnapshotEntry("k2", HubPlacementKind.Slot, "s_table", "", "cup", "", HubLocalPose.Identity, HubEntrySourceLayer.Personal));
            var snapImmut = new HubPresentationSnapshot(1, "host", "christmas", true, new[] { roomSnapOff });
            byte[] wireImmut = HubPresentationSnapshotCodec.Encode(snapImmut);
            Assert.IsTrue(HubPresentationSnapshotCodec.TryDecode(wireImmut, out var decImmut, out var immutErr), immutErr);
            Assert.That(decImmut.Rooms[0].Entries.Count, Is.EqualTo(1));
            var resolvedOff = decImmut.ToResolvedComposition("complex_room");
            Assert.That(resolvedOff.EffectiveFestivalId, Is.EqualTo(string.Empty));
            Assert.IsFalse(resolvedOff.IsFestivalPeakDay);

            var badSnap = new HubPresentationSnapshot(1, "host", "", false, new[]
            {
                new HubRoomSnapshot("complex_room", "", new[]
                {
                    new HubSnapshotEntry("bad_k", HubPlacementKind.Slot, "s_table", "", "", "", HubLocalPose.Identity, HubEntrySourceLayer.Personal)
                })
            });
            byte[] badWire = HubPresentationSnapshotCodec.Encode(badSnap);
            Assert.IsFalse(HubPresentationSnapshotCodec.TryDecode(badWire, out _, out _));
        }

        [Test]
        public void AstraR1Regression_ViewModel_CommitGuard_CancelRevert_All4Targets_DragSingleUndo_AndStockRecheck()
        {
            var (room, catalog) = CreateSampleSetup();
            var stock = new DictionaryDecorationOwnershipProvider();
            stock.SetCount("star_lantern", 2);
            stock.SetCount("boss_trophy", 1);
            stock.SetInfinite("oak_table");
            stock.SetInfinite("blood_banner");

            // I01: Write-protected store keeps panel open on CommitAndClose; CancelAndClose auto-reverts without callback
            var store = new InMemoryHubLayoutStore { IsWriteProtected = true };
            var session = new HubEditSession(new[] { room }, catalog, stock, store, new HubLayoutDocument());
            bool closed = false;
            var vm = new HubDecorationEditorViewModel(room, session, catalog, stock, onRequestClose: _ => closed = true);
            Assert.That(vm.SelectedCategoryIndex, Is.EqualTo(0));
            Assert.IsTrue(vm.PlaceInSelectedSlot("star_lantern").IsValid);
            Assert.IsFalse(vm.CommitAndClose(), "Rejected store write must NOT close panel.");
            Assert.IsFalse(closed);
            Assert.IsTrue(session.IsDirty);

            vm.CancelAndClose();
            Assert.IsTrue(closed);
            Assert.IsFalse(session.IsDirty);
            Assert.That(session.WorkingDocument.TryGetRoom("baseship_main", out var afterCancel) ? afterCancel.Placements.Count : 0, Is.EqualTo(0));

            // I06, I09, I13, I36: Track + AttachedSurface editing + single-Undo drag preview/commit + Undo selection sync + active preset protection
            store.IsWriteProtected = false;
            var s2 = new HubEditSession(new[] { room }, catalog, stock, store, new HubLayoutDocument());
            var vm2 = new HubDecorationEditorViewModel(room, s2, catalog, stock);

            // Track editing via ViewModel
            Assert.IsTrue(vm2.SelectTrackById("corridor_rail", 5f));
            Assert.That(vm2.TargetKind, Is.EqualTo(HubEditorTargetKind.Track));
            Assert.IsTrue(vm2.PlaceInActiveTarget("star_lantern").IsValid);
            Assert.IsTrue(vm2.MoveSelectedByGridDelta(+1, 0).IsValid);

            // Zone placement + single-Undo drag preview across 3 cells + commit -> 1 Undo returns to start!
            Assert.IsTrue(vm2.SelectZoneById("lounge_grid", new HubVec3(2f, 0f, 2f)));
            Assert.IsTrue(vm2.PlaceInActiveTarget("oak_table").IsValid);
            string tableId = vm2.SelectedPlacementId;
            Assert.IsTrue(vm2.State.CanStackOnSelectedPlacement);

            Assert.IsTrue(vm2.PreviewMoveSelectedToZonePosition("lounge_grid", new HubVec3(3f, 0f, 2f)).IsValid);
            Assert.IsTrue(vm2.PreviewMoveSelectedToZonePosition("lounge_grid", new HubVec3(4f, 0f, 2f)).IsValid);
            Assert.IsTrue(vm2.PreviewMoveSelectedToZonePosition("lounge_grid", new HubVec3(5f, 0f, 2f)).IsValid);
            Assert.IsTrue(vm2.CommitMovePreview().IsValid);
            Assert.That(vm2.State.SelectedPlacement.LocalPose.Position.X, Is.EqualTo(5f).Within(0.01f));
            Assert.IsTrue(vm2.Undo());
            Assert.That(vm2.State.SelectedPlacement.LocalPose.Position.X, Is.EqualTo(2f).Within(0.01f), "Single Undo must revert entire drag gesture!");

            // AttachedSurface editing via ViewModel
            Assert.IsTrue(vm2.SelectSurfaceParentById(tableId));
            Assert.That(vm2.TargetKind, Is.EqualTo(HubEditorTargetKind.AttachedSurface));
            Assert.IsTrue(vm2.PlaceInActiveTarget("boss_trophy").IsValid);
            Assert.IsTrue(vm2.MoveSelectedByGridDelta(+1, 0).IsValid);

            // I03: Revoking stock after saving a preset causes TryApplyPreset & TryCommit to reject!
            Assert.IsTrue(s2.TrySavePreset("p_trophy", "奖杯方案").IsValid);
            stock.SetCount("boss_trophy", 0);
            Assert.That(s2.TryCommit(out _).Reason, Is.EqualTo(PlacementFailureReason.InsufficientStock));
            Assert.That(s2.TryApplyPreset("p_trophy").Reason, Is.EqualTo(PlacementFailureReason.InsufficientStock));

            // I36: Clicking already-active preset does NOT discard unsaved edits
            stock.SetCount("boss_trophy", 1);
            Assert.IsTrue(vm2.SelectSlotById("wall_banner_a"));
            Assert.IsTrue(vm2.PlaceInSelectedSlot("blood_banner").IsValid);
            Assert.IsTrue(vm2.SelectPreset("p_trophy")); // active preset is already p_trophy -> must preserve banner!
            Assert.IsNotNull(s2.WorkingDocument.Rooms["baseship_main"].FindInSlot("wall_banner_a"));
        }
    }
}
