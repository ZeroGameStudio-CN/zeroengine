using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>
    /// One consumer-owned contact lane. The sink plays the first onset immediately and commits
    /// only successful outputs. No queue, device handles, global cooldown or implicit retries.
    /// </summary>
    public sealed class FeedbackAudioBatch
    {
        private readonly FeedbackBatchCounter contacts;
        private readonly FeedbackAudioSettings settings;
        private readonly double window, rapidInterval;
        private readonly float rapidGain, previousGain;
        private double start = double.NegativeInfinity;
        private double previousStart = double.NegativeInfinity;
        private float pitch, volume;
        private float left, right;
        private bool positioned;
        public FeedbackAudioPan Placement => positioned ? new FeedbackAudioPan(left, right) : default;
        internal FeedbackAudioPan FocusedPlacement(float direction) =>
            positioned ? new FeedbackAudioPan(left, right, direction) : default;

        public int Count => contacts.Count;
        public bool MainPlayed { get; private set; }
        public bool DetailPlayed { get; private set; }
        public bool WeightPlayed { get; private set; }
        public float MainGain { get; private set; } = 1;
        public float PreviousGain { get; private set; } = 1;

        public FeedbackAudioBatch(FeedbackAudioSettings settings, double windowSeconds,
            double rapidIntervalSeconds = 0, float rapidGain = 1, float previousGain = 1, int capacity = 32)
        {
            if (!ValidTime(windowSeconds)) throw new ArgumentOutOfRangeException(nameof(windowSeconds));
            if (!ValidTime(rapidIntervalSeconds)) throw new ArgumentOutOfRangeException(nameof(rapidIntervalSeconds));
            this.settings = settings;
            window = windowSeconds;
            rapidInterval = rapidIntervalSeconds;
            this.rapidGain = UnitGain(rapidGain);
            this.previousGain = UnitGain(previousGain);
            contacts = new FeedbackBatchCounter(capacity);
        }

        public bool Contains(double now) => now >= start && now < start + window;

        /// <summary>Close any pending accents in the sink before beginning a new beat.</summary>
        public void Begin(double now, float basePitch)
        {
            if (!ValidTime(now)) throw new ArgumentOutOfRangeException(nameof(now));
            if (now < start) previousStart = double.NegativeInfinity;
            bool rapid = now < previousStart + rapidInterval;
            MainGain = rapid ? rapidGain : 1;
            PreviousGain = rapid ? previousGain : 1;
            contacts.Reset();
            start = now;
            positioned = false;
            pitch = basePitch;
            volume = 0;
            MainPlayed = DetailPlayed = WeightPlayed = false;
        }

        /// <summary>Only distinct, audible contacts add density. Duplicates can raise the peak.</summary>
        public bool Add(FeedbackKey contact, double now, float requestedVolume) =>
            Add(contact, now, requestedVolume, null);

        /// <summary>Pass a listener-relative horizontal coordinate in [-1,1], or null when unavailable.</summary>
        public bool Add(FeedbackKey contact, double now, float requestedVolume, float? position)
        {
            if (!ValidTime(now) || (window == 0 ? now != start || Count != 0 : !Contains(now)) ||
                !FeedbackAudioSettings.Finite(requestedVolume) || requestedVolume <= 0) return false;
            bool added = contacts.Observe(contact, requestedVolume, now, start + window);
            if (added && position.HasValue && FeedbackAudioSettings.Finite(position.Value))
            {
                float x = Math.Max(-1, Math.Min(1, position.Value));
                left = positioned ? Math.Min(left, x) : x;
                right = positioned ? Math.Max(right, x) : x;
                positioned = true;
            }
            volume = Math.Max(volume, requestedVolume);
            return added;
        }

        public FeedbackAudioLayers Layers(bool detailAvailable, bool weightAvailable) =>
            FeedbackAudioLayers.Evaluate(Count, volume, pitch, window, settings,
                detailAvailable && !DetailPlayed, weightAvailable && !WeightPlayed);

        public void AdmitMain()
        {
            if (Count == 0) return;
            MainPlayed = true;
            previousStart = start;
        }

        public void AdmitDetail() => DetailPlayed |= MainPlayed;
        public void AdmitWeight() => WeightPlayed |= MainPlayed;

        public void Reset()
        {
            contacts.Reset();
            start = previousStart = double.NegativeInfinity;
            volume = 0;
            positioned = false;
            MainGain = PreviousGain = 1;
            MainPlayed = DetailPlayed = WeightPlayed = false;
        }

        private static bool ValidTime(double value) => value >= 0 && !double.IsInfinity(value);
        private static float UnitGain(float value) =>
            FeedbackAudioSettings.Finite(value) ? Math.Max(0, Math.Min(1, value)) : 1;
    }
}
