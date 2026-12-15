using static San9.Content.Interface.FlagPattern;

namespace San9.Rendering;

/// <summary>Shared four-phase motion in local cloth coordinates, independent of the selected font.</summary>
internal static partial class FlagMotion
{
    // Each pair is a center and a full span in hundredths of a pixel, every two rows or columns.
    private readonly record struct Axis(int Start, short[] Points);
    private sealed record Warp(Axis Horizontal, Axis Vertical)
    {
        public Projection Sample(int scale) => new(Strips(Horizontal, Height, scale), Strips(Vertical, Width, scale));
    }

    internal sealed record Projection(Strip[] Horizontal, Strip[] Vertical);
    internal sealed record Pose(int Row, int Phase, Projection DarkInk, Projection LightInk, Projection Backing, byte[] Coverage);

    internal const int Samples = 5;
    internal readonly record struct Strip(double Center, double Scale);

    // Interpolate once per subpixel strip, outside the per-pixel sampling loop.
    private static Strip[] Strips(Axis axis, int count, int scale)
    {
        int samplesPerUnit = Samples * scale;
        var result = new Strip[count * samplesPerUnit];
        var points = axis.Points;
        int last = points.Length / 2 - 1;
        for (int i = 0; i < result.Length; i++)
        {
            double pos = Math.Clamp(((i + .5) / samplesPerUnit - .5 - axis.Start) / 2, 0, last);
            int a = 2 * (int)pos, b = Math.Min(a + 2, 2 * last);
            double t = pos - (int)pos;
            double center = points[a] + t * (points[b] - points[a]);
            double extent = points[a + 1] + t * (points[b + 1] - points[a + 1]);
            result[i] = new(center / 100, 100 / extent);
        }
        return result;
    }

    // The usable part of a fold is bounded by two edges per scanline, in tenths of a pixel.
    private readonly record struct Bounds(int Start, short[] Edges)
    {
        public double Margin(int line, int pixel)
        {
            int i = 2 * Math.Clamp(line - Start, 0, Edges.Length / 2 - 1);
            return Math.Min(pixel + .5 - Edges[i] * .1, Edges[i + 1] * .1 - pixel - .5);
        }
    }

    private sealed record Preset(Warp DarkInk, Warp LightInk, Warp Backing, Bounds Rows, Bounds Columns)
    {
        public Pose Sample(int scale, int row, int phase)
        {
            var dark = DarkInk.Sample(scale);
            var light = LightInk.Sample(scale);
            var backing = Backing.Sample(scale);
            AlignInk(dark.Horizontal, light.Horizontal, backing.Horizontal);
            AlignInk(dark.Vertical, light.Vertical, backing.Vertical);
            return new(row, phase, dark, light, backing, Clip(scale));
        }

        // Keep the wider dark strokes inside the plate. The light strokes track the fold
        // more closely, so retain some of their motion when centering the dark variant.
        private static void AlignInk(Strip[] dark, Strip[] light, Strip[] backing)
        {
            for (int i = 0; i < dark.Length; i++)
            {
                var d = dark[i];
                var l = light[i];
                double center = backing[i].Center;
                dark[i] = new(.32 * d.Center + .24 * l.Center + .44 * center, d.Scale * 1.015);
                light[i] = new(.72 * l.Center + .28 * center, l.Scale);
            }
        }

        private byte[] Clip(int scale)
        {
            byte[] coverage = new byte[Width * Height];
            for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                double margin = Math.Min(Rows.Margin(y, x), Columns.Margin(x, y));
                coverage[y * Width + x] = (byte)Math.Round(255 * Math.Clamp(.58 + margin / 1.7, 0, 1));
            }
            if (scale == 1) return coverage;
            int width = Width * scale, height = Height * scale;
            byte[] clip = new byte[width * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                clip[y * width + x] = SampleField(coverage, 0, Width, x, y, scale);
            return clip;
        }
    }

    // Sample the original cloth field at texel centers without bleeding into adjacent frames.
    public static byte SampleField(byte[] field, int start, int stride, int x, int y, int scale)
    {
        if (scale == 1) return field[start + y * stride + x];
        double u = Math.Clamp((x + .5) / scale - .5, 0, Width - 1);
        double v = Math.Clamp((y + .5) / scale - .5, 0, Height - 1);
        int left = (int)u, right = Math.Min(left + 1, Width - 1);
        int top = (int)v, bottom = Math.Min(top + 1, Height - 1);
        double Line(int row)
        {
            int offset = start + row * stride;
            return field[offset + left] * (1 - (u - left)) + field[offset + right] * (u - left);
        }
        return (byte)Math.Round(Line(top) * (1 - (v - top)) + Line(bottom) * (v - top));
    }

    // Both densities sample the same motion curves. Initialize each only on first use.
    private static readonly Lazy<Pose[]> Single = new(() => Sample(1));
    private static readonly Lazy<Pose[]> Double = new(() => Sample(2));
    private static Pose[] Sample(int scale) =>
        Presets.SelectMany((row, r) => row.Select((p, phase) => p.Sample(scale, r, phase))).ToArray();

    public static ReadOnlySpan<Pose> ForScale(int scale) => scale switch
    {
        1 => Single.Value,
        2 => Double.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(scale))
    };
}
