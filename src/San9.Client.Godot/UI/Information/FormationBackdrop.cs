using Godot;
using San9.Content.Images;
using San9.Content.Scenarios;

namespace San9.Client.Godot;

/// <summary>Shared board lighting, independent of the geometry and the member cards.</summary>
internal sealed class FormationBackdrop(bool mini = false) : IDisposable
{
    private sealed record Surface(int Width, int Height, int Stroke, int Rim)
    {
        public readonly Lazy<float[]> Light = new(() => Lighting(Width, Height));
    }

    private static readonly Surface Wide = new(FormationPattern.Width, FormationPattern.Height, 2, 21);
    private static readonly Surface Small = new(120, 120, 1, 9);
    private readonly Surface _surface = mini ? Small : Wide;
    private ImageTexture? _texture;
    private FormationPresentation? _layout;
    private PngImage? _pattern;
    private float[]? _mask;

    public void Draw(CanvasItem canvas, Rect2 rect, FormationPresentation layout, PngImage? pattern = null)
    {
        if (_texture is null || _layout != layout || _pattern != pattern)
        {
            using var image = Image.CreateFromData(_surface.Width, _surface.Height, false,
                Image.Format.Rgb8, Pixels(layout, pattern));
            if (_texture is null) _texture = ImageTexture.CreateFromImage(image);
            else _texture.Update(image);
            _layout = layout;
        }
        canvas.DrawTextureRect(_texture, rect, false);
    }

    public void Dispose()
    {
        _texture?.Dispose();
        _texture = null;
    }

    internal byte[] Pixels(FormationPresentation layout, PngImage? pattern = null)
    {
        var (width, height, stroke, rimWidth) = _surface;
        var light = _surface.Light.Value;
        if (pattern != _pattern)
        {
            _pattern = pattern;
            _mask = _pattern is null ? null : FormationPattern.Fit(_pattern, width, height, _surface == Small ? 3 : 8);
        }
        var pixels = new byte[width * height * 3];
        var columns = Cells(width, layout.Columns).ToArray();
        foreach (var (row, y0, y1) in Cells(height, layout.Rows))
        foreach (var (column, x0, x1) in columns)
        {
            bool lit = layout.Slots.Contains(new FormationSlot(column, row));
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int left = x - x0, right = x1 - x - 1, top = y - y0, bottom = y1 - y - 1;
                int i = y * width + x;
                float depth = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
                float rim = Math.Max(0, 1 - depth / rimWidth);
                rim *= rim;
                float r = lit ? 66 + light[i] - 22 * rim : 25 + light[i] * .60f;
                float g = lit ? 60 + light[i] + 42 * rim : 18 + light[i] * .42f;
                float b = lit ? 55 + light[i] + 25 * rim : 17 + light[i] * .40f;
                if (_mask is not null)
                {
                    float ink = _mask[i];
                    r += ink * ((lit ? 160 : 126) + light[i] * 1.6f - r);
                    g += ink * (lit ? 9 : 5);
                    b += ink * (lit ? 8 : 4);
                }
                if (right < stroke || bottom < stroke || left < stroke - 1 || top < stroke - 1)
                    r = g = b = 6;
                else if (top < 2 * stroke - 1 || left < stroke)
                {
                    float gleam = top < 2 * stroke - 1 ? 44 : 18;
                    r += gleam; g += gleam; b += gleam * .86f;
                }
                pixels[i * 3] = Channel(r);
                pixels[i * 3 + 1] = Channel(g);
                pixels[i * 3 + 2] = Channel(b);
            }
        }
        return pixels;
    }

    private static byte Channel(float value) => (byte)Math.Clamp(value, 0, 255);

    // Use consecutive boundaries so fractional cell widths (e.g. five columns) leave no gaps.
    private static IEnumerable<(int Index, int Start, int End)> Cells(int length, int count)
    {
        int start = 0;
        while (start < length)
        {
            long index = (long)start * count / length;
            int end = (int)(((index + 1) * length + count - 1) / count);
            yield return ((int)index, start, end);
            start = end;
        }
    }

    private static float[] Lighting(int width, int height)
    {
        var field = new float[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float u = (x + .5f) / width, v = (y + .5f) / height;
            float dx = 2 * u - 1, dy = 2 * v - 1;
            float shade = 12 * dx * dx + 10 * dy * dy;
            field[y * width + x] = 9 - shade + 23 * Noise(u * 4, v * 3) + 13 * Noise(u * 12, v * 8)
                + 7 * Noise(u * 25, v * 16) + 4 * Grain(x, y);
        }
        return field;
    }

    private static float Noise(float x, float y)
    {
        int i = (int)x, j = (int)y;
        static float Smooth(float t) => t * t * (3 - 2 * t);
        float u = Smooth(x - i), v = Smooth(y - j);
        return (1 - v) * ((1 - u) * Grain(i, j) + u * Grain(i + 1, j))
            + v * ((1 - u) * Grain(i, j + 1) + u * Grain(i + 1, j + 1));
    }

    private static float Grain(int x, int y)
    {
        uint value = unchecked((uint)x * 374761393u + (uint)y * 668265263u);
        value = unchecked((value ^ (value >> 13)) * 1274126177u);
        return (value ^ (value >> 16)) / (float)uint.MaxValue - .5f;
    }
}
