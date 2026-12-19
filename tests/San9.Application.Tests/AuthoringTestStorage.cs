using System.Text.Json;
using San9.Content.Maps;
using San9.Content.Packages;
using San9.Content.Scenarios;

namespace San9.Application.Tests;

internal sealed class AuthoringTestStorage : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "san9-authoring-" + Guid.NewGuid().ToString("N"));

    public string ContentRoot => Path.Combine(_root, "content");
    public string UserRoot => Path.Combine(_root, "userdata");
    public PlayerContentPaths Player => new(ContentRoot, UserRoot);

    public static MapInstance EmptyMap(ScenarioInitialState scenario)
    {
        int width = scenario.Military?.Width ?? 4, height = scenario.Military?.Height ?? 4;
        return new(new(MapDefinition.CurrentSchemaVersion, "fixture", width, height,
            Enumerable.Repeat(new MapCellDefinition(0, 0, 0, null), width * height).ToArray(), []), []);
    }

    public Task WriteCatalogAsync(SharedScenarioData shared, ScenarioCatalogEntry[] scenarios)
    {
        var catalog = new ContentCatalog(ContentCatalog.CurrentSchemaVersion, "textures", "opening.json", scenarios)
        { OfficerFlags = "flags.json", Definitions = shared.DefinitionsPath, OfficerDefaults = shared.OfficersPath };
        return File.WriteAllTextAsync(Path.Combine(ContentRoot, "catalog.json"), JsonSerializer.Serialize(catalog, PackageFiles.JsonOptions));
    }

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
