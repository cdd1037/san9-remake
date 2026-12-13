using System.Buffers.Binary;

namespace San9.Content.Media;

public static class AsfMusic
{
    private static readonly Guid Header = new("75b22630-668e-11cf-a6d9-00aa0062ce6c");
    private static readonly Guid Data = new("75b22636-668e-11cf-a6d9-00aa0062ce6c");
    private static readonly Guid FileProperties = new("8cabdca1-a947-11cf-8ee4-00c00c205365");
    private static readonly Guid StreamProperties = new("b7dc0791-a9b7-11cf-8ee6-00c00c205365");
    private static readonly Guid AudioMedia = new("f8699e40-5b4d-11cf-a8fd-00805f5c442b");

    public static IEnumerable<ReadOnlyMemory<byte>> Packets(ReadOnlyMemory<byte> file)
    {
        if (file.Length < 30 || new Guid(file.Span[..16]) != Header) throw new InvalidDataException("Expected ASF header.");
        int headerEnd = Length(file.Span);
        int packetSize = ReadPacketSize(file[..headerEnd]);
        var data = file[headerEnd..];
        int count = PacketCount(data.Span, data.Length, packetSize);
        for (int i = 0; i < count; i++)
        {
            var packet = data.Slice(50 + checked(i * packetSize), packetSize);
            ValidatePacket(packet.Span, i);
            yield return packet.Slice(27, 7431);
        }
    }

    public static void ValidateHeader(Stream stream)
    {
        if (stream.Length < 24 || stream.Length > Array.MaxLength) throw new InvalidDataException("Invalid ASF size.");
        Span<byte> prefix = stackalloc byte[24];
        stream.ReadExactly(prefix);
        long length = BinaryPrimitives.ReadInt64LittleEndian(prefix[16..]);
        if (new Guid(prefix[..16]) != Header || length < 30 || length > stream.Length - 50 - 23 || length > 1024 * 1024)
            throw new InvalidDataException("Invalid ASF header.");
        var header = new byte[(int)length];
        prefix.CopyTo(header);
        stream.ReadExactly(header.AsSpan(24));
        int packetSize = ReadPacketSize(header);
        Span<byte> data = stackalloc byte[50 + 23];
        stream.ReadExactly(data);
        _ = PacketCount(data, stream.Length - length, packetSize);
        ValidatePacket(data[50..], 0);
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

    private static void ValidatePacket(ReadOnlySpan<byte> packet, int index)
    {
        // Single complete media object, single stream, two padding bytes in this profile.
        if (!packet.StartsWith(new byte[] {0x82,0,0,8,0x5d,2}) || packet[12] != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(packet[14..]) != 0 || packet[18] != 8
            || BinaryPrimitives.ReadUInt32LittleEndian(packet[19..]) != 7431)
            throw new NotSupportedException($"Unsupported ASF packet layout at packet {index}.");
    }

    private static int ReadPacketSize(ReadOnlyMemory<byte> file)
    {
        int headerEnd = file.Length;
        bool audio = false;
        int packetSize = 0;
        for (int pos = 30; pos < headerEnd;)
        {
            var obj = file[pos..headerEnd];
            int length = Length(obj.Span);
            var body = obj.Slice(24, length - 24);
            var type = new Guid(obj.Span[..16]);
            if (type == FileProperties && body.Length >= 72)
                packetSize = BinaryPrimitives.ReadInt32LittleEndian(body.Span[68..]);
            if (type == StreamProperties && body.Length >= 78 && new Guid(body.Span[..16]) == AudioMedia)
            {
                var format = body.Slice(54);
                audio = format.Span.StartsWith(new byte[] {0x61,1,2,0,0x44,0xac,0,0,0x22,0x4e,0,0,7,0x1d,16,0,10,0})
                        && BinaryPrimitives.ReadUInt16LittleEndian(format.Span[22..]) == 15;
            }
            pos += length;
        }
        if (!audio || packetSize != 7460) throw new NotSupportedException("Unsupported WMAv2 stream parameters.");
        return packetSize;
    }

    private static int Length(ReadOnlySpan<byte> obj)
    {
        if (obj.Length < 24) throw new InvalidDataException("Truncated ASF object.");
        long length = BinaryPrimitives.ReadInt64LittleEndian(obj[16..]);
        if (length < 24 || length > obj.Length) throw new InvalidDataException("Invalid ASF object size.");
        return (int)length;
    }
}
