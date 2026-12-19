using System.Text.Json;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Importer.San9PkTc101.Interface;

namespace San9.Importer.San9PkTc101.Packages;

/// <summary>Shared bindings depend on source roles and catalogs, never on a running world.</summary>
public static class PresentationImporter
{
    internal const string PresentationPath = "shared/presentation.json";
    internal const string IllustrationsPath = "shared/illustrations.json";
    internal const string TextPath = "shared/messages/text.json";

    internal static CommandPresentation Compile(San9ImportSource source, TexturePackage textures,
        IReadOnlyList<San9ScenarioPersonRecord> people)
    {
        var mapAudio = MapAudioCompiler.Compile(source.Executable);
        var battle = BattlePresentationCompiler.Compile(source.Executable, textures.Library);
        var commands = CommandPresentationCompiler.Compile(people, source.Audio);
        var presentation = commands with
        {
            Decisions = commands.Decisions with { TrainingDemonstrations = battle.Training },
            MapAudio = mapAudio.Definition, Battle = battle.Definition,
            Diplomacy = DiplomacyPresentationCompiler.Compile(textures.Library),
            Ending = EndingPresentationCompiler.Compile(textures.Library)
        };
        foreach (var sound in mapAudio.Sources.Concat(MapAudioCompiler.MusicSources).Concat(battle.Sources))
            presentation.Sounds.Add(sound.Role, AudioAssetCompiler.Path(AudioAssetCompiler.Resolve(source.Audio, sound.File)));
        return presentation;
    }

    public static async Task RebuildTextAsync(string gameDirectory, string output, Action<string>? progress = null,
        CancellationToken token = default, bool originalTextEdits = true)
    {
        var source = await San9ImportSource.OpenAsync(gameDirectory, token, originalTextEdits);
        using var operation = ImportOperation.Acquire(output);
        var catalog = await ContentCatalogFiles.LoadBaseAsync(output, token);
        var manifest = await ScenarioContentFiles.ReadManifestAsync(PackageFiles.Resolve(output, catalog.RequireScenario("0").Package),
            token, usePlayerManifest: false);
        if (manifest.SharedText != TextPath || manifest.Locations is null)
            throw new InvalidDataException("Shared text requires a complete catalog import.");
        var (baseline, text) = source.World("D_Sce001.S9", token);
        var sites = new SharedMapSites([], []);
        SharedPlaceImporter.Collect(sites, baseline, text);
        var entries = SharedDisplayContent.CommonEntries(text, baseline.Officers.Select(p => OfficerDefaults.From(p, text)), sites.Labels);
        using var publication = new ContentPublication();
        bool changed = await StageChangedAsync(publication, PackageFiles.Resolve(output, TextPath), entries, token);
        publication.Commit(token);
        progress?.Invoke($"Updated shared static text: {(changed ? 1 : 0)} files; scenario packages preserved.");
    }

    public static async Task RebuildAsync(string gameDirectory, string output, Action<string>? progress = null,
        CancellationToken token = default)
    {
        var source = await San9ImportSource.OpenAsync(gameDirectory, token);
        using var operation = ImportOperation.Acquire(output);
        output = Path.GetFullPath(output);
        string Resolve(string path) => PackageFiles.Resolve(output, path);
        var catalog = await ContentCatalogFiles.LoadBaseAsync(output, token);
        var manifest = await ScenarioContentFiles.ReadManifestAsync(Resolve(catalog.RequireScenario("0").Package), token, usePlayerManifest: false);
        if (manifest.Presentation != PresentationPath || manifest.Illustrations != IllustrationsPath ||
            manifest.SharedMessages is null || manifest.Locations is null || manifest.SharedText is null)
            throw new InvalidDataException("Shared presentation requires a complete catalog import.");

        var textures = await source.LoadTexturesAsync(Resolve(catalog.Textures), token);
        var definitions = await PackageFiles.ReadAsync<ScenarioDefinitions>(Resolve(catalog.Definitions), token);
        var military = definitions.Military ?? throw new InvalidDataException("Missing shared military definitions.");
        var people = source.Scenario("D_Sce001.S9").Read(San9ScenarioPersonArchive.ReadKnownRecords);
        var presentation = Compile(source, textures, people);
        var illustrations = InformationArtCompiler.CompileShared(source.Executable, military.Facilities, definitions.Information.Formations, textures.Library);

        var officers = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(Resolve(catalog.OfficerDefaults), token);
        var sites = await PackageFiles.ReadAsync<SharedMapSites>(Resolve(manifest.Locations), token);
        var text = new TextCatalog(TextCatalog.CurrentSchemaVersion,
            await PackageFiles.ReadAsync<Dictionary<string, string>>(Resolve(manifest.SharedText), token))
            { Messages = await MessageLibraryFiles.LoadAsync(Resolve(manifest.SharedMessages), token) };
        var ids = officers.Officers.Select(p => p.Id).ToArray();
        var images = textures.Library.Assets.Concat(textures.Skin.Assets).DistinctBy(a => a.Id).ToArray();
        presentation.Validate(text, ids, sites.Sites.Keys);
        if (definitions.Trainees is { } training)
            TrainingMessages.Validate(presentation, training.Curriculum.Length, illustrations, textures.Library.Assets);
        presentation.Diplomacy?.Validate(images);
        presentation.Ending?.Validate(images, presentation.Decisions.Shared.Keys.Where(k => k.StartsWith("ending-", StringComparison.Ordinal))
            .Select(k => k[7..]), definitions.Information.CountryTitles.Select(t => t.Id));
        presentation.Battle?.Validate(text, presentation.Sounds, ids, military.Tactics.Where(t => definitions.Information.Tactics.Any(c => c.Id == t.Id)), images);
        presentation.Capture?.ValidateReferences(military.Facilities.Select(f => f.Id), illustrations);
        presentation.MapAudio?.ValidateReferences(textures.Map.Units, definitions.Information.Ranks.Select(r => r.Id),
            military.Facilities.Select(f => f.Id));
        foreach (string path in presentation.Sounds.Values) _ = Resolve(path);

        using var publication = new ContentPublication();
        int changed = 0;
        if (await StageChangedAsync(publication, Resolve(PresentationPath), presentation, token)) changed++;
        if (await StageChangedAsync(publication, Resolve(IllustrationsPath), illustrations, token)) changed++;
        publication.Commit(token);
        progress?.Invoke($"Updated shared presentation: {changed} files; scenario packages and media preserved.");
    }

    private static async Task<bool> StageChangedAsync<T>(ContentPublication publication, string path, T value, CancellationToken token)
    {
        var options = ScenarioContentFiles.DataJsonOptions;
        if (File.Exists(path) && (await File.ReadAllBytesAsync(path, token)).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(value, options)))
            return false;
        await publication.StageAsync(path, value, options, token);
        return true;
    }
}
