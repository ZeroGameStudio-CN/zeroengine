using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Pool;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class GenerationalLruCacheTests
    {
        [Test]
        public void EvictOverCapacity_RespectsPinsAndLruOrder()
        {
            var cache = new GenerationalLruCache<string, int>(capacity: 2);
            cache.Put("a", 1, nowSeconds: 1d, out _, pinOnInsert: true);
            cache.Put("b", 2, nowSeconds: 2d, out _);
            cache.Put("c", 3, nowSeconds: 3d, out _);

            var evicted = new List<KeyValuePair<string, int>>();
            int removed = cache.EvictOverCapacity(evicted);
            Assert.AreEqual(1, removed);
            Assert.AreEqual("b", evicted[0].Key, "Pinned oldest entry 'a' must be skipped; unpinned 'b' evicted.");
            Assert.IsTrue(cache.ContainsKey("a"));
            Assert.IsTrue(cache.ContainsKey("c"));
        }

        [Test]
        public void ClearAndAdvanceGeneration_FencesStalePinReleases()
        {
            var cache = new GenerationalLruCache<string, int>(capacity: 4);
            cache.Put("k", 10, nowSeconds: 1d, out _);
            Assert.IsTrue(cache.TryAcquirePin("k", 2d, out int val, out long gen1));
            Assert.AreEqual(10, val);

            cache.ClearAndAdvanceGeneration();
            cache.Put("k", 20, nowSeconds: 3d, out _, pinOnInsert: true);
            Assert.IsFalse(cache.TryReleasePin("k", gen1, 4d), "Stale generation release must be rejected.");
            Assert.AreEqual(1, cache.GetPinCount("k"));
        }
    }
}
