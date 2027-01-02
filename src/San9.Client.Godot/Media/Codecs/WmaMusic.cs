using San9.Content.Media;
// SPDX-License-Identifier: LGPL-2.1-or-later
using Godot;

namespace San9.Client.Godot.Media;

internal sealed class WmaMusic
{
    internal const int FrameSize = 2048;
    private static readonly Codebook Scale = new(WmaTables.ScaleCodes);
    private static readonly Codebook[] Coefficient = [new(WmaTables.MidCodes), new(WmaTables.SideCodes)];
    private static readonly (int Run, int Level)[][] Symbols =
        [BuildSymbols(WmaTables.MidLevels), BuildSymbols(WmaTables.SideLevels)];
    private static readonly int[][] Bands = [LongBands(2048), LongBands(1024),
        [4,8,8,4,12,12,8,8,24,16,20,24,32,40,60,80,152],
        [4,8,4,8,8,4,8,8,12,12,12,24,28,40,76], [4,4,4,4,4,8,8,8,12,16,20,36]];
    private readonly Imdct[] transforms = Enumerable.Range(0, 5).Select(i => new Imdct(FrameSize >> i)).ToArray();
    private readonly double[][] overlap = [new double[4096], new double[4096]];
    private readonly double[][] scales = [new double[2048], new double[2048]];
    private readonly double[][] spectrum = [new double[2048], new double[2048]];
    private readonly double[] output = new double[4096], maxScale = [0, 0];
    private readonly int[] scaleSize = new int[2];
    private int previous, current, next;
    private int skip = 2; // Encoder delay in complete PCM frames.
    private bool reset;

    // The returned block is borrowed until the next MoveNext; each cursor owns its decoder.
    public static IEnumerable<Vector2[]> Blocks(ReadOnlyMemory<byte> file)
    {
        var pcm = new Vector2[FrameSize];
        var decoder = new WmaMusic();
        Bits? tail = null;
        var packets = AsfMusic.Packets(file, out bool fixedBlocks);
        foreach (var packet in packets)
        {
            var bits = new Bits(packet);
            if (fixedBlocks)
            {
                // No bit reservoir or block-size fields. One complete frame per media object.
                decoder.Block(bits, 0, FrameSize);
                if (decoder.FinishFrame(pcm)) yield return pcm;
                continue;
            }
            bits.Read(4);
            int count = bits.Read(4);
            if (count == 0)
            {
                if (tail is null) throw new InvalidDataException("WMA continuation has no preceding frame.");
                tail = Join(tail, bits, bits.Remaining);
                continue;
            }
            int split = bits.Read(13);
            if (tail is not null)
            {
                if (decoder.Frame(Join(tail, bits, split), pcm)) yield return pcm;
            }
            else
                for (int i = 0; i < split; i++) bits.Read(1);
            decoder.reset = true;
            for (int i = 1; i < count; i++)
                if (decoder.Frame(bits, pcm)) yield return pcm;
            tail = bits.Remaining > 0 ? bits : null;
        }
        if (decoder.Emit(pcm)) yield return pcm;
    }

    private static Bits Join(Bits previous, Bits next, int count)
    {
        int first = previous.Remaining;
        int length = first + count;
        byte[] packed = new byte[(length + 7) / 8];
        for (int i = 0; i < length; i++)
            packed[i >> 3] |= (byte)((i < first ? previous : next).Read(1) << (7 - i % 8));
        return new Bits(packed, length);
    }

    private bool Frame(Bits bits, Vector2[] pcm)
    {
        int pos = 0;
        while (pos < FrameSize)
        {
            if (reset)
            {
                previous = BlockSize(bits);
                current = BlockSize(bits);
                reset = false;
            }
            else { previous = current; current = next; }
            next = BlockSize(bits);
            int length = FrameSize >> current;
            if (pos + length > FrameSize) throw new InvalidDataException("Invalid WMA block sequence.");
            Block(bits, pos, length);
            pos += length;
        }
        return FinishFrame(pcm);
    }

    private bool FinishFrame(Vector2[] pcm)
    {
        bool ready = Emit(pcm);
        foreach (double[] channel in overlap)
            Array.Copy(channel, FrameSize, channel, 0, FrameSize);
        return ready;
    }

    private bool Emit(Vector2[] pcm)
    {
        if (skip > 0) { skip--; return false; }
        for (int i = 0; i < FrameSize; i++)
            pcm[i] = new(Sample(overlap[0][i]), Sample(overlap[1][i]));
        return true;
    }

    private static float Sample(double value) =>
        (float)Math.Clamp(Math.Round(value * 32768), short.MinValue, short.MaxValue) / 32768f;

    private void Block(Bits bits, int pos, int length)
    {
        bool stereo = bits.Read(1) != 0;
        int channels = bits.Read(2);
        foreach (var c in spectrum) Array.Clear(c, 0, length);
        if (channels != 0)
        {
            int gain = 1, part;
            do { part = bits.Read(7); gain += part; } while (part == 127);
            if (length == FrameSize || bits.Read(1) != 0)
                for (int ch = 0; ch < 2; ch++)
                    if ((channels & (2 >> ch)) != 0) ReadScales(bits, ch);
            for (int ch = 0; ch < 2; ch++)
            {
                if ((channels & (2 >> ch)) == 0) continue;
                if (maxScale[ch] <= 0) throw new InvalidDataException("Missing WMA exponents.");
                int table = stereo && ch == 1 ? 1 : 0;
                double factor = Math.Pow(10, gain * 0.05) * 2 / (length * 32768.0 * maxScale[ch]);
                int limit = (FrameSize - FrameSize * 9 / 100) >> current;
                for (int i = 0; i < limit; i++)
                {
                    int symbol = Coefficient[table].Read(bits);
                    if (symbol == 1) break;
                    int level, run;
                    if (symbol == 0)
                    {
                        level = bits.Read(gain < 15 ? 13 : gain < 32 ? 12 : gain < 40 ? 11 : gain < 45 ? 10 : 9);
                        run = bits.Read(11);
                    }
                    else (run, level) = Symbols[table][symbol];
                    i += run;
                    if (i >= limit) throw new InvalidDataException("WMA coefficient run outside block.");
                    spectrum[ch][i] = (bits.Read(1) == 0 ? -level : level) *
                        scales[ch][(i << current) >> scaleSize[ch]] * factor;
                }
            }
            if (stereo)
                for (int i = 0; i < length; i++)
                {
                    double mid = spectrum[0][i], side = spectrum[1][i];
                    spectrum[0][i] = mid + side;
                    spectrum[1][i] = mid - side;
                }
        }
        for (int ch = 0; ch < 2; ch++)
        {
            transforms[current].Inverse(spectrum[ch], output);
            Window(overlap[ch], FrameSize / 2 + pos - length / 2, length);
        }
    }

    private void ReadScales(Bits bits, int ch)
    {
        int power = 36, pos = 0;
        maxScale[ch] = 0;
        scaleSize[ch] = current;
        foreach (int length in Bands[current])
        {
            power += Scale.Read(bits) - 60;
            if (power < -60 || power > 95) throw new InvalidDataException("Invalid WMA exponent.");
            double value = Math.Pow(10, power / 16.0);
            maxScale[ch] = Math.Max(maxScale[ch], value);
            scales[ch].AsSpan(pos, length).Fill(value);
            pos += length;
        }
    }

    private void Window(double[] channel, int pos, int n)
    {
        var rise = transforms[Math.Max(previous, current)].Window;
        int offset = (n - rise.Length) / 2;
        for (int i = 0; i < rise.Length; i++) channel[pos + offset + i] += output[offset + i] * rise[i];
        Array.Copy(output, offset + rise.Length, channel, pos + offset + rise.Length, offset);
        pos += n;
        var fall = transforms[Math.Max(current, next)].Window;
        offset = (n - fall.Length) / 2;
        Array.Copy(output, n, channel, pos, offset);
        for (int i = 0; i < fall.Length; i++) channel[pos + offset + i] = output[n + offset + i] * fall[fall.Length - i - 1];
        Array.Clear(channel, pos + offset + fall.Length, offset);
    }

    private static int BlockSize(Bits bits)
    {
        int size = bits.Read(3);
        return size <= 4 ? size : throw new InvalidDataException("Invalid WMA block size.");
    }

    private static (int, int)[] BuildSymbols(int[] counts)
    {
        List<(int, int)> result = [(0, 0), (0, 0)];
        for (int i = 0; i < counts.Length; i++)
            for (int run = 0; run < counts[i]; run++) result.Add((run, i + 1));
        return result.ToArray();
    }

    private static int[] LongBands(int size)
    {
        int[] frequencies = [100,200,300,400,510,630,770,920,1080,1270,1480,1720,2000,2320,2700,
            3150,3700,4400,5300,6400,7700,9500,12000,15500,24500];
        List<int> widths = [];
        int start = 0;
        foreach (int frequency in frequencies)
        {
            int end = Math.Min(size, ((size * 2 * frequency + 88200) / 176400) * 4);
            if (end > start) widths.Add(end - start);
            start = end;
        }
        return widths.ToArray();
    }
}
