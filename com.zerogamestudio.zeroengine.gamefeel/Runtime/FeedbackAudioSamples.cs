using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>Offline and preload-only PCM preparation. All durations are in seconds.</summary>
    public static class FeedbackAudioSamples
    {
        /// <summary>Downmix interleaved samples to a band-limited, tapered mono accent.</summary>
        public static float[] Accent(float[] input, int rate, int channels, float lead, float lowPassHz,
            float attack, float release, float peakLimit = .9f, float maxGain = 2f)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (channels <= 0 || input.Length % channels != 0) throw new ArgumentException(nameof(channels));
            if (rate <= 0 || !NonNegative(lead) || !Positive(lowPassHz) || !Positive(attack) ||
                !Positive(release) || !Positive(maxGain) || !Positive(peakLimit) || peakLimit > 1)
                throw new ArgumentOutOfRangeException(nameof(rate), "Invalid sample rate or envelope.");
            int frames = input.Length / channels;
            int padding = checked((int)Math.Round((double)rate * lead));
            var samples = new float[checked(frames + padding)];
            float filter = (float)(1 - Math.Exp(-2 * Math.PI * lowPassHz / rate));
            float a = 0, b = 0, peak = 0;
            for (int i = 0; i < frames; ++i)
            {
                float s = 0;
                for (int c = 0; c < channels; ++c) s += input[i * channels + c];
                if (!FeedbackAudioSettings.Finite(s)) return null;
                a += filter * (s / channels - a);
                b += filter * (a - b);
                float envelope = Math.Min(1, i / (attack * rate)) * Math.Min(1, (frames - i - 1) / (release * rate));
                samples[padding + i] = b * envelope;
                peak = Math.Max(peak, Math.Abs(samples[padding + i]));
            }
            if (peak < .0001f) return null;
            float gain = Math.Min(maxGain, peakLimit / peak);
            for (int i = padding; i < samples.Length; ++i) samples[i] *= gain;
            return samples;
        }

        /// <summary>One interleaved stereo clip. Early reflections use opposite side signals,
        /// leaving the exact dry texture in the mono fold-down. No delayed onset voice.</summary>
        public static float[] StereoTexture(float[] mono, int rate, float amount)
        {
            if (mono == null) throw new ArgumentNullException(nameof(mono));
            if (rate <= 0 || !NonNegative(amount) || amount > 1) throw new ArgumentOutOfRangeException();
            int early = Math.Max(1, (int)Math.Round(.004 * rate));
            int late = Math.Max(early + 1, (int)Math.Round(.009 * rate));
            var output = new float[checked(mono.Length * 2)];
            for (int i = 0; i < mono.Length; ++i)
            {
                float dry = mono[i];
                if (!FeedbackAudioSettings.Finite(dry) || Math.Abs(dry) > 1) throw new ArgumentException(nameof(mono));
                float reflections = (i >= early ? mono[i - early] : 0) - (i >= late ? mono[i - late] : 0);
                float headroom = 1 - Math.Abs(dry);
                float fade = Math.Min(1, (mono.Length - 1 - i) / (float)late);
                float side = Math.Min(headroom, Math.Max(-headroom, reflections * amount * .5f * fade));
                output[2 * i] = dry + side;
                output[2 * i + 1] = dry - side;
            }
            return output;
        }

        private static bool NonNegative(float x) => x >= 0 && FeedbackAudioSettings.Finite(x);
        private static bool Positive(float x) => x > 0 && FeedbackAudioSettings.Finite(x);
    }
}
