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
