using System;
using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;

namespace ZeroEngine.Pool.Core.Tests
{
    internal sealed class Harness : IPoolEvictionExecutor
    {
        public readonly PoolBucketTable Buckets;
        public readonly PoolSlotTable<object> Slots = new PoolSlotTable<object>();
        public readonly PoolEvictionPlanner Planner;
        public readonly List<(int bucket, int category, PoolEvictionReason reason, int count)> Log = new List<(int, int, PoolEvictionReason, int)>();
        public Action<int, PoolEvictionReason> OnDestroy;
        public float Now;

        public Harness(bool lifo = false)
        {
            Buckets = new PoolBucketTable(8, lifo);
            Planner = new PoolEvictionPlanner(Buckets);
        }

        public int Bucket(int prefab, int owner = 0, int category = 1, string name = null, int explicitKey = 0) =>
            Buckets.GetOrCreate(prefab, explicitKey, owner, category, name ?? ("p" + prefab), Now, out _);

        public int Spawn(int bucket)
        {
            int slot;
            if (!Buckets.TryDequeueIdle(bucket, out slot))
                slot = Slots.Allocate(new object(), Buckets.GetKey(bucket).PrefabKey, bucket, Buckets.GetKey(bucket).OwnerId);
            Slots.BeginCheckout(slot);
            Buckets.IncrementActive(bucket);
            return slot;
        }

        public void Return(int slot)
        {
            ref var s = ref Slots[slot];
            int bucket = s.BucketId;
            Slots.EndCheckout(slot);
            Buckets.DecrementActive(bucket);
            if (!Buckets.IsLive(bucket))
            {
                Slots.Release(slot);
                return;
            }
            s.Flags |= PoolSlotFlags.Idle;
            Buckets.EnqueueIdle(bucket, slot, Now);
        }

        public int AddIdle(int bucket, int count)
        {
            var spawned = new List<int>();
            for (int i = 0; i < count; i++) spawned.Add(Spawn(bucket));
            foreach (int s in spawned) Return(s);
            return count;
        }

        public int DestroyDetachedSlots(List<int> slotIndices, int bucketId, int category, PoolEvictionReason reason)
        {
            Log.Add((bucketId, category, reason, slotIndices.Count));
            foreach (int s in slotIndices) Slots.Release(s);
            OnDestroy?.Invoke(bucketId, reason);
            return slotIndices.Count;
        }

        public int Evict(PoolEvictionPolicy policy, int exclude = -1, HashSet<int> foreignSlots = null, HashSet<int> blockedBuckets = null)
        {
            var filter = new Filter { Foreign = foreignSlots, Blocked = blockedBuckets };
            return Planner.Run(Now, policy, exclude, ref filter, this);
        }

        public void AssertValid()
        {
            Assert.That(Buckets.ValidateInvariants(out string error), Is.True, error);
        }

        public struct Filter : IEvictionOwnershipFilter
        {
            public HashSet<int> Foreign;
            public HashSet<int> Blocked;
            public bool CanEvictBucket(int bucketId) => Blocked == null || !Blocked.Contains(bucketId);
            public bool CanEvictSlot(int bucketId, int slotIndex) => Foreign == null || !Foreign.Contains(slotIndex);
        }

        public static PoolEvictionPolicy Policy(int maxIdle = int.MaxValue, float minAge = 0f, float maxAge = float.MaxValue, int batch = 8) =>
            new PoolEvictionPolicy { MaxTotalIdle = maxIdle, MinAgeBeforeEviction = minAge, MaxAgeBeforeEviction = maxAge, BatchSize = batch, NoCandidateRetrySeconds = 1f };
    }

    [TestFixture]
    public sealed class IntrusiveLruIndexTests
    {
        [Test]
        public void Classify_CoversThreePartitions()
        {
            Assert.That(IntrusiveLruIndex.Classify(false, 5, 0, 0), Is.EqualTo(LruPartition.NonEvictable));
            Assert.That(IntrusiveLruIndex.Classify(true, 1, 3, 1), Is.EqualTo(LruPartition.EvictableNonEmpty));
            Assert.That(IntrusiveLruIndex.Classify(true, 0, 0, 0), Is.EqualTo(LruPartition.EvictableIdleEmpty));
            Assert.That(IntrusiveLruIndex.Classify(true, 0, 1, 0), Is.EqualTo(LruPartition.NonEvictable));
            Assert.That(IntrusiveLruIndex.Classify(true, 0, 0, 1), Is.EqualTo(LruPartition.NonEvictable));
        }

        [Test]
        public void EveryCounterChange_RepartitionsTheBucket()
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            int b = h.Bucket(1);
            var lru = h.Buckets.Lru;
            Assert.That(lru.PartitionOf(b), Is.EqualTo(LruPartition.EvictableIdleEmpty));
            int s = h.Spawn(b);
            Assert.That(lru.PartitionOf(b), Is.EqualTo(LruPartition.NonEvictable), "ActiveCount>0 protects empty bucket");
            h.Buckets.BeginReturning(b);
            h.Return(s);
            Assert.That(lru.PartitionOf(b), Is.EqualTo(LruPartition.EvictableNonEmpty));
            h.Buckets.TryDequeueIdle(b, out int again);
            Assert.That(lru.PartitionOf(b), Is.EqualTo(LruPartition.NonEvictable), "ReturningRefCount>0 protects empty bucket");
            h.Buckets.EndReturning(b);
            Assert.That(lru.PartitionOf(b), Is.EqualTo(LruPartition.EvictableIdleEmpty));
            h.Buckets.SetCategoryEvictable(1, false);
            Assert.That(lru.PartitionOf(b), Is.EqualTo(LruPartition.NonEvictable));
            h.AssertValid();
        }

        [Test]
        public void EnteringEvictablePartition_InvalidatesBackoff()
        {
            var lru = new IntrusiveLruIndex();
            lru.Add(0, 1f, true, 0, 1, 0);
            lru.NextEvictScanTime = 100f;
            lru.UpdateBucketPartition(0, true, 0, 1, 0);
            Assert.That(lru.NextEvictScanTime, Is.EqualTo(100f), "no transition, no invalidation");
            lru.UpdateBucketPartition(0, true, 1, 1, 0);
            Assert.That(lru.NextEvictScanTime, Is.EqualTo(float.NegativeInfinity));
            lru.NextEvictScanTime = 100f;
            lru.UpdateBucketPartition(0, true, 0, 0, 0);
            Assert.That(lru.NextEvictScanTime, Is.EqualTo(float.NegativeInfinity));
            lru.NextEvictScanTime = 100f;
            lru.UpdateBucketPartition(0, false, 0, 0, 0);
            Assert.That(lru.NextEvictScanTime, Is.EqualTo(100f), "entering NonEvictable keeps backoff");
        }

        [Test]
        public void PartitionReentry_PreservesStrictTouchTimeMonotonicity()
        {
            var lru = new IntrusiveLruIndex();
            // ids 0..4 non-empty with ts 10..50; id 5 old (ts 25) protected then re-enters.
            for (int i = 0; i < 5; i++) lru.Add(i, 10f * (i + 1), true, 1, 0, 0);
            lru.Add(5, 25f, true, 0, 1, 0);
            Assert.That(lru.PartitionOf(5), Is.EqualTo(LruPartition.NonEvictable));
            lru.UpdateBucketPartition(5, true, 1, 1, 0);
            Assert.That(lru.ValidateInvariants(out string error), Is.True, error);
            var order = new List<int>();
            for (int c = lru.Tail(LruPartition.EvictableNonEmpty); c >= 0; c = lru.Newer(c)) order.Add(c);
            Assert.That(order, Is.EqualTo(new[] { 0, 1, 5, 2, 3, 4 }));
            // Oldest re-entry goes to the tail, newest to the head.
            lru.Add(6, 1f, true, 1, 0, 0);
            lru.Add(7, 99f, true, 1, 0, 0);
            Assert.That(lru.Tail(LruPartition.EvictableNonEmpty), Is.EqualTo(6));
            Assert.That(lru.Head(LruPartition.EvictableNonEmpty), Is.EqualTo(7));
            lru.Touch(0, 100f);
            Assert.That(lru.Head(LruPartition.EvictableNonEmpty), Is.EqualTo(0));
            Assert.That(lru.ValidateInvariants(out error), Is.True, error);
        }

        [Test]
        public void TouchBackdate_InEvictablePartition_InvalidatesBackoff()
        {
            var lru = new IntrusiveLruIndex();
            lru.Add(0, 50f, true, 1, 0, 0);
            lru.NextEvictScanTime = 100f;
            lru.Touch(0, 60f);
            Assert.That(lru.NextEvictScanTime, Is.EqualTo(100f), "forward touch keeps backoff");
            lru.Touch(0, 10f);
            Assert.That(lru.NextEvictScanTime, Is.EqualTo(float.NegativeInfinity), "backdating evictable bucket must invalidate backoff");
            Assert.That(lru.ValidateInvariants(out string error), Is.True, error);
        }

        [Test]
        public void RandomizedOperations_KeepInvariants()
        {
            var rng = new Random(1234);
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            var live = new List<int>();
            for (int step = 0; step < 4000; step++)
            {
                h.Now += (float)rng.NextDouble();
                int op = rng.Next(6);
                int b = h.Bucket(rng.Next(40), owner: rng.Next(3), category: rng.Next(2) + 1);
                switch (op)
                {
                    case 0: case 1: live.Add(h.Spawn(b)); break;
                    case 2: case 3:
                        if (live.Count > 0) { int i = rng.Next(live.Count); h.Return(live[i]); live.RemoveAt(i); }
                        break;
                    case 4: h.Buckets.SetCategoryEvictable(rng.Next(2) + 1, rng.Next(2) == 0); break;
                    case 5: h.Evict(Harness.Policy(maxIdle: 30, minAge: 0.5f, maxAge: 20f, batch: 2)); break;
                }
                if (step % 97 == 0) h.AssertValid();
            }
            h.AssertValid();
        }
    }

    [TestFixture]
    public sealed class PoolSlotTableTests
    {
        [Test]
        public void FreeSlots_AreReused_AndVersionsNeverRepeat()
        {
            var t = new PoolSlotTable<string>();
            int a = t.Allocate("a", 1, 0, 0);
            long v1 = t.BeginCheckout(a);
            Assert.That(t.IsCheckoutCurrent(a, v1), Is.True);
            t.EndCheckout(a);
            Assert.That(t.IsCheckoutCurrent(a, v1), Is.False);
            t.Release(a);
            int b = t.Allocate("b", 1, 0, 0);
            Assert.That(b, Is.EqualTo(a));
            long v2 = t.BeginCheckout(b);
            Assert.That(v2, Is.GreaterThan(v1));
            Assert.That(t.IsCheckoutCurrent(b, v1), Is.False);
            t.RevokeAllVersions();
            Assert.That(t.IsCheckoutCurrent(b, v2), Is.False);
        }

        [Test]
        public void ReturnListeners_InlineThenOverflow_InOrder_IsolatingFailures_AndReentrantAddsGoToNextReturn()
        {
            var t = new PoolSlotTable<string>();
            int s = t.Allocate("x", 1, 0, 0);
            var calls = new List<string>();
            Action<string> late = v => calls.Add("late");
            t.AddReturnListener(s, v => calls.Add("inline:" + v));
            t.AddReturnListener(s, v => throw new InvalidOperationException("boom"));
            t.AddReturnListener(s, v => { calls.Add("third"); t.AddReturnListener(s, late); });
            var errors = new List<Exception>();
            Assert.That(t.InvokeAndClearReturnListeners(s, "x", errors.Add), Is.EqualTo(3));
            Assert.That(calls, Is.EqualTo(new[] { "inline:x", "third" }));
            Assert.That(errors, Has.Count.EqualTo(1));
            calls.Clear();
            Assert.That(t.InvokeAndClearReturnListeners(s, "x", errors.Add), Is.EqualTo(1));
            Assert.That(calls, Is.EqualTo(new[] { "late" }));
            Assert.That(t.HasReturnListeners(s), Is.False);
        }

        [Test]
        public void RemoveInlineListener_PromotesOverflow()
        {
            var t = new PoolSlotTable<string>();
            int s = t.Allocate("x", 1, 0, 0);
            var calls = new List<int>();
            Action<string> a = _ => calls.Add(1), b = _ => calls.Add(2);
            t.AddReturnListener(s, a);
            t.AddReturnListener(s, b);
            Assert.That(t.RemoveReturnListener(s, a), Is.True);
            t.InvokeAndClearReturnListeners(s, "x", null);
            Assert.That(calls, Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public void PruneDestroyedSlots_DecrementsActiveAndRepartitions_AndRemovesIdle()
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            int b = h.Bucket(1);
            int active = h.Spawn(b);
            int idle = h.Spawn(b);
            h.Return(idle);
            var dead = new HashSet<object> { h.Slots[active].Instance, h.Slots[idle].Instance };
            var pruned = new List<int>();
            Assert.That(h.Slots.PruneDestroyedSlots(o => dead.Contains(o), h.Buckets, pruned), Is.EqualTo(2));
            Assert.That(pruned, Is.EquivalentTo(new[] { active, idle }));
            Assert.That(h.Buckets.GetActiveCount(b), Is.Zero);
            Assert.That(h.Buckets.GetIdleCount(b), Is.Zero);
            Assert.That(h.Buckets.Lru.PartitionOf(b), Is.EqualTo(LruPartition.EvictableIdleEmpty));
            Assert.That(h.Slots.Count, Is.Zero);
            h.AssertValid();
        }
    }

    [TestFixture]
    public sealed class PoolBucketTableTests
    {
        [Test]
        public void IdleRing_IsFifoByDefault_WrapsAndGrows()
        {
            var h = new Harness();
            int b = h.Bucket(1);
            var spawned = new List<int>();
            for (int i = 0; i < 3; i++) spawned.Add(h.Spawn(b));
            foreach (int s in spawned) h.Return(s);
            // Rotate through the ring to force wrap-around, then grow past the initial capacity.
            for (int r = 0; r < 5; r++) { int s = h.Spawn(b); h.Return(s); }
            var more = new List<int>();
            for (int i = 0; i < 9; i++) more.Add(h.Spawn(b));
            foreach (int s in more) h.Return(s);
            var order = new List<int>();
            for (int i = 0; i < h.Buckets.GetIdleCount(b); i++) order.Add(h.Buckets.PeekIdle(b, i));
            Assert.That(order, Is.EqualTo(more));
            Assert.That(h.Buckets.TryDequeueIdle(b, out int first), Is.True);
            Assert.That(first, Is.EqualTo(more[0]));
            h.AssertValid();
        }

        [Test]
        public void IdleRing_OptInLifo_ReusesNewest()
        {
            var h = new Harness(lifo: true);
            int b = h.Bucket(1);
            int s1 = h.Spawn(b), s2 = h.Spawn(b);
            h.Return(s1);
            h.Return(s2);
            Assert.That(h.Spawn(b), Is.EqualTo(s2));
        }

        [Test]
        public void ThreeTupleKeys_AndSecondaryIndices()
        {
            var h = new Harness();
            int unowned = h.Bucket(7, owner: 0, name: "Fx");
            int ownedA = h.Bucket(7, owner: 11, name: "Fx");
            int explicitKey = h.Bucket(7, owner: 0, name: "Fx", explicitKey: 3);
            int otherSourceSameName = h.Bucket(8, owner: 0, name: "Fx");
            Assert.That(new[] { unowned, ownedA, explicitKey, otherSourceSameName }, Is.Unique);
            Assert.That(h.Buckets.Find(7, 0, 11), Is.EqualTo(ownedA));
            Assert.That(h.Buckets.GetBucketsForPrefab(7, 0), Is.EquivalentTo(new[] { unowned, ownedA }));
            Assert.That(h.Buckets.GetBucketsByName("Fx"), Has.Count.EqualTo(4));
            Assert.That(h.Buckets.GetOwnerBuckets(11), Is.EquivalentTo(new[] { ownedA }));
        }

        [Test]
        public void DetachOwnerBuckets_IsScopedToOwner_AndRetiresActiveBucketsUntilReturned()
        {
            var h = new Harness();
            int owned = h.Bucket(1, owner: 5);
            int other = h.Bucket(1, owner: 6);
            h.AddIdle(owned, 2);
            h.AddIdle(other, 2);
            int stillOut = h.Spawn(owned);
            var idle = new List<int>();
            Assert.That(h.Buckets.DetachOwnerBuckets(5, idle), Is.EqualTo(1));
            Assert.That(idle, Has.Count.EqualTo(1));
            foreach (int s in idle) h.Slots.Release(s);
            Assert.That(h.Buckets.Find(1, 0, 5), Is.EqualTo(-1));
            Assert.That(h.Buckets.IsRetired(owned), Is.True);
            Assert.That(h.Buckets.GetIdleCount(other), Is.EqualTo(2));
            h.AssertValid();
            h.Return(stillOut);
            Assert.That(h.Buckets.GetState(owned), Is.EqualTo(PoolBucketState.Free));
            Assert.That(h.Buckets.RetiredBucketCount, Is.Zero);
            h.AssertValid();
        }

        [Test]
        public void MigrateSlotBucket_TransfersActiveCount_AndRepartitionsBoth()
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            int from = h.Bucket(1, owner: 0);
            int to = h.Bucket(1, owner: 9);
            int s = h.Spawn(from);
            Assert.That(h.Buckets.Lru.PartitionOf(from), Is.EqualTo(LruPartition.NonEvictable));
            Assert.That(h.Buckets.MigrateSlotBucket(h.Slots, s, to, 9), Is.True);
            Assert.That(h.Buckets.GetActiveCount(from), Is.Zero);
            Assert.That(h.Buckets.GetActiveCount(to), Is.EqualTo(1));
            Assert.That(h.Slots[s].OwnerId, Is.EqualTo(9));
            Assert.That(h.Buckets.Lru.PartitionOf(from), Is.EqualTo(LruPartition.EvictableIdleEmpty));
            Assert.That(h.Buckets.Lru.PartitionOf(to), Is.EqualTo(LruPartition.NonEvictable));
            h.Return(s);
            Assert.That(h.Buckets.GetIdleCount(to), Is.EqualTo(1));
            h.AssertValid();
        }

        [Test]
        public void MigrateSlotBucket_IdleSlotLeavesOldRing_ReturningAndForeignPrefabRejected()
        {
            var h = new Harness();
            int from = h.Bucket(1);
            int to = h.Bucket(1, owner: 2);
            int foreign = h.Bucket(2);
            h.AddIdle(from, 2);
            int idleSlot = h.Buckets.PeekIdle(from, 0);
            Assert.That(h.Buckets.MigrateSlotBucket(h.Slots, idleSlot, foreign, 0), Is.False);
            Assert.That(h.Buckets.MigrateSlotBucket(h.Slots, idleSlot, to, 2), Is.True);
            Assert.That(h.Buckets.GetIdleCount(from), Is.EqualTo(1));
            Assert.That(h.Buckets.GetIdleCount(to), Is.EqualTo(1));
            Assert.That(h.Buckets.PeekIdle(to, 0), Is.EqualTo(idleSlot));
            Assert.That(h.Buckets.PeekIdle(from, 0), Is.Not.EqualTo(idleSlot));
            int active = h.Spawn(from);
            h.Slots[active].Flags |= PoolSlotFlags.Returning;
            Assert.That(h.Buckets.MigrateSlotBucket(h.Slots, active, to, 2), Is.False);
            Assert.That(h.Buckets.MigrateSlotBucket(h.Slots, active, from, 0), Is.False, "returning slot rejected even for same bucket");
            h.Slots[active].Flags &= ~PoolSlotFlags.Returning;
            Assert.That(h.Buckets.MigrateSlotBucket(h.Slots, active, to, 999), Is.False, "mismatched owner id rejected");
            h.AssertValid();
        }
    }

    [TestFixture]
    public sealed class PoolEvictionPlannerTests
    {
        private static Harness Make(out int a, out int b, out int c)
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            h.Now = 0f; a = h.Bucket(1); h.AddIdle(a, 3);
            h.Now = 1f; b = h.Bucket(2); h.AddIdle(b, 3);
            h.Now = 2f; c = h.Bucket(3); h.AddIdle(c, 3);
            return h;
        }

        [Test]
        public void OverLimit_TrimsOldestBucketFirst_RespectingExcludeAndMinAge()
        {
            var h = Make(out int a, out int b, out int c);
            h.Now = 10f;
            Assert.That(h.Evict(Harness.Policy(maxIdle: 7), exclude: a), Is.EqualTo(2));
            Assert.That(h.Buckets.GetIdleCount(a), Is.EqualTo(3), "excluded bucket kept");
            Assert.That(h.Buckets.GetIdleCount(b), Is.EqualTo(1));
            Assert.That(h.Log[0].reason, Is.EqualTo(PoolEvictionReason.OverLimit));
            Assert.That(h.Buckets.IsLive(b), Is.True, "over-limit keeps the key");

            h.Now = 10.5f;
            int fresh = h.Bucket(4);
            h.AddIdle(fresh, 5);
            h.Log.Clear();
            h.Evict(Harness.Policy(maxIdle: 3, minAge: 5f));
            Assert.That(h.Buckets.GetIdleCount(fresh), Is.EqualTo(5), "younger than MinAge");
            Assert.That(h.Buckets.TotalIdleCount, Is.EqualTo(5));
            h.AssertValid();
        }

        [Test]
        public void Expired_UnderCap_RemovesWholeBucket_AndReentrantSpawnCreatesFreshBucket()
        {
            var h = Make(out int a, out int b, out int c);
            h.Now = 100f;
            int recreated = -1;
            h.OnDestroy = (bucket, reason) =>
            {
                if (bucket == a && reason == PoolEvictionReason.Expired && recreated < 0)
                {
                    h.Buckets.Touch(b, h.Now);
                    recreated = h.Bucket(1);
                    h.AddIdle(recreated, 1);
                }
            };
            h.Evict(Harness.Policy(maxAge: 50f));
            Assert.That(h.Log[0], Is.EqualTo((a, 1, PoolEvictionReason.Expired, 3)));
            Assert.That(recreated, Is.GreaterThanOrEqualTo(0));
            Assert.That(h.Buckets.Find(1, 0, 0), Is.EqualTo(recreated));
            Assert.That(h.Buckets.GetIdleCount(recreated), Is.EqualTo(1), "fresh bucket survives the pass");
            Assert.That(h.Buckets.IsLive(b), Is.True, "touched candidate skipped by re-verification");
            Assert.That(h.Buckets.IsLive(c), Is.False);
            h.AssertValid();
        }

        [Test]
        public void ExpiredActiveKeyRetained_AndExpiredPartialOwned()
        {
            var h = Make(out int a, out int b, out int c);
            int stillOut = h.Spawn(a);
            var foreign = new HashSet<int> { h.Buckets.PeekIdle(b, 1) };
            h.Now = 100f;
            h.Evict(Harness.Policy(maxAge: 50f), foreignSlots: foreign);
            Assert.That(h.Log, Does.Contain((a, 1, PoolEvictionReason.ExpiredActiveKeyRetained, 2)));
            Assert.That(h.Log, Does.Contain((b, 1, PoolEvictionReason.ExpiredPartialOwned, 1)));
            Assert.That(h.Buckets.IsLive(a), Is.True);
            Assert.That(h.Buckets.IsLive(b), Is.True);
            Assert.That(h.Buckets.GetIdleCount(b), Is.EqualTo(2), "trim stops at first foreign copy");
            Assert.That(h.Buckets.IsLive(c), Is.False);
            h.Return(stillOut);
            h.AssertValid();
        }

        [Test]
        public void ExpiredEmptyBucketKey_IsReclaimed_OnlyAfterMaxAge()
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            int empty = h.Bucket(1);
            h.Now = 10f;
            h.Evict(Harness.Policy(maxAge: 20f));
            Assert.That(h.Buckets.IsLive(empty), Is.True);
            h.Now = 25f;
            h.Evict(Harness.Policy(maxAge: 20f));
            Assert.That(h.Buckets.IsLive(empty), Is.False);
            h.AssertValid();
        }

        [Test]
        public void NoCandidate_BackoffSkipsUntilEligible_AndNewIdleBucketInvalidates()
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            int a = h.Bucket(1);
            h.AddIdle(a, 4);
            var policy = Harness.Policy(maxIdle: 2, minAge: 5f, batch: 1);
            h.Now = 1f;
            Assert.That(h.Evict(policy), Is.Zero);
            long passes = h.Planner.PassCount;
            h.Now = 1.5f;
            Assert.That(h.Evict(policy), Is.Zero);
            Assert.That(h.Planner.PassCount, Is.EqualTo(passes), "backoff skip");
            Assert.That(h.Planner.BackoffSkipCount, Is.EqualTo(1));
            int other = h.Bucket(2);
            h.AddIdle(other, 1);
            h.Evict(policy);
            Assert.That(h.Planner.PassCount, Is.EqualTo(passes + 1), "partition entry invalidated backoff");
            h.Now = 6f;
            Assert.That(h.Evict(policy), Is.EqualTo(3));
            h.AssertValid();
        }

        [Test]
        public void NonEvictableCategory_AndBlockedBucket_AreNeverTouched()
        {
            var h = Make(out int a, out int b, out int c);
            h.Buckets.SetCategoryEvictable(2, false);
            int keep = h.Bucket(9, category: 2);
            h.AddIdle(keep, 10);
            h.Now = 100f;
            h.Evict(Harness.Policy(maxIdle: 0, maxAge: 1f), blockedBuckets: new HashSet<int> { b });
            Assert.That(h.Buckets.GetIdleCount(keep), Is.EqualTo(10));
            Assert.That(h.Buckets.GetIdleCount(b), Is.EqualTo(3));
            Assert.That(h.Buckets.IsLive(a), Is.False);
        }

        [Test]
        public void NestedRun_FromExecutorCallback_IsSkipped()
        {
            var h = Make(out int a, out _, out _);
            int nested = -1;
            h.OnDestroy = (_, __) => nested = h.Evict(Harness.Policy(maxIdle: 0));
            h.Now = 10f;
            h.Evict(Harness.Policy(maxIdle: 6, batch: 1));
            Assert.That(nested, Is.Zero);
            Assert.That(h.Buckets.TotalIdleCount, Is.EqualTo(6));
        }

        [Test]
        public void BatchSizeZeroOrNegative_EvictsZeroBuckets_AndEvictWholeBucketPassesCapturedCategory()
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(3, true);
            h.Now = 0f;
            int b = h.Bucket(1, category: 3);
            h.AddIdle(b, 4);
            h.Now = 100f;

            Assert.That(h.Evict(Harness.Policy(maxIdle: 0, maxAge: 10f, batch: 0)), Is.Zero);
            Assert.That(h.Evict(Harness.Policy(maxIdle: 0, maxAge: 10f, batch: -2)), Is.Zero);
            Assert.That(h.Buckets.GetIdleCount(b), Is.EqualTo(4));

            Assert.That(h.Evict(Harness.Policy(maxIdle: 0, maxAge: 10f, batch: 1)), Is.EqualTo(4));
            Assert.That(h.Buckets.GetState(b), Is.EqualTo(PoolBucketState.Free));
            Assert.That(h.Buckets.GetCategory(b), Is.Zero, "FreeId resets bucket category");
            Assert.That(h.Log, Has.Count.EqualTo(1));
            Assert.That(h.Log[0].category, Is.EqualTo(3), "Executor must receive captured pre-free category");
        }
    }

    [TestFixture]
    public sealed class PoolCoreAllocationAndBenchmarkTests
    {
        [Test]
        public void SteadyStateSpawnReturnEvict_AllocatesZero_AndReportsThroughput()
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            const int bucketCount = 200;
            var buckets = new int[bucketCount];
            for (int i = 0; i < bucketCount; i++)
            {
                buckets[i] = h.Bucket(i, owner: i % 3, category: i % 4 == 0 ? 2 : 1);
                h.AddIdle(buckets[i], 4);
            }
            var policy = Harness.Policy(maxIdle: 800, minAge: 0f, maxAge: 1e6f, batch: 2);
            var held = new int[bucketCount];
            var filter = new Harness.Filter();
            Action cycle = () =>
            {
                for (int i = 0; i < bucketCount; i++)
                {
                    h.Now += 0.001f;
                    held[i] = h.Spawn(buckets[i]);
                }
                for (int i = 0; i < bucketCount; i++)
                {
                    h.Return(held[i]);
                    if ((i & 15) == 0) h.Planner.Run(h.Now, policy, buckets[i], ref filter, h);
                }
            };
            for (int w = 0; w < 20; w++) cycle();
            const int iterations = 200;
#if !UNITY_5_3_OR_NEWER
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
#endif
            long startTicks = Stopwatch.GetTimestamp();
            for (int it = 0; it < iterations; it++) cycle();
            long elapsedTicks = Stopwatch.GetTimestamp() - startTicks;
#if !UNITY_5_3_OR_NEWER
            long allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
#endif
            double nsPerOp = elapsedTicks * 1e9 / Stopwatch.Frequency / (iterations * bucketCount * 2.0);
            h.AssertValid();
#if !UNITY_5_3_OR_NEWER
            TestContext.WriteLine($"[PoolCoreBench] buckets={bucketCount} ops={iterations * bucketCount * 2} ns/op={nsPerOp:F1} allocBytes={allocated}");
            Assert.That(allocated, Is.Zero, "steady-state spawn/return/evict must allocate 0 B");
#else
            TestContext.WriteLine($"[PoolCoreBench] buckets={bucketCount} ops={iterations * bucketCount * 2} ns/op={nsPerOp:F1}");
#endif
        }

        [Test]
        public void SteadyStateOverLimitEviction_WithDestroyAndRecreate_AllocatesZero()
        {
            var h = new Harness();
            h.Buckets.SetCategoryEvictable(1, true);
            int a = h.Bucket(1), b = h.Bucket(2);
            var policy = Harness.Policy(maxIdle: 4, batch: 2);
            var sharedInstance = new object();
            var spawned = new int[8];
            var filter = new Harness.Filter();
            Action cycle = () =>
            {
                h.Now += 1f;
                for (int i = 0; i < 8; i++)
                {
                    int bucket = (i & 1) == 0 ? a : b;
                    if (!h.Buckets.TryDequeueIdle(bucket, out int slot))
                        slot = h.Slots.Allocate(sharedInstance, h.Buckets.GetKey(bucket).PrefabKey, bucket, 0);
                    h.Slots.BeginCheckout(slot);
                    h.Buckets.IncrementActive(bucket);
                    spawned[i] = slot;
                }
                for (int i = 0; i < 8; i++)
                {
                    int bucket = h.Slots[spawned[i]].BucketId;
                    h.Return(spawned[i]);
                    h.Planner.Run(h.Now, policy, bucket, ref filter, h);
                }
                h.Planner.Run(h.Now, policy, -1, ref filter, h);
                h.Log.Clear();
            };
            for (int w = 0; w < 32; w++) cycle();
#if !UNITY_5_3_OR_NEWER
            long before = GC.GetAllocatedBytesForCurrentThread();
#endif
            for (int i = 0; i < 256; i++) cycle();
#if !UNITY_5_3_OR_NEWER
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero, "steady-state over-limit eviction + slot reuse must allocate 0 B");
#endif
            Assert.That(h.Buckets.TotalIdleCount, Is.LessThanOrEqualTo(4));
        }
    }
}
