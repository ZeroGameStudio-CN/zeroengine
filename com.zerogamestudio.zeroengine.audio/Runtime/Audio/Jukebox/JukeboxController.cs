using System;
using System.Collections.Generic;

namespace ZeroEngine.Audio
{
    /// <summary>
    /// Deterministic, platform-neutral BGM jukebox playback state machine.
    /// Supports playlist/single/non-repeating Fisher-Yates shuffle/play-once modes,
    /// track unlock gating, pause-safe end-of-track protection, seeking, and volume/mute control.
    /// </summary>
    public sealed class JukeboxController
    {
        private readonly List<JukeboxTrackEntry> _tracks = new List<JukeboxTrackEntry>();
        private readonly List<int> _shuffleBag = new List<int>();
        private readonly List<int> _shuffleHistory = new List<int>();
        private readonly Func<int, int> _randomNextExclusive;

        private JukeboxPlayState _state = JukeboxPlayState.Stopped;
        private JukeboxPlaybackMode _mode = JukeboxPlaybackMode.LoopPlaylist;
        private int _currentIndex = -1;
        private float _elapsedSeconds;
        private float _volume = 1f;
        private bool _isMuted;

        public JukeboxController(Func<int, int> randomNextExclusive = null)
        {
            if (randomNextExclusive != null)
            {
                _randomNextExclusive = randomNextExclusive;
            }
            else
            {
                var rng = new Random();
                _randomNextExclusive = maxExclusive => rng.Next(maxExclusive);
            }
        }

        public event Action<JukeboxSnapshot> TrackChanged;
        public event Action<JukeboxSnapshot> StateChanged;
        public event Action<JukeboxSnapshot> ModeChanged;
        public event Action<JukeboxSnapshot> ProgressChanged;
        public event Action<JukeboxSnapshot> VolumeChanged;

        public IReadOnlyList<JukeboxTrackEntry> Tracks => _tracks;
        public JukeboxPlayState State => _state;
        public JukeboxPlaybackMode Mode => _mode;
        public int CurrentIndex => _currentIndex;
        public JukeboxTrackEntry CurrentTrack => _currentIndex >= 0 && _currentIndex < _tracks.Count ? _tracks[_currentIndex] : null;
        public float ElapsedSeconds => _elapsedSeconds;
        public float Volume => _volume;
        public bool IsMuted => _isMuted;
        public float EffectiveVolume => _isMuted ? 0f : _volume;

        public JukeboxSnapshot CaptureSnapshot()
        {
            JukeboxTrackEntry track = CurrentTrack;
            int unlocked = CountUnlockedTracks();
            return new JukeboxSnapshot(
                _state,
                _mode,
                _currentIndex,
                track,
                _elapsedSeconds,
                track != null ? track.DurationSeconds : 0f,
                _volume,
                _isMuted,
                _tracks.Count,
                unlocked);
        }

        public void SetTracks(IEnumerable<JukeboxTrackEntry> tracks)
        {
            _tracks.Clear();
            _shuffleBag.Clear();
            _shuffleHistory.Clear();
            _currentIndex = -1;
            _elapsedSeconds = 0f;
            JukeboxPlayState previousState = _state;
            _state = JukeboxPlayState.Stopped;

            if (tracks != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (JukeboxTrackEntry entry in tracks)
                {
                    if (entry == null)
                        throw new ArgumentException("Track list must not contain null entries.", nameof(tracks));
                    if (!seen.Add(entry.TrackId))
                        throw new ArgumentException($"Duplicate track id '{entry.TrackId}'.", nameof(tracks));
                    _tracks.Add(entry);
                }
            }

            JukeboxSnapshot snap = CaptureSnapshot();
            TrackChanged?.Invoke(snap);
            if (previousState != _state)
                StateChanged?.Invoke(snap);
        }

        public bool SetTrackUnlocked(string trackId, bool unlocked)
        {
            int idx = FindTrackIndex(trackId);
            if (idx < 0)
                return false;

            JukeboxTrackEntry existing = _tracks[idx];
            if (existing.IsUnlocked == unlocked)
                return false;

            _tracks[idx] = existing.WithUnlocked(unlocked);
            _shuffleBag.Clear();

            if (!unlocked && idx == _currentIndex && _state != JukeboxPlayState.Stopped)
            {
                if (!Next())
                    Stop();
            }
            return true;
        }

        public bool Play()
        {
            if (_state == JukeboxPlayState.Paused && _currentIndex >= 0 && _currentIndex < _tracks.Count && _tracks[_currentIndex].IsUnlocked)
                return Resume();

            if (_currentIndex >= 0 && _currentIndex < _tracks.Count && _tracks[_currentIndex].IsUnlocked)
                return StartTrackInternal(_currentIndex, resetElapsed: _state == JukeboxPlayState.Stopped, pushShuffleHistory: false);

            int first = _mode == JukeboxPlaybackMode.Shuffle ? DrawNextShuffleIndex(-1) : FindFirstUnlockedIndex();
            return first >= 0 && StartTrackInternal(first, resetElapsed: true, pushShuffleHistory: false);
        }

        public bool PlayTrack(int index)
        {
            if (index < 0 || index >= _tracks.Count || !_tracks[index].IsUnlocked)
                return false;

            return StartTrackInternal(index, resetElapsed: true, pushShuffleHistory: true);
        }

        public bool PlayTrackById(string trackId)
        {
            int index = FindTrackIndex(trackId);
            return index >= 0 && PlayTrack(index);
        }

        public bool Pause()
        {
            if (_state != JukeboxPlayState.Playing)
                return false;

            _state = JukeboxPlayState.Paused;
            StateChanged?.Invoke(CaptureSnapshot());
            return true;
        }

        public bool Resume()
        {
            if (_state != JukeboxPlayState.Paused)
                return false;
            if (_currentIndex < 0 || _currentIndex >= _tracks.Count || !_tracks[_currentIndex].IsUnlocked)
                return false;

            _state = JukeboxPlayState.Playing;
            StateChanged?.Invoke(CaptureSnapshot());
            return true;
        }

        public bool TogglePause()
        {
            if (_state == JukeboxPlayState.Playing)
                return Pause();
            if (_state == JukeboxPlayState.Paused)
                return Resume();
            return Play();
        }

        public void Stop()
        {
            bool stateChanged = _state != JukeboxPlayState.Stopped;
            bool progressChanged = _elapsedSeconds > 0f;
            _state = JukeboxPlayState.Stopped;
            _elapsedSeconds = 0f;
            JukeboxSnapshot snap = CaptureSnapshot();
            if (stateChanged)
                StateChanged?.Invoke(snap);
            if (progressChanged)
                ProgressChanged?.Invoke(snap);
        }

        public bool Next()
        {
            int unlocked = CountUnlockedTracks();
            if (unlocked == 0)
                return false;

            if (_mode == JukeboxPlaybackMode.Shuffle)
            {
                int nextShuffle = DrawNextShuffleIndex(_currentIndex);
                return nextShuffle >= 0 && StartTrackInternal(nextShuffle, resetElapsed: true, pushShuffleHistory: true);
            }

            int nextIndex = FindNextUnlockedIndex(_currentIndex, step: 1);
            return nextIndex >= 0 && StartTrackInternal(nextIndex, resetElapsed: true, pushShuffleHistory: false);
        }

        public bool Previous()
        {
            int unlocked = CountUnlockedTracks();
            if (unlocked == 0)
                return false;

            if (_mode == JukeboxPlaybackMode.Shuffle)
            {
                while (_shuffleHistory.Count > 0)
                {
                    int prev = _shuffleHistory[_shuffleHistory.Count - 1];
                    _shuffleHistory.RemoveAt(_shuffleHistory.Count - 1);
                    if (prev >= 0 && prev < _tracks.Count && _tracks[prev].IsUnlocked && prev != _currentIndex)
                        return StartTrackInternal(prev, resetElapsed: true, pushShuffleHistory: false);
                }
            }

            int prevIndex = FindNextUnlockedIndex(_currentIndex, step: -1);
            return prevIndex >= 0 && StartTrackInternal(prevIndex, resetElapsed: true, pushShuffleHistory: false);
        }

        public void SetMode(JukeboxPlaybackMode mode)
        {
            if (_mode == mode)
                return;
            _mode = mode;
            if (_mode == JukeboxPlaybackMode.Shuffle)
                _shuffleBag.Clear();
            ModeChanged?.Invoke(CaptureSnapshot());
        }

        public JukeboxPlaybackMode CycleMode()
        {
            JukeboxPlaybackMode next = (JukeboxPlaybackMode)(((int)_mode + 1) % 4);
            SetMode(next);
            return _mode;
        }

        public bool SeekSeconds(float seconds)
        {
            JukeboxTrackEntry track = CurrentTrack;
            if (track == null || float.IsNaN(seconds) || float.IsInfinity(seconds))
                return false;

            float clamped = track.DurationSeconds > 0f
                ? Clamp(seconds, 0f, track.DurationSeconds)
                : (seconds < 0f ? 0f : seconds);

            if (Math.Abs(_elapsedSeconds - clamped) < 0.0001f)
                return true;

            _elapsedSeconds = clamped;
            ProgressChanged?.Invoke(CaptureSnapshot());
            return true;
        }

        public bool SeekNormalized(float normalized01)
        {
            JukeboxTrackEntry track = CurrentTrack;
            if (track == null || track.DurationSeconds <= 0f || float.IsNaN(normalized01) || float.IsInfinity(normalized01))
                return false;

            return SeekSeconds(Clamp(normalized01, 0f, 1f) * track.DurationSeconds);
        }

        public void SetVolume(float volume)
        {
            if (float.IsNaN(volume) || float.IsInfinity(volume))
                throw new ArgumentOutOfRangeException(nameof(volume));

            float clamped = Clamp(volume, 0f, 1f);
            if (Math.Abs(_volume - clamped) < 0.0001f)
                return;

            _volume = clamped;
            VolumeChanged?.Invoke(CaptureSnapshot());
        }

        public void SetMuted(bool muted)
        {
            if (_isMuted == muted)
                return;
            _isMuted = muted;
            VolumeChanged?.Invoke(CaptureSnapshot());
        }

        /// <summary>
        /// Advances playback elapsed clock. Strictly ignored when Paused or Stopped so pausing
        /// never triggers accidental track advancement.
        /// </summary>
        public void Advance(float deltaSeconds)
        {
            if (_state != JukeboxPlayState.Playing || float.IsNaN(deltaSeconds) || float.IsInfinity(deltaSeconds) || deltaSeconds <= 0f)
                return;

            JukeboxTrackEntry track = CurrentTrack;
            if (track == null)
                return;

            _elapsedSeconds += deltaSeconds;
            if (track.DurationSeconds > 0f && _elapsedSeconds >= track.DurationSeconds)
            {
                HandleTrackReachedEndInternal();
                return;
            }

            ProgressChanged?.Invoke(CaptureSnapshot());
        }

        /// <summary>
        /// Called by audio backend when the active clip reaches its natural end.
        /// Strictly guarded so Paused or Stopped states never skip to the next track.
        /// </summary>
        public bool NotifyTrackReachedEnd()
        {
            if (_state != JukeboxPlayState.Playing || CurrentTrack == null)
                return false;

            HandleTrackReachedEndInternal();
            return true;
        }

        private void HandleTrackReachedEndInternal()
        {
            switch (_mode)
            {
                case JukeboxPlaybackMode.LoopSingle:
                    _elapsedSeconds = 0f;
                    JukeboxSnapshot loopSnap = CaptureSnapshot();
                    TrackChanged?.Invoke(loopSnap);
                    ProgressChanged?.Invoke(loopSnap);
                    break;

                case JukeboxPlaybackMode.PlayOnce:
                    JukeboxTrackEntry current = CurrentTrack;
                    _elapsedSeconds = current != null ? current.DurationSeconds : 0f;
                    _state = JukeboxPlayState.Stopped;
                    JukeboxSnapshot stopSnap = CaptureSnapshot();
                    ProgressChanged?.Invoke(stopSnap);
                    StateChanged?.Invoke(stopSnap);
                    break;

                case JukeboxPlaybackMode.Shuffle:
                    if (!Next())
                        Stop();
                    break;

                default:
                    if (!Next())
                        Stop();
                    break;
            }
        }

        private bool StartTrackInternal(int targetIndex, bool resetElapsed, bool pushShuffleHistory)
        {
            if (targetIndex < 0 || targetIndex >= _tracks.Count || !_tracks[targetIndex].IsUnlocked)
                return false;

            if (pushShuffleHistory && _mode == JukeboxPlaybackMode.Shuffle && _currentIndex >= 0 && _currentIndex != targetIndex)
            {
                _shuffleHistory.Add(_currentIndex);
                if (_shuffleHistory.Count > 64)
                    _shuffleHistory.RemoveAt(0);
            }

            bool trackChanged = _currentIndex != targetIndex;
            bool stateChanged = _state != JukeboxPlayState.Playing;
            _currentIndex = targetIndex;
            if (resetElapsed || trackChanged)
                _elapsedSeconds = 0f;
            _state = JukeboxPlayState.Playing;

            JukeboxSnapshot snap = CaptureSnapshot();
            if (trackChanged || resetElapsed)
                TrackChanged?.Invoke(snap);
            if (stateChanged)
                StateChanged?.Invoke(snap);
            ProgressChanged?.Invoke(snap);
            return true;
        }

        private int DrawNextShuffleIndex(int excludeIndex)
        {
            int unlockedCount = CountUnlockedTracks();
            if (unlockedCount == 0)
                return -1;
            if (unlockedCount == 1)
                return FindFirstUnlockedIndex();

            PruneLockedFromShuffleBag();
            if (_shuffleBag.Count == 0)
                RefillShuffleBag(excludeIndex);

            int next = _shuffleBag[_shuffleBag.Count - 1];
            _shuffleBag.RemoveAt(_shuffleBag.Count - 1);
            return next;
        }

        private void PruneLockedFromShuffleBag()
        {
            for (int i = _shuffleBag.Count - 1; i >= 0; i--)
            {
                int idx = _shuffleBag[i];
                if (idx < 0 || idx >= _tracks.Count || !_tracks[idx].IsUnlocked)
                    _shuffleBag.RemoveAt(i);
            }
        }

        private void RefillShuffleBag(int avoidFirstIndex)
        {
            _shuffleBag.Clear();
            for (int i = 0; i < _tracks.Count; i++)
            {
                if (_tracks[i].IsUnlocked)
                    _shuffleBag.Add(i);
            }

            for (int i = _shuffleBag.Count - 1; i > 0; i--)
            {
                int j = Math.Abs(_randomNextExclusive(i + 1)) % (i + 1);
                int tmp = _shuffleBag[i];
                _shuffleBag[i] = _shuffleBag[j];
                _shuffleBag[j] = tmp;
            }

            // Last element is popped first; avoid repeating the just-played track when reshuffling.
            if (_shuffleBag.Count > 1 && _shuffleBag[_shuffleBag.Count - 1] == avoidFirstIndex)
            {
                int swap = _shuffleBag[0];
                _shuffleBag[0] = _shuffleBag[_shuffleBag.Count - 1];
                _shuffleBag[_shuffleBag.Count - 1] = swap;
            }
        }

        private int FindTrackIndex(string trackId)
        {
            if (string.IsNullOrWhiteSpace(trackId))
                return -1;
            string trimmed = trackId.Trim();
            for (int i = 0; i < _tracks.Count; i++)
            {
                if (string.Equals(_tracks[i].TrackId, trimmed, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        private int CountUnlockedTracks()
        {
            int count = 0;
            for (int i = 0; i < _tracks.Count; i++)
            {
                if (_tracks[i].IsUnlocked)
                    count++;
            }
            return count;
        }

        private int FindFirstUnlockedIndex()
        {
            for (int i = 0; i < _tracks.Count; i++)
            {
                if (_tracks[i].IsUnlocked)
                    return i;
            }
            return -1;
        }

        private int FindNextUnlockedIndex(int startIndex, int step)
        {
            int count = _tracks.Count;
            if (count == 0)
                return -1;

            int cursor = startIndex;
            if (cursor < 0 || cursor >= count)
                cursor = step >= 0 ? -1 : count;

            for (int visited = 0; visited < count; visited++)
            {
                cursor = (cursor + step + count) % count;
                if (_tracks[cursor].IsUnlocked)
                    return cursor;
            }
            return -1;
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
