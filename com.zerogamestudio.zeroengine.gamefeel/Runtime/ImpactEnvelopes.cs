using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>Normalized reaction curves. The host controls the playback clock, direction and amplitude.</summary>
    public static class ImpactEnvelopes
    {
        public static float DirectionalRecoil(float progress)
        {
            if (!(progress > 0f) || progress >= 1f) return 0f;
            if (progress < .16f) return Smooth(progress / .16f);
            if (progress < .44f) return 1f - Smooth((progress - .16f) / .28f);
            if (progress < .62f) return -.21f * Smooth((progress - .44f) / .18f);
            return -.21f * (1f - Smooth((progress - .62f) / .38f));
        }

        public static float FlashRemaining(float progress)
        {
            if (float.IsNaN(progress)) return 0f;
            float remaining = 1f - Math.Clamp(progress, 0f, 1f);
            return remaining * remaining * remaining;
        }

        public static float CameraImpulse(float progress, float cycles)
        {
            if (!(progress > 0f) || progress >= 1f || !float.IsFinite(cycles)) return 0f;
            float phase = Math.Clamp(cycles, .5f, 4f) * progress * 2f * (float)Math.PI;
            return (float)Math.Sin(phase) * FlashRemaining(progress);
        }

        /// <summary>Holds full 1.0 peak for <paramref name="holdSeconds"/> then decays cubically to 0 at <paramref name="duration"/>.</summary>
        public static float SolidFlashWeight(float elapsed, float holdSeconds, float duration)
        {
            if (!(duration > 0f) || !float.IsFinite(elapsed) || !float.IsFinite(duration))
                return 0f;
            float clampedElapsed = Math.Max(0f, elapsed);
            if (clampedElapsed >= duration) return 0f;
            float clampedHold = float.IsFinite(holdSeconds) ? Math.Clamp(holdSeconds, 0f, duration) : 0f;
            if (clampedElapsed <= clampedHold) return 1f;
            float decaySpan = duration - clampedHold;
            return decaySpan > 0f ? FlashRemaining((clampedElapsed - clampedHold) / decaySpan) : 0f;
        }

        /// <summary>Smooth monotonic tanh soft saturation bounded strictly inside (-limit, +limit).</summary>
        public static float SoftCompress(float value, float limit)
        {
            if (!(limit > 0f) || !float.IsFinite(limit) || !float.IsFinite(value)) return 0f;
            if (value == 0f) return 0f;
            return limit * (float)Math.Tanh(value / limit);
        }

        /// <summary>Direction-preserving radial soft saturation bounded inside <paramref name="maxMagnitude"/>.</summary>
        public static void SoftCompressVector(float x, float y, float z, float maxMagnitude,
            out float outX, out float outY, out float outZ)
        {
            if (!(maxMagnitude > 0f) || !float.IsFinite(maxMagnitude) ||
                !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                outX = outY = outZ = 0f;
                return;
            }
            double dx = x;
            double dy = y;
            double dz = z;
            double mag = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (!(mag > 0d))
            {
                outX = outY = outZ = 0f;
                return;
            }
            double limit = maxMagnitude;
            double scale = (limit * Math.Tanh(mag / limit)) / mag;
            outX = (float)(dx * scale);
            outY = (float)(dy * scale);
            outZ = (float)(dz * scale);
        }

        /// <summary>Active-envelope dominance weight so fresh hits are not buried by decaying stronger tails.</summary>
        public static float DominanceWeight(float envelope, float power)
        {
            if (!(envelope > 0f) || !float.IsFinite(envelope)) return 0f;
            float clampedPower = float.IsFinite(power) ? Math.Max(0f, power) : 1f;
            return (float)Math.Pow(envelope, clampedPower);
        }

        private static float Smooth(float progress) => progress * progress * (3f - 2f * progress);
    }
}
