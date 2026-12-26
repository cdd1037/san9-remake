using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using San9.Content.Maps;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Content.Packages;

public sealed record SharedMapReference(string Definition, string Geography, string Locations);
public sealed record MapSite(string NameKey, MapCell Cell, Footprint Footprint, int? FacilityType, bool IsCity)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameSuffix { get; init; }
    public int? DisplayType { get; init; } = FacilityType;
}
public sealed record SharedMapSites(Dictionary<int, MapSite> Sites, Dictionary<string, string> Labels)
{
    public string SiteName(int id)
    {
        var site = Sites[id];
        return Labels.TryGetValue(site.NameKey, out var label) && !string.IsNullOrWhiteSpace(label)
            ? MessageMarkup.Plain(label) + site.NameSuffix
            : throw new InvalidDataException($"地点 {id} 缺少地名 {site.NameKey}。");
    }

    public MapBuildingPlacement[] Buildings(IEnumerable<int> ids) => ids.Select(id =>
    {
        var site = Sites[id];
        return new MapBuildingPlacement(id, site.Cell.X, site.Cell.Y, site.DisplayType ?? -1);
    }).ToArray();

    public void Validate(MapDefinition map)
    {
        var occupied = new List<MapOccupancy>();
        foreach (var (id, site) in Sites)
        {
            _ = SiteName(id);
            var cell = site.Cell;
            if (cell.X < 0 || cell.Y < 0 || cell.X >= map.Width || cell.Y >= map.Height || !site.Footprint.IsValid)
                throw new InvalidDataException($"地点 {id} 的位置或占地无效。");
            var area = new MapOccupancy(MapCoordinates.Center(cell), site.Footprint);
            if (area.Left < 0 || area.Top < 0 || area.Right > (long)map.Width * MapCoordinates.UnitsPerCell ||
                area.Bottom > (long)map.Height * MapCoordinates.UnitsPerCell || occupied.Any(area.Overlaps))
                throw new InvalidDataException($"地点 {id} 的占地越界或重叠。");
            occupied.Add(area);
        }
    }

    // The wire document owns scenario state. Runtime records also carry resolved coordinates.
    public static JsonElement StateOnly(ScenarioDocument document)
    {
        var node = JsonSerializer.SerializeToNode(document, ScenarioContentFiles.DataJsonOptions)!.AsObject();
        foreach (var site in node["settlements"]!.AsArray()) { site!.AsObject().Remove("x"); site.AsObject().Remove("y"); }
        foreach (var field in new[] { "militaryPlaces", "unbuiltPlaces" })
            foreach (var site in node[field]!.AsArray()) site!.AsObject().Remove("position");
        return JsonSerializer.SerializeToElement(node);
    }

    public T Resolve<T>(JsonElement state, bool includeMilitary = true) =>
        Resolve<T>(state, includeMilitary, editing: false);

    public ScenarioDocument ResolveEdited(string text)
    {
        using var input = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        try { return Resolve<ScenarioDocument>(input.RootElement, includeMilitary: true, editing: true); }
        catch (JsonException error)
        {
            // Coordinates were inserted into an in-memory object. Its byte offsets no longer
            // correspond to the input. Report the field path instead of a misleading line.
            throw new InvalidDataException($"请检查字段 {error.Path}。{error.Message.Split(" Path: ")[0]}", error);
        }
    }

    private T Resolve<T>(JsonElement state, bool includeMilitary, bool editing)
    {
        if (state.ValueKind != JsonValueKind.Object) throw new InvalidDataException("剧本初始状态须为 JSON 对象。");
        var node = JsonObject.Create(state)!;
        IEnumerable<JsonObject> Places(string field)
        {
            if (node[field] is not JsonArray entries) throw new InvalidDataException($"缺少地点列表 {field}。");
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i] is not JsonObject item || item["id"] is not JsonValue id || !id.TryGetValue<int>(out _))
                    throw new InvalidDataException($"请检查 {field}[{i}] 的地点 ID。");
                if (editing && (item.ContainsKey("x") || item.ContainsKey("y") || item.ContainsKey("position")))
                    throw new InvalidDataException($"{field}[{i}] 的位置由共享地图定义。请在地图编辑器中移动地点。");
                yield return item;
            }
        }
        foreach (var item in Places("settlements"))
        {
            var cell = Require(item).Cell;
            item["x"] = cell.X; item["y"] = cell.Y;
        }
        if (includeMilitary)
            foreach (var field in new[] { "militaryPlaces", "unbuiltPlaces" })
                foreach (var item in Places(field))
                    item["position"] = JsonSerializer.SerializeToNode(MapCoordinates.Center(Require(item).Cell), ScenarioContentFiles.DataJsonOptions);
        var options = editing ? ScenarioContentFiles.EditorJsonOptions : ScenarioContentFiles.DataJsonOptions;
        var value = node.Deserialize<T>(options) ?? throw new InvalidDataException("Empty scenario.");
        ContentStructure.Validate(value);
        return value;
    }

    private MapSite Require(JsonNode item)
    {
        int id = item["id"]!.GetValue<int>();
        return Sites.TryGetValue(id, out var site) ? site : throw new InvalidDataException($"共享地图缺少地点 {id}。");
    }

    public static async Task<T> ReadScenarioAsync<T>(string root, ScenarioContentManifest manifest, CancellationToken token, bool includeMilitary = true, PlayerContentPaths? player = null)
        => (await ReadWithSitesAsync<T>(root, manifest, token, includeMilitary, player)).Document;

    internal static async Task<(T Document, SharedMapSites? Sites)> ReadWithSitesAsync<T>(string root, ScenarioContentManifest manifest,
        CancellationToken token, bool includeMilitary, PlayerContentPaths? player)
    {
        string path = PlayerDefinitionFiles.ActivePath(PackageFiles.Resolve(root, manifest.Scenario), player);
        if (manifest.Locations is null) return (await PackageFiles.ReadAsync<T>(path, token), null);
        var sites = await PackageFiles.ReadAsync<SharedMapSites>(PlayerDefinitionFiles.ActivePath(PackageFiles.Resolve(root, manifest.Locations), player), token);
        return (sites.Resolve<T>(await PackageFiles.ReadAsync<JsonElement>(path, token), includeMilitary), sites);
    }
}
