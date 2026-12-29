using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Audio
{
    [Serializable]
    public sealed class JukeboxClipBinding
    {
        public string TrackId = string.Empty;
        public string DisplayTitle = string.Empty;
        public string Artist = string.Empty;
        public AudioMusicSO MusicAsset;
        public AudioClip DirectClip;
        public bool UnlockedByDefault = true;
        public string Tag = string.Empty;

        public AudioClip ResolveClip()
        {
            if (DirectClip != null)
                return DirectClip;
            if (MusicAsset != null)
                return MusicAsset.LoopClip != null ? MusicAsset.LoopClip : MusicAsset.IntroClip;
            return null;
        }

        public float ResolveVolumeMultiplier()
        {
            return MusicAsset != null ? Mathf.Clamp01(MusicAsset.Volume) : 1f;
        }
    }

    /// <summary>
    /// Unity MonoBehaviour playback adapter for <see cref="JukeboxController"/>.
    /// Drives a dedicated <see cref="AudioSource"/> with seekable <see cref="AudioClip"/> support,
    /// focus-loss/pause protection against false track-end skipping, and live volume/mute syncing.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("ZeroEngine/Audio/Jukebox Player")]
    public sealed class UnityJukeboxPlayer : MonoBehaviour
    {
        [SerializeField] private AudioSource outputSource;
        [SerializeField] private List<JukeboxClipBinding> playlist = new List<JukeboxClipBinding>();
        [SerializeField] private bool playOnEnable;

        private readonly JukeboxController _controller = new JukeboxController();
        private readonly Dictionary<string, JukeboxClipBinding> _bindingLookup = new Dictionary<string, JukeboxClipBinding>(StringComparer.Ordinal);
        private bool _initialized;
        private bool _applicationPaused;
        private bool _suppressSeekCallback;

        public JukeboxController Controller => _controller;
        public AudioSource OutputSource => outputSource;

        private void Awake()
        {
            EnsureInitialized();
        }

        private void OnEnable()
        {
            EnsureInitialized();
            if (playOnEnable && _controller.State == JukeboxPlayState.Stopped)
                _controller.Play();
        }

        private void OnDisable()
        {
            if (outputSource != null && outputSource.isPlaying)
                outputSource.Pause();
            if (_controller.State == JukeboxPlayState.Playing)
                _controller.Pause();
        }

        private void OnDestroy()
        {
            _controller.TrackChanged -= HandleTrackChanged;
            _controller.StateChanged -= HandleStateChanged;
            _controller.VolumeChanged -= HandleVolumeChanged;
            _controller.ProgressChanged -= HandleProgressChanged;
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            _applicationPaused = pauseStatus;
        }

        public void Configure(AudioSource source, IEnumerable<JukeboxClipBinding> bindings)
        {
            outputSource = source;
            playlist.Clear();
            if (bindings != null)
            {
                foreach (JukeboxClipBinding binding in bindings)
                {
                    if (binding != null)
                        playlist.Add(binding);
                }
            }

            EnsureInitialized();
            RebuildTracksFromPlaylist();
        }

        private void Update()
        {
            if (!_initialized || _applicationPaused || _controller.State != JukeboxPlayState.Playing)
                return;

            if (outputSource == null || outputSource.clip == null)
            {
                _controller.Advance(Time.unscaledDeltaTime);
                return;
            }

            if (outputSource.isPlaying)
            {
                _suppressSeekCallback = true;
                try
                {
                    _controller.SeekSeconds(outputSource.time);
                }
                finally
                {
                    _suppressSeekCallback = false;
                }
            }
            else if (!outputSource.loop && !AudioListener.pause && Application.isFocused)
            {
                _controller.NotifyTrackReachedEnd();
            }
        }

        private void EnsureInitialized()
        {
            if (_initialized)
                return;

            _initialized = true;
            if (outputSource == null)
            {
                outputSource = GetComponent<AudioSource>();
                if (outputSource == null)
                    outputSource = gameObject.AddComponent<AudioSource>();
                outputSource.playOnAwake = false;
                outputSource.loop = false;
            }

            _controller.TrackChanged += HandleTrackChanged;
            _controller.StateChanged += HandleStateChanged;
            _controller.VolumeChanged += HandleVolumeChanged;
            _controller.ProgressChanged += HandleProgressChanged;
            RebuildTracksFromPlaylist();
        }

        private void RebuildTracksFromPlaylist()
        {
            _bindingLookup.Clear();
            var entries = new List<JukeboxTrackEntry>(playlist.Count);
            for (int i = 0; i < playlist.Count; i++)
            {
                JukeboxClipBinding item = playlist[i];
                if (item == null || string.IsNullOrWhiteSpace(item.TrackId))
                    continue;
                string id = item.TrackId.Trim();
                if (_bindingLookup.ContainsKey(id))
                    continue;

                AudioClip clip = item.ResolveClip();
                float duration = clip != null ? clip.length : 0f;
                _bindingLookup[id] = item;
                entries.Add(new JukeboxTrackEntry(
                    id,
                    string.IsNullOrWhiteSpace(item.DisplayTitle) ? (clip != null ? clip.name : id) : item.DisplayTitle,
                    item.Artist,
                    duration,
                    item.UnlockedByDefault,
                    item.Tag));
            }
            _controller.SetTracks(entries);
        }

        private void HandleTrackChanged(JukeboxSnapshot snapshot)
        {
            if (outputSource == null)
                return;

            if (snapshot.CurrentTrack == null || !_bindingLookup.TryGetValue(snapshot.CurrentTrack.TrackId, out JukeboxClipBinding binding))
            {
                outputSource.Stop();
                outputSource.clip = null;
                return;
            }

            AudioClip clip = binding.ResolveClip();
            outputSource.Stop();
            outputSource.clip = clip;
            outputSource.loop = false;
            ApplyEffectiveVolume(snapshot, binding);
            if (clip != null && snapshot.State == JukeboxPlayState.Playing)
            {
                ApplyClipTime(clip, snapshot.ElapsedSeconds);
                outputSource.Play();
            }
        }

        private void HandleStateChanged(JukeboxSnapshot snapshot)
        {
            if (outputSource == null)
                return;

            switch (snapshot.State)
            {
                case JukeboxPlayState.Playing:
                    if (outputSource.clip != null && !outputSource.isPlaying)
                        outputSource.UnPause();
                    if (outputSource.clip != null && !outputSource.isPlaying)
                        outputSource.Play();
                    break;
                case JukeboxPlayState.Paused:
                    if (outputSource.isPlaying)
                        outputSource.Pause();
                    break;
                case JukeboxPlayState.Stopped:
                    outputSource.Stop();
                    if (outputSource.clip != null)
                        outputSource.time = 0f;
                    break;
            }
        }

        private void HandleVolumeChanged(JukeboxSnapshot snapshot)
        {
            if (outputSource == null)
                return;

            JukeboxClipBinding binding = null;
            if (snapshot.CurrentTrack != null)
                _bindingLookup.TryGetValue(snapshot.CurrentTrack.TrackId, out binding);
            ApplyEffectiveVolume(snapshot, binding);
        }

        private void HandleProgressChanged(JukeboxSnapshot snapshot)
        {
            if (_suppressSeekCallback || outputSource == null || outputSource.clip == null)
                return;

            ApplyClipTime(outputSource.clip, snapshot.ElapsedSeconds);
        }

        private void ApplyEffectiveVolume(JukeboxSnapshot snapshot, JukeboxClipBinding binding)
        {
            float trackScale = binding != null ? binding.ResolveVolumeMultiplier() : 1f;
            outputSource.volume = Mathf.Clamp01(snapshot.EffectiveVolume * trackScale);
        }

        private void ApplyClipTime(AudioClip clip, float seconds)
        {
            if (clip == null || clip.length <= 0f)
                return;

            float clamped = Mathf.Clamp(seconds, 0f, Mathf.Max(0f, clip.length - 0.01f));
            if (clip.loadType == AudioClipLoadType.DecompressOnLoad && clip.samples > 0 && clip.frequency > 0)
            {
                int targetSamples = Mathf.Clamp(Mathf.RoundToInt(clamped * clip.frequency), 0, clip.samples - 1);
                outputSource.timeSamples = targetSamples;
            }
            else
            {
                outputSource.time = clamped;
            }
        }
    }
}
