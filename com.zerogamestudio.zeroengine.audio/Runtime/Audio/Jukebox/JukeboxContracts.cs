using System;

namespace ZeroEngine.Audio
{
    public enum JukeboxPlaybackMode : byte
    {
        LoopPlaylist = 0,
        LoopSingle = 1,
        Shuffle = 2,
        PlayOnce = 3
    }

    public enum JukeboxPlayState : byte
    {
        Stopped = 0,
        Playing = 1,
        Paused = 2
    }

    public sealed class JukeboxTrackEntry
    {
        public JukeboxTrackEntry(
            string trackId,
            string displayTitle,
            string artist = "",
            float durationSeconds = 0f,
            bool isUnlocked = true,
            string tag = "")
        {
            if (string.IsNullOrWhiteSpace(trackId))
                throw new ArgumentException("Track id is required.", nameof(trackId));
            if (float.IsNaN(durationSeconds) || float.IsInfinity(durationSeconds) || durationSeconds < 0f)
                throw new ArgumentOutOfRangeException(nameof(durationSeconds));

            TrackId = trackId.Trim();
            DisplayTitle = string.IsNullOrWhiteSpace(displayTitle) ? TrackId : displayTitle.Trim();
            Artist = artist != null ? artist.Trim() : string.Empty;
            DurationSeconds = durationSeconds;
            IsUnlocked = isUnlocked;
            Tag = tag != null ? tag.Trim() : string.Empty;
        }

        public string TrackId { get; }
        public string DisplayTitle { get; }
        public string Artist { get; }
        public float DurationSeconds { get; }
        public bool IsUnlocked { get; }
        public string Tag { get; }

        public JukeboxTrackEntry WithUnlocked(bool unlocked)
        {
            if (IsUnlocked == unlocked)
                return this;
            return new JukeboxTrackEntry(TrackId, DisplayTitle, Artist, DurationSeconds, unlocked, Tag);
        }
    }

    public readonly struct JukeboxSnapshot
    {
        public JukeboxSnapshot(
            JukeboxPlayState state,
            JukeboxPlaybackMode mode,
            int currentIndex,
            JukeboxTrackEntry currentTrack,
            float elapsedSeconds,
            float durationSeconds,
            float volume,
            bool isMuted,
            int trackCount,
            int unlockedTrackCount)
        {
            State = state;
            Mode = mode;
            CurrentIndex = currentIndex;
            CurrentTrack = currentTrack;
            ElapsedSeconds = elapsedSeconds < 0f ? 0f : elapsedSeconds;
            DurationSeconds = durationSeconds < 0f ? 0f : durationSeconds;
            Volume = volume < 0f ? 0f : (volume > 1f ? 1f : volume);
            IsMuted = isMuted;
            TrackCount = trackCount < 0 ? 0 : trackCount;
            UnlockedTrackCount = unlockedTrackCount < 0 ? 0 : unlockedTrackCount;
        }

        public JukeboxPlayState State { get; }
        public JukeboxPlaybackMode Mode { get; }
        public int CurrentIndex { get; }
        public JukeboxTrackEntry CurrentTrack { get; }
        public float ElapsedSeconds { get; }
        public float DurationSeconds { get; }
        public float Volume { get; }
        public bool IsMuted { get; }
        public float EffectiveVolume => IsMuted ? 0f : Volume;
        public int TrackCount { get; }
        public int UnlockedTrackCount { get; }

        public float NormalizedProgress
        {
            get
            {
                if (DurationSeconds <= 0f)
                    return 0f;
                float ratio = ElapsedSeconds / DurationSeconds;
                return ratio < 0f ? 0f : (ratio > 1f ? 1f : ratio);
            }
        }
    }
}
