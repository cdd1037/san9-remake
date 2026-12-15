namespace San9.Rendering;

/// <summary>Prepare one ink mask and a wider contrasting backing before projecting the character.</summary>
public sealed record FlagInk(int Side, double Size, double Gamma, byte[] Ink, byte[] Backing)
{
    public static FlagInk Create(byte[] alpha, int width, int height, int emSize = 0)
    {
        if (width <= 0 || height <= 0 || alpha.Length != width * height) throw new ArgumentException("Invalid character raster.");
        int size = Math.Max(width, height);
        int pad = (size + 5) / 6, side = size + pad * 2;
        byte[] source = new byte[side * side];
        for (int y = 0; y < height; y++)
            alpha.AsSpan(y * width, width).CopyTo(source.AsSpan((y + (side - height) / 2) * side + (side - width) / 2));
        // Measure after the nominal stroke. Closely spaced strokes can merge at flag size.
        int nominal = Math.Max(1, (int)Math.Round(size * .016));
        var standard = Expand(source, side, nominal);
        double density = standard.Sum(b => (double)b) / (255d * Math.Pow(size + nominal * 2, 2));
        double thin = Math.Clamp((.24 - density) / .12, 0, 1);
        double dense = Math.Clamp((density - .282) / .095, 0, 1);
        int stroke = Math.Max(1, (int)Math.Round(size * (.016 + .012 * thin - .009 * dense)));
        var ink = stroke == nominal ? standard : Expand(source, side, stroke);
        var backing = Expand(ink, side, Math.Max(1, (int)Math.Round(size * .101)));
        double extent = (size + stroke * 2) / (1 + .055 * thin + .043 * dense);
        // Compensate for broad typefaces and nearly square silhouettes without shrinking sparse characters.
        double area = 255 * extent * extent;
        double fill = backing.Sum(b => (double)b) / area;
        double fit = Math.Clamp((fill - .96) * .29, 0, .11);
        double gamma = Math.Clamp(.70 + (ink.Sum(b => (double)b) / area - .36) * 1.75, .60, 1.04);
        // A compact character should retain some of its side bearings after the font atlas crops it.
        double fitted = Math.Max(extent * (1 + fit), emSize * .875);
        return new(side, fitted, gamma, ink, backing);
    }

    private static byte[] Expand(byte[] input, int side, int radius)
    {
        byte[] buffer = new byte[input.Length], result = new byte[input.Length];
        for (int pass = 0; pass < 2; pass++)
        {
            var src = pass == 0 ? input : buffer;
            var dst = pass == 0 ? buffer : result;
            for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                byte peak = 0;
                for (int i = Math.Max(x - radius, 0); i <= Math.Min(x + radius, side - 1); i++)
                    peak = Math.Max(peak, src[y * side + i]);
                dst[x * side + y] = peak;
            }
        }
        return result;
    }
}
