using System.Globalization;
using San9.Content.Authoring;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Text;
using San9.Importer.San9PkTc101.Interface;
using San9.Importer.San9PkTc101.Scenarios;
using San9.Importer.San9PkTc101.Text;

namespace San9.Importer.San9PkTc101.Packages;

internal static class OriginalCatalog
{
    internal const string TexturesPath = "shared/textures";
    internal const string DefinitionsPath = "shared/definitions.json";
    internal const string OfficersPath = "shared/officer-defaults.json";
    internal const string CommandsPath = "shared/messages/commands.json";
    internal const string MessagesPath = "shared/messages/library.json";

    internal static ContentCatalog Create(SharedMapReference? map)
    {
        var entries = Enumerable.Range(0, ScenarioSelectionPresentationCompiler.ScenarioCount).Select(number =>
        {
            string id = number.ToString(CultureInfo.InvariantCulture);
            return new ScenarioCatalogEntry(id, $"scenarios/{ScenarioSelectionPresentationCompiler.Category(number)}/scenario-{id}");
        }).ToArray();
        return new(ContentCatalog.CurrentSchemaVersion, TexturesPath, "shared/opening.json", entries)
        {
            SharedMap = map, OfficerFlags = "shared/officer-flags.json",
            Definitions = DefinitionsPath, OfficerDefaults = OfficersPath
        };
    }

    internal static ushort Slot(ScenarioCatalogEntry entry) => ushort.Parse(entry.Id, CultureInfo.InvariantCulture);
    internal static string FileName(ScenarioCatalogEntry entry) => $"D_Sce{Slot(entry) + 1:D3}.S9";

    internal static ScenarioPreviewEntry ReadPreview(ScenarioCatalogEntry entry, San9ScenarioHeader header, Func<int, MessageDefinition> message)
    {
        var preview = ScenarioSelectionPresentationCompiler.CompileEntry(header, message);
        if (preview.Id != entry.Id) throw new InvalidDataException($"Scenario identity differs from {FileName(entry)}.");
        return preview;
    }

    internal static OriginalDefaults ReadShared(
        San9ImportSource source, TexturePackage textures, SharedMapSites sites, CancellationToken token)
    {
        var (baseline, baselineText) = source.World("D_Sce001.S9", token);
        var scenario = CreateSharedScenario(baseline, baselineText);
        SharedPlaceImporter.Collect(sites, baseline, baselineText);
        var people = source.Scenario("D_Sce001.S9").Read(San9ScenarioPersonArchive.ReadKnownRecords);
        var display = new SharedDisplayContent(OriginalPresentation.PresentationPath, OriginalPresentation.Compile(source, textures, people),
            OriginalPresentation.IllustrationsPath, InformationArtCompiler.CompileShared(source.Executable, baseline.Military!.Facilities,
                baseline.Information.Formations, textures.Library),
            OriginalPresentation.TextPath, SharedDisplayContent.CommonEntries(baselineText, scenario.Officers.Officers, sites.Labels), sites.Labels);
        return new(scenario, display, people.Take(700).Select(p => p.BiographyResourceCode).ToArray());
    }

    internal static SharedScenarioData CreateSharedScenario(San9.Content.Scenarios.ScenarioInitialState baseline, TextCatalog text) =>
        SharedScenarioData.From(baseline, DefinitionsPath, OfficersPath, SharedPlaceImporter.Reference.Geography, text,
            minimumNextOfficerId: San9ScenarioPersonArchive.RecordCount, minimumNextTreasureId: San9ScenarioItemArchive.RecordCount);

    internal static OfficerFlagCatalog ReadFlags(San9ImportSource source, TexturePackage textures)
    {
        using var names = new ScenarioTextReader(source.Read("M_MsgPK.s9"), source.Executable, source.OriginalTextEdits);
        var people = source.Scenario("D_Sce001.S9").Read(San9ScenarioPersonArchive.ReadKnownRecords);
        var flags = OfficerFlagCatalogCompiler.Compile(people, names.Surname);
        flags.ValidateReferences(textures.Map.Clips.Select(c => c.Id).ToHashSet());
        return flags;
    }

    internal static OpeningContent ReadOpening(San9ImportSource source,
        TexturePackage textures, string output, Func<int, MessageDefinition> message)
    {
        byte[] exe = source.Executable;
        var map = OpeningMapCompiler.Compile(exe, source.Read("G_MMap.s9"), textures.Library);
        var selection = ScenarioSelectionPresentationCompiler.Compile(exe, textures.Library, message, [], map);
        var preparedAudio = source.Audio;
        Dictionary<string, string> sounds = [];
        foreach (var (role, file) in new[] { ("setup", "BGM/BGM_02"), ("game-start", "SE/SE_S001") })
        {
            string original = AudioAssetCompiler.Resolve(preparedAudio, file);
            string path = AudioAssetCompiler.Path(original);
            sounds.Add(role, path);
        }
        var tracks = Enumerable.Range(1, 23).Select(number =>
        {
            string path = AudioAssetCompiler.Path(AudioAssetCompiler.Resolve(preparedAudio, $"BGM/BGM_{number:D2}"));
            if (path == sounds["setup"]) return "setup";
            string role = Path.GetFileNameWithoutExtension(path);
            sounds.Add(role, path);
            return role;
        }).ToArray();
        var opening = new OpeningContent(StartMenuPresentationCompiler.Compile(textures.Library, message, tracks), selection)
            { Audio = new("setup", "game-start", sounds) };
        opening.Audio.Validate(output, opening.Menu.Media);
        return opening;
    }
}
