using System;
using NUnit.Framework;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Tests.Core
{
    [TestFixture, Category("Unit")]
    public sealed class AnimLibraryJsonAndValidatorTests
    {
        private const string ValidAnimLibJson = @"{
  ""schemaVersion"": 1,
  ""libraryId"": ""hero.li_jianxin"",
  ""sourceGeometryPath"": ""Assets/Art/Hero/hero.aseprite.json"",
  ""atlas"": {
    ""pixelsPerUnit"": 32,
    ""canvasWidth"": 64,
    ""canvasHeight"": 64,
    ""footRow"": 4,
    ""columns"": 8,
    ""rows"": 4,
    ""diffuseAssetPath"": ""Assets/Art/Hero/Hero_Diffuse.png"",
    ""secondaryMaps"": [
      { ""kind"": ""Normal"", ""assetPath"": ""Assets/Art/Hero/Hero_Normal.png"", ""expectedWidth"": 512, ""expectedHeight"": 256 }
    ]
  },
  ""additionalAtlases"": [
    {
      ""pixelsPerUnit"": 96,
      ""canvasWidth"": 192,
      ""canvasHeight"": 192,
      ""footRow"": 12,
      ""columns"": 8,
      ""rows"": 3,
      ""diffuseAssetPath"": ""Assets/Art/Hero/Hero_Attack.png""
    }
  ],
  ""clips"": [
    {
      ""clipId"": ""idle"",
      ""loopMode"": ""Loop"",
      ""directionMode"": ""Four"",
      ""tracks"": [
        { ""direction"": ""South"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 4700 }, { ""col"": 1, ""row"": 0, ""durationMs"": 85 } ] },
        { ""direction"": ""North"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 1, ""durationMs"": 4700 }, { ""col"": 1, ""row"": 1, ""durationMs"": 85 } ] },
        { ""direction"": ""East"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 2, ""durationMs"": 4700 }, { ""col"": 1, ""row"": 2, ""durationMs"": 85 } ] },
        { ""direction"": ""West"", ""mirrorX"": true, ""frames"": [ { ""col"": 0, ""row"": 2, ""durationMs"": 4700 }, { ""col"": 1, ""row"": 2, ""durationMs"": 85 } ] }
      ]
    },
    {
      ""clipId"": ""attack.basic"",
      ""loopMode"": ""Once"",
      ""directionMode"": ""Single"",
      ""isOffensive"": true,
      ""tracks"": [
        {
          ""direction"": ""South"",
          ""mirrorX"": false,
          ""atlasIndex"": 1,
          ""frames"": [
            { ""col"": 0, ""row"": 2, ""durationMs"": 120, ""rootDeltaX"": 0.25, ""sockets"": [ { ""socketId"": ""weapon.tip"", ""x"": 0.9, ""y"": 1.1, ""rotationDeg"": 15 } ] },
            { ""col"": 1, ""row"": 2, ""durationMs"": 180 }
          ]
        }
      ],
      ""markers"": [
        { ""markerId"": ""contact"", ""timeMs"": 140, ""frameIndex"": 1, ""payload"": ""slash.heavy"" }
      ],
      ""windows"": [
        { ""windowId"": ""window.cancel"", ""startMs"": 180, ""endMs"": 280 }
      ]
    }
  ]
}";

        [Test]
        public void JsonCodec_ParsesAndRoundTripsMultiAtlasFlatBlob_AndBuildsGpuLut()
        {
            Assert.That(AnimLibraryJsonCodec.TryParse("\uFEFF" + ValidAnimLibJson, out AnimLibraryBlob lib, out string err), Is.True, err);
            Assert.That(lib.LibraryId, Is.EqualTo(AnimStableId.From("hero.li_jianxin")));
            Assert.That(lib.SourceHash, Has.Length.EqualTo(64));
            Assert.That(lib.AtlasCount, Is.EqualTo(2));
            Assert.That(lib.Atlases[0].HasSecondaryMap(AnimSecondaryMapKind.Normal), Is.True);
            Assert.That(lib.TryGetClipIndex(AnimKnownIds.ClipBasicAttack, out int atkIdx), Is.True);
            Assert.That(lib.Clips[atkIdx].IsOffensive, Is.True);
            Assert.That(lib.ClipHasMarker(atkIdx, AnimKnownIds.MarkerContact), Is.True);
            Assert.That(AnimMath.IsWindowActiveAt(lib, atkIdx, AnimKnownIds.WindowCancel, 0.22d), Is.True);
            Assert.That(AnimMath.IsWindowActiveAt(lib, atkIdx, AnimKnownIds.WindowCancel, 0.10d), Is.False);

            // Round-trip serialization preserves schema, multi-atlas, markers, windows, sockets
            string serialized = AnimLibraryJsonCodec.Serialize(lib);
            Assert.That(AnimLibraryJsonCodec.TryParse(serialized, out AnimLibraryBlob roundTrip, out string err2), Is.True, err2);
            Assert.That(roundTrip.AtlasCount, Is.EqualTo(2));
            Assert.That(roundTrip.Frames.Length, Is.EqualTo(lib.Frames.Length));
            Assert.That(roundTrip.Tracks[roundTrip.Clips[atkIdx].TrackStart].AtlasIndex, Is.EqualTo(1));

            // GPU Frame-LUT direct export
            roundTrip.BuildGpuFrameLut(out AnimGpuTrackDesc[] gpuTracks, out AnimGpuFrameEntry[] gpuFrames);
            Assert.That(gpuTracks.Length, Is.EqualTo(roundTrip.Tracks.Length));
            Assert.That(gpuFrames.Length, Is.EqualTo(roundTrip.Frames.Length));
            Assert.That(gpuFrames[gpuFrames.Length - 1].AtlasIndex, Is.EqualTo(1u));
        }

        [Test]
        public void Validator_EnforcesProductionPlaceholderAndOffensiveContactGates()
        {
            const string json = @"{
  ""schemaVersion"": 1,
  ""libraryId"": ""enemy.raider"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 2, ""columns"": 4, ""rows"": 4 },
  ""clips"": [
    { ""clipId"": ""idle"", ""isPlaceholder"": true, ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] },
    { ""clipId"": ""attack.basic"", ""isOffensive"": true, ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 1, ""row"": 0, ""durationMs"": 150 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(json, out AnimLibraryBlob devLib, out _), Is.True);
            var strict = new AnimValidationOptions
            {
                RequireProductionReady = true,
                RequireOffensiveContactMarker = true,
                RequiredClipIds = new[] { AnimKnownIds.ClipIdle, AnimKnownIds.ClipDefeat }
            };
            AnimValidationResult res = AnimLibraryValidator.Validate(devLib, strict);
            Assert.That(res.IsValid, Is.False);
            Assert.That(res.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "PLACEHOLDER_IN_PRODUCTION"));
            Assert.That(res.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "MISSING_OFFENSIVE_CONTACT"));
            Assert.That(res.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "MISSING_REQUIRED_CLIP"));
        }

        [Test]
        public void Validator_RejectsZeroDuration_OutOfBoundsCell_AndInvalidChains()
        {
            const string bad = @"{
  ""schemaVersion"": 1,
  ""libraryId"": ""bad.lib"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 4, ""columns"": 2, ""rows"": 2 },
  ""clips"": [
    { ""clipId"": ""phase.a"", ""loopMode"": ""Once"", ""enterClipId"": ""phase.b"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 5, ""row"": 0, ""durationMs"": 0 } ] } ] },
    { ""clipId"": ""phase.b"", ""loopMode"": ""Once"", ""enterClipId"": ""phase.a"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(bad, out _, out string err), Is.False);
            Assert.That(err, Does.Contain("NON_POSITIVE_DURATION"));
            Assert.That(err, Does.Contain("CELL_OUT_OF_BOUNDS"));
            Assert.That(err, Does.Contain("TRANSITION_CHAIN_DEPTH"));
        }

        [Test]
        public void AnimMath_HandlesZeroBoundary_LoopWrap_AndDirectionHysteresis()
        {
            const string loopJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.math"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 0, ""columns"": 2, ""rows"": 2 },
  ""clips"": [
    {
      ""clipId"": ""walk"", ""loopMode"": ""Loop"", ""directionMode"": ""Single"",
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 1000 } ] } ],
      ""markers"": [ { ""markerId"": ""m.zero"", ""timeSeconds"": 0.0, ""frameIndex"": 0 }, { ""markerId"": ""m.mid"", ""timeSeconds"": 0.5, ""frameIndex"": 0 } ]
    }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(loopJson, out AnimLibraryBlob lib, out _), Is.True);
            var buf = new AnimMarkerHit[8];

            Assert.That(AnimMath.CollectMarkers(lib, 0, 0d, 0d, 1d, true, buf), Is.EqualTo(1));
            Assert.That(AnimMath.CollectMarkers(lib, 0, 0d, 0d, 1d, false, buf), Is.EqualTo(0));
            Assert.That(AnimMath.CollectMarkers(lib, 0, 0.9d, 1.1d, 1d, false, buf), Is.EqualTo(1));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimStableId.From("m.zero")));

            // Four-direction tie hysteresis & eight sectors
            Assert.That(AnimMath.ResolveDirection(0.71f, 0.70f, AnimDirectionMode.Four, true, AnimDirection8.East, 0.08f), Is.EqualTo(AnimDirection8.East));
            Assert.That(AnimMath.ResolveDirection(0.71f, 0.70f, AnimDirectionMode.Four, true, AnimDirection8.North, 0.08f), Is.EqualTo(AnimDirection8.North));
            Assert.That(AnimMath.ResolveDirection(0f, 1f, AnimDirectionMode.Eight, false, AnimDirection8.South), Is.EqualTo(AnimDirection8.North));
            Assert.That(AnimMath.ResolveDirection(1f, 1f, AnimDirectionMode.Eight, false, AnimDirection8.South), Is.EqualTo(AnimDirection8.NorthEast));
            Assert.That(AnimMath.ResolveDirection(-1f, -1f, AnimDirectionMode.Eight, false, AnimDirection8.South), Is.EqualTo(AnimDirection8.SouthWest));
        }

        [Test]
        public void AsepriteGeometryParser_ParsesHashAndArrayFormats()
        {
            const string arr = @"{ ""frames"": [ { ""frame"": { ""w"": 64, ""h"": 64 }, ""duration"": 85 } ], ""meta"": { ""size"": { ""w"": 256, ""h"": 128 } } }";
            Assert.That(AnimLibraryJsonCodec.TryParseAsepriteGeometry(arr, out AsepriteGeometrySummary s1, out string e1), Is.True, e1);
            Assert.That(s1.ImageWidth, Is.EqualTo(256));
            Assert.That(s1.FrameDurationsMs[0], Is.EqualTo(85));

            const string hash = @"{ ""frames"": { ""f0"": { ""frame"": { ""x"": 0, ""y"": 0, ""w"": 32, ""h"": 48 }, ""duration"": 120 }, ""f2"": { ""frame"": { ""x"": 32, ""y"": 0, ""w"": 32, ""h"": 48 }, ""duration"": 90 }, ""f10"": { ""frame"": { ""x"": 64, ""y"": 0, ""w"": 32, ""h"": 48 }, ""duration"": 75 } }, ""meta"": { ""size"": { ""w"": 96, ""h"": 48 } } }";
            Assert.That(AnimLibraryJsonCodec.TryParseAsepriteGeometry(hash, out AsepriteGeometrySummary s2, out string e2), Is.True, e2);
            Assert.That(s2.FrameCount, Is.EqualTo(3));
            // Natural numeric order: f0 (120), f2 (90), f10 (75)
            Assert.That(s2.FrameDurationsMs, Is.EqualTo(new[] { 120, 90, 75 }));
        }

        [Test]
        public void JsonCodec_EscapesControlChars_AndRoundTripsCustomRectBoxesAndCurves()
        {
            const string json = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.v21.roundtrip"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 4, ""columns"": 2, ""rows"": 1 },
  ""clips"": [
    {
      ""clipId"": ""attack.basic"", ""loopMode"": ""Once"", ""directionMode"": ""Single"", ""isOffensive"": true,
      ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.1, ""frameIndex"": 0, ""payload"": ""line1\nline2\t\""q\"""" } ],
      ""curves"": [ { ""curveId"": ""fx.glow"", ""keys"": [ { ""t"": 0, ""v"": 0.2 }, { ""t"": 0.2, ""v"": 1.0, ""stepped"": true } ] } ],
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 200, ""rect"": { ""x"": 4, ""y"": 8, ""w"": 48, ""h"": 52 }, ""boxes"": [ { ""boxId"": ""hb"", ""kind"": ""Hitbox"", ""x"": 0.1, ""y"": 0.2, ""w"": 0.5, ""h"": 0.6 } ] } ] } ]
    }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(json, out AnimLibraryBlob b1, out string e1), Is.True, e1);
            string serialized = AnimLibraryJsonCodec.Serialize(b1);
            Assert.That(AnimLibraryJsonCodec.TryParse(serialized, out AnimLibraryBlob b2, out string e2), Is.True, e2);
            Assert.That(b2.Markers[0].Payload, Is.EqualTo("line1\nline2\t\"q\""));
            Assert.That(b2.Frames[0].HasCustomRect, Is.True);
            Assert.That(b2.Frames[0].PixelW, Is.EqualTo(48));
            Assert.That(b2.Boxes.Length, Is.EqualTo(1));
            Assert.That(b2.EvaluateClipCurve(0, AnimStableId.From("fx.glow"), 0.1d), Is.EqualTo(0.6f).Within(1e-4f));
        }

        [Test]
        public void Validator_RejectsMalformedBoxesAndUnsortedCurves()
        {
            const string badBoxJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.bad.box"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 4, ""columns"": 1, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""idle"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 200, ""boxes"": [ { ""boxId"": ""hb"", ""kind"": ""Hitbox"", ""x"": 0, ""y"": 0, ""w"": -5, ""h"": 1 } ] } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(badBoxJson, out _, out string badBoxErr), Is.False);
            Assert.That(badBoxErr, Does.Contain("INVALID_BOX_BOUNDS"));

            const string badCurveJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.bad.curve"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 4, ""columns"": 1, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""idle"", ""curves"": [ { ""curveId"": ""fx.glow"", ""keys"": [ { ""t"": 0.5, ""v"": 1.0 }, { ""t"": 0.1, ""v"": 0.2 } ] } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 200 } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(badCurveJson, out _, out string badCurveErr), Is.False);
            Assert.That(badCurveErr, Does.Contain("CURVE_KEYS_UNSORTED"));
        }

        [Test]
        public void MarkerDirective_ParsesAllDeclarativeKinds_ClampsArgs_AndIgnoresUnknown()
        {
            Assert.That(AnimMarkerDirective.TryParse(AnimKnownIds.MarkerJuiceSquash, "1.3,0.75,0.2", out var sq), Is.True);
            Assert.That(sq.Kind, Is.EqualTo(AnimMarkerDirectiveKind.JuiceSquash));
            Assert.That(sq.Arg0, Is.EqualTo(1.3f).Within(1e-4f));
            Assert.That(sq.Arg1, Is.EqualTo(0.75f).Within(1e-4f));
            Assert.That(sq.Arg2, Is.EqualTo(0.2f).Within(1e-4f));

            Assert.That(AnimMarkerDirective.TryParse(AnimKnownIds.MarkerJuiceFlash, "", out var fl), Is.True);
            Assert.That(fl.Kind, Is.EqualTo(AnimMarkerDirectiveKind.JuiceFlash));
            Assert.That(fl.Arg0, Is.EqualTo(0.08f).Within(1e-4f));

            Assert.That(AnimMarkerDirective.TryParse(AnimKnownIds.MarkerJuiceShake, "4.5;0.18", out var sh), Is.True);
            Assert.That(sh.Kind, Is.EqualTo(AnimMarkerDirectiveKind.JuiceShake));
            Assert.That(sh.Arg0, Is.EqualTo(4.5f).Within(1e-4f));
            Assert.That(sh.Arg1, Is.EqualTo(0.18f).Within(1e-4f));

            Assert.That(AnimMarkerDirective.TryParse(AnimKnownIds.MarkerHitstop, "99", out var hs), Is.True);
            Assert.That(hs.Kind, Is.EqualTo(AnimMarkerDirectiveKind.Hitstop));
            Assert.That(hs.Arg0, Is.EqualTo(1.0f).Within(1e-4f)); // Clamped

            Assert.That(AnimMarkerDirective.TryParse(AnimKnownIds.MarkerFootstep, "stone", out var fs), Is.True);
            Assert.That(fs.Kind, Is.EqualTo(AnimMarkerDirectiveKind.Footstep));
            Assert.That(fs.Tag, Is.EqualTo("stone"));

            Assert.That(AnimMarkerDirective.TryParse(AnimStableId.From("sfx.sword.slash"), "", out var au), Is.True);
            Assert.That(au.Kind, Is.EqualTo(AnimMarkerDirectiveKind.Audio));
            Assert.That(au.Tag, Is.EqualTo("sword.slash"));

            Assert.That(AnimMarkerDirective.TryParse(AnimStableId.From("vfx.hit_spark"), "", out var vf), Is.True);
            Assert.That(vf.Kind, Is.EqualTo(AnimMarkerDirectiveKind.Vfx));
            Assert.That(vf.Tag, Is.EqualTo("hit_spark"));

            Assert.That(AnimMarkerDirective.TryParse(AnimStableId.From("cue"), "battle.crit", out var cu), Is.True);
            Assert.That(cu.Kind, Is.EqualTo(AnimMarkerDirectiveKind.Vfx));
            Assert.That(cu.Tag, Is.EqualTo("battle.crit"));

            // Malformed payload falls back cleanly without throwing
            Assert.That(AnimMarkerDirective.TryParse(AnimKnownIds.MarkerHitstop, "NaN", out var hsBad), Is.True);
            Assert.That(hsBad.Arg0, Is.EqualTo(0.06f).Within(1e-4f));

            // Unknown marker returns false
            Assert.That(AnimMarkerDirective.TryParse(AnimKnownIds.MarkerContact, "heavy", out _), Is.False);

            // F1: TagSpan matches without Substring allocation
            Assert.That(au.TagSpan.SequenceEqual("sword.slash".AsSpan()), Is.True);

            // F4: EvaluateClipCurve rejects NaN / Infinity and returns fallback
            Assert.That(AnimLibraryJsonCodec.TryParse(ValidAnimLibJson, out AnimLibraryBlob vlib, out _), Is.True);
            Assert.That(vlib.EvaluateClipCurve(0, AnimStableId.From("any"), double.NaN, 0.77f), Is.EqualTo(0.77f));

            // F5: TryGetWindowOverlapTime handles full-period wrap at startW==0 and rejects NaN/+Inf
            const string winJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.win.wrap"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""walk"", ""loopMode"": ""Loop"", ""windows"": [ { ""windowId"": ""window.cancel"", ""startSeconds"": 0.0, ""endSeconds"": 0.0 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 1000 } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(winJson, out AnimLibraryBlob wlib, out _), Is.True);
            Assert.That(AnimMath.TryGetWindowOverlapTime(wlib, 0, AnimKnownIds.WindowCancel, 0d, 1d, 1d, false, out double trig), Is.True);
            Assert.That(trig, Is.EqualTo(1d).Within(1e-6d));
            Assert.That(AnimMath.TryGetWindowOverlapTime(wlib, 0, AnimKnownIds.WindowCancel, 0d, double.PositiveInfinity, 1d, false, out _), Is.False);
            Assert.That(AnimMath.TryGetWindowOverlapTime(wlib, 0, AnimKnownIds.WindowCancel, 0d, double.NaN, 1d, false, out _), Is.False);

            // F13: Custom rect atlas-bounds and RequireGpuLutCompatible checks
            const string rectJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.rect.bounds"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""idle"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100, ""rect"": { ""x"": 40, ""y"": 0, ""w"": 32, ""h"": 32 } } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(rectJson, out _, out string rErr), Is.False);
            Assert.That(rErr, Does.Contain("CUSTOM_RECT_OUT_OF_BOUNDS"));

            const string validRectJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.rect.ok"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""idle"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100, ""rect"": { ""x"": 0, ""y"": 0, ""w"": 32, ""h"": 32 } } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(validRectJson, out AnimLibraryBlob vrLib, out _), Is.True);
            AnimValidationResult gpuCheck = AnimLibraryValidator.Validate(vrLib, new AnimValidationOptions { RequireGpuLutCompatible = true });
            Assert.That(gpuCheck.IsValid, Is.False);
            Assert.That(gpuCheck.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "GPU_LUT_CUSTOM_RECT_UNSUPPORTED"));
            Assert.That(vrLib.IsGpuLutCompatible(out _), Is.False);

            // I05: RequireProductionReady enforces full Four/Eight direction coverage
            const string missingDirJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.missing.dir"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""attack.basic"", ""directionMode"": ""Four"", ""isOffensive"": true,
    ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.08, ""frameIndex"": 0 } ],
    ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(missingDirJson, out AnimLibraryBlob mdLib, out _), Is.True);
            AnimValidationResult prodRes = AnimLibraryValidator.Validate(mdLib, new AnimValidationOptions { RequireProductionReady = true, RequireOffensiveContactMarker = true });
            Assert.That(prodRes.IsValid, Is.False);
            Assert.That(prodRes.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "MISSING_REQUIRED_DIRECTION"));
        }
    }
}
