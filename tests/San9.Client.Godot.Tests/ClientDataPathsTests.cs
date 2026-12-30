using San9.Client.Godot.Persistence;
using San9.Content.Mods;

namespace San9.Client.Godot.Tests;

public sealed class ClientDataPathsTests
{
    [Fact]
    public void ModProfilesIsolateSavedGamesAndEditorDraftsButShareClientPreferences()
    {
        string user = Path.Combine(Path.GetTempPath(), "san9-user");
        string content = Path.Combine(Path.GetTempPath(), "content");
        var startup = new ClientDataPaths(user);
        var library = startup.Library;
        ClientDataPaths With(ModPlan plan) => new(user)
        {
            Mods = new(content, library.Workspace(plan.Profile), [], plan, [], content)
        };
        var first = With(library.Plan("default", new([])));
        Assert.Equal(startup.Workspace, first.Workspace);
        Assert.Equal(startup.SaveSlots, first.SaveSlots);
        foreach (var other in new[] { With(library.Plan("play", new([]))), With(library.Resolve(disabled: true)) })
        {
            string workspace = Path.Combine(user, "workspaces", other.Mods!.Plan.Profile);
            Assert.Equal(first.Settings, other.Settings);
            Assert.Equal(first.UiPreferences, other.UiPreferences);
            Assert.Equal(first.Notices, other.Notices);
            Assert.Equal(first.CompanionSettings, other.CompanionSettings);
            Assert.Equal(first.Profile, other.Profile);
            Assert.Equal(Path.Combine(workspace, "saves", "slots"), other.SaveSlots);
            Assert.Equal(Path.Combine(workspace, "saves", "quick.save.json"), other.QuickSave);
            var player = other.ForContent(content);
            Assert.Equal(Path.Combine(workspace, "player-officers.json"), player.Officers);
            Assert.Equal(Path.Combine(workspace, "portrait-packs", "my-portraits"), player.Portraits);
            Assert.Equal(Path.Combine(workspace, "gallery"), player.Gallery);
        }
    }

    [Fact]
    public void StartupNoticeReceiptsSurviveRestartAndApplyOnlyToTheConfirmedId()
    {
        string user = Path.Combine(Path.GetTempPath(), "san9-notices", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new ClientDataPaths(user);
            var catalog = StartupNotice.Parse("""
                [
                  {"id":"first","published":"2026-12-30","title":"声明","body":["第一段","","第二段"],"important":true},
                  {"id":"update","published":"2026-12-31","title":"更新","body":["内容"],"important":false}
                ]
                """);
            var first = catalog[0];
            var update = catalog[1];
            Assert.Equal("第一段\n\n第二段", first.Body);
            Assert.True(first.NeedsConfirmation(paths));
            Assert.False(update.NeedsConfirmation(paths));
            Assert.False(Directory.Exists(user));

            first.Acknowledge(paths, Assert.Fail);
            var restarted = new ClientDataPaths(user);
            Assert.True((first with { Body = "调整排版" }).IsAcknowledged(restarted));
            Assert.False(first.NeedsConfirmation(restarted));
            Assert.True((first with { Id = "second" }).NeedsConfirmation(restarted));
            Assert.False(update.IsAcknowledged(restarted));
            update.Acknowledge(restarted, Assert.Fail);
            Assert.True(first.IsAcknowledged(restarted));
            Assert.True(update.IsAcknowledged(restarted));
        }
        finally
        {
            if (Directory.Exists(user)) Directory.Delete(user, recursive: true);
        }
    }

    [Theory]
    [InlineData("../settings")]
    [InlineData("first")]
    public void NoticeIdsCannotEscapeTheReceiptDirectoryOrShareAReceipt(string id)
    {
        Assert.Throws<InvalidDataException>(() => StartupNotice.Parse($$"""
            [
              {"id":"first","published":"2026-12-30","title":"声明","body":["内容"],"important":true},
              {"id":"{{id}}","published":"2026-12-31","title":"更新","body":["内容"],"important":false}
            ]
            """));
    }

    [Theory]
    [InlineData(true, "Windows", true)]
    [InlineData(true, "Linux", true)]
    [InlineData(false, "Windows", false)]
    [InlineData(false, "Linux", false)]
    [InlineData(true, "macOS", false)]
    [InlineData(true, "Android", false)]
    [InlineData(true, "iOS", false)]
    [InlineData(true, "FreeBSD", false)]
    public void StorageFollowsExportPlatformAndKeepsAllFilesUnderOneRoot(bool exported, string platform, bool portable)
    {
        string install = Path.Combine(Path.GetTempPath(), "san9-install");
        string user = Path.Combine(Path.GetTempPath(), "san9-user");
        string documents = Path.Combine(Path.GetTempPath(), "san9-documents");
        var paths = ClientDirectories.Resolve(exported, platform, Path.Combine(install, "San9"), install, user, documents).UserData;
        string expected = exported && platform == "macOS" ? Path.Combine(documents, "San9Remake", "userdata")
            : portable ? Path.Combine(install, "userdata") : user;

        Assert.Equal(expected, paths.Root);
        Assert.Equal(Path.Combine(expected, "shared", "user-settings.json"), paths.Settings);
        Assert.Equal(Path.Combine(expected, "shared", "ui-preferences.json"), paths.UiPreferences);
        Assert.Equal(Path.Combine(expected, "shared", "companion-settings.json"), paths.CompanionSettings);
        Assert.Equal(Path.Combine(expected, "shared", "profile.json"), paths.Profile);
        Assert.Equal(Path.Combine(expected, "workspaces", "default"), paths.Workspace);
        Assert.Equal(Path.Combine(paths.Workspace, "saves", "quick.save.json"), paths.QuickSave);
        Assert.Equal(Path.Combine(paths.Workspace, "saves", "slots"), paths.SaveSlots);
        Assert.False(Directory.Exists(paths.Root));
    }
}
