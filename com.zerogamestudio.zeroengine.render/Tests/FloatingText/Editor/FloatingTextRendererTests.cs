using System;
using System.Collections.Generic;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.GameFeel;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;

namespace ZeroEngine.FloatingText.Tests
{
    public sealed class FloatingTextRendererTests
    {
        private sealed class CaptureTarget : IFloatingTextDrawTarget
        {
            public readonly List<(Matrix4x4 matrix, float alpha, int vertices, float uv1YScale, Material material)> Calls = new();
            public bool Draw(FloatingTextStyle style, FloatingTextGeometry.SubMesh subMesh, in Matrix4x4 localToWorld,
                float alpha, float uv1YScale = 1f)
            {
                Calls.Add((localToWorld, alpha, subMesh.VertexCount, uv1YScale, subMesh.Material));
                return true;
            }
        }

        private TMP_FontAsset font;
        private FloatingTextStyle style;
        private GameObject cameraObject;
        private Camera camera;
        private FloatingTextRenderer renderer;

        [SetUp]
        public void SetUp()
        {
            font = TMP_FontAsset.CreateFontAsset(Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));
            font.hideFlags = HideFlags.HideAndDontSave;
            style = ScriptableObject.CreateInstance<FloatingTextStyle>();
            style.hideFlags = HideFlags.HideAndDontSave;
            style.Font = font;
            cameraObject = new GameObject("FloatingTextTestCamera") { hideFlags = HideFlags.HideAndDontSave };
            camera = cameraObject.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 5f;
            camera.transform.position = new Vector3(0f, 0f, -10f);
            renderer = new FloatingTextRenderer(4, 64) { Camera = camera };
            renderer.SetClock(0d, 0d);
        }

        [TearDown]
        public void TearDown()
        {
            renderer.Dispose();
            UnityEngine.Object.DestroyImmediate(cameraObject);
            UnityEngine.Object.DestroyImmediate(style);
            UnityEngine.Object.DestroyImmediate(font);
        }

        [Test]
        public void BuildsGeometryAndReportsScreenBounds()
        {
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 1568805, out var handle), Is.True);
            renderer.SetClock(.5d, .5d);
            Assert.That(renderer.TrySample(handle, out var sample), Is.EqualTo(FloatingTextSampleState.Ready));
            Assert.That(sample.Bounds.Width, Is.GreaterThan(0f));
            Assert.That(sample.Bounds.Height, Is.GreaterThan(0f));
            var target = new CaptureTarget();
            renderer.Draw(target);
            Assert.That(target.Calls.Count, Is.GreaterThan(0));
            Assert.That(target.Calls[0].vertices, Is.EqualTo(7 * 4), "one quad per digit");
        }

        [Test]
        public void FormatsWithSeparatorAndRebuildsOnlyOnChange()
        {
            style.ThousandsSeparator = ",";
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 1234567, out var handle), Is.True);
            long builds = renderer.GeometryBuilds;
            Assert.That(renderer.TryUpdateNumber(handle, 1234567, false), Is.EqualTo(FloatingTextApplyResult.Applied));
            Assert.That(renderer.GeometryBuilds, Is.EqualTo(builds), "an unchanged total does not rebuild glyphs");
            Assert.That(renderer.TryUpdateNumber(handle, 1234999, true), Is.EqualTo(FloatingTextApplyResult.Applied));
            Assert.That(renderer.GeometryBuilds, Is.EqualTo(builds + 1));
            renderer.SetClock(.5d, .5d);
            var target = new CaptureTarget();
            renderer.Draw(target);
            Assert.That(target.Calls.Count, Is.GreaterThan(0));
            Assert.That(target.Calls[0].vertices, Is.EqualTo(9 * 4), "seven digits and two separators");
        }

        [Test]
        public void LifetimeLeaveAndRetireFollowTheStyle()
        {
            style.Lifetime = 1f;
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 1, out var normal), Is.True);
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 2, out var retired), Is.True);
            renderer.SetClock(.3d, .3d);
            renderer.Retire(retired);
            renderer.SetClock(.41d, .41d);
            Assert.That(renderer.TrySample(retired, out _), Is.EqualTo(FloatingTextSampleState.Ready));
            renderer.SetClock(.43d, .43d);
            Assert.That(renderer.TrySample(retired, out _), Is.EqualTo(FloatingTextSampleState.Expired), "retire lasts 0.12 s");
            renderer.SetClock(1.1d, 1.1d);
            Assert.That(renderer.TrySample(normal, out var leaving), Is.EqualTo(FloatingTextSampleState.Ready));
            Assert.That(leaving.Leaving, Is.True);
            renderer.SetClock(1.21d, 1.21d);
            Assert.That(renderer.TrySample(normal, out _), Is.EqualTo(FloatingTextSampleState.Expired), "1 s + 0.2 s leave");
        }

        [Test]
        public void StaleHandlesNeverAddressReusedSlots()
        {
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 1, out var first), Is.True);
            renderer.Release(first);
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 2, out var second), Is.True);
            Assert.That(second.Index, Is.EqualTo(first.Index));
            Assert.That(renderer.TryUpdateNumber(first, 99, false), Is.EqualTo(FloatingTextApplyResult.Expired));
            Assert.That(renderer.TrySample(first, out _), Is.EqualTo(FloatingTextSampleState.Expired));
            renderer.Release(first);
            Assert.That(renderer.ActiveCount, Is.EqualTo(1));
        }

        [Test]
        public void PlacementMovesTheDrawnDisplayInScreenPixels()
        {
            style.PlacementSmoothing = 0f;
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 5, out var handle), Is.True);
            renderer.SetClock(.5d, .5d);
            var before = new CaptureTarget();
            renderer.Draw(before);
            renderer.ApplyPlacement(handle, new FloatingTextPlacement { OffsetY = 100f, Visible = true });
            var after = new CaptureTarget();
            renderer.Draw(after);
            float ppu = FloatingTextRenderer.PixelsPerUnit(camera, Vector3.zero);
            float moved = after.Calls[0].matrix.m13 - before.Calls[0].matrix.m13;
            Assert.That(moved, Is.EqualTo(100f / ppu).Within(1e-3f));
        }

        [Test]
        public void TextUsesTheSameLayoutContract()
        {
            var request = FloatingTextRequest.ForText(style, Vector3.zero, "Ready");
            Assert.That(renderer.TryCreate(request, 0, out var handle), Is.True);
            renderer.SetClock(.2d, .2d);
            Assert.That(renderer.TrySample(handle, out var sample), Is.EqualTo(FloatingTextSampleState.Ready));
            Assert.That(sample.Bounds.IsEmpty, Is.False);
        }

        [Test]
        public void SteadyDrawDoesNotAllocate()
        {
            for (int i = 0; i < 32; i++)
                Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, new Vector3(i * .1f, 0f, 0f)), 1000 + i, out _), Is.True);
            var target = new NullTarget();
            renderer.SetClock(.3d, .3d);
            renderer.Draw(target);
            Assert.That(() =>
            {
                var probe = new byte[256];
                GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(), "Unity GC allocation constraint must detect positive control allocations.");
            Assert.That(() =>
            {
                for (int frame = 0; frame < 10; frame++)
                {
                    renderer.SetClock(.3d + frame * .016d, .3d + frame * .016d);
                    renderer.Draw(target);
                }
            }, AllocIs.Not.AllocatingGCMemory(), "Steady FloatingTextRenderer.Draw must allocate zero managed bytes.");
        }

        [Test]
        public void FontOverrideUsesItsOwnMaterialAndDrawsWithScaledUv1()
        {
            var altFont = TMP_FontAsset.CreateFontAsset(Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));
            var overrideMat = new Material(font.material) { hideFlags = HideFlags.HideAndDontSave };
            altFont.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                style.MaterialOverride = overrideMat;
                var request = FloatingTextRequest.ForText(style, Vector3.zero, "Alt");
                request.FontOverride = altFont;
                request.Scale = 1.85f;
                Assert.That(renderer.TryCreate(request, 0, out _), Is.True);
                renderer.SetClock(.5d, .5d);
                var target = new CaptureTarget();
                renderer.Draw(target);
                Assert.That(target.Calls.Count, Is.GreaterThan(0));
                Assert.That(target.Calls[0].material, Is.SameAs(altFont.material),
                    "a language font override must not inherit another font's material override");
                Assert.That(target.Calls[0].uv1YScale, Is.GreaterThan(1.4f),
                    "uv1YScale must carry the animated display scale for crisp SDF batching");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(overrideMat);
                UnityEngine.Object.DestroyImmediate(altFont);
            }
        }

        [Test]
        public void ShortenNumbersFormatsCompactlyAndSkipsUnchangedRebuild()
        {
            style.ShortenNumbers = true;
            style.ShortenThreshold = 10000d;
            style.ShortenDecimals = 1;
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 1568805, out var millions), Is.True);
            long builds = renderer.GeometryBuilds;
            // 1,568,805 and 1,570,000 both shorten to "1.6M"; glyph geometry must not rebuild.
            Assert.That(renderer.TryUpdateNumber(millions, 1570000, true), Is.EqualTo(FloatingTextApplyResult.Applied));
            Assert.That(renderer.GeometryBuilds, Is.EqualTo(builds), "unchanged shortened text skips TMP rebuild");
            renderer.SetClock(.5d, .5d);
            var target = new CaptureTarget();
            renderer.Draw(target);
            Assert.That(target.Calls[0].vertices, Is.EqualTo(4 * 4), "\"1.6M\" has 4 characters");

            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 25000, out _), Is.True);
            target.Calls.Clear();
            renderer.SetClock(.6d, .6d);
            renderer.Draw(target);
            Assert.That(target.Calls[1].vertices, Is.EqualTo(3 * 4), "\"25K\" trims trailing .0");
        }

        [Test]
        public void RotatedSampleBoundsEncloseEveryDrawnCorner()
        {
            style.Modules.Clear();
            style.Modules.Add(new FloatingTextFadeIn
            {
                Duration = .12f, AlphaDuration = .01f, UseScaleCurve = true,
                ScaleCurve = FloatingTextFadeIn.DefaultCriticalCurve(),
            });
            style.Modules.Add(new FloatingTextRotation { MinAngle = 12f, MaxAngle = 12f, UseAlternatingSide = true, ReturnDuration = .2f });
            style.MarkChanged();

            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 9876543,
                new FloatingTextSpawnHint(0, 1), out var handle), Is.True);
            renderer.SetClock(.04d, .04d);
            Assert.That(renderer.TrySample(handle, out var sample), Is.EqualTo(FloatingTextSampleState.Ready));
            Assert.That(sample.HasFloor, Is.True);

            var target = new CaptureTarget();
            renderer.Draw(target);
            Assert.That(target.Calls.Count, Is.EqualTo(1));
            var matrix = target.Calls[0].matrix;

            // Verify sample.Bounds encloses every drawn vertex projected to screen space.
            var builder = new FloatingTextGeometryBuilder();
            var geom = new FloatingTextGeometry();
            try
            {
                var req = FloatingTextRequest.Number(style, Vector3.zero);
                int len = builder.FormatNumber(9876543, style, null, null);
                Assert.That(builder.Build(style, req, 9876543, len, geom), Is.True);
                for (int s = 0; s < geom.SubMeshCount; s++)
                {
                    var sub = geom.SubMeshes[s];
                    for (int v = 0; v < sub.VertexCount; v++)
                    {
                        var sp = camera.WorldToScreenPoint(matrix.MultiplyPoint3x4(sub.Vertices[v]));
                        Assert.That(sp.x, Is.InRange(sample.Bounds.XMin - .5f, sample.Bounds.XMax + .5f));
                        Assert.That(sp.y, Is.InRange(sample.Bounds.YMin - .5f, sample.Bounds.YMax + .5f));
                    }
                }
            }
            finally { builder.Dispose(); }
        }

        [Test]
        public void PostMergeReadableFloorExtendsLifetimeAndClearResetsDeterministicSeeds()
        {
            style.Lifetime = .5f;
            style.MinPostMergeReadableSeconds = .2f;
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 100, out var handle), Is.True);
            renderer.SetClock(.45d, .45d);
            Assert.That(renderer.TryUpdateNumber(handle, 250, true), Is.EqualTo(FloatingTextApplyResult.Applied));
            renderer.SetClock(.58d, .58d);
            Assert.That(renderer.TrySample(handle, out var sample), Is.EqualTo(FloatingTextSampleState.Ready));
            Assert.That(sample.Leaving, Is.False, "merged total stays readable past original 0.5 s lifetime");

            renderer.Clear();
            renderer.SetClock(0d, 0d);
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 42, out var a), Is.True);
            renderer.SetClock(.25d, .25d);
            Assert.That(renderer.TrySample(a, out var firstSample), Is.EqualTo(FloatingTextSampleState.Ready));

            renderer.Clear();
            renderer.SetClock(0d, 0d);
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 42, out var b), Is.True);
            renderer.SetClock(.25d, .25d);
            Assert.That(renderer.TrySample(b, out var replaySample), Is.EqualTo(FloatingTextSampleState.Ready));
            Assert.That(replaySample.Bounds.XMin, Is.EqualTo(firstSample.Bounds.XMin).Within(1e-4f));
            Assert.That(replaySample.Bounds.YMin, Is.EqualTo(firstSample.Bounds.YMin).Within(1e-4f));
        }

        [Test]
        public void ScaleAndColorByNumberRespectExplicitColorAndMultiplicativeReserve()
        {
            style.Modules.Clear();
            style.Modules.Add(new FloatingTextFadeIn
            {
                Duration = .1f, AlphaDuration = .01f, UseScaleCurve = true,
                ScaleCurve = FloatingTextFadeIn.DefaultCriticalCurve(), // peak 1.16
            });
            style.Modules.Add(new FloatingTextPulse { Duration = .1f, Amplitude = .1f }); // 1.10
            style.Modules.Add(new FloatingTextScaleByNumber { FromValue = 100, ToValue = 1000, FromScale = 1f, ToScale = 1.4f, MaxScale = 1.4f });
            style.Modules.Add(new FloatingTextColorByNumber { FromValue = 100, ToValue = 1000 });
            style.MarkChanged();

            Assert.That(style.LayoutScaleReserve, Is.EqualTo(1.16f * 1.10f * 1.4f).Within(1e-3f),
                "layout reserve multiplies enabled module peak factors");

            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 100, out _), Is.True);
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, Vector3.zero), 1000, out _), Is.True);
            renderer.SetClock(.3d, .3d);
            var target = new CaptureTarget();
            renderer.Draw(target);
            Assert.That(target.Calls[1].uv1YScale, Is.EqualTo(target.Calls[0].uv1YScale * 1.4f).Within(1e-3f));

            // ColorByNumber tints high values reddish when no explicit colour is set; explicit request colour wins.
            var builder = new FloatingTextGeometryBuilder();
            var geom = new FloatingTextGeometry();
            try
            {
                var autoReq = FloatingTextRequest.Number(style, Vector3.zero);
                int len = builder.FormatNumber(1000, style, null, null);
                Assert.That(builder.Build(style, autoReq, 1000, len, geom), Is.True);
                var autoColor = geom.SubMeshes[0].Colors[0];
                Assert.That(autoColor.r, Is.GreaterThan(autoColor.g), "ColorByNumber tints max value reddish");

                var explicitReq = FloatingTextRequest.Number(style, Vector3.zero);
                explicitReq.HasColor = true;
                explicitReq.Color = new Color32(10, 200, 30, 255);
                Assert.That(builder.Build(style, explicitReq, 1000, len, geom), Is.True);
                var explicitColor = geom.SubMeshes[0].Colors[0];
                Assert.That(explicitColor.g, Is.GreaterThan(explicitColor.r), "explicit request colour overrides ColorByNumber");
                Assert.That(explicitColor.g, Is.GreaterThan(explicitColor.b));
            }
            finally { builder.Dispose(); }
        }

        [Test]
        public void DrawSortsBackToFrontByPriorityLeavingAndRecencyEvenWithReusedSlots()
        {
            style.Lifetime = 1f;
            // Create and release slot 0 so a later high-priority display reuses slot 0 (lower array index).
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, new Vector3(-2f, 0f, 0f)), 1,
                new FloatingTextSpawnHint(0, 1, priority: 0), out var temp), Is.True);
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, new Vector3(0f, 0f, 0f)), 2,
                new FloatingTextSpawnHint(1, -1, priority: 0), out _), Is.True);
            renderer.Release(temp);
            // Reuses slot 0, but has priority 2 so it must draw LAST (on top of slot 1).
            Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, new Vector3(3f, 0f, 0f)), 999,
                new FloatingTextSpawnHint(0, 1, priority: 2), out var crit), Is.True);
            Assert.That(crit.Index, Is.EqualTo(0));
            renderer.SetClock(.5d, .5d);
            var target = new CaptureTarget();
            renderer.Draw(target);
            Assert.That(target.Calls.Count, Is.EqualTo(2));
            Assert.That(target.Calls[1].matrix.m03, Is.GreaterThan(target.Calls[0].matrix.m03),
                "higher-priority display in reused slot 0 must draw last (in front)");
        }

        [Test]
        public void RightEdgeSpawnDeflectsParabolicVelocityInward()
        {
            style.Modules.Clear();
            style.Modules.Add(new FloatingTextVelocity
            {
                MinVelocity = new Vector2(2f, 4f), MaxVelocity = new Vector2(3.5f, 5.5f),
                Drag = new Vector2(1.5f, .8f), Gravity = 10f, UseFanLanes = true,
            });
            style.MarkChanged();
            // Orthographic size 5, aspect ~16/9 -> near right edge in world space.
            Vector3 rightEdge = camera.ViewportToWorldPoint(new Vector3(.95f, .5f, 10f));
            for (int i = 0; i < 4; i++)
            {
                Assert.That(renderer.TryCreate(FloatingTextRequest.Number(style, rightEdge), 100 + i,
                    new FloatingTextSpawnHint(i, i % 2 == 0 ? 1 : -1), out var h), Is.True);
                renderer.SetClock(.2d, .2d);
                Assert.That(renderer.TrySample(h, out var sample), Is.EqualTo(FloatingTextSampleState.Ready));
                float anchorX = camera.WorldToScreenPoint(rightEdge).x;
                Assert.That(sample.Bounds.CenterX, Is.LessThan(anchorX),
                    $"lane {i} near right edge must fan leftward into open screen space");
                renderer.Clear();
                renderer.SetClock(0d, 0d);
            }
        }

        [Test]
        public void WhiteImpactFlashAndCrowdCompactBackgroundFormatKeepZeroSteadyGc()
        {
            style.Modules.Clear();
            style.Modules.Add(new FloatingTextImpactTint { SpawnWhite = .40f, HoldSeconds = .03f, DecaySeconds = .08f, CrowdFlashScale = .20f });
            style.Modules.Add(new FloatingTextAffix { Prefix = "!" });
            style.MarkChanged();

            var req = FloatingTextRequest.Number(style, Vector3.zero);
            req.HasColor = true;
            req.Color = new Color32(20, 100, 200, 255);

            // Hero Focus at N=32 keeps full digits + affix ("!40171" = 6 chars).
            Assert.That(renderer.TryCreate(req, 40171d,
                new FloatingTextSpawnHint(0, 1, priority: 2, isFocus: true, crowd01: .1f, visibleDamageCount: 32, groupSeed: 1), out var hero), Is.True);
            // Background crit at N=32 omits affix and compacts 5-digit 40171 -> "40.2K" (5 chars).
            Assert.That(renderer.TryCreate(req, 40171d,
                new FloatingTextSpawnHint(1, 1, priority: 2, isFocus: false, crowd01: .1f, visibleDamageCount: 32, groupSeed: 1), out var bg), Is.True);

            var target = new CaptureTarget();
            renderer.SetClock(.01d, .01d);
            renderer.Draw(target);
            Assert.That(target.Calls.Count, Is.EqualTo(2));
            // Back-to-front: bg draws first ("40.2K" = 5 chars -> 20 verts), hero draws second ("!40171" = 6 chars -> 24 verts).
            Assert.That(target.Calls[0].vertices, Is.EqualTo(5 * 4), "crowded background 5-digit crit compacts to 40.2K without affix");
            Assert.That(target.Calls[1].vertices, Is.EqualTo(6 * 4), "hero focus keeps full digits and affix");

            // Warmup done; steady flash frames allocate 0 bytes.
            var nullTarget = new NullTarget();
            Assert.That(() =>
            {
                var probe = new byte[256];
                GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(), "Unity GC allocation constraint must detect positive control allocations.");
            Assert.That(() =>
            {
                for (int f = 0; f < 10; f++)
                {
                    renderer.SetClock(.01d + f * .005d, .01d + f * .005d);
                    renderer.Draw(nullTarget);
                }
            }, AllocIs.Not.AllocatingGCMemory(), "Steady flash FloatingTextRenderer.Draw frames must allocate zero managed bytes.");
        }

        private sealed class NullTarget : IFloatingTextDrawTarget
        {
            public bool Draw(FloatingTextStyle style, FloatingTextGeometry.SubMesh subMesh, in Matrix4x4 localToWorld,
                float alpha, float uv1YScale = 1f) => true;
        }
    }

    public sealed class FloatingTextModuleTests
    {
        [Test]
        public void FadeInStartsSmallAndTransparent()
        {
            var pose = FloatingTextPose.Identity;
            new FloatingTextFadeIn().Evaluate(new FloatingTextModuleContext { Age = 0f }, ref pose);
            Assert.That(pose.Scale.x, Is.EqualTo(.5f).Within(1e-5f));
            Assert.That(pose.Alpha, Is.Zero);
        }

        [Test]
        public void RiseMatchesDiscreteStepLerp()
        {
            var rise = new FloatingTextRise { Speed = 5f, StepSeconds = 1f / 60f };
            float remaining = 1f;
            for (int step = 0; step < 30; step++) remaining -= remaining * Mathf.Min(1f, (1f / 60f) * 5f);
            Assert.That(rise.Progress(.5f), Is.EqualTo(1f - remaining).Within(1e-4f));
        }

        [Test]
        public void FadeOutShakesAndScalesLikeDamageNumbersPro()
        {
            var fade = new FloatingTextFadeOut();
            var pose = FloatingTextPose.Identity;
            fade.Evaluate(new FloatingTextModuleContext { LeaveAge = .1f }, ref pose);
            float f = .5f, inverse = f - 1f;
            Assert.That(pose.Scale.x, Is.EqualTo(Mathf.Lerp(.6f, 1f, f)).Within(1e-5f));
            Assert.That(pose.Scale.y, Is.EqualTo(Mathf.Lerp(1.4f, 1f, f)).Within(1e-5f));
            Assert.That(pose.LocalOffset.y, Is.EqualTo(-1f * Mathf.Sin(inverse * 2f) * inverse).Within(1e-5f));
            Assert.That(pose.Alpha, Is.EqualTo(.25f).Within(1e-5f));
        }

        [Test]
        public void PulseDecaysQuadraticallyAndStopsWhenLeaving()
        {
            var pulse = new FloatingTextPulse();
            var pose = FloatingTextPose.Identity;
            pulse.Evaluate(new FloatingTextModuleContext { PulseAge = .06f, LeaveAge = -1f }, ref pose);
            Assert.That(pose.Scale.x, Is.EqualTo(1f + .1f * .25f).Within(1e-5f));
            pose = FloatingTextPose.Identity;
            pulse.Evaluate(new FloatingTextModuleContext { PulseAge = .01f, LeaveAge = .01f }, ref pose);
            Assert.That(pose.Scale.x, Is.EqualTo(1f));
        }

        [Test]
        public void VelocityClosedFormMatchesAnalyticalAndDiscreteIntegration()
        {
            // Zero drag: exact projectile motion v0*t + 0.5*a*t^2.
            Assert.That(FloatingTextVelocity.Integrate(4f, -9.8f, 0f, .5f),
                Is.EqualTo(4f * .5f - .5f * 9.8f * .25f).Within(1e-5f));
            // Tiny drag uses Taylor branch without catastrophic cancellation.
            Assert.That(FloatingTextVelocity.Integrate(4f, -9.8f, 1e-6f, .5f),
                Is.EqualTo(4f * .5f - .5f * 9.8f * .25f).Within(1e-4f));
            // Non-zero drag matches fine-grained Euler integration.
            float v = 5f, y = 0f, k = 2.4f, g = -9.5f, dt = 1e-4f;
            for (int i = 0; i < 6000; i++) { v += (g - k * v) * dt; y += v * dt; }
            Assert.That(FloatingTextVelocity.Integrate(5f, g, k, .6f), Is.EqualTo(y).Within(1e-3f));
        }

        [Test]
        public void RotationTiltsWithSpraySideAndSnapsBackToZero()
        {
            var rot = new FloatingTextRotation { MinAngle = 2f, MaxAngle = 2f, UseAlternatingSide = true, ReturnDuration = .1f };
            var right = FloatingTextPose.Identity;
            rot.Evaluate(new FloatingTextModuleContext { Age = 0f, SideSign = 1 }, ref right);
            Assert.That(right.RotationDegrees, Is.EqualTo(-2f).Within(1e-5f));

            var left = FloatingTextPose.Identity;
            rot.Evaluate(new FloatingTextModuleContext { Age = 0f, SideSign = -1 }, ref left);
            Assert.That(left.RotationDegrees, Is.EqualTo(2f).Within(1e-5f));

            var settled = FloatingTextPose.Identity;
            rot.Evaluate(new FloatingTextModuleContext { Age = .1f, SideSign = 1 }, ref settled);
            Assert.That(settled.RotationDegrees, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void DecayingShakeStopsAfterDecayDuration()
        {
            var shake = new FloatingTextShake { Offset = new Vector2(.1f, .05f), Frequency = 80f, DecayDuration = .1f };
            var early = FloatingTextPose.Identity;
            shake.Evaluate(new FloatingTextModuleContext { Age = .02f }, ref early);
            Assert.That(early.WorldOffset.sqrMagnitude, Is.GreaterThan(0f));

            var after = FloatingTextPose.Identity;
            shake.Evaluate(new FloatingTextModuleContext { Age = .12f }, ref after);
            Assert.That(after.WorldOffset, Is.EqualTo(Vector2.zero));
        }

        [Test]
        public void ProfileAppliesLayoutSettingsAndHotSyncsOnVersionBump()
        {
            var profile = ScriptableObject.CreateInstance<FloatingTextProfile>();
            var host = new GameObject("FloatingTextProfileTest") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                profile.Layout.Mode = FloatingTextLayoutMode.Scatter;
                profile.Layout.MaxPerGroup = 24;
                profile.SafeMarginPixels = 32f;
                profile.HighDensityThreshold = 128;
                profile.MarkChanged();

                var sys = host.AddComponent<FloatingTextSystem>();
                sys.ApplyProfile(profile);
                Assert.That(sys.Layout.Mode, Is.EqualTo(FloatingTextLayoutMode.Scatter));
                Assert.That(sys.Layout.MaxPerGroup, Is.EqualTo(24));
                Assert.That(sys.SafeMarginPixels, Is.EqualTo(32f).Within(1e-5f));

                profile.Layout.Mode = FloatingTextLayoutMode.Fountain;
                profile.Layout.MaxPerGroup = 12;
                profile.SafeMarginPixels = 16f;
                profile.MarkChanged();
                sys.Profile = profile;
                Assert.That(sys.Layout.Mode, Is.EqualTo(FloatingTextLayoutMode.Fountain));
                Assert.That(sys.Layout.MaxPerGroup, Is.EqualTo(12));
                Assert.That(sys.SafeMarginPixels, Is.EqualTo(16f).Within(1e-5f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void TightenedParabolicDefaultsStayWithinTwoWorldUnitsAtHalfSecond()
        {
            var vel = new FloatingTextVelocity();
            float maxAbsX = 0f;
            for (int lane = 0; lane < 8; lane++)
            {
                var pose = FloatingTextPose.Identity;
                vel.Evaluate(new FloatingTextModuleContext
                {
                    Age = .5f, SideSign = 1, GroupOrdinal = lane, Random0 = 1f, Random1 = 1f,
                }, ref pose);
                maxAbsX = Mathf.Max(maxAbsX, Mathf.Abs(pose.WorldOffset.x));
            }
            Assert.That(maxAbsX, Is.InRange(1.2f, 2.3f),
                "normal hits should stay lively yet anchored near their own target without crossing distant neighbors");
        }

        [Test]
        public void GraduatedV3ModulesEvaluateImpactWhiteFlashDepthLaunchHangAndLogScale()
        {
            var impact = new FloatingTextImpact
            {
                Duration = .115f, ScaleX = FloatingTextImpact.DefaultCriticalX(), ScaleY = FloatingTextImpact.DefaultCriticalY(),
                CrowdOvershootScale = .50f, PulseDuration = .08f, PulseAmplitudeX = .045f, PulseAmplitudeY = .11f,
            };
            var heroPeak = FloatingTextPose.Identity;
            impact.Evaluate(new FloatingTextModuleContext { Age = .032f, IsFocus = true, Crowd01 = 1f }, ref heroPeak);
            Assert.That(heroPeak.Scale.x, Is.EqualTo(1.09f).Within(.02f));
            Assert.That(heroPeak.Scale.y, Is.EqualTo(1.25f).Within(.02f));

            var bgPeak = FloatingTextPose.Identity;
            impact.Evaluate(new FloatingTextModuleContext { Age = .032f, IsFocus = false, Crowd01 = 1f }, ref bgPeak);
            Assert.That(bgPeak.Scale.y, Is.EqualTo(1.125f).Within(.02f), "background overshoot halves in full crowd");

            var tint = new FloatingTextImpactTint { SpawnWhite = .32f, HoldSeconds = .024f, DecaySeconds = .065f, CrowdFlashScale = .20f };
            var flashHero = FloatingTextPose.Identity;
            tint.Evaluate(new FloatingTextModuleContext { Age = .01f, IsFocus = true, Crowd01 = 1f }, ref flashHero);
            Assert.That(flashHero.White01, Is.EqualTo(.32f).Within(1e-4f));
            var flashBg = FloatingTextPose.Identity;
            tint.Evaluate(new FloatingTextModuleContext { Age = .01f, IsFocus = false, Crowd01 = 1f }, ref flashBg);
            Assert.That(flashBg.White01, Is.EqualTo(.32f * .20f).Within(1e-4f));

            var depth = new FloatingTextDepth { HoldSeconds = .24f, EndSeconds = .48f, EndScale = .94f, EndAlpha = .84f, CrowdEndAlpha = .66f };
            var duringHold = FloatingTextPose.Identity;
            depth.Evaluate(new FloatingTextModuleContext { Age = .20f, ReadableAge = .20f, IsFocus = false, Crowd01 = 1f }, ref duringHold);
            Assert.That(duringHold.Alpha, Is.EqualTo(1f));
            Assert.That(duringHold.Scale.x, Is.EqualTo(1f));
            var afterRecede = FloatingTextPose.Identity;
            depth.Evaluate(new FloatingTextModuleContext { Age = .48f, ReadableAge = .48f, IsFocus = false, Crowd01 = 1f }, ref afterRecede);
            Assert.That(afterRecede.Alpha, Is.EqualTo(.66f).Within(1e-4f));
            Assert.That(afterRecede.Scale.x, Is.EqualTo(.94f).Within(1e-4f));

            var rise = new FloatingTextRise
            {
                UseAlternatingSide = true, UseScatterOrigin = true, UseLowDiscrepancyScatter = true,
                FocusScatterMultiplier = .35f, UseLaunchHang = true, LaunchDuration = .16f, LeaveRiseY = .22f,
                InitialOffset = new Vector2(0f, .35f), ScatterRadius = new Vector2(.85f, 1.55f),
                MinOffset = new Vector2(.30f, 1.55f), MaxOffset = new Vector2(.65f, 2.35f),
            };
            var atApex = FloatingTextPose.Identity;
            rise.Evaluate(new FloatingTextModuleContext { Age = .16f, LeaveAge = -1f, GroupOrdinal = 7, GroupSeed = 123, SideSign = 1, IsFocus = true, Random0 = .5f, Random1 = .5f }, ref atApex);
            var hanging = FloatingTextPose.Identity;
            rise.Evaluate(new FloatingTextModuleContext { Age = .40f, LeaveAge = -1f, GroupOrdinal = 7, GroupSeed = 123, SideSign = 1, IsFocus = true, Random0 = .5f, Random1 = .5f }, ref hanging);
            Assert.That(hanging.WorldOffset, Is.EqualTo(atApex.WorldOffset), "LaunchHang holds steady after 160ms launch until leave");

            var scaleNum = new FloatingTextScaleByNumber { FromValue = 4000d, ToValue = 1_800_000d, FromScale = 1f, ToScale = 1.12f, MaxScale = 1.12f, Logarithmic = true, FocusOnly = true };
            Assert.That(scaleNum.EvaluateScale(1_800_000d, isFocus: true), Is.EqualTo(1.12f).Within(1e-4f));
            Assert.That(scaleNum.EvaluateScale(1_800_000d, isFocus: false), Is.EqualTo(1f), "FocusOnly keeps background crits compact");
        }
    }
}
