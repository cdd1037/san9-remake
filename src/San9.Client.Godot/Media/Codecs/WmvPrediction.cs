// SPDX-License-Identifier: LGPL-2.1-or-later
namespace San9.Client.Godot.Media;

internal sealed partial class WmvPicture
{
    private enum MotionMode { Bilinear, QuarterPel, HalfPel, Intensity, Mixed }
    private static readonly MotionMode[][] Modes = [
        [MotionMode.Bilinear, MotionMode.QuarterPel, MotionMode.HalfPel, MotionMode.Intensity, MotionMode.Mixed],
        [MotionMode.QuarterPel, MotionMode.Mixed, MotionMode.HalfPel, MotionMode.Intensity, MotionMode.Bilinear]];
    private readonly bool predicted;
    private MotionMode motion;
    private int intensityScale = -1, intensityShift;
    private byte[]? skips;
    private Codebook motions = null!, patterns = null!;
    private int frameTransform, transformSet;

    private void ReadPredictionHeader(int width, int height)
    {
        var modes = Modes[quant > 12 ? 0 : 1];
        int index = Unary(4);
        motion = modes[index];
        if (motion == MotionMode.Intensity)
        {
            int secondary = Unary(3);
            motion = modes[secondary == 3 ? 4 : secondary];
            intensityScale = bits.Read(6);
            intensityShift = bits.Read(6);
        }
        if (motion == MotionMode.Mixed) throw new NotSupportedException("Four-vector WMV3 picture.");
        skips = ReadSkipPlane(width, height);
        motions = PredictionTables.Motion[bits.Read(2)];
        patterns = PredictionTables.Pattern[bits.Read(2)];
        transformSet = (quant > 4 ? 1 : 0) + (quant > 12 ? 1 : 0);
        frameTransform = bits.Read(1) == 0 ? -1 : FrameTransforms[bits.Read(2)];
    }

    private int Unary(int max)
    {
        int count = 0;
        while (count < max && bits.Read(1) == 0) count++;
        return count;
    }

    private byte[]? ReadSkipPlane(int width, int height)
    {
        int invert = bits.Read(1);
        int mode = PredictionTables.Imode.Read(bits);
        if (mode == 0) return null; // Raw flags are interleaved with macroblocks.
        var flags = new byte[width * height];
        switch (mode)
        {
            case 1: case 2:
                for (int i = 0; i < flags.Length; i += 2)
                {
                    int pair = PredictionTables.Norm2.Read(bits);
                    flags[i] = (byte)(pair & 1);
                    flags[i + 1] = (byte)(pair >> 1);
                }
                break;
            case 3: case 4:
                // TC101's 40 × 30 macroblock grid uses complete 2 × 3 tiles.
                for (int y = 0; y < height; y += 3)
                    for (int x = 0; x < width; x += 2)
                    {
                        int tile = PredictionTables.Norm6.Read(bits);
                        for (int k = 0; k < 6; k++)
                            flags[(y + k / 2) * width + x + k % 2] = (byte)((tile >> k) & 1);
                    }
                break;
            case 5:
                for (int y = 0; y < height; y++)
                    if (bits.Read(1) != 0)
                        for (int x = 0; x < width; x++) flags[y * width + x] = (byte)bits.Read(1);
                break;
            case 6:
                for (int x = 0; x < width; x++)
                    if (bits.Read(1) != 0)
                        for (int y = 0; y < height; y++) flags[y * width + x] = (byte)bits.Read(1);
                break;
        }
        if (mode is 2 or 4)
        {
            for (int pos = 0; pos < flags.Length; pos++)
            {
                int pred = invert;
                if (pos > 0 && pos < width) pred = flags[pos - 1];
                else if (pos >= width && (pos % width == 0 || flags[pos - 1] == flags[pos - width]))
                    pred = flags[pos - width];
                flags[pos] ^= (byte)pred;
            }
        }
        else if (invert != 0)
            for (int i = 0; i < flags.Length; i++) flags[i] ^= 1;
        return flags;
    }

    internal readonly record struct Vector(int X, int Y);

    private (Vector Delta, bool Intra, bool Coefficients) ReadMotion()
    {
        int code = 1 + motions.Read(bits);
        bool coefficients = code >= 37;
        if (coefficients) code -= 37;
        bool quarter = motion == MotionMode.QuarterPel;
        Vector delta = code switch {
            0 or 36 => default,
            35 => new(bits.Read(quarter ? 9 : 8), bits.Read(quarter ? 8 : 7)),
            _ => new(Component(code % 6, quarter), Component(code / 6, quarter))
        };
        if (!quarter) delta = new(delta.X * 2, delta.Y * 2);
        return (delta, code == 36, coefficients);
    }

    private int Component(int group, bool quarter)
    {
        if (group == 0) return 0;
        int count = group == 5 ? (quarter ? 8 : 7) : group + 1;
        int value = bits.Read(count);
        int magnitude = (1 << group) - 1 + (value >> 1);
        return (value & 1) == 0 ? magnitude : -magnitude;
    }

    private Vector Predict(Vector[] map, int x, int y, int cols, int rows, Vector delta)
    {
        int pos = y * cols + x;
        Vector left = x == 0 ? default : map[pos - 1];
        Vector above = y == 0 ? default : map[pos - cols];
        Vector pred = left;
        if (y > 0)
        {
            Vector diagonal = map[pos - cols + (x + 1 < cols ? 1 : -1)];
            pred = new(Median(above.X, diagonal.X, left.X), Median(above.Y, diagonal.Y, left.Y));
        }
        pred = new(Math.Clamp(pred.X, -60 - x * 64, (cols - x) * 64 - 4),
            Math.Clamp(pred.Y, -60 - y * 64, (rows - y) * 64 - 4));
        if (x > 0 && y > 0 && (Distance(pred, above) > 32 || Distance(pred, left) > 32))
            pred = bits.Read(1) == 1 ? above : left;
        return new(((pred.X + delta.X + 256) & 511) - 256, ((pred.Y + delta.Y + 128) & 255) - 128);
    }

    private static int Median(int a, int b, int c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
    private static int Distance(Vector a, Vector b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

    public void DecodePredicted(Plane[] planes, Vector[] vectors, int width, int height, byte[] reference, byte[] output, int rounding)
    {
        if (intensityScale >= 0) AdjustIntensity(reference, width * height);
        reference.CopyTo(output, 0);
        foreach (var p in planes) p.Reset(0);
        bool hasIntra = false;
        int cols = width / 16, rows = height / 16;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                int pos = y * cols + x;
                bool skip = (skips is null ? bits.Read(1) : skips[pos]) != 0;
                var (delta, intra, coefficients) = skip ? (default(Vector), false, false) : ReadMotion();
                Vector mv = intra ? default : Predict(vectors, x, y, cols, rows, delta);
                vectors[pos] = mv;
                bool predictAc = intra && bits.Read(1) != 0;
                int cbp = coefficients ? patterns.Read(bits) : 0;
                int transform = frameTransform;
                if (transform < 0 && !intra && coefficients)
                    transform = PredictionTables.MbTransform[transformSet].Read(bits);
                hasIntra |= intra;
                if (!intra && mv != default) Compensate(reference, output, width, height, x, y, mv, rounding);
                if (!intra && cbp == 0) continue;
                bool first = true;
                for (int k = 0; k < 6; k++)
                {
                    bool luma = k < 4;
                    int bx = luma ? 2 * x + (k & 1) : x;
                    int by = luma ? 2 * y + k / 2 : y;
                    int coded = (cbp >> (5 - k)) & 1;
                    if (intra)
                        DecodeBlock(planes[luma ? 0 : k - 3], bx, by, coded, predictAc, luma);
                    else if (coded != 0)
                    {
                        int stride = luma ? width : width / 2;
                        int offset = luma ? 0 : width * height + (k - 4) * width * height / 4;
                        Residual(output, offset + by * 8 * stride + bx * 8, stride, transform, first);
                        if (frameTransform < 0 && transform < 8) transform = -1;
                        first = false;
                    }
                }
            }
        if (!hasIntra) return;
        int start = 0;
        foreach (var p in planes)
        {
            if (quant >= 9) p.FilterOverlap(intraOnly: true);
            p.WriteIntra(output.AsSpan(start));
            start += p.Samples.Length;
        }
    }

    private void AdjustIntensity(byte[] reference, int lumaSize)
    {
        int scale = intensityScale == 0 ? -64 : intensityScale + 32;
        int shift = intensityShift <= 31 ? intensityShift : intensityShift - 64;
        shift = (intensityScale == 0 ? 255 - 2 * shift : shift) * 64;
        Span<byte> lut = stackalloc byte[256];
        for (int plane = 0; plane < 2; plane++)
        {
            int bias = plane == 0 ? shift : (64 - scale) * 128;
            for (int i = 0; i < 256; i++) lut[i] = (byte)Math.Clamp((scale * i + bias + 32) >> 6, 0, 255);
            for (int i = plane == 0 ? 0 : lumaSize, end = plane == 0 ? lumaSize : reference.Length; i < end; i++)
                reference[i] = lut[reference[i]];
        }
    }
}
