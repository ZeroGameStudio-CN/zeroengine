using System;
using System.Globalization;

namespace ZeroEngine.Multiplayer.Presentation
{
    public enum SeatSymbolShape : byte
    {
        Circle = 0,
        Triangle = 1,
        Square = 2,
        Diamond = 3,
        Pentagon = 4,
        Hexagon = 5,
        Star = 6,
        Cross = 7
    }

    /// <summary>
    /// Engine-free RGBA32 color value for pure-C# presentation models and tests.
    /// </summary>
    public readonly struct SeatColorRgba : IEquatable<SeatColorRgba>
    {
        public SeatColorRgba(byte r, byte g, byte b, byte a = 255)
        {
            R = r;
            G = g;
            B = b;
            A = a;
        }

        public byte R { get; }
        public byte G { get; }
        public byte B { get; }
        public byte A { get; }

        public float FloatR => R / 255f;
        public float FloatG => G / 255f;
        public float FloatB => B / 255f;
        public float FloatA => A / 255f;

        public string ToHexRgb()
        {
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", R, G, B);
        }

        public bool Equals(SeatColorRgba other)
        {
            return R == other.R && G == other.G && B == other.B && A == other.A;
        }

        public override bool Equals(object obj)
        {
            return obj is SeatColorRgba other && Equals(other);
        }

        public override int GetHashCode()
        {
            return (R << 24) | (G << 16) | (B << 8) | A;
        }

        public override string ToString()
        {
            return ToHexRgb();
        }

        public static bool operator ==(SeatColorRgba left, SeatColorRgba right) => left.Equals(right);
        public static bool operator !=(SeatColorRgba left, SeatColorRgba right) => !left.Equals(right);
    }

    public readonly struct SeatVisualStyle : IEquatable<SeatVisualStyle>
    {
        public SeatVisualStyle(
            int seatIndex,
            SeatColorRgba primaryColor,
            SeatColorRgba accentColor,
            SeatSymbolShape shape,
            string shortBadge,
            string symbolGlyph)
        {
            SeatIndex = seatIndex;
            PrimaryColor = primaryColor;
            AccentColor = accentColor;
            Shape = shape;
            ShortBadge = shortBadge ?? string.Empty;
            SymbolGlyph = symbolGlyph ?? string.Empty;
        }

        public int SeatIndex { get; }
        public SeatColorRgba PrimaryColor { get; }
        public SeatColorRgba AccentColor { get; }
        public SeatSymbolShape Shape { get; }
        public string ShortBadge { get; }
        public string SymbolGlyph { get; }

        public bool Equals(SeatVisualStyle other)
        {
            return SeatIndex == other.SeatIndex &&
                   PrimaryColor == other.PrimaryColor &&
                   AccentColor == other.AccentColor &&
                   Shape == other.Shape &&
                   string.Equals(ShortBadge, other.ShortBadge, StringComparison.Ordinal) &&
                   string.Equals(SymbolGlyph, other.SymbolGlyph, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is SeatVisualStyle other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                SeatIndex,
                PrimaryColor,
                AccentColor,
                (int)Shape,
                StringComparer.Ordinal.GetHashCode(ShortBadge),
                StringComparer.Ordinal.GetHashCode(SymbolGlyph));
        }

        public static bool operator ==(SeatVisualStyle left, SeatVisualStyle right) => left.Equals(right);
        public static bool operator !=(SeatVisualStyle left, SeatVisualStyle right) => !left.Equals(right);
    }

    /// <summary>
    /// Deterministic 32-seat visual palette pairing high-contrast colors with non-color seat badges
    /// (P1..P32) and geometric shape markers for colorblind accessibility.
    /// </summary>
    public static class SeatVisualPalette
    {
        public const int MaxSupportedSeats = 32;

        private static readonly SeatColorRgba FallbackColor = new SeatColorRgba(160, 168, 178, 255);
        private static readonly SeatColorRgba FallbackAccent = new SeatColorRgba(224, 230, 236, 255);

        private static readonly string[] ShapeGlyphs =
        {
            "O", "^", "[]", "<>", "P", "H", "*", "+"
        };

        // 32 distinct RGB values (first 8 Okabe-Ito-inspired colorblind-conscious primaries,
        // remaining 24 stepped across well-separated hue/luminance rings).
        private static readonly SeatColorRgba[] PrimaryColors =
        {
            new SeatColorRgba(0x2D, 0x9C, 0xDB), // 0  Sky Blue
            new SeatColorRgba(0xE6, 0x7E, 0x22), // 1  Vivid Orange
            new SeatColorRgba(0x2E, 0xCC, 0x71), // 2  Emerald
            new SeatColorRgba(0xF1, 0xC4, 0x0F), // 3  Gold Yellow
            new SeatColorRgba(0x9B, 0x59, 0xB6), // 4  Amethyst Purple
            new SeatColorRgba(0xE7, 0x4C, 0x3C), // 5  Vermilion Red
            new SeatColorRgba(0x1A, 0xBC, 0x9C), // 6  Turquoise
            new SeatColorRgba(0xEC, 0x64, 0xA8), // 7  Rose Pink

            new SeatColorRgba(0x3B, 0x82, 0xF6), // 8  Royal Blue
            new SeatColorRgba(0xF9, 0x73, 0x16), // 9  Tangerine
            new SeatColorRgba(0x84, 0xCC, 0x16), // 10 Lime
            new SeatColorRgba(0x06, 0xB6, 0xD4), // 11 Cyan
            new SeatColorRgba(0xA8, 0x55, 0xF7), // 12 Violet
            new SeatColorRgba(0xF4, 0x3F, 0x5E), // 13 Crimson
            new SeatColorRgba(0xEA, 0xB3, 0x08), // 14 Amber
            new SeatColorRgba(0x10, 0xB9, 0x81), // 15 Mint

            new SeatColorRgba(0x60, 0xA5, 0xFA), // 16 Cornflower
            new SeatColorRgba(0xFB, 0x92, 0x3C), // 17 Apricot
            new SeatColorRgba(0x4A, 0xDE, 0x80), // 18 Spring Green
            new SeatColorRgba(0xFD, 0xE0, 0x47), // 19 Lemon
            new SeatColorRgba(0xC0, 0x84, 0xFC), // 20 Lavender
            new SeatColorRgba(0xFB, 0x71, 0x85), // 21 Coral
            new SeatColorRgba(0x2D, 0xD4, 0xBF), // 22 Seafoam
            new SeatColorRgba(0xF4, 0x72, 0xB6), // 23 Flamingo

            new SeatColorRgba(0x1D, 0x4E, 0xD8), // 24 Cobalt
            new SeatColorRgba(0xC2, 0x41, 0x0C), // 25 Rust
            new SeatColorRgba(0x15, 0x80, 0x3D), // 26 Forest
            new SeatColorRgba(0xCA, 0x8A, 0x04), // 27 Ochre
            new SeatColorRgba(0x7E, 0x22, 0xCE), // 28 Plum
            new SeatColorRgba(0xBE, 0x12, 0x3C), // 29 Ruby
            new SeatColorRgba(0x0F, 0x76, 0x6E), // 30 Teal
            new SeatColorRgba(0xBE, 0x18, 0x5D), // 31 Magenta
        };

        public static SeatVisualStyle GetStyle(int seatIndex)
        {
            if (seatIndex < 0)
            {
                return new SeatVisualStyle(
                    seatIndex,
                    FallbackColor,
                    FallbackAccent,
                    SeatSymbolShape.Circle,
                    "?",
                    ShapeGlyphs[0]);
            }

            int paletteIndex = seatIndex % MaxSupportedSeats;
            SeatColorRgba primary = PrimaryColors[paletteIndex];
            SeatColorRgba accent = Lighten(primary, 0.35f);
            SeatSymbolShape shape = (SeatSymbolShape)(paletteIndex % 8);
            string badge = "P" + (seatIndex + 1).ToString(CultureInfo.InvariantCulture);
            return new SeatVisualStyle(
                seatIndex,
                primary,
                accent,
                shape,
                badge,
                ShapeGlyphs[(int)shape]);
        }

        private static SeatColorRgba Lighten(SeatColorRgba color, float amount)
        {
            byte r = (byte)Math.Min(255, (int)Math.Round(color.R + (255 - color.R) * amount));
            byte g = (byte)Math.Min(255, (int)Math.Round(color.G + (255 - color.G) * amount));
            byte b = (byte)Math.Min(255, (int)Math.Round(color.B + (255 - color.B) * amount));
            return new SeatColorRgba(r, g, b, color.A);
        }
    }
}
