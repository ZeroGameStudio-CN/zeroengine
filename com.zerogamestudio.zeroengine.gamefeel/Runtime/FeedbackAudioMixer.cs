using System;

namespace ZeroEngine.GameFeel
{
    public enum FeedbackAudioPart { Main, Detail, Weight }

    /// <summary>Implement with pooled sources, voices or another playback backend.
    /// Return null on failed playback. Validate the current voice owner before retuning it.</summary>
    public interface IFeedbackAudioOutput<TClip, TVoice> where TClip : class where TVoice : class
    {
        bool Available(TClip clip);
        bool Playing(TVoice voice, TClip clip, FeedbackAudioPart part);
        TVoice Start(TClip main, TClip clip, FeedbackAudioPart part, float pitch, float gain, float pan);
        void SetPan(TVoice voice, float pan);
        void ScaleTail(TVoice voice, float gain);
        TClip DefaultAccent(FeedbackAudioPart part, float width);
        void Observe(TClip main, int count, bool reused);
    }

    /// <summary>
    /// An immediate shared body onset and independent material lanes. Optional accents share
    /// their own concurrency and cadence across lanes. The caller supplies monotonic time.
    /// </summary>
    public sealed class FeedbackAudioMixer<TClip, TVoice> where TClip : class where TVoice : class
    {
        private sealed class Lane
        {
            internal readonly FeedbackAudioBatch Beat;
            internal TClip Main, Detail, Weight, Playing;
            internal TVoice Voice;
            internal bool Pending;

            internal Lane(FeedbackAudioBatch beat) => Beat = beat;

            internal void Reset()
            {
                Main = Detail = Weight = Playing = null;
                Voice = null;
                Beat.Reset();
                Pending = false;
            }
        }

        private sealed class Accents
        {
            internal readonly (TVoice voice, TClip clip)[] Slots;
            internal double Last = double.NegativeInfinity;
            internal Accents(int capacity) => Slots = new (TVoice, TClip)[capacity];
            internal void Reset()
            {
                Array.Clear(Slots, 0, Slots.Length);
                Last = double.NegativeInfinity;
            }
        }

        private readonly IFeedbackAudioOutput<TClip,TVoice> output;
        private readonly Lane[] lanes;
        private readonly Accents details, weights;
        private readonly float gain;
        private readonly double window;
        private double lastTime = double.NegativeInfinity;

        /// <summary>Optional per-listener policy. Leave null for the original gain and cadence.</summary>
        public FeedbackAudioFocus Focus { get; set; }

        public FeedbackAudioMixer(IFeedbackAudioOutput<TClip,TVoice> output, FeedbackAudioSettings settings,
            double windowSeconds, float contactGain = 1, int materialCapacity = 8,
            int detailCapacity = 8, int weightCapacity = 4, double rapidIntervalSeconds = 0,
            float rapidGain = 1, float previousGain = 1, int contactCapacity = 32)
        {
            this.output = output ?? throw new ArgumentNullException(nameof(output));
            if (!settings.LayersOnly)
                throw new ArgumentException("Select independent detail and weight thresholds.", nameof(settings));
            if (materialCapacity < 0 || detailCapacity < 0 || weightCapacity < 0)
                throw new ArgumentOutOfRangeException(nameof(materialCapacity));
            gain = FeedbackAudioSettings.Clamp(contactGain, 0, 1);
            window = windowSeconds;
            details = new Accents(detailCapacity);
            weights = new Accents(weightCapacity);
            lanes = new Lane[checked(materialCapacity + 1)];
            for (int i = 0; i < lanes.Length; ++i)
                lanes[i] = new Lane(new FeedbackAudioBatch(settings, windowSeconds, rapidIntervalSeconds,
                    rapidGain, previousGain, contactCapacity));
        }

        /// <summary>False only when all material lanes are occupied. The consumer owns overflow
        /// policy. A failed main does not consume the onset and a duplicate can retry it.</summary>
        public bool TryPlay(TClip clip, FeedbackKey contact, double now, float pitch, float volume,
            float? position = null, bool shared = false, TClip detail = null, TClip weight = null)
        {
            if (!output.Available(clip) || !Valid(now) || gain <= 0 ||
                !FeedbackAudioSettings.Finite(volume) || volume <= 0) return true;
            Advance(now);
            var lane = Select(clip, shared, now);
            if (lane == null) return false;
            var beat = lane.Beat;
            if (!beat.Contains(now))
            {
                Flush(lane, now);
                if (!ReferenceEquals(lane.Main, clip)) lane.Reset();
                beat.Begin(now, pitch);
                lane.Main = clip;
                lane.Detail = lane.Weight = null;
            }
            if (Focus == null || ReferenceEquals(clip, lane.Main))
            {
                if (output.Available(detail) && !ReferenceEquals(detail, lane.Main)) lane.Detail = detail;
                if (output.Available(weight) && !ReferenceEquals(weight, lane.Main)) lane.Weight = weight;
            }
            if (beat.Add(contact, now, volume, position)) Focus?.Observe(now);
            output.Observe(lane.Main, beat.Count, beat.MainPlayed);
            if (!beat.MainPlayed)
            {
                var layers = beat.Layers(false, false);
                var voice = output.Start(lane.Main, lane.Main, FeedbackAudioPart.Main,
                    layers.Pitch, layers.Volume * gain * beat.MainGain *
                    (Focus?.ImpactGain(FeedbackAudioPart.Main, now) ?? 1), beat.Placement.Main);
                if (voice == null) return true;
                if (beat.PreviousGain < 1 && !ReferenceEquals(voice, lane.Voice) && lane.Voice != null &&
                    output.Playing(lane.Voice, lane.Playing, FeedbackAudioPart.Main))
                    output.ScaleTail(lane.Voice, beat.PreviousGain);
                foreach (var other in lanes)
                    if (ReferenceEquals(voice, other.Voice)) other.Voice = null;
                lane.Voice = voice;
                lane.Playing = lane.Main;
                beat.AdmitMain();
            }
            lane.Pending = beat.Count > 1;
            return true;
        }

        private Lane Select(TClip clip, bool shared, double now)
        {
            if (shared) return lanes[0];
            Lane free = null;
            for (int i = 1; i < lanes.Length; ++i)
            {
                var lane = lanes[i];
                if (ReferenceEquals(lane.Main, clip)) return lane;
                if (free == null && !lane.Beat.Contains(now)) free = lane;
            }
            return free;
        }

        /// <summary>Call once after the frame's contacts. The original deadline never slides.</summary>
        public void Flush(double now)
        {
            if (!Valid(now)) return;
            Advance(now);
            foreach (var lane in lanes) Flush(lane, now);
        }

        private void Flush(Lane lane, double now)
        {
            if (!lane.Pending) return;
            lane.Pending = false;
            if (!output.Available(lane.Main)) return;
            if (Focus != null && !lane.Beat.Contains(now)) return;
            var pan = lane.Beat.FocusedPlacement(Focus?.Direction(now) ?? 0);
            if (lane.Voice != null && output.Playing(lane.Voice, lane.Playing, FeedbackAudioPart.Main))
                output.SetPan(lane.Voice, pan.Main);
            var detail = output.Available(lane.Detail) ? lane.Detail : output.DefaultAccent(FeedbackAudioPart.Detail, pan.Width);
            var weight = output.Available(lane.Weight) ? lane.Weight : output.DefaultAccent(FeedbackAudioPart.Weight, pan.Width);
            var layers = lane.Beat.Layers(output.Available(detail) && !ReferenceEquals(detail, lane.Main),
                output.Available(weight) && !ReferenceEquals(weight, lane.Main) && !ReferenceEquals(weight, detail));
            if (layers.HasCluster && Accent(details, FeedbackAudioPart.Detail, lane.Main, detail,
                    layers.ClusterPitch, layers.ClusterVolume, pan.Detail, now))
                lane.Beat.AdmitDetail();
            if (layers.HasWeight && Accent(weights, FeedbackAudioPart.Weight, lane.Main, weight,
                    layers.WeightPitch, layers.WeightVolume, pan.Weight, now))
                lane.Beat.AdmitWeight();
        }

        private bool Accent(Accents pool, FeedbackAudioPart part, TClip main, TClip clip, float pitch,
            float volume, float pan, double now)
        {
            if (now < pool.Last + Math.Max(window, Focus?.AccentInterval(part, now) ?? 0)) return false;
            for (int i = 0; i < pool.Slots.Length; ++i)
            {
                var prior = pool.Slots[i];
                if (prior.voice != null && output.Playing(prior.voice, prior.clip, part)) continue;
                var voice = output.Start(main, clip, part, pitch, gain * volume *
                    (Focus?.ImpactGain(part, now) ?? 1), pan);
                if (voice == null) return false;
                pool.Slots[i] = (voice, clip);
                pool.Last = now;
                return true;
            }
            return false;
        }

        private static bool Valid(double time) => time >= 0 && !double.IsInfinity(time);

        private void Advance(double now)
        {
            if (now < lastTime) Reset();
            lastTime = now;
        }

        public void Reset()
        {
            foreach (var lane in lanes) lane.Reset();
            details.Reset();
            weights.Reset();
            Focus?.Reset();
            lastTime = double.NegativeInfinity;
        }
    }
}
