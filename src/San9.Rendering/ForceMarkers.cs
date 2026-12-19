using San9.Content.Images;

namespace San9.Rendering;

public enum ForceMarker { City, Facility, Unit, Information }

/// <summary>Draw the map markers and the four states of the information button from a single RGB color.</summary>
public static class ForceMarkers
{
    public static PngImage Draw(ForceMarker shape, int rgb, int frame = 0)
    {
        if ((uint)rgb > 0xffffff || (uint)frame > 3) throw new ArgumentOutOfRangeException();
        int n = shape switch { ForceMarker.City => 16, ForceMarker.Facility => 12, ForceMarker.Unit => 8, _ => 24 };
        byte[] pixels = new byte[n * n * 4];
        int red = rgb >> 16, green = (rgb >> 8) & 255, blue = rgb & 255;
        int peak = Math.Max(1, Math.Max(red, Math.Max(green, blue)));
        double chroma = 0, boost = 0, innerPeak = 255;
        if (shape != ForceMarker.Information)
        {
            // Leave some white in the rim for low-luma colors and those with little headroom.
            double luma = .299 * red + .587 * green + .114 * blue;
            double tint = 1 - Math.Max(.55 - luma / peak, .9 * Math.Pow(peak / 255d, 5));
            // Lift reds and magentas. Strengthen cyan only where green and blue track together.
            double redBias = tint * Math.Max(0, red - green) / 255;
            double cyanBias = tint * Math.Max(0, Math.Min(green, blue) - red - Math.Abs(green - blue)) / 255;
            boost = Math.Min(.24, .38 * redBias + cyanBias);
            chroma = tint * (1 + 4 * cyanBias) * 255 / Math.Max(peak, 112);
            // Near white, use a silver inner lip to separate the rim from the face.
            int minimum = Math.Min(red, Math.Min(green, blue));
            innerPeak -= 1.5 * Math.Max(0, minimum - 208);
        }

        byte Channel(int c, double t, double highlight)
        {
            double target = t < 0 ? 0 : Math.Max(0, highlight - (peak - c) * chroma);
            return (byte)Math.Round(c + (target - c) * Math.Abs(t));
        }
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            int a = Math.Min(x, n - 1 - x), b = Math.Min(y, n - 1 - y), edge = Math.Min(a, b);
            int p = (y * n + x) * 4;
            double t;
            switch (shape)
            {
                case ForceMarker.City:
                    if (a + b == 0) continue;
                    t = edge switch
                    {
                        0 => -.61, 1 => a == b ? 0 : -.25, 2 when a == b => 0,
                        2 => .38,
                        3 => .64,
                        _ when a + b == 8 => .38,
                        _ => 0
                    };
                    break;
                case ForceMarker.Facility:
                    if (edge == 0 || a + b == 2) continue;
                    t = edge == 1 ? -.62 : a + b == 4 ? 0 : edge == 2 || a + b == 6 ? .56 : 0;
                    break;
                case ForceMarker.Unit:
                    if (edge == 0) continue;
                    t = edge == 1 ? -.47 : edge == 2 ? .59 : 0;
                    break;
                case ForceMarker.Information:
                    bool pressed = frame == 2, hover = frame == 1;
                    if (edge < 2 && !pressed && !hover) continue;
                    if (edge < 4 || frame == 3)
                    {
                        byte gray = edge switch { < 2 => 235, 2 => 8, 3 => 60, _ => 135 };
                        pixels[p] = pixels[p + 1] = pixels[p + 2] = gray;
                        pixels[p + 3] = edge < 2 ? (byte)110 : (byte)255;
                        continue;
                    }
                    int u = x - (pressed ? 1 : 0), v = y - (pressed ? 1 : 0);
                    int side = Math.Min(Math.Min(u, v), Math.Min(23 - u, 23 - v));
                    double face = pressed ? .34 : hover ? .39 : 0;
                    if (side < 4) t = -.94;
                    else if (side >= 8) t = face;
                    else if (side == v) t = hover || pressed ? .67 : .49;
                    else if (side == u) t = hover || pressed ? .57 : .34;
                    else if (side == 23 - u) t = pressed ? .17 : hover ? -.21 : -.46;
                    else t = pressed ? .04 : hover ? -.33 : -.56;
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(shape));
            }
            if (t > 0) t += boost;
            double highlight = shape == ForceMarker.City && edge == 2 ? 255 : innerPeak;
            pixels[p] = Channel(red, t, highlight);
            pixels[p + 1] = Channel(green, t, highlight);
            pixels[p + 2] = Channel(blue, t, highlight);
            pixels[p + 3] = 255;
        }
        return new(n, n, 4, pixels);
    }
}
