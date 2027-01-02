using San9.Content.Packages;
using San9.Importer.San9PkTc101.Text;

namespace San9.Importer.San9PkTc101.Packages;

internal sealed record OriginalDefaults(SharedScenarioData Data, SharedDisplayContent Display, ushort[] Biographies);

/// <summary>Scenario zero owns the shared definitions in both the editable view and the offline package.</summary>
internal sealed record OriginalPublication(string Root, OriginalDefaults Defaults, SharedMessageLibrary Messages,
    SharedMapDefinition Map, SharedCommandText Commands)
{
    internal static async Task<OriginalPublication> StageSharedAsync(string root, OriginalDefaults defaults,
        ScenarioContent baseline, ContentPublication batch, CancellationToken token)
    {
        await ScenarioDataFiles.WriteSharedAsync(root, defaults.Data, token, batch);
        await defaults.Display.StageAsync(root, batch, token);
        var commands = new SharedCommandText(OriginalCatalog.CommandsPath,
            baseline.Text.Entries.Where(p => SharedCommandText.IsCommandKey(p.Key)).ToDictionary());
        await commands.StageAsync(root, batch, token);
        var messages = await MessageLibraryFiles.WriteAsync(root, OriginalCatalog.MessagesPath, baseline.Text.Messages,
            PublicationMessageCatalog.Groups, token, batch);
        var map = await MapDefinitionFiles.WriteAsync(root, SharedPlaceImporter.Reference.Definition, baseline.Map.Definition, token, batch);
        return new(root, defaults, messages, map, commands);
    }

    internal static Task StageScenarioAsync(string output, ScenarioContent content, ContentPublication batch,
        CancellationToken token, OriginalPublication? shared = null) =>
        ScenarioContentFiles.WriteAsync(output, content, token, PublicationMessageCatalog.Groups,
            resourceRoot: shared?.Root ?? output, sharedMessages: shared?.Messages, sharedMap: shared?.Map,
            sharedCommands: shared?.Commands, sharedDisplay: shared?.Defaults.Display, sharedScenario: shared?.Defaults.Data,
            publication: batch, locations: shared is null ? null : SharedPlaceImporter.Reference.Locations,
            minimumNextOfficerId: San9ScenarioPersonArchive.RecordCount, minimumNextTreasureId: San9ScenarioItemArchive.RecordCount);
}
