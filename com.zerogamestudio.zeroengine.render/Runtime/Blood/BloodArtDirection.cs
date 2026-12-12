using System;

namespace ZeroEngine.Render
{
    public enum BloodArtDirection
    {
        Baseline = 0,
        KatanaCrisp = 1,
        CrimsonGothic = 2,
        StylizedPop = 3,
        SumiInk = 4,
    }

    public readonly struct BloodArtProfile
    {
        public readonly BloodArtDirection Direction;
        public readonly int StyleId;
        public readonly float HeadProtect;
        public readonly float LowerWeight;
        public readonly float WallSplatterScale;
        public readonly float PuddleScale;
        public readonly float OxidationSeconds;
        public readonly float DripIntervalMin;
        public readonly float DripIntervalMax;
        public readonly float FootprintStepDist;
        public readonly float LensDuration;
        public readonly float LensIntensity;

        private BloodArtProfile(
            BloodArtDirection direction,
            float headProtect,
            float lowerWeight,
            float wallSplatterScale,
            float puddleScale,
            float oxidationSeconds,
            float dripIntervalMin,
            float dripIntervalMax,
            float footprintStepDist,
            float lensDuration,
            float lensIntensity)
        {
            Direction = direction;
            StyleId = (int)direction;
            HeadProtect = headProtect;
            LowerWeight = lowerWeight;
            WallSplatterScale = wallSplatterScale;
            PuddleScale = puddleScale;
            OxidationSeconds = oxidationSeconds;
            DripIntervalMin = dripIntervalMin;
            DripIntervalMax = dripIntervalMax;
            FootprintStepDist = footprintStepDist;
            LensDuration = lensDuration;
            LensIntensity = lensIntensity;
        }

        public static BloodArtProfile For(BloodArtDirection direction) => direction switch
        {
            BloodArtDirection.KatanaCrisp => new BloodArtProfile(
                direction,
                headProtect: 0.88f,
                lowerWeight: 0.65f,
                wallSplatterScale: 1.55f,
                puddleScale: 1.35f,
                oxidationSeconds: 4.0f,
                dripIntervalMin: 0.45f,
                dripIntervalMax: 0.80f,
                footprintStepDist: 0.62f,
                lensDuration: 2.6f,
                lensIntensity: 1.0f),

            BloodArtDirection.CrimsonGothic => new BloodArtProfile(
                direction,
                headProtect: 0.68f,
                lowerWeight: 1.00f,
                wallSplatterScale: 1.85f,
                puddleScale: 1.55f,
                oxidationSeconds: 3.2f,
                dripIntervalMin: 0.28f,
                dripIntervalMax: 0.52f,
                footprintStepDist: 0.50f,
                lensDuration: 3.0f,
                lensIntensity: 1.12f),

            BloodArtDirection.StylizedPop => new BloodArtProfile(
                direction,
                headProtect: 0.92f,
                lowerWeight: 0.55f,
                wallSplatterScale: 1.65f,
                puddleScale: 1.40f,
                oxidationSeconds: 5.2f,
                dripIntervalMin: 0.52f,
                dripIntervalMax: 0.90f,
                footprintStepDist: 0.68f,
                lensDuration: 2.4f,
                lensIntensity: 0.95f),

            BloodArtDirection.SumiInk => new BloodArtProfile(
                direction,
                headProtect: 0.82f,
                lowerWeight: 0.78f,
                wallSplatterScale: 1.78f,
                puddleScale: 1.48f,
                oxidationSeconds: 3.6f,
                dripIntervalMin: 0.38f,
                dripIntervalMax: 0.70f,
                footprintStepDist: 0.56f,
                lensDuration: 2.8f,
                lensIntensity: 1.05f),

            _ => new BloodArtProfile(
                BloodArtDirection.Baseline,
                0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f),
        };

        public static bool TryParse(string value, out BloodArtDirection direction)
        {
            direction = BloodArtDirection.Baseline;
            if (string.IsNullOrWhiteSpace(value)) return false;
            switch (value.Trim().ToLowerInvariant())
            {
                case "baseline":
                case "v2":
                case "default":
                case "off":
                    direction = BloodArtDirection.Baseline;
                    return true;
                case "unified":
                case "standard":
                case "new":
                case "katana":
                case "katanacrisp":
                case "crisp":
                case "a":
                    direction = BloodArtDirection.KatanaCrisp;
                    return true;
                case "gothic":
                case "crimsongothic":
                case "crimson":
                case "b":
                    direction = BloodArtDirection.CrimsonGothic;
                    return true;
                case "pop":
                case "stylized":
                case "stylizedpop":
                case "c":
                    direction = BloodArtDirection.StylizedPop;
                    return true;
                case "sumi":
                case "sumiink":
                case "ink":
                case "d":
                    direction = BloodArtDirection.SumiInk;
                    return true;
                default:
                    return false;
            }
        }
    }
}
