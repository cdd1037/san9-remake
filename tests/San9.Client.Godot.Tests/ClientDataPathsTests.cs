using San9.Client.Godot.Persistence;

namespace San9.Client.Godot.Tests;

public sealed class ClientDataPathsTests
{
    [Fact]
    public void ModProfilesIsolateSavedGamesAndEditorDraftsButShareClientPreferences()
    {
        string user = Path.Combine(Path.GetTempPath(), "san9-user");
        string content = Path.Combine(Path.GetTempPath(), "content");
        var library = new San9.Content.Mods.ModLibrary(user);
        ClientDataPaths With(string name) => new(user)
        {
            Mods = new(content, library.Workspace(name), [], library.Plan(name, new([])), [], content)
        };
        var first = With("default");
        var second = With("play");
        Assert.Equal(new ClientDataPaths(user).SaveSlots, first.SaveSlots);
        Assert.Equal(first.Settings, second.Settings);
        Assert.NotEqual(first.SaveSlots, second.SaveSlots);
        Assert.NotEqual(first.QuickSave, second.QuickSave);
        Assert.NotEqual(first.PortraitPack, second.PortraitPack);
        Assert.NotEqual(first.TreasureIllustrations, second.TreasureIllustrations);
        Assert.Equal(Path.Combine(library.Workspace("play"), "player-officers.json"), second.ForContent(content).Officers);
        Assert.NotEqual(first.ForContent(content).Officers, new ClientDataPaths(user).ForContent(content).Officers);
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
        Assert.Equal(Path.Combine(expected, "user-settings.json"), paths.Settings);
        Assert.Equal(Path.Combine(expected, "profile.json"), paths.Profile);
        Assert.Equal(Path.Combine(expected, "saves", "quick.save.json"), paths.QuickSave);
        Assert.Equal(Path.Combine(expected, "saves", "slots"), paths.SaveSlots);
        Assert.False(Directory.Exists(paths.Root));
    }
}
