using System.Buffers.Binary;

namespace San9.Content.Media;

/// <summary>MPEG-1 systems profile with 2048-byte packs, one 30 Hz video stream and stereo Layer II.</summary>
public sealed class MpegMovie
{
    private const int Pack = 2048;
    public ReadOnlyMemory<byte> Audio { get; }
    public ReadOnlyMemory<byte> Video { get; }
    public const int Width = 640, Height = 480, FramesPerSecond = 30;

    public static bool IsMpeg(string path)
    {
        using var file = File.OpenRead(path);
        return IsMpeg(file);
    }

    public static bool IsMpeg(Stream file)
    {
        Span<byte> tag = stackalloc byte[4];
        if (file.Length < 4) return false;
        file.ReadExactly(tag);
        file.Position = 0;
        return BinaryPrimitives.ReadUInt32BigEndian(tag) == 0x1ba;
    }

    public static void ValidateHeader(Stream file)
    {
        if (file.Length < 3 * Pack + 4 || file.Length > Array.MaxLength || file.Length % Pack != 4)
            throw new InvalidDataException("Invalid MPEG-1 pack count.");
        Span<byte> data = stackalloc byte[Pack];
        file.ReadExactly(data);
        if (!PackHeader(data) || BinaryPrimitives.ReadUInt32BigEndian(data[12..]) != 0x1bb)
            throw new InvalidDataException("Missing MPEG-1 system header.");
        file.ReadExactly(data);
        var video = Payload(data, out int id);
        if (id != 0xe0 || video.Length < 12 || BinaryPrimitives.ReadUInt64BigEndian(video) != 0x000001b32801e015)
            throw new InvalidDataException("Expected MPEG-1 640x480 square pixels at 30 Hz.");
        file.ReadExactly(data);
        var audio = Payload(data, out id);
        if (id != 0xc0 || AudioFrameSize(audio) > audio.Length)
            throw new InvalidDataException("Missing MPEG-1 Layer II audio.");
        file.Position = file.Length - 4;
        file.ReadExactly(data[..4]);
        if (BinaryPrimitives.ReadUInt32BigEndian(data) != 0x1b9)
            throw new InvalidDataException("Missing MPEG-1 system end.");
    }

    public static int AudioFrameSize(ReadOnlySpan<byte> frame)
    {
        // MPEG-1 Layer II, 192 kbit/s, 44100 Hz stereo. CRC and padding vary.
        if (frame.Length < 4 || (BinaryPrimitives.ReadUInt32BigEndian(frame) & 0xfffefcc0) != 0xfffca000)
            throw new InvalidDataException("Unsupported MPEG audio frame.");
        return 144 * 192000 / 44100 + ((frame[2] >> 1) & 1);
    }

    public MpegMovie(string path, CancellationToken token = default)
    {
        using var file = File.OpenRead(path);
        ValidateHeader(file);
        file.Position = Pack;
        using var video = new MemoryStream((int)file.Length);
        using var audio = new MemoryStream((int)file.Length / 8);
        Span<byte> data = stackalloc byte[Pack];
        while (file.Position < file.Length - 4)
        {
            token.ThrowIfCancellationRequested();
            file.ReadExactly(data);
            var payload = Payload(data, out int id);
            if (id == 0xe0) video.Write(payload);
            else if (id == 0xc0) audio.Write(payload);
        }
        Video = video.GetBuffer().AsMemory(0, (int)video.Length);
        Audio = audio.GetBuffer().AsMemory(0, (int)audio.Length);
    }

    private static bool PackHeader(ReadOnlySpan<byte> data) =>
        BinaryPrimitives.ReadUInt32BigEndian(data) == 0x1ba && (data[4] & 0xf1) == 0x21;

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> data, out int id)
    {
        id = data[15];
        int end = 18 + BinaryPrimitives.ReadUInt16BigEndian(data[16..]);
        if (!PackHeader(data) || BinaryPrimitives.ReadUInt32BigEndian(data[12..]) >> 8 != 1 ||
            id is not (0xe0 or 0xc0 or 0xbe) || end > Pack || end <= 18)
            throw new InvalidDataException("Invalid MPEG-1 packet.");
        if (id == 0xbe) return [];
        int pos = 18;
        while (pos < end && data[pos] == 0xff) pos++;
        if (pos < end && (data[pos] & 0xc0) == 0x40) pos += 2;
        if (pos >= end) throw new InvalidDataException("Truncated MPEG-1 packet.");
        pos += data[pos] switch
        {
            0x0f => 1,
            >= 0x20 and < 0x30 => 5,
            >= 0x30 and < 0x40 => 10,
            _ => throw new InvalidDataException("Invalid MPEG-1 timestamp.")
        };
        if (pos >= end) throw new InvalidDataException("Empty MPEG-1 packet.");
        return data[pos..end];
    }
}
