using System.Buffers.Binary;
using System.Text;

namespace San9.Content.Media;

public sealed class AviMovie
{
    public List<ReadOnlyMemory<byte>> Frames { get; } = [];
    public byte[] Audio { get; }
    public int Width => 640;
    public int Height => 480;
    public double FramesPerSecond => 30;

    public AviMovie(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes, writable: false);
        using var audio = new MemoryStream();
        ReadPackets(stream, (video, chunk) =>
        {
            if (video) Frames.Add(bytes.AsMemory(chunk.Offset, chunk.Size));
            else audio.Write(bytes, chunk.Offset, chunk.Size);
        });
        Audio = audio.ToArray();
    }

    // Skip payloads and stop as soon as both declared streams have data.
    public static void ValidateHeader(Stream stream) => ReadPackets(stream, null);

    private static void ReadPackets(Stream stream, Action<bool, Chunk>? consume)
    {
        if (stream.Length < 12) throw new InvalidDataException("Truncated AVI file.");
        byte[] prefix = new byte[12];
        stream.ReadExactly(prefix);
        if (Tag(prefix) != "RIFF" || Tag(prefix.AsSpan(8)) != "AVI " || stream.Length > Array.MaxLength ||
            BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(4)) + 8L != stream.Length)
            throw new InvalidDataException("Expected a single RIFF AVI segment.");

        var root = Chunks(stream, 12, (int)stream.Length).ToArray();
        var header = Require(root, "hdrl");
        var records = Require(root, "movi");
        if (header.Size > 1024 * 1024) throw new InvalidDataException("Oversized AVI stream header.");
        var (videoId, audioId) = ReadStreams(stream, header);
        bool video = false, audio = false;
        foreach (var chunk in Records(stream, records))
        {
            if (chunk.Id == videoId)
            {
                if (!video && chunk.Size == 0) throw new InvalidDataException("Missing first AVI picture.");
                video = true;
                consume?.Invoke(true, chunk);
            }
            else if (chunk.Id == audioId && chunk.Size > 0)
            {
                audio = true;
                consume?.Invoke(false, chunk);
            }
            if (consume is null && video && audio) return;
        }
        if (!video || !audio) throw new InvalidDataException("Missing AVI video or audio data.");
    }

    private static (string Video, string Audio) ReadStreams(Stream stream, Chunk header)
    {
        var streams = Children(stream, header).Where(c => c.Id == "strl").ToArray();
        string? videoId = null, audioId = null;
        for (int i = 0; i < streams.Length; i++)
        {
            var entries = Children(stream, streams[i]).ToArray();
            ReadOnlySpan<byte> info = Read(stream, Require(entries, "strh"));
            ReadOnlySpan<byte> format = Read(stream, Require(entries, "strf"));
            if (info.Length < 28 || format.Length < 2) throw new InvalidDataException("Truncated AVI stream.");
            if (Tag(info) == "vids" && format.Length >= 20 && Tag(format[16..]) == "WMV3")
            {
                if (format.Length < 44 || BinaryPrimitives.ReadUInt32BigEndian(format[40..]) != 0x4ff10a01)
                    throw new NotSupportedException("Unsupported WMV3 sequence parameters.");
                int width = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
                int height = BinaryPrimitives.ReadInt32LittleEndian(format[8..]);
                double fps = BinaryPrimitives.ReadUInt32LittleEndian(info[24..]) /
                    (double)BinaryPrimitives.ReadUInt32LittleEndian(info[20..]);
                if (width != 640 || height != 480 || fps != 30)
                    throw new NotSupportedException("Unsupported video dimensions or frame rate.");
                videoId = $"{i:D2}dc";
            }
            if (Tag(info) == "auds" && BinaryPrimitives.ReadUInt16LittleEndian(format) == 0x55)
                audioId = $"{i:D2}wb";
        }
        if (audioId is null || videoId is null) throw new InvalidDataException("Expected WMV3 and MP3.");
        return (videoId, audioId);
    }

    private readonly record struct Chunk(string Id, int Offset, int Size);

    private static Chunk Require(Chunk[] chunks, string id)
    {
        var matches = chunks.Where(c => c.Id == id).ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException($"Expected one AVI {id} chunk.");
    }

    private static byte[] Read(Stream stream, Chunk chunk)
    {
        stream.Position = chunk.Offset;
        var bytes = new byte[chunk.Size];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static IEnumerable<Chunk> Records(Stream stream, Chunk records)
    {
        foreach (var chunk in Children(stream, records))
            if (chunk.Id == "rec ")
                foreach (var child in Children(stream, chunk)) yield return child;
            else yield return chunk;
    }

    private static IEnumerable<Chunk> Children(Stream stream, Chunk parent) =>
        Chunks(stream, parent.Offset, parent.Offset + parent.Size);

    private static IEnumerable<Chunk> Chunks(Stream stream, int start, int end)
    {
        byte[] prefix = new byte[8];
        for (int pos = start; pos < end;)
        {
            if (end - pos < 8) throw new InvalidDataException("Truncated RIFF header.");
            stream.Position = pos;
            stream.ReadExactly(prefix);
            string id = Tag(prefix);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(4));
            int offset = pos + 8;
            if (size + (long)(size & 1) > end - offset) throw new InvalidDataException("Truncated RIFF chunk.");
            pos = offset + (int)size + (int)(size & 1);
            if (id == "LIST")
            {
                if (size < 4) throw new InvalidDataException("Truncated RIFF list.");
                stream.ReadExactly(prefix.AsSpan(0, 4));
                yield return new(Tag(prefix), offset + 4, (int)size - 4);
            }
            else yield return new(id, offset, (int)size);
        }
    }

    private static string Tag(ReadOnlySpan<byte> data) => Encoding.ASCII.GetString(data[..4]);
}
