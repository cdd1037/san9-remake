namespace San9.Core.Domain;

/// <summary>Existing slot IDs stay stable. A separate tag keeps RGB black distinct from slot zero.</summary>
public static class ForceColors
{
    public const int BuiltInCount = 50;
    public const int Neutral = BuiltInCount;
    private const int Tag = 1 << 24;
    public static bool IsRgb(int code) => code is >= Tag and < 2 * Tag;
    public static bool IsSelectable(int code) => code is >= 0 and < BuiltInCount || IsRgb(code);
    public static bool IsValid(int code) => code == Neutral || IsSelectable(code);
    public static int FromRgb(int rgb) => rgb is >= 0 and < Tag ? Tag | rgb : throw new ArgumentOutOfRangeException(nameof(rgb));
    public static int Rgb(int code) => IsRgb(code) ? code - Tag : throw new ArgumentOutOfRangeException(nameof(code));
    public static string Label(int code) => IsRgb(code) ? $"#{Rgb(code):X6}" : code.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static int Next(IReadOnlySet<int> used)
    {
        for (int i = 0; i < BuiltInCount; ++i)
            if (!used.Contains(i)) return i;
        // Odd stride visits every RGB value once, independently of simulation RNG and identity.
        for (int i = 0, rgb = 0x21b697; i < Tag; ++i, rgb = (rgb + 0x9e3779) & 0xffffff)
            if (!used.Contains(FromRgb(rgb))) return FromRgb(rgb);
        return 0;
    }
}
