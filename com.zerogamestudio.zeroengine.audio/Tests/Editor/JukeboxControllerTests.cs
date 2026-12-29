using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Audio.Tests
{
    public sealed class JukeboxControllerTests
    {
        private static JukeboxTrackEntry[] SampleTracks() => new[]
        {
            new JukeboxTrackEntry("bgm_01", "Dawn", "Composer A", durationSeconds: 120f, isUnlocked: true),
            new JukeboxTrackEntry("bgm_02", "Locked Boss", "Composer B", durationSeconds: 90f, isUnlocked: false),
            new JukeboxTrackEntry("bgm_03", "Midnight", "Composer C", durationSeconds: 100f, isUnlocked: true),
            new JukeboxTrackEntry("bgm_04", "Epilogue", "Composer D", durationSeconds: 80f, isUnlocked: true)
        };

        [Test]
        public void LoopPlaylist_SkipsLockedTracksAndWrapsCleanly()
        {
            var jukebox = new JukeboxController();
            jukebox.SetTracks(SampleTracks());

            Assert.That(jukebox.Play(), Is.True);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_01"));
            Assert.That(jukebox.PlayTrack(1), Is.False, "Locked track must not play.");

            Assert.That(jukebox.Next(), Is.True);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_03"));

            Assert.That(jukebox.Next(), Is.True);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_04"));

            Assert.That(jukebox.Next(), Is.True);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_01"));

            Assert.That(jukebox.Previous(), Is.True);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_04"));
        }

        [Test]
        public void PausePreventsAccidentalTrackAdvanceOnEndNotificationOrDelta()
        {
            var jukebox = new JukeboxController();
            jukebox.SetTracks(SampleTracks());
            jukebox.Play();
            jukebox.Advance(50f);
            Assert.That(jukebox.ElapsedSeconds, Is.EqualTo(50f).Within(0.001f));

            Assert.That(jukebox.Pause(), Is.True);
            Assert.That(jukebox.State, Is.EqualTo(JukeboxPlayState.Paused));

            // Advancing time or receiving a spurious end notification while paused must never skip.
            jukebox.Advance(200f);
            Assert.That(jukebox.NotifyTrackReachedEnd(), Is.False);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_01"));
            Assert.That(jukebox.ElapsedSeconds, Is.EqualTo(50f).Within(0.001f));

            Assert.That(jukebox.Resume(), Is.True);
            Assert.That(jukebox.State, Is.EqualTo(JukeboxPlayState.Playing));
            jukebox.Advance(75f);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_03"));
            Assert.That(jukebox.ElapsedSeconds, Is.EqualTo(0f).Within(0.001f));
        }

        [Test]
        public void LoopSingleAndPlayOnce_HonorPlaybackModeAtTrackEnd()
        {
            var jukebox = new JukeboxController();
            jukebox.SetTracks(SampleTracks());
            jukebox.SetMode(JukeboxPlaybackMode.LoopSingle);
            jukebox.Play();
            jukebox.Advance(130f);

            Assert.That(jukebox.State, Is.EqualTo(JukeboxPlayState.Playing));
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_01"));
            Assert.That(jukebox.ElapsedSeconds, Is.EqualTo(0f).Within(0.001f));

            jukebox.SetMode(JukeboxPlaybackMode.PlayOnce);
            jukebox.Advance(125f);
            Assert.That(jukebox.State, Is.EqualTo(JukeboxPlayState.Stopped));
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_01"));
        }

        [Test]
        public void ShuffleMode_VisitsAllUnlockedWithoutImmediateRepeatAcrossBagBoundary()
        {
            int seedCounter = 0;
            var jukebox = new JukeboxController(max => (seedCounter++) % max);
            jukebox.SetTracks(SampleTracks());
            jukebox.SetMode(JukeboxPlaybackMode.Shuffle);

            Assert.That(jukebox.Play(), Is.True);
            var firstRound = new HashSet<string> { jukebox.CurrentTrack.TrackId };
            string prev = jukebox.CurrentTrack.TrackId;

            for (int i = 0; i < 2; i++)
            {
                Assert.That(jukebox.Next(), Is.True);
                Assert.That(jukebox.CurrentTrack.TrackId, Is.Not.EqualTo("bgm_02"));
                firstRound.Add(jukebox.CurrentTrack.TrackId);
                prev = jukebox.CurrentTrack.TrackId;
            }
            Assert.That(firstRound.Count, Is.EqualTo(3));

            // Crossing into the next shuffle bag must not immediately repeat the last played track.
            Assert.That(jukebox.Next(), Is.True);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.Not.EqualTo(prev));
        }

        [Test]
        public void SeekVolumeMuteAndDynamicUnlock_UpdateSnapshotAndEvents()
        {
            var jukebox = new JukeboxController();
            jukebox.SetTracks(SampleTracks());

            int volumeEvents = 0;
            jukebox.VolumeChanged += _ => volumeEvents++;

            jukebox.PlayTrackById("bgm_01");
            Assert.That(jukebox.SeekNormalized(0.5f), Is.True);
            Assert.That(jukebox.CaptureSnapshot().NormalizedProgress, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(jukebox.SeekSeconds(999f), Is.True);
            Assert.That(jukebox.ElapsedSeconds, Is.EqualTo(120f).Within(0.001f));

            jukebox.SetVolume(0.4f);
            Assert.That(jukebox.EffectiveVolume, Is.EqualTo(0.4f).Within(0.001f));
            jukebox.SetMuted(true);
            Assert.That(jukebox.EffectiveVolume, Is.EqualTo(0f));
            Assert.That(volumeEvents, Is.EqualTo(2));

            Assert.That(jukebox.SetTrackUnlocked("bgm_02", true), Is.True);
            Assert.That(jukebox.PlayTrackById("bgm_02"), Is.True);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.EqualTo("bgm_02"));

            // Locking the currently playing track advances to another unlocked track.
            Assert.That(jukebox.SetTrackUnlocked("bgm_02", false), Is.True);
            Assert.That(jukebox.CurrentTrack.TrackId, Is.Not.EqualTo("bgm_02"));
        }

        [Test]
        public void UnityJukeboxPlayer_ConfiguresAudioSourceAndControlsStateCleanly()
        {
            var go = new GameObject("JukeboxTest");
            var clip = AudioClip.Create("TestBgm", 44100, 1, 44100, false);
            try
            {
                var player = go.AddComponent<UnityJukeboxPlayer>();
                player.Configure(null, new[]
                {
                    new JukeboxClipBinding { TrackId = "t1", DisplayTitle = "Track 1", DirectClip = clip, UnlockedByDefault = true }
                });

                Assert.That(player.OutputSource, Is.Not.Null);
                Assert.That(player.Controller.PlayTrackById("t1"), Is.True);
                Assert.That(player.OutputSource.clip, Is.SameAs(clip));

                player.Controller.SetVolume(0.6f);
                Assert.That(player.OutputSource.volume, Is.EqualTo(0.6f).Within(0.001f));

                player.Controller.SetMuted(true);
                Assert.That(player.OutputSource.volume, Is.EqualTo(0f).Within(0.001f));

                player.Controller.Stop();
                Assert.That(player.Controller.State, Is.EqualTo(JukeboxPlayState.Stopped));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(clip);
            }
        }
    }
}
