using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Application;
using San9.Application.Persistence;
using San9.Content.Mods;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Headless.Tests;

// Process coverage is limited to entry-point wiring, standard streams and cross-process artifacts.
public sealed class HeadlessProcessTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "san9-cli-" + Guid.NewGuid().ToString("N"));
    public HeadlessProcessTests() => Directory.CreateDirectory(_directory);
    public void Dispose()
    {
        if (Path.GetDirectoryName(Path.GetFullPath(_directory)) != Path.TrimEndingDirectorySeparator(Path.GetTempPath()))
            throw new InvalidOperationException("Unsafe test cleanup path.");
        Directory.Delete(_directory, recursive: true);
    }
    private string FilePath(string name) => Path.Combine(_directory, name);
    private SessionSnapshot ReadSession(string name) => StrictJson.Deserialize<SaveEnvelope>(File.ReadAllBytes(FilePath(name))).Session;

    private string Install(string project)
    {
        string folder = FilePath("user/mods/" + project);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", project, "mod.json"), Path.Combine(folder, "mod.json"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, project + ".dll"), Path.Combine(folder, project + ".dll"));
        return folder;
    }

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
        using var environment = ModEnvironment.Use([new("extra", "1", plan.Fingerprints["extra"])]);
        foreach (var definition in new[] { original, extra })
        {
            string[] input = definition == extra ? ["--content-root", source, "--scenario-id", "extra"]
                : ["--content-package", Path.Combine(source, "scenarios", "original")];
            var session = GameSession.Start(definition, 42);
            CommandLogService.Write(FilePath("commands.jsonl"), CommandLogService.CreateHeader(session), []);
            var result = await RunProcess(["run", .. input, "--user-data-root", user, "--log", FilePath("commands.jsonl"),
                "--report", FilePath("report.json"), "--save", FilePath("result.save.json")]);
            Assert.True(result.Code == 0, result.Report.ToString());
            Assert.Equal(definition.Year, ReadSession("result.save.json").World.Clock.Year);
        }
        Assert.Single((await ContentCatalogFiles.LoadBaseAsync(source)).Scenarios);
        var disabled = await Run("verify", "--content-root", source, "--scenario-id", "extra", "--user-data-root", user,
            "--no-mods", "--output", _directory);
        Assert.Equal(3, disabled.Code);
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

    [Fact]
    public async Task TrustedSamplesLoadInOrderRequireIdenticalReplayAndRejectEditedSettings()
    {
        var user = FilePath("user");
        var settings = Path.Combine(Install("CommanderBonus"), "settings.json");
        File.WriteAllText(settings, """{"bonus": 1234}""", new UTF8Encoding(false));
        Install("RecruitBonus");
        Install("RewardBonus");
        var library = new ModLibrary(user);
        var plan = library.Plan("bonus", new(["sample.commander", "sample.recruit", "sample.reward"]));
        library.SaveProfile(plan, trust: true);
        var verified = await RunProcess("verify", "--fixture", "--xuns", "1", "--user-data-root", user,
            "--mod-profile", "bonus", "--output", _directory);
        Assert.True(verified.Code == 0, verified.Report.ToString());
        Assert.Contains("+1234", verified.Errors);
        Assert.Contains("25%", verified.Errors);
        Assert.Contains("Harmony", verified.Errors);
        Assert.Contains("PersonnelRewardMath.Gain", verified.Errors);
        Assert.Equal(plan.Mods.Select(m => m.Manifest.Id), ReadSession("initial.save.json").Mods!.Select(m => m.Id));
        string[] replay = ["run", "--fixture", "--log", FilePath("commands.jsonl"), "--user-data-root", user,
            "--report", FilePath("replay.json")];
        var valid = await RunProcess(replay);
        Assert.True(valid.Code == 0, valid.Report.ToString());
        var disabled = await RunProcess([.. replay, "--no-mods"]);
        Assert.Equal(5, disabled.Code);
        Assert.Empty(disabled.Errors);
        File.WriteAllText(settings, "{}", new UTF8Encoding(false));
        var changed = await RunProcess(replay);
        Assert.Equal(3, changed.Code);
        Assert.Contains("sample.commander", changed.Report.GetProperty("firstFailure").GetProperty("message").GetString());
        Assert.Empty(changed.Errors);
    }

    [Theory]
    [InlineData("opt-in", "ModInitializer")]
    [InlineData("build", "san9-core")]
    [InlineData("duplicate", "RewardBonus")]
    [InlineData("settings", "settings.json")]
    [InlineData("initialize", "sample.commander")]
    public async Task BrokenCodePackagesAbortBeforePatchingOrWritingArtifacts(string fault, string expected)
    {
        string folder = Install(fault == "initialize" ? "CommanderBonus" : "RewardBonus");
        var m = ModLibrary.Inspect(folder).Manifest;
        if (fault == "opt-in") m = m with { UseHarmony = false };
        if (fault == "build") m = m with { SupportedGameBuilds = ["unknown"] };
        if (fault == "settings") File.WriteAllText(Path.Combine(folder, "settings.json"), "[]", new UTF8Encoding(false));
        if (fault == "initialize") File.WriteAllText(Path.Combine(folder, "settings.json"), """{"bonus":-1}""", new UTF8Encoding(false));
        if (fault == "duplicate")
        {
            Directory.CreateDirectory(Path.Combine(folder, "dependencies"));
            File.Copy(Path.Combine(folder, m.Assembly!), Path.Combine(folder, "dependencies", "duplicate.dll"));
        }
        File.WriteAllBytes(Path.Combine(folder, "mod.json"), JsonSerializer.SerializeToUtf8Bytes(m, PackageFiles.JsonOptions));
        var library = new ModLibrary(FilePath("user"));
        library.SaveProfile(library.Plan("broken", new([m.Id])), trust: true);
        var result = await RunProcess("verify", "--fixture", "--user-data-root", library.Root, "--output", _directory);
        Assert.Equal(3, result.Code);
        Assert.Contains(expected, result.Report.GetProperty("firstFailure").GetProperty("message").GetString());
        Assert.DoesNotContain("PersonnelRewardMath.Gain", result.Errors);
        Assert.False(File.Exists(FilePath("initial.save.json")));
    }

    [Fact]
    public async Task EntryPointRunsAllModesAcrossProcessesAndEmitsRuleWarnings()
    {
        var verified = await Run("verify", "--fixture", "--xuns", "1", "--output", _directory);
        Assert.Equal(0, verified.Code);
        Assert.True(verified.Report.GetProperty("success").GetBoolean());
        Assert.Equal(1, verified.Report.GetProperty("completedXun").GetInt32());
        string[] lines = File.ReadAllLines(FilePath("commands.jsonl"), Encoding.UTF8);
        var header = JsonNode.Parse(lines[0])!;
        header["rulesVersion"] = "older-process-test-rules";
        lines[0] = header.ToJsonString();
        File.WriteAllLines(FilePath("commands.jsonl"), lines, new UTF8Encoding(false));
        var run = await Run("run", "--fixture", "--log", FilePath("commands.jsonl"), "--restore", FilePath("initial.save.json"),
            "--save", FilePath("run.save.json"), "--report", FilePath("run-report.json"));
        Assert.Equal(0, run.Code);
        Assert.Single(run.Report.GetProperty("rulesVersionWarnings").EnumerateArray());
        StateAssert.Equal(ReadSession("continuous.save.json"), ReadSession("run.save.json"));
        using var report = JsonDocument.Parse(File.ReadAllBytes(FilePath("run-report.json")));
        Assert.True(JsonElement.DeepEquals(run.Report, report.RootElement));
    }

    [Fact]
    public async Task InvalidModeReturnsUsageExitCodeAndMachineReadableOutput()
    {
        var result = await Run("unsupported");
        Assert.Equal(2, result.Code);
        Assert.Equal("usage", result.Report.GetProperty("firstFailure").GetProperty("code").GetString());
    }

    [Fact]
    public async Task NullScenarioCollectionElementReturnsContentFailure()
    {
        var content = new San9.Content.Scenarios.ScenarioInitialState(
            San9.Content.Scenarios.ScenarioInitialState.CurrentSchemaVersion, "null-element", 190, 1, 1, 1,
            [new(1, "force", 1, 50)], [new(1, "city", 1, 0, 0, 0, 100, 100, 0, [])], [], [])
        { Information = new([], [], [], [new(1, 1, null, new(1000, 1000)) { IsRoot = true }], []) };
        content.Validate();
        var node = JsonSerializer.SerializeToNode(content, San9.Content.Packages.ScenarioContentFiles.DataJsonOptions)!;
        node["officers"] = new JsonArray((JsonNode?)null);
        await File.WriteAllTextAsync(FilePath("scenario.json"), node.ToJsonString(), new UTF8Encoding(false));
        var result = await Run("verify", "--scenario", FilePath("scenario.json"), "--output", FilePath("output"));
        Assert.Equal(3, result.Code);
        Assert.Equal("content", result.Report.GetProperty("firstFailure").GetProperty("code").GetString());
    }

    private static async Task<(int Code, JsonElement Report)> Run(params string[] args)
    {
        var result = await RunProcess(args);
        string expectedErrors = string.Concat(result.Report.GetProperty("rulesVersionWarnings")
            .EnumerateArray().Select(w => w.GetProperty("message").GetString() + Environment.NewLine));
        Assert.Equal(expectedErrors, result.Errors);
        return (result.Code, result.Report);
    }

    private static async Task<(int Code, JsonElement Report, string Errors)> RunProcess(params string[] args)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "San9Remake.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string assembly = Path.Combine(root.FullName, "src", "San9.Headless", "bin", configuration, "net10.0", "San9.Headless.dll");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(assembly);
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(entireProcessTree: true); throw; }
        string output = await stdout;
        string errors = await stderr;
        using var document = JsonDocument.Parse(output);
        return (process.ExitCode, document.RootElement.Clone(), errors);
    }
}
