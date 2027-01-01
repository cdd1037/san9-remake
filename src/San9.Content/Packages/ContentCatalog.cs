using System.Text.Json.Serialization;
using San9.Content.Interface;
using San9.Content.Scenarios;

namespace San9.Content.Packages;

public sealed record ScenarioCatalogEntry(string Id, string Package)
{
    // Only the player's index records provenance. Published catalogs contain just the ID and package.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceScenarioId { get; init; }
}

/// <summary>Shared authoring inputs and package discovery; world data belongs to individual scenarios.</summary>
public sealed record ContentCatalog(int SchemaVersion, string Textures, string Opening,
    ScenarioCatalogEntry[] Scenarios)
{
    public const int CurrentSchemaVersion = 6;
    internal IReadOnlySet<string>? BaseScenarioIds { get; init; }
    public SharedMapReference? SharedMap { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public string OfficerFlags { get; init; } = null!;
    [System.Text.Json.Serialization.JsonRequired] public string Definitions { get; init; } = null!;
    [System.Text.Json.Serialization.JsonRequired] public string OfficerDefaults { get; init; } = null!;
    public ScenarioCatalogEntry RequireScenario(string id) => Scenarios.SingleOrDefault(s => s.Id == id)
        ?? throw new InvalidDataException($"Unknown scenario: {id}.");
}

public sealed record OpeningAudioDefinition(string Music, string GameStartSound, Dictionary<string, string> Sounds)
{
    public void Validate(string root, StartMenuMedia? media = null)
    {
        foreach (string role in new[] { Music, GameStartSound }.Concat(media?.Music.Rows.Select(row => row.Role) ?? []))
            if (string.IsNullOrWhiteSpace(role) || !Sounds.TryGetValue(role, out string? path) ||
                AudioFileFormats.Identify(PackageFiles.Resolve(root, path)) is not { } format ||
                (role == GameStartSound && format == AudioFileFormat.Wma))
                throw new InvalidDataException("Missing or invalid opening audio asset: " + role);
    }
}

[System.Text.Json.Serialization.JsonConverter(typeof(OpeningContentJsonConverter))]
public sealed record OpeningContent(StartMenuPresentation Menu, ScenarioSelectionPresentation Selection)
{
    public const int CurrentSchemaVersion = 2;
    [System.Text.Json.Serialization.JsonRequired] public OpeningAudioDefinition Audio { get; init; } = null!;
}

public static class ContentCatalogFiles
{
    public static async Task<ContentCatalog> LoadAsync(string root, CancellationToken token = default, PlayerContentPaths? player = null)
    {
        var catalog = await LoadBaseAsync(root, token);
        return player is null ? catalog : WithPlayerScenarios(root, catalog,
            await PlayerDefinitionFiles.ReadOptionalAsync(player.ScenarioIndex, token));
    }

    public static ContentCatalog WithPlayerScenarios(string root, ContentCatalog catalog, byte[]? additions)
    {
        if (additions is null) return catalog;
        var entries = System.Text.Json.JsonSerializer.Deserialize<ScenarioCatalogEntry[]>(PackageFiles.JsonPayload(additions).Span, PackageFiles.JsonOptions)
            ?? throw new InvalidDataException("自制剧本目录为空。");
        ContentStructure.Validate(entries);
        var combined = catalog with
        {
            Scenarios = [.. catalog.Scenarios, .. entries],
            BaseScenarioIds = catalog.BaseScenarioIds ?? catalog.Scenarios.Select(s => s.Id).ToHashSet()
        };
        Validate(root, combined);
        return combined;
    }

    public static async Task<ContentCatalog> LoadBaseAsync(string root, CancellationToken token = default)
    {
        var catalog = await PackageFiles.ReadAsync<ContentCatalog>(Path.Combine(root, "catalog.json"), token);
        Validate(root, catalog);
        return catalog with { BaseScenarioIds = PackageOverlay.FindBaseScenarioIds(root) };
    }

    public static void Validate(string root, ContentCatalog catalog)
    {
        if (catalog.SchemaVersion != ContentCatalog.CurrentSchemaVersion || catalog.Scenarios.Length == 0 ||
            catalog.Scenarios.Select(s => s.Id).Distinct().Count() != catalog.Scenarios.Length ||
            catalog.Scenarios.Any(s => string.IsNullOrWhiteSpace(s.Id)))
            throw new InvalidDataException("Invalid content catalog.");
        _ = PackageFiles.Resolve(root, catalog.Textures);
        _ = PackageFiles.Resolve(root, catalog.Opening);
        _ = PackageFiles.Resolve(root, catalog.OfficerFlags);
        _ = PackageFiles.Resolve(root, catalog.Definitions);
        _ = PackageFiles.Resolve(root, catalog.OfficerDefaults);
        foreach (var scenario in catalog.Scenarios) _ = PackageFiles.Resolve(root, scenario.Package);
    }

    public static async Task<Authoring.OfficerFlagCatalog> LoadOfficerFlagsAsync(string root, ContentCatalog catalog, CancellationToken token = default)
    {
        var flags = await PackageFiles.ReadAsync<Authoring.OfficerFlagCatalog>(PackageFiles.Resolve(root, catalog.OfficerFlags), token);
        flags.Validate(); return flags;
    }

    public static async Task<(ScenarioDefinitions Definitions, OfficerDefaultsCatalog Officers)> LoadAuthoringAsync(
        string root, ContentCatalog catalog, CancellationToken token = default, PlayerContentPaths? player = null)
    {
        var definitionsTask = PlayerRuleFiles.LoadAsync(PackageFiles.Resolve(root, catalog.Definitions), player, token);
        var officersTask = PackageFiles.ReadAsync<OfficerDefaultsCatalog>(PackageFiles.Resolve(root, catalog.OfficerDefaults), token);
        await Task.WhenAll(definitionsTask, officersTask);
        var definitions = await definitionsTask;
        var officers = await PlayerOfficerFiles.LoadAsync(await officersTask, player?.Officers, token);
        if (definitions.SchemaVersion != ScenarioDefinitions.CurrentSchemaVersion ||
            officers.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported shared authoring data version; reconvert the package.");
        OfficerComposition.Index(officers.Officers);
        return (definitions, officers);
    }

    private static async Task<ScenarioPreviewEntry> ReadPreviewAsync(string root, ContentCatalog catalog,
        ScenarioCatalogEntry entry, CancellationToken token, PlayerContentPaths? player)
    {
        string package = PackageFiles.Resolve(root, entry.Package);
        var preview = await ScenarioContentFiles.LoadPreviewAsync(package, token, player);
        if (preview.Id != entry.Id) throw new InvalidDataException($"Scenario preview identity differs from catalog: {entry.Id}.");
        if (!preview.KeepCategory && catalog.BaseScenarioIds?.Contains(entry.Id) == false)
            return preview with { CategoryId = ScenarioPreviewCategory.ExpansionId };
        return preview;
    }

    public static Task<ScenarioPreviewEntry[]> LoadPreviewsAsync(string root, ContentCatalog catalog, CancellationToken token = default, PlayerContentPaths? player = null) =>
        Task.WhenAll(catalog.Scenarios.Select(entry => ReadPreviewAsync(root, catalog, entry, token, player)));

    // Only the new-game browser isolates broken entries. Publishing, editing and
    // explicit verification must still surface the first invalid package.
    public static async Task<ScenarioSelectionPresentation> LoadSelectionAsync(PlayerContentPaths player,
        ScenarioSelectionPresentation selection, Action<string> warn, CancellationToken token)
    {
        string root = player.ContentRoot;
        var catalog = await LoadAsync(root, token, player);
        var previews = new List<ScenarioPreviewEntry>();
        foreach (var entry in catalog.Scenarios)
        {
            token.ThrowIfCancellationRequested();
            try { previews.Add(await ReadPreviewAsync(root, catalog, entry, token, player)); }
            catch (Exception error) when (error is not OperationCanceledException)
            { warn($"跳过剧本 {entry.Id}，无法读取预览。{error.Message}"); }
        }
        var result = selection.WithEntries([.. previews]);
        var entries = result.Entries.Where(entry =>
        {
            if (result.Accepts(entry)) return true;
            warn($"跳过剧本 {entry.Id}，预览资料无效。");
            return false;
        }).ToArray();
        if (entries.Length == 0) throw new InvalidDataException("没有可用的剧本，请在模组管理中执行完整检查。");
        return result with { Entries = entries, Categories = result.Categories.Where(c => entries.Any(e => e.CategoryId == c.Id)).ToArray() };
    }

    public static async Task<OpeningContent> LoadOpeningAsync(string root, ContentCatalog catalog, CancellationToken token = default, PlayerContentPaths? player = null)
    {
        var opening = await LoadMenuAsync(root, catalog, token);
        return opening with { Selection = opening.Selection.WithEntries(await LoadPreviewsAsync(root, catalog, token, player)) };
    }

    public static async Task<OpeningContent> LoadMenuAsync(string root, ContentCatalog catalog, CancellationToken token)
    {
        var opening = await PackageFiles.ReadAsync<OpeningContent>(PackageFiles.Resolve(root, catalog.Opening), token);
        if (opening.Audio is null) throw new InvalidDataException("Missing opening audio definition.");
        opening.Audio.Validate(root, opening.Menu.Media);
        _ = AudioCatalogFiles.Load(root);
        return opening;
    }
}
