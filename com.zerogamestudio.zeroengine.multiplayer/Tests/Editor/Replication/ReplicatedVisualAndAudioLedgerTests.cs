using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests.Replication
{
    public sealed class ReplicatedVisualAndAudioLedgerTests
    {
        [Test]
        public void BloodStainState_TierPreservingQuantization_HasZeroCrossTierErrorsAcross100001Samples()
        {
            int mismatches = 0;
            for (int i = 0; i <= 100000; i++)
            {
                float original = i / 100000f;
                int originalTier = ReplicatedBloodStainState.ComputeTier(original);
                byte q = ReplicatedBloodStainState.QuantizeIntensity(original);
                float restored = ReplicatedBloodStainState.DequantizeIntensity(q);
                int restoredTier = ReplicatedBloodStainState.ComputeTier(restored);
                if (originalTier != restoredTier)
                    mismatches++;
            }

            Assert.That(mismatches, Is.EqualTo(0), "Tier boundaries 0, 0.28, 0.65 must never shift under quantization.");

            var state = ReplicatedBloodStainState.FromValues(12345u, 987654u, 0.65f, -0.75f, fluidId: 1, recipeId: ReplicatedBloodStainState.RecipePlayer);
            var buf = new byte[ReplicatedBloodStainState.WireBytes];
            state.WriteTo(buf, 0);
            Assert.That(ReplicatedBloodStainState.TryReadFrom(buf, 0, buf.Length, out var decoded), Is.True);
            Assert.That(decoded, Is.EqualTo(state));
            Assert.That(decoded.Tier, Is.EqualTo(3));
            Assert.That(decoded.HitDirBias, Is.EqualTo(-0.75f).Within(0.01f));
        }

        [Test]
        public void BloodWorldCueBudgeter_FourPlayer60SecondFlood_NeverDropsDeathBurstsAndStaysUnder1360BytesPerSec()
        {
            var budgeter = new BloodWorldCueBudgeter();
            var batch = new List<ReplicatedBloodWorldCue>(4);
            uint nextEventId = 1u;
            int totalDeathSubmitted = 0;
            int totalDeathEmitted = 0;
            int peakBytesPerSecond = 0;
            int currentSecondBytes = 0;

            // 60 seconds @ 20Hz = 1200 ticks: 4 actors each emit 3 hit sprays per tick + 1 death burst every 10 ticks (500ms).
            for (int tick = 0; tick < 1200; tick++)
            {
                for (int actor = 0; actor < 4; actor++)
                {
                    float baseX = actor * 2.5f;
                    for (int h = 0; h < 3; h++)
                    {
                        Assert.That(ReplicatedBloodWorldCue.TryCreate(
                            nextEventId++, nextEventId * 31u, ReplicatedBloodWorldCueKind.HitSpray,
                            baseX + h * 0.05f, 1f, 0f, 1f, 0.2f, 0, 0.0625f, 0.0625f, 0, 10, out var hit), Is.True);
                        budgeter.Enqueue(hit);
                    }
                }

                if (tick % 10 == 0)
                {
                    Assert.That(ReplicatedBloodWorldCue.TryCreate(
                        nextEventId++, nextEventId * 17u, ReplicatedBloodWorldCueKind.DeathBurst,
                        (tick % 4) * 3f, 1f, 0f, -1f, 0.3f, 0, 0.0625f, 0.0625f, 0, 20, out var death), Is.True);
                    budgeter.Enqueue(death);
                    totalDeathSubmitted++;
                }

                int drained = budgeter.DrainBatch(batch);
                Assert.That(drained, Is.LessThanOrEqualTo(BloodWorldCueBudgeter.DefaultMaxCuesPerBatch));
                byte[] encoded = CompactVisualCodec.EncodeBloodWorldBatch(batch);
                var decoded = new List<ReplicatedBloodWorldCue>(4);
                Assert.That(CompactVisualCodec.TryDecodeBloodWorldBatch(encoded, decoded), Is.True);
                Assert.That(decoded.Count, Is.EqualTo(batch.Count));
                for (int i = 0; i < decoded.Count; i++)
                {
                    Assert.That(decoded[i], Is.EqualTo(batch[i]));
                    if (decoded[i].Kind == ReplicatedBloodWorldCueKind.DeathBurst)
                        totalDeathEmitted++;
                }

                currentSecondBytes += BloodWorldCueBudgeter.EstimateBatchWireBytes(drained);
                if ((tick + 1) % 20 == 0)
                {
                    if (currentSecondBytes > peakBytesPerSecond)
                        peakBytesPerSecond = currentSecondBytes;
                    currentSecondBytes = 0;
                }
            }

            Assert.That(totalDeathEmitted, Is.EqualTo(totalDeathSubmitted), "DeathBurst cues must never be starved by HitSpray floods.");
            Assert.That(peakBytesPerSecond, Is.LessThanOrEqualTo(BloodWorldCueBudgeter.MaxBytesPerSecondDefault));
            Assert.That(budgeter.TotalCoalesced, Is.GreaterThan(0));
            Assert.That(budgeter.TotalDroppedByBudget, Is.GreaterThan(0));
        }

        [Test]
        public void FloorResidueLedger_BoundsTo8PuddlesCoalescesAndRoundTripsRemainingLifetime()
        {
            var ledger = new ReplicatedFloorResidueLedger();
            for (int i = 0; i < 12; i++)
                ledger.RecordPuddle(10.0 + i * 0.2, (uint)(i + 1), i * 2f, 0f, 0f, 0f, 1f, 0, 1.2f, 1.1f, 0.0625f, 12f, 2.8f);

            var baseline = new List<ReplicatedBloodFloorResidueState>();
            ledger.CaptureBaseline(15.0, baseline);
            Assert.That(baseline.Count, Is.EqualTo(ReplicatedBloodFloorResidueState.MaxPerRoom));

            byte[] wire = CompactVisualCodec.EncodeFloorResidueBaseline(baseline);
            var decoded = new List<ReplicatedBloodFloorResidueState>();
            Assert.That(CompactVisualCodec.TryDecodeFloorResidueBaseline(wire, decoded), Is.True);
            Assert.That(decoded.Count, Is.EqualTo(baseline.Count));
            for (int i = 0; i < baseline.Count; i++)
                Assert.That(decoded[i], Is.EqualTo(baseline[i]));
        }

        [Test]
        public void BodyVisualState_All1024MasksRoundTripWithin22BytesAndSourceSetMatchesHostMerge()
        {
            var buf = new byte[ReplicatedBodyVisualState.MaxWireBytes];
            for (int mask = 0; mask < (1 << ReplicatedBodyVisualState.KindCount); mask++)
            {
                var slots = new ushort[ReplicatedBodyVisualState.KindCount];
                int expectedActive = 0;
                for (int k = 0; k < ReplicatedBodyVisualState.KindCount; k++)
                {
                    if ((mask & (1 << k)) == 0) continue;
                    expectedActive++;
                    slots[k] = ReplicatedBodyVisualSlot.Create(0.5f + k * 0.35f, (byte)(k % 7), (k & 1) != 0, (k & 2) != 0).Packed;
                }

                var state = new ReplicatedBodyVisualState(
                    (ushort)mask,
                    slots[0], slots[1], slots[2], slots[3], slots[4],
                    slots[5], slots[6], slots[7], slots[8], slots[9]);

                int written = state.WriteTo(buf, 0);
                Assert.That(written, Is.EqualTo(2 + expectedActive * 2));
                Assert.That(written, Is.LessThanOrEqualTo(ReplicatedBodyVisualState.MaxWireBytes));
                Assert.That(ReplicatedBodyVisualState.TryReadFrom(buf, 0, written, out var decoded, out int read), Is.True);
                Assert.That(read, Is.EqualTo(written));
                Assert.That(decoded, Is.EqualTo(state));
            }

            // Multi-source merge: highest intensity wins, ties go to latest source, weapons/particles OR, removing strong restores weak.
            var set = new BodyVisualSourceSet();
            uint weak = set.Add(kindIndex: 3, intensity: 1.0f, appearancePresetId: 1, includeWeapons: true, smallParticles: false);
            uint strong = set.Add(kindIndex: 3, intensity: 2.5f, appearancePresetId: 4, includeWeapons: false, smallParticles: true);
            uint tieLate = set.Add(kindIndex: 3, intensity: 2.5f, appearancePresetId: 6, includeWeapons: false, smallParticles: false);

            var snap = set.BuildSnapshot();
            Assert.That(snap.TryGetSlot(3, out var slot), Is.True);
            Assert.That(slot.AppearancePresetId, Is.EqualTo(6));
            Assert.That(slot.IncludeWeapons, Is.True);
            Assert.That(slot.SmallParticles, Is.True);

            Assert.That(set.Remove(tieLate), Is.True);
            Assert.That(set.Remove(strong), Is.True);
            snap = set.BuildSnapshot();
            Assert.That(snap.TryGetSlot(3, out slot), Is.True);
            Assert.That(slot.AppearancePresetId, Is.EqualTo(1), "Removing stronger sources must restore remaining weaker source.");
            Assert.That(slot.IncludeWeapons, Is.True);
            Assert.That(slot.SmallParticles, Is.False);

            Assert.That(set.Remove(weak), Is.True);
            Assert.That(set.BuildSnapshot().IsEmpty, Is.True);
        }

        [Test]
        public void OutlineArbiter_PreservesHigherPriorityAndRestoresLowerOnRelease()
        {
            var arbiter = new ReplicatedOutlineArbiter();
            uint decor = arbiter.Acquire(ReplicatedOutlineTarget.Weapon, styleId: 1, priority: 10);
            uint superArmor = arbiter.Acquire(ReplicatedOutlineTarget.Weapon, styleId: 2, priority: 50);
            uint sniper = arbiter.Acquire(ReplicatedOutlineTarget.Weapon, styleId: 3, priority: 80);
            uint bodyArmor = arbiter.Acquire(ReplicatedOutlineTarget.Body, styleId: 4, priority: 50);

            var s = arbiter.Resolve();
            Assert.That(s.BodyStyleId, Is.EqualTo(4));
            Assert.That(s.WeaponStyleId, Is.EqualTo(3));

            Assert.That(arbiter.Release(sniper), Is.True);
            Assert.That(arbiter.Resolve().WeaponStyleId, Is.EqualTo(2));

            Assert.That(arbiter.Release(superArmor), Is.True);
            Assert.That(arbiter.Resolve().WeaponStyleId, Is.EqualTo(1));

            Assert.That(arbiter.Release(decor), Is.True);
            Assert.That(arbiter.Resolve().WeaponStyleId, Is.EqualTo(0));
            Assert.That(arbiter.Release(bodyArmor), Is.True);
            Assert.That(arbiter.Resolve().IsEmpty, Is.True);
        }

        [Test]
        public void AudioSessionLedger_DeduplicatesOneShotsRefCountsMultiEntityLoopsAndClearsOnEpochAdvance()
        {
            var ledger = new ReplicatedAudioSessionLedger<string>(StringComparer.Ordinal, s => !string.IsNullOrWhiteSpace(s));
            ledger.BeginEpoch(1u);

            Assert.That(ledger.TryAcceptOneShot(1u, 10u, "sfx_hit", isLocalOwner: false, ReplicatedAudioAudienceKind.All), Is.True);
            Assert.That(ledger.TryAcceptOneShot(1u, 10u, "sfx_hit", isLocalOwner: false, ReplicatedAudioAudienceKind.All), Is.False);
            Assert.That(ledger.TryAcceptOneShot(1u, 11u, "sfx_hit", isLocalOwner: true, ReplicatedAudioAudienceKind.RemoteObserversOnly), Is.False);
            Assert.That(ledger.TryAcceptOneShot(1u, 12u, "sfx_hit", isLocalOwner: false, ReplicatedAudioAudienceKind.LocalOwnerOnly), Is.False);

            var e1 = new NetworkEntityKey(new NetEntityId(100ul), 1u);
            var e2 = new NetworkEntityKey(new NetEntityId(101ul), 1u);
            Assert.That(ledger.TryStartLoop(e1, "loop_beam", out bool active1), Is.True);
            Assert.That(active1, Is.True);
            Assert.That(ledger.TryStartLoop(e2, "loop_beam", out bool active2), Is.True);
            Assert.That(active2, Is.False);
            Assert.That(ledger.ActiveLoopEntityCount, Is.EqualTo(2));
            Assert.That(ledger.ActiveUniqueLoopCount, Is.EqualTo(1));

            var stopped = new List<string>();
            Assert.That(ledger.StopEntityLoops(e1, stopped), Is.EqualTo(1));
            Assert.That(stopped.Count, Is.EqualTo(0), "Loop must stay active while e2 still holds a ref.");

            Assert.That(ledger.TryStopLoop(e2, "loop_beam", out bool becameInactive), Is.True);
            Assert.That(becameInactive, Is.True);

            Assert.That(ledger.TryStartLoop(e1, "loop_burn", out _), Is.True);
            stopped.Clear();
            Assert.That(ledger.TryAdvanceMonotonicEpoch(2u, stopped), Is.True);
            Assert.That(stopped, Is.EqualTo(new[] { "loop_burn" }));
            Assert.That(ledger.TryAdvanceMonotonicEpoch(1u), Is.False);
        }

        [Test]
        public void VisualStateGate_RejectsStaleEpochRoomGenerationAndRevisions()
        {
            var gate = new ReplicatedVisualStateGate();
            var e1 = new NetworkEntityKey(new NetEntityId(1ul), 1u);
            var e2 = new NetworkEntityKey(new NetEntityId(1ul), 2u);

            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 1u, e1, 5u, 100u)), Is.True);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 1u, e1, 5u, 101u)), Is.False);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 1u, e1, 4u, 102u)), Is.False);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 1u, e1, 5u, 102u), isBaseline: true), Is.True);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 2u, e1, 1u, 110u)), Is.True);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 1u, e1, 99u, 111u)), Is.False);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 2u, e2, 1u, 120u)), Is.True);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 2u, e1, 99u, 121u)), Is.False);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(2u, 1u, e1, 1u, 130u)), Is.True);
            Assert.That(gate.TryAccept(new ReplicatedVisualEnvelope(1u, 99u, e2, 99u, 131u)), Is.False);
        }
    }
}
