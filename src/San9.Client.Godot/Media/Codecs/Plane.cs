// SPDX-License-Identifier: LGPL-2.1-or-later
namespace San9.Client.Godot.Media;

internal sealed class Plane(int width, int height)
{
    public int Stride { get; } = width / 8 + 1;
    public int[] Samples { get; } = new int[width * height];
    public int[] Dc { get; } = new int[(width / 8 + 1) * (height / 8 + 1)];
    public bool[] Intra { get; } = new bool[(width / 8 + 1) * (height / 8 + 1)];
    public void Reset(int borderDc)
    {
        Array.Fill(Dc, borderDc);
        Array.Clear(Intra);
    }
    public byte[] Coded { get; } = new byte[(width / 8 + 1) * (height / 8 + 1)];
    public int[] Edges { get; } = new int[(width / 8 + 1) * (height / 8 + 1) * 16];

    // Integer inverse transform basis, in spatial output order.
    internal static readonly int[,] Basis = {
        {12,16,16,15,12,9,6,4}, {12,15,6,-4,-12,-16,-16,-9},
        {12,9,-6,-16,-12,4,16,15}, {12,4,-16,-9,12,15,-6,-16},
        {12,-4,-16,9,12,-15,-6,16}, {12,-9,-6,16,-12,-4,16,-15},
        {12,-15,6,4,-12,16,-16,9}, {12,-16,16,-15,12,-9,6,-4}
    };

    public void Put(int x, int y, ReadOnlySpan<int> block, bool dcOnly)
    {
        Span<int> temp = stackalloc int[64];
        if (dcOnly)
        {
            int dc = (12 * block[0] + 4) >> 3;
            for (int row = 0; row < 8; row++)
                Samples.AsSpan((y + row) * width + x, 8).Fill((12 * dc + 64 + (row >= 4 ? 1 : 0)) >> 7);
            return;
        }
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
            {
                int sum = 4;
                for (int k = 0; k < 8; k++) sum += Basis[col, k] * block[row * 8 + k];
                temp[row * 8 + col] = sum >> 3;
            }
        for (int row = 0; row < 8; row++)
            for (int col = 0; col < 8; col++)
            {
                int sum = row >= 4 ? 65 : 64;
                for (int k = 0; k < 8; k++) sum += Basis[row, k] * temp[k * 8 + col];
                Samples[(y + row) * width + x + col] = sum >> 7;
            }
    }

    public void FilterOverlap(bool intraOnly = false)
    {
        for (int x = 8; x < width; x += 8)
            for (int y = 0; y < height; y += 8)
            {
                int slot = (y / 8 + 1) * Stride + x / 8 + 1;
                if (intraOnly && !(Intra[slot] && Intra[slot - 1])) continue;
                for (int k = 0; k < 8; k++) FilterEdge((y + k) * width + x, 1, k);
            }
        for (int y = 8; y < height; y += 8)
            for (int x = 0; x < width; x += 8)
            {
                int slot = (y / 8 + 1) * Stride + x / 8 + 1;
                if (intraOnly && !(Intra[slot] && Intra[slot - Stride])) continue;
                for (int k = 0; k < 8; k++) FilterEdge(y * width + x + k, width, k);
            }
    }

    public void WriteIntra(Span<byte> output)
    {
        for (int y = 0; y < height; y += 8)
            for (int x = 0; x < width; x += 8)
            {
                if (!Intra[(y / 8 + 1) * Stride + x / 8 + 1]) continue;
                for (int row = 0; row < 8; row++)
                    for (int pos = (y + row) * width + x, end = pos + 8; pos < end; pos++)
                        output[pos] = (byte)Math.Clamp(Samples[pos] + 128, 0, 255);
            }
    }

    private void FilterEdge(int index, int step, int parity)
    {
        int a = Samples[index - 2 * step], b = Samples[index - step];
        int c = Samples[index], d = Samples[index + step];
        int outer = a - d, inner = outer + b - c;
        int rounding = 4 - (parity & 1);
        Samples[index - 2 * step] = (8 * a - outer + rounding) >> 3;
        Samples[index - step] = (8 * b - inner + 7 - rounding) >> 3;
        Samples[index] = (8 * c + inner + rounding) >> 3;
        Samples[index + step] = (8 * d + outer + 7 - rounding) >> 3;
    }
}
