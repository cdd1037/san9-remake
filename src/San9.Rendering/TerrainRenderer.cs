using San9.Content.Images;
using San9.Content.Maps;

namespace San9.Rendering;

public sealed class TerrainRenderer
{
    public const int ChunkSize = 512;
    private readonly MapPackage _map;
    private readonly Dictionary<string, PngImage> _common;
    private readonly Dictionary<int, PngImage> _land;
    private sealed record Mask(int Width, byte[] Weights, byte[] Coverage, (int Start, int End)[] Rows);
    private readonly Dictionary<int, Mask> _masks = [];
    private readonly Dictionary<(int, int), List<TerrainStamp>> _buckets = [];

    public TerrainRenderer(MapPackage map, Dictionary<string, PngImage> common, Dictionary<int, PngImage> land)
    {
        _map = map; _common = common; _land = land;
        foreach (var mask in map.Masks)
        {
            var weight = common[mask.WeightAsset]; var coverage = common[mask.CoverageAsset];
            if (weight.Channels != 1 || coverage.Channels != 1 || weight.Width != coverage.Width || weight.Height != coverage.Height || weight.Width > 64)
                throw new InvalidDataException("Invalid mask channels or dimensions.");
            var rows = new (int, int)[coverage.Height];
            for (int y = 0; y < rows.Length; y++)
            {
                var row = coverage.Pixels.AsSpan(y * coverage.Width, coverage.Width);
                rows[y] = (row.IndexOfAnyExcept((byte)0), row.LastIndexOfAnyExcept((byte)0) + 1);
            }
            _masks.Add(mask.Id, new(weight.Width, weight.Pixels, coverage.Pixels, rows));
        }
        if (land.Values.Any(i => i.Width <= 64 || i.Channels != 3)) throw new InvalidDataException("Invalid terrain image channels or sampling width.");
        foreach (var stamp in map.Terrain)
        {
            var mask = _masks[stamp.MaskId];
            int x0 = Math.Max(0, stamp.X) / ChunkSize, y0 = Math.Max(0, stamp.Y) / ChunkSize;
            int x1 = Math.Min(map.CanvasWidth - 1, stamp.X + mask.Width - 1) / ChunkSize;
            int y1 = Math.Min(map.CanvasHeight - 1, stamp.Y + mask.Rows.Length - 1) / ChunkSize;
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                if (!_buckets.TryGetValue((x, y), out var list)) _buckets[(x, y)] = list = [];
                list.Add(stamp);
            }
        }
    }

    public long SourceBytes => _common.Values.Concat(_land.Values).Sum(p => (long)p.Pixels.Length);

    public PngImage RenderChunk(int column, int row, CancellationToken token = default)
    {
        int x0 = column * ChunkSize, y0 = row * ChunkSize;
        if (x0 < 0 || y0 < 0 || x0 >= _map.CanvasWidth || y0 >= _map.CanvasHeight) throw new ArgumentOutOfRangeException(nameof(column));
        int width = Math.Min(ChunkSize, _map.CanvasWidth - x0), height = Math.Min(ChunkSize, _map.CanvasHeight - y0);
        byte[] output = new byte[width * height * 3];
        if (_buckets.TryGetValue((column, row), out var stamps)) foreach (var stamp in stamps)
        {
            token.ThrowIfCancellationRequested();
            var mask = _masks[stamp.MaskId];
            var source = _land[stamp.ResourceId];
            var pixels = source.Pixels;
            int dx = stamp.X - x0, dy = stamp.Y - y0;
            int bottom = Math.Min(mask.Rows.Length, height - dy);
            for (int my = Math.Max(0, -dy); my < bottom; my++)
            {
                var (first, limit) = mask.Rows[my];
                if (first < 0) continue;
                int start = Math.Max(first, -dx), end = Math.Min(limit, width - dx);
                if (start >= end) continue;
                // Center sampling starts at the original run, even when clipped by a chunk edge.
                int run = stamp.IsCenter ? first : 0;
                int sx = MapGeometry.Mod(stamp.SourceX + run, source.Width - 64) - run;
                int sy = MapGeometry.Mod(stamp.SourceY + my, source.Height);
                int from = (sy * source.Width + sx + start) * 3;
                int to = ((dy + my) * width + dx + start) * 3;
                if (stamp.IsCenter)
                {
                    Buffer.BlockCopy(pixels, from, output, to, (end - start) * 3);
                    continue;
                }
                int offset = my * mask.Width;
                for (int mi = offset + start; mi < offset + end; mi++, from += 3, to += 3)
                {
                    if (mask.Coverage[mi] == 0) continue;
                    int weight = mask.Weights[mi];
                    int inverse = 256 - weight;
                    output[to] = (byte)((pixels[from] * inverse + output[to] * weight) >> 8);
                    output[to + 1] = (byte)((pixels[from + 1] * inverse + output[to + 1] * weight) >> 8);
                    output[to + 2] = (byte)((pixels[from + 2] * inverse + output[to + 2] * weight) >> 8);
                }
            }
        }
        var fill = _common["cloud-fill"];
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            int wy = y0 + y;
            if (_map.LeftEdge[wy] is int left && _map.RightEdge[wy] is int right && left < right)
            {
                if (left > x0) FillClouds(y, 0, Math.Min(width, left - x0));
                if (right < x0 + width) FillClouds(y, Math.Max(0, right - x0), width);
            }
            else FillClouds(y, 0, width);
        }
        return new(width, height, 3, output);

        void FillClouds(int y, int start, int end)
        {
            int rowStart = MapGeometry.Mod(y0 + y - 112, fill.Height) * fill.Width * fill.Channels;
            int rowEnd = rowStart + fill.Width * fill.Channels;
            int from = rowStart + MapGeometry.Mod(x0 + start - 96, fill.Width) * fill.Channels;
            int to = (y * width + start) * 3;
            var pixels = fill.Pixels;
            for (int x = start; x < end; x++, to += 3)
            {
                output[to] = pixels[from]; output[to + 1] = pixels[from + 1]; output[to + 2] = pixels[from + 2];
                from += fill.Channels;
                if (from == rowEnd) from = rowStart;
            }
        }
    }
}
