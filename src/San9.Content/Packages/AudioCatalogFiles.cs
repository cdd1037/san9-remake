using System.Text.Json;
using San9.Content.Interface;

namespace San9.Content.Packages;

/// <summary>Installed physical audio is independent of presentation cue references.</summary>
public sealed record AudioCatalog(int SchemaVersion, string[] Files)
{
    public Dictionary<string, string> Bindings { get; init; } = [];
    public const int CurrentSchemaVersion = 1;
    public const string MusicPath = "shared/music/catalog.json";
    public const string EffectsPath = "shared/sound-effects/catalog.json";
}

public static class AudioCatalogFiles
{
    public static HashSet<string> Load(string root, bool requireFiles = true)
    {
        HashSet<string> files = new(StringComparer.Ordinal);
        foreach (string path in new[] { AudioCatalog.MusicPath, AudioCatalog.EffectsPath })
            files.UnionWith(Read(root, path, requireFiles).Files);
        return files;
    }

    public static AudioCatalog Read(string root, string relativePath, bool requireFiles = true)
    {
        string path = PackageFiles.Resolve(root, relativePath);
        if (!PackageFiles.Exists(path)) return new(AudioCatalog.CurrentSchemaVersion, []);
        using var stream = PackageFiles.OpenRead(path);
        var catalog = JsonSerializer.Deserialize<AudioCatalog>(stream, PackageFiles.JsonOptions)
            ?? throw new InvalidDataException("Empty audio catalog.");
        Validate(root, catalog, requireFiles, relativePath == AudioCatalog.MusicPath);
        return catalog;
    }

    public static void Validate(string root, AudioCatalog catalog, bool requireFiles = true, bool music = false)
    {
        if (catalog.SchemaVersion != AudioCatalog.CurrentSchemaVersion || catalog.Files is null ||
            catalog.Files.Distinct(StringComparer.Ordinal).Count() != catalog.Files.Length)
            throw new InvalidDataException("Invalid audio catalog.");
        if (catalog.Bindings is null || (!music && catalog.Bindings.Count != 0)) throw new InvalidDataException("Invalid audio bindings.");
        foreach (var (logical, physical) in catalog.Bindings)
        {
            _ = PackageFiles.Resolve(root, logical);
            if (catalog.Files.Contains(logical) || !catalog.Files.Contains(physical))
                throw new InvalidDataException("Audio binding must refer to an installed physical file: " + logical);
        }
        foreach (string path in catalog.Files)
        {
            string file = PackageFiles.ResolveRead(root, path);
            if (AudioFileFormats.Identify(file) is not { } format || (!music && format == AudioFileFormat.Wma))
                throw new InvalidDataException("Unsupported audio format: " + path);
            if (!requireFiles) continue;
            using var stream = File.OpenRead(file);
            ValidateHeader(stream, path);
        }
    }

    public static void ValidateHeader(Stream stream, string path)
    {
        var format = AudioFileFormats.Identify(path);
        if (format == AudioFileFormat.Wma) { Media.AsfMusic.ValidateHeader(stream); return; }
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        bool valid = format switch
        {
            AudioFileFormat.Wave => header[..4].SequenceEqual("RIFF"u8) && header[8..].SequenceEqual("WAVE"u8),
            AudioFileFormat.OggVorbis => header[..4].SequenceEqual("OggS"u8),
            AudioFileFormat.Mp3 => header[..3].SequenceEqual("ID3"u8) || (header[0] == 0xff && (header[1] & 0xe0) == 0xe0),
            _ => false
        };
        if (!valid) throw new InvalidDataException("Invalid audio file: " + path);
    }

    public static async Task WriteAsync(string root, string relativePath, AudioCatalog catalog, CancellationToken token = default)
    {
        Validate(root, catalog, music: relativePath == AudioCatalog.MusicPath);
        string path = PackageFiles.Resolve(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string pending = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(catalog, PackageFiles.JsonOptions), System.Text.Encoding.UTF8, token);
            File.Move(pending, path, overwrite: true);
        }
        finally { File.Delete(pending); }
    }
}
