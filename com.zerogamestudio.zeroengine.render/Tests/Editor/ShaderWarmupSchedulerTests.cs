using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Render.Warmup;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class ShaderWarmupSchedulerTests
    {
        [Test]
        public void BuildVariantKey_NormalizesKeywordOrderAndSeparatesPasses()
        {
            string a = ShaderWarmupScheduler<string>.BuildVariantKey("Hidden/Test", 0, new[] { "KW_B", "KW_A", "" });
            string b = ShaderWarmupScheduler<string>.BuildVariantKey("Hidden/Test", 0, new[] { "KW_A", "KW_B" });
            string c = ShaderWarmupScheduler<string>.BuildVariantKey("Hidden/Test", 1, new[] { "KW_A", "KW_B" });

            Assert.That(a, Is.EqualTo(b));
            Assert.That(a, Is.Not.EqualTo(c));
        }

        [Test]
        public void BootGateProtectsFirstFrameAndBlocksSameFrameRepeatFlush()
        {
            Assert.That(ShaderWarmupScheduler<string>.CanDispatch(5, -1, true, false), Is.False);
            Assert.That(ShaderWarmupScheduler<string>.CanDispatch(6, -1, true, true), Is.True);
            Assert.That(ShaderWarmupScheduler<string>.CanDispatch(6, 6, true, true), Is.False);
            Assert.That(ShaderWarmupScheduler<string>.CanDispatch(7, 6, false, false), Is.True);

            var sched = new ShaderWarmupScheduler<string>();
            sched.BeginBootSession(hasBootGate: true, hasCollectionToLoad: false);
            Assert.That(sched.Enqueue("k1", "j1", isBootBatch: true), Is.True);
            Assert.That(sched.Enqueue("k1", "j1", isBootBatch: true), Is.False, "Duplicate key must be rejected.");

            int ran = 0;
            Assert.That(sched.Tick(10, 0, WarmupBudget.DefaultDesktop, bootGateReleased: false, false, false, false, null, _ => { ran++; return ShaderWarmupDispatchOutcome.CompletedWarm; }, null), Is.EqualTo(0));
            Assert.That(ran, Is.EqualTo(0));
            Assert.That(sched.GetProgress(runnerActive: true, false).IsBootGraphicsPending, Is.True);

            Assert.That(sched.Tick(11, 20, WarmupBudget.DefaultDesktop, bootGateReleased: true, false, false, false, null, _ => { ran++; return ShaderWarmupDispatchOutcome.CompletedWarm; }, null), Is.EqualTo(1));
            Assert.That(ran, Is.EqualTo(1));
            Assert.That(sched.GetProgress(runnerActive: true, false).BootGraphicsDrained, Is.True);
            Assert.That(sched.GetProgress(runnerActive: true, false).IsBootGraphicsPending, Is.False);
        }

        [Test]
        public void CollectionAndJobsAlternateFairlyWithoutStarvationAndStepDuringAsyncDriverWait()
        {
            Assert.That(ShaderWarmupScheduler<string>.ShouldStepCollection(true, true, false, false), Is.False);
            Assert.That(ShaderWarmupScheduler<string>.ShouldStepCollection(true, true, false, true), Is.True);
            Assert.That(ShaderWarmupScheduler<string>.ShouldStepCollection(true, true, true, false), Is.True);
            Assert.That(ShaderWarmupScheduler<string>.ShouldStepCollection(true, false, false, false), Is.True);
            Assert.That(ShaderWarmupScheduler<string>.ShouldStepCollection(false, true, true, true), Is.False);

            var sched = new ShaderWarmupScheduler<string>();
            sched.BeginBootSession(hasBootGate: false, hasCollectionToLoad: true);
            sched.SetCollectionStatus(WarmupCollectionStatus.Warming);
            sched.Enqueue("j1", "j1", isBootBatch: true);
            sched.Enqueue("j2", "j2", isBootBatch: true);

            var trace = new List<string>();
            int svcLeft = 2;
            bool StepSvc()
            {
                trace.Add("svc");
                if (--svcLeft == 0)
                    sched.SetCollectionStatus(WarmupCollectionStatus.Completed);
                return true;
            }

            // Frame 1: job first; Frame 2: svc; Frame 3: job; Frame 4: svc
            for (int f = 1; f <= 4; f++)
            {
                sched.Tick(f, f * 20.0, WarmupBudget.DefaultDesktop, true, false, false, false,
                    StepSvc,
                    j => { trace.Add(j); return ShaderWarmupDispatchOutcome.CompletedWarm; },
                    null);
            }

            Assert.That(trace, Is.EqualTo(new[] { "j1", "svc", "j2", "svc" }));
            var prog = sched.GetProgress(runnerActive: true, false);
            Assert.That(prog.BootGraphicsDrained, Is.True);
            Assert.That(prog.WarmedJobCount, Is.EqualTo(2));
            Assert.That(prog.WarmedSvcBatchCount, Is.EqualTo(2));
            Assert.That(prog.CollectionStatus, Is.EqualTo(WarmupCollectionStatus.Completed));
        }

        [Test]
        public void FailedSvcAllowsBootDrainWithoutFalselyReportingCompleted_AndRuntimeJobsDoNotRearmBootGate()
        {
            var sched = new ShaderWarmupScheduler<string>();
            sched.BeginBootSession(hasBootGate: false, hasCollectionToLoad: true);
            sched.SetCollectionStatus(WarmupCollectionStatus.Failed);

            var afterFail = sched.GetProgress(runnerActive: true, false);
            Assert.That(afterFail.CollectionStatus, Is.EqualTo(WarmupCollectionStatus.Failed));
            Assert.That(afterFail.BootGraphicsDrained, Is.True);
            Assert.That(afterFail.IsBootGraphicsPending, Is.False);

            Assert.That(sched.Enqueue("combat-mat", "combat", isBootBatch: false), Is.True);
            var withRuntime = sched.GetProgress(runnerActive: true, false);
            Assert.That(withRuntime.RuntimePendingJobCount, Is.EqualTo(1));
            Assert.That(withRuntime.BootPendingJobCount, Is.EqualTo(0));
            Assert.That(withRuntime.IsBootGraphicsPending, Is.False, "Runtime material warmup must never rearm Loading handoff gate.");
        }

        [Test]
        public void InFlightAsyncJobRetainsHeadAndRunsFallbackAfterFailureWithoutPrematureBootDrain()
        {
            var sched = new ShaderWarmupScheduler<string>();
            sched.BeginBootSession(hasBootGate: false, hasCollectionToLoad: false);
            sched.Enqueue("pso-0", "pso", isBootBatch: true);

            bool inFlight = false;
            bool completed = false;
            // Frame 1: starts async PSO job -> head retained
            sched.Tick(1, 0, WarmupBudget.DefaultDesktop, true, false, inFlight, completed, null,
                _ => { inFlight = true; return ShaderWarmupDispatchOutcome.InFlightAsync; }, null);
            Assert.That(sched.Enqueue("pso-0", "dup", isBootBatch: true), Is.False, "Retained head key must remain deduplicated.");
            Assert.That(sched.GetProgress(true, false).BootGraphicsDrained, Is.False);

            // Frame 2: driver completes with failure -> fallback re-enqueues pass 0 and pass 1 before boot drain
            completed = true;
            sched.Tick(2, 20, WarmupBudget.DefaultDesktop, true, false, inFlight, completed, null,
                null,
                _ => { inFlight = false; return false; },
                onAsyncJobFailed: _ =>
                {
                    sched.Enqueue("pso-0", "fallback-p0", isBootBatch: true);
                    sched.Enqueue("pso-1", "fallback-p1", isBootBatch: true);
                });

            var mid = sched.GetProgress(true, false);
            Assert.That(mid.BootGraphicsDrained, Is.False);
            Assert.That(mid.BootPendingJobCount, Is.EqualTo(2));
            Assert.That(mid.FailedJobCount, Is.EqualTo(1));
        }
    }
}
