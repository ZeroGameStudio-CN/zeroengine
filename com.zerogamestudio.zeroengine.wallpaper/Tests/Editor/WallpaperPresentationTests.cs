using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Wallpaper.Tests
{
    public sealed class WallpaperPresentationTests
    {
        [Test]
        public void VisibilityEvaluator_FailOpenByDefault_AndNeverPausesOnUnverifiedPlatformOcclusion()
        {
            var evaluator = new WallpaperVisibilityEvaluator(WallpaperVisibilityPolicy.CreateDefault());
            evaluator.SetAttachedState(true, false, attachGeneration: 1, nowSeconds: 10d);

            evaluator.ReportOutput(new WallpaperOutputEvidence("display-0", WallpaperOutputState.Occluded, true, 11d, 1), 11d);
            WallpaperVisibilitySnapshot snap = evaluator.Evaluate(15d);

            Assert.That(snap.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
            Assert.That(snap.Reason, Is.EqualTo(WallpaperVisibilityReason.PlatformOcclusionUnverified));
        }

        [Test]
        public void VisibilityEvaluator_RequiresContinuousTwoSecondDwell_AndResetsOnAnyVisiblePixelOrUncertainSignal()
        {
            var evaluator = new WallpaperVisibilityEvaluator(WallpaperVisibilityPolicy.CreateWithPlatformOcclusion(2.0d));
            evaluator.SetAttachedState(true, false, attachGeneration: 1, nowSeconds: 0d);
            // Advance past initial wake-hold window (0.25s).
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Occluded, true, 1.0d, 1), 1.0d);

            Assert.That(evaluator.Evaluate(2.99d).Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.OccludedPendingDwell));

            // 1 visible pixel interrupts at 2.99s -> dwell resets to 0!
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Visible, true, 2.99d, 1), 2.99d);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
            Assert.That(evaluator.Current.OccludedDwellElapsedSeconds, Is.EqualTo(0d));

            // Re-occlude at 3.0s -> must wait full 2.0s again (not 0.01s).
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Occluded, true, 3.0d, 1), 3.0d);
            Assert.That(evaluator.Evaluate(4.5d).Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
            Assert.That(evaluator.Evaluate(5.0d).Tier, Is.EqualTo(WallpaperRenderTier.OccludedLowRate));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.ProvablyOccluded));
        }

        [Test]
        public void VisibilityEvaluator_MultiMonitor_AnyVisibleSecondaryOutputBlocksOcclusion()
        {
            var evaluator = new WallpaperVisibilityEvaluator(WallpaperVisibilityPolicy.CreateWithPlatformOcclusion(2.0d));
            evaluator.SetAttachedState(true, false, attachGeneration: 2, nowSeconds: 0d);

            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-primary", WallpaperOutputState.Occluded, true, 1.0d, 2), 1.0d);
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-secondary", WallpaperOutputState.Visible, true, 1.0d, 2), 1.0d);

            WallpaperVisibilitySnapshot snap = evaluator.Evaluate(10.0d);
            Assert.That(snap.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
            Assert.That(snap.Reason, Is.EqualTo(WallpaperVisibilityReason.SecondaryOutputVisible));

            // Only once BOTH monitors are provably occluded continuously for 2s does it enter OccludedLowRate.
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-primary", WallpaperOutputState.Occluded, true, 11.0d, 2), 11.0d);
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-secondary", WallpaperOutputState.Occluded, true, 11.0d, 2), 11.0d);
            Assert.That(evaluator.Evaluate(12.5d).Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
            Assert.That(evaluator.Evaluate(13.0d).Tier, Is.EqualTo(WallpaperRenderTier.OccludedLowRate));
        }

        [Test]
        public void VisibilityEvaluator_ExpiredOrGenerationMismatchedOrFallbackEvidence_ForcesVisibleImmediately()
        {
            var evaluator = new WallpaperVisibilityEvaluator(WallpaperVisibilityPolicy.CreateWithPlatformOcclusion(2.0d));
            evaluator.SetAttachedState(true, false, attachGeneration: 1, nowSeconds: 0d);
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Occluded, true, 1.0d, 1), 1.0d);
            Assert.That(evaluator.Evaluate(3.5d).Tier, Is.EqualTo(WallpaperRenderTier.OccludedLowRate));

            // Expire TTL (> 10s since 1.0s)
            WallpaperVisibilitySnapshot expired = evaluator.Evaluate(12.0d);
            Assert.That(expired.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
            Assert.That(expired.Reason, Is.EqualTo(WallpaperVisibilityReason.SignalExpired));

            // Wrong generation
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Occluded, true, 12.0d, 999), 12.0d);
            Assert.That(evaluator.Evaluate(15.0d).Reason, Is.EqualTo(WallpaperVisibilityReason.GenerationMismatch));

            // Fallback mode never enters OccludedLowRate
            evaluator.SetAttachedState(true, isFallbackMode: true, attachGeneration: 2, nowSeconds: 20.0d);
            evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Occluded, true, 21.0d, 2), 21.0d);
            Assert.That(evaluator.Evaluate(25.0d).Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.FallbackModeUncertain));
        }

        [Test]
        public void VisibilityEvaluator_100CycleOcclusionWakeup_ZeroVisibleFalseSleeps_AndImmediateWakeEvents()
        {
            var evaluator = new WallpaperVisibilityEvaluator(WallpaperVisibilityPolicy.CreateWithPlatformOcclusion(2.0d));
            int wakeEvents = 0;
            evaluator.WakeRequested += _ => wakeEvents++;
            evaluator.SetAttachedState(true, false, attachGeneration: 1, nowSeconds: 0d);

            double t = 1.0d;
            int visibleFalseSleeps = 0;

            for (int cycle = 0; cycle < 100; cycle++)
            {
                // Occlude for 2.1s -> enters OccludedLowRate
                evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Occluded, true, t, 1), t);
                t += 1.0d;
                if (evaluator.Evaluate(t).Tier != WallpaperRenderTier.VisibleFullQuality)
                    visibleFalseSleeps++;

                t += 1.1d;
                Assert.That(evaluator.Evaluate(t).Tier, Is.EqualTo(WallpaperRenderTier.OccludedLowRate));

                // Reveal / topology / unreliable / immediate wake alternates across cycles
                int wakeBefore = wakeEvents;
                t += 0.1d;
                if (cycle % 3 == 0)
                {
                    evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Visible, true, t, 1), t);
                }
                else if (cycle % 3 == 1)
                {
                    evaluator.NotifyTopologyChanged(t);
                }
                else
                {
                    evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Uncertain, false, t, 1), t);
                }

                if (evaluator.Current.Tier != WallpaperRenderTier.VisibleFullQuality)
                    visibleFalseSleeps++;
                Assert.That(wakeEvents, Is.GreaterThan(wakeBefore), $"Cycle {cycle} must emit synchronous wake");

                // Rapid jitter while visible must never false-sleep
                t += 0.5d;
                evaluator.ReportOutput(new WallpaperOutputEvidence("mon-0", WallpaperOutputState.Visible, true, t, 1), t);
                if (evaluator.Evaluate(t).Tier != WallpaperRenderTier.VisibleFullQuality)
                    visibleFalseSleeps++;
                t += 0.5d;
            }

            Assert.That(visibleFalseSleeps, Is.EqualTo(0));
        }

        [Test]
        public void VisibilityEvaluator_SessionLockDisplayOffAndUnattachedMinimize_EnterInvisibleZeroScene()
        {
            var evaluator = new WallpaperVisibilityEvaluator(WallpaperVisibilityPolicy.CreateDefault());
            evaluator.SetAttachedState(false, false, attachGeneration: 0, nowSeconds: 0d);

            // Session lock -> immediate InvisibleZeroScene
            evaluator.SetSessionLocked(true, 1.0d);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.InvisibleZeroScene));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.SessionLocked));

            // Unlock -> immediate VisibleFullQuality
            evaluator.SetSessionLocked(false, 2.0d);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));

            // Display off -> immediate InvisibleZeroScene
            evaluator.SetAllDisplaysOff(true, 3.0d);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.InvisibleZeroScene));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.DisplayPoweredOff));

            evaluator.SetAllDisplaysOff(false, 4.0d);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));

            // Minimized while UNATTACHED -> InvisibleZeroScene
            evaluator.SetWindowMinimized(true, 5.0d);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.InvisibleZeroScene));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.WindowMinimized));

            // Attached to desktop wallpaper -> minimized NEVER pauses!
            evaluator.SetAttachedState(true, false, attachGeneration: 1, nowSeconds: 6.0d);
            evaluator.SetWindowMinimized(true, 7.0d);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));
        }

        [Test]
        public void FramePacer_NeverSetsIntervalZero_SuspendsAndWakesSynchronously_AndRestoresIdempotently()
        {
            Assert.That(WallpaperFramePacer.ComputeOccludedRenderInterval(30, 1.0f), Is.EqualTo(30));
            Assert.That(WallpaperFramePacer.ComputeOccludedRenderInterval(1, 10.0f), Is.GreaterThanOrEqualTo(2));

            var backend = new FakeFramePacerBackend
            {
                TargetFrameRate = 120,
                VSyncCount = 1,
                RenderFrameInterval = 1,
                RunInBackground = false,
                UnscaledTimeSeconds = 10d
            };

            var pacer = new WallpaperFramePacer(backend);
            var suspensionLog = new List<bool>();
            pacer.SceneRenderSuspensionChanged += s => suspensionLog.Add(s);

            pacer.BeginSession(new WallpaperFramePacingConfig(visibleTargetFrameRate: 30, occludedTargetFrameRate: 1.0f, invisibleLoopFrameRate: 30, invisibleRenderFrameInterval: 30));
            Assert.That(backend.TargetFrameRate, Is.EqualTo(30));
            Assert.That(backend.VSyncCount, Is.EqualTo(0));
            Assert.That(backend.RenderFrameInterval, Is.EqualTo(1));
            Assert.That(backend.RunInBackground, Is.True);

            pacer.ApplyTier(WallpaperRenderTier.OccludedLowRate);
            Assert.That(backend.RenderFrameInterval, Is.EqualTo(30));
            Assert.That(pacer.IsSceneRenderSuspended, Is.False);

            pacer.ApplyTier(WallpaperRenderTier.InvisibleZeroScene);
            Assert.That(pacer.IsSceneRenderSuspended, Is.True);
            Assert.That(backend.RenderFrameInterval, Is.GreaterThanOrEqualTo(2));
            Assert.That(backend.TargetFrameRate, Is.EqualTo(30));

            pacer.RequestImmediateWake();
            Assert.That(pacer.IsSceneRenderSuspended, Is.False);
            Assert.That(backend.RenderFrameInterval, Is.EqualTo(1));
            Assert.That(backend.TargetFrameRate, Is.EqualTo(30));
            Assert.That(pacer.WakeCount, Is.EqualTo(1));

            // Idempotent EndSession restores exact original values
            pacer.EndSession();
            pacer.EndSession();
            Assert.That(backend.TargetFrameRate, Is.EqualTo(120));
            Assert.That(backend.VSyncCount, Is.EqualTo(1));
            Assert.That(backend.RenderFrameInterval, Is.EqualTo(1));
            Assert.That(backend.RunInBackground, Is.False);
            Assert.That(suspensionLog, Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void FramePacer_LowCpuSleepMode_DisablesUnityLimiterSpin_PacesExactInterval_AndWakesSynchronously()
        {
            var backend = new FakeFramePacerBackend
            {
                TargetFrameRate = 120,
                VSyncCount = 1,
                RenderFrameInterval = 1,
                RunInBackground = false,
                UnscaledTimeSeconds = 10.0d,
                AllowOsSleep = true
            };

            var pacer = new WallpaperFramePacer(backend);
            pacer.BeginSession(WallpaperFramePacingConfig.CreateLowCpuDefault(visibleTargetFrameRate: 30, occludedTargetFrameRate: 1.0f, invisibleWakePollMs: 50, occludedWakePollMs: 50));
            Assert.That(pacer.IsLowCpuSleepModeActive, Is.True);
            Assert.That(backend.TargetFrameRate, Is.EqualTo(30));

            // Occluded: kills Unity's busy-spin limiter (-1) and paces 1 Hz via TickUpdate / TickLateUpdate.
            pacer.ApplyTier(WallpaperRenderTier.OccludedLowRate);
            Assert.That(backend.TargetFrameRate, Is.EqualTo(-1));
            Assert.That(backend.RenderFrameInterval, Is.EqualTo(1));

            // Render tick at t=10.0 allows 1 render and schedules next at t=11.0.
            pacer.TickUpdate();
            Assert.That(pacer.IsSceneRenderSuspended, Is.False);
            pacer.TickLateUpdate();
            Assert.That(backend.WaitCalls, Is.EqualTo(0));

            // Intermediate tick at t=10.2 suspends scene cameras and sleeps cleanly <= 50ms.
            backend.UnscaledTimeSeconds = 10.2d;
            pacer.TickUpdate();
            Assert.That(pacer.IsSceneRenderSuspended, Is.True);
            pacer.TickLateUpdate();
            Assert.That(backend.WaitCalls, Is.EqualTo(1));
            Assert.That(backend.LastWaitMs, Is.EqualTo(50));

            // Next scheduled frame at t=11.0 re-enables camera without sleeping.
            backend.UnscaledTimeSeconds = 11.0d;
            pacer.TickUpdate();
            Assert.That(pacer.IsSceneRenderSuspended, Is.False);

            // Invisible: disables Unity limiter (-1), suspends cameras, sleeps 50ms per tick.
            pacer.ApplyTier(WallpaperRenderTier.InvisibleZeroScene);
            Assert.That(backend.TargetFrameRate, Is.EqualTo(-1));
            Assert.That(pacer.IsSceneRenderSuspended, Is.True);
            pacer.TickLateUpdate();
            Assert.That(backend.WaitCalls, Is.EqualTo(2));

            // Immediate wake signals event and restores 30 FPS + cameras synchronously.
            int signalsBefore = backend.SignalCalls;
            pacer.RequestImmediateWake();
            Assert.That(backend.SignalCalls, Is.GreaterThan(signalsBefore));
            Assert.That(pacer.IsSceneRenderSuspended, Is.False);
            Assert.That(backend.TargetFrameRate, Is.EqualTo(30));
            Assert.That(backend.RenderFrameInterval, Is.EqualTo(1));

            pacer.EndSession();
            Assert.That(backend.TargetFrameRate, Is.EqualTo(120));
            Assert.That(backend.VSyncCount, Is.EqualTo(1));
            Assert.That(backend.RunInBackground, Is.False);
        }

        [Test]
        public void WallpaperCanvasVisibility_RespectsCanvasGroupAlphaAndScreenSpaceCameraTarget()
        {
            var root = new GameObject("TestUiRoot");
            var camGo = new GameObject("TestPanelCam");
            try
            {
                var cam = camGo.AddComponent<Camera>();
                var canvasGo = new GameObject("TestCanvas");
                canvasGo.transform.SetParent(root.transform, false);
                var canvas = canvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceCamera;
                canvas.worldCamera = cam;
                var cg = canvasGo.AddComponent<CanvasGroup>();
                cg.alpha = 0f;

                var imgGo = new GameObject("TestImg");
                imgGo.transform.SetParent(canvasGo.transform, false);
                var img = imgGo.AddComponent<UnityEngine.UI.Image>();
                img.color = Color.white;

                Assert.That(WallpaperCanvasVisibility.HasVisibleScreenSpaceCameraCanvas(root.transform, cam), Is.False);
                cg.alpha = 1f;
                Assert.That(WallpaperCanvasVisibility.HasVisibleScreenSpaceCameraCanvas(root.transform, cam), Is.True);
                Assert.That(WallpaperCanvasVisibility.HasVisibleGraphicTypeContaining(root.transform, "Image"), Is.True);
                Assert.That(WallpaperCanvasVisibility.HasVisibleGraphicTypeContaining(root.transform, "TranslucentImage"), Is.False);

                var collected = new List<Canvas>();
                WallpaperCanvasVisibility.CollectActiveCanvases(root.transform, collected);
                Assert.That(collected.Count, Is.EqualTo(1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(camGo);
            }
        }

        [Test]
        public void VramBudgetEvaluator_Allows1080pAnd4KOnModernGpu_DisablesStaticCacheBeforeRecommendingSafeTier()
        {
            // 1080p HDR on 16GB GPU -> WithinBudget with static cache allowed
            WallpaperVramBudgetReport hd16 = WallpaperVramBudgetEvaluator.Evaluate(
                new WallpaperVramBudgetRequest(1920, 1080, msaaSamples: 1, hdrEnabled: true, wantsStaticBackdropCache: true, graphicsMemorySizeMb: 16384));
            Assert.That(hd16.Status, Is.EqualTo(WallpaperVramBudgetStatus.WithinBudget));
            Assert.That(hd16.AllowStaticBackdropCache, Is.True);
            Assert.That(hd16.RecommendSafeTier, Is.False);
            Assert.That(hd16.SuggestedSafeRenderScale, Is.EqualTo(1.0f));

            // 5K HDR on 4GB GPU -> StaticCache is 169 MiB (> 128 MiB cap), disables static cache first, keeps 1.0 renderScale!
            WallpaperVramBudgetReport fiveK4Gb = WallpaperVramBudgetEvaluator.Evaluate(
                new WallpaperVramBudgetRequest(5120, 2880, msaaSamples: 1, hdrEnabled: true, wantsStaticBackdropCache: true, graphicsMemorySizeMb: 4096));
            Assert.That(fiveK4Gb.AllowStaticBackdropCache, Is.False);
            Assert.That(fiveK4Gb.RecommendSafeTier, Is.False);
            Assert.That(fiveK4Gb.SuggestedSafeRenderScale, Is.EqualTo(1.0f));

            // 5K HDR + 4x MSAA on 1GB iGPU -> explicitly recommends safe tier (never silently applied)
            WallpaperVramBudgetReport fiveK1Gb = WallpaperVramBudgetEvaluator.Evaluate(
                new WallpaperVramBudgetRequest(5120, 2880, msaaSamples: 4, hdrEnabled: true, requiresDepthTexture: true, requiresOpaqueTexture: true, wantsStaticBackdropCache: true, graphicsMemorySizeMb: 1024));
            Assert.That(fiveK1Gb.AllowStaticBackdropCache, Is.False);
            Assert.That(fiveK1Gb.RecommendSafeTier, Is.True);
            Assert.That(fiveK1Gb.Status, Is.EqualTo(WallpaperVramBudgetStatus.SafeTierRecommended));
            Assert.That(fiveK1Gb.SuggestedSafeRenderScale, Is.LessThan(1.0f));
        }

        [Test]
        public void CameraSuspensionScope_PreservesOriginalDisabledCamera_AndSupportsDynamicExemptAndInvisibleSuspend()
        {
            var mainGo = new GameObject("TestMainCam");
            var disabledGo = new GameObject("TestDisabledCam");
            var panelGo = new GameObject("TestPanelCam");
            var idleGo = new GameObject("TestIdleCam");

            try
            {
                var mainCam = mainGo.AddComponent<Camera>();
                mainCam.cullingMask = 1 << 0;
                mainCam.enabled = true;

                var disabledCam = disabledGo.AddComponent<Camera>();
                disabledCam.cullingMask = 1 << 2;
                disabledCam.enabled = false;

                var panelCam = panelGo.AddComponent<Camera>();
                panelCam.cullingMask = 1 << 5;
                panelCam.enabled = true;

                var idleCam = idleGo.AddComponent<Camera>();
                idleCam.enabled = true;

                var scope = new WallpaperCameraSuspensionScope();
                scope.SuspendWorldCameras(c => c == idleCam);
                scope.TrackAndSuspendWorldCamera(disabledCam);

                Assert.That(mainCam.enabled, Is.False);
                Assert.That(mainGo.activeSelf, Is.True);
                Assert.That(panelCam.enabled, Is.False);
                Assert.That(idleCam.enabled, Is.True);

                // Dynamic exemption re-enables panelCam
                scope.SetWorldCameraExempt(panelCam, true);
                Assert.That(panelCam.enabled, Is.True);

                // Invisible zero-scene suspends idleCam AND exempt panelCam
                scope.SetInvisibleRenderSuspended(true, new[] { idleCam, panelCam });
                Assert.That(idleCam.enabled, Is.False);
                Assert.That(panelCam.enabled, Is.False);

                // Wake from invisible restores idleCam & exempt panelCam, keeps mainCam suspended!
                scope.SetInvisibleRenderSuspended(false);
                Assert.That(idleCam.enabled, Is.True);
                Assert.That(panelCam.enabled, Is.True);
                Assert.That(mainCam.enabled, Is.False);

                // Full idempotent restore restores mainCam=true, panelCam=true, disabledCam=false!
                scope.RestoreAll();
                scope.RestoreAll();
                Assert.That(mainCam.enabled, Is.True);
                Assert.That(mainCam.cullingMask, Is.EqualTo(1 << 0));
                Assert.That(disabledCam.enabled, Is.False);
                Assert.That(disabledCam.cullingMask, Is.EqualTo(1 << 2));
                Assert.That(panelCam.enabled, Is.True);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mainGo);
                UnityEngine.Object.DestroyImmediate(disabledGo);
                UnityEngine.Object.DestroyImmediate(panelGo);
                UnityEngine.Object.DestroyImmediate(idleGo);
            }
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [Test]
        public void Win32VisibilityMonitor_HandlesLockDisplayOffDimmedTopologyAndMinimizeCorrectly()
        {
            var backend = new FakeWin32VisibilityBackend { ValidWindow = (IntPtr)0x1234 };
            var monitor = new Win32WallpaperVisibilityMonitor(backend);
            var evaluator = new WallpaperVisibilityEvaluator(WallpaperVisibilityPolicy.CreateDefault());

            Assert.That(monitor.Start(backend.ValidWindow), Is.True);
            Assert.That(monitor.IsSessionNotificationActive, Is.True);
            Assert.That(monitor.IsPowerNotificationActive, Is.True);

            // Lock session -> InvisibleZeroScene
            backend.Dispatch(Win32WallpaperVisibilityMonitor.WM_WTSSESSION_CHANGE, (IntPtr)Win32WallpaperVisibilityMonitor.WTS_SESSION_LOCK, IntPtr.Zero);
            monitor.Poll(evaluator, 1.0d, isAttached: true);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.InvisibleZeroScene));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.SessionLocked));

            // Unlock -> VisibleFullQuality
            backend.Dispatch(Win32WallpaperVisibilityMonitor.WM_WTSSESSION_CHANGE, (IntPtr)Win32WallpaperVisibilityMonitor.WTS_SESSION_UNLOCK, IntPtr.Zero);
            monitor.Poll(evaluator, 2.0d, isAttached: true);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));

            // Display power OFF (0) -> InvisibleZeroScene
            backend.NextPowerGuid = Win32WallpaperVisibilityMonitor.GUID_CONSOLE_DISPLAY_STATE;
            backend.NextPowerValue = 0u;
            backend.Dispatch(Win32WallpaperVisibilityMonitor.WM_POWERBROADCAST, (IntPtr)Win32WallpaperVisibilityMonitor.PBT_POWERSETTINGCHANGE, (IntPtr)0x99);
            monitor.Poll(evaluator, 3.0d, isAttached: true);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.InvisibleZeroScene));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.DisplayPoweredOff));

            // Display DIMMED (2) -> still visible!
            backend.NextPowerValue = 2u;
            backend.Dispatch(Win32WallpaperVisibilityMonitor.WM_POWERBROADCAST, (IntPtr)Win32WallpaperVisibilityMonitor.PBT_POWERSETTINGCHANGE, (IntPtr)0x99);
            monitor.Poll(evaluator, 4.0d, isAttached: true);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));

            // Iconic when UNATTACHED -> InvisibleZeroScene; Iconic when ATTACHED -> Visible!
            backend.Iconic = true;
            monitor.Poll(evaluator, 5.0d, isAttached: false);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.InvisibleZeroScene));
            Assert.That(evaluator.Current.Reason, Is.EqualTo(WallpaperVisibilityReason.WindowMinimized));

            evaluator.SetAttachedState(true, false, attachGeneration: 1, nowSeconds: 6.0d);
            monitor.Poll(evaluator, 7.0d, isAttached: true);
            Assert.That(evaluator.Current.Tier, Is.EqualTo(WallpaperRenderTier.VisibleFullQuality));

            monitor.Stop();
            Assert.That(monitor.IsRunning, Is.False);
            Assert.That(backend.UnregisterSessionCalls, Is.EqualTo(1));
            Assert.That(backend.UnregisterPowerCalls, Is.EqualTo(2));
        }

        private sealed class FakeWin32VisibilityBackend : IWin32VisibilityBackend
        {
            private Action<IntPtr, uint, IntPtr, IntPtr> _listener;
            public IntPtr ValidWindow;
            public Guid NextPowerGuid;
            public uint NextPowerValue = 1u;
            public bool Iconic;
            public int UnregisterSessionCalls;
            public int UnregisterPowerCalls;

            public bool RegisterSessionNotification(IntPtr hwnd) => hwnd == ValidWindow;
            public void UnregisterSessionNotification(IntPtr hwnd) => UnregisterSessionCalls++;
            public IntPtr RegisterPowerSettingNotification(IntPtr hwnd, Guid settingGuid) => hwnd == ValidWindow ? (IntPtr)0x555 : IntPtr.Zero;
            public void UnregisterPowerSettingNotification(IntPtr handle) => UnregisterPowerCalls++;

            public bool AttachWindowMessageListener(IntPtr hwnd, Action<IntPtr, uint, IntPtr, IntPtr> listener)
            {
                if (hwnd != ValidWindow) return false;
                _listener = listener;
                return true;
            }

            public void DetachWindowMessageListener(Action<IntPtr, uint, IntPtr, IntPtr> listener) => _listener = null;

            public bool TryReadPowerSettingDword(IntPtr lParam, out Guid settingGuid, out uint value)
            {
                settingGuid = NextPowerGuid;
                value = NextPowerValue;
                return lParam != IntPtr.Zero;
            }

            public bool IsIconic(IntPtr hwnd) => Iconic;
            public bool IsWindow(IntPtr hwnd) => hwnd == ValidWindow;

            public void Dispatch(uint msg, IntPtr wParam, IntPtr lParam) => _listener?.Invoke(ValidWindow, msg, wParam, lParam);
        }
#endif

        private sealed class FakeFramePacerBackend : IWallpaperFramePacerBackend
        {
            public int TargetFrameRate { get; set; }
            public int VSyncCount { get; set; }
            public int RenderFrameInterval { get; set; } = 1;
            public bool RunInBackground { get; set; }
            public bool WillCurrentFrameRender => RenderFrameInterval <= 1;
            public double UnscaledTimeSeconds { get; set; }
            public bool AllowOsSleep { get; set; }
            public int WaitCalls { get; private set; }
            public int LastWaitMs { get; private set; }
            public int SignalCalls { get; private set; }

            public bool WaitInterruptible(int timeoutMs)
            {
                WaitCalls++;
                LastWaitMs = timeoutMs;
                return false;
            }

            public void SignalWake() => SignalCalls++;
            public void ResetWake() { }
        }
    }
}
