using San9.Content.Images;
using San9.Content.Interface;
using static San9.Content.Interface.FlagPattern;
using static San9.Rendering.FlagMotion;

namespace San9.Rendering;

/// <summary>One generated atlas holds all phases and facings of a single layer. Building flags reuse rows 1 and 5.</summary>
public static class FlagFrames
{
    public const int CellWidth = 68, CellHeight = 52;
    public const int AtlasWidth = CellWidth * Frames, AtlasHeight = CellHeight * Rows;
    private static PngImage Atlas() => new(AtlasWidth, AtlasHeight, 4, new byte[AtlasWidth * AtlasHeight * 4]);

    private static int Offset(FlagDirection d, int row, int phase, int x, int y) =>
        4 * ((CellHeight * row + d.Y + y) * AtlasWidth + phase * CellWidth + d.X + x);

    public static PngImage Cloth(FlagPattern pattern, int rgb, bool gold, byte[]? dye = null)
    {
        var atlas = Atlas();
        var pixels = atlas.Pixels;
        byte[] tones = new byte[256 * 3];
        for (int shade = 1; shade < 256; shade++)
        {
            double level = Math.Clamp(shade * DyeSteps / 256d - .5, 0, DyeSteps - 1);
            int a = (int)level, b = Math.Min(a + 1, DyeSteps - 1);
            double light = dye is null ? Math.Pow(shade / 128d, 1.42) : 0;
            for (int channel = 0; channel < 3; channel++)
            {
                double lit;
                if (dye is null)
                {
                    double value = ((rgb >> (16 - 8 * channel)) & 255) * .94 + 3;
                    lit = light <= 1 ? value * light : value + (light - 1) * (.48 * value + 19);
                }
                else
                {
                    int from = dye[3 * a + channel];
                    lit = from + (level - a) * (dye[3 * b + channel] - from);
                }
                tones[3 * shade + channel] = (byte)Math.Clamp(Math.Round(lit), 0, 255);
            }
        }
        for (int i = 0; i < pattern.Shade.Length; i++)
        {
            int shade = pattern.Shade[i];
            if (shade == 0) continue;
            int row = i / Stride / Height;
            int p = Offset(pattern.Directions[row], row, i % Stride / Width, i % Width, i / Stride % Height);
            var tint = gold && pattern.Trim[3 * i] != 0 ? pattern.Trim.AsSpan(3 * i, 3) : tones.AsSpan(3 * shade, 3);
            tint.CopyTo(pixels.AsSpan(p, 3));
            pixels[p + 3] = 255;
        }
        return atlas;
    }

    public static PngImage Letter(FlagPattern pattern, FlagInk stamp, bool reversed,
        (int Row, int Phase)? sample = null, int scale = 2)
    {
        var motion = ForScale(scale);
        // At double density fewer texels straddle a stroke. Recover weight at the edges
        // without widening the backing or filling gaps between strokes.
        double gamma = stamp.Gamma * ((scale, reversed) switch
        {
            (2, false) => .77,
            (2, true) => .91,
            (1, false) => .97,
            _ => 1
        });
        int letterWidth = Width * scale, letterHeight = Height * scale;
        int width = (sample is null ? AtlasWidth : CellWidth) * scale;
        int height = (sample is null ? AtlasHeight : CellHeight) * scale;
        var pixels = new byte[width * height * 4];
        Span<byte> ink = stackalloc byte[letterWidth * letterHeight];
        Span<byte> backing = stackalloc byte[letterWidth * letterHeight];

        foreach (var pose in motion)
        {
            if (sample is { } selected && selected != (pose.Row, pose.Phase)) continue;
            var d = pattern.Directions[pose.Row];
            int left = (d.X + (sample is null ? pose.Phase * CellWidth : 0)) * scale;
            int top = (d.Y + (sample is null ? pose.Row * CellHeight : 0)) * scale;
            int shadeStart = pose.Row * Height * Stride + pose.Phase * Width;
            Project(reversed ? pose.LightInk : pose.DarkInk, pose.Coverage, stamp, stamp.Ink, ink, scale);
            Project(pose.Backing, pose.Coverage, stamp, stamp.Backing, backing, scale);
            for (int y = 0; y < letterHeight; y++)
            for (int x = 0; x < letterWidth; x++)
            {
                int i = y * letterWidth + x;
                if (pose.Coverage[i] == 0) continue;
                int shade = SampleField(pattern.Shade, shadeStart, Stride, x, y, scale);
                if (shade == 0) continue;
                double coverage = Math.Clamp((Math.Pow(ink[i] / 255d, gamma) - .46) * 1.22 + .46, 0, 1);
                int rim = Rim(ink, x, y, scale);
                int alpha = Math.Max((int)Math.Round(255 * coverage), Math.Max(backing[i], rim) * pose.Coverage[i] / 255);
                if (alpha == 0) continue;
                // Keep white strokes bright, but let the broad white backing follow cloth shading.
                double white = !reversed && scale == 2
                    ? Math.Clamp(225 + (shade - 128) * 1.06, 154, 244)
                    : Math.Clamp(235 + (shade - 128) * .88, 148, 255);
                if (!reversed) white -= (scale == 2 ? 22 : 14) * (1 - rim / 255d);
                int p = 4 * ((top + y) * width + left + x);
                pixels[p] = pixels[p + 1] = pixels[p + 2] = (byte)Math.Round(8 + (white - 8) * (reversed ? coverage : 1 - coverage));
                pixels[p + 3] = (byte)alpha;
            }
        }
        return new(width, height, 4, pixels);
    }

    // Keep one logical pixel of contrast around strokes exposed by the moving backing.
    private static int Rim(ReadOnlySpan<byte> ink, int x, int y, int scale)
    {
        int width = Width * scale, i = y * width + x;
        int rim = ink[i];
        if (x < scale || x + scale >= width || y < scale || y + scale >= Height * scale) return rim;
        for (int step = 1; step <= scale; step++)
        {
            rim = Math.Max(rim, Math.Max(ink[i - step], ink[i + step]));
            rim = Math.Max(rim, Math.Max(ink[i - step * width], ink[i + step * width]));
        }
        return rim;
    }

    private static void Project(Projection projection, byte[] coverage, FlagInk stamp, byte[] mask, Span<byte> result, int scale)
    {
        int letterWidth = Width * scale, letterHeight = Height * scale;
        var horizontal = projection.Horizontal;
        var vertical = projection.Vertical;
        result.Clear();
        for (int y = 0; y < letterHeight; y++)
        for (int x = 0; x < letterWidth; x++)
        {
            int i = y * letterWidth + x;
            if (coverage[i] == 0) continue;
            int sum = 0;
            for (int sy = 0; sy < Samples; sy++)
            {
                var h = horizontal[y * Samples + sy];
                double py = (y + (sy + .5) / Samples) / scale;
                for (int sx = 0; sx < Samples; sx++)
                {
                    var v = vertical[x * Samples + sx];
                    double px = (x + (sx + .5) / Samples) / scale;
                    int u = (int)Math.Floor(stamp.Side * .5 + (px - h.Center) * h.Scale * stamp.Size);
                    int z = (int)Math.Floor(stamp.Side * .5 + (py - v.Center) * v.Scale * stamp.Size);
                    if ((uint)u < stamp.Side && (uint)z < stamp.Side) sum += mask[z * stamp.Side + u];
                }
            }
            result[i] = (byte)((sum + Samples * Samples / 2) / (Samples * Samples));
        }
    }
}
