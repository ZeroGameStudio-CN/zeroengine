using System;
using System.Security.Cryptography;

namespace ZeroEngine.Console.Security
{
    /// <summary>
    /// Pure-managed RFC 8032 Ed25519 signature verifier with zero Unity or native dependencies.
    /// Deterministic across Windows/macOS/Linux/Android/iOS IL2CPP and portable .NET Standard 2.1.
    /// </summary>
    public static class Ed25519Verifier
    {
        public const int PublicKeyLength = 32;
        public const int SignatureLength = 64;

        // Prime p = 2^255 - 19 in little-endian bytes for strict canonical y < p check.
        private static readonly byte[] PrimeP =
        {
            0xed, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
            0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
            0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
            0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0x7f
        };

        // Group order L = 2^252 + 27742317777372353535851937790883648493 (little-endian).
        private static readonly byte[] OrderL =
        {
            0xed, 0xd3, 0xf5, 0x5c, 0x1a, 0x63, 0x12, 0x58,
            0xd6, 0x9c, 0xf7, 0xa2, 0xde, 0xf9, 0xde, 0x14,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10
        };

        private static readonly long[] Gf0 = NewGf();
        private static readonly long[] Gf1 = { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

        // d = -121665 / 121666 mod p
        private static readonly long[] D =
        {
            0x78a3, 0x1359, 0x4dca, 0x75eb, 0xd8ab, 0x4141, 0x0a4d, 0x0070,
            0xe898, 0x7779, 0x4079, 0x8cc7, 0xfe73, 0x2b6f, 0x6cee, 0x5203
        };

        // 2 * d mod p
        private static readonly long[] D2 =
        {
            0xf159, 0x26b2, 0x9b94, 0xebd6, 0xb156, 0x8283, 0x149a, 0x00e0,
            0xd130, 0xeef3, 0x80f2, 0x198e, 0xfce7, 0x56df, 0xd9dc, 0x2406
        };

        // Base point B = (Bx, By)
        private static readonly long[] Bx =
        {
            0xd51a, 0x8f25, 0x2d60, 0xc956, 0xa7b2, 0x9525, 0xc760, 0x692c,
            0xdc5c, 0xfdd6, 0xe231, 0xc0a4, 0x53fe, 0xcd6e, 0x36d3, 0x2169
        };

        private static readonly long[] By =
        {
            0x6658, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666,
            0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666, 0x6666
        };

        // sqrt(-1) mod p = 2^((p - 1) / 4) mod p
        private static readonly long[] SqrtM1 =
        {
            0xa0b0, 0x4a0e, 0x1b27, 0xc4ee, 0xe478, 0xad2f, 0x1806, 0x2f43,
            0xd7a7, 0x3dfb, 0x0099, 0x2b4d, 0xdf0b, 0x4fc1, 0x2480, 0x2b83
        };

        public static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
        {
            if (publicKey == null || message == null || signature == null)
                return false;
            return Verify(publicKey.AsSpan(), message.AsSpan(), signature.AsSpan());
        }

        public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
        {
            if (publicKey.Length != PublicKeyLength || signature.Length != SignatureLength)
                return false;

            ReadOnlySpan<byte> rEncoded = signature.Slice(0, 32);
            ReadOnlySpan<byte> sEncoded = signature.Slice(32, 32);

            // RFC 8032 §5.1.7: S must be strictly less than L (canonical scalar).
            if (!IsLessThanLittleEndian(sEncoded, OrderL))
                return false;

            if (!TryDecodePoint(publicKey, out var pointA))
                return false;

            if (!TryDecodePoint(rEncoded, out var pointR))
                return false;

            // h = SHA-512(R || A || M), k = h mod L
            byte[] hashInput = new byte[64 + message.Length];
            rEncoded.CopyTo(hashInput.AsSpan(0, 32));
            publicKey.CopyTo(hashInput.AsSpan(32, 32));
            message.CopyTo(hashInput.AsSpan(64));

            byte[] hash;
            using (var sha512 = SHA512.Create())
            {
                hash = sha512.ComputeHash(hashInput);
            }

            byte[] kScalar = ReduceModL(hash);

            // Base point B in extended coordinates (Bx, By, 1, Bx * By)
            var baseB = NewPoint();
            Copy(baseB.X, Bx);
            Copy(baseB.Y, By);
            Copy(baseB.Z, Gf1);
            Mul(baseB.T, Bx, By);

            // Check [S]B == R + [k]A
            var sb = ScalarMult(baseB, sEncoded);
            var ka = ScalarMult(pointA, kScalar);
            var rPlusKa = PointAdd(pointR, ka);

            return PointsEqual(sb, rPlusKa);
        }

        private readonly struct ExtendedPoint
        {
            public readonly long[] X;
            public readonly long[] Y;
            public readonly long[] Z;
            public readonly long[] T;

            public ExtendedPoint(long[] x, long[] y, long[] z, long[] t)
            {
                X = x;
                Y = y;
                Z = z;
                T = t;
            }
        }

        private static ExtendedPoint NewPoint() => new ExtendedPoint(NewGf(), NewGf(), NewGf(), NewGf());

        private static ExtendedPoint NeutralPoint()
        {
            var p = NewPoint();
            Copy(p.Y, Gf1);
            Copy(p.Z, Gf1);
            return p;
        }

        private static long[] NewGf() => new long[16];

        private static void Copy(long[] dst, long[] src)
        {
            for (int i = 0; i < 16; i++) dst[i] = src[i];
        }

        private static void Add(long[] o, long[] a, long[] b)
        {
            for (int i = 0; i < 16; i++) o[i] = a[i] + b[i];
        }

        private static void Sub(long[] o, long[] a, long[] b)
        {
            for (int i = 0; i < 16; i++) o[i] = a[i] - b[i];
        }

        private static void Carry25519(long[] o)
        {
            for (int i = 0; i < 16; i++)
            {
                o[i] += 1L << 16;
                long c = o[i] >> 16;
                if (i < 15) o[i + 1] += c - 1;
                else o[0] += 38 * (c - 1);
                o[i] -= c << 16;
            }
        }

        private static void Mul(long[] o, long[] a, long[] b)
        {
            long[] t = new long[31];
            for (int i = 0; i < 16; i++)
            {
                long ai = a[i];
                for (int j = 0; j < 16; j++)
                    t[i + j] += ai * b[j];
            }
            for (int i = 0; i < 15; i++)
                t[i] += 38 * t[i + 16];
            for (int i = 0; i < 16; i++)
                o[i] = t[i];
            Carry25519(o);
            Carry25519(o);
        }

        private static void Sqr(long[] o, long[] a) => Mul(o, a, a);

        private static void Pow2523(long[] o, long[] i)
        {
            long[] c = NewGf();
            Copy(c, i);
            for (int a = 250; a >= 0; a--)
            {
                Sqr(c, c);
                if (a != 1)
                    Mul(c, c, i);
            }
            Copy(o, c);
        }

        private static void Select25519(long[] p, long[] q, int b)
        {
            long mask = ~(b - 1);
            for (int i = 0; i < 16; i++)
            {
                long t = mask & (p[i] ^ q[i]);
                p[i] ^= t;
                q[i] ^= t;
            }
        }

        private static void Pack25519(byte[] o, long[] n)
        {
            long[] t = NewGf();
            long[] m = NewGf();
            Copy(t, n);
            Carry25519(t);
            Carry25519(t);
            Carry25519(t);

            for (int j = 0; j < 2; j++)
            {
                m[0] = t[0] - 0xffed;
                for (int i = 1; i < 15; i++)
                {
                    m[i] = t[i] - 0xffff - ((m[i - 1] >> 16) & 1);
                    m[i - 1] &= 0xffff;
                }
                m[15] = t[15] - 0x7fff - ((m[14] >> 16) & 1);
                int b = (int)((m[15] >> 16) & 1);
                m[14] &= 0xffff;
                Select25519(t, m, 1 - b);
            }

            for (int i = 0; i < 16; i++)
            {
                o[2 * i] = (byte)(t[i] & 0xff);
                o[2 * i + 1] = (byte)(t[i] >> 8);
            }
        }

        private static void Unpack25519(long[] o, ReadOnlySpan<byte> n)
        {
            for (int i = 0; i < 16; i++)
                o[i] = n[2 * i] + ((long)n[2 * i + 1] << 8);
            o[15] &= 0x7fff;
        }

        private static bool FieldEquals(long[] a, long[] b)
        {
            byte[] ba = new byte[32];
            byte[] bb = new byte[32];
            Pack25519(ba, a);
            Pack25519(bb, b);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= ba[i] ^ bb[i];
            return diff == 0;
        }

        private static bool IsFieldZero(long[] a)
        {
            byte[] ba = new byte[32];
            Pack25519(ba, a);
            int acc = 0;
            for (int i = 0; i < 32; i++) acc |= ba[i];
            return acc == 0;
        }

        private static int FieldParity(long[] a)
        {
            byte[] ba = new byte[32];
            Pack25519(ba, a);
            return ba[0] & 1;
        }

        private static bool TryDecodePoint(ReadOnlySpan<byte> encoded, out ExtendedPoint point)
        {
            point = default;
            if (encoded.Length != 32)
                return false;

            int sign = (encoded[31] >> 7) & 1;

            // Strict RFC 8032 canonical y < p check (masking top sign bit).
            byte[] yBytes = new byte[32];
            encoded.CopyTo(yBytes);
            yBytes[31] &= 0x7f;
            if (!IsLessThanLittleEndian(yBytes, PrimeP))
                return false;

            long[] y = NewGf();
            Unpack25519(y, yBytes);

            long[] y2 = NewGf();
            Sqr(y2, y);

            long[] u = NewGf();
            Sub(u, y2, Gf1); // u = y^2 - 1

            long[] v = NewGf();
            Mul(v, y2, D);
            Add(v, v, Gf1); // v = d * y^2 + 1

            // x = u * v^3 * (u * v^7)^((p - 5) / 8)
            long[] v2 = NewGf();
            long[] v3 = NewGf();
            long[] v6 = NewGf();
            long[] v7 = NewGf();
            Sqr(v2, v);
            Mul(v3, v2, v);
            Sqr(v6, v3);
            Mul(v7, v6, v);

            long[] uv7 = NewGf();
            Mul(uv7, u, v7);

            long[] pow = NewGf();
            Pow2523(pow, uv7);

            long[] uv3 = NewGf();
            Mul(uv3, u, v3);

            long[] x = NewGf();
            Mul(x, uv3, pow);

            // Check v * x^2 == u or v * x^2 == -u
            long[] x2 = NewGf();
            long[] vx2 = NewGf();
            Sqr(x2, x);
            Mul(vx2, v, x2);

            if (!FieldEquals(vx2, u))
            {
                long[] negU = NewGf();
                Sub(negU, Gf0, u);
                if (!FieldEquals(vx2, negU))
                    return false;
                Mul(x, x, SqrtM1);
            }

            // RFC 8032 §5.1.3: x == 0 with sign == 1 is non-canonical and must fail.
            if (IsFieldZero(x) && sign == 1)
                return false;

            if (FieldParity(x) != sign)
                Sub(x, Gf0, x);

            long[] z = NewGf();
            Copy(z, Gf1);
            long[] t = NewGf();
            Mul(t, x, y);

            point = new ExtendedPoint(x, y, z, t);
            return true;
        }

        // Complete unified twisted Edwards addition for a = -1 in extended coordinates (X, Y, Z, T).
        private static ExtendedPoint PointAdd(ExtendedPoint p, ExtendedPoint q)
        {
            long[] a = NewGf(), b = NewGf(), c = NewGf(), d = NewGf();
            long[] e = NewGf(), f = NewGf(), g = NewGf(), h = NewGf();
            long[] t0 = NewGf(), t1 = NewGf();

            Sub(t0, p.Y, p.X);
            Sub(t1, q.Y, q.X);
            Mul(a, t0, t1); // A = (Y1 - X1)(Y2 - X2)

            Add(t0, p.Y, p.X);
            Add(t1, q.Y, q.X);
            Mul(b, t0, t1); // B = (Y1 + X1)(Y2 + X2)

            Mul(t0, p.T, q.T);
            Mul(c, t0, D2); // C = T1 * 2d * T2

            Mul(t0, p.Z, q.Z);
            Add(d, t0, t0); // D = 2 * Z1 * Z2

            Sub(e, b, a);
            Sub(f, d, c);
            Add(g, d, c);
            Add(h, b, a);

            long[] rx = NewGf(), ry = NewGf(), rz = NewGf(), rt = NewGf();
            Mul(rx, e, f);
            Mul(ry, g, h);
            Mul(rz, f, g);
            Mul(rt, e, h);

            return new ExtendedPoint(rx, ry, rz, rt);
        }

        private static ExtendedPoint ScalarMult(ExtendedPoint p, ReadOnlySpan<byte> scalar)
        {
            var result = NeutralPoint();
            var addend = p;

            for (int byteIndex = 0; byteIndex < 32; byteIndex++)
            {
                byte value = scalar[byteIndex];
                for (int bit = 0; bit < 8; bit++)
                {
                    if (((value >> bit) & 1) != 0)
                        result = PointAdd(result, addend);
                    addend = PointAdd(addend, addend);
                }
            }

            return result;
        }

        private static bool PointsEqual(ExtendedPoint p, ExtendedPoint q)
        {
            long[] lhsX = NewGf(), rhsX = NewGf();
            long[] lhsY = NewGf(), rhsY = NewGf();
            Mul(lhsX, p.X, q.Z);
            Mul(rhsX, q.X, p.Z);
            Mul(lhsY, p.Y, q.Z);
            Mul(rhsY, q.Y, p.Z);
            return FieldEquals(lhsX, rhsX) && FieldEquals(lhsY, rhsY);
        }

        private static bool IsLessThanLittleEndian(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
        {
            for (int i = 31; i >= 0; i--)
            {
                if (a[i] != b[i])
                    return a[i] < b[i];
            }
            return false;
        }

        // Reduces 64-byte little-endian hash modulo L (TweetNaCl modL).
        private static byte[] ReduceModL(byte[] hash)
        {
            long[] x = new long[64];
            for (int i = 0; i < 64; i++) x[i] = hash[i];

            for (int i = 63; i >= 32; i--)
            {
                long carry = 0;
                int j;
                for (j = i - 32; j < i - 12; j++)
                {
                    x[j] += carry - 16 * x[i] * OrderL[j - (i - 32)];
                    carry = (x[j] + 128) >> 8;
                    x[j] -= carry << 8;
                }
                x[j] += carry;
                x[i] = 0;
            }

            long carryFinal = 0;
            for (int j = 0; j < 32; j++)
            {
                x[j] += carryFinal - (x[31] >> 4) * OrderL[j];
                carryFinal = x[j] >> 8;
                x[j] &= 255;
            }

            for (int j = 0; j < 32; j++)
                x[j] -= carryFinal * OrderL[j];

            byte[] r = new byte[32];
            for (int i = 0; i < 32; i++)
            {
                x[i + 1] += x[i] >> 8;
                r[i] = (byte)(x[i] & 255);
            }

            return r;
        }
    }
}
