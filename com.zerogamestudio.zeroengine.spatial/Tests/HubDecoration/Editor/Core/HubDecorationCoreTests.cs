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
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncode(badSnap, out _, out _));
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

        [Test]
        public void AstraR2Regression_AllCoreAndViewModelFindings()
        {
            var (room, catalog) = CreateSampleSetup();
            var stock = UnlockAllDecorationOwnershipProvider.Instance;
            var store = new InMemoryHubLayoutStore();

            // C02: Invalid overlay mode rejected at edit entry and document codec
            var sC02 = new HubEditSession(new[] { room }, catalog, stock, store, new HubLayoutDocument());
            Assert.IsFalse(sC02.TrySetFestivalOverlayMode((HubFestivalOverlayMode)3).IsValid);
            Assert.IsFalse(sC02.TrySetFestivalOverlayMode((HubFestivalOverlayMode)255).IsValid);
            var badDoc = new HubLayoutDocument { FestivalOverlayMode = (HubFestivalOverlayMode)3 };
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncodeDocument(badDoc, out _, out _));

            // C03: Duplicate active ID + preserved ID does not silently drop active child; deleted parent's preserved child never rebinds to unrelated new parent
            var recCatalog = new HubDecorationCatalog(new[]
            {
                new DecorationSpec("chair", "Chair", "f", new[] { "floor" }, HubPlacementMask.Slot | HubPlacementMask.Zone, HubVec3.One),
                new DecorationSpec("table", "Table", "f", new[] { "floor" }, HubPlacementMask.Slot | HubPlacementMask.Zone, new HubVec3(2f, 1f, 2f), providedSurfaceTag: "table_top", surfaceBoundsSize: new HubVec3(2f, 1f, 2f)),
                new DecorationSpec("cup", "Cup", "s", new[] { "small" }, HubPlacementMask.AttachedSurface, new HubVec3(0.4f, 0.4f, 0.4f), requiredSurfaceTags: new[] { "table_top" })
            });
            var dupDoc = new HubLayoutDocument();
            var dupRoom = dupDoc.GetOrCreateRoom("r1");
            dupRoom.Placements.Add(new DecorationPlacement("dup", HubPlacementKind.Slot, "s1", "chair", HubLocalPose.Identity));
            dupRoom.Placements.Add(new DecorationPlacement("child_cup", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, parentPlacementId: "dup"));
            dupRoom.PreservedUnknownPlacements.Add(new DecorationPlacement("dup", HubPlacementKind.Slot, "s2", "table", HubLocalPose.Identity));
            dupDoc.ReconcileWithCatalog(recCatalog);
            var cupAfter = dupRoom.FindByPlacementId("child_cup");
            Assert.IsNotNull(cupAfter, "Active child must remap to compatible restored surface parent instead of staying dangling on chair.");
            Assert.That(cupAfter.ParentPlacementId, Is.Not.EqualTo("dup"), "Cup must remap to the renamed restored table parent.");

            // Orphan preserved child must NOT rebind when parent is removed and a later unrelated parent is added
            var partialCatalog = new HubDecorationCatalog(new[]
            {
                new DecorationSpec("table", "Table", "f", new[] { "floor" }, HubPlacementMask.Slot, new HubVec3(2f, 1f, 2f), providedSurfaceTag: "table_top", surfaceBoundsSize: new HubVec3(2f, 1f, 2f))
            });
            var rRebind = new HubRoomDescriptor("r1", slots: new[]
            {
                new HubSlotDescriptor("s1", allowedTags: new[] { "floor" }),
                new HubSlotDescriptor("s2", allowedTags: new[] { "floor" })
            });
            var rebindDoc = new HubLayoutDocument();
            var rebindRoom = rebindDoc.GetOrCreateRoom("r1");
            rebindRoom.Placements.Add(new DecorationPlacement("r1_p0001", HubPlacementKind.Slot, "s1", "table", HubLocalPose.Identity));
            rebindRoom.PreservedUnknownPlacements.Add(new DecorationPlacement("r1_p0002", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, parentPlacementId: "r1_p0001"));
            var sRebind = new HubEditSession(new[] { rRebind }, partialCatalog, stock, null, rebindDoc);
            Assert.IsFalse(sRebind.TryRemove("r1", "r1_p0001", HubParentRemovePolicy.BlockIfHasChildren).IsValid, "Parent with preserved unknown child must reject non-cascade remove.");
            Assert.IsTrue(sRebind.TryRemove("r1", "r1_p0001", HubParentRemovePolicy.CascadeRemoveChildren).IsValid);
            Assert.That(sRebind.WorkingDocument.Rooms["r1"].PreservedUnknownPlacements.Count, Is.EqualTo(1));
            Assert.That(sRebind.WorkingDocument.Rooms["r1"].PreservedUnknownPlacements[0].ParentPlacementId, Does.StartWith("__orphaned__:"));
            Assert.IsTrue(sRebind.TryPlace("r1", HubPlacementKind.Slot, "s2", "table", HubLocalPose.Identity, out _).IsValid);
            var placedNew = sRebind.WorkingDocument.Rooms["r1"].FindInSlot("s2");
            Assert.That(placedNew.PlacementId, Is.Not.EqualTo("r1_p0001"), "Sequence high-water mark must not collide with removed/preserved IDs.");
            sRebind.WorkingDocument.ReconcileWithCatalog(recCatalog);
            Assert.IsNull(sRebind.WorkingDocument.Rooms["r1"].FindByPlacementId("r1_p0002"), "Quarantined orphan child must never silently rebind onto unrelated new parent.");

            // R2-01: Legacy onCommit callback on clean session with write-protected store fails CommitAndClose
            var wpStore = new InMemoryHubLayoutStore { IsWriteProtected = true };
            var sWp = new HubEditSession(new[] { room }, catalog, stock, wpStore, new HubLayoutDocument());
            bool wpClosed = false;
            var vmWp = new HubDecorationEditorViewModel(room, sWp, catalog, stock,
                onCommit: s => s.TryCommit(out _),
                onRequestClose: _ => wpClosed = true);
            Assert.IsFalse(vmWp.CommitAndClose(), "Clean session with write-protected legacy onCommit must fail and stay open.");
            Assert.IsFalse(wpClosed);

            // R2-03: Modifying an unregistered room via preset/commit is rejected while untouched historical room is kept
            var docUnreg = new HubLayoutDocument();
            var otherRoom = docUnreg.GetOrCreateRoom("catbar_main");
            otherRoom.Placements.Add(new DecorationPlacement("hist_1", HubPlacementKind.Slot, "bar_s1", "star_lantern", HubLocalPose.Identity));
            var sUnreg = new HubEditSession(new[] { room }, catalog, stock, null, docUnreg);
            Assert.IsTrue(sUnreg.TryCommit(out _).IsValid, "Untouched unregistered room must pass commit.");
            var sneakyPreset = new HubLayoutPreset("sneaky", "Sneaky");
            var sneakyRoom = new HubRoomLayout("catbar_main");
            sneakyRoom.Placements.Add(new DecorationPlacement("bad_1", HubPlacementKind.Slot, "bar_s1", "star_lantern", HubLocalPose.Identity));
            sneakyRoom.Placements.Add(new DecorationPlacement("bad_2", HubPlacementKind.Slot, "bar_s1", "star_lantern", HubLocalPose.Identity));
            sneakyPreset.Rooms["catbar_main"] = sneakyRoom;
            sUnreg.WorkingDocument.Presets["sneaky"] = sneakyPreset;
            Assert.IsFalse(sUnreg.TryApplyPreset("sneaky").IsValid, "Preset mutating unregistered room must be rejected.");

            // R2-04: Inverted AttachedSurface child Euler=(180,0,0) has Min.Y=-1 -> rejected!
            var surfSession = new HubEditSession(new[] { room }, catalog, stock, null, new HubLayoutDocument());
            Assert.IsTrue(surfSession.TryPlace("baseship_main", HubPlacementKind.Zone, "lounge_grid", "oak_table", new HubLocalPose(new HubVec3(2f, 0f, 2f)), out var tblPlacement).IsValid);
            string tblId = tblPlacement.PlacementId;
            var invertedPose = new HubLocalPose(HubVec3.Zero, new HubVec3(180f, 0f, 0f), HubVec3.One);
            Assert.IsFalse(surfSession.TryPlace("baseship_main", HubPlacementKind.AttachedSurface, "", "boss_trophy", invertedPose, out _, parentPlacementId: tblId).IsValid);

            // R2-05 & R2-06 & R2-09: Multi-item Track/Surface + exact method-group source compat + Free3D X/Z axis cycling
            var freeRoom = new HubRoomDescriptor("free_r",
                slots: new[] { new HubSlotDescriptor("locked_fest", allowedTags: new[] { "floor" }, isPlayerEditable: false) },
                tracks: new[] { new HubTrackDescriptor("long_track", new HubVec3(0f, 0f, 0f), new HubVec3(10f, 0f, 0f), allowedTags: new[] { "lantern", "floor" }, snapStep: 1f) },
                zones: new[] { new HubZoneDescriptor("vol3d", new HubBounds3(new HubVec3(0f, 0f, 0f), new HubVec3(10f, 6f, 10f)), HubZoneOrientation.Volume3D, allowedTags: new[] { "floor", "table", "lantern" }, gridCellSize: 1f, rotationMode: HubRotationMode.Free3D, allowStacking: true) });
            var sFree = new HubEditSession(new[] { freeRoom }, catalog, stock, null, new HubLayoutDocument());
            var vmFree = new HubDecorationEditorViewModel(freeRoom, sFree, catalog, stock);

            // R2-06 source compatibility checks (must bind exact method groups & null overload without CS0123/CS0121)
            Func<string, bool> selectPresetCompat = vmFree.SelectPreset;
            Func<PlacementValidationResult> rotateCompat = vmFree.RotateSelectedStep;
            Assert.IsNotNull(selectPresetCompat);
            Assert.IsNotNull(rotateCompat);
            Assert.That(sFree.WorkingDocument.CountGlobalPlacements("star_lantern", null), Is.EqualTo(0));

            // R2-31: Non-editable slot rejects both direct TryPlace and VM PlaceInActiveTarget
            Assert.IsFalse(sFree.TryPlace("free_r", HubPlacementKind.Slot, "locked_fest", "star_lantern", HubLocalPose.Identity, out _).IsValid);
            Assert.IsTrue(vmFree.SelectSlotById("locked_fest"));
            Assert.IsFalse(vmFree.PlaceInActiveTarget("star_lantern").IsValid);

            // R2-05: Place 2 items on the same track using StartPlaceNewOnActiveTarget
            Assert.IsTrue(vmFree.SelectTrackById("long_track", 1f));
            Assert.IsTrue(vmFree.PlaceInActiveTarget("star_lantern").IsValid);
            string firstTrackItem = vmFree.SelectedPlacementId;
            vmFree.StartPlaceNewOnActiveTarget();
            Assert.IsTrue(vmFree.PlaceInActiveTarget("star_lantern").IsValid);
            Assert.That(vmFree.State.TrackPlacements.Count, Is.EqualTo(2), "Must support placing multiple items on the same track.");

            string secondTrackItem = vmFree.SelectedPlacementId;
            Assert.AreNotEqual(firstTrackItem, secondTrackItem);
            var beforeCycle = sFree.HistoryVersion;
            vmFree.SelectNextSlot();
            Assert.AreEqual(firstTrackItem, vmFree.SelectedPlacementId);
            vmFree.SelectPreviousSlot();
            Assert.AreEqual(secondTrackItem, vmFree.SelectedPlacementId);
            Assert.IsTrue(vmFree.PlaceInActiveTrack(" STAR_LANTERN ").IsValid);
            Assert.AreEqual(beforeCycle, sFree.HistoryVersion, "Cycling and duplicate placement must not create edits.");

            // R2-09: Free3D axis cycling rotates X and Z axes (0=Y, 1=X, 2=Z)
            Assert.IsTrue(vmFree.SelectZoneById("vol3d", new HubVec3(3f, 2f, 3f)));
            Assert.IsTrue(vmFree.PlaceInActiveTarget("star_lantern").IsValid);
            Assert.IsTrue(vmFree.State.CanCycleRotationAxis);
            Assert.That(vmFree.SelectedFree3DAxis, Is.EqualTo(0));
            vmFree.CycleFree3DRotationAxis();
            Assert.That(vmFree.SelectedFree3DAxis, Is.EqualTo(1));
            Assert.IsTrue(vmFree.RotateSelectedStep().IsValid);
            Assert.That(vmFree.State.SelectedPlacement.LocalPose.EulerAngles.X, Is.EqualTo(90f).Within(0.1f));
            vmFree.CycleFree3DRotationAxis();
            Assert.That(vmFree.SelectedFree3DAxis, Is.EqualTo(2));
            Assert.IsTrue(vmFree.RotateSelectedStep().IsValid);
            Assert.That(vmFree.State.SelectedPlacement.LocalPose.EulerAngles.Z, Is.EqualTo(90f).Within(0.1f));

            // R2-10: Vertical track [0..10] projects real rotated AABB (height=4 at Y=7 exceeds 10 -> rejected; Y=3 overlaps Y=6 -> rejected)
            var tallCatalog = new HubDecorationCatalog(new[]
            {
                new DecorationSpec("tall_pole", "Tall", "f", new[] { "rail" }, HubPlacementMask.Track, new HubVec3(1f, 4f, 1f)),
                new DecorationSpec("unit_box", "Box", "f", new[] { "rail" }, HubPlacementMask.Track, HubVec3.One)
            });
            var vTrack = new HubTrackDescriptor("v_rail", new HubVec3(0f, 0f, 0f), new HubVec3(0f, 10f, 0f), allowedTags: new[] { "rail" }, festivalPolicy: HubSlotFestivalPolicy.FestivalOverridesPersonal);
            var vRoom = new HubRoomDescriptor("v_room", tracks: new[] { vTrack });
            var sV = new HubEditSession(new[] { vRoom }, tallCatalog, stock, null, new HubLayoutDocument());
            Assert.IsFalse(sV.TryPlace("v_room", HubPlacementKind.Track, "v_rail", "tall_pole", new HubLocalPose(new HubVec3(0f, 7f, 0f)), out _).IsValid, "Height-4 bottom-pivot pole at Y=7 reaches Y=11 > 10.");
            Assert.IsTrue(sV.TryPlace("v_room", HubPlacementKind.Track, "v_rail", "tall_pole", new HubLocalPose(new HubVec3(0f, 3f, 0f)), out _).IsValid);
            Assert.IsFalse(sV.TryPlace("v_room", HubPlacementKind.Track, "v_rail", "unit_box", new HubLocalPose(new HubVec3(0f, 6f, 0f)), out _).IsValid, "Unit box at Y=6 overlaps pole [3..7].");
            var vFest = new HubFestivalLayerInput("christmas", false, "", new[]
            {
                new HubFestivalDecorationEntry("f_box", HubPlacementKind.Track, "v_rail", "unit_box", new HubLocalPose(new HubVec3(0f, 6f, 0f)))
            });
            var vComp = HubLayerComposer.Compose(vRoom, sV.WorkingDocument.Rooms["v_room"], vFest, HubFestivalOverlayMode.BlendWithPolicy, tallCatalog);
            Assert.That(vComp.SuspendedPersonalEntries.Count, Is.EqualTo(1), "Composer must suspend personal pole overlapping festival box on vertical track.");

            // R2-11: Rotated slot anchor (Y=90 deg, localOffset=(1,0,0) -> room (0,0,-1)) detects shared conflict group with Zone!
            var rotRoom = new HubRoomDescriptor("rot_r",
                slots: new[] { new HubSlotDescriptor("rot_s", allowedTags: new[] { "floor" }, anchorLocalPosition: new HubVec3(0f, 0f, -1f), anchorEulerAngles: new HubVec3(0f, 90f, 0f), spatialConflictGroup: "deck") },
                zones: new[] { new HubZoneDescriptor("rot_z", new HubBounds3(new HubVec3(-4f, 0f, -4f), new HubVec3(4f, 0f, 4f)), HubZoneOrientation.FloorXZ, allowedTags: new[] { "floor" }, spatialConflictGroup: "deck") });
            var sRot = new HubEditSession(new[] { rotRoom }, catalog, stock, null, new HubLayoutDocument());
            Assert.IsTrue(sRot.TryPlace("rot_r", HubPlacementKind.Slot, "rot_s", "star_lantern", HubLocalPose.Identity, out _).IsValid);
            Assert.IsFalse(sRot.TryPlace("rot_r", HubPlacementKind.Zone, "rot_z", "star_lantern", new HubLocalPose(new HubVec3(0f, 0f, -1f)), out _).IsValid, "Zone item at rotated slot center must collide.");

            // R2-12: Failed move does NOT clear selection Redo stack
            var sRedo = new HubEditSession(new[] { room }, catalog, stock, null, new HubLayoutDocument());
            var vmRedo = new HubDecorationEditorViewModel(room, sRedo, catalog, stock);
            Assert.IsTrue(vmRedo.SelectZoneById("lounge_grid", new HubVec3(1f, 0f, 1f)));
            Assert.IsTrue(vmRedo.PlaceInActiveTarget("star_lantern").IsValid);
            string idA = vmRedo.SelectedPlacementId;
            Assert.IsTrue(vmRedo.SetGridCursor("lounge_grid", new HubVec3(5f, 0f, 1f), clearSelectedPlacement: true));
            Assert.IsTrue(vmRedo.PlaceInActiveTarget("star_lantern").IsValid);
            string idB = vmRedo.SelectedPlacementId;
            Assert.IsTrue(vmRedo.Undo());
            Assert.IsTrue(vmRedo.SelectPlacementById(idA));
            // Out-of-bounds move fails -> MUST NOT wipe Redo stack!
            Assert.IsFalse(vmRedo.MoveSelectedByGridDelta(-50, 0).IsValid);
            Assert.IsTrue(vmRedo.State.CanRedo);
            Assert.IsTrue(vmRedo.Redo());
            Assert.That(vmRedo.SelectedPlacementId, Is.EqualTo(idB), "Redo must restore selection to B even after a failed move on A.");

            // R2-13 & R2-14: PreviewMove validates subtree + __card_preview__ real ID does not poison cards + Slot same-item preserves children
            var noStackRoom = new HubRoomDescriptor("ns_r",
                slots: new[] { new HubSlotDescriptor("s_tbl", allowedTags: new[] { "floor" }) },
                zones: new[]
                {
                    new HubZoneDescriptor("z_yes", new HubBounds3(new HubVec3(0f, 0f, 0f), new HubVec3(5f, 0f, 5f)), HubZoneOrientation.FloorXZ, allowedTags: new[] { "floor" }, allowStacking: true),
                    new HubZoneDescriptor("z_no", new HubBounds3(new HubVec3(6f, 0f, 0f), new HubVec3(11f, 0f, 5f)), HubZoneOrientation.FloorXZ, allowedTags: new[] { "floor" }, allowStacking: false)
                });
            var nsDoc = new HubLayoutDocument();
            nsDoc.GetOrCreateRoom("ns_r").Placements.Add(new DecorationPlacement("__card_preview__", HubPlacementKind.Zone, "z_yes", "table", new HubLocalPose(new HubVec3(1f, 0f, 1f))));
            nsDoc.GetOrCreateRoom("ns_r").Placements.Add(new DecorationPlacement("cup_on_tbl", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, parentPlacementId: "__card_preview__"));
            var sNs = new HubEditSession(new[] { noStackRoom }, recCatalog, stock, null, nsDoc);
            var vmNs = new HubDecorationEditorViewModel(noStackRoom, sNs, recCatalog, stock);
            Assert.IsTrue(vmNs.SelectPlacementById("__card_preview__"));
            Assert.IsFalse(vmNs.PreviewMoveSelectedToZonePosition("z_no", new HubVec3(8f, 0f, 2f)).IsValid, "Move preview must validate stacked children against destination zone allowStacking=false.");
            Assert.IsTrue(vmNs.SelectSlotById("s_tbl"));
            bool tblCanPlaceOnCard = false;
            foreach (var item in vmNs.State.VisibleItems)
                if (item.DecorationId == "table") tblCanPlaceOnCard = item.CanPlace;
            Assert.IsTrue(tblCanPlaceOnCard, "Real placement named __card_preview__ must not poison catalog card CanPlace.");
            Assert.IsTrue(vmNs.PlaceInSelectedSlot("table").IsValid);
            string slotTblId = sNs.WorkingDocument.Rooms["ns_r"].FindInSlot("s_tbl").PlacementId;
            Assert.IsTrue(sNs.TryPlace("ns_r", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, out _, parentPlacementId: slotTblId).IsValid);
            Assert.IsTrue(vmNs.PlaceInSelectedSlot("table").IsValid);
            int childCountAfter = 0;
            foreach (var p in sNs.WorkingDocument.Rooms["ns_r"].Placements)
                if (string.Equals(p.ParentPlacementId, slotTblId, StringComparison.OrdinalIgnoreCase)) childCountAfter++;
            Assert.That(childCountAfter, Is.EqualTo(1), "Re-clicking already-equipped Slot item must preserve stacked children.");

            // R2-26: Pending guest enforces exact epoch and idempotent re-entry keeps revision fence
            var auth = new HubPresentationAuthorityController();
            Assert.IsTrue(auth.EnterGuestPending(10));
            var snap10 = new HubPresentationSnapshot(12, "host", "", false, Array.Empty<HubRoomSnapshot>());
            Assert.That(auth.ApplyRemoteSnapshot(11, snap10), Is.EqualTo(HubSnapshotApplyOutcome.RejectedStaleEpoch));
            Assert.That(auth.ApplyRemoteSnapshot(10, snap10), Is.EqualTo(HubSnapshotApplyOutcome.Applied));
            Assert.IsTrue(auth.EnterGuestPending(10));
            var snapOld = new HubPresentationSnapshot(2, "host", "", false, Array.Empty<HubRoomSnapshot>());
            Assert.That(auth.ApplyRemoteSnapshot(10, snapOld), Is.EqualTo(HubSnapshotApplyOutcome.RejectedStaleRevision));

            // R2-27 / I26: 120-byte legacy PlacementId succeeds AND encodes into snapshot (derived InstanceKey <= 256B), while 129-byte ID is rejected
            string id120 = new string('a', 120);
            string id129 = new string('a', 129);
            Assert.IsFalse(sV.TryPlace("v_room", HubPlacementKind.Track, "v_rail", "unit_box", new HubLocalPose(new HubVec3(0f, 1f, 0f)), out _, explicitPlacementId: id129).IsValid);
            Assert.IsTrue(sV.TryPlace("v_room", HubPlacementKind.Track, "v_rail", "unit_box", new HubLocalPose(new HubVec3(0f, 1f, 0f)), out _, explicitPlacementId: id120).IsValid);
            Assert.IsFalse(sRot.TryPlace("rot_r", HubPlacementKind.Slot, "rot_s", "star_lantern", HubLocalPose.Identity, out _, parentPlacementId: "dangling_parent").IsValid);

            var snapEmptyTarget = new HubPresentationSnapshot(1, "h", "", false, new[]
            {
                new HubRoomSnapshot("r", "", new[] { new HubSnapshotEntry("k1", HubPlacementKind.Zone, "", "", "star_lantern", "", HubLocalPose.Identity, HubEntrySourceLayer.Personal) })
            });
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncode(snapEmptyTarget, out _, out _));

            var snapBadFestKey = new HubPresentationSnapshot(1, "h", "christmas", false, new[]
            {
                new HubRoomSnapshot("r", "", new[] { new HubSnapshotEntry("k1", HubPlacementKind.Slot, "s1", "", "festival: :tree", "", HubLocalPose.Identity, HubEntrySourceLayer.Festival, HubAssetRefKind.FestivalPrefab) })
            });
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncode(snapBadFestKey, out _, out _));

            var snapOffWithFest = new HubPresentationSnapshot(1, "h", "", false, new[]
            {
                new HubRoomSnapshot("r", "", new[] { new HubSnapshotEntry("k1", HubPlacementKind.Slot, "s1", "", "festival:christmas:tree", "", HubLocalPose.Identity, HubEntrySourceLayer.Festival, HubAssetRefKind.FestivalPrefab) }, HubFestivalOverlayMode.Off)
            });
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncode(snapOffWithFest, out _, out _));
            Assert.That(snapOffWithFest.ToResolvedComposition("r").Entries.Count, Is.EqualTo(0));
            Assert.Throws<NotSupportedException>(() => ((IList<HubRoomSnapshot>)snapOffWithFest.Rooms).Clear());

            // R2-30: Legacy CustomApply partial failure rolls back cleanly and returns false
            var sLeg = new HubEditSession(new[] { room }, catalog, stock, null, new HubLayoutDocument());
            var legPresets = new[]
            {
                new HubEditorPresetSlot("broken_legacy", "Broken", session =>
                {
                    session.TryClearRoom("baseship_main");
                    session.TryPlace("baseship_main", HubPlacementKind.Slot, "hero_center", "star_lantern", HubLocalPose.Identity, out _);
                    session.TryPlace("baseship_main", HubPlacementKind.Slot, "nonexistent_slot", "star_lantern", HubLocalPose.Identity, out _);
                })
            };
            var vmLeg = new HubDecorationEditorViewModel(room, sLeg, catalog, stock, presetSlots: legPresets);
            Assert.IsFalse(vmLeg.SelectPreset("broken_legacy"), "Legacy CustomApply with any failed mutation must fail and roll back.");
            Assert.IsFalse(sLeg.WorkingDocument.Presets.ContainsKey("broken_legacy"));
        }

        [Test]
        public void AstraR3Regression_AllCoreCodecValidationAndViewModelFindings()
        {
            var stock = UnlockAllDecorationOwnershipProvider.Instance;
            var tableSpec = new DecorationSpec("table", "Table", "Prop", new[] { "floor" }, HubPlacementMask.Slot | HubPlacementMask.Zone,
                footprintSize: new HubVec3(2f, 1f, 2f), providedSurfaceTag: "tabletop", surfaceBoundsSize: new HubVec3(2f, 2f, 2f));
            var lowShelfSpec = new DecorationSpec("low_shelf", "LowShelf", "Prop", new[] { "floor" }, HubPlacementMask.Slot,
                footprintSize: new HubVec3(3f, 1f, 3f), providedSurfaceTag: "tabletop", surfaceBoundsSize: new HubVec3(3f, 0.1f, 3f));
            var cupSpec = new DecorationSpec("cup", "Cup", "Prop", new[] { "small" }, HubPlacementMask.AttachedSurface,
                footprintSize: new HubVec3(0.4f, 0.4f, 0.4f), requiredSurfaceTags: new[] { "tabletop" });
            var unitSpec = new DecorationSpec("unit_box", "Unit", "Prop", new[] { "floor" }, HubPlacementMask.Slot | HubPlacementMask.Track | HubPlacementMask.Zone,
                footprintSize: new HubVec3(1f, 1f, 1f), supportedVariants: new[] { "warm", "gold" });
            var fullCat = new HubDecorationCatalog(new[] { tableSpec, lowShelfSpec, cupSpec, unitSpec });

            // C03: Two ACTIVE compatible parents with duplicate ID 'dup' -> cup is quarantined (not claimed by either!), deleting either table keeps cup preserved!
            var docDupActive = new HubLayoutDocument();
            var rDup = docDupActive.GetOrCreateRoom("r");
            rDup.Placements.Add(new DecorationPlacement("dup", HubPlacementKind.Slot, "a", "table", HubLocalPose.Identity));
            rDup.Placements.Add(new DecorationPlacement("dup", HubPlacementKind.Slot, "b", "table", HubLocalPose.Identity));
            rDup.Placements.Add(new DecorationPlacement("cup1", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, parentPlacementId: "dup"));
            docDupActive.ReconcileWithCatalog(fullCat);
            Assert.That(rDup.Placements.Count, Is.EqualTo(2), "Ambiguous child must be quarantined rather than silently claimed by either active duplicate parent.");
            Assert.That(rDup.PreservedUnknownPlacements.Count, Is.EqualTo(1));
            Assert.That(rDup.PreservedUnknownPlacements[0].ParentPlacementId, Does.StartWith("__ambiguous__:"));

            // C03 (active + restored compatible parents): ALSO quarantined!
            var docDupMix = new HubLayoutDocument();
            var rMix = docDupMix.GetOrCreateRoom("r");
            rMix.Placements.Add(new DecorationPlacement("dup", HubPlacementKind.Slot, "a", "table", HubLocalPose.Identity));
            rMix.PreservedUnknownPlacements.Add(new DecorationPlacement("dup", HubPlacementKind.Slot, "b", "table", HubLocalPose.Identity));
            rMix.PreservedUnknownPlacements.Add(new DecorationPlacement("cup1", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, parentPlacementId: "dup"));
            docDupMix.ReconcileWithCatalog(fullCat);
            Assert.That(rMix.Placements.Count, Is.EqualTo(2));
            Assert.That(rMix.PreservedUnknownPlacements.Count, Is.EqualTo(1));
            Assert.That(rMix.PreservedUnknownPlacements[0].ParentPlacementId, Does.StartWith("__ambiguous__:"));

            // I01: Partial DLC missing (table present + cup missing, AND table missing + cup present) both commit cleanly!
            var rSimple = new HubRoomDescriptor("r", slots: new[] { new HubSlotDescriptor("a", allowedTags: new[] { "floor" }), new HubSlotDescriptor("b", allowedTags: new[] { "floor" }) });
            var dlcDoc = new HubLayoutDocument();
            dlcDoc.GetOrCreateRoom("r").Placements.Add(new DecorationPlacement("t1", HubPlacementKind.Slot, "a", "table", HubLocalPose.Identity));
            dlcDoc.GetOrCreateRoom("r").Placements.Add(new DecorationPlacement("c1", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, parentPlacementId: "t1"));

            var tableOnlyCat = new HubDecorationCatalog(new[] { tableSpec, unitSpec });
            var sTableOnly = new HubEditSession(new[] { rSimple }, tableOnlyCat, stock, null, dlcDoc);
            Assert.IsTrue(sTableOnly.TryCommit(out var committedTableOnly).IsValid, "Missing DLC child must not block re-committing active parent.");
            Assert.That(committedTableOnly.Rooms["r"].PreservedUnknownPlacements.Count, Is.EqualTo(1));

            var cupOnlyCat = new HubDecorationCatalog(new[] { cupSpec, unitSpec });
            var sCupOnly = new HubEditSession(new[] { rSimple }, cupOnlyCat, stock, null, dlcDoc);
            Assert.IsTrue(sCupOnly.TryCommit(out var committedCupOnly).IsValid, "Missing DLC parent must quarantine known dependent child so rest of room commits.");
            Assert.That(committedCupOnly.Rooms["r"].Placements.Count, Is.EqualTo(0));
            Assert.That(committedCupOnly.Rooms["r"].PreservedUnknownPlacements.Count, Is.EqualTo(2));
            committedCupOnly.ReconcileWithCatalog(fullCat);
            Assert.That(committedCupOnly.Rooms["r"].Placements.Count, Is.EqualTo(2), "When DLC parent returns, both parent and child restore together.");

            // R2-03: Preset omitting unregistered room 'away' preserves 'away' (never drops it!), and direct ValidateDocument rejects deleting unregistered room!
            var baseWithAway = new HubLayoutDocument();
            baseWithAway.GetOrCreateRoom("r").Placements.Add(new DecorationPlacement("r_p1", HubPlacementKind.Slot, "a", "unit_box", HubLocalPose.Identity));
            baseWithAway.GetOrCreateRoom("away").Placements.Add(new DecorationPlacement("away_p1", HubPlacementKind.Slot, "x", "unit_box", HubLocalPose.Identity));
            var partialPreset = new HubLayoutPreset("p_only_r", "Only R");
            partialPreset.Rooms["r"] = new HubRoomLayout("r");
            baseWithAway.Presets["p_only_r"] = partialPreset;
            var sPreset = new HubEditSession(new[] { rSimple }, fullCat, stock, null, baseWithAway);
            Assert.IsTrue(sPreset.TryApplyPreset("p_only_r").IsValid);
            Assert.IsTrue(sPreset.WorkingDocument.TryGetRoom("away", out var preservedAway) && preservedAway.Placements.Count == 1,
                "Applying a preset that omits an unregistered room must preserve that room intact.");
            var deletedAwayDoc = baseWithAway.Clone();
            deletedAwayDoc.Rooms.Remove("away");
            Assert.That(HubPlacementValidator.ValidateDocument(deletedAwayDoc, new Dictionary<string, HubRoomDescriptor> { ["r"] = rSimple }, fullCat, stock, baseWithAway).Reason,
                Is.EqualTo(PlacementFailureReason.UnknownRoom), "ValidateDocument must reject deleting an unregistered room.");

            // I02: Mismatched Rooms/Presets dictionary keys rejected on encode (no silent overwrite)
            var badDictDoc = new HubLayoutDocument();
            badDictDoc.Rooms["one"] = new HubRoomLayout("r", "themeA");
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncodeDocument(badDictDoc, out _, out _));

            // I03: Legacy onCommit callback that performs ZERO TryCommit attempts fails CommitAndClose!
            var sZero = new HubEditSession(new[] { rSimple }, fullCat, stock, null, new HubLayoutDocument());
            using (var vmZero = new HubDecorationEditorViewModel(rSimple, sZero, fullCat, stock, onCommit: _ => { }))
            {
                Assert.IsFalse(vmZero.CommitAndClose(), "Zero-commit legacy callback must not report success.");
            }

            // I06: Positive shelf height 0.1 strictly rejects 0.4 tall cup (not clamped to 0.5!)
            var sShelf = new HubEditSession(new[] { rSimple }, fullCat, stock, null, new HubLayoutDocument());
            Assert.IsTrue(sShelf.TryPlace("r", HubPlacementKind.Slot, "a", "low_shelf", HubLocalPose.Identity, out var shelfP).IsValid);
            Assert.That(sShelf.TryPlace("r", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, out _, parentPlacementId: shelfP.PlacementId).Reason,
                Is.EqualTo(PlacementFailureReason.OutOfBounds));

            // I07 & I08: Bounded 20M track scan finishes instantly & 2x2 surface finds valid open spot (not out-of-bounds corner)
            var bigTrackRoom = new HubRoomDescriptor("tr_r",
                slots: new[] { new HubSlotDescriptor("s1", allowedTags: new[] { "floor" }) },
                tracks: new[] { new HubTrackDescriptor("long_t", new HubVec3(0f, 0f, 0f), new HubVec3(20000000f, 0f, 0f), "Long", snapStep: 1f, allowedTags: new[] { "floor" }) });
            var sBigT = new HubEditSession(new[] { bigTrackRoom }, fullCat, stock, null, new HubLayoutDocument());
            Assert.IsTrue(sBigT.TryPlace("tr_r", HubPlacementKind.Track, "long_t", "unit_box", new HubLocalPose(new HubVec3(10f, 0f, 0f)), out _).IsValid);
            Assert.IsTrue(sBigT.TryPlace("tr_r", HubPlacementKind.Slot, "s1", "table", HubLocalPose.Identity, out var surfTbl).IsValid);
            Assert.IsTrue(sBigT.TryPlace("tr_r", HubPlacementKind.AttachedSurface, "", "cup", new HubLocalPose(new HubVec3(-0.5f, 0f, 0f)), out _, parentPlacementId: surfTbl.PlacementId).IsValid);
            using (var vmBigT = new HubDecorationEditorViewModel(bigTrackRoom, sBigT, fullCat, stock))
            {
                Assert.IsTrue(vmBigT.SelectTrackById("long_t"));
                vmBigT.StartPlaceNewOnActiveTarget(); // Must return promptly without ULP stall!
                Assert.IsTrue(vmBigT.SelectSurfaceParentById(surfTbl.PlacementId));
                vmBigT.StartPlaceNewOnActiveTarget();
                Assert.IsTrue(vmBigT.PlaceInActiveTarget("cup").IsValid, "Surface open cursor must find a valid interior position on 2x2 table.");
            }

            // I09: ValidatePlacement with null 6th argument compiles unambiguously
            Assert.IsTrue(HubPlacementValidator.ValidatePlacement(rSimple, new HubLayoutDocument(), fullCat, stock,
                new DecorationPlacement("ok1", HubPlacementKind.Slot, "a", "unit_box", HubLocalPose.Identity), null).IsValid);

            // I12: Non-uniform anchor scale (3,1,1) + child Y-rotation 90 deg computes exact room footprint (detects overlap at X=1.2)
            var nonUnifRoom = new HubRoomDescriptor("nu_r",
                slots: new[] { new HubSlotDescriptor("nu_s", allowedTags: new[] { "floor" }, rotationMode: HubRotationMode.Step90Yaw, anchorScale: new HubVec3(3f, 1f, 1f), spatialConflictGroup: "g") },
                zones: new[] { new HubZoneDescriptor("nu_z", new HubBounds3(new HubVec3(-5f, 0f, -5f), new HubVec3(5f, 0f, 5f)), HubZoneOrientation.FloorXZ, allowedTags: new[] { "floor" }, spatialConflictGroup: "g") });
            var sNu = new HubEditSession(new[] { nonUnifRoom }, fullCat, stock, null, new HubLayoutDocument());
            Assert.IsTrue(sNu.TryPlace("nu_r", HubPlacementKind.Slot, "nu_s", "unit_box", new HubLocalPose(HubVec3.Zero, new HubVec3(0f, 90f, 0f), HubVec3.One), out _).IsValid);
            // Under anchor scale (3,1,1), a 1x1x1 unit box spans X=[-1.5, +1.5] regardless of child Y=90 rotation -> Zone box at X=1.5 (min X=1.0) MUST collide!
            Assert.IsFalse(sNu.TryPlace("nu_r", HubPlacementKind.Zone, "nu_z", "unit_box", new HubLocalPose(new HubVec3(1.5f, 0f, 0f)), out _).IsValid,
                "Non-uniform anchor scale (3,1,1) with rotated child must detect collision at X=1.5.");

            // I13 & I14 & I16: Full undo stack selection history + VM Dispose unsubscribes + whitespace decorationId preserves children
            var zRoom = new HubRoomDescriptor("zr",
                slots: new[] { new HubSlotDescriptor("s1", allowedTags: new[] { "floor" }) },
                zones: new[] { new HubZoneDescriptor("z1", new HubBounds3(new HubVec3(0f, 0f, 0f), new HubVec3(20f, 0f, 20f)), HubZoneOrientation.FloorXZ, gridCellSize: 1f, allowedTags: new[] { "floor" }) });
            var sFull = new HubEditSession(new[] { zRoom }, fullCat, stock, null, new HubLayoutDocument(), maxUndoDepth: 4);
            var vmFull = new HubDecorationEditorViewModel(zRoom, sFull, fullCat, stock);
            Assert.IsTrue(vmFull.SelectZoneById("z1", new HubVec3(2f, 0f, 2f)));
            Assert.IsTrue(vmFull.PlaceInActiveTarget("unit_box").IsValid);
            string pA = vmFull.SelectedPlacementId;
            Assert.IsTrue(vmFull.SetGridCursor("z1", new HubVec3(10f, 0f, 2f), clearSelectedPlacement: true));
            Assert.IsTrue(vmFull.PlaceInActiveTarget("unit_box").IsValid);
            string pB = vmFull.SelectedPlacementId;
            Assert.IsTrue(vmFull.SelectPlacementById(pA));
            Assert.IsTrue(vmFull.MoveSelectedByGridDelta(1, 0).IsValid);
            Assert.IsTrue(vmFull.MoveSelectedByGridDelta(1, 0).IsValid); // Stack now at MaxUndoDepth=4
            Assert.IsTrue(vmFull.SelectPlacementById(pB));
            Assert.IsTrue(vmFull.MoveSelectedByGridDelta(1, 0).IsValid); // Evicts oldest entry while advancing HistoryVersion!
            Assert.IsTrue(vmFull.Undo());
            Assert.That(vmFull.SelectedPlacementId, Is.EqualTo(pB), "Undo after full-stack eviction must still track selection B.");
            // I16: Whitespace-suffixed decorationId on Slot must NOT delete children
            Assert.IsTrue(vmFull.SelectSlotById("s1"));
            Assert.IsTrue(vmFull.PlaceInActiveTarget("table").IsValid);
            string tId = sFull.WorkingDocument.Rooms["zr"].FindInSlot("s1").PlacementId;
            Assert.IsTrue(sFull.TryPlace("zr", HubPlacementKind.AttachedSurface, "", "cup", HubLocalPose.Identity, out _, parentPlacementId: tId).IsValid);
            Assert.IsTrue(vmFull.PlaceInActiveTarget("table\r\n").IsValid);
            Assert.That(sFull.WorkingDocument.Rooms["zr"].Placements.FindAll(p => p.ParentPlacementId == tId).Count, Is.EqualTo(1));
            // I14: Dispose unsubscribes from session events
            int stateChangedAfterDispose = 0;
            vmFull.OnStateChanged += _ => stateChangedAfterDispose++;
            vmFull.Dispose();
            Assert.IsTrue(sFull.TrySetFestivalOverlayMode(HubFestivalOverlayMode.Off).IsValid);
            Assert.That(stateChangedAfterDispose, Is.EqualTo(0), "Disposed ViewModel must not continue receiving session notifications.");

            // I25, I26, I27, I29, I30, I35: Large 5-room snapshot & 97B legacy ID & Off suppressed layers & contradictory festival & direct Store check
            var legacy97Doc = new HubLayoutDocument();
            string id97 = new string('z', 97);
            legacy97Doc.GetOrCreateRoom("r").Placements.Add(new DecorationPlacement(id97, HubPlacementKind.Slot, "a", "unit_box", HubLocalPose.Identity));
            var s97 = new HubEditSession(new[] { rSimple }, fullCat, stock, null, legacy97Doc);
            Assert.IsTrue(s97.TryCommit(out _).IsValid, "Legacy 97-byte PlacementId must load and re-commit cleanly.");

            // I27: SchemaVersion=1 rejected; default(HubLocalPose) round-trips with identical ContentHash
            var badSchemaSnap = new HubPresentationSnapshot(1, "h", "", false, Array.Empty<HubRoomSnapshot>(), schemaVersion: 1);
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncode(badSchemaSnap, out _, out _));
            var defPoseSnap = new HubPresentationSnapshot(1, "h", "", false, new[]
            {
                new HubRoomSnapshot("r", "", new[] { new HubSnapshotEntry("personal:a", HubPlacementKind.Slot, "a", "", "unit_box", "", default, HubEntrySourceLayer.Personal) })
            });
            Assert.IsTrue(HubPresentationSnapshotCodec.TryEncode(defPoseSnap, out byte[] defWire, out string defErr), defErr);
            Assert.IsTrue(HubPresentationSnapshotCodec.TryDecode(defWire, out var defDecoded, out string defDecErr), defDecErr);
            Assert.That(defDecoded.ContentHash, Is.EqualTo(defPoseSnap.ContentHash));

            // I29: Off room with SuppressedLegacyLayerIds encodes & decodes cleanly!
            var offFestLayer = new HubFestivalLayerInput("christmas", true, "christmas",
                new[] { new HubFestivalDecorationEntry("tree", HubPlacementKind.Slot, "a", HubAssetRef.FestivalPrefab("christmas", "tree"), HubLocalPose.Identity, sourceLegacyLayerId: "evergreen") });
            var offComp = HubLayerComposer.Compose(rSimple, null, offFestLayer, HubFestivalOverlayMode.Off, fullCat);
            var offSnap = HubPresentationSnapshot.FromCompositions(2, "h", "", false, new[] { offComp });
            Assert.IsTrue(HubPresentationSnapshotCodec.TryEncode(offSnap, out byte[] offWire, out string offErr), offErr);
            Assert.IsTrue(HubPresentationSnapshotCodec.TryDecode(offWire, out var offDecoded, out string offDecErr), offDecErr);
            Assert.That(offDecoded.ToResolvedComposition("r").SuppressedLegacyLayerIds, Does.Contain("evergreen"));

            // I30: Contradictory FestivalPrefab festivalId vs ActiveFestivalId rejected
            var mismatchFestSnap = new HubPresentationSnapshot(1, "h", "new_year", false, new[]
            {
                new HubRoomSnapshot("r", "", new[] { new HubSnapshotEntry("festival:christmas:tree", HubPlacementKind.Slot, "a", "", "festival:christmas:tree", "", HubLocalPose.Identity, HubEntrySourceLayer.Festival, HubAssetRefKind.FestivalPrefab) })
            });
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncode(mismatchFestSnap, out _, out _));

            // I31: Legacy CustomApply calling TryApplyPreset(missing) rolls back atomically
            var sL31 = new HubEditSession(new[] { rSimple }, fullCat, stock, null, new HubLayoutDocument());
            Assert.IsTrue(sL31.TryPlace("r", HubPlacementKind.Slot, "a", "unit_box", HubLocalPose.Identity, out _).IsValid);
            var l31Res = sL31.TryExecuteTrackedAction(sb =>
            {
                sb.TryClearRoom("r");
                sb.TryApplyPreset("missing_preset_id");
            });
            Assert.IsFalse(l31Res.IsValid);
            Assert.That(sL31.WorkingDocument.Rooms["r"].Placements.Count, Is.EqualTo(1), "TrackedAction failure in TryApplyPreset must roll back TryClearRoom.");

            // I32 & I33 & I34: Localizer overrides all labels + Guest TrackPlacements reads Host comp + 91B RoomBindingId preview matches commit
            string room91 = new string('r', 91);
            var longRoom = new HubRoomDescriptor(room91,
                slots: new[] { new HubSlotDescriptor("a", allowedTags: new[] { "floor" }) },
                tracks: new[] { new HubTrackDescriptor("t1", HubVec3.Zero, new HubVec3(10f, 0f, 0f), "Rail", allowedTags: new[] { "floor" }) });
            var s91 = new HubEditSession(new[] { longRoom }, fullCat, stock, null, new HubLayoutDocument());
            using (var vm91 = new HubDecorationEditorViewModel(longRoom, s91, fullCat, stock,
                labelLocalizer: key => key == "deco:unit_box" ? "CUSTOM_UNIT" : (key == "variant:warm" ? "CUSTOM_WARM" : (key == "festival:christmas" ? "CUSTOM_XMAS" : key))))
            {
                Assert.That(vm91.LocalizeVariantLabel("warm"), Is.EqualTo("CUSTOM_WARM"));
                Assert.That(vm91.LocalizeFestivalLabel("christmas"), Is.EqualTo("CUSTOM_XMAS"));
                Assert.That(vm91.ResolveSpecTitle("unit_box"), Is.EqualTo("CUSTOM_UNIT"));
                Assert.IsTrue(vm91.PlaceInActiveTarget("unit_box").IsValid, "91-byte RoomBindingId must generate bounded PlacementId so preview & commit both succeed.");
            }
            // I33: Guest TrackPlacements must reflect empty Host composition, NOT local track items
            var guestTrackDoc = new HubLayoutDocument();
            guestTrackDoc.GetOrCreateRoom(room91).Placements.Add(new DecorationPlacement("lt1", HubPlacementKind.Track, "t1", "unit_box", new HubLocalPose(new HubVec3(2f, 0f, 0f))));
            var sGuestTrack = new HubEditSession(new[] { longRoom }, fullCat, stock, null, guestTrackDoc, authorityReader: () => HubAuthorityMode.RemoteReadOnly);
            var emptyHostComp = new ResolvedHubComposition(room91, "", "", false, HubFestivalOverlayMode.Off, Array.Empty<ResolvedDecorationEntry>(), Array.Empty<SuspendedPersonalEntry>());
            using (var vmGuestTrack = new HubDecorationEditorViewModel(longRoom, sGuestTrack, fullCat, stock, compositionReader: () => emptyHostComp))
            {
                Assert.IsTrue(vmGuestTrack.SelectTrackById("t1"));
                Assert.That(vmGuestTrack.State.TrackPlacements.Count, Is.EqualTo(0), "Guest TrackPlacements must mirror Host composition, not local layout.");
            }

            // I35: Direct Store/Codec document encoding rejects non-AttachedSurface with ParentPlacementId
            var badParentDoc = new HubLayoutDocument();
            badParentDoc.GetOrCreateRoom("r").Placements.Add(new DecorationPlacement("bad1", HubPlacementKind.Slot, "a", "unit_box", HubLocalPose.Identity, parentPlacementId: "p"));
            Assert.IsFalse(HubPresentationSnapshotCodec.TryEncodeDocument(badParentDoc, out _, out _));
        }

        [Test]
        public void V2ElevationRegression_ToastSeverity_RejectionEvent_AndCachedCatalogFiltering()
        {
            var stock = UnlockAllDecorationOwnershipProvider.Instance;
            var spec = new DecorationSpec("lamp", "Lamp", "Light", new[] { "floor" }, HubPlacementMask.Zone,
                footprintSize: new HubVec3(1f, 2f, 1f));
            var cat = new HubDecorationCatalog(new[] { spec });
            var room = new HubRoomDescriptor("r_v2",
                zones: new[]
                {
                    new HubZoneDescriptor("z1", new HubBounds3(new HubVec3(0f, 0f, 0f), new HubVec3(4f, 0f, 4f)),
                        HubZoneOrientation.FloorXZ, gridCellSize: 1f, allowedTags: new[] { "floor" })
                });

            var session = new HubEditSession(new[] { room }, cat, stock, null, new HubLayoutDocument());
            Assert.IsTrue(session.TryPlace("r_v2", HubPlacementKind.Zone, "z1", "lamp", new HubLocalPose(new HubVec3(1f, 0f, 1f)), out var p1).IsValid);
            Assert.IsTrue(session.TryPlace("r_v2", HubPlacementKind.Zone, "z1", "lamp", new HubLocalPose(new HubVec3(2f, 0f, 1f)), out var p2).IsValid);

            using var vm = new HubDecorationEditorViewModel(room, session, cat, stock);
            Assert.IsTrue(vm.SelectPlacementById(p2.PlacementId));

            string rejectedId = null;
            vm.OnPlacementActionRejected += (pid, _) => rejectedId = pid;

            // Colliding nudge -> ToastSeverity.Error (F11) AND OnPlacementActionRejected fires for tactile shake
            var res = vm.MoveSelectedByGridDelta(-1, 0);
            Assert.IsFalse(res.IsValid);
            Assert.That(vm.State.ToastSeverity, Is.EqualTo(HubEditorToastSeverity.Error));
            Assert.That(rejectedId, Is.EqualTo(p2.PlacementId));

            // Valid nudge -> ToastSeverity.Success
            Assert.IsTrue(vm.MoveSelectedByGridDelta(+1, 0).IsValid);
            Assert.That(vm.State.ToastSeverity, Is.EqualTo(HubEditorToastSeverity.Success));

            // Cached catalog filtering: transient hover / overview / category toggle preserves VisibleItems cleanly (F6)
            var beforeCount = vm.State.VisibleItems.Count;
            vm.HoverDecoration("lamp");
            Assert.That(vm.State.VisibleItems.Count, Is.EqualTo(beforeCount));
            vm.SetOverviewCameraMode(true);
            Assert.That(vm.State.VisibleItems.Count, Is.EqualTo(beforeCount));
            vm.ClearHoverDecoration();
            Assert.That(vm.State.VisibleItems.Count, Is.EqualTo(beforeCount));
        }

        private sealed class MutableVersionedOwnership : IVersionedDecorationOwnershipProvider
        {
            private readonly HashSet<string> _unlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public int OwnershipVersion { get; private set; }
            public void Unlock(string id) { _unlocked.Add(id); OwnershipVersion++; }
            public DecorationStockInfo GetStock(string decorationId) =>
                _unlocked.Contains(decorationId) ? DecorationStockInfo.Finite(1) : DecorationStockInfo.Locked;
            public string GetUnlockHint(string decorationId) => string.Empty;
        }

        [Test]
        public void V2Round2AuditRegression_TargetSwitchClearsToast_CommitMovePreservesReason_AndVersionedOwnershipRefresh()
        {
            var ownership = new MutableVersionedOwnership();
            ownership.Unlock("lamp");
            var lampSpec = new DecorationSpec("lamp", "Lamp", "Light", new[] { "floor" }, HubPlacementMask.Zone | HubPlacementMask.Slot,
                footprintSize: new HubVec3(1f, 2f, 1f));
            var globeSpec = new DecorationSpec("snowglobe", "Snowglobe", "Light", new[] { "floor" }, HubPlacementMask.Zone | HubPlacementMask.Slot,
                footprintSize: new HubVec3(1f, 1f, 1f));
            var cat = new HubDecorationCatalog(new[] { lampSpec, globeSpec });
            var room = new HubRoomDescriptor("r_m11",
                slots: new[] { new HubSlotDescriptor("s1", allowedTags: new[] { "floor" }) },
                zones: new[]
                {
                    new HubZoneDescriptor("z1", new HubBounds3(new HubVec3(0f, 0f, 0f), new HubVec3(4f, 0f, 4f)),
                        HubZoneOrientation.FloorXZ, gridCellSize: 1f, allowedTags: new[] { "floor" })
                });

            var session = new HubEditSession(new[] { room }, cat, ownership, null, new HubLayoutDocument());
            Assert.IsTrue(session.TryPlace("r_m11", HubPlacementKind.Zone, "z1", "lamp", new HubLocalPose(new HubVec3(1f, 0f, 1f)), out var p1).IsValid);

            using var vm = new HubDecorationEditorViewModel(room, session, cat, ownership);
            Assert.IsTrue(vm.SelectPlacementById(p1.PlacementId));

            // M11a: CommitMovePreview preserves the exact OutOfBounds failure reason rather than collapsing to OverlapConflict!
            vm.PreviewMoveSelectedToZonePosition("z1", new HubVec3(99f, 0f, 99f));
            var oobRes = vm.CommitMovePreview();
            Assert.IsFalse(oobRes.IsValid);
            Assert.That(oobRes.Reason, Is.EqualTo(PlacementFailureReason.OutOfBounds));
            Assert.That(vm.State.ToastSeverity, Is.EqualTo(HubEditorToastSeverity.Error));
            Assert.IsNotEmpty(vm.State.ToastMessage);

            // M11b: Switching target clears stale toast immediately
            Assert.IsTrue(vm.SelectSlotById("s1"));
            Assert.That(vm.State.ToastMessage, Is.Empty, "Switching target must clear stale toast from previous target.");

            // M14: Versioned ownership mutation + RefreshExternalState invalidates catalog cache and unlocks snowglobe immediately
            Assert.IsTrue(vm.SelectZoneById("z1"));
            HubEditorCatalogItemView beforeGlobe = default;
            for (int i = 0; i < vm.State.VisibleItems.Count; i++)
                if (vm.State.VisibleItems[i].DecorationId == "snowglobe") beforeGlobe = vm.State.VisibleItems[i];
            Assert.IsFalse(beforeGlobe.IsUnlocked);
            Assert.IsFalse(beforeGlobe.CanPlace);

            ownership.Unlock("snowglobe");
            // Hover triggers a reuseCatalogCache:true rebuild -> OwnershipVersion bump MUST invalidate the cache!
            vm.HoverDecoration("lamp");
            vm.ClearHoverDecoration();

            HubEditorCatalogItemView afterGlobe = default;
            for (int i = 0; i < vm.State.VisibleItems.Count; i++)
                if (vm.State.VisibleItems[i].DecorationId == "snowglobe") afterGlobe = vm.State.VisibleItems[i];
            Assert.IsTrue(afterGlobe.IsUnlocked, "IVersionedDecorationOwnershipProvider increment must invalidate cached VisibleItems.");
            Assert.IsTrue(afterGlobe.CanPlace);
            Assert.That(afterGlobe.RemainingCount, Is.EqualTo(1));
        }

        [Test]
        public void V2Round3AuditRegression_TrackOnlyRoomInitializesCursorPositionOnOpen()
        {
            var lampSpec = new DecorationSpec("lamp", "Lamp", "Light", new[] { "floor" }, HubPlacementMask.Track,
                footprintSize: new HubVec3(1f, 1f, 1f));
            var cat = new HubDecorationCatalog(new[] { lampSpec });
            var track = new HubTrackDescriptor("t_only", new HubVec3(2f, 3f, 1f), new HubVec3(12f, 3f, 1f),
                snapStep: 1f, allowedTags: new[] { "floor" }, displayName: "OnlyTrack");
            var room = new HubRoomDescriptor("r_track_only", tracks: new[] { track });
            var session = new HubEditSession(new[] { room }, cat, UnlockAllDecorationOwnershipProvider.Instance, null, new HubLayoutDocument());

            using var vm = new HubDecorationEditorViewModel(room, session, cat, UnlockAllDecorationOwnershipProvider.Instance);
            Assert.That(vm.State.TargetKind, Is.EqualTo(HubEditorTargetKind.Track));
            Assert.IsTrue(vm.State.HasSelectedTrack);
            Assert.That(vm.State.GridCursorPosition.X, Is.EqualTo(7f).Within(0.01f), "Track-only room must initialize GridCursorPosition to track midpoint (F09).");
            Assert.That(vm.State.GridCursorPosition.Y, Is.EqualTo(3f).Within(0.01f));
            Assert.That(vm.State.GridCursorPosition.Z, Is.EqualTo(1f).Within(0.01f));
        }
    }
}
