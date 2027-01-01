using System;
using UnityEngine;

namespace ZeroEngine.Render
{
    public enum BloodDropOutcome : byte
    {
        Expired = 0,
        RangeLimit = 1,
        Wall = 2,
        Floor = 3
    }

    // 16-PPU world pixel grid helper & crisp unoutlined sole silhouette (73 filled = 60 core + 13 edge).
    public static class PixelBloodInk
    {
        public const int Ppu = 16;
        public const float Unit = 1f / Ppu;

        private static readonly string[] Sole =
        {
            "................",
            "..oo......oooo..",
            ".oOOo...ooOOOOo.",
            ".OOOOo.oOOOOOOOo",
            ".OOOOo..OOOOOOOO",
            ".oOOOo.oOOOOOOOo",
            "..ooo...ooOOOOo.",
            "..........oooo.."
        };

        public static float Snap(float world) => Mathf.Round(world * Ppu) * Unit;
        public static Vector3 Snap(Vector3 world) => new(Snap(world.x), Snap(world.y), Snap(world.z));

        public static Color32[] DrawSolePixels()
        {
            var pixels = new Color32[16 * 8];
            for (int y = 0; y < 8; y++)
            for (int x = 0; x < 16; x++)
            {
                char mark = Sole[y][x];
                byte grade = mark == 'O' ? (byte)180 : mark == 'o' ? (byte)120 : (byte)0;
                if (grade != 0) pixels[y * 16 + x] = new Color32(grade, 0, 0, 255);
            }
            return pixels;
        }

        public static Texture2D CreateSoleTexture()
        {
            var tex = new Texture2D(16, 8, TextureFormat.RGBA32, false, true)
            {
                name = "Fluid sole 16",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            tex.SetPixels32(DrawSolePixels());
            tex.Apply(false, false);
            return tex;
        }
    }

    // Ballistic 3D fluid spray (death 202 drops / hit up to 40 drops) feeding airborne flight, wall, and floor impacts.
    public sealed class BloodDepthBurst
    {
        public const float Reach = 15f;
        public const float Foreground = 9.0f;
        public const float HitForeground = 2.8f;
        public const float Duration = 0.72f;
        public const float HitDuration = 0.54f;
        public const float Gravity = 17.5f;
        public const int BaseDeathCount = 106;
        public const int DeathFloorFanCount = 96;
        public const int Count = BaseDeathCount + DeathFloorFanCount;
        public const int HitFloorFanCount = 14;
        public const int HitMaxCount = 40;

        public struct Drop
        {
            public Vector3 Start, Velocity;
            public float End, FloorTime, Radius;
            public bool Hit;
            public BloodDropOutcome Outcome;
            public Vector3 At(float t) => Start + Velocity * t - Vector3.up * (0.5f * Gravity * t * t);
        }

        public readonly Drop[] Drops = new Drop[Count];
        public int ActiveCount { get; private set; }
        public float FlightDuration { get; private set; } = Duration;
        public bool IsHit { get; private set; }
        public int HitCount { get; private set; }
        public int FloorHitCount { get; private set; }
        public float FirstHit { get; private set; }
        public float LastHit { get; private set; }
        private uint state;

        private float Next()
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            return (state & 65535u) / 65536f;
        }

        private void NextGaussianPair(out float g0, out float g1)
        {
            float u1 = Mathf.Max(1e-5f, Next());
            float u2 = Next();
            float r = Mathf.Sqrt(-2f * Mathf.Log(u1));
            float theta = 6.28318530718f * u2;
            g0 = r * Mathf.Cos(theta);
            g1 = r * Mathf.Sin(theta);
        }

        private static float SolveDownwardFloorTime(float startY, float vy, float floorY)
        {
            float dy = startY - floorY;
            if (dy < -0.05f) return float.PositiveInfinity;
            float disc = vy * vy + 2f * Gravity * Mathf.Max(0f, dy);
            if (disc < 0f) return float.PositiveInfinity;
            float t = (vy + Mathf.Sqrt(disc)) / Gravity;
            return (t > 0.001f && vy - Gravity * t <= -0.05f) ? t : float.PositiveInfinity;
        }

        public void Launch(Vector3 origin, Vector2 direction, uint seed, float groundY, bool hasValidFloor = true, float floorMinZ = -4.4f, float floorMaxZ = 4.4f)
        {
            state = unchecked(seed * 747796405u + 2891336453u); if (state == 0) state = 1;
            IsHit = false; ActiveCount = hasValidFloor ? Count : BaseDeathCount; FlightDuration = Duration;
            HitCount = FloorHitCount = 0; FirstHit = Duration; LastHit = 0f;
            float sign = Mathf.Abs(direction.x) > 0.05f ? Mathf.Sign(direction.x) : (Next() < 0.5f ? -1f : 1f);
            float pitch = Mathf.Clamp(direction.y, -1f, 1f);

            float zLo = hasValidFloor ? Mathf.Max(origin.z - 8.8f, floorMinZ) : origin.z - 2.4f;
            float zHi = hasValidFloor ? Mathf.Min(origin.z + 5.2f, floorMaxZ) : origin.z + 2.4f;
            if (zHi < zLo + 0.10f) { zLo = origin.z - 0.5f; zHi = origin.z + 0.5f; }
            float frontReach = hasValidFloor ? Mathf.Clamp(origin.z - zLo, 1.35f, Foreground) : 2.6f;
            float frontVzScale = Mathf.Clamp(frontReach / 6.2f, 0.30f, 1.0f);

            for (int i = 0; i < BaseDeathCount; i++)
            {
                bool front = i >= 74, mist = i >= 52;
                float lane = i < 22 ? -0.36f : i < 40 ? 0.13f : i < 52 ? 0.65f : 0.21f;
                float spread = lane + (Next() + Next() - 1f) * (mist ? 2.1f : 0.71f);
                float vy = 5.1f + 3.4f * pitch + spread * 1.85f + (Next() + Next() - 1f) * (mist ? 5.5f : 2.4f);
                float vx = sign * (4.8f + 5.3f * spread);
                float vz = front ? -Mathf.Lerp(2.4f, 10.5f, Next()) * frontVzScale : Mathf.Lerp(10.0f, 34.5f, Next());
                float life = Mathf.Lerp(0.42f, Duration, Next());
                float limit = (front ? frontReach : Reach) / Mathf.Abs(vz);
                float toFloor = hasValidFloor ? SolveDownwardFloorTime(origin.y, vy, groundY) : float.PositiveInfinity;
                InitDrop(ref Drops[i], origin, new Vector3(vx, vy, vz), mist ? 0.5f : Mathf.Lerp(0.57f, 1.16f, Next()), life, limit, toFloor);
            }

            if (!hasValidFloor) return;
            LaunchOrganicFloorFan(origin, sign, groundY, zLo, zHi);
        }

        private void LaunchOrganicFloorFan(Vector3 origin, float sign, float groundY, float zLo, float zHi)
        {
            float frontSpan = Mathf.Max(0.30f, origin.z - Mathf.Min(zLo, origin.z));
            float backSpan = Mathf.Max(0.30f, Mathf.Max(zHi, origin.z) - origin.z);
            bool multiTierFront = zLo < origin.z - 5.5f;

            // Anisotropic Box-Muller 2D Gaussian Mixture (4 asymmetric arterial/impact lobes) +
            // Log-Normal radial reach + Pareto power-law droplet sizing: creates dense irregular pools,
            // directional splash fingers, natural dry gaps, and heavy-tailed far-Z outliers without grid uniformity.
            float a0 = (sign >= 0f ? 0f : Mathf.PI) + (Next() - 0.5f) * 0.55f;
            float a1 = -Mathf.PI * 0.5f + sign * Mathf.Lerp(0.18f, 0.92f, Next());
            float a2 = Mathf.PI * 0.5f + sign * Mathf.Lerp(-0.45f, 0.85f, Next());
            float a3 = (sign >= 0f ? Mathf.PI : 0f) + (Next() - 0.5f) * 1.45f;
            float r0 = Mathf.Lerp(0.55f, 1.55f, Next()), r1 = Mathf.Lerp(0.45f, 0.86f, Next()) * frontSpan;
            float r2 = Mathf.Lerp(0.35f, 0.82f, Next()) * backSpan, r3 = Mathf.Lerp(0.40f, 1.15f, Next());

            for (int k = 0; k < DeathFloorFanCount; k++)
            {
                float targetX, targetZ, rad;
                float roll = Next();
                NextGaussianPair(out float g0, out float g1);
                if (roll < 0.16f)
                {
                    // Irregular central impact pool (isotropic Box-Muller, zero index/diagonal correlation).
                    float coreLo = Mathf.Max(zLo, origin.z - 1.55f), coreHi = Mathf.Min(zHi, origin.z + 1.20f);
                    targetX = origin.x + sign * Mathf.Lerp(0.05f, 0.75f, Next()) + g0 * 0.52f;
                    targetZ = Mathf.Clamp(origin.z + g1 * Mathf.Min(0.68f, (coreHi - coreLo) * 0.36f), coreLo, coreHi);
                    rad = 0.74f + 0.48f * Mathf.Pow(Next(), 1.45f);
                }
                else if (roll < 0.80f)
                {
                    // Rotated elliptical Gaussian lobe: elongated along splash ray (sigmaPar >> sigmaPerp) -> organic fingers + dry gaps.
                    float lw = Next();
                    int lobe = lw < 0.30f ? 0 : lw < 0.64f ? 1 : lw < 0.86f ? 2 : 3;
                    if (multiTierFront && lobe == 2 && Next() < 0.42f) lobe = 1;
                    float ang = lobe == 0 ? a0 : lobe == 1 ? a1 : lobe == 2 ? a2 : a3;
                    float baseR = lobe == 0 ? r0 : lobe == 1 ? r1 : lobe == 2 ? r2 : r3;
                    float ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
                    // Log-normal distance along lobe ray + tight perpendicular spread
                    float radial = Mathf.Clamp(baseR * Mathf.Exp(Mathf.Clamp(g0 * 0.46f, -1.1f, 0.95f)), 0.18f, 5.8f);
                    float perp = g1 * Mathf.Clamp(baseR * 0.24f, 0.16f, 0.72f);
                    targetX = origin.x + ca * radial - sa * perp;
                    targetZ = Mathf.Clamp(origin.z + sa * radial + ca * perp, zLo, zHi);
                    // Power-law droplet sizing (few large blobs, many crisp medium/fine droplets)
                    rad = 0.54f + 0.72f * Mathf.Pow(Next(), 1.95f);
                }
                else
                {
                    // Heavy-tail log-normal outlier streaks reaching far deck Z & X organically.
                    bool front = Next() < (multiTierFront ? 0.68f : 0.60f);
                    float zReach = front ? frontSpan : backSpan;
                    float tail = Mathf.Clamp(Mathf.Exp(-0.45f + Mathf.Clamp(g0 * 0.55f, -1.4f, 0.65f)), 0.12f, 1.0f);
                    targetZ = origin.z + (front ? -1f : 1f) * zReach * tail;
                    float xDir = Next() < 0.76f ? sign : -sign;
                    float xTail = Mathf.Clamp(Mathf.Exp(0.15f + Mathf.Clamp(g1 * 0.60f, -1.4f, 1.15f)), 0.18f, 3.65f);
                    targetX = origin.x + xDir * xTail;
                    rad = 0.50f + 0.58f * Mathf.Pow(Next(), 2.15f);
                }
                float ft = Mathf.Lerp(0.20f, 0.64f, Next());
                Vector3 vel = (new Vector3(targetX, groundY, targetZ) - origin) / ft + Vector3.up * (0.5f * Gravity * ft);
                InitDrop(ref Drops[BaseDeathCount + k], origin, vel, rad, Mathf.Min(Duration, ft + 0.04f), float.PositiveInfinity, ft);
            }
        }

        public void LaunchHit(Vector3 origin, Vector2 direction, uint seed, float groundY, float intensity = 0.45f, bool hasValidFloor = true, float floorMinZ = -1.5f, float floorMaxZ = 1.8f)
        {
            state = unchecked(seed * 277803737u + 1442695041u); if (state == 0) state = 1;
            IsHit = true;
            float clamped = Mathf.Clamp01(float.IsFinite(intensity) ? intensity : 0.45f);
            int baseCount = Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(16f, 26f, clamped)), 14, 26);
            int floorCount = hasValidFloor ? HitFloorFanCount : 0;
            ActiveCount = Mathf.Min(HitMaxCount, baseCount + floorCount);
            FlightDuration = HitDuration; HitCount = FloorHitCount = 0; FirstHit = HitDuration; LastHit = 0f;
            float sign = Mathf.Abs(direction.x) > 0.05f ? Mathf.Sign(direction.x) : (Next() < 0.5f ? -1f : 1f);
            float pitch = Mathf.Clamp(direction.y, -0.85f, 0.85f);

            for (int i = 0; i < baseCount; i++)
            {
                bool front = i >= baseCount - 4, fine = i >= baseCount / 2;
                float spread = (fine ? 0.24f : -0.22f) + (Next() + Next() - 1f) * (fine ? 1.10f : 0.45f);
                float vy = 4.6f + 2.8f * pitch + spread * 1.45f + (Next() + Next() - 1f) * (fine ? 3.0f : 1.4f);
                float vx = sign * (4.1f + 3.2f * spread);
                float vz = front ? -Mathf.Lerp(2.0f, 5.2f, Next()) : Mathf.Lerp(14.5f, 35.5f, Next());
                float life = Mathf.Lerp(0.34f, HitDuration, Next());
                float limit = (front ? HitForeground : Reach) / Mathf.Abs(vz);
                float toFloor = hasValidFloor ? SolveDownwardFloorTime(origin.y, vy, groundY) : float.PositiveInfinity;
                InitDrop(ref Drops[i], origin, new Vector3(vx, vy, vz), fine ? 0.5f : Mathf.Lerp(0.52f, 0.92f, Next()), life, limit, toFloor);
            }

            if (floorCount <= 0) return;
            float zLo = Mathf.Max(origin.z - 1.5f, floorMinZ), zHi = Mathf.Min(origin.z + 1.8f, floorMaxZ);
            if (zHi < zLo + 0.10f) { zLo = origin.z - 0.35f; zHi = origin.z + 0.35f; }
            float hitAz = (sign >= 0f ? 0f : Mathf.PI) + (Next() - 0.5f) * 0.85f;
            float hc = Mathf.Cos(hitAz), hs = Mathf.Sin(hitAz);
            for (int k = 0; k < floorCount && baseCount + k < ActiveCount; k++)
            {
                NextGaussianPair(out float g0, out float g1);
                float radial = Mathf.Clamp(Mathf.Exp(0.05f + Mathf.Clamp(g0 * 0.50f, -1.2f, 0.85f)), 0.16f, 2.35f);
                float perp = g1 * 0.42f;
                float targetX = origin.x + hc * radial - hs * perp;
                float targetZ = Mathf.Clamp(origin.z + hs * radial + hc * perp, zLo, zHi);
                float ft = Mathf.Lerp(0.14f, 0.44f, Next());
                Vector3 vel = (new Vector3(targetX, groundY, targetZ) - origin) / ft + Vector3.up * (0.5f * Gravity * ft);
                InitDrop(ref Drops[baseCount + k], origin, vel, 0.48f + 0.46f * Mathf.Pow(Next(), 1.85f), Mathf.Min(HitDuration, ft + 0.03f), float.PositiveInfinity, ft);
            }
        }

        private static void InitDrop(ref Drop d, Vector3 origin, Vector3 velocity, float radius, float life, float rangeTime, float floorTime)
        {
            d.Start = origin; d.Velocity = velocity; d.Radius = radius; d.FloorTime = floorTime; d.Hit = false;
            float end = life; var outcome = BloodDropOutcome.Expired;
            if (rangeTime < end) { end = rangeTime; outcome = BloodDropOutcome.RangeLimit; }
            if (floorTime > 0.001f && floorTime <= end + 0.0001f) { end = floorTime; outcome = BloodDropOutcome.Floor; }
            d.End = end; d.Outcome = outcome;
        }

        public static bool Crossing(Drop d, Vector3 point, Vector3 normal, out float t)
        {
            float a = -0.5f * Gravity * normal.y, b = Vector3.Dot(d.Velocity, normal), c = Vector3.Dot(d.Start - point, normal);
            t = -1f;
            if (Mathf.Abs(a) < 0.0001f) { if (Mathf.Abs(b) < 0.0001f) return false; t = -c / b; }
            else
            {
                float disc = b * b - 4f * a * c; if (disc < 0f) return false;
                float s = Mathf.Sqrt(disc), u = (-b - s) / (2f * a), v = (-b + s) / (2f * a);
                t = u > 0f && v > 0f ? Mathf.Min(u, v) : Mathf.Max(u, v);
            }
            return t > 0f && t <= d.End + 0.00001f;
        }

        public bool EstimateWallHitCenter(Vector3 planePt, Quaternion rot, Vector4 surfaceClip, Func<Vector3, bool> accepts, out Vector3 centered)
        {
            centered = planePt;
            Vector3 normal = rot * Vector3.forward; Quaternion inv = Quaternion.Inverse(rot);
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity, minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            int hits = 0;
            for (int i = 0; i < ActiveCount; i++)
            {
                var d = Drops[i];
                if (d.Hit || Vector3.Dot(d.Velocity, normal) <= 0.05f || !Crossing(d, planePt, normal, out float t)) continue;
                var p = d.At(t);
                if (p.x < surfaceClip.x || p.y < surfaceClip.y || p.x > surfaceClip.z || p.y > surfaceClip.w) continue;
                if (accepts != null && !accepts(p)) continue;
                var loc = inv * (p - planePt);
                if (Mathf.Abs(loc.x) > 5.0f || Mathf.Abs(loc.y) > 4.5f) continue;
                if (loc.x < minX) minX = loc.x; if (loc.x > maxX) maxX = loc.x;
                if (loc.y < minY) minY = loc.y; if (loc.y > maxY) maxY = loc.y;
                hits++;
            }
            if (hits == 0) return false;
            centered = planePt + rot * new Vector3(PixelBloodInk.Snap((minX + maxX) * 0.5f), PixelBloodInk.Snap((minY + maxY) * 0.5f), 0f);
            return true;
        }

        public void Intersect(Vector3 point, Quaternion orientation, Vector4 clip, Func<Vector3, bool> accepts = null)
        {
            Vector3 normal = orientation * Vector3.forward; Quaternion inv = Quaternion.Inverse(orientation);
            for (int i = 0; i < ActiveCount; i++)
            {
                ref var d = ref Drops[i];
                if (d.Hit || Vector3.Dot(d.Velocity, normal) <= 0.05f || !Crossing(d, point, normal, out float t)) continue;
                var p = d.At(t);
                bool inside = p.x >= clip.x && p.y >= clip.y && p.x <= clip.z && p.y <= clip.w;
                if (accepts != null ? !accepts(p) : !inside) continue;
                d.End = t; d.Outcome = BloodDropOutcome.Wall;
                if (!inside) continue;
                var off = inv * (p - point);
                if (Mathf.Abs(off.x) * PixelBloodInk.Ppu >= BloodWallImpacts.Width * 0.5f - 1f ||
                    Mathf.Abs(off.y) * PixelBloodInk.Ppu >= BloodWallImpacts.Height * 0.5f - 1f) continue;
                d.Hit = true; FirstHit = Mathf.Min(FirstHit, t); LastHit = Mathf.Max(LastHit, t); HitCount++;
            }
        }

        public void ResolveFloorHits(Func<Vector3, bool> acceptsFloor)
        {
            FloorHitCount = 0;
            for (int i = 0; i < ActiveCount; i++)
            {
                ref var d = ref Drops[i];
                if (d.Outcome != BloodDropOutcome.Floor) continue;
                if (acceptsFloor == null || !acceptsFloor(d.At(d.End))) { d.Outcome = BloodDropOutcome.Expired; continue; }
                FloorHitCount++;
            }
        }
    }

    // 96x80 (6m x 5m) 16-PPU wall arrival rasterizer with optional gravity runs.
    public sealed class BloodWallImpacts
    {
        public const int Width = 96, Height = 80;
        public readonly Color32[] Cells = new Color32[Width * Height];
        public int Impacts { get; private set; }
        public int Runs { get; private set; }
        public int PaintedMinX { get; private set; }
        public int PaintedMaxX { get; private set; }
        public int PaintedMinY { get; private set; }
        public int PaintedMaxY { get; private set; }
        private uint state;

        private float Next() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return (state & 65535u) / 65536f; }

        private void NextGaussianPair(out float g0, out float g1)
        {
            float u1 = Mathf.Max(1e-5f, Next());
            float a = Next() * 6.2831853f;
            float r = Mathf.Sqrt(-2f * Mathf.Log(u1));
            g0 = r * Mathf.Cos(a);
            g1 = r * Mathf.Sin(a);
        }

        private void RecordPixel(int x, int y)
        {
            if (x < PaintedMinX) PaintedMinX = x; if (x > PaintedMaxX) PaintedMaxX = x;
            if (y < PaintedMinY) PaintedMinY = y; if (y > PaintedMaxY) PaintedMaxY = y;
        }

        private void Deposit(int x, int y, int weight, int arrival, int maxAlpha = 248)
        {
            if ((uint)x >= Width || (uint)y >= Height) return;
            ref var c = ref Cells[y * Width + x];
            c.g = (byte)(c.a == 0 ? arrival : Mathf.Min(c.g, arrival));
            c.r = (byte)Mathf.Min(255, c.r + weight);
            c.a = (byte)Mathf.Min(maxAlpha, 162 + c.r / 2);
            RecordPixel(x, y);
        }

        public void Paint(BloodDepthBurst burst, Vector3 center, Quaternion rotation, bool isHit)
        {
            if (PaintedMaxX >= PaintedMinX && PaintedMaxY >= PaintedMinY)
            {
                int spanX = PaintedMaxX - PaintedMinX + 1;
                for (int y = PaintedMinY; y <= PaintedMaxY; y++)
                    Array.Clear(Cells, y * Width + PaintedMinX, spanX);
            }
            else Array.Clear(Cells, 0, Cells.Length);
            Impacts = Runs = 0; state = 1871;
            PaintedMinX = Width; PaintedMaxX = -1; PaintedMinY = Height; PaintedMaxY = -1;
            var inv = Quaternion.Inverse(rotation);
            float dur = Mathf.Max(0.05f, burst.FlightDuration);
            for (int i = 0; i < burst.ActiveCount; i++)
            {
                var d = burst.Drops[i];
                if (!d.Hit) continue;
                var pos = inv * (d.At(d.End) - center);
                int x = Width / 2 + Mathf.RoundToInt(pos.x * PixelBloodInk.Ppu);
                int y = Height / 2 + Mathf.RoundToInt(pos.y * PixelBloodInk.Ppu);
                int arrival = Mathf.Clamp(Mathf.CeilToInt(d.End / dur * 255f), 1, 255);
                int weight = isHit ? (d.Radius <= 0.55f ? 44 : 74) : (d.Radius <= 0.5f ? 58 : 102);
                Deposit(x, y, weight, arrival, isHit ? 215 : 248);
                Impacts++;
                if (isHit)
                {
                    if (d.Radius <= 0.78f) continue;
                    var v = inv * (d.Velocity - Vector3.up * (BloodDepthBurst.Gravity * d.End));
                    var slope = new Vector2(v.x, v.y).normalized;
                    Deposit(x + Mathf.RoundToInt(slope.x), y + Mathf.RoundToInt(slope.y), 46, arrival, 205);
                }
                else if (d.Radius > 0.5f)
                {
                    var v = inv * (d.Velocity - Vector3.up * (BloodDepthBurst.Gravity * d.End));
                    var slope = new Vector2(v.x, v.y).normalized;
                    int len = d.Radius > 0.86f ? 3 : 1;
                    for (int j = 1; j <= len; j++)
                    {
                        int u = x + Mathf.RoundToInt(j * slope.x), w = y + Mathf.RoundToInt(j * slope.y);
                        Deposit(u, w, 70, arrival);
                        if (j == 1 && len == 3) Deposit(u, w - 1, 62, arrival);
                    }
                }
            }
            if (!isHit) Drain();
        }

        private void Drain()
        {
            int last = -10;
            for (int x = 2; x < Width - 2; x++)
            {
                if (x - last < 6) continue;
                int best = 0, bottom = 0;
                for (int y = 4; y < Height - 5; y++)
                {
                    int idx = y * Width + x;
                    if (Cells[idx].a == 0 || Cells[idx - Width].a != 0) continue;
                    int wet = 0;
                    for (int j = 0; j < 5; j++) { int k = idx + j * Width; if (Cells[k].a == 0) break; wet += Cells[k].r + (Cells[k - 1].r + Cells[k + 1].r) / 4; }
                    if (wet > best) { best = wet; bottom = y; }
                }
                if (best < 410) continue;
                int len = Mathf.Min(bottom - 1, 2 + Mathf.RoundToInt(Mathf.Min(11f, best * 0.009f) * (0.64f + 0.46f * Next())));
                float onset = 0.08f + 0.31f * Next();
                int wick = Next() > 0.5f ? 1 : -1;
                for (int y = 1; y <= len; y++)
                {
                    int idx = (bottom - y) * Width + x;
                    if (Cells[idx].a > 0) break;
                    byte delay = (byte)Mathf.Min(247, Mathf.RoundToInt(255f * (onset + 0.52f * y / len)));
                    byte arrived = Cells[bottom * Width + x].g;
                    Cells[idx] = new Color32(115, arrived, delay, 212);
                    RecordPixel(x, bottom - y);
                    if (((y == 1 && best > 760) || (y == len && len > 6)) && Cells[idx + wick].a == 0)
                    {
                        Cells[idx + wick] = new Color32(126, arrived, delay, 212);
                        RecordPixel(x + wick, bottom - y);
                    }
                }
                last = x;
                if (++Runs >= 3) break;
            }
        }
    }

    // 128x192 (8m x 12m) 16-PPU depth-projected floor & multi-tier step arrival rasterizer (B encodes landed surface Y).
    public sealed class BloodFloorImpacts
    {
        public const int Width = 128, Depth = 192;
        public readonly Color32[] Cells = new Color32[Width * Depth];
        private readonly byte[] colState = new byte[Width];
        private readonly float[] colMinZ = new float[Width], colMaxZ = new float[Width];
        private Vector3 lazyCenter;
        private float lazyFloorY, lazyRefZ;
        private BloodGeometryProbe.FloorSpanProbe lazyProbe;
        private int dirtyMinX = Width, dirtyMaxX = -1, dirtyMinZ = Depth, dirtyMaxZ = -1;
        public int DirtyMinX => dirtyMinX;
        public int DirtyMaxX => dirtyMaxX;
        public int DirtyMinZ => dirtyMinZ;
        public int DirtyMaxZ => dirtyMaxZ;
        public bool HasDirtyCells => dirtyMaxX >= dirtyMinX && dirtyMaxZ >= dirtyMinZ;
        public int Impacts { get; private set; }
        public int VisiblePixels { get; private set; }
        public int TrimmedPixels { get; private set; }
        public float PaintedMinX { get; private set; }
        public float PaintedMaxX { get; private set; }
        public float PaintedMinY { get; private set; }
        public float PaintedMaxY { get; private set; }
        public float PaintedMinZ { get; private set; }
        public float PaintedMaxZ { get; private set; }

        public static byte EncodeHeightByte(float y, float boxMinY, float boxHeight) =>
            (byte)Mathf.Clamp(Mathf.RoundToInt((y - boxMinY) / Mathf.Max(0.05f, boxHeight) * 255f), 1, 255);

        private void Deposit(int x, int z, int weight, int arrival, byte encodedY = 0, int maxAlpha = 248)
        {
            if ((uint)x >= Width || (uint)z >= Depth) return;
            ref var c = ref Cells[z * Width + x];
            c.g = (byte)(c.a == 0 ? arrival : Mathf.Min(c.g, arrival));
            c.r = (byte)Mathf.Min(255, c.r + weight);
            if (c.a == 0 || encodedY > c.b) c.b = encodedY;
            c.a = (byte)Mathf.Min(maxAlpha, 166 + c.r / 2);
            if (x < dirtyMinX) dirtyMinX = x; if (x > dirtyMaxX) dirtyMaxX = x;
            if (z < dirtyMinZ) dirtyMinZ = z; if (z > dirtyMaxZ) dirtyMaxZ = z;
        }

        public void BeginLazySupportColumns(Vector3 floorCenter, float floorY, float refZ, BloodGeometryProbe.FloorSpanProbe probe)
        {
            Array.Clear(colState, 0, Width);
            lazyCenter = floorCenter; lazyFloorY = floorY; lazyRefZ = refZ; lazyProbe = probe;
        }

        public void ClearLazySupportProbe() => lazyProbe = null;

        private bool EnsureColumnSupported(int ix)
        {
            byte st = colState[ix];
            if (st != 0) return st == 2;
            if (lazyProbe == null) { colState[ix] = 1; colMinZ[ix] = colMaxZ[ix] = 0f; return false; }
            float wx = lazyCenter.x + (ix + 0.5f - Width * 0.5f) * PixelBloodInk.Unit;
            if (lazyProbe(wx, lazyFloorY, lazyRefZ, out float minZ, out float maxZ) && maxZ - minZ >= PixelBloodInk.Unit)
            { colState[ix] = 2; colMinZ[ix] = minZ; colMaxZ[ix] = maxZ; return true; }
            colState[ix] = 1; colMinZ[ix] = colMaxZ[ix] = 0f; return false;
        }

        public void BuildSupportColumns(Vector3 floorCenter, float floorY, float refZ, BloodGeometryProbe.FloorSpanProbe probe)
        {
            BeginLazySupportColumns(floorCenter, floorY, refZ, probe);
            for (int ix = 0; ix < Width; ix++) EnsureColumnSupported(ix);
            lazyProbe = null;
        }

        public bool IsWorldPointSupported(Vector3 floorCenter, float wx, float wz)
        {
            int ix = Mathf.FloorToInt((wx - floorCenter.x) * PixelBloodInk.Ppu + Width * 0.5f);
            if ((uint)ix >= Width || !EnsureColumnSupported(ix)) return false;
            float halfU = PixelBloodInk.Unit * 0.5f;
            return wz - halfU >= colMinZ[ix] && wz + halfU <= colMaxZ[ix];
        }

        private void DepositFloorDrop(in BloodDepthBurst.Drop d, int ix, int iz, int arrival, bool isHit, byte encodedY = 0)
        {
            int weight = isHit ? (d.Radius <= 0.55f ? 52 : 84) : (d.Radius <= 0.58f ? 78 : 124);
            int maxAlpha = isHit ? 222 : 248;
            Deposit(ix, iz, weight, arrival, encodedY, maxAlpha);
            Impacts++;

            var horiz = new Vector2(d.Velocity.x, d.Velocity.z);
            float hMag = horiz.magnitude;
            if (!isHit && d.Radius > 0.56f && hMag > 0.5f)
            {
                var dir = horiz / hMag;
                int streak = d.Radius > 0.92f ? 4 : d.Radius > 0.72f ? 3 : 2;
                for (int s = 1; s <= streak; s++) Deposit(ix + Mathf.RoundToInt(dir.x * s), iz + Mathf.RoundToInt(dir.y * s), weight * 3 / 4, arrival, encodedY, maxAlpha);
                if (d.Radius > 0.72f)
                {
                    int px = Mathf.RoundToInt(-dir.y), pz = Mathf.RoundToInt(dir.x);
                    Deposit(ix + px, iz + pz, weight * 2 / 3, arrival, encodedY, maxAlpha);
                    if (d.Radius > 0.86f)
                    {
                        Deposit(ix - px, iz - pz, weight * 2 / 3, arrival, encodedY, maxAlpha);
                        Deposit(ix + Mathf.RoundToInt(dir.x) + px, iz + Mathf.RoundToInt(dir.y) + pz, weight / 2, arrival, encodedY, maxAlpha);
                    }
                }
            }
            else if (isHit && d.Radius > 0.76f && hMag > 0.8f)
            {
                var dir = horiz / hMag;
                Deposit(ix + Mathf.RoundToInt(dir.x), iz + Mathf.RoundToInt(dir.y), weight / 2, arrival, encodedY, 212);
            }
        }

        public void Paint(BloodDepthBurst burst, Vector3 floorCenter, bool isHit, float floorY = 0f, BloodGeometryProbe.FloorPointProbe exactPoint = null)
        {
            PaintUnifiedVolume(burst, floorCenter, isHit, floorY, floorY, floorY - 0.5f, 1.0f, burst != null ? burst.FlightDuration : 0.6f, exactPoint, null);
        }

        public void PaintUnifiedVolume(BloodDepthBurst burst, Vector3 floorCenter, bool isHit, float floorY, float renderFloorY, float boxMinY, float boxHeight,
            float flightDuration, BloodGeometryProbe.FloorPointProbe upperPoint, BloodGeometryProbe.FloorPointProbe lowerPoint)
        {
            if (HasDirtyCells)
            {
                int spanX = dirtyMaxX - dirtyMinX + 1;
                for (int z = dirtyMinZ; z <= dirtyMaxZ; z++)
                    Array.Clear(Cells, z * Width + dirtyMinX, spanX);
            }
            dirtyMinX = Width; dirtyMaxX = -1; dirtyMinZ = Depth; dirtyMaxZ = -1;
            Impacts = VisiblePixels = TrimmedPixels = 0;
            PaintedMinX = PaintedMinY = PaintedMinZ = float.PositiveInfinity;
            PaintedMaxX = PaintedMaxY = PaintedMaxZ = float.NegativeInfinity;
            if (burst == null) return;

            float dur = Mathf.Max(0.05f, flightDuration), halfW = Width * 0.5f, halfD = Depth * 0.5f;
            for (int i = 0; i < burst.ActiveCount; i++)
            {
                var d = burst.Drops[i];
                if (d.Outcome != BloodDropOutcome.Floor) continue;
                var p = d.At(d.End);
                int ix = Mathf.FloorToInt((p.x - floorCenter.x) * PixelBloodInk.Ppu + halfW);
                int iz = Mathf.FloorToInt((p.z - floorCenter.z) * PixelBloodInk.Ppu + halfD);
                if ((uint)ix >= Width || (uint)iz >= Depth) continue;
                float surfaceY = Mathf.Abs(p.y - floorY) <= 0.22f ? renderFloorY : p.y;
                DepositFloorDrop(in d, ix, iz, Mathf.Clamp(Mathf.CeilToInt(d.End / dur * 254f), 1, 254), isHit, EncodeHeightByte(surfaceY, boxMinY, boxHeight));
            }
            TrimUnifiedCells(floorCenter, floorY, renderFloorY, boxMinY, boxHeight, upperPoint, lowerPoint);
        }

        private void TrimUnifiedCells(Vector3 floorCenter, float floorY, float renderFloorY, float boxMinY, float boxHeight,
            BloodGeometryProbe.FloorPointProbe upperPoint, BloodGeometryProbe.FloorPointProbe lowerPoint)
        {
            if (!HasDirtyCells) return;
            float halfW = Width * 0.5f, halfD = Depth * 0.5f, halfU = PixelBloodInk.Unit * 0.5f;
            for (int iz = dirtyMinZ; iz <= dirtyMaxZ; iz++)
            {
                float wz = floorCenter.z + (iz + 0.5f - halfD) * PixelBloodInk.Unit;
                int row = iz * Width;
                for (int ix = dirtyMinX; ix <= dirtyMaxX; ix++)
                {
                    int idx = row + ix;
                    if (Cells[idx].a == 0) continue;
                    float wx = floorCenter.x + (ix + 0.5f - halfW) * PixelBloodInk.Unit;
                    float cellY = boxMinY + (Cells[idx].b / 255f) * boxHeight;
                    bool supported = IsUnifiedCellSupported(ix, wx, wz, cellY, floorY, renderFloorY, halfU, upperPoint, lowerPoint);
                    if (!supported) { Cells[idx] = default; TrimmedPixels++; continue; }
                    VisiblePixels++;
                    if (wx < PaintedMinX) PaintedMinX = wx; if (wx > PaintedMaxX) PaintedMaxX = wx;
                    if (cellY < PaintedMinY) PaintedMinY = cellY; if (cellY > PaintedMaxY) PaintedMaxY = cellY;
                    if (wz < PaintedMinZ) PaintedMinZ = wz; if (wz > PaintedMaxZ) PaintedMaxZ = wz;
                }
            }
        }

        private bool IsUnifiedCellSupported(int ix, float wx, float wz, float cellY, float floorY, float renderFloorY, float halfU,
            BloodGeometryProbe.FloorPointProbe upperPoint, BloodGeometryProbe.FloorPointProbe lowerPoint)
        {
            if (Mathf.Abs(cellY - renderFloorY) <= 0.26f)
                return EnsureColumnSupported(ix) && wz - halfU >= colMinZ[ix] && wz + halfU <= colMaxZ[ix] && (upperPoint == null || upperPoint(wx, floorY, wz));
            return lowerPoint == null || lowerPoint(wx, cellY, wz);
        }
    }
}
