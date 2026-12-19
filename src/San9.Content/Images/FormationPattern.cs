namespace San9.Content.Images;

/// <summary>Normalizes new artwork for storage and existing shared images for display.</summary>
public static class FormationPattern
{
    public const int Width = 432, Height = 264;

    public static PngImage Prepare(PngImage source)
    {
        source.Validate();
        int w = source.Width, h = source.Height;
        var pixels = source.Channels == 1 ? source.Pixels : ToGray(source);
        int left = w, right = 0, top = h, bottom = 0;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (pixels[y * w + x] == 0) continue;
            left = Math.Min(left, x); right = Math.Max(right, x + 1);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1);
        }
        if (right == 0) throw new InvalidDataException("未发现可见阵纹，请检查图片的底色和透明度。");
        var cropped = new PngImage(w, h, 1, pixels).Crop(left, top, right - left, bottom - top);
        if (cropped.Width <= Width && cropped.Height <= Height) return cropped;
        double scale = Math.Min((double)Width / cropped.Width, (double)Height / cropped.Height);
        int width = Math.Max(1, (int)Math.Round(cropped.Width * scale));
        int height = Math.Max(1, (int)Math.Round(cropped.Height * scale));
        var result = Array.ConvertAll(Fit(cropped, width, height, 0), ink => (byte)Math.Clamp(MathF.Round(ink * 255), 0, 255));
        if (!result.AsSpan().ContainsAnyExcept((byte)0)) throw new InvalidDataException("缩小后阵纹不可见，请加粗主体。");
        return new(width, height, 1, result);
    }

    private static byte[] ToGray(PngImage source)
    {
        var rgb = source.Pixels;
        var gray = new byte[source.Width * source.Height];
        bool transparent = false;
        if (source.Channels == 4)
            for (int i = 3; i < rgb.Length; i += 4)
                if (rgb[i] != 255) { transparent = true; break; }

        // Opaque artwork assumes a white background. Preserve pale details inside a cutout.
        for (int j = 0, i = 0; j < gray.Length; j++, i += source.Channels)
        {
            int light = (54 * rgb[i] + 183 * rgb[i + 1] + 19 * rgb[i + 2] + 128) / 256;
            gray[j] = transparent ? (byte)((255 - light * 2 / 3) * rgb[i + 3] / 255) : (byte)(255 - light);
        }
        return gray;
    }

    // Integrate source pixels over each output pixel. Thin antialiased edges survive the 120px crop.
    public static float[] Fit(PngImage pattern, int width, int height, int margin)
    {
        var pixels = pattern.Pixels;
        int w = pattern.Width, h = pattern.Height;
        if (pattern.Channels != 1) throw new InvalidDataException("阵纹需要单通道灰度图。");
        float step = Math.Max((float)w / (width - 2 * margin), (float)h / (height - 2 * margin));
        float startX = (w - width * step) / 2, startY = (h - height * step) / 2;
        var mask = new float[width * height];
        for (int y = margin; y < height - margin; y++)
        for (int x = margin; x < width - margin; x++)
        {
            float x0 = startX + x * step, x1 = x0 + step, y0 = startY + y * step, y1 = y0 + step;
            float sum = 0;
            for (int sy = Math.Max(0, (int)y0); sy < h && sy < y1; sy++)
            for (int sx = Math.Max(0, (int)x0); sx < w && sx < x1; sx++)
                sum += pixels[sy * w + sx] * (Math.Min(sx + 1, x1) - Math.Max(sx, x0))
                    * (Math.Min(sy + 1, y1) - Math.Max(sy, y0));
            mask[y * width + x] = sum / (255 * step * step);
        }
        return mask;
    }
}
