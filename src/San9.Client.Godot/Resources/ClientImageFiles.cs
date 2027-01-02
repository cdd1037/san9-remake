using System.Collections.Concurrent;
using Godot;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Client.Godot;

internal static class ClientImageFiles
{
    private static Image.Format Format(int channels) => channels switch
    {
        1 => Image.Format.L8,
        3 => Image.Format.Rgb8,
        4 => Image.Format.Rgba8,
        _ => throw new InvalidDataException($"Invalid channel count: {channels}")
    };

    public static Image CreateImage(PngImage pixels) =>
        Image.CreateFromData(pixels.Width, pixels.Height, false, Format(pixels.Channels), pixels.Pixels);

    public static Image LoadPortrait(PortraitDefinition portrait, string path, byte[]? pending)
    {
        Image image;
        if (pending is null && PackageFiles.ReadImage(path, out path) is { } pixels)
            image = CreateImage(pixels);
        else
        {
            image = new Image();
            var error = pending is null ? image.Load(path) : image.LoadPngFromBuffer(pending);
            if (error != Error.Ok)
            {
                image.Dispose();
                throw new InvalidDataException($"头像读取失败（{error}）。");
            }
        }
        if (image.GetWidth() == portrait.Image.Width && image.GetHeight() == portrait.Image.Height) return image;
        image.Dispose();
        throw new InvalidDataException("头像尺寸与资料不符。");
    }

    public static PngImage LoadFile(string root, ImageFile file, CancellationToken token = default, IReadOnlyDictionary<string, string>? sources = null)
    {
        token.ThrowIfCancellationRequested();
        string path = sources is not null && sources.TryGetValue(file.Path, out var replacement)
            ? replacement : PackageFiles.Resolve(root, file.Path);
        if (PackageFiles.ReadImage(path, out string source) is { } pixels)
        {
            token.ThrowIfCancellationRequested();
            if (pixels.Width != file.Width || pixels.Height != file.Height || pixels.Channels != file.Channels)
                throw new InvalidDataException($"Image format or size mismatch: {file.Path}");
            return pixels;
        }
        using var image = new Image();
        var error = image.Load(source);
        if (error != Error.Ok)
            throw new InvalidDataException($"Image load failed ({error}): {file.Path}");
        token.ThrowIfCancellationRequested();
        if (image.GetWidth() != file.Width || image.GetHeight() != file.Height)
            throw new InvalidDataException($"Image size mismatch: {file.Path}");

        // The manifest defines the CPU pixel layout and cache byte budget, not the file encoding.
        image.Convert(Format(file.Channels));
        var decoded = new PngImage(file.Width, file.Height, file.Channels, image.GetData());
        token.ThrowIfCancellationRequested();
        return decoded;
    }

    public static Dictionary<string, PngImage> Load(string root, IEnumerable<ImageAsset> assets, CancellationToken token = default)
    {
        var output = new ConcurrentDictionary<string, PngImage>();
        Parallel.ForEachAsync(assets.GroupBy(a => a.File),
            new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token }, (group, cancellation) =>
            {
                var image = LoadFile(root, group.Key, cancellation);
                foreach (var asset in group)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (!output.TryAdd(asset.Id, ImageAssetFiles.Region(image, asset)))
                        throw new InvalidDataException($"Duplicate image: {asset.Id}");
                }
                return ValueTask.CompletedTask;
            }).GetAwaiter().GetResult();
        return output.ToDictionary();
    }
}
