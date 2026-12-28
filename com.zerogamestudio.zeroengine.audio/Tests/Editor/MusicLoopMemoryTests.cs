using System;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Audio.Tests
{
    public sealed class MusicLoopMemoryTests
    {
        private AudioMusicSO _town, _shop;
        private AudioClip _a, _b;

        [SetUp]
        public void CreateTracks()
        {
            _a = AudioClip.Create("town", 48000, 2, 48000, false);
            _b = AudioClip.Create("shop", 24000, 1, 48000, false);
            _town = ScriptableObject.CreateInstance<AudioMusicSO>();
            _shop = ScriptableObject.CreateInstance<AudioMusicSO>();
            _town.LoopClip = _a;
            _shop.LoopClip = _b;
        }

        [TearDown]
        public void ReleaseTracks()
        {
            UnityEngine.Object.DestroyImmediate(_town);
            UnityEngine.Object.DestroyImmediate(_shop);
            UnityEngine.Object.DestroyImmediate(_a);
            UnityEngine.Object.DestroyImmediate(_b);
        }

        [Test]
        public void TracksKeepIndependentSamplePositionsAndWrapAtTheEnd()
        {
            var m = new MusicLoopMemory();
            m.Remember(_town, 94715);
            m.Remember(_shop, 8753);
            Assert.AreEqual(46715, m.Position(_town));
            Assert.AreEqual(8753, m.Position(_shop));
            m.Remember(_town, 48000);
            Assert.AreEqual(0, m.Position(_town));
        }

        [Test]
        public void IntroReplacementOrAnotherVisitNeverUsesAStalePosition()
        {
            var m = new MusicLoopMemory();
            m.Remember(_town, 12002);
            Assert.AreEqual(0, new MusicLoopMemory().Position(_town));
            _town.IntroClip = _b;
            Assert.AreEqual(0, m.Position(_town));
            _town.IntroClip = null;
            _town.LoopClip = _b;
            Assert.AreEqual(0, m.Position(_town));
            m.Remember(_shop, 12002);
            m.Clear();
            Assert.AreEqual(0, m.Position(_shop));
        }

        [Test]
        public void EmptyClipsAndNegativePositionsCannotCorruptBookmarks()
        {
            var m = new MusicLoopMemory();
            _town.LoopClip = null;
            m.Remember(_town, 148);
            Assert.AreEqual(0, m.Position(_town));
            m.Remember(_shop, 1365);
            Assert.Throws<ArgumentOutOfRangeException>(() => m.Remember(_shop, -1));
            Assert.AreEqual(1365, m.Position(_shop));
        }
    }
}
