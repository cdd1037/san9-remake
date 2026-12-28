using System.Text;
using System.Text.Json;
using San9.Content.Mods;
using San9.Content.Packages;

namespace San9.Headless.Tests;

public sealed class HeadlessPluginTests : HeadlessTestDirectory
{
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
        var disabled = RunHost([.. replay, "--no-mods"]);
        Assert.Equal(5, disabled.Code);
        Assert.Empty(disabled.Errors);
        File.WriteAllText(settings, "{}", new UTF8Encoding(false));
        var changed = RunHost(replay);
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
    [InlineData("presentation", "affectsGameplay")]
    public async Task BrokenCodePackagesAbortBeforePatchingOrWritingArtifacts(string fault, string expected)
    {
        bool registersRules = fault is "initialize" or "presentation";
        string folder = Install(registersRules ? "CommanderBonus" : "RewardBonus");
        var m = ModLibrary.Inspect(folder).Manifest;
        if (fault == "presentation") m = m with { AffectsGameplay = false };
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
        string[] args = ["verify", "--fixture", "--user-data-root", library.Root, "--output", _directory];
        // Loading an assembly permanently starts the logic host, even if initialization fails.
        var result = registersRules || fault == "opt-in" ? await RunProcess(args) : RunHost(args);
        Assert.Equal(3, result.Code);
        Assert.Contains(expected, result.Report.GetProperty("firstFailure").GetProperty("message").GetString());
        Assert.DoesNotContain("PersonnelRewardMath.Gain", result.Errors);
        Assert.False(File.Exists(FilePath("initial.save.json")));
    }
}
