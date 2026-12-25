using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace SharpImage.Formats;

// The same arithmetic as the scalar code of the decoder, eight at a time, for what nearly every JPEG needs: the accurate
// 8x8 inverse DCT, the triangle filter for chroma of half size, and YCbCr at 8 bits. The results are the same to the bit.
public static partial class JpegCoder
{
    /// <summary>LjIdctIslow, a whole block at once. False when the scalar code has to do it.</summary>
    private static bool LjIdctIslowVector(ReadOnlySpan<short> coef, ReadOnlySpan<int> q, Span<int> outp, int[] rl, int mask, int p1, int center)
    {
        if (!Avx2.IsSupported)
        {
            return false;
        }
        ref short from = ref MemoryMarshal.GetReference(coef[..64]);
        ref int table = ref MemoryMarshal.GetReference(q[..64]);
        ref int to = ref MemoryMarshal.GetReference(outp[..64]);

        Vector256<short> first = Vector256.LoadUnsafe(ref from);
        Vector256<short> others = first.WithElement(0, (short)0) | Vector256.LoadUnsafe(ref from, 16) | Vector256.LoadUnsafe(ref from, 32) | Vector256.LoadUnsafe(ref from, 48);
        if (others == Vector256<short>.Zero)
        {
            // Nothing but the average, as in a sky.
            int dc = unchecked((int)((uint)(from * table) << p1));
            outp[..64].Fill(rl[((dc + (1 << (p1 + 2))) >> (p1 + 3)) & mask]);
            return true;
        }

        Vector256<int> r0 = Row(ref from, ref table, 0), r1 = Row(ref from, ref table, 8), r2 = Row(ref from, ref table, 16), r3 = Row(ref from, ref table, 24);
        Vector256<int> r4 = Row(ref from, ref table, 32), r5 = Row(ref from, ref table, 40), r6 = Row(ref from, ref table, 48), r7 = Row(ref from, ref table, 56);
        Vector256<int> averages = r0;
        LjIdctPass(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7, 13 - p1);
        Transpose(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        // The scalar code has a short way for a column or row of an average only, which can't overflow where this does.
        // Only damaged files have numbers as large as that.
        if (Vector256.GreaterThanAny(Vector256.Abs(averages) | Vector256.Abs(r0), Vector256.Create((1 << 17) - 1))
            || Vector256.LessThanAny(Vector256.Abs(averages) | Vector256.Abs(r0), Vector256<int>.Zero))
        {
            return false;
        }
        LjIdctPass(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7, 13 + p1 + 3);
        Transpose(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);

        // prepare_range_limit_table: the masked number has a sign.
        int unused = BitOperations.LeadingZeroCount((uint)mask);
        Vector256<int> middle = Vector256.Create(center);
        Vector256<int> most = Vector256.Create((2 * center) - 1);
        Limit(r0).StoreUnsafe(ref to);
        Limit(r1).StoreUnsafe(ref to, 8);
        Limit(r2).StoreUnsafe(ref to, 16);
        Limit(r3).StoreUnsafe(ref to, 24);
        Limit(r4).StoreUnsafe(ref to, 32);
        Limit(r5).StoreUnsafe(ref to, 40);
        Limit(r6).StoreUnsafe(ref to, 48);
        Limit(r7).StoreUnsafe(ref to, 56);
        return true;

        static Vector256<int> Row(ref short from, ref int table, nuint at) =>
            Vector256.WidenLower(Vector128.LoadUnsafe(ref from, at).ToVector256Unsafe()) * Vector256.LoadUnsafe(ref table, at);

        Vector256<int> Limit(Vector256<int> value) =>
            Vector256.Min(Vector256.Max(((value << unused) >> unused) + middle, Vector256<int>.Zero), most);
    }

    private static void LjIdctPass(ref Vector256<int> r0, ref Vector256<int> r1, ref Vector256<int> r2, ref Vector256<int> r3,
        ref Vector256<int> r4, ref Vector256<int> r5, ref Vector256<int> r6, ref Vector256<int> r7, int shift)
    {
        Vector256<int> z1 = (r2 + r6) * Vector256.Create(4433);
        Vector256<int> tmp2 = z1 + (r6 * Vector256.Create(-15137));
        Vector256<int> tmp3 = z1 + (r2 * Vector256.Create(6270));
        Vector256<int> tmp0 = (r0 + r4) << 13;
        Vector256<int> tmp1 = (r0 - r4) << 13;
        Vector256<int> half = Vector256.Create(1 << (shift - 1));
        Vector256<int> tmp10 = tmp0 + tmp3 + half;
        Vector256<int> tmp13 = tmp0 - tmp3 + half;
        Vector256<int> tmp11 = tmp1 + tmp2 + half;
        Vector256<int> tmp12 = tmp1 - tmp2 + half;

        z1 = (r7 + r1) * Vector256.Create(-7373);
        Vector256<int> z2 = (r5 + r3) * Vector256.Create(-20995);
        Vector256<int> z3 = r7 + r3;
        Vector256<int> z4 = r5 + r1;
        Vector256<int> z5 = (z3 + z4) * Vector256.Create(9633);
        z3 = (z3 * Vector256.Create(-16069)) + z5;
        z4 = (z4 * Vector256.Create(-3196)) + z5;
        tmp0 = (r7 * Vector256.Create(2446)) + z1 + z3;
        tmp1 = (r5 * Vector256.Create(16819)) + z2 + z4;
        tmp2 = (r3 * Vector256.Create(25172)) + z2 + z3;
        tmp3 = (r1 * Vector256.Create(12299)) + z1 + z4;

        r0 = (tmp10 + tmp3) >> shift;
        r7 = (tmp10 - tmp3) >> shift;
        r1 = (tmp11 + tmp2) >> shift;
        r6 = (tmp11 - tmp2) >> shift;
        r2 = (tmp12 + tmp1) >> shift;
        r5 = (tmp12 - tmp1) >> shift;
        r3 = (tmp13 + tmp0) >> shift;
        r4 = (tmp13 - tmp0) >> shift;
    }

    private static void Transpose(ref Vector256<int> r0, ref Vector256<int> r1, ref Vector256<int> r2, ref Vector256<int> r3,
        ref Vector256<int> r4, ref Vector256<int> r5, ref Vector256<int> r6, ref Vector256<int> r7)
    {
        Vector256<long> a0 = Avx2.UnpackLow(r0, r1).AsInt64(), a1 = Avx2.UnpackHigh(r0, r1).AsInt64();
        Vector256<long> a2 = Avx2.UnpackLow(r2, r3).AsInt64(), a3 = Avx2.UnpackHigh(r2, r3).AsInt64();
        Vector256<long> a4 = Avx2.UnpackLow(r4, r5).AsInt64(), a5 = Avx2.UnpackHigh(r4, r5).AsInt64();
        Vector256<long> a6 = Avx2.UnpackLow(r6, r7).AsInt64(), a7 = Avx2.UnpackHigh(r6, r7).AsInt64();
        Vector256<int> b0 = Avx2.UnpackLow(a0, a2).AsInt32(), b1 = Avx2.UnpackHigh(a0, a2).AsInt32();
        Vector256<int> b2 = Avx2.UnpackLow(a1, a3).AsInt32(), b3 = Avx2.UnpackHigh(a1, a3).AsInt32();
        Vector256<int> b4 = Avx2.UnpackLow(a4, a6).AsInt32(), b5 = Avx2.UnpackHigh(a4, a6).AsInt32();
        Vector256<int> b6 = Avx2.UnpackLow(a5, a7).AsInt32(), b7 = Avx2.UnpackHigh(a5, a7).AsInt32();
        r0 = Avx2.Permute2x128(b0, b4, 0x20);
        r1 = Avx2.Permute2x128(b1, b5, 0x20);
        r2 = Avx2.Permute2x128(b2, b6, 0x20);
        r3 = Avx2.Permute2x128(b3, b7, 0x20);
        r4 = Avx2.Permute2x128(b0, b4, 0x31);
        r5 = Avx2.Permute2x128(b1, b5, 0x31);
        r6 = Avx2.Permute2x128(b2, b6, 0x31);
        r7 = Avx2.Permute2x128(b3, b7, 0x31);
    }

    /// <summary>
    /// The inner samples of a line twice as wide (jdsample.c's triangle filter): each is three parts itself and one part
    /// its neighbour. The first two and the last two are the caller's.
    /// </summary>
    private static void LjWiden(ReadOnlySpan<int> line, Span<int> into, int leftBias, int rightBias, int shift)
    {
        int count = line.Length;
        int x = 1;
        if (Avx2.IsSupported)
        {
            ref int from = ref MemoryMarshal.GetReference(line);
            ref int to = ref MemoryMarshal.GetReference(into[..(count * 2)]);
            Vector256<int> toLeft = Vector256.Create(leftBias), toRight = Vector256.Create(rightBias), three = Vector256.Create(3);
            for (; x + 9 <= count; x += 8)
            {
                Vector256<int> own = Vector256.LoadUnsafe(ref from, (nuint)x) * three;
                Vector256<int> left = (own + Vector256.LoadUnsafe(ref from, (nuint)x - 1) + toLeft) >> shift;
                Vector256<int> right = (own + Vector256.LoadUnsafe(ref from, (nuint)x + 1) + toRight) >> shift;
                Vector256<int> low = Avx2.UnpackLow(left, right), high = Avx2.UnpackHigh(left, right);
                Avx2.Permute2x128(low, high, 0x20).StoreUnsafe(ref to, (nuint)(2 * x));
                Avx2.Permute2x128(low, high, 0x31).StoreUnsafe(ref to, (nuint)(2 * x) + 8);
            }
        }
        for (; x < count - 1; x++)
        {
            int own = line[x] * 3;
            into[2 * x] = (own + line[x - 1] + leftBias) >> shift;
            into[(2 * x) + 1] = (own + line[x + 1] + rightBias) >> shift;
        }
    }

    /// <summary>Three parts of the nearer line and one of the other.</summary>
    private static void LjBlend(ReadOnlySpan<int> near, ReadOnlySpan<int> far, Span<int> into, int bias, int shift)
    {
        int x = 0;
        far = far[..near.Length];
        into = into[..near.Length];
        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<int> biases = Vector256.Create(bias), three = Vector256.Create(3);
            for (; x + 8 <= near.Length; x += 8)
            {
                (((Vector256.Create(near.Slice(x, 8)) * three) + Vector256.Create(far.Slice(x, 8)) + biases) >> shift).CopyTo(into[x..]);
            }
        }
        for (; x < near.Length; x++)
        {
            into[x] = ((near[x] * 3) + far[x] + bias) >> shift;
        }
    }

    /// <summary>A row of 8-bit samples straight into a frame: grey, or red, green and blue, or YCbCr with the tables of jdcolor.c.</summary>
    private static void LjRowToFrame(ReadOnlySpan<int> a, ReadOnlySpan<int> b, ReadOnlySpan<int> c, Span<ushort> row, int channels,
        int[]? crR, int[]? cbB, int[]? crG, int[]? cbG)
    {
        int width = a.Length;
        int at = 0;
        if (b.IsEmpty)
        {
            for (int x = 0; x < width; x++, at += channels)
            {
                row[at] = row[at + 1] = row[at + 2] = (ushort)(a[x] * 257);
            }
            return;
        }
        b = b[..width];
        c = c[..width];
        if (crR is null || cbB is null || crG is null || cbG is null)
        {
            for (int x = 0; x < width; x++, at += channels)
            {
                row[at] = (ushort)(a[x] * 257);
                row[at + 1] = (ushort)(b[x] * 257);
                row[at + 2] = (ushort)(c[x] * 257);
            }
            return;
        }
        for (int x = 0; x < width; x++, at += channels)
        {
            int luma = a[x], cb = b[x], cr = c[x];
            Span<ushort> pixel = row.Slice(at, 3);
            pixel[2] = (ushort)(Math.Clamp(luma + cbB[cb], 0, 255) * 257);
            pixel[1] = (ushort)(Math.Clamp(luma + ((cbG[cb] + crG[cr]) >> 16), 0, 255) * 257);
            pixel[0] = (ushort)(Math.Clamp(luma + crR[cr], 0, 255) * 257);
        }
    }

    /// <summary>jccolor.c rgb_ycc_convert, of 16-bit samples brought to 8 bits.</summary>
    private static void LeRgbToYcc(ReadOnlySpan<ushort> row, int channels, Span<int> luma, Span<int> cb, Span<int> cr)
    {
        const int half = 1 << 15, offset = 128 << 16;
        cb = cb[..luma.Length];
        cr = cr[..luma.Length];
        for (int x = 0, at = 0; x < luma.Length; x++, at += channels)
        {
            ReadOnlySpan<ushort> pixel = row.Slice(at, 3);
            int b = (int)(((pixel[2] * 255u) + 32767u) / 65535u);
            int g = (int)(((pixel[1] * 255u) + 32767u) / 65535u);
            int r = (int)(((pixel[0] * 255u) + 32767u) / 65535u);
            // FIX() of 0.299, 0.587, 0.114; 0.16874, 0.33126, 0.5; 0.41869, 0.08131
            luma[x] = ((19595 * r) + (38470 * g) + (7471 * b) + half) >> 16;
            cb[x] = ((-11059 * r) - (21709 * g) + (32768 * b) + offset + half - 1) >> 16;
            cr[x] = ((32768 * r) - (27439 * g) - (5329 * b) + offset + half - 1) >> 16;
        }
    }

    /// <summary>FdctIslow and the division by the quantization table, a whole block at once. False when the scalar code has to do it.</summary>
    private static bool LeForwardIslow(ReadOnlySpan<int> plane, int stride, int center, uint[] recip, uint[] corr, int[] shift, Span<short> into)
    {
        if (!Avx2.IsSupported)
        {
            return false;
        }
        const int pass1Bits = 2;
        ref int from = ref MemoryMarshal.GetReference(plane[..((7 * stride) + 8)]);
        Vector256<int> middle = Vector256.Create(center);
        nuint step = (nuint)stride;
        Vector256<int> r0 = Vector256.LoadUnsafe(ref from) - middle, r1 = Vector256.LoadUnsafe(ref from, step) - middle;
        Vector256<int> r2 = Vector256.LoadUnsafe(ref from, 2 * step) - middle, r3 = Vector256.LoadUnsafe(ref from, 3 * step) - middle;
        Vector256<int> r4 = Vector256.LoadUnsafe(ref from, 4 * step) - middle, r5 = Vector256.LoadUnsafe(ref from, 5 * step) - middle;
        Vector256<int> r6 = Vector256.LoadUnsafe(ref from, 6 * step) - middle, r7 = Vector256.LoadUnsafe(ref from, 7 * step) - middle;
        Transpose(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        LeFdctPass(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7, 13 - pass1Bits);
        r0 <<= pass1Bits;
        r4 <<= pass1Bits;
        Transpose(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        LeFdctPass(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7, 13 + pass1Bits);
        Vector256<int> round = Vector256.Create(1 << (pass1Bits - 1));
        r0 = (r0 + round) >> pass1Bits;
        r4 = (r4 + round) >> pass1Bits;

        ref uint multiplier = ref MemoryMarshal.GetArrayDataReference(recip);
        ref uint correction = ref MemoryMarshal.GetArrayDataReference(corr);
        ref int places = ref MemoryMarshal.GetArrayDataReference(shift);
        ref short to = ref MemoryMarshal.GetReference(into[..64]);
        Vector256.Narrow(Divide(r0, ref multiplier, ref correction, ref places, 0), Divide(r1, ref multiplier, ref correction, ref places, 8)).StoreUnsafe(ref to);
        Vector256.Narrow(Divide(r2, ref multiplier, ref correction, ref places, 16), Divide(r3, ref multiplier, ref correction, ref places, 24)).StoreUnsafe(ref to, 16);
        Vector256.Narrow(Divide(r4, ref multiplier, ref correction, ref places, 32), Divide(r5, ref multiplier, ref correction, ref places, 40)).StoreUnsafe(ref to, 32);
        Vector256.Narrow(Divide(r6, ref multiplier, ref correction, ref places, 48), Divide(r7, ref multiplier, ref correction, ref places, 56)).StoreUnsafe(ref to, 48);
        return true;

        // Half away from zero, by multiplying: the upper half of the product, shifted.
        static Vector256<int> Divide(Vector256<int> value, ref uint multiplier, ref uint correction, ref int places, nuint at)
        {
            Vector256<uint> size = Vector256.Abs(value).AsUInt32() + Vector256.LoadUnsafe(ref correction, at);
            Vector256<uint> by = Vector256.LoadUnsafe(ref multiplier, at);
            Vector256<ulong> even = Avx2.Multiply(size, by) >> 32;
            Vector256<ulong> odd = Avx2.Multiply((size.AsUInt64() >> 32).AsUInt32(), (by.AsUInt64() >> 32).AsUInt32());
            Vector256<uint> upper = Avx2.Blend(even.AsUInt32(), odd.AsUInt32(), 0b10101010);
            Vector256<int> result = Avx2.ShiftRightLogicalVariable(upper, Vector256.LoadUnsafe(ref places, at).AsUInt32()).AsInt32();
            Vector256<int> sign = value >> 31;
            return (result ^ sign) - sign;
        }
    }

    /// <summary>One pass of FdctIslow; what it leaves of the first and fifth is not scaled yet.</summary>
    private static void LeFdctPass(ref Vector256<int> r0, ref Vector256<int> r1, ref Vector256<int> r2, ref Vector256<int> r3,
        ref Vector256<int> r4, ref Vector256<int> r5, ref Vector256<int> r6, ref Vector256<int> r7, int shift)
    {
        Vector256<int> half = Vector256.Create(1 << (shift - 1));
        Vector256<int> tmp0 = r0 + r7, tmp7 = r0 - r7, tmp1 = r1 + r6, tmp6 = r1 - r6;
        Vector256<int> tmp2 = r2 + r5, tmp5 = r2 - r5, tmp3 = r3 + r4, tmp4 = r3 - r4;
        Vector256<int> tmp10 = tmp0 + tmp3, tmp13 = tmp0 - tmp3, tmp11 = tmp1 + tmp2, tmp12 = tmp1 - tmp2;
        r0 = tmp10 + tmp11;
        r4 = tmp10 - tmp11;
        Vector256<int> z1 = ((tmp12 + tmp13) * Vector256.Create(4433)) + half;
        r2 = (z1 + (tmp13 * Vector256.Create(6270))) >> shift;
        r6 = (z1 + (tmp12 * Vector256.Create(-15137))) >> shift;
        z1 = ((tmp4 + tmp7) * Vector256.Create(-7373)) + half;
        Vector256<int> z2 = ((tmp5 + tmp6) * Vector256.Create(-20995)) + half;
        Vector256<int> z3 = tmp4 + tmp6, z4 = tmp5 + tmp7;
        Vector256<int> z5 = (z3 + z4) * Vector256.Create(9633);
        z3 = (z3 * Vector256.Create(-16069)) + z5;
        z4 = (z4 * Vector256.Create(-3196)) + z5;
        r7 = ((tmp4 * Vector256.Create(2446)) + z1 + z3) >> shift;
        r5 = ((tmp5 * Vector256.Create(16819)) + z2 + z4) >> shift;
        r3 = ((tmp6 * Vector256.Create(25172)) + z2 + z3) >> shift;
        r1 = ((tmp7 * Vector256.Create(12299)) + z1 + z4) >> shift;
    }}
