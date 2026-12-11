using System.Reflection;

namespace OverFieldOffline.Core;

/// <summary>
/// The colour palette of a random colourant (DyeStuff NewDyeType 0, item 401), as the client draws it
/// (UIFashionSystem.GetRandomColors → SwirlNoiseGenHelperFixed.CalcColor, no iFix patch).
///   * OutfitColorantSelectRsp.param: pictureId + 64 values = 16 swirls (cx, cy, strength, radius), each value × 2^32 as Q32.32.
///   * The palette has N = 5 colours (ClientConstConfigAsset+0x188): uv = ((i+1)/(N+1), uvy) in float, × 2^32.
///   * uv is swirled 16 times (helper defaults: rotate 5.0, radius 0.5), wrapped to [0,1), and picks a pixel of
///     Resources swirlnoisetexture/{pictureId} (2 = 94×428 RGB24, resources.assets pathID 209); each channel
///     becomes c^(1.5 − 1.3·clamp01(uvy)).
///   * The math is FixedMath.NET's Fix64 (Inutan.Fix64): saturating + − ×, rounded ÷, LUT sine (205887 entries).
/// Checked against the recording (2026-12-03): the official params, uvy 0.685 → palette[2] = (13, 254, 146), the
/// colour the live server gave for a roll with addRateColorIndex 2 (row 2 of the client's list is palette[1]: the roll
/// was not the chosen swatch; see Extras.Dye).
/// </summary>
public static class DyeSwirl
{
    public const int PaletteSize = 5;
    public const int PictureId = 2;

    /// <summary>The params the live server sent for colourant 401 (the same values each time it was chosen).</summary>
    public static readonly double[] OfficialParams =
    {
        0.05, 0.54, 0.6, 0.71, 0.48, 0.59, 0.71, 0.76, 0.18, 0.14, -0.36, 0.84, 0.25, 0.78, -0.77, 0.76,
        0.29, 0.95, 0.62, 0.64, 0.37, 0.35, 0.23, 0.74, 0.67, 0.37, -0.45, 0.1, 0.95, 0.13, -0.19, 0.07,
        0.96, 0.54, 0.96, 0.44, 0.57, 0.77, 0.97, 0.94, 0.03, 0.26, -0.82, 0.15, 0.38, 0.92, -0.67, 0.8,
        0.19, 0.83, -0.37, 0.72, 0.04, 0.69, 0.7, 0.16, 0.93, 0.91, 0.33, 0.01, 0.73, 0.94, -0.38, 0.29,
    };

    public const int ParamCount = 64;

    /// <summary>
    /// New swirl values (ランダム染色剤のリセット), in the ranges of the live server's values: centre x / y 0..1,
    /// strength −1..1 (the sign turns the swirl), radius 0.01..1 (never 0: the client divides by it). Two decimals as the live ones.
    /// </summary>
    public static double[] RandomParams(Random r)
    {
        var v = new double[ParamCount];
        for (int i = 0; i < 16; i++)
        {
            v[4 * i] = r.Next(0, 101) / 100.0;
            v[4 * i + 1] = r.Next(0, 101) / 100.0;
            v[4 * i + 2] = r.Next(-100, 101) / 100.0;
            v[4 * i + 3] = r.Next(1, 101) / 100.0;
        }
        return v;
    }

    const int W = 94, H = 428;
    static readonly Lazy<byte[]> Tex = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("swirlnoise2.rgb")
                      ?? throw new InvalidDataException("swirlnoise2.rgb missing");
        var b = new byte[W * H * 3];
        s.ReadExactly(b);
        return b;
    });

    /// <summary>The N colours the client shows for these params and uvy (RGB 0..255).</summary>
    static readonly Lazy<Dictionary<int, global::Protocol.DyeDataConfigure>> Stuff = new(() =>
        GameData.LoadTable<global::Protocol.AllDyeStuffDatas>("DyeStuff").DyeData.Datas.ToDictionary(x => x.ID));

    /// <summary>The fixed colour of a colourant (NewDyeType 1, e.g. 402 white), null for a random one (401).</summary>
    public static (uint R, uint G, uint B)? FixedColor(uint item) =>
        Stuff.Value.TryGetValue((int)item, out var d) && d.NewDyeType == 1 ? ((uint)d.ColorR, (uint)d.ColorG, (uint)d.ColorB) : null;

    public static List<(uint R, uint G, uint B)> Palette(IReadOnlyList<double> prm, float uvy, int n = PaletteSize)
    {
        var sw = new long[16, 4];
        for (int i = 0; i < 16; i++)
            for (int k = 0; k < 4; k++)
                sw[i, k] = (long)(prm[4 * i + k] * 4294967296.0);
        long yraw = (long)(uvy * 4294967296f);
        var list = new List<(uint, uint, uint)>();
        for (int i = 0; i < n; i++)
        {
            float x = (float)(i + 1) / ((float)n + 1f);
            long xraw = (long)(x * 4294967296f);
            list.Add(CalcColor(xraw, yraw, sw));
        }
        return list;
    }

    static (uint, uint, uint) CalcColor(long ux, long uy, long[,] sw)
    {
        var (sx, sy) = (ux, uy);
        for (int i = 0; i < 16; i++)
        {
            long f2 = sw[i, 2];
            long strength = F.Mul(5L << 32, f2 == long.MinValue ? long.MaxValue : Math.Abs(f2));
            long radius = F.Mul(0x80000000L, sw[i, 3]);
            (sx, sy) = Swirl(sx, sy, sw[i, 0], sw[i, 1], strength, radius, Math.Sign(f2));
        }
        long px = (F.Mul(Repeat(sx), (long)W << 32) & ~0xffffffffL) >> 32;
        long py = F.Mul(Repeat(sy), (long)H << 32) >> 32;
        px = Math.Clamp(px, 0, W - 1); py = Math.Clamp(py, 0, H - 1);
        var t = Tex.Value; int o = (int)(py * W + px) * 3;
        float k = (float)uy * 2.3283064e-10f;
        k = k < 0f ? 0f : k > 1f ? 1f : k;
        float ex = k * -1.3f + 1.5f;
        uint Ch(byte c) => (uint)MathF.Round(Math.Clamp(MathF.Pow(c / 255f, ex), 0f, 1f) * 255f);
        return (Ch(t[o]), Ch(t[o + 1]), Ch(t[o + 2]));
    }

    static long Repeat(long v)
    {
        long f = F.Sub(v, v & ~0xffffffffL);
        return f < 0 ? F.Add(f, F.One) : f;
    }

    static (long, long) Swirl(long ux, long uy, long cx, long cy, long strength, long radius, int sign)
    {
        long dx = F.Sub(ux, cx), dy = F.Sub(uy, cy);
        long dist = F.Sqrt(F.Add(F.Mul(dx, dx), F.Mul(dy, dy)));
        long e = F.Pow(F.E, F.Div(F.Neg(dist), radius));
        long theta = F.Mul(strength, e);
        long t = F.Div(Math.Min(dist, radius), radius);
        long a = F.Add(F.Mul(F.Neg(theta), t), theta);
        long ang = F.Mul(a, (long)sign << 32);
        long cos = F.Sin(ang + (ang > 0 ? unchecked((long)0xfffffffb49a0e034UL) : F.PiOver2));
        long sin = F.Sin(ang);
        long rx = F.Add(F.Mul(cos, dx), F.Mul(F.Neg(sin), dy));
        long ry = F.Add(F.Mul(sin, dx), F.Mul(cos, dy));
        return (F.Add(rx, cx), F.Add(ry, cy));
    }

    /// <summary>Q32.32 fixed point as Inutan.Fix64 (= FixedMath.NET) computes it.</summary>
    static class F
    {
        public const long One = 1L << 32, E = 0x2b7e15162, Pi = 0x3243f6a88, PiTimes2 = 0x6487ed511, PiOver2 = 0x1921fb544;
        const long Ln2 = 0xb17217f7, Log2Max = 31L << 32, Log2Min = -(32L << 32), LargePi = 0x6487ed5110b4611a;
        static readonly int LutSize = (int)(PiOver2 >> 15);
        static readonly long[] SinLut;
        static readonly long LutInterval;

        static F()
        {
            SinLut = new long[LutSize];
            for (int i = 0; i < LutSize; i++)
                SinLut[i] = (long)(Math.Sin(i * Math.PI * 0.5 / (LutSize - 1)) * 4294967296.0);
            LutInterval = Div((long)(LutSize - 1) << 32, PiOver2);
        }

        public static long Add(long a, long b)
        {
            long s = unchecked(a + b);
            if (((~(a ^ b) & (a ^ s)) & long.MinValue) != 0) s = a > 0 ? long.MaxValue : long.MinValue;
            return s;
        }
        public static long Sub(long a, long b)
        {
            long d = unchecked(a - b);
            if ((((a ^ b) & (a ^ d)) & long.MinValue) != 0) d = a < 0 ? long.MinValue : long.MaxValue;
            return d;
        }
        public static long Neg(long a) => a == long.MinValue ? long.MaxValue : -a;
        public static long Mul(long a, long b)
        {
            Int128 r = ((Int128)a * b) >> 32;
            return r > long.MaxValue ? long.MaxValue : r < long.MinValue ? long.MinValue : (long)r;
        }
        public static long Div(long x, long y)
        {
            if (y == 0) throw new DivideByZeroException();
            UInt128 ax = x < 0 ? (UInt128)(ulong)(-(Int128)x) : (ulong)x, ay = y < 0 ? (UInt128)(ulong)(-(Int128)y) : (ulong)y;
            UInt128 q = ((ax << 33) / ay + 1) >> 1;
            bool neg = (x ^ y) < 0;
            if (q > long.MaxValue) return neg ? long.MinValue : long.MaxValue;
            return neg ? -(long)q : (long)q;
        }
        public static long Sqrt(long x)
        {
            if (x < 0) throw new ArgumentOutOfRangeException(nameof(x));
            ulong num = (ulong)x, result = 0, bit = 1UL << 62;
            while (bit > num) bit >>= 2;
            for (int i = 0; i < 2; i++)
            {
                while (bit != 0)
                {
                    if (num >= result + bit) { num -= result + bit; result = (result >> 1) + bit; }
                    else result >>= 1;
                    bit >>= 2;
                }
                if (i == 0)
                {
                    if (num > (1UL << 32) - 1) { num -= result; num = (num << 32) - 0x80000000UL; result = (result << 32) + 0x80000000UL; }
                    else { num <<= 32; result <<= 32; }
                    bit = 1UL << 30;
                }
            }
            if (num > result) result++;
            return (long)result;
        }
        static long Log2(long x)
        {
            long b = 1L << 31, y = 0, rx = x;
            while (rx < One) { rx <<= 1; y -= One; }
            while (rx >= One << 1) { rx >>= 1; y += One; }
            long z = rx;
            for (int i = 0; i < 32; i++)
            {
                z = Mul(z, z);
                if (z >= One << 1) { z >>= 1; y += b; }
                b >>= 1;
            }
            return y;
        }
        static long Pow2(long x)
        {
            if (x == 0) return One;
            bool neg = x < 0;
            if (neg) x = Neg(x);
            if (x == One) return neg ? Div(One, 2L << 32) : 2L << 32;
            if (x >= Log2Max) return neg ? Div(One, long.MaxValue) : long.MaxValue;
            if (x <= Log2Min) return neg ? long.MaxValue : 0;
            int ip = (int)(x >> 32);
            x &= 0xffffffffL;
            long res = One, term = One;
            for (int i = 1; term != 0; i++)
            {
                term = Div(Mul(Mul(x, term), Ln2), (long)i << 32);
                res = Add(res, term);
            }
            res <<= ip;
            return neg ? Div(One, res) : res;
        }
        public static long Pow(long b, long x)
        {
            if (b == One || x == 0) return One;
            if (b == 0) return x < 0 ? throw new DivideByZeroException() : 0;
            return Pow2(Mul(x, Log2(b)));
        }
        static long Round(long v)
        {
            long fp = v & 0xffffffffL, ip = v & ~0xffffffffL;
            if (fp < 0x80000000L) return ip;
            if (fp > 0x80000000L) return ip + One;
            return (ip & One) == 0 ? ip : ip + One;
        }
        public static long Sin(long x)
        {
            long c = x;
            for (int i = 0; i < 29; i++) c %= LargePi >> i;
            if (x < 0) c += PiTimes2;
            bool flipV = c >= Pi;
            while (c >= Pi) c -= Pi;
            bool flipH = c >= PiOver2;
            if (flipH) c -= PiOver2;
            long raw = Mul(c, LutInterval);
            long rnd = Round(raw);
            long err = raw - rnd;
            int idx = (int)(rnd >> 32), sg = Math.Sign(err);
            long n1 = SinLut[flipH ? LutSize - 1 - idx : idx];
            long n2 = SinLut[flipH ? LutSize - 1 - idx - sg : idx + sg];
            long d = Mul(err, Math.Abs(n1 - n2));
            long v = flipH ? n1 - d : n1 + d;
            return flipV ? -v : v;
        }
    }
}
