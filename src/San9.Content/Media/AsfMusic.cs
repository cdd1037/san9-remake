using System.Buffers.Binary;

namespace San9.Content.Media;

public static class AsfMusic
{
    private static readonly Guid Header = new("75b22630-668e-11cf-a6d9-00aa0062ce6c");
    private static readonly Guid Data = new("75b22636-668e-11cf-a6d9-00aa0062ce6c");
    private static readonly Guid FileProperties = new("8cabdca1-a947-11cf-8ee4-00c00c205365");
    private static readonly Guid StreamProperties = new("b7dc0791-a9b7-11cf-8ee6-00c00c205365");
    private static readonly Guid AudioMedia = new("f8699e40-5b4d-11cf-a8fd-00805f5c442b");

    private readonly record struct Profile(int PacketSize, int BlockAlign, bool FixedBlocks);

    public static IEnumerable<ReadOnlyMemory<byte>> Packets(ReadOnlyMemory<byte> file) => Packets(file, out _);

    public static IEnumerable<ReadOnlyMemory<byte>> Packets(ReadOnlyMemory<byte> file, out bool fixedBlocks)
    {
        int headerEnd = HeaderLength(file.Span, file.Length);
        var profile = ReadProfile(file.Span[..headerEnd]);
        fixedBlocks = profile.FixedBlocks;
        var data = file[headerEnd..];
        int count = PacketCount(data.Span, data.Length, profile.PacketSize);
        return Payloads(data[50..], profile, count);
    }

    private static IEnumerable<ReadOnlyMemory<byte>> Payloads(ReadOnlyMemory<byte> data, Profile profile, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var packet = data.Slice(i * profile.PacketSize, profile.PacketSize);
            var (start, stride, objects) = Layout(packet.Span, profile, i);
            for (int j = 0; j < objects; j++)
                yield return packet.Slice(start + j * stride, profile.BlockAlign);
        }
    }

    public static void ValidateHeader(Stream stream)
    {
        if (stream.Length < 24) throw new InvalidDataException("Truncated ASF header.");
        Span<byte> prefix = stackalloc byte[24];
        stream.ReadExactly(prefix);
        var header = new byte[HeaderLength(prefix, stream.Length)];
        prefix.CopyTo(header);
        stream.ReadExactly(header.AsSpan(24));
        var profile = ReadProfile(header);
        Span<byte> data = stackalloc byte[50];
        stream.ReadExactly(data);
        _ = PacketCount(data, stream.Length - header.Length, profile.PacketSize);
        var packet = new byte[profile.PacketSize];
        stream.ReadExactly(packet);
        _ = Layout(packet, profile, 0);
    }

    private static int HeaderLength(ReadOnlySpan<byte> prefix, long available)
    {
        if (prefix.Length < 24 || available > Array.MaxLength || new Guid(prefix[..16]) != Header)
            throw new InvalidDataException("Invalid ASF header.");
        long size = BinaryPrimitives.ReadInt64LittleEndian(prefix[16..]);
        if (size < 30 || size > available - 50 || size > 1024 * 1024)
            throw new InvalidDataException("Invalid ASF header length.");
        return (int)size;
    }

    private static int PacketCount(ReadOnlySpan<byte> data, long available, int packetSize)
    {
        if (data.Length < 50 || new Guid(data[..16]) != Data)
            throw new InvalidDataException("Missing ASF data object.");
        long size = BinaryPrimitives.ReadInt64LittleEndian(data[16..]);
        long count = BinaryPrimitives.ReadInt64LittleEndian(data[40..]);
        if (size < 50 || size > available || count <= 0 || count > int.MaxValue ||
            (size - 50) % packetSize != 0 || count != (size - 50) / packetSize)
            throw new InvalidDataException("Invalid ASF packet count or size.");
        return (int)count;
    }

    // One stream of complete, equally sized media objects. The multiple-payload flag
    // controls both the count byte and the individual 16-bit payload lengths.
    private static (int Start, int Stride, int Count) Layout(ReadOnlySpan<byte> packet, Profile profile, int index)
    {
        ReadOnlySpan<byte> correction = [0x82, 0, 0];
        if (!packet.StartsWith(correction) || packet[4] != 0x5d || (packet[3] & ~0x19) != 0)
            throw new NotSupportedException($"Unsupported ASF packet layout at packet {index}.");
        bool multiple = (packet[3] & 1) != 0;
        int paddingBytes = (packet[3] >> 3) switch
        {
            0 => 0, 1 => 1, 2 => 2, _ => throw new NotSupportedException("Unsupported ASF padding field.")
        };
        int padding = paddingBytes switch { 0 => 0, 1 => packet[5], _ => BinaryPrimitives.ReadUInt16LittleEndian(packet[5..]) };
        int pos = 5 + paddingBytes + 6; // send time and duration
        int count = 1;
        if (multiple)
        {
            byte flags = packet[pos++];
            if ((flags >> 6) != 2) throw new NotSupportedException("Unsupported ASF payload length field.");
            count = flags & 63;
        }
        int header = multiple ? 17 : 15;
        int stride = header + profile.BlockAlign;
        if (count == 0 || pos + count * stride != packet.Length - padding)
            throw new InvalidDataException($"Invalid ASF payload sizes at packet {index}.");
        for (int i = 0; i < count; i++)
        {
            var obj = packet[(pos + i * stride)..];
            if ((obj[0] & 0x7f) != 1 || BinaryPrimitives.ReadUInt32LittleEndian(obj[2..]) != 0 || obj[6] != 8 ||
                BinaryPrimitives.ReadUInt32LittleEndian(obj[7..]) != profile.BlockAlign ||
                multiple && BinaryPrimitives.ReadUInt16LittleEndian(obj[15..]) != profile.BlockAlign)
                throw new NotSupportedException($"Expected complete WMAv2 objects at packet {index}.");
        }
        return (pos + header, stride, count);
    }

    private static Profile ReadProfile(ReadOnlySpan<byte> header)
    {
        int packetSize = 0, blockAlign = 0;
        bool fixedBlocks = false;
        for (int pos = 30; pos < header.Length;)
        {
            var obj = header[pos..];
            int length = Length(obj);
            var body = obj.Slice(24, length - 24);
            var type = new Guid(obj[..16]);
            if (type == FileProperties && body.Length >= 72)
                packetSize = BinaryPrimitives.ReadInt32LittleEndian(body[68..]);
            if (type == StreamProperties)
            {
                if (blockAlign != 0 || body.Length < 82 || new Guid(body[..16]) != AudioMedia)
                    throw new NotSupportedException("Expected one ASF audio stream.");
                var format = body[54..];
                if (BinaryPrimitives.ReadUInt16LittleEndian(format) != 0x161 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(format[2..]) != 2 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(format[4..]) != 44100 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(format[14..]) != 16 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(format[16..]) != 10)
                    throw new NotSupportedException("Expected 44.1 kHz stereo WMAv2.");
                uint bytesPerSecond = BinaryPrimitives.ReadUInt32LittleEndian(format[8..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]);
                ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(format[22..]);
                // The reservoir path uses the original profile's 13-bit frame offsets.
                fixedBlocks = flags switch
                {
                    1 when bytesPerSecond is >= 20000 and <= 40000 => true,
                    15 when bytesPerSecond == 20002 && blockAlign == 7431 => false,
                    _ => throw new NotSupportedException("Unsupported WMAv2 coding parameters.")
                };
            }
            pos += length;
        }
        if (packetSize is < 32 or > 65535 || blockAlign == 0 || blockAlign > packetSize)
            throw new InvalidDataException("Invalid ASF packet or block size.");
        return new(packetSize, blockAlign, fixedBlocks);
    }

    private static int Length(ReadOnlySpan<byte> obj)
    {
        if (obj.Length < 24) throw new InvalidDataException("Truncated ASF object.");
        long length = BinaryPrimitives.ReadInt64LittleEndian(obj[16..]);
        if (length < 24 || length > obj.Length) throw new InvalidDataException("Invalid ASF object size.");
        return (int)length;
    }
}
