// SPDX-License-Identifier: LGPL-2.1-or-later
namespace San9.Client.Godot.Media;

internal sealed partial class WmvPicture
{
    private void Compensate(byte[] reference, byte[] output, int width, int height, int mx, int my, Vector mv, int rounding)
    {
        SampleBlock(reference, output, 0, width, height, mx * 16, my * 16, 16, mv,
            motion != MotionMode.Bilinear, rounding);
        Vector uv = new(ChromaComponent(mv.X), ChromaComponent(mv.Y));
        if (uv == default) return;
        int size = width * height;
        SampleBlock(reference, output, size, width / 2, height / 2, mx * 8, my * 8, 8, uv, false, rounding);
        SampleBlock(reference, output, size + size / 4, width / 2, height / 2, mx * 8, my * 8, 8, uv, false, rounding);
    }

    private static int ChromaComponent(int v) => (v + ((v & 3) == 3 ? 1 : 0)) >> 1;

    private static void SampleBlock(byte[] reference, byte[] output, int offset, int width, int height,
        int dx, int dy, int size, Vector mv, bool multiTap, int rounding)
    {
        int sx = Math.Clamp(dx + (mv.X >> 2), -size, width);
        int sy = Math.Clamp(dy + (mv.Y >> 2), -size, height);
        int fx = mv.X & 3, fy = mv.Y & 3;
        if (fx == 0 && fy == 0 && sx >= 0 && sx + size <= width)
        {
            for (int row = 0; row < size; row++)
                reference.AsSpan(offset + Math.Clamp(sy + row, 0, height - 1) * width + sx, size)
                    .CopyTo(output.AsSpan(offset + (dy + row) * width + dx));
            return;
        }
        int At(int x, int y) => reference[offset + Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1)];
        int Vertical(int x, int y) => Filter(fy, At(x, y - 1), At(x, y), At(x, y + 1), At(x, y + 2));
        int Horizontal(int x, int y) => Filter(fx, At(x - 1, y), At(x, y), At(x + 1, y), At(x + 2, y));
        int shift = ((fx == 2 ? 1 : 5) + (fy == 2 ? 1 : 5)) / 2;
        // Both directions: keep intermediate precision before the horizontal pass.
        Span<int> vertical = stackalloc int[19];
        for (int row = 0; row < size; row++)
        {
            int y = sy + row;
            if (multiTap && fx != 0 && fy != 0)
                for (int i = 0; i < size + 3; i++)
                    vertical[i] = (Vertical(sx + i - 1, y) + (1 << (shift - 1)) + rounding - 1) >> shift;
            for (int col = 0; col < size; col++)
            {
                int x = sx + col;
                int value;
                if (!multiTap)
                    value = ((4 - fx) * ((4 - fy) * At(x, y) + fy * At(x, y + 1))
                        + fx * ((4 - fy) * At(x + 1, y) + fy * At(x + 1, y + 1)) + 8 - rounding) >> 4;
                else if (fy == 0 && fx == 0) value = At(x, y);
                else if (fy == 0) value = RoundFilter(Horizontal(x, y), fx, rounding);
                else if (fx == 0) value = RoundFilter(Vertical(x, y), fy, 1 - rounding);
                else value = (Filter(fx, vertical[col], vertical[col + 1], vertical[col + 2], vertical[col + 3])
                    + 64 - rounding) >> 7;
                output[offset + (dy + row) * width + dx + col] = (byte)Math.Clamp(value, 0, 255);
            }
        }
    }

    private static int FilterShift(int phase) => phase == 2 ? 4 : 6;
    private static int RoundFilter(int value, int phase, int subtract) =>
        (value + (1 << (FilterShift(phase) - 1)) - subtract) >> FilterShift(phase);
    private static int Filter(int phase, int a, int b, int c, int d) => phase switch
    {
        1 => -4 * a + 53 * b + 18 * c - 3 * d,
        2 => -a + 9 * b + 9 * c - d,
        3 => -3 * a + 18 * b + 53 * c - 4 * d,
        _ => throw new InvalidOperationException("Integer phase does not require a filter.")
    };
}
