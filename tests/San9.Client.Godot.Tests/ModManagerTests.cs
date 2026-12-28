using System.Text.Json;
using San9.Content.Mods;

namespace San9.Client.Godot.Tests;

public sealed class ModManagerTests
{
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

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void OnlyCleanChecksAllowSavingWithoutConfirmation(bool untrusted, bool conflict, bool confirm)
    {
        var plan = new ModPlan("play", [], [], untrusted ? ["plugin"] : [], "");
        var check = new ModProfileCheck(plan, conflict ? ["rules overrides base"] : []);
        Assert.Equal(confirm, check.NeedsConfirmation);
    }
}
