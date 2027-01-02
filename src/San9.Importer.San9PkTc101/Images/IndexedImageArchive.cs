using San9.Content.Images;

namespace San9.Importer.San9PkTc101.Images;

public sealed record IndexedImage(int Width, int Height, byte[] Pixels);

internal readonly record struct IndexedImageInfo(int Width, int Height, long PixelOffset)
{
    internal IndexedImage Read(Stream input)
    {
        input.Position = PixelOffset;
        byte[] pixels = new byte[checked(Width * Height)];
        input.ReadExactly(pixels);
        return new(Width, Height, pixels);
    }
}

public static class IndexedImageArchive
{
    public static (byte[][] Palettes, IndexedImage[] Images) ReadCombined(byte[] bytes, int paletteCount, int imageCount)
    {
        int offset = checked(4 + paletteCount * 1064);
        if (bytes.Length < offset + 4) throw new InvalidDataException("Truncated palette/image archive.");
        using var input = new MemoryStream(bytes, writable: false) { Position = offset };
        return (ReadPalettes(bytes[..offset], paletteCount), ReadRecords(input, imageCount).Select(i => i.Read(input)).ToArray());
    }

    public static IndexedImage[] ReadOffsetImages(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        return ReadRecords(input, offsetTable: true).Select(i => i.Read(input)).ToArray();
    }

    public static (byte[][] Palettes, IndexedImage[] Images) ReadArchive(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        var (palettes, images) = ReadArchiveIndex(input);
        return (palettes, images.Select(i => i.Read(input)).ToArray());
    }

    // The first word is a total length, an embedded palette count, or an offset table count.
    internal static (byte[][] Palettes, IndexedImageInfo[] Images) ReadArchiveIndex(Stream input)
    {
        input.Position = 0;
        if (input.Length < 4) throw new InvalidDataException("Truncated image archive.");
        using var reader = new BinaryReader(input, System.Text.Encoding.UTF8, leaveOpen: true);
        int header = reader.ReadInt32();
        if (header == input.Length)
        {
            input.Position = 0;
            return ([], ReadRecords(input));
        }
        long offset = 4L + header * 1064L;
        if (header > 0 && offset <= input.Length - 4)
        {
            input.Position = offset;
            if (reader.ReadInt32() == input.Length - offset)
            {
                input.Position = 0;
                var palettes = ReadPalettes(reader.ReadBytes(checked((int)offset)), header);
                return (palettes, ReadRecords(input));
            }
        }
        input.Position = 0;
        return ([], ReadRecords(input, offsetTable: true));
    }

    // Offsets are absolute even when a palette precedes the first image.
    internal static IndexedImageInfo[] ReadRecords(Stream input, int? expectedCount = null, bool offsetTable = false)
    {
        using var reader = new BinaryReader(input, System.Text.Encoding.UTF8, leaveOpen: true);
        long length = input.Length, remaining = length - input.Position;
        if (remaining < 4) throw new InvalidDataException("Truncated image table.");
        int header = reader.ReadInt32();
        int[]? offsets = null;
        if (offsetTable)
        {
            // Each entry requires a 4-byte offset, a 16-byte header and at least one pixel.
            if (header < 1 || header > (remaining - 4) / 21) throw new InvalidDataException("Invalid image table count.");
            offsets = new int[header];
            for (int i = 0; i < offsets.Length; i++) offsets[i] = reader.ReadInt32();
            expectedCount = header;
        }
        else if (header != remaining) throw new InvalidDataException("Image length mismatch.");

        List<IndexedImageInfo> images = [];
        while (input.Position < length)
        {
            long start = input.Position;
            if (images.Count >= expectedCount) throw new InvalidDataException("Excess images.");
            if (offsets is not null && offsets[images.Count] != start) throw new InvalidDataException("Invalid image table offset.");
            if (start + 16 > length) throw new InvalidDataException("Truncated image record.");
            int size = reader.ReadInt32(), stride = reader.ReadInt32(), width = reader.ReadInt32(), height = reader.ReadInt32();
            if (width is < 1 or > 16384 || height is < 1 or > 16384 || stride != width ||
                size != 16L + (long)width * height || start + size > length)
                throw new InvalidDataException("Invalid image dimensions.");
            images.Add(new(width, height, start + 16));
            input.Position = start + size;
        }
        if (expectedCount.HasValue && images.Count != expectedCount) throw new InvalidDataException("Image count mismatch.");
        return images.ToArray();
    }

    public static IndexedImage Frame(IndexedImage sheet, int columns, int rows, int column, int row)
    {
        if (columns <= 0 || rows <= 0 || sheet.Width % columns != 0 || sheet.Height % rows != 0 || column < 0 || column >= columns || row < 0 || row >= rows)
            throw new InvalidDataException("Invalid animation frame grid.");
        int width = sheet.Width / columns, height = sheet.Height / rows;
        byte[] pixels = new byte[width * height];
        for (int y = 0; y < height; y++) sheet.Pixels.AsSpan((row * height + y) * sheet.Width + column * width, width).CopyTo(pixels.AsSpan(y * width));
        return new(width, height, pixels);
    }

    public static IndexedImage[] ReadImages(byte[] bytes, int? expectedCount = null)
    {
        using var input = new MemoryStream(bytes, writable: false);
        return ReadRecords(input, expectedCount).Select(i => i.Read(input)).ToArray();
    }

    public static byte[][] ReadPalettes(byte[] bytes, int expectedCount)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        if (bytes.Length != 4 + expectedCount * 1064 || r.ReadUInt32() != expectedCount) throw new InvalidDataException("Palette count/length mismatch.");
        byte[][] palettes = new byte[expectedCount][];
        for (int i = 0; i < expectedCount; i++) { r.BaseStream.Position += 40; palettes[i] = r.ReadBytes(1024); }
        return palettes;
    }
    public static PngImage Decode(IndexedImage image, byte[] palette, bool transparent, bool paletteAlpha)
    {
        if (palette.Length != 1024) throw new InvalidDataException("Invalid palette.");
        int channels = transparent ? 4 : 3;
        byte[] pixels = new byte[image.Pixels.Length * channels];
        for (int i = 0; i < image.Pixels.Length; i++)
        {
            int p = image.Pixels[i] * 4;
            palette.AsSpan(p, 3).CopyTo(pixels.AsSpan(i * channels, 3));
            if (transparent) pixels[i * channels + 3] = palette.AsSpan(p, 4).SequenceEqual(palette.AsSpan(0, 4)) ? (byte)0 :
                paletteAlpha ? (byte)((Math.Min((int)palette[p + 3], 128) * 255 + 64) / 128) : (byte)255;
        }
        // Prepare transparent colors only after cropping/compositing, at the atlas boundary.
        return new(image.Width, image.Height, channels, pixels);
    }

    internal static void ExtendTransparentColors(byte[] pixels, int width, int height)
    {
        // Multi-source breadth-first dilation: preserve coverage and visible colors,
        // but give invisible texels neighboring colors for ordinary bilinear sampling.
        int count = width * height;
        var assigned = new bool[count];
        var queue = new int[count];
        int head = 0, tail = 0;
        for (int i = 0; i < count; i++)
            if (pixels[i * 4 + 3] != 0) { assigned[i] = true; queue[tail++] = i; }
        if (tail == 0) { Array.Clear(pixels); return; }
        while (head < tail)
        {
            int source = queue[head++], x = source % width, y = source / width;
            for (int ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                for (int nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                {
                    int target = ny * width + nx;
                    if (assigned[target]) continue;
                    pixels.AsSpan(source * 4, 3).CopyTo(pixels.AsSpan(target * 4, 3));
                    assigned[target] = true; queue[tail++] = target;
                }
        }
    }
}
