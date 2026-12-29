using System;

namespace ZeroEngine.Animation.Core
{
    /// <summary>纯 C# 四向/八向朝向解析器（带滞回防抖，零引擎依赖）。</summary>
    public static class AnimDirectionResolver
    {
        private const double Epsilon = 1e-6d;
        private const double OctantStepRad = Math.PI / 4d;
        private const double HalfOctantRad = Math.PI / 8d;

        /// <summary>将屏幕/相机投影平面向量 (right, forward) 映射为四向（North/East/South/West，单位归一化滞回）。</summary>
        public static AnimDirection8 ResolveFour(
            double x,
            double y,
            AnimDirection8 previous,
            double tieBand = 0.08d,
            AnimFourDirectionTieBreak tieBreak = AnimFourDirectionTieBreak.Vertical)
        {
            if (!IsFinite(x) || !IsFinite(y))
            {
                return ToNearestCardinal(previous);
            }

            double sqrLen = x * x + y * y;
            if (sqrLen <= Epsilon)
            {
                return ToNearestCardinal(previous);
            }

            double invLen = 1d / Math.Sqrt(sqrLen);
            double nx = x * invLen;
            double ny = y * invLen;
            double absX = Math.Abs(nx);
            double absY = Math.Abs(ny);
            double band = Math.Max(0d, tieBand);
            double diff = absX - absY;

            if (Math.Abs(diff) <= band)
            {
                if (previous == AnimDirection8.East || previous == AnimDirection8.West)
                {
                    if (nx > 0d) return AnimDirection8.East;
                    if (nx < 0d) return AnimDirection8.West;
                    return previous;
                }

                if (previous == AnimDirection8.North || previous == AnimDirection8.South)
                {
                    if (ny > 0d) return AnimDirection8.North;
                    if (ny < 0d) return AnimDirection8.South;
                    return previous;
                }

                return tieBreak == AnimFourDirectionTieBreak.Horizontal
                    ? (nx >= 0d ? AnimDirection8.East : AnimDirection8.West)
                    : (ny >= 0d ? AnimDirection8.North : AnimDirection8.South);
            }

            if (absX > absY)
            {
                return nx >= 0d ? AnimDirection8.East : AnimDirection8.West;
            }

            return ny >= 0d ? AnimDirection8.North : AnimDirection8.South;
        }

        /// <summary>将投影平面向量 (right, forward) 映射为八向。</summary>
        public static AnimDirection8 ResolveEight(double x, double y, AnimDirection8 previous)
        {
            if (!IsFinite(x) || !IsFinite(y) || (x * x + y * y) <= Epsilon)
            {
                return previous;
            }

            // 以 +Y(North) 为 0 弧度顺时针划分 8 扇区。
            double angle = Math.Atan2(x, y);
            if (angle < 0d)
            {
                angle += Math.PI * 2d;
            }

            int sector = (int)Math.Floor((angle + HalfOctantRad) / OctantStepRad) & 7;
            return (AnimDirection8)sector;
        }

        public static AnimDirection8 ToNearestCardinal(AnimDirection8 direction)
        {
            switch (direction)
            {
                case AnimDirection8.North:
                case AnimDirection8.NorthEast:
                    return AnimDirection8.North;
                case AnimDirection8.East:
                case AnimDirection8.SouthEast:
                    return AnimDirection8.East;
                case AnimDirection8.South:
                case AnimDirection8.SouthWest:
                    return AnimDirection8.South;
                case AnimDirection8.West:
                case AnimDirection8.NorthWest:
                    return AnimDirection8.West;
                default:
                    return AnimDirection8.South;
            }
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
