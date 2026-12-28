using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ZeroEngine.World.WorldGraph;
using ZeroEngine.World.Presentation;

namespace ZeroEngine.World.Tests.Editor
{
    public sealed class WorldChunkStreamTests
    {
        private sealed class Driver : WorldChunkStream<string>.IHost
        {
            public readonly List<int> Released = new List<int>();
            public readonly List<int> Started = new List<int>();
            public readonly List<string> Uploads = new List<string>();
            public readonly List<CancellationToken> Tokens = new List<CancellationToken>();
            public TaskCompletionSource<string> Pending;
            public bool Fail;

            public Task<string> Read(int index, CancellationToken token)
            {
                Started.Add(index);
                Tokens.Add(token);
                return Pending?.Task ?? Task.FromResult(index.ToString());
            }
            public bool Stage(int index, string value, int step)
            {
                Uploads.Add(value + "/" + step);
                if (Fail) throw new InvalidOperationException();
                return step == 1;
            }
            public void Release(int index) => Released.Add(index);
        }

        [Test]
        public void NearestFirstUploadsOnePartAtATimeAndFreesOnlyBeyondRetention()
        {
            var driver = new Driver();
            var edges = new[] { 0f, 10f, 20f, 30f, 40f };
            using var window = new WorldChunkStream<string>(edges, new WorldChunkWindow(4, 7), driver);
            edges[0] = 15;
            window.Tick(12);
            CollectionAssert.AreEqual(new[] { 1, 0 }, driver.Started);
            CollectionAssert.AreEqual(new[] { "1/0" }, driver.Uploads);
            Assert.False(window.CanEnter(12));
            Assert.False(window.CanEnter(float.NaN));
            Assert.True(window.CanEnter(-10));
            window.Tick(12);
            Assert.True(window.CanEnter(12));
            window.Tick(12);
            window.Tick(12);
            Assert.AreEqual(2, window.Resident);
            window.Tick(16);
            Assert.True(window.Ready(0));
            window.Tick(17.1f);
            Assert.False(window.Ready(0));
            Assert.AreEqual(1, window.Unloaded);
            Assert.AreEqual(3, window.Loaded);
            Assert.AreEqual(0, window.Pending);
            window.Dispose();
            Assert.AreEqual(3, driver.Released.Count);
            Assert.Throws<ObjectDisposedException>(() => window.Tick(11));
        }

        [Test]
        public void CancelledReadCannotUploadAfterReturningToSameBlock()
        {
            var pending = new TaskCompletionSource<string>();
            var driver = new Driver { Pending = pending };
            using var window = new WorldChunkStream<string>(new[] { 0f, 10f, 20f },
                new WorldChunkWindow(2, 4), driver, 1);
            window.Tick(4);
            driver.Pending = null;
            window.Tick(17);
            Assert.True(driver.Tokens[0].IsCancellationRequested);
            pending.SetResult("stale");
            window.Tick(4);
            window.Tick(4);
            CollectionAssert.AreEqual(new[] { "1/0", "0/0", "0/1" }, driver.Uploads);
            CollectionAssert.AreEqual(new[] { 1 }, driver.Released);
            Assert.AreEqual(1, window.Loaded);
            Assert.AreEqual(0, window.Unloaded);
        }

        [Test]
        public void PartialUploadIsReleasedAfterErrorAndCanBeRetried()
        {
            var driver = new Driver { Fail = true };
            using var window = new WorldChunkStream<string>(new[] { 0f, 1f }, new WorldChunkWindow(0, 1), driver);
            Assert.Throws<InvalidOperationException>(() => window.Tick(0));
            Assert.AreEqual(0, window.Pending);
            Assert.AreEqual(0, window.Resident);
            CollectionAssert.AreEqual(new[] { 0 }, driver.Released);
            driver.Fail = false;
            window.Tick(0);
            window.Tick(0);
            Assert.True(window.Ready(0));
        }

        [Test]
        public void InvalidWindowsAndDuplicateEdgesAreRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new WorldChunkWindow(2, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new WorldChunkWindow(float.NaN, 3));
            Assert.Throws<ArgumentException>(() => new WorldChunkStream<string>(new[] { 1f, 1f },
                new WorldChunkWindow(1, 1), new Driver()));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SceneVisibilityBand(4, 3));
        }

        [Test]
        public void GateHasDirectionWidthAndHysteresis()
        {
            var gate = new WorldGate("a", "b", 30, 4, .25f);
            Assert.False(gate.TryCross("a", 30.24f, 0, out _));
            Assert.True(gate.TryCross("a", 30.42f, -1, out var to));
            Assert.AreEqual("b", to);
            Assert.False(gate.TryCross("b", 29.88f, -1, out _));
            Assert.True(gate.TryCross("b", 29.47f, 3.95f, out _));
            Assert.False(gate.TryCross("a", 31, -5, out _));
            Assert.False(gate.TryCross("a", 40, float.NaN, out _));
            Assert.True(gate.CanHandoff("a", "b", 30.54f, .3f, .4f));
            Assert.False(gate.CanHandoff("a", "b", 32, .3f, .4f));
            Assert.Throws<ArgumentException>(() => new WorldGate("a", "a", 33, 2, .12f));
        }

        [Test]
        public void VisibilityUsesClosestBoundsInsteadOfPivot()
        {
            var band = new SceneVisibilityBand(12, 16);
            Assert.True(band.Visible(33, 0, 22, 3, false));
            Assert.True(band.Visible(-37, 0, 22, 3, true));
            Assert.False(band.Visible(-37, 0, 22, 3, false));
            Assert.False(band.Visible(38, 15, 22, 3, true));
        }
    }
}
