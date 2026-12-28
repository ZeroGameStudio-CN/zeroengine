using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Audio
{
    /// <summary>
    /// 保存一次场景游历中的分曲进度。只处理已解码且不带前奏的循环曲，播放和淡变仍交给 AudioManager。
    /// 一次性曲目和流式曲目沿用原始入口。每次游历使用独立实例，不写玩家设置。
    /// </summary>
    public sealed class MusicLoopMemory
    {
        private readonly Dictionary<AudioMusicSO, (AudioClip Clip, int Sample)> _marks = new();
        private AudioMusicSO _last;

        private static bool Seekable(AudioMusicSO track)
        {
            return track && !track.IntroClip && track.LoopClip && track.LoopClip.samples > 0
                && track.LoopClip.loadType == AudioClipLoadType.DecompressOnLoad;
        }

        public void Remember(AudioMusicSO track, int sample)
        {
            if (sample < 0) throw new ArgumentOutOfRangeException(nameof(sample));
            if (Seekable(track)) _marks[track] = (track.LoopClip, sample % track.LoopClip.samples);
        }

        public int Position(AudioMusicSO track)
        {
            return Seekable(track) && _marks.TryGetValue(track, out var mark)
                && mark.Clip == track.LoopClip ? mark.Sample : 0;
        }

        /// <summary>传入当前管理器拥有的音乐声源，不能混入音效池。返回实际续播的起始采样点。</summary>
        public int Play(AudioManager manager, AudioSource[] voices, AudioMusicSO next, float fade, bool remember = true)
        {
            if (!manager) throw new ArgumentNullException(nameof(manager));
            if (voices == null) throw new ArgumentNullException(nameof(voices));
            if (!next || (!next.IntroClip && !next.LoopClip)) throw new ArgumentException(nameof(next));
            if (!float.IsFinite(fade)) throw new ArgumentOutOfRangeException(nameof(fade));
            AudioSource Match(AudioMusicSO cue)
            {
                foreach (var voice in voices)
                    if (voice && voice.loop && voice.clip == cue.LoopClip && voice.isPlaying) return voice;
                return null;
            }

            if (manager.CurrentMusic == next && Seekable(next) && Match(next)) return 0;
            if (_last && manager.CurrentMusic == _last && Seekable(_last))
            {
                var previous = Match(_last);
                if (previous) Remember(_last, previous.timeSamples);
            }
            _last = remember ? next : null;
            manager.PlayMusic(next, fade);
            if (!remember) return 0;
            int start = Position(next);
            if (start == 0) return 0;
            var current = Match(next);
            if (!current || current.clip.loadState != AudioDataLoadState.Loaded) return 0;
            current.timeSamples = start;
            return start;
        }

        public void Clear()
        {
            _last = null;
            _marks.Clear();
        }
    }
}
