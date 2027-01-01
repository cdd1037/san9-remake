namespace San9.Client.Godot.Media;

internal sealed class Bits(ReadOnlyMemory<byte> data, int? length = null)
{
    private int position;
    private readonly int bitLength = length ?? checked(data.Length * 8);
    public int Remaining => bitLength - position;
    public int Read(int count)
    {
        if (count < 0 || count > 24 || count > Remaining)
            throw new InvalidDataException("Truncated media bitstream.");
        int value = 0;
        for (int end = position + count; position < end; position++)
            value = (value << 1) | ((data.Span[position >> 3] >> (7 - (position & 7))) & 1);
        return value;
    }

    public bool NextBit => Remaining > 0 && (data.Span[position >> 3] & (128 >> (position & 7))) != 0;

    public int Read012() => Read(1) == 0 ? 0 : 1 + Read(1);
}

internal sealed class Codebook
{
    private readonly Dictionary<int, int> symbols = [];

    public Codebook(int[] pairs)
    {
        for (int i = 0; i < pairs.Length; i += 2)
            symbols.Add((1 << pairs[i + 1]) | pairs[i], i / 2);
    }

    public int Read(Bits bits)
    {
        int prefix = 1;
        while (prefix < (1 << 29))
        {
            prefix = (prefix << 1) | bits.Read(1);
            if (symbols.TryGetValue(prefix, out int symbol)) return symbol;
        }
        throw new InvalidDataException("Invalid VLC codeword.");
    }
}
