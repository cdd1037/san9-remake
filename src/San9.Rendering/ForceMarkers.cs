using San9.Content.Images;

namespace San9.Rendering;

public enum ForceMarker { City, Facility, Unit, Information }

/// <summary>One pixel grid per shape. The dark-color lift affects highlights only.</summary>
public static class ForceMarkers
{
    public static PngImage Draw(ForceMarker shape, int rgb, int frame = 0)
    {
        if ((uint)rgb > 0xffffff || (uint)frame > 3) throw new ArgumentOutOfRangeException();
        int n = shape switch { ForceMarker.City => 16, ForceMarker.Facility => 12, ForceMarker.Unit => 8, _ => 24 };
        byte[] pixels = new byte[n * n * 4];
        int red = rgb >> 16, green = (rgb >> 8) & 255, blue = rgb & 255;
        double light = Math.Sqrt(.299 * red * red + .587 * green * green + .114 * blue * blue);
        double lift = .10 * Math.Clamp((145 - light) / 90, 0, 1);
        static byte Channel(int c, double t) => (byte)Math.Round(c + (t < 0 ? c : 255 - c) * t);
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
                        _ when edge < 4 || a + b == 8 => x + y < 15 ? .46 : .28,
                        _ => 0
                    };
                    break;
                case ForceMarker.Facility:
                    if (edge == 0 || a + b == 2) continue;
                    t = edge == 1 ? -.62 : a + b == 4 ? 0 : edge == 2 || a + b == 6 ? (x + y < 11 ? .47 : .29) : 0;
                    break;
                case ForceMarker.Unit:
                    if (edge == 0) continue;
                    t = edge == 1 ? -.55 : edge == 2 ? (x + y <= 7 ? .46 : .25) : 0;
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
                    else if (side == v) t = (hover || pressed ? .67 : .49) + lift * .6;
                    else if (side == u) t = (hover || pressed ? .57 : .34) + lift * .6;
                    else if (side == 23 - u) t = pressed ? .17 : hover ? -.21 : -.46;
                    else t = pressed ? .04 : hover ? -.33 : -.56;
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(shape));
            }
            if (shape != ForceMarker.Information && t > 0) t += lift * (t > .4 ? 1 : .65);
            pixels[p] = Channel(red, t);
            pixels[p + 1] = Channel(green, t);
            pixels[p + 2] = Channel(blue, t);
            pixels[p + 3] = 255;
        }
        return new(n, n, 4, pixels);
    }
}
