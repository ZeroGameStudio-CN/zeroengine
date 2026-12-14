using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>
    /// Single transient channel for sounds explicitly marked as interchangeable.
    /// An identity names a shared sound, never an action or a global category.
    /// Unmarked sounds and protected actions belong to their own playback paths.
    /// </summary>
    public sealed class FeedbackSecondaryChannel
    {
        public enum Decision { Invalid, Start, Merged }

        public readonly struct Onset
        {
            internal readonly FeedbackHandle Handle;
            public readonly float Gain, Pitch, Pan;
            internal Onset(FeedbackHandle handle, float gain, float pitch, float pan)
            {
                Handle = handle;
                Gain = gain;
                Pitch = pitch;
                Pan = pan;
            }
        }

        private readonly FeedbackOnsetGate gate;
        private readonly FeedbackAudioFocus focus;

        public FeedbackSecondaryChannel(FeedbackAudioFocus focus, double intervalSeconds, int initialCapacity = 32)
        {
            this.focus = focus ?? throw new ArgumentNullException(nameof(focus));
            gate = new FeedbackOnsetGate(initialCapacity, intervalSeconds);
        }

        /// <summary>Reserve before starting. Cancel only if the sink failed. Do not submit ordinary cues.</summary>
        public Decision TryBegin(ulong soundId, double now, float gain, float pitch, float? horizontal,
            out Onset onset)
        {
            onset = default;
            if (soundId == 0 || !(now >= 0) || double.IsInfinity(now) ||
                !FeedbackAudioSettings.Finite(gain) || gain <= 0 ||
                !FeedbackAudioSettings.Finite(pitch) || pitch <= 0)
                return Decision.Invalid;

            float level = Math.Min(1f, gain) * focus.SecondaryGain(now);
            if (!(level > 0)) return Decision.Invalid;
            if (!gate.TryBegin(new FeedbackKey(1, 0, soundId), now, out var handle))
                return Decision.Merged;

            float pan = horizontal.HasValue && FeedbackAudioSettings.Finite(horizontal.Value)
                ? Math.Min(1f, Math.Max(-1f, horizontal.Value)) : 0f;
            onset = new Onset(handle, level, Math.Min(3f, Math.Max(.01f, pitch)), pan);
            return Decision.Start;
        }

        public bool Cancel(Onset onset) => gate.Cancel(onset.Handle);
        public void Reset() => gate.Reset();
    }
}
