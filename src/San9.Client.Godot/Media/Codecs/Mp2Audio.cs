// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Numerics;
using System.Runtime.InteropServices;
using San9.Content.Media;

namespace San9.Client.Godot.Media;

/// <summary>MPEG-1 Layer II at 96 kbit/s per channel, 44.1 kHz. Output is interleaved signed PCM.</summary>
internal sealed class Mp2Audio
{
    private const int Bands = 30, FrameSamples = 1152;
    private static readonly int[][] Allocation =
    [
        [0, 3, 7, 15, 31, 63, 127, 255, 511, 1023, 2047, 4095, 8191, 16383, 32767, 65535],
        [0, 3, 5, 7, 9, 15, 31, 63, 127, 255, 511, 1023, 2047, 4095, 8191, 65535],
        [0, 3, 5, 7, 9, 15, 31, 65535],
        [0, 3, 5, 65535]
    ];
    private static readonly double[] Scale = Enumerable.Range(0, 64).Select(i => 4 * Math.Pow(2, -i / 3.0)).ToArray();
    private static readonly double[] Cosines = Enumerable.Range(0, 32 * 32)
        .Select(i => Math.Cos(Math.PI / 64 * (i / 32) * (2 * (i % 32) + 1))).ToArray();
    private static readonly double[] Window = Enumerable.Range(0, 512).Select(i =>
        MpegTables.HalfWindow[i <= 256 ? i : 512 - i] * (i > 256 && i % 64 != 0 ? -0.5 : 0.5)).ToArray();

    private readonly int[] levels = new int[2 * Bands], modes = new int[2 * Bands];
    private readonly double[] factors = new double[2 * Bands * 3];
    private readonly double[] history = new double[2 * 1024];
    private readonly double[] bands = new double[2 * 3 * 32];
    private int head;

    internal static byte[] Decode(ReadOnlyMemory<byte> audio, CancellationToken token = default)
    {
        int count = 0;
        for (int i = 0; i < audio.Length; count++)
        {
            int size = MpegMovie.AudioFrameSize(audio.Span[i..]);
            if (size > audio.Length - i) throw new InvalidDataException("Truncated Layer II frame.");
            i += size;
        }
        var pcm = new byte[checked(count * FrameSamples * 4)];
        var decoder = new Mp2Audio();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            int size = MpegMovie.AudioFrameSize(audio.Span);
            int header = (audio.Span[1] & 1) == 0 ? 6 : 4;
            decoder.Frame(new Bits(audio[header..size]), MemoryMarshal.Cast<byte, short>(pcm.AsSpan(i * FrameSamples * 4)));
            audio = audio[size..];
        }
        return pcm;
    }

    private void Frame(Bits bits, Span<short> pcm)
    {
        for (int i = 0; i < levels.Length; i++)
        {
            int[] row = Allocation[(i / 2) switch { < 3 => 0, < 11 => 1, < 23 => 2, _ => 3 }];
            levels[i] = row[bits.Read(BitOperations.Log2((uint)row.Length))];
        }
        for (int i = 0; i < levels.Length; i++)
            if (levels[i] != 0) modes[i] = bits.Read(2);
        for (int i = 0; i < levels.Length; i++)
        {
            if (levels[i] == 0) continue;
            int a = bits.Read(6), b = modes[i] is 0 or 3 ? bits.Read(6) : a;
            int c = modes[i] switch { 2 => a, 3 => b, _ => bits.Read(6) };
            factors[3 * i] = Scale[a] / levels[i];
            factors[3 * i + 1] = Scale[b] / levels[i];
            factors[3 * i + 2] = Scale[c] / levels[i];
        }
        for (int group = 0; group < 12; group++)
        {
            Array.Clear(bands);
            for (int i = 0; i < levels.Length; i++)
            {
                int steps = levels[i];
                if (steps == 0) continue;
                double factor = factors[3 * i + group / 4];
                int grouped = steps switch { 3 => 5, 5 => 7, 9 => 10, _ => 0 };
                int word = bits.Read(grouped);
                int width = BitOperations.Log2((uint)steps) + 1;
                for (int j = 0; j < 3; j++)
                {
                    int value = grouped == 0 ? bits.Read(width) : word % steps;
                    if (grouped != 0) word /= steps;
                    bands[64 * j + (i % 2) * 32 + i / 2] = (value - steps / 2) * factor;
                }
            }
            for (int j = 0; j < 3; j++)
            {
                head = (head - 64) & 1023;
                for (int channel = 0; channel < 2; channel++)
                    Synthesize(bands.AsSpan(64 * j + 32 * channel, 32), history.AsSpan(1024 * channel, 1024),
                        pcm[((group * 3 + j) * 64 + channel)..]);
            }
        }
    }

    private void Synthesize(ReadOnlySpan<double> input, Span<double> delay, Span<short> output)
    {
        // Fold the 32 cosine sums into the 64 positions of the polyphase synthesis bank.
        Span<double> sums = stackalloc double[32];
        for (int i = 0; i < 32; i++)
        {
            var sum = Vector<double>.Zero;
            for (int k = 0; k < 32; k += Vector<double>.Count)
                sum += new Vector<double>(input[k..]) * new Vector<double>(Cosines, i * 32 + k);
            sums[i] = Vector.Sum(sum);
        }
        for (int i = 0; i < 64; i++)
            delay[head + i] = i switch { < 16 => sums[i + 16], 16 => 0, < 48 => -sums[48 - i], _ => -sums[i - 48] };

        for (int i = 0; i < 32; i++)
        {
            double sample = 0;
            for (int j = 0; j < 8; j++)
            {
                int pos = (head + j * 128 + i) & 1023;
                sample += delay[pos] * Window[j * 64 + i] + delay[(pos + 96) & 1023] * Window[j * 64 + 32 + i];
            }
            output[i * 2] = (short)Math.Clamp(Math.Round(sample), short.MinValue, short.MaxValue);
        }
    }
}
