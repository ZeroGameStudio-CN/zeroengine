using UnityEngine;

namespace ZeroEngine.Render
{
    /// <summary>
    /// Transport-neutral local presentation snapshot of a persistent room floor blood puddle.
    /// Allows callers (e.g. room restoration or late-join visual reconstruction) to upsert or remove
    /// keyed floor decals with remaining lifetime without replaying hit/death bursts.
    /// </summary>
    public readonly struct BloodFloorResidue
    {
        public uint LocalId { get; }
        public Vector3 Position { get; }
        public Vector3 Normal { get; }
        public Vector2 Size { get; }
        public Vector2 PixelSize { get; }
        public BloodFluidProfile Fluid { get; }
        public uint Seed { get; }
        public float Age { get; }
        public float HoldSeconds { get; }
        public float FadeSeconds { get; }

        public BloodFloorResidue(
            uint localId,
            Vector3 position,
            Vector3 normal,
            Vector2 size,
            Vector2 pixelSize,
            BloodFluidProfile fluid,
            uint seed,
            float age,
            float holdSeconds,
            float fadeSeconds = 2.8f)
        {
            LocalId = localId;
            Position = position;
            Normal = normal;
            Size = size;
            PixelSize = pixelSize;
            Fluid = fluid;
            Seed = seed;
            Age = age;
            HoldSeconds = holdSeconds;
            FadeSeconds = fadeSeconds;
        }

        public bool IsValid =>
            LocalId != 0u &&
            IsFinite(Position) &&
            IsFinite(Normal) &&
            IsFinite(Size) && Size.x > 0.01f && Size.y > 0.01f &&
            IsFinite(PixelSize) && PixelSize.x > 0.001f && PixelSize.y > 0.001f &&
            float.IsFinite(Age) && Age >= 0f &&
            float.IsFinite(HoldSeconds) && HoldSeconds > 0f &&
            float.IsFinite(FadeSeconds) && FadeSeconds > 0.01f &&
            Age < HoldSeconds + FadeSeconds;

        private static bool IsFinite(Vector3 v) =>
            float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

        private static bool IsFinite(Vector2 v) =>
            float.IsFinite(v.x) && float.IsFinite(v.y);
    }
}
