using System;

namespace ZeroEngine.GameFeel
{
    public enum CameraShakeAxes : byte
    {
        XY = 0,
        X = 1,
        Y = 2,
        XYRoll = 3,
    }

    public enum CameraShakeStackingMode : byte
    {
        Additive = 0,
        KeepStrongest = 1,
        Replace = 2,
    }

    public enum CameraShakeLayer : byte
    {
        Action = 0,
        Impact = 1,
        Presentation = 2,
    }

    public enum CameraShakeRole : byte
    {
        Normal = 0,
        Fallback = 1,
        Owned = 2,
    }

    public enum CameraShakeCueAction : byte
    {
        Play = 0,
        Stop = 1,
        Upgrade = 2,
    }

    [Flags]
    public enum CameraShakeCueFlags : byte
    {
        None = 0,
        Combat = 1 << 0,
        KeyHit = 1 << 1,
        Continuous = 1 << 2,
        Haptic = 1 << 3,
        Positional = 1 << 4,
    }

    internal static class CameraShakeEnumValidation
    {
        internal const CameraShakeCueFlags AllCueFlags =
            CameraShakeCueFlags.Combat
            | CameraShakeCueFlags.KeyHit
            | CameraShakeCueFlags.Continuous
            | CameraShakeCueFlags.Haptic
            | CameraShakeCueFlags.Positional;

        internal static bool IsValid(CameraShakeAxes value) => value <= CameraShakeAxes.XYRoll;
        internal static bool IsValid(CameraShakeStackingMode value) => value <= CameraShakeStackingMode.Replace;
        internal static bool IsValid(CameraShakeLayer value) => value <= CameraShakeLayer.Presentation;
        internal static bool IsValid(CameraShakeRole value) => value <= CameraShakeRole.Owned;
        internal static bool IsValid(CameraShakeCueAction value) => value <= CameraShakeCueAction.Upgrade;
        internal static bool IsValid(CameraShakeCueFlags value) => (value & ~AllCueFlags) == 0;
    }

    /// <summary>
    /// Pure, allocation-free decay evaluator mapping normalized decay progress [0..1] to [0..1].
    /// </summary>
    public delegate float CameraShakeDecaySampler(float normalizedDecayProgress);

    /// <summary>
    /// Immutable camera-shake waveform and mixing specification in viewport-normalized amplitude units.
    /// </summary>
    public readonly struct CameraShakeSpec
    {
        public const float DefaultDirectionalWeight = 0.85f;

        public float Amplitude { get; }
        public float Frequency { get; }
        public float SustainSeconds { get; }
        public float DecaySeconds { get; }
        public CameraShakeAxes Axes { get; }
        public CameraShakeStackingMode Stacking { get; }
        public float MaxLayerAmplitude { get; }
        public float RollDegreesPerUnit { get; }
        public float DirectionalWeight { get; }
        public int DecayCurveId { get; }
        public CameraShakeDecaySampler DecaySampler { get; }

        public float TotalDuration => SustainSeconds + DecaySeconds;

        public CameraShakeSpec(
            float amplitude,
            float frequency,
            float sustainSeconds,
            float decaySeconds,
            CameraShakeAxes axes = CameraShakeAxes.XY,
            CameraShakeStackingMode stacking = CameraShakeStackingMode.Additive,
            float maxLayerAmplitude = 0f,
            float rollDegreesPerUnit = 0f,
            float directionalWeight = DefaultDirectionalWeight,
            int decayCurveId = -1,
            CameraShakeDecaySampler decaySampler = null)
        {
            Amplitude = SanitizeNonNegative(amplitude);
            Frequency = SanitizeNonNegative(frequency);
            SustainSeconds = SanitizeNonNegative(sustainSeconds);
            DecaySeconds = SanitizeNonNegative(decaySeconds);
            Axes = CameraShakeEnumValidation.IsValid(axes) ? axes : CameraShakeAxes.XY;
            Stacking = CameraShakeEnumValidation.IsValid(stacking) ? stacking : CameraShakeStackingMode.Additive;
            MaxLayerAmplitude = SanitizeNonNegative(maxLayerAmplitude);
            RollDegreesPerUnit = SanitizeNonNegative(rollDegreesPerUnit);
            DirectionalWeight = float.IsNaN(directionalWeight) || float.IsInfinity(directionalWeight)
                ? DefaultDirectionalWeight
                : Math.Clamp(directionalWeight, 0f, 1f);
            DecayCurveId = decayCurveId >= 0 ? decayCurveId : -1;
            DecaySampler = decaySampler;
        }

        private static float SanitizeNonNegative(float value) =>
            float.IsNaN(value) || float.IsInfinity(value) || value <= 0f ? 0f : value;
    }

    /// <summary>
    /// Single submission payload into <see cref="CameraShakeMixer"/>.
    /// </summary>
    public readonly struct CameraShakeRequest
    {
        public CameraShakeSpec Spec { get; }
        public CameraShakeLayer Layer { get; }
        public CameraShakeRole Role { get; }
        public float DirectionX { get; }
        public float DirectionY { get; }
        public bool HasExplicitDirection { get; }
        public float IntensityScale { get; }
        public uint Seed { get; }
        public FeedbackKey FeedbackKey { get; }
        public uint EventId { get; }

        public CameraShakeRequest(
            CameraShakeSpec spec,
            CameraShakeLayer layer = CameraShakeLayer.Action,
            CameraShakeRole role = CameraShakeRole.Normal,
            float directionX = 0f,
            float directionY = 0f,
            float intensityScale = 1f,
            uint seed = 0u,
            FeedbackKey feedbackKey = default,
            uint eventId = 0u)
        {
            Spec = spec;
            Layer = CameraShakeEnumValidation.IsValid(layer) ? layer : CameraShakeLayer.Action;
            Role = CameraShakeEnumValidation.IsValid(role) ? role : CameraShakeRole.Normal;

            bool finiteDir = !float.IsNaN(directionX) && !float.IsInfinity(directionX)
                && !float.IsNaN(directionY) && !float.IsInfinity(directionY);
            double sqr = finiteDir ? (double)directionX * directionX + (double)directionY * directionY : 0d;
            if (sqr > 1e-8d)
            {
                double inv = 1d / Math.Sqrt(sqr);
                DirectionX = (float)(directionX * inv);
                DirectionY = (float)(directionY * inv);
                HasExplicitDirection = true;
            }
            else
            {
                DirectionX = 0f;
                DirectionY = 0f;
                HasExplicitDirection = false;
            }

            IntensityScale = float.IsNaN(intensityScale) || float.IsInfinity(intensityScale) || intensityScale <= 0f
                ? 0f
                : intensityScale;
            Seed = seed;
            FeedbackKey = feedbackKey;
            EventId = eventId;
        }
    }

    /// <summary>
    /// Generation-checked lease handle returned by <see cref="CameraShakeMixer.Submit"/>.
    /// Stale handles never cancel or upgrade a reused slot or post-reset epoch.
    /// </summary>
    public readonly struct CameraShakeHandle : IEquatable<CameraShakeHandle>
    {
        public long MixerId { get; }
        public int Epoch { get; }
        public int Slot { get; }
        public int Generation { get; }

        public bool IsValid => MixerId > 0 && Epoch > 0 && Slot >= 0 && Generation > 0;

        public CameraShakeHandle(long mixerId, int epoch, int slot, int generation)
        {
            MixerId = mixerId;
            Epoch = epoch;
            Slot = slot;
            Generation = generation;
        }

        public bool Equals(CameraShakeHandle other) =>
            MixerId == other.MixerId
            && Epoch == other.Epoch
            && Slot == other.Slot
            && Generation == other.Generation;

        public override bool Equals(object obj) => obj is CameraShakeHandle other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = MixerId.GetHashCode();
                hash = (hash * 397) ^ Epoch;
                hash = (hash * 397) ^ Slot;
                hash = (hash * 397) ^ Generation;
                return hash;
            }
        }

        public static bool operator ==(CameraShakeHandle left, CameraShakeHandle right) => left.Equals(right);
        public static bool operator !=(CameraShakeHandle left, CameraShakeHandle right) => !left.Equals(right);
    }

    /// <summary>
    /// Evaluated viewport-normalized camera offset and roll angle in degrees.
    /// </summary>
    public readonly struct CameraShakeSample : IEquatable<CameraShakeSample>
    {
        public static CameraShakeSample Zero => default;

        public float OffsetX { get; }
        public float OffsetY { get; }
        public float RollDegrees { get; }

        public bool IsZero => OffsetX == 0f && OffsetY == 0f && RollDegrees == 0f;

        public CameraShakeSample(float offsetX, float offsetY, float rollDegrees = 0f)
        {
            OffsetX = float.IsNaN(offsetX) || float.IsInfinity(offsetX) ? 0f : offsetX;
            OffsetY = float.IsNaN(offsetY) || float.IsInfinity(offsetY) ? 0f : offsetY;
            RollDegrees = float.IsNaN(rollDegrees) || float.IsInfinity(rollDegrees) ? 0f : rollDegrees;
        }

        public bool Equals(CameraShakeSample other) =>
            OffsetX == other.OffsetX && OffsetY == other.OffsetY && RollDegrees == other.RollDegrees;

        public override bool Equals(object obj) => obj is CameraShakeSample other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = OffsetX.GetHashCode();
                hash = (hash * 397) ^ OffsetY.GetHashCode();
                hash = (hash * 397) ^ RollDegrees.GetHashCode();
                return hash;
            }
        }

        public static bool operator ==(CameraShakeSample left, CameraShakeSample right) => left.Equals(right);
        public static bool operator !=(CameraShakeSample left, CameraShakeSample right) => !left.Equals(right);
    }

    /// <summary>
    /// Pure-C# transport-friendly camera-shake cue for multiplayer or replay adapters.
    /// Consumers own wire serialization, resource lookup, and projecting world-space
    /// (DirectionX, DirectionY, DirectionZ) onto the local camera plane; clients mix locally
    /// with their own accessibility multiplier. <see cref="Role"/> is the authoritative field
    /// for Fallback vs Normal vs Owned; <see cref="CameraShakeCueFlags.Positional"/> distinguishes
    /// an authored world origin from a global shake.
    /// </summary>
    public readonly struct CameraShakeCue : IEquatable<CameraShakeCue>
    {
        public const byte CurrentVersion = 1;

        public byte Version { get; }
        public CameraShakeCueAction Action { get; }
        public string ResourceKey { get; }
        public uint EventId { get; }
        public uint Seed { get; }
        public CameraShakeLayer Layer { get; }
        public CameraShakeRole Role { get; }
        public float IntensityScale { get; }
        public float PositionX { get; }
        public float PositionY { get; }
        public float PositionZ { get; }
        public float DirectionX { get; }
        public float DirectionY { get; }
        public float DirectionZ { get; }
        public FeedbackKey FeedbackKey { get; }
        public CameraShakeCueFlags Flags { get; }

        public bool IsValid =>
            Version == CurrentVersion
            && CameraShakeEnumValidation.IsValid(Action)
            && (Action switch
            {
                CameraShakeCueAction.Stop => EventId != 0u || FeedbackKey.IsValid,
                CameraShakeCueAction.Upgrade => !string.IsNullOrEmpty(ResourceKey) && (EventId != 0u || FeedbackKey.IsValid),
                _ => !string.IsNullOrEmpty(ResourceKey),
            })
            && CameraShakeEnumValidation.IsValid(Layer)
            && CameraShakeEnumValidation.IsValid(Role)
            && CameraShakeEnumValidation.IsValid(Flags)
            && IsFinite(IntensityScale) && IntensityScale >= 0f
            && IsFinite(PositionX) && IsFinite(PositionY) && IsFinite(PositionZ)
            && IsFinite(DirectionX) && IsFinite(DirectionY) && IsFinite(DirectionZ);

        public CameraShakeCue(
            string resourceKey,
            uint eventId,
            uint seed,
            CameraShakeLayer layer,
            CameraShakeRole role,
            float positionX,
            float positionY,
            float positionZ,
            float directionX,
            float directionY,
            float directionZ,
            FeedbackKey feedbackKey = default,
            CameraShakeCueFlags flags = CameraShakeCueFlags.None,
            float intensityScale = 1f,
            CameraShakeCueAction action = CameraShakeCueAction.Play,
            byte version = CurrentVersion)
        {
            Version = version;
            Action = action;
            ResourceKey = resourceKey ?? string.Empty;
            EventId = eventId;
            Seed = seed;
            Layer = layer;
            Role = role;
            IntensityScale = intensityScale;
            PositionX = positionX;
            PositionY = positionY;
            PositionZ = positionZ;
            DirectionX = directionX;
            DirectionY = directionY;
            DirectionZ = directionZ;
            FeedbackKey = feedbackKey;
            Flags = flags;
        }

        public bool Equals(CameraShakeCue other) =>
            Version == other.Version
            && Action == other.Action
            && StringComparer.Ordinal.Equals(ResourceKey, other.ResourceKey)
            && EventId == other.EventId
            && Seed == other.Seed
            && Layer == other.Layer
            && Role == other.Role
            && IntensityScale == other.IntensityScale
            && PositionX == other.PositionX
            && PositionY == other.PositionY
            && PositionZ == other.PositionZ
            && DirectionX == other.DirectionX
            && DirectionY == other.DirectionY
            && DirectionZ == other.DirectionZ
            && FeedbackKey.Equals(other.FeedbackKey)
            && Flags == other.Flags;

        public override bool Equals(object obj) => obj is CameraShakeCue other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Version;
                hash = (hash * 397) ^ (int)Action;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(ResourceKey ?? string.Empty);
                hash = (hash * 397) ^ (int)EventId;
                hash = (hash * 397) ^ (int)Seed;
                hash = (hash * 397) ^ (int)Layer;
                hash = (hash * 397) ^ (int)Role;
                hash = (hash * 397) ^ IntensityScale.GetHashCode();
                hash = (hash * 397) ^ FeedbackKey.GetHashCode();
                hash = (hash * 397) ^ (int)Flags;
                return hash;
            }
        }

        public static bool operator ==(CameraShakeCue left, CameraShakeCue right) => left.Equals(right);
        public static bool operator !=(CameraShakeCue left, CameraShakeCue right) => !left.Equals(right);

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }

    /// <summary>
    /// Pre-baked decay curve lookup table (zero allocations during evaluation).
    /// </summary>
    public sealed class CameraShakeCurveTable
    {
        public const int DefaultSampleCount = 128;

        private float[][] curves;
        private int count;

        public int Count => count;

        public CameraShakeCurveTable(int initialCapacity = 16)
        {
            curves = new float[Math.Max(4, initialCapacity)][];
        }

        public int Register(float[] samples)
        {
            if (samples == null || samples.Length < 2)
                throw new ArgumentException("Decay curve LUT requires at least 2 samples.", nameof(samples));

            var copy = new float[samples.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                float v = samples[i];
                copy[i] = float.IsNaN(v) || float.IsInfinity(v) ? 0f : Math.Clamp(v, 0f, 1f);
            }

            if (count == curves.Length)
                Array.Resize(ref curves, curves.Length * 2);

            int id = count++;
            curves[id] = copy;
            return id;
        }

        public float Evaluate(int curveId, float normalizedProgress)
        {
            if (curveId < 0 || curveId >= count)
                return ImpactEnvelopes.FlashRemaining(normalizedProgress);

            float[] table = curves[curveId];
            if (table == null || table.Length < 2)
                return ImpactEnvelopes.FlashRemaining(normalizedProgress);

            if (float.IsNaN(normalizedProgress))
                return 0f;
            float u = Math.Clamp(normalizedProgress, 0f, 1f);
            float scaled = u * (table.Length - 1);
            int i0 = (int)scaled;
            int i1 = i0 + 1;
            if (i1 >= table.Length)
                return table[table.Length - 1];
            float frac = scaled - i0;
            return table[i0] + (table[i1] - table[i0]) * frac;
        }

        public void Clear()
        {
            Array.Clear(curves, 0, count);
            count = 0;
        }
    }

    /// <summary>
    /// Tunable policy parameters for <see cref="CameraShakeMixer"/>.
    /// </summary>
    public readonly struct CameraShakeMixerPolicy
    {
        public static CameraShakeMixerPolicy Default => new(
            impactCapacity: 16,
            actionCapacity: 8,
            presentationCapacity: 8,
            groupHistoryCapacity: FeedbackDefaults.HistoryCapacity,
            groupRetentionSeconds: FeedbackDefaults.GroupRetentionSeconds,
            dominancePower: 0.75f,
            maxViewportOffset: 0.025f,
            maxRollDegrees: 0.45f,
            primaryImpactOnsetSeconds: 0.035f,
            extraContactTremorStep: 0.05f,
            maxExtraContactTremorBoost: 0.15f,
            hitStopFullSpeedSeconds: 0.030f,
            hitStopDampedScale: 0.35f,
            resumeBlendSeconds: 0.030f,
            maxFrequencyHz: 60f,
            actionDuckDuringImpact: 0.75f);

        public int ImpactCapacity { get; }
        public int ActionCapacity { get; }
        public int PresentationCapacity { get; }
        public int GroupHistoryCapacity { get; }
        public double GroupRetentionSeconds { get; }
        public float DominancePower { get; }
        public float MaxViewportOffset { get; }
        public float MaxRollDegrees { get; }
        public float PrimaryImpactOnsetSeconds { get; }
        public float ExtraContactTremorStep { get; }
        public float MaxExtraContactTremorBoost { get; }
        public float HitStopFullSpeedSeconds { get; }
        public float HitStopDampedScale { get; }
        public float ResumeBlendSeconds { get; }
        public float MaxFrequencyHz { get; }
        public float ActionDuckDuringImpact { get; }

        public int TotalCapacity => ImpactCapacity + ActionCapacity + PresentationCapacity;

        public CameraShakeMixerPolicy(
            int impactCapacity = 16,
            int actionCapacity = 8,
            int presentationCapacity = 8,
            int groupHistoryCapacity = FeedbackDefaults.HistoryCapacity,
            double groupRetentionSeconds = FeedbackDefaults.GroupRetentionSeconds,
            float dominancePower = 0.75f,
            float maxViewportOffset = 0.025f,
            float maxRollDegrees = 0.45f,
            float primaryImpactOnsetSeconds = 0.035f,
            float extraContactTremorStep = 0.05f,
            float maxExtraContactTremorBoost = 0.15f,
            float hitStopFullSpeedSeconds = 0.030f,
            float hitStopDampedScale = 0.35f,
            float resumeBlendSeconds = 0.030f,
            float maxFrequencyHz = 60f,
            float actionDuckDuringImpact = 0.75f)
        {
            ImpactCapacity = Math.Max(1, impactCapacity);
            ActionCapacity = Math.Max(1, actionCapacity);
            PresentationCapacity = Math.Max(1, presentationCapacity);
            GroupHistoryCapacity = Math.Max(Math.Max(4, ImpactCapacity), groupHistoryCapacity);
            GroupRetentionSeconds = IsPositiveFinite(groupRetentionSeconds) ? groupRetentionSeconds : FeedbackDefaults.GroupRetentionSeconds;
            DominancePower = IsNonNegativeFinite(dominancePower) ? dominancePower : 0.75f;
            MaxViewportOffset = IsPositiveFinite(maxViewportOffset) ? maxViewportOffset : 0.025f;
            MaxRollDegrees = IsPositiveFinite(maxRollDegrees) ? maxRollDegrees : 0.45f;
            PrimaryImpactOnsetSeconds = IsNonNegativeFinite(primaryImpactOnsetSeconds) ? primaryImpactOnsetSeconds : 0.035f;
            ExtraContactTremorStep = IsNonNegativeFinite(extraContactTremorStep) ? extraContactTremorStep : 0.05f;
            MaxExtraContactTremorBoost = IsNonNegativeFinite(maxExtraContactTremorBoost) ? maxExtraContactTremorBoost : 0.15f;
            HitStopFullSpeedSeconds = IsNonNegativeFinite(hitStopFullSpeedSeconds) ? hitStopFullSpeedSeconds : 0.030f;
            HitStopDampedScale = IsNonNegativeFinite(hitStopDampedScale) ? Math.Clamp(hitStopDampedScale, 0f, 1f) : 0.35f;
            ResumeBlendSeconds = IsNonNegativeFinite(resumeBlendSeconds) ? resumeBlendSeconds : 0.030f;
            MaxFrequencyHz = IsPositiveFinite(maxFrequencyHz) ? maxFrequencyHz : 60f;
            ActionDuckDuringImpact = IsNonNegativeFinite(actionDuckDuringImpact) ? Math.Clamp(actionDuckDuringImpact, 0f, 1f) : 0.75f;
        }

        /// <summary>
        /// Ensures a zero-initialized <c>default(CameraShakeMixerPolicy)</c> or <c>new CameraShakeMixerPolicy()</c>
        /// resolves to <see cref="Default"/> rather than an unusable zero-capacity policy.
        /// </summary>
        public static CameraShakeMixerPolicy Normalize(CameraShakeMixerPolicy policy)
        {
            if (policy.ImpactCapacity <= 0 || policy.ActionCapacity <= 0 || policy.PresentationCapacity <= 0)
                return Default;
            return new CameraShakeMixerPolicy(
                policy.ImpactCapacity,
                policy.ActionCapacity,
                policy.PresentationCapacity,
                policy.GroupHistoryCapacity,
                policy.GroupRetentionSeconds,
                policy.DominancePower,
                policy.MaxViewportOffset,
                policy.MaxRollDegrees,
                policy.PrimaryImpactOnsetSeconds,
                policy.ExtraContactTremorStep,
                policy.MaxExtraContactTremorBoost,
                policy.HitStopFullSpeedSeconds,
                policy.HitStopDampedScale,
                policy.ResumeBlendSeconds,
                policy.MaxFrequencyHz,
                policy.ActionDuckDuringImpact);
        }

        private static bool IsNonNegativeFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0f;
        private static bool IsPositiveFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;
        private static bool IsPositiveFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value) && value > 0d;
    }
}
