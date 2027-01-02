using San9.Content.Packages;
using San9.Importer.San9PkTc101.Interface;
using San9.Importer.San9PkTc101.Scenarios;
using San9.Importer.San9PkTc101.Text;

namespace San9.Importer.San9PkTc101.Packages;

internal sealed record CompiledScenario(ScenarioContent Content, MessageContentAdaptation[] Adaptations, ClientContentPackage Package);

internal static class ClientContentCompiler
{
    internal static CompiledScenario Compile(San9ImportSource source, string scenarioFile, string textureRoot,
        TexturePackage textures, string output, bool messageReports, CancellationToken token,
        San9.Content.Interface.ScenarioPreviewEntry? preview = null, SharedDisplayContent? display = null, ushort[]? biographies = null)
    {
        var (content, adaptations) = Read(source, scenarioFile, textureRoot, textures, output, messageReports, token, preview, display, biographies);
        return new(content, adaptations, ClientContentFiles.Resolve(content, textures, textureRoot));
    }

    internal static (ScenarioContent Content, MessageContentAdaptation[] Adaptations) Read(San9ImportSource source, string scenarioFile, string textureRoot,
        TexturePackage textures, string output, bool messageReports, CancellationToken token,
        San9.Content.Interface.ScenarioPreviewEntry? preview = null, SharedDisplayContent? display = null, ushort[]? biographies = null)
    {
        token.ThrowIfCancellationRequested();
        var scenarioSource = source.Scenario(scenarioFile);
        byte[] exe = source.Executable;
        var map = MapImporter.Build(scenarioSource, source.Direct);
        var (scenario, text) = source.World(scenarioFile, token);
        Dictionary<string, San9.Content.Text.MessageDefinition> messages = [];
        List<MessageContentAdaptation> adaptations = [];
        foreach (var (file, catalog) in new[] { ("M_MsgPK.s9", "messages"), ("M_RtdnPK.s9", "biographies") })
        {
            var converted = source.Messages(file, catalog, token);
            foreach (var item in converted.Messages) messages.Add(item.Key, item.Value);
            if (messageReports) adaptations.AddRange(converted.Adaptations);
        }
        var header = scenarioSource.Read(San9ScenarioArchive.ReadHeader);
        var people = scenarioSource.Read(San9ScenarioPersonArchive.ReadKnownRecords);
        // Shared dialogue roles resolve biography codes to stable officer IDs.
        if (display is not null && (biographies is null || !people.Take(700).Select(p => p.BiographyResourceCode).SequenceEqual(biographies)))
            throw new InvalidDataException($"Scenario {header.ScenarioId} has different presentation identities.");
        var presentation = (display?.Presentation ?? OriginalPresentation.Compile(source, textures, people)) with
        {
            OpeningMovie = source.Direct ? OriginalMovies.OpeningFor(header.ScenarioId) : OriginalMovies.ScenarioOpeningRole(header.ScenarioId)
        };
        messages = new GameplayMessageCompiler(scenario, people).Compile(messages, token);
        text = text with { MessageTags = ScenarioMessageTags.For(header.ScenarioId, header.ScenarioModeCode) };
        messages = PublicationMessageCatalog.Compile(messages);
        San9.Content.Text.NameMessages.AddTo(messages);
        EventPresentationCompiler.AddMessages(messages);
        ChroniclePresentationCompiler.AddMessages(messages);
        ExecutionPresentationCompiler.AddMessages(messages);
        text = text with { Messages = messages };
        var common = display?.Illustrations ?? InformationArtCompiler.CompileShared(exe, scenario.Military!.Facilities,
            scenario.Information.Formations, textures.Library);
        var roles = InformationArtCompiler.WithPortraits(common, people, scenario, textures.Portraits);
        var dependency = new TextureDependency(Path.GetRelativePath(output, textureRoot).Replace('\\','/'));
        var content = new ScenarioContent(ScenarioContent.CurrentSchemaVersion,
            dependency, map, scenario, text, roles)
        { Presentation = presentation, Preview = preview };
        foreach (string key in messages.Keys)
            if (!San9.Content.Text.MessageGraph.ReferencesValid(key, messages))
                throw new InvalidDataException($"Invalid or cyclic message references: {key}.");
        return (content, adaptations.ToArray());
    }
}
