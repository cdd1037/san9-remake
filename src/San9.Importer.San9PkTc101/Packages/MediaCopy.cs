using San9.Content.Packages;

namespace San9.Importer.San9PkTc101.Packages;

internal static class MediaCopy
{
    internal static async Task CopyAsync(string source, string output, string path,
        Action<Stream> validate, CancellationToken token)
    {
        string destination = PackageFiles.Resolve(output, path);
        await using var input = File.OpenRead(source);
        token.ThrowIfCancellationRequested();
        try { validate(input); }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException)
        {
            throw new InvalidDataException($"Invalid media file {source}: {error.Message}", error);
        }
        input.Position = 0;
        if (File.Exists(destination))
        {
            await using var current = File.OpenRead(destination);
            if (await MatchesAsync(input, current, token)) return;
            input.Position = 0;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string pending = destination + ".tmp";
        try
        {
            await using (var file = File.Create(pending))
                await input.CopyToAsync(file, token);
            token.ThrowIfCancellationRequested();
            File.Move(pending, destination, overwrite: true);
        }
        finally { File.Delete(pending); }
    }

    private static async Task<bool> MatchesAsync(Stream source, Stream current, CancellationToken token)
    {
        if (source.Length != current.Length) return false;
        byte[] left = new byte[65536], right = new byte[65536];
        int count;
        while ((count = await source.ReadAsync(left, token)) > 0)
        {
            await current.ReadExactlyAsync(right.AsMemory(0, count), token);
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
        }
        return true;
    }
}
