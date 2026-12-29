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
          ""frames"": [
            { ""col"": 0, ""row"": 3, ""durationMs"": 120, ""rootDeltaX"": 0.25, ""sockets"": [ { ""socketId"": ""weapon.tip"", ""x"": 0.9, ""y"": 1.1, ""rotationDeg"": 15 } ] },
            { ""col"": 1, ""row"": 3, ""durationMs"": 180 }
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
        public void JsonParser_ParsesValidAnimLib_WithDeterministicHashAndCompiledLookup()
        {
            string withBom = "\uFEFF" + ValidAnimLibJson;
            bool ok = AnimLibraryJsonParser.TryParse(withBom, out AnimLibraryDef lib, out string error);

            Assert.That(ok, Is.True, error);
            Assert.That(lib.LibraryId, Is.EqualTo(AnimStableId.From("hero.li_jianxin")));
            Assert.That(lib.SourceHash, Has.Length.EqualTo(64));
            Assert.That(lib.Atlas.HasNormalMap, Is.True);
            Assert.That(lib.TryGetClip(AnimKnownIds.ClipBasicAttack, out AnimClipDef atk), Is.True);
            Assert.That(atk.IsOffensive, Is.True);
            Assert.That(atk.HasMarker(AnimKnownIds.MarkerContact), Is.True);
            Assert.That(atk.IsWindowActive(AnimKnownIds.WindowCancel, 0.22d), Is.True);
            Assert.That(atk.IsWindowActive(AnimKnownIds.WindowCancel, 0.10d), Is.False);
        }

        [Test]
        public void Validator_EnforcesProductionPlaceholderAndOffensiveContactGates()
        {
            string jsonWithPlaceholderAndMissingContact = @"{
  ""schemaVersion"": 1,
  ""libraryId"": ""enemy.raider"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 2, ""columns"": 4, ""rows"": 4 },
  ""clips"": [
    {
      ""clipId"": ""idle"",
      ""isPlaceholder"": true,
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ]
    },
    {
      ""clipId"": ""attack.basic"",
      ""isOffensive"": true,
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 1, ""row"": 0, ""durationMs"": 150 } ] } ]
    }
  ]
}";
            // 开发期默认允许占位
            Assert.That(AnimLibraryJsonParser.TryParse(jsonWithPlaceholderAndMissingContact, out AnimLibraryDef devLib, out _), Is.True);

            // 正式发布门禁 + 进攻命中点门禁必须双双阻断
            var strictOptions = new AnimValidationOptions
            {
                RequireProductionReady = true,
                RequireOffensiveContactMarker = true,
                RequiredClipIds = new[] { AnimKnownIds.ClipIdle, AnimKnownIds.ClipDefeat }
            };
            AnimValidationResult result = AnimLibraryValidator.Validate(devLib, strictOptions);
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "PLACEHOLDER_IN_PRODUCTION"));
            Assert.That(result.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "MISSING_OFFENSIVE_CONTACT"));
            Assert.That(result.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "MISSING_REQUIRED_CLIP"));
        }

        [Test]
        public void Validator_RejectsZeroDuration_OutOfBoundsCell_AndTransitionCycles()
        {
            var atlas = new AnimAtlasSpec(32f, 64, 64, 4, columns: 2, rows: 2);
            var idA = AnimStableId.From("phase.a");
            var idB = AnimStableId.From("phase.b");
            var clipA = new AnimClipDef(
                idA,
                AnimLoopMode.Once,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 5, 0, 0) }) },
                enterClipId: idB);
            var clipB = new AnimClipDef(
                idB,
                AnimLoopMode.Once,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 0, 0, 100) }) },
                enterClipId: idA);

            var lib = new AnimLibraryDef(1, AnimStableId.From("bad.lib"), atlas, new[] { clipA, clipB });
            AnimValidationResult res = AnimLibraryValidator.Validate(lib);

            Assert.That(res.IsValid, Is.False);
            Assert.That(res.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "NON_POSITIVE_DURATION"));
            Assert.That(res.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "CELL_OUT_OF_BOUNDS"));
            Assert.That(res.Issues, Has.Some.Matches<AnimValidationIssue>(i => i.Code == "TRANSITION_CYCLE"));
        }

        [Test]
        public void IntervalSampler_HandlesZeroBoundary_LoopWrap_AndMaxLoopsCap()
        {
            var clip = new AnimClipDef(
                AnimKnownIds.ClipWalk,
                AnimLoopMode.Loop,
                AnimDirectionMode.Single,
                new[] { new AnimDirectionTrackDef(AnimDirection8.South, false, new[] { new AnimFrameDef(0, 0, 0, 1000) }) },
                markers: new[]
                {
                    new AnimMarkerDef(AnimStableId.From("m.zero"), 0.0d, 0),
                    new AnimMarkerDef(AnimStableId.From("m.mid"), 0.5d, 0)
                });

            var buf = new AnimMarkerHit[8];

            // 入口 t=0 仅在 includeZeroBoundary=true 时触发
            int cEntry = AnimIntervalSampler.CollectMarkersInInterval(clip, 0d, 0d, AnimLoopMode.Loop, 1d, buf, includeZeroBoundary: true);
            int cPause = AnimIntervalSampler.CollectMarkersInInterval(clip, 0d, 0d, AnimLoopMode.Loop, 1d, buf, includeZeroBoundary: false);
            Assert.That(cEntry, Is.EqualTo(1));
            Assert.That(cPause, Is.EqualTo(0));

            // 跨圈 0.90 -> 1.10 命中下一轮 0 点，不重复命中 0.5
            int cWrap = AnimIntervalSampler.CollectMarkersInInterval(clip, 0.9d, 1.1d, AnimLoopMode.Loop, 1d, buf);
            Assert.That(cWrap, Is.EqualTo(1));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimStableId.From("m.zero")));

            // 超大卡顿（5 秒 = 5 圈）受 maxLoops=1 限制，最多采 1 圈事件
            int cSpike = AnimIntervalSampler.CollectMarkersInInterval(clip, 0.1d, 5.1d, AnimLoopMode.Loop, 1d, buf, maxLoops: 1);
            Assert.That(cSpike, Is.LessThanOrEqualTo(2));
        }

        [Test]
        public void DirectionResolver_ResolvesFourWithHysteresisAndEightSectors()
        {
            // 对角平手区内保持原朝向，防抖动
            AnimDirection8 stayEast = AnimDirectionResolver.ResolveFour(0.71d, 0.70d, AnimDirection8.East, tieBand: 0.08d);
            AnimDirection8 stayNorth = AnimDirectionResolver.ResolveFour(0.71d, 0.70d, AnimDirection8.North, tieBand: 0.08d);
            Assert.That(stayEast, Is.EqualTo(AnimDirection8.East));
            Assert.That(stayNorth, Is.EqualTo(AnimDirection8.North));

            // 八向精确分区
            Assert.That(AnimDirectionResolver.ResolveEight(0d, 1d, AnimDirection8.South), Is.EqualTo(AnimDirection8.North));
            Assert.That(AnimDirectionResolver.ResolveEight(1d, 1d, AnimDirection8.South), Is.EqualTo(AnimDirection8.NorthEast));
            Assert.That(AnimDirectionResolver.ResolveEight(-1d, 0d, AnimDirection8.South), Is.EqualTo(AnimDirection8.West));
            Assert.That(AnimDirectionResolver.ResolveEight(-1d, -1d, AnimDirection8.South), Is.EqualTo(AnimDirection8.SouthWest));
        }
    }
}
