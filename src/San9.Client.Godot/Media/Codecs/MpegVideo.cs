// SPDX-License-Identifier: LGPL-2.1-or-later
using San9.Content.Media;
using static San9.Client.Godot.Media.MpegTables;

namespace San9.Client.Godot.Media;

/// <summary>Progressive MPEG-1, YUV420p, one slice per picture. Returned buffers are borrowed.</summary>
internal sealed class MpegVideo
{
    private const int Width = MpegMovie.Width, Height = MpegMovie.Height, Size = Width * Height;
    private const int Columns = Width / 16, Macroblocks = Columns * (Height / 16);
    private const int IntraFlag = 1, HasPattern = 2, Backward = 4, Forward = 8, Quant = 16;
    private static readonly Codebook Predictive = new([3,5, 1,2, 1,3, 1,1, 1,6, 1,5, 2,5]);
    private static readonly Codebook Bidirectional = new([3,5, 2,3, 3,3, 2,4, 3,4, 2,2, 3,2, 1,6, 2,6, 3,6, 2,5]);
    private static readonly int[] PFlags = [1, 2, 8, 10, 17, 18, 26];
    private static readonly int[] BFlags = [1, 4, 6, 8, 10, 12, 14, 17, 22, 26, 30];
    private static readonly int[] Scan =
    [
         0, 1, 8,16, 9, 2, 3,10,17,24,32,25,18,11, 4, 5,
        12,19,26,33,40,48,41,34,27,20,13, 6, 7,14,21,28,
        35,42,49,56,57,50,43,36,29,22,15,23,30,37,44,51,
        58,59,52,45,38,31,39,46,53,60,61,54,47,55,62,63
    ];

    private readonly int[] intra = (int[])Intra.Clone(), inter = Enumerable.Repeat(16, 64).ToArray();
    private readonly List<ReadOnlyMemory<byte>> pictures = [];
    private readonly int[] dc = new int[3];
    private readonly byte[] temporary = new byte[Size * 3 / 2];
    private byte[] past = new byte[Size * 3 / 2], future = new byte[Size * 3 / 2];
    private int next, references;
    public int FrameCount => pictures.Count;

    public MpegVideo(ReadOnlyMemory<byte> stream)
    {
        if (stream.Length < 12 || !stream.Span.EndsWith<byte>([0, 0, 1, 0xb7]))
            throw new InvalidDataException("Incomplete MPEG video sequence.");
        // The last two bits of byte 11 begin the optional quantization matrices.
        var header = new Bits(stream.Slice(11, Math.Min(129, stream.Length - 11)));
        header.Read(6);
        foreach (int[] matrix in new[] { intra, inter })
            if (header.Read(1) != 0)
                foreach (int index in Scan) matrix[index] = header.Read(8);

        int start = stream.Span.IndexOf("\0\0\u0001\0"u8);
        while (start >= 0)
        {
            stream = stream[(start + 4)..];
            start = stream.Span.IndexOf("\0\0\u0001\0"u8);
            var packet = start < 0 ? stream : stream[..start];
            if (packet.Length < 9) throw new InvalidDataException("Truncated MPEG picture.");
            pictures.Add(packet);
        }
        if (pictures.Count == 0) throw new InvalidDataException("No MPEG pictures.");
    }

    public byte[] DecodeNext()
    {
        // In bitstream order each I/P reference precedes the B pictures that lead up to it.
        while (next < pictures.Count)
        {
            var packet = pictures[next++];
            var header = new Bits(packet);
            header.Read(10);
            int type = header.Read(3); // I = 1, P = 2, B = 3
            if (type is < 1 or > 3 || (type > 1 && references < type - 1))
                throw new InvalidDataException("Invalid MPEG picture type or missing reference.");
            header.Read(16);
            var forward = type >= 2 ? new MotionVector(header) : default;
            var backward = type == 3 ? new MotionVector(header) : default;
            int slice = packet.Span.IndexOf("\0\0\u0001\u0001"u8);
            if (slice < 0) throw new InvalidDataException("Missing MPEG picture slice.");
            var bits = new Bits(packet[(slice + 4)..]);
            if (type == 3)
            {
                Picture(bits, type, forward, backward, temporary);
                return temporary;
            }
            (past, future) = (future, past);
            Picture(bits, type, forward, backward, future);
            if (++references > 1) return past;
        }
        if (next++ == pictures.Count) return future;
        throw new InvalidOperationException("End of MPEG video.");
    }

    private struct MotionVector
    {
        private readonly int shift, full;
        private int x, y;
        public MotionVector(Bits header)
        {
            full = header.Read(1);
            shift = header.Read(3) - 1;
            if (shift < 0) throw new InvalidDataException("Missing MPEG motion range.");
        }
        public void Reset() => x = y = 0;
        public void Read(Bits bits)
        {
            x = Component(bits, x);
            y = Component(bits, y);
        }

        private readonly int Component(Bits bits, int previous)
        {
            int code = Motion.Read(bits);
            if (code == 0) return previous;
            int sign = bits.Read(1);
            int delta = ((code - 1) << shift) + bits.Read(shift) + 1;
            int half = 16 << shift;
            return ((previous + (sign == 0 ? delta : -delta) + half) & (2 * half - 1)) - half;
        }

        public readonly void Predict(int mb, byte[] source, byte[] target, bool average)
        {
            for (int plane = 0; plane < 3; plane++)
            {
                int scale = plane == 0 ? 1 : 2;
                int dx = (x << full) / scale, dy = (y << full) / scale;
                int stride = Width / scale, side = 16 / scale;
                int left = mb % Columns * side, top = mb / Columns * side;
                int sx = left + (dx >> 1), sy = top + (dy >> 1);
                int right = dx & 1, down = dy & 1;
                if (sx < 0 || sy < 0 || sx + side + right > stride || sy + side + down > Height / scale)
                    throw new InvalidDataException("MPEG motion outside reference.");
                int offset = plane == 0 ? 0 : Size + (plane - 1) * (Size / 4);
                for (int row = 0; row < side; row++)
                {
                    int src = offset + (sy + row) * stride + sx;
                    int dst = offset + (top + row) * stride + left;
                    if (!average && right + down == 0)
                    {
                        source.AsSpan(src, side).CopyTo(target.AsSpan(dst));
                        continue;
                    }
                    for (int i = 0; i < side; i++, src++, dst++)
                    {
                        int value = source[src];
                        if (right + down == 2)
                            value = (value + source[src + 1] + source[src + stride] + source[src + stride + 1] + 2) >> 2;
                        else if (right + down == 1)
                            value = (value + source[src + right + down * stride] + 1) >> 1;
                        target[dst] = (byte)(average ? (value + target[dst] + 1) >> 1 : value);
                    }
                }
            }
        }
    }

    private void Picture(Bits bits, int type, MotionVector forward, MotionVector backward, byte[] target)
    {
        int quant = bits.Read(5);
        while (bits.Read(1) != 0) bits.Read(8);
        Array.Fill(dc, 128);
        int previous = 0;
        for (int mb = 0; mb < Macroblocks; mb++)
        {
            int skipped = 0, symbol;
            do
            {
                symbol = Address.Read(bits);
                if (symbol == 33) skipped += 33;
                if (symbol == 35) throw new InvalidDataException("Early end of MPEG slice.");
            } while (symbol >= 33);
            skipped += symbol;
            if (skipped >= Macroblocks - mb || (skipped != 0 && (type == 1 || mb == 0)))
                throw new InvalidDataException("Invalid MPEG macroblock address.");
            if (skipped > 0)
            {
                Array.Fill(dc, 128);
                if (type == 3 && (previous & (Forward | Backward)) == 0)
                    throw new InvalidDataException("Missing B picture prediction.");
                if (type == 2) forward.Reset();
                for (; skipped > 0; skipped--, mb++)
                {
                    if (type == 2 || (previous & Forward) != 0) forward.Predict(mb, past, target, false);
                    if ((previous & Backward) != 0) backward.Predict(mb, future, target, (previous & Forward) != 0);
                }
            }
            int flags = type switch
            {
                1 => bits.Read(1) != 0 ? IntraFlag : bits.Read(1) != 0 ? Quant | IntraFlag : throw new InvalidDataException("Invalid intra block."),
                2 => PFlags[Predictive.Read(bits)],
                _ => BFlags[Bidirectional.Read(bits)]
            };
            previous = flags;
            if ((flags & Quant) != 0) quant = bits.Read(5);
            if (quant == 0) throw new InvalidDataException("Invalid MPEG quantizer.");
            bool spatial = (flags & IntraFlag) != 0;
            if (spatial)
            {
                forward.Reset();
                backward.Reset();
            }
            else
            {
                Array.Fill(dc, 128);
                if ((flags & Forward) != 0) forward.Read(bits);
                else if (type == 2) forward.Reset();
                if ((flags & Backward) != 0) backward.Read(bits);
                if (type == 2 || (flags & Forward) != 0) forward.Predict(mb, past, target, false);
                if ((flags & Backward) != 0) backward.Predict(mb, future, target, (flags & Forward) != 0);
            }
            int pattern = spatial ? 63 : (flags & HasPattern) == 0 ? 0 : Pattern.Read(bits);
            for (int block = 0; block < 6; block++)
                if ((pattern & (32 >> block)) != 0) Block(bits, mb, block, spatial, quant, target);
        }
    }

    private void Block(Bits bits, int mb, int block, bool spatial, int quant, byte[] target)
    {
        Span<int> coeff = stackalloc int[64];
        coeff.Clear();
        int scan = -1;
        if (spatial)
        {
            int plane = Math.Max(0, block - 3);
            int length = (plane == 0 ? Luma : Chroma).Read(bits);
            int diff = bits.Read(length);
            if (length != 0 && diff < 1 << (length - 1)) diff -= (1 << length) - 1;
            dc[plane] += diff;
            coeff[0] = dc[plane] * 8;
            scan = 0;
        }
        while (true)
        {
            int symbol;
            if (scan < 0 && bits.NextBit) { bits.Read(1); symbol = 0; }
            else symbol = Coefficient.Read(bits);
            if (symbol == 112) break;
            int value;
            if (symbol == 111)
            {
                scan += 1 + bits.Read(6);
                value = (sbyte)bits.Read(8);
                if (value == 0) value = bits.Read(8);
                else if (value == -128) value = bits.Read(8) - 256;
            }
            else
            {
                scan += 1 + Run[symbol];
                value = bits.Read(1) == 0 ? Level[symbol] : -Level[symbol];
            }
            if (scan >= 64) throw new InvalidDataException("MPEG coefficient outside block.");
            int k = Scan[scan];
            int magnitude = spatial ? Math.Abs(value) * quant * intra[k] >> 3 :
                (2 * Math.Abs(value) + 1) * quant * inter[k] >> 4;
            coeff[k] = Math.Clamp(Math.Sign(value) * ((magnitude - 1) | 1), -2048, 2047);
        }
        int offset = block < 4
            ? (mb / Columns * 16 + (block >> 1) * 8) * Width + mb % Columns * 16 + (block & 1) * 8
            : Size + (block - 4) * Size / 4 + mb / Columns * 8 * (Width / 2) + mb % Columns * 8;
        Put(coeff, scan == 0, target.AsSpan(offset), block < 4 ? Width : Width / 2, spatial);
    }

    // Fixed-point inverse cosine basis. Each pass produces reflected pairs of samples.
    private static void Transform(ReadOnlySpan<int> input, Span<int> output, int shift)
    {
        int bias = shift == 11 ? 1024 : 32 * 16383;
        int sum = (input[0] + input[4]) * 16383 + bias, diff = (input[0] - input[4]) * 16383 + bias;
        int a = input[2] * 21407 + input[6] * 8867, b = input[2] * 8867 - input[6] * 21407;
        int x = input[1], y = input[3], z = input[5], w = input[7];
        int p = 22725*x + 19266*y + 12873*z + 4520*w;
        int q = 19266*x - 4520*y - 22725*z - 12873*w;
        int r = 12873*x - 22725*y + 4520*z + 19266*w;
        int s = 4520*x - 12873*y + 19266*z - 22725*w;
        output[0] = (sum + a + p) >> shift; output[7] = (sum + a - p) >> shift;
        output[1] = (diff + b + q) >> shift; output[6] = (diff + b - q) >> shift;
        output[2] = (diff - b + r) >> shift; output[5] = (diff - b - r) >> shift;
        output[3] = (sum - a + s) >> shift; output[4] = (sum - a - s) >> shift;
    }

    private static void Put(Span<int> coeff, bool dcOnly, Span<byte> target, int stride, bool spatial)
    {
        Span<int> transposed = stackalloc int[64], line = stackalloc int[8];
        if (dcOnly) line.Fill((coeff[0] + 4) >> 3);
        else
        {
            for (int y = 0; y < 8; y++)
            {
                var row = coeff.Slice(8 * y, 8);
                if (row[1..].IndexOfAnyExcept(0) < 0) line.Fill(row[0] << 3);
                else Transform(row, line, 11);
                for (int x = 0; x < 8; x++) transposed[x * 8 + y] = line[x];
            }
        }
        for (int x = 0; x < 8; x++)
        {
            if (!dcOnly) Transform(transposed[(8 * x)..], line, 20);
            for (int y = 0; y < 8; y++)
            {
                int index = y * stride + x;
                target[index] = (byte)Math.Clamp((spatial ? 0 : target[index]) + line[y], 0, 255);
            }
        }
    }
}
