using System.Text.Json;
using System.Text.Json.Serialization;
using San9.Content.Packages;
using San9.Content.Scenarios;

namespace San9.Application.Authoring;

public static class PortraitUsage
{
    private sealed record ScenarioPeople([property: JsonRequired] ScenarioPerson[] Officers,
        [property: JsonRequired] OfficerDefaults[] AdditionalOfficerDefaults);

    private sealed record ScenarioPerson([property: JsonRequired] int Id, [property: JsonRequired] OfficerDefaultsOverrides Overrides);

    public static async Task<(string Key, string Name)[]> ReadAsync(string root, string? createdOfficersPath,
        CancellationToken token = default)
    {
        var catalog = await ContentCatalogFiles.LoadAsync(root, token);
        byte[]? personal = createdOfficersPath is null ? null : await PlayerDefinitionFiles.ReadOptionalAsync(createdOfficersPath, token);
        var defaults = new Dictionary<string, IReadOnlyDictionary<int, OfficerDefaults>>(StringComparer.OrdinalIgnoreCase);
        var users = new HashSet<(string Key, string Name)>();
        await ReadDefaults(PackageFiles.Resolve(root, catalog.OfficerDefaults));
        foreach (var entry in catalog.Scenarios)
        {
            string package = PackageFiles.Resolve(root, entry.Package);
            var manifest = await ScenarioContentFiles.ReadManifestAsync(package, token);
            string resources = ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot);
            var people = await ReadDefaults(PackageFiles.Resolve(resources, manifest.OfficerDefaults));
            string path = PlayerDefinitionFiles.ActivePath(PackageFiles.Resolve(resources, manifest.Scenario));
            await using var stream = File.OpenRead(path);
            var scenario = await JsonSerializer.DeserializeAsync<ScenarioPeople>(stream, ScenarioContentFiles.DataJsonOptions, token)
                ?? throw new InvalidDataException($"剧本 {entry.Id} 缺少武将资料。");
            string Scope(string name) => $"{name}（剧本 {entry.Id}）";
            var additional = scenario.AdditionalOfficerDefaults.ToDictionary(o => o.Id);
            foreach (var person in additional.Values)
                if (person.PortraitKey is { } key) users.Add((key, Scope(person.Name)));
            foreach (var person in scenario.Officers)
                if (person.Overrides.PortraitKey?.Value is { } key)
                {
                    var profile = additional.GetValueOrDefault(person.Id) ?? people.GetValueOrDefault(person.Id);
                    users.Add((key, Scope(profile?.Name ?? $"武将 {person.Id}")));
                }
        }
        return users.OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();

        async Task<IReadOnlyDictionary<int, OfficerDefaults>> ReadDefaults(string path)
        {
            if (defaults.TryGetValue(path, out var known)) return known;
            var data = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(PlayerDefinitionFiles.ActivePath(path), token);
            if (data.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion)
                throw new InvalidDataException("人物资料版本不符，请重建内容包。");
            var index = PlayerOfficerFiles.Merge(data, personal).Officers.ToDictionary(o => o.Id);
            foreach (var person in index.Values)
                if (person.PortraitKey is { } key) users.Add((key, person.Name));
            defaults.Add(path, index);
            return index;
        }
    }
}
