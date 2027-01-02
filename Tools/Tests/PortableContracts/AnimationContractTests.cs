using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ZeroEngine.Animation.Core;

#nullable enable

namespace ZeroEngine.Contracts.PortableTests
{
    [TestFixture]
    [Category("ZGS.Contracts.Animation")]
    public sealed class AnimationContractTests
    {
        private static AnimLibraryBlob LoadHeroFixture()
        {
            string json = ContractFixturePaths.ReadText("fixtures/animation/valid_multi_atlas_hero.animlib");
            Assert.That(AnimLibraryJsonCodec.TryParse(json, out AnimLibraryBlob lib, out string err), Is.True, err);
            return lib;
        }

        [Test]
        public void HeroFixture_PassesStrictProductionValidationAndRoundTripsSecondaryMaps()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/animation/playback_vectors.v1.json");
            var inv = (JObject)vectors["invariants"]!;
            var p03 = (JObject)inv["P0_3_window_cancel_constant"]!;
            var p07 = (JObject)inv["P0_7_secondary_maps_roundtrip"]!;

            Assert.That(AnimKnownIds.WindowCancel.Raw, Is.EqualTo(p03.Value<string>("expected_window_cancel_id")));

            AnimLibraryBlob lib = LoadHeroFixture();
            var strict = new AnimValidationOptions
            {
                RequireProductionReady = true,
                RequireOffensiveContactMarker = true,
                RequireGpuLutCompatible = true,
            };
            AnimValidationResult res = AnimLibraryValidator.Validate(lib, strict);
            Assert.That(res.IsValid, Is.True, string.Join("; ", res.Issues.Select(i => i.ToString())));

            string serialized = AnimLibraryJsonCodec.Serialize(lib);
            Assert.That(AnimLibraryJsonCodec.TryParse(serialized, out AnimLibraryBlob rt, out string err), Is.True, err);

            Assert.That(rt.AtlasCount, Is.EqualTo(p07.Value<int>("expected_atlas_count")));
            string[] expectedPrimaryKinds = p07["expected_primary_secondary_map_kinds"]!.Select(t => t.Value<string>()!).ToArray();
            foreach (string kindStr in expectedPrimaryKinds)
            {
                Assert.That(Enum.TryParse(kindStr, out AnimSecondaryMapKind kind), Is.True, kindStr);
                Assert.That(rt.Atlases[0].HasSecondaryMap(kind), Is.True, $"Primary atlas missing {kindStr}");
            }

            Assert.That(rt.Atlases[1].PixelsPerUnit, Is.EqualTo(p07.Value<float>("expected_additional_atlas_ppu")).Within(1e-4f));
            foreach (string kindStr in p07["expected_additional_secondary_map_kinds"]!.Select(t => t.Value<string>()!))
            {
                Assert.That(Enum.TryParse(kindStr, out AnimSecondaryMapKind kind), Is.True, kindStr);
                Assert.That(rt.Atlases[1].HasSecondaryMap(kind), Is.True, $"Additional atlas missing {kindStr}");
            }
        }

        [Test]
        public void InvariantI07_60HzLoopBoundaryAndT0EntryMarkers()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/animation/playback_vectors.v1.json");
            var i07 = (JObject)vectors["invariants"]!["I07_60hz_loop_boundary_and_t0_entry"]!;

            AnimLibraryBlob lib = LoadHeroFixture();
            var player = new LayeredAnimPlayer(lib);
            player.SetBaseClip(AnimStableId.From(i07.Value<string>("loop_clip_id")!));

            int steps = i07.Value<int>("steps");
            double dt = i07.Value<double>("step_dt_seconds");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var buf = new AnimMarkerHit[16];

            for (int s = 0; s < steps; s++)
            {
                player.Advance(dt, buf, out int mc);
                for (int i = 0; i < mc; i++)
                {
                    string id = buf[i].MarkerId.Raw;
                    counts[id] = counts.TryGetValue(id, out int prev) ? prev + 1 : 1;
                }
            }

            var expected = (JObject)i07["expected_marker_counts"]!;
            foreach (JProperty prop in expected.Properties())
            {
                int actual = counts.TryGetValue(prop.Name, out int c) ? c : 0;
                Assert.That(actual, Is.EqualTo(prop.Value.Value<int>()), $"60Hz marker count mismatch for {prop.Name}");
            }

            // Once clip t=0 entry marker fires on dt=0.0
            var oncePlayer = new LayeredAnimPlayer(lib);
            oncePlayer.SetBaseClip(AnimStableId.From(i07.Value<string>("once_entry_clip_id")!));
            oncePlayer.Advance(i07.Value<double>("once_entry_dt"), buf, out int onceCount);
            string[] actualOnce = Enumerable.Range(0, onceCount).Select(i => buf[i].MarkerId.Raw).ToArray();
            Assert.That(actualOnce, Is.EqualTo(i07["expected_once_entry_markers"]!.Select(t => t.Value<string>()!).ToArray()));
        }

        [Test]
        public void InvariantI08_PostWrapCancelAndZeroPointLoopCancel()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/animation/playback_vectors.v1.json");
            var i08 = (JObject)vectors["invariants"]!["I08_post_wrap_cancel_and_zero_point_loop"]!;

            AnimLibraryBlob lib = LoadHeroFixture();
            AnimStableId spinClip = AnimStableId.From(i08.Value<string>("clip_id")!);
            AnimStableId followupClip = AnimStableId.From(i08.Value<string>("followup_clip_id")!);
            AnimStableId cancelWin = AnimStableId.From(i08.Value<string>("window_cancel_id")!);

            var player = new LayeredAnimPlayer(lib);
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var ended = new List<AnimEndReason>();
            player.ActionEnded += (_, reason) => ended.Add(reason);

            AnimActionHandle h = player.PlayAction(spinClip, priority: 10);
            Assert.That(h.IsValid, Is.True);
            var buf = new AnimMarkerHit[16];
            player.Advance(i08.Value<double>("initial_advance_seconds"), buf, out _);

            AnimActionHandle queued = player.TryQueueCancelAction(followupClip, cancelWin, priority: 10);
            Assert.That(queued.IsValid, Is.True);

            player.Advance(i08.Value<double>("post_wrap_step_seconds"), buf, out int mc);
            string[] hitIds = Enumerable.Range(0, mc).Select(i => buf[i].MarkerId.Raw).ToArray();

            foreach (string expectedPre in i08["expected_pre_cancel_markers"]!.Select(t => t.Value<string>()!))
                Assert.That(hitIds, Contains.Item(expectedPre));
            foreach (string expectedEntry in i08["expected_post_cancel_entry_markers"]!.Select(t => t.Value<string>()!))
                Assert.That(hitIds, Contains.Item(expectedEntry));

            Assert.That(ended, Has.Count.EqualTo(1));
            Assert.That(ended[0], Is.EqualTo(AnimEndReason.Interrupted));
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(followupClip));
            Assert.That(player.CurrentSample.ClipTimeSeconds,
                Is.EqualTo(i08.Value<double>("expected_followup_clip_time_seconds")).Within(1e-6d));

            // Zero-point [0, 0] loop cancel
            var p2 = new LayeredAnimPlayer(lib);
            p2.SetBaseClip(AnimKnownIds.ClipIdle);
            p2.PlayAction(spinClip, priority: 10);
            p2.Advance(i08.Value<double>("zero_point_initial_advance_seconds"), buf, out _);
            Assert.That(
                p2.TryQueueCancelAction(followupClip, AnimStableId.From(i08.Value<string>("zero_point_window_id")!), priority: 10).IsValid,
                Is.True);
            p2.Advance(i08.Value<double>("zero_point_wrap_step_seconds"), buf, out _);
            Assert.That(p2.CurrentSample.ClipId, Is.EqualTo(followupClip));
            Assert.That(p2.CurrentSample.ClipTimeSeconds,
                Is.EqualTo(i08.Value<double>("expected_zero_point_followup_time_seconds")).Within(1e-6d));
        }

        [Test]
        public void InvariantsP04AndP118_AsymmetricDistanceStrideAndMirroredSocketBox()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/animation/playback_vectors.v1.json");
            var p04 = (JObject)vectors["invariants"]!["P0_4_asymmetric_distance_stride"]!;
            var p118 = (JObject)vectors["invariants"]!["P1_18_mirrored_socket_and_box"]!;

            AnimLibraryBlob lib = LoadHeroFixture();
            var player = new LayeredAnimPlayer(lib);
            player.SetDirection(Enum.Parse<AnimDirection8>(p04.Value<string>("direction")!));
            player.SetBaseClip(AnimStableId.From(p04.Value<string>("clip_id")!));
            var buf = new AnimMarkerHit[8];
            player.AdvanceDistance(p04.Value<double>("distance_meters"), buf, out _);

            Assert.That(player.CurrentSample.ClipTimeSeconds,
                Is.EqualTo(p04.Value<double>("expected_clip_time_seconds")).Within(1e-6d));
            Assert.That(player.CurrentSample.NormalizedTime,
                Is.EqualTo(p04.Value<double>("expected_normalized_time")).Within(1e-6d));

            // P1_18 mirrored West socket & box
            var mirrorPlayer = new LayeredAnimPlayer(lib);
            mirrorPlayer.SetDirection(Enum.Parse<AnimDirection8>(p118.Value<string>("direction")!));
            mirrorPlayer.SetBaseClip(AnimStableId.From(p118.Value<string>("clip_id")!));
            Assert.That(mirrorPlayer.CurrentSample.MirrorX, Is.True);

            Assert.That(mirrorPlayer.TryGetSocket(AnimStableId.From(p118.Value<string>("socket_id")!), out AnimSocketSample sock), Is.True);
            Assert.That(sock.X, Is.EqualTo(p118.Value<float>("expected_socket_x")).Within(1e-4f));
            Assert.That(sock.Y, Is.EqualTo(p118.Value<float>("expected_socket_y")).Within(1e-4f));
            Assert.That(sock.RotationDeg, Is.EqualTo(p118.Value<float>("expected_socket_rotation_deg")).Within(1e-4f));

            var boxes = new AnimBoxBlob[8];
            int boxCount = mirrorPlayer.GetCurrentFrameBoxes(boxes);
            Assert.That(boxCount, Is.GreaterThanOrEqualTo(1));
            AnimBoxBlob box = boxes.Take(boxCount).Single(b => b.BoxId == AnimStableId.From(p118.Value<string>("box_id")!));
            Assert.That(box.X, Is.EqualTo(p118.Value<float>("expected_box_x")).Within(1e-4f));
            Assert.That(box.Y, Is.EqualTo(p118.Value<float>("expected_box_y")).Within(1e-4f));
            Assert.That(box.Width, Is.EqualTo(p118.Value<float>("expected_box_w")).Within(1e-4f));
            Assert.That(box.Height, Is.EqualTo(p118.Value<float>("expected_box_h")).Within(1e-4f));
        }

        [Test]
        public void InvalidAnimlibCases_AllRejectWithExpectedErrorCodes()
        {
            JObject invalid = ContractFixturePaths.ReadJsonObject("fixtures/animation/invalid_cases.json");
            var cases = invalid["cases"]!.OfType<JObject>().ToList();
            Assert.That(cases.Count, Is.EqualTo(10));

            foreach (JObject c in cases)
            {
                string name = c.Value<string>("name")!;
                string docJson = c["document"]!.ToString(Newtonsoft.Json.Formatting.None);
                var optsObj = (JObject)c["options"]!;
                string[] expectedCodes = c["expected_error_codes"]!.Select(t => t.Value<string>()!).ToArray();

                var options = new AnimValidationOptions
                {
                    RequireProductionReady = optsObj.Value<bool?>("require_production_ready") ?? false,
                    RequireOffensiveContactMarker = optsObj.Value<bool?>("require_offensive_contact_marker") ?? false,
                    RequireGpuLutCompatible = optsObj.Value<bool?>("require_gpu_lut_compatible") ?? false,
                };

                bool parsed = AnimLibraryJsonCodec.TryParse(docJson, out _, out string parseErr, options);
                Assert.That(parsed, Is.False, $"{name}: expected parse/validation failure");
                foreach (string code in expectedCodes)
                {
                    string unityCode = MapUnityValidatorCode(code);
                    Assert.That(parseErr, Does.Contain(unityCode), $"{name}: parse error '{parseErr}' missing {unityCode}");
                }
            }
        }

        // Unity animation@2.2.2 (UNITY_FROZEN_SKIP) uses two shorter error code labels
        // compared to Godot ZeroAnimValidator / zgs_contracts.py.
        private static string MapUnityValidatorCode(string contractCode) => contractCode switch
        {
            "UNSUPPORTED_SCHEMA_VERSION" => "UNSUPPORTED_SCHEMA",
            "INVALID_WINDOW_RANGE" => "WINDOW_OUT_OF_RANGE",
            _ => contractCode,
        };
    }
}
