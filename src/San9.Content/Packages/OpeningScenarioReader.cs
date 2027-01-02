using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Content.Packages;

public sealed record OpeningDraft(ScenarioInitialState Scenario, TextCatalog Text, Dictionary<string, string> IllustrationRoles);
public sealed record OpeningSettlement(SettlementKind Kind, int? OwnerId, bool IsDormant, bool CanHostPersons);
public sealed record OpeningRoster(int Year, bool NaturalDeathsEnabled, OfficerDefaults[] Candidates, OpeningSettlement[] Settlements);

/// <summary>One visit to the scenario list. Moving focus cancels a row, never the shared officer read.</summary>
public sealed class OpeningScenarioReader(PlayerContentPaths player, CancellationToken lifetime)
{
    private sealed record Placement(int Id);
    private sealed record RosterDocument(int SchemaVersion, int Year, bool NaturalDeathsEnabled,
        Placement[] Officers, OfficerDefaults[] AdditionalOfficerDefaults, OpeningSettlement[] Settlements);

    private readonly Dictionary<string, Task<OfficerDefaultsCatalog>> _libraries = [];

    private async Task<(string Root, ScenarioContentManifest Manifest, ContentIndex.ScenarioReaders? Direct)> ReadInputsAsync(
        string id, CancellationToken token)
    {
        var catalog = await ContentCatalogFiles.LoadAsync(player.ContentRoot, token, player);
        string package = PackageFiles.Resolve(player.ContentRoot, catalog.RequireScenario(id).Package);
        var manifest = await ScenarioContentFiles.ReadManifestAsync(package, token, player: player);
        string root = ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot);
        return (root, manifest, PackageOverlay.Scenario(package, player));
    }

    private async Task<OfficerDefaultsCatalog> OfficersAsync(string root, ScenarioContentManifest manifest, CancellationToken token)
    {
        string path = PackageFiles.Resolve(root, manifest.OfficerDefaults);
        Task<OfficerDefaultsCatalog> library;
        lock (_libraries)
        {
            if (!_libraries.TryGetValue(path, out library!) || library.IsFaulted || library.IsCanceled)
                _libraries[path] = library = ScenarioDataFiles.ReadOfficersAsync(path, player, lifetime);
        }
        var officers = await library.WaitAsync(token);
        if (officers.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported officer data version; reconvert the package.");
        return officers;
    }

    public async Task<OpeningRoster> LoadRosterAsync(string id, CancellationToken token)
    {
        var (root, manifest, direct) = await ReadInputsAsync(id, token);
        if (direct is not null)
        {
            var state = direct.Draft(token).Scenario;
            var available = state.OfficerCatalog.Values.ExceptBy(state.Officers.Select(o => o.State.Id), p => p.Id).ToArray();
            return new(state.Year, state.NaturalDeathsEnabled, available,
                state.Settlements.Select(s => new OpeningSettlement(s.Kind, s.OwnerId, s.IsDormant, s.CanHostPersons)).ToArray());
        }
        var officers = await OfficersAsync(root, manifest, token);
        // Site coordinates, rule definitions and map projection are irrelevant to these fields.
        string path = player.ActivePath(PackageFiles.Resolve(root, manifest.Scenario));
        var document = await PackageFiles.ReadAsync<RosterDocument>(path, token);
        if (document.SchemaVersion != ScenarioDocument.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported scenario data version; reconvert the package.");
        var candidates = officers.Officers.Concat(document.AdditionalOfficerDefaults)
            .ExceptBy(document.Officers.Select(o => o.Id), p => p.Id).ToArray();
        return new(document.Year, document.NaturalDeathsEnabled, candidates, document.Settlements);
    }

    public async Task<OpeningDraft> LoadDraftAsync(string id, CancellationToken token)
    {
        var (root, manifest, direct) = await ReadInputsAsync(id, token);
        if (direct is not null) return direct.Draft(token);
        var officers = await OfficersAsync(root, manifest, token);
        var reader = new ScenarioDataFiles.ScenarioReader(root, player);
        var (scenario, profiles, _, sites) = await reader.ReadAsync(manifest, token, preparedOfficers: officers);
        var display = await ScenarioContentFiles.ReadSelectionDisplayAsync(manifest, root, profiles, sites, token);
        return new(scenario, display.Text, display.IllustrationRoles);
    }
}
