using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Testing.Allocations;
using ZeroEngine.UI.Danmaku;

namespace ZeroEngine.UI.Tests.Editor.Danmaku.Allocations
{
    public sealed class DanmakuAllocationTests
    {
        [Test]
        public void DanmakuTrackScheduler_WarmedStep_AllocatesZeroManagedBytes()
        {
            var settings = new DanmakuSettings
            {
                MaxScrollTracks = 8,
                TrackHeight = 40f,
                BaseScrollDurationSeconds = 8f,
                MinHorizontalGap = 50f
            };
            var scheduler = new DanmakuTrackScheduler(settings);
            scheduler.UpdateViewport(1920f, 1080f);

            var msg = new DanmakuMessage("ZeroAllocSchedulerCheck");
            for (int i = 0; i < 6; i++)
                scheduler.TrySubmit(in msg, 180f, out _, out _);

            var completed = new List<int>(16);
            var spawned = new List<DanmakuPlacement>(16);

            AllocationAssert.Zero(
                () =>
                {
                    completed.Clear();
                    spawned.Clear();
                    scheduler.Step(1f / 60f, completed, spawned);
                },
                operations: 1,
                warmupIterations: 4,
                message: "DanmakuTrackScheduler.Step must allocate 0 bytes on warmed hot path.");
        }

        [Test]
        public void DanmakuOverlay_WarmedStep_AllocatesZeroManagedBytes()
        {
            var settings = new DanmakuSettings
            {
                MaxScrollTracks = 4,
                TrackHeight = 40f,
                BaseScrollDurationSeconds = 8f,
                MinHorizontalGap = 40f,
                UseSafeArea = true
            };

            var overlay = DanmakuOverlay.CreateStandalone(settings, "AllocTest_DanmakuOverlay");
            try
            {
                overlay.DeltaTimeProvider = () => 0f;
                overlay.WidthMeasurerOverride = m => Mathf.Max(40f, m.Text.Length * 14f);
                var rt = (RectTransform)overlay.transform;
                rt.sizeDelta = new Vector2(1280f, 720f);
                overlay.SetSafeAreaOverride(new Rect(0f, 0f, 1f, 1f));
                overlay.Prewarm(8);

                for (int i = 0; i < 4; i++)
                    overlay.Enqueue("WarmAllocItem_" + i);

                AllocationAssert.Zero(
                    () => overlay.Step(1f / 60f),
                    operations: 1,
                    warmupIterations: 4,
                    message: "DanmakuOverlay.Step must allocate 0 managed bytes on warmed hot path.");
            }
            finally
            {
                Object.DestroyImmediate(overlay.gameObject);
            }
        }
    }
}
