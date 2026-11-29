using System.Text.Json;
using San9.Content.Packages;

namespace San9.Application.Tests;

internal sealed class AuthoringTestStorage : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "san9-authoring-" + Guid.NewGuid().ToString("N"));

    public string ContentRoot => Path.Combine(_root, "content");
    public string UserRoot => Path.Combine(_root, "userdata");
    public PlayerContentPaths Player => new(ContentRoot, UserRoot);

    public static async Task<byte[]> WriteJsonAsync<T>(string path, T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, ScenarioContentFiles.DataJsonOptions);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes);
        return bytes;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
