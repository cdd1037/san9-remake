namespace San9.Core.Simulation;

/// <summary>Calendar years have no zero. The continuous index starts at zero in year 1.</summary>
public static class GameYear
{
    internal static long Index(int year) => year switch
    {
        0 => throw new ArgumentOutOfRangeException(nameof(year)),
        > 0 => year - 1,
        _ => year
    };

    public static long Add(int year, int offset)
    {
        long index = Index(year) + offset;
        return index < 0 ? index : index + 1;
    }

    public static long InclusiveYears(int start, int end) => Index(end) - Index(start) + 1;
}
