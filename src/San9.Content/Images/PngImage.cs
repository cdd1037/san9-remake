using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace San9.Content.Images;

// Package PNG contract: lossless, 8-bit, non-interlaced, filter 0, RGB/RGBA/gray.
public sealed record PngImage(int Width, int Height, int Channels, byte[] Pixels)
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = CreateCrcTable();
    public byte[] Encode(CompressionLevel compressionLevel = CompressionLevel.SmallestSize)
    {
        using var output = new MemoryStream();
        Encode(output, compressionLevel);
        return output.ToArray();
    }

    public void Encode(Stream output, CompressionLevel compressionLevel = CompressionLevel.SmallestSize)
    {
        Validate();
        output.Write(Signature);
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        header[8] = 8; header[9] = Channels switch { 1 => 0, 3 => 2, 4 => 6, _ => throw new InvalidDataException() };
        Chunk(output, "IHDR", header);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, compressionLevel, leaveOpen: true))
            for (int y = 0; y < Height; y++) { z.WriteByte(0); z.Write(Pixels, y * Width * Channels, Width * Channels); }
        Chunk(output, "IDAT", compressed.GetBuffer().AsSpan(0, checked((int)compressed.Length)));
        Chunk(output, "IEND", []);
    }

    public static PngImage Decode(byte[] data)
    {
        if (data.Length < 33 || !data.AsSpan(0, 8).SequenceEqual(Signature)) throw new InvalidDataException("Invalid PNG signature.");
        int w = 0, h = 0, channels = 0, pos = 8; bool ended = false;
        using var compressed = new MemoryStream();
        while (pos < data.Length)
        {
            if (data.Length - pos < 12) throw new InvalidDataException("Truncated PNG chunk.");
            int length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(pos));
            if (length < 0 || (long)pos + length + 12 > data.Length) throw new InvalidDataException("Invalid PNG chunk length.");
            string type = Encoding.ASCII.GetString(data, pos + 4, 4);
            var payload = data.AsSpan(pos + 8, length);
            if (Crc(data.AsSpan(pos + 4, length + 4)) != BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 8 + length)))
                throw new InvalidDataException("PNG checksum mismatch.");
            if (type == "IHDR")
            {
                if (pos != 8 || length != 13 || payload[8] != 8 || payload[10] != 0 || payload[11] != 0 || payload[12] != 0)
                    throw new InvalidDataException("Unsupported PNG header.");
                w = BinaryPrimitives.ReadInt32BigEndian(payload); h = BinaryPrimitives.ReadInt32BigEndian(payload[4..]);
                channels = payload[9] switch { 0 => 1, 2 => 3, 6 => 4, _ => throw new InvalidDataException("Unsupported PNG color type.") };
                ValidateDimensions(w, h, channels);
            }
            else if (type == "IDAT") compressed.Write(payload);
            else if (type == "IEND")
            {
                if (length != 0) throw new InvalidDataException("Invalid PNG end chunk.");
                ended = true; pos += length + 12; break;
            }
            else throw new InvalidDataException($"Unsupported PNG chunk: {type}");
            pos += length + 12;
        }
        if (!ended || pos != data.Length || channels == 0) throw new InvalidDataException("Incomplete PNG.");
        compressed.Position = 0;
        using var z = new ZLibStream(compressed, CompressionMode.Decompress);
        byte[] pixels = new byte[checked(w * h * channels)];
        for (int y = 0; y < h; y++)
        {
            if (z.ReadByte() != 0) throw new InvalidDataException("Unsupported PNG filter.");
            z.ReadExactly(pixels.AsSpan(y * w * channels, w * channels));
        }
        if (z.ReadByte() != -1) throw new InvalidDataException("Excess PNG pixels.");
        return new(w, h, channels, pixels);
    }

    internal PngImage Crop(int x, int y, int width, int height)
    {
        if (x == 0 && y == 0 && width == Width && height == Height) return this;
        int stride = checked(width * Channels);
        byte[] pixels = new byte[checked(stride * height)];
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(Pixels, ((y + row) * Width + x) * Channels, pixels, row * stride, stride);
        return new(width, height, Channels, pixels);
    }

    internal void Validate()
    {
        ValidateDimensions(Width, Height, Channels);
        if ((long)Width * Height * Channels != Pixels.Length)
            throw new InvalidDataException("Invalid image buffer.");
    }

    internal static void ValidateDimensions(int width, int height, int channels)
    {
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 || channels is not (1 or 3 or 4) ||
            (long)width * height * channels > 400_000_000)
            throw new InvalidDataException("Invalid package image dimensions.");
    }
    private static void Chunk(Stream stream, string type, ReadOnlySpan<byte> payload)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, payload.Length); stream.Write(word);
        Span<byte> typeBytes = stackalloc byte[4]; Encoding.ASCII.GetBytes(type, typeBytes);
        stream.Write(typeBytes); stream.Write(payload);
        uint crc = UpdateCrc(uint.MaxValue, typeBytes);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~UpdateCrc(crc, payload)); stream.Write(word);
    }
    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        return ~UpdateCrc(uint.MaxValue, bytes);
    }
    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) crc = (crc >> 8) ^ CrcTable[(crc ^ b) & 255];
        return crc;
    }
    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
            table[i] = crc;
        }
        return table;
    }
}
