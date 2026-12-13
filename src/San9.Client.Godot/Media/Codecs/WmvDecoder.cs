namespace San9.Client.Godot.Media;

// Output is borrowed until the next decode. Empty AVI slots hold the current picture.
internal sealed class WmvDecoder(int width, int height)
{
    private readonly Plane[] planes = [new(width, height), new(width / 2, height / 2), new(width / 2, height / 2)];
    private readonly WmvPicture.Vector[] vectors = new WmvPicture.Vector[width * height / 256];
    private byte[] previous = new byte[width * height * 3 / 2], next = new byte[width * height * 3 / 2];
    private int rounding;
    private bool initialized;

    public byte[] Decode(ReadOnlyMemory<byte> packet)
    {
        bool intra = WmvPicture.IsIntra(packet);
        if (!intra && !initialized) throw new InvalidDataException("Missing first WMV3 reference picture.");
        if (packet.IsEmpty) return previous;
        var picture = new WmvPicture(packet, width / 16, height / 16);
        if (intra)
        {
            picture.DecodeIntra(planes, width, height, next);
            rounding = 1;
            initialized = true;
        }
        else
        {
            rounding ^= 1;
            picture.DecodePredicted(planes, vectors, width, height, previous, next, rounding);
        }
        (previous, next) = (next, previous);
        return previous;
    }
}
