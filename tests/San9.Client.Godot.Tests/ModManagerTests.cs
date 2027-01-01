using System.Text.Json;
using San9.Content.Mods;

namespace San9.Client.Godot.Tests;

public sealed class ModManagerTests
{
    [Fact]
    public void OnlyReturningToMenuOffersRestartAndUnsavedChangesTakePriority()
    {
        foreach (var target in Enum.GetValues<ModLeaveTarget>())
            Assert.Equal(ModLeavePrompt.Save, ModManagerExit.Prompt(target, changed: true, active: false, restartPending: true));

        Assert.Equal(ModLeavePrompt.None, ModManagerExit.Prompt(ModLeaveTarget.Switch, false, false, true));
        Assert.Equal(ModLeavePrompt.None, ModManagerExit.Prompt(ModLeaveTarget.Quit, false, false, true));
        Assert.Equal(ModLeavePrompt.Activate, ModManagerExit.Prompt(ModLeaveTarget.Menu, false, false, true));
        Assert.Equal(ModLeavePrompt.Restart, ModManagerExit.Prompt(ModLeaveTarget.Menu, false, true, true));
        Assert.Equal(ModLeavePrompt.None, ModManagerExit.Prompt(ModLeaveTarget.Menu, false, true, false));
    }

    [Fact]
    public void RestartTracksTheRunningWorkspaceContentAndPluginFilesEvenForPresentationMods()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var library = new ModLibrary(directory.FullName);
            string mod = Directory.CreateDirectory(Path.Combine(library.ModsRoot, "art")).FullName;
            File.WriteAllText(Path.Combine(mod, "mod.json"), """
                {"formatVersion":1,"id":"art","name":"Art","version":"1","assembly":"art.dll","affectsGameplay":false}
                """);
            File.WriteAllText(Path.Combine(mod, "settings.schema.json"), """
                {"bright":{"type":"bool","label":"Bright","default":false}}
                """);
            string plugin = Path.Combine(mod, "art.dll");
            File.WriteAllBytes(plugin, [1]);
            var choice = new ModProfile(["art"]);
            var running = library.Plan("play", choice);
            Assert.True(ModManagerExit.RequiresRestart(running, library.PrepareSave("copy", choice)));
            choice.Settings["art"] = new() { ["bright"] = JsonSerializer.SerializeToElement(true) };
            Assert.True(ModManagerExit.RequiresRestart(running, library.PrepareSave("play", choice)));
            choice.Settings.Clear();
            File.WriteAllBytes(plugin, [2]);
            Assert.True(ModManagerExit.RequiresRestart(running, library.PrepareSave("play", choice)));
            File.WriteAllBytes(plugin, [1]);
            Assert.False(ModManagerExit.RequiresRestart(running, library.PrepareSave("play", choice)));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void RestartRetainsProjectAndDataPathsButDropsTemporaryModOverrides()
    {
        string project = Environment.CurrentDirectory;
        Assert.Equal(["--path", project, "--", "--user-data-root", "my data"],
            ModManagerExit.RestartArguments(project, ["--mod-profile", "temp", "--user-data-root", "my data"]));
        Assert.Equal(["--", "--content-root", "packs"],
            ModManagerExit.RestartArguments(null, ["--content-root", "packs", "--no-mods"]));
    }

    [Fact]
    public void RestoringTheSavedNameOrderAndSettingsClearsTheLeaveWarning()
    {
        var saved = new ModProfile(["rules", "art"])
        {
            Trusted = new() { ["rules"] = "fingerprint" },
            Settings = new() { ["rules"] = new() { ["speed"] = JsonSerializer.SerializeToElement(2) } }
        };
        var draft = new ModProfileDraft("play", saved);
        Assert.False(draft.HasChanges("play"));
        Assert.True(draft.HasChanges("copy"));
        Assert.Equal(saved.Trusted, draft.ForSave("play").Trusted);
        Assert.Empty(draft.ForSave("copy").Trusted);
        draft.Enabled.Reverse();
        Assert.True(draft.HasChanges("play"));
        draft.Enabled.Reverse();
        draft.Enabled.Clear();
        Assert.True(draft.HasChanges("play"));
        draft.Enabled.AddRange(saved.Enabled);
        draft.Settings["rules"]["speed"] = JsonSerializer.SerializeToElement(3);
        Assert.True(draft.HasChanges("play"));
        draft.Settings.Clear();
        Assert.True(draft.HasChanges("play"));
        draft.Settings["rules"] = new() { ["speed"] = JsonSerializer.SerializeToElement(2.0m) };
        Assert.False(draft.HasChanges("play"));
    }

    [Fact]
    public void SavingOnlyRequestsConfirmationForPluginTrust()
    {
        var selection = new ModSelection("play", [], []);
        var save = new ModProfileCheck(selection);
        Assert.False(save.NeedsConfirmation);
        Assert.DoesNotContain("未发现覆盖冲突", save.Summary());
        var report = new ModProfileCheck(selection, ["rules overrides base"]);
        Assert.Contains("rules overrides base", report.Summary());
        Assert.False(report.NeedsConfirmation);
        Assert.True(new ModProfileCheck(selection with { Untrusted = ["plugin"] }).NeedsConfirmation);
    }
}
