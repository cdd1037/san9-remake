using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace San9.Content.Packages;

public static class PackageFiles
{
    /// <summary>Physical path for a media decoder. JSON readers use OpenRead instead.</summary>
    public static string ResolveRead(string root, string relative) => PackageOverlay.Resolve(Resolve(root, relative)).Path;

    public static bool Exists(string path)
    {
        var (file, data) = PackageOverlay.Resolve(path);
        return data is not null || File.Exists(file);
    }

    public static Stream OpenRead(string path)
    {
        var (file, data) = PackageOverlay.Resolve(path);
        return data is null ? File.OpenRead(file) : new MemoryStream(data.Value, writable: false);
    }

    public static Task<byte[]> ReadBytesAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (file, data) = PackageOverlay.Resolve(path);
        return data is null ? File.ReadAllBytesAsync(file, token) : Task.FromResult(data.Value.ToArray());
    }

    // Match stream deserialization without changing the original bytes used for conflict detection.
    public static ReadOnlyMemory<byte> JsonPayload(ReadOnlyMemory<byte> bytes) =>
        bytes.Span.StartsWith(System.Text.Encoding.UTF8.Preamble) ? bytes[System.Text.Encoding.UTF8.Preamble.Length..] : bytes;

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public static string Resolve(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative[0] == '\\' ||
            (relative.Length >= 2 && char.IsAsciiLetter(relative[0]) && relative[1] == ':'))
            throw new InvalidDataException("Asset path must be relative.");
        string directory = Path.GetFullPath(root);
        if (!Path.EndsInDirectorySeparator(directory)) directory += Path.DirectorySeparatorChar;
        string result = Path.GetFullPath(Path.Combine(directory, relative));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!result.StartsWith(directory, comparison)) throw new InvalidDataException("Asset path escapes package.");
        return result;
    }

    public static async Task<T> ReadAsync<T>(string path, CancellationToken token = default)
    {
        await using var stream = OpenRead(path);
        var value = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, token) ?? throw new InvalidDataException("Empty content file.");
        ContentStructure.Validate(value);
        return value;
    }
}
