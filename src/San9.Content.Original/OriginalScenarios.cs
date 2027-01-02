using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Importer.San9PkTc101;
using San9.Importer.San9PkTc101.Packages;
using San9.Importer.San9PkTc101.Interface;
using San9.Importer.San9PkTc101.Text;
using static San9.Importer.San9PkTc101.Packages.OriginalCatalog;

namespace San9.Content.Original;

/// <summary>Direct play consumes typed worlds. Editors and patches see the converter's logical documents.</summary>
internal sealed class OriginalScenarios(San9ImportSource source, TexturePackage textures, ContentIndex index)
{
    private readonly Lock _gate = new();
    private readonly string _root = source.Directory.Root;
    private (string File, OpeningDraft Draft)? _selected;
    private sealed record Shared(OriginalPublication Publication, Dictionary<string, Func<byte[]>> Files);

    internal void Register(ContentCatalog catalog)
    {
        var table = new San9MessageTable(source.Read("M_MsgPK.s9"));
        MessageDefinition Message(int id)
        {
            // Menu labels and scenario summaries are static. Keep full publication for gameplay and source calls.
            if ((uint)id >= table.Count) throw new InvalidDataException($"Missing opening message {id}.");
            var parsed = new OriginalMessageParser(source.OriginalTextEdits).Parse(table.Record(id), messageId: id);
            if (parsed.FullyParsed && parsed.SemanticsConfirmed && !MessageGraph.Walk(parsed.Definition.Nodes).OfType<MessageReference>().Any())
                return new(MessageGraph.Simplify(parsed.Definition.Nodes));
            lock (_gate)
                return new(MessageGraph.Simplify(source.Messages("M_MsgPK.s9", "messages", default).Messages[$"messages.{id}"].Nodes));
        }

        index.Model("catalog.json", catalog);
        index.Model(catalog.Opening, ReadOpening(source, textures, _root, Message));
        index.DeferredModel(catalog.OfficerFlags, () =>
        {
            lock (_gate) return ReadFlags(source, textures);
        });

        // Mods need the list of paths at mount time. Only a document read needs the publication baseline.
        var shared = new Lazy<Shared>(() => PrepareShared(catalog.Scenarios));
        string[] files = [DefinitionsPath, OfficersPath, SharedPlaceImporter.Reference.Geography,
            OriginalPresentation.PresentationPath, OriginalPresentation.IllustrationsPath, OriginalPresentation.TextPath,
            CommandsPath, MessagesPath, SharedPlaceImporter.Reference.Definition, SharedPlaceImporter.Reference.Locations];
        foreach (string path in files.Concat(PublicationMessageCatalog.Groups.Values.Append("presentation").Distinct()
            .Select(group => $"shared/messages/{group}.json")))
            index.Document(path, () => shared.Value.Files[path]());

        foreach (var entry in catalog.Scenarios) RegisterScenario(entry, Message, shared);
    }

    private void RegisterScenario(ScenarioCatalogEntry entry, Func<int, MessageDefinition> message, Lazy<Shared> shared)
    {
        string prefix = entry.Package + "/";
        string map = prefix + "map.json", scenario = prefix + "scenario.json", text = prefix + "messages/text.json";
        var manifest = index.DeferredModel<ScenarioContentManifest>(prefix + "content.json", () =>
        {
            using var input = File.OpenRead(source.Directory.File(FileName(entry)));
            var header = San9ScenarioArchive.ReadHeader(input);
            // The file slot labels the menu and save. The header still selects the movie and dialogue.
            var preview = ReadPreview(entry, header with { ScenarioId = Slot(entry) }, message);
            return new(ScenarioContent.CurrentSchemaVersion, new("../../../" + TexturesPath),
                map, scenario, text, [], OriginalPresentation.IllustrationsPath)
            {
                Preview = preview, ResourceRoot = "../../..", Presentation = OriginalPresentation.PresentationPath,
                OpeningMovie = OriginalMovies.OpeningFor(header.ScenarioId),
                SharedText = OriginalPresentation.TextPath, SharedMessages = MessagesPath,
                Locations = SharedPlaceImporter.Reference.Locations, Definitions = DefinitionsPath,
                OfficerDefaults = OfficersPath, Geography = SharedPlaceImporter.Reference.Geography
            };
        });
        index.Scenario(entry.Package, token => Read(entry, manifest.Value.Preview, token), token => Draft(entry, manifest.Value.Preview!, token));
        var editable = new Lazy<Dictionary<string, Func<byte[]>>>(() => Documents(entry, manifest.Value.Preview!, shared.Value));
        foreach (string path in new[] { map, scenario, text })
            index.Document(path, () => editable.Value[path]());
    }

    private Shared PrepareShared(ScenarioCatalogEntry[] entries)
    {
        var sites = new SharedMapSites([], []);
        OriginalDefaults defaults;
        ScenarioContent baseline;
        lock (_gate)
        {
            defaults = ReadShared(source, textures, sites, default);
            baseline = Read(entries[0], null, default, defaults);
        }
        Dictionary<string, Func<byte[]>> files = [];
        using var batch = Capture(files);
        var publication = OriginalPublication.StageSharedAsync(_root, defaults, baseline, batch, default).GetAwaiter().GetResult();
        files.Add(SharedPlaceImporter.Reference.Locations, () => ReadSites(entries, sites));
        return new(publication, files);
    }

    private ContentPublication Capture(Dictionary<string, Func<byte[]>> files) =>
        new((path, read) => files.Add(Path.GetRelativePath(_root, path).Replace('\\', '/'), read));

    // Retain only the highlighted scenario. Confirmation can reuse its parsed sections and world.
    private OpeningDraft Draft(ScenarioCatalogEntry entry, ScenarioPreviewEntry preview, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            string name = FileName(entry);
            if (_selected is { } selected)
            {
                if (selected.File == name) return selected.Draft;
                Release(selected.File);
            }
            try
            {
                var draft = CreateDraft(name, preview, token);
                _selected = (name, draft);
                return draft;
            }
            catch
            {
                source.ReleaseScenario(name);
                throw;
            }
        }
    }

    private OpeningDraft CreateDraft(string name, ScenarioPreviewEntry preview, CancellationToken token)
    {
        var (scenario, text) = source.World(name, token);
        var header = source.Scenario(name).Read(San9ScenarioArchive.ReadHeader);
        var common = InformationArtCompiler.CompileShared(source.Executable, scenario.Military!.Facilities,
            scenario.Information.Formations, textures.Library);
        var officers = scenario.Officers.Select(o => OfficerDefaults.From(o, text)).ToDictionary(o => o.Id);
        var display = OfficerComposition.ProjectText(text, officers.Values) with
        {
            MessageTags = ScenarioMessageTags.For(header.ScenarioId, header.ScenarioModeCode)
        };
        display.Entries[TextCatalog.ScenarioTitleKey] = MessageMarkup.Escape(preview.Title);
        return new(scenario with { OfficerCatalog = officers }, display,
            OfficerComposition.ProjectPortraits(common, officers.Values));
    }

    private ScenarioContent Read(ScenarioCatalogEntry entry, ScenarioPreviewEntry? preview, CancellationToken token,
        OriginalDefaults? defaults = null)
    {
        lock (_gate)
        {
            string name = FileName(entry);
            try
            {
                return ClientContentCompiler.Read(source, name, Path.Combine(_root, TexturesPath),
                    textures, PackageFiles.Resolve(_root, entry.Package), false, token, preview, defaults?.Display, defaults?.Biographies).Content;
            }
            finally { Release(name); }
        }
    }

    private void Release(string file)
    {
        source.ReleaseScenario(file);
        if (_selected?.File == file) _selected = null;
    }

    // Locations are shared across the catalog. Only additional fixed sites need another scenario's data.
    private byte[] ReadSites(ScenarioCatalogEntry[] entries, SharedMapSites baseline)
    {
        lock (_gate)
        {
            var sites = new SharedMapSites(new(baseline.Sites), new(baseline.Labels));
            foreach (var entry in entries)
            {
                string file = FileName(entry);
                try
                {
                    var archive = source.Scenario(file);
                    var zones = archive.Read(San9ScenarioZoneArchive.ReadKnownRecords);
                    var cities = archive.Read(San9ScenarioCityArchive.ReadKnownRecords);
                    if (!zones.Any(z => z.FixedBuildingId.HasValue && z.Durability != ushort.MaxValue &&
                            sites.Sites.GetValueOrDefault(50 + z.Id)?.FacilityType is null) &&
                        !cities.Where((c, id) => c.Durability != ushort.MaxValue && c.MaxDurability != ushort.MaxValue &&
                            sites.Sites.GetValueOrDefault(id)?.FacilityType is null).Any()) continue;
                    var (scenario, text) = source.World(file, default);
                    SharedPlaceImporter.Collect(sites, scenario, text);
                }
                finally { Release(file); }
            }
            return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(sites, PackageFiles.JsonOptions);
        }
    }

    private Dictionary<string, Func<byte[]>> Documents(ScenarioCatalogEntry entry, ScenarioPreviewEntry preview, Shared shared)
    {
        var content = Read(entry, preview, default, shared.Publication.Defaults);
        Dictionary<string, Func<byte[]>> files = [];
        using var batch = Capture(files);
        OriginalPublication.StageScenarioAsync(PackageFiles.Resolve(_root, entry.Package), content, batch, default, shared.Publication)
            .GetAwaiter().GetResult();
        return files;
    }
}
