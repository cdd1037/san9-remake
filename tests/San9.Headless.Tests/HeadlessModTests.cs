using System.Text;
using System.Text.Json;
using San9.Application;
using San9.Application.Persistence;
using San9.Content.Mods;
using San9.Content.Packages;
using San9.Content.Scenarios;

namespace San9.Headless.Tests;

public sealed class HeadlessModTests : HeadlessTestDirectory
{
    [Fact]
    public async Task ComposedCatalogSelectsAdditionalScenarioAndRemapsExistingPackage()
    {
        string user = FilePath("user"), source = FilePath("base"), mod = FilePath("user/mods/extra");
        async Task<ScenarioInitialState> Publish(string root, string id, int year)
        {
            string package = Path.Combine(root, "scenarios", id);
            var definition = new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, id, year, 1, 1, null,
                [new(73, "force", 1, 50)], [new(1, "city", 73, 0, 0, 0, 100, 100, 0, [])], [], [])
            { Information = new([], [], [], [new(73, 73, null, new(1000, 1000)) { IsRoot = true }], []) };
            var content = new ScenarioContent(ScenarioContent.CurrentSchemaVersion, new("../../shared/textures"),
                new(new(MapDefinition.CurrentSchemaVersion, "fixture", 1, 1, [], []), []),
                definition, new(San9.Content.Text.TextCatalog.CurrentSchemaVersion, []), [])
            { Preview = new(id, "history", year, 1, "剧本", "简介", []) };
            await ScenarioContentFiles.WriteAsync(package, content, resourceRoot: root);
            return definition;
        }
        var original = await Publish(source, "original", 190);
        var extra = await Publish(Path.Combine(mod, "files"), "extra", 210);
        var catalog = new ContentCatalog(ContentCatalog.CurrentSchemaVersion, "shared/textures", "opening.json",
            [new("original", "scenarios/original")])
            { OfficerFlags = "flags.json", Definitions = "definitions.json", OfficerDefaults = "officers.json" };
        File.WriteAllBytes(Path.Combine(source, "catalog.json"), JsonSerializer.SerializeToUtf8Bytes(catalog, PackageFiles.JsonOptions));
        File.WriteAllBytes(Path.Combine(mod, "mod.json"), JsonSerializer.SerializeToUtf8Bytes(
            new ModManifest("extra", "新增剧本", "1"), PackageFiles.JsonOptions));
        File.WriteAllText(Path.Combine(mod, "patches.json"), """
            {"catalog.json":[{"op":"add","path":"/scenarios","value":{"id":"extra","package":"scenarios/extra"}}]}
            """, new UTF8Encoding(false));
        var library = new ModLibrary(user);
        var plan = library.Plan("test", new(["extra"]));
        library.SaveProfile(plan);
        foreach (var definition in new[] { original, extra })
        {
            string[] input = definition == extra ? ["--content-root", source, "--scenario-id", "extra"]
                : ["--content-package", Path.Combine(source, "scenarios", "original")];
            using (ModEnvironment.Use([new("extra", "1", plan.Fingerprints["extra"])]))
            {
                var session = GameSession.Start(definition, 42);
                CommandLogService.Write(FilePath("commands.jsonl"), CommandLogService.CreateHeader(session), []);
            }
            var result = RunHost(["run", .. input, "--user-data-root", user, "--log", FilePath("commands.jsonl"),
                "--report", FilePath("report.json"), "--save", FilePath("result.save.json")]);
            Assert.True(result.Code == 0, result.Report.ToString());
            Assert.Equal(definition.Year, ReadSession("result.save.json").World.Clock.Year);
        }
        Assert.Single((await ContentCatalogFiles.LoadBaseAsync(source)).Scenarios);
        var disabled = RunHost("verify", "--content-root", source, "--scenario-id", "extra", "--user-data-root", user,
            "--no-mods", "--output", _directory);
        Assert.Equal(3, disabled.Code);
        Assert.Empty(disabled.Errors);
    }

    [Fact]
    public async Task PlayerSettingsChangeGameplayWithoutRetrustingPluginAndResetRestoresReplay()
    {
        string folder = Install("CommanderBonus");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", "CommanderBonus", "settings.schema.json"),
            Path.Combine(folder, "settings.schema.json"));
        File.WriteAllText(Path.Combine(folder, "settings.json"), """{"bonus":1234}""", Encoding.UTF8);
        var library = new ModLibrary(FilePath("user"));
        const string id = "sample.commander";
        library.SaveProfile(library.Plan("demo", new([id])), trust: true);
        var first = await RunProcess("verify", "--fixture", "--xuns", "1", "--user-data-root", library.Root,
            "--output", _directory);
        Assert.True(first.Code == 0, first.Report.ToString());
        Assert.Contains("+2000", first.Errors);
        var original = library.LoadProfiles().Profiles["demo"];
        var changed = original with { Settings = new() { [id] = new() { ["bonus"] = JsonSerializer.SerializeToElement(3500) } } };
        library.SaveProfile(library.Plan("demo", changed));
        string[] replay = ["run", "--fixture", "--log", FilePath("commands.jsonl"), "--user-data-root", library.Root,
            "--report", FilePath("replay.json")];
        var incompatible = await RunProcess(replay);
        Assert.Contains("+3500", incompatible.Errors);
        Assert.Equal(5, incompatible.Code);
        library.SaveProfile(library.Plan("demo", original));
        var restored = await RunProcess(replay);
        Assert.True(restored.Code == 0, restored.Report.ToString());
        Assert.Contains("+2000", restored.Errors);
    }
}
