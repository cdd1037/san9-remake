using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Importer.San9PkTc101.Interface;

namespace San9.Importer.San9PkTc101.Packages;

/// <summary>Shared bindings depend on source roles and catalogs, never on a running world.</summary>
internal static class OriginalPresentation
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

}
